using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;
using System.Text;

namespace Opportunity.Api;

/// <summary>Acesso LAN opcional, em porta HTTPS separada, com senha e sessão volátil.</summary>
public sealed class LanAccess
{
    const string CookieName = "central_lan";
    const string LoginPath = "/_lan/login";
    const int MinPasswordLength = 8;
    const int MaxPasswordLength = 128;
    const int MaxPasswordFileBytes = 1024;
    readonly string _passwordPath;
    readonly object _sessionLock = new();
    // Sessão atrelada à senha vigente: trocar lan-password.txt rotaciona a sessão e invalida as anteriores.
    byte[] _activePasswordHash;
    string _session;
    byte[] _sessionHash;
    readonly ConcurrentDictionary<string, AttemptWindow> _attempts = new();
    readonly object _globalLock = new();
    DateTimeOffset _globalWindow = DateTimeOffset.UtcNow;
    int _globalAttempts;

    sealed class AttemptWindow
    {
        public DateTimeOffset Start = DateTimeOffset.UtcNow;
        public int Count;
    }

    public IPAddress Address { get; }
    public int Port { get; }
    public X509Certificate2 Certificate { get; }

    LanAccess(IPAddress address, int port, X509Certificate2 certificate, string passwordPath, byte[] passwordHash)
    {
        Address = address;
        Port = port;
        Certificate = certificate;
        _passwordPath = passwordPath;
        _activePasswordHash = passwordHash;
        (_session, _sessionHash) = NewSession();
    }

    static (string Token, byte[] Hash) NewSession()
    {
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        return (token, SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>Lê e valida a senha do arquivo a cada uso. Nunca expõe o conteúdo; qualquer falha nega acesso.</summary>
    static bool TryReadPasswordHash(string path, out byte[] hash)
    {
        hash = Array.Empty<byte>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > MaxPasswordFileBytes) return false;
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), true);
            var secret = reader.ReadToEnd().Trim();
            if (secret.Length is < MinPasswordLength or > MaxPasswordLength) return false;
            hash = SHA256.HashData(Encoding.UTF8.GetBytes(secret));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException)
        {
            return false;
        }
    }

    /// <summary>Se a senha vigente mudou, descarta a sessão anterior. Retorna a sessão atual.</summary>
    (string Token, byte[] Hash) CurrentSession(byte[] passwordHash)
    {
        lock (_sessionLock)
        {
            if (!CryptographicOperations.FixedTimeEquals(passwordHash, _activePasswordHash))
            {
                _activePasswordHash = passwordHash;
                (_session, _sessionHash) = NewSession();
            }
            return (_session, _sessionHash);
        }
    }

    public static bool IsPrivateAddress(IPAddress address)
    {
        if (address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork) return false;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] >= 16 && b[1] <= 31) || (b[0] == 192 && b[1] == 168);
    }

    public static bool IsAddressAvailable(IPAddress address) => NetworkInterface.GetAllNetworkInterfaces()
        .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up)
        .SelectMany(adapter => adapter.GetIPProperties().UnicastAddresses)
        .Any(unicast => unicast.Address.Equals(address));

    public static bool IsPortAvailable(IPAddress address, int port)
    {
        try
        {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            socket.ExclusiveAddressUse = true;
            socket.Bind(new IPEndPoint(address, port));
            return true;
        }
        catch (SocketException) { return false; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    public static LanAccess Create(string dataDir, string addressValue, int port)
    {
        if (!IPAddress.TryParse(addressValue, out var address) || !IsPrivateAddress(address))
            throw new InvalidOperationException("Acesso LAN exige endereço IPv4 privado específico.");
        if (port is < 1024 or > 65535) throw new InvalidOperationException("Porta LAN inválida.");
        Directory.CreateDirectory(dataDir);
        var passwordPath = Path.Combine(dataDir, "lan-password.txt");
        if (!File.Exists(passwordPath))
        {
            var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            using (var stream = new FileStream(passwordPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            RestrictFile(passwordPath);
            File.WriteAllText(passwordPath, password, new UTF8Encoding(false));
        }
        RestrictFile(passwordPath);
        if (!TryReadPasswordHash(passwordPath, out var passwordHash))
            throw new InvalidOperationException($"Senha LAN deve ter entre {MinPasswordLength} e {MaxPasswordLength} caracteres.");

        // Certificado distinto por IP; o navegador precisa aceitar o certificado autossinado.
        var certPath = Path.Combine(dataDir, $"lan-{address.ToString().Replace('.', '-')}.pfx");
        if (!File.Exists(certPath))
        {
            using var key = RSA.Create(2048);
            var req = new CertificateRequest("CN=Central de Oportunidades", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            var san = new SubjectAlternativeNameBuilder();
            san.AddIpAddress(address);
            req.CertificateExtensions.Add(san.Build());
            req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
            req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
            using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddYears(2));
            using (var stream = new FileStream(certPath, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { }
            RestrictFile(certPath);
            File.WriteAllBytes(certPath, cert.Export(X509ContentType.Pfx));
        }
        RestrictFile(certPath);
        var keyFlags = OperatingSystem.IsWindows() ? X509KeyStorageFlags.UserKeySet : X509KeyStorageFlags.EphemeralKeySet;
        var loaded = new X509Certificate2(File.ReadAllBytes(certPath), (string?)null, keyFlags);
        if (!loaded.HasPrivateKey || loaded.NotAfter.ToUniversalTime() <= DateTime.UtcNow)
            throw new InvalidOperationException("Certificado LAN inválido ou expirado; renove o arquivo protegido.");
        return new LanAccess(address, port, loaded, passwordPath, passwordHash);
    }

    static void RestrictFile(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            var user = WindowsIdentity.GetCurrent().User ?? throw new InvalidOperationException("Usuário Windows não identificado.");
            var acl = new FileSecurity();
            acl.SetOwner(user);
            acl.SetAccessRuleProtection(true, false);
            acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl, AccessControlType.Allow));
            new FileInfo(path).SetAccessControl(acl);
        }
        else
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    bool AllowAttempt(string key)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_globalLock)
        {
            if (now - _globalWindow > TimeSpan.FromMinutes(1)) { _globalWindow = now; _globalAttempts = 0; }
            if (++_globalAttempts > 30) return false;
        }
        if (_attempts.Count > 1024) _attempts.Clear();
        var entry = _attempts.GetOrAdd(key, _ => new AttemptWindow());
        lock (entry)
        {
            if (now - entry.Start > TimeSpan.FromMinutes(1)) { entry.Start = now; entry.Count = 0; }
            return ++entry.Count <= 5;
        }
    }

    static bool MatchesHash(string? value, byte[] expected)
    {
        if (value is null || value.Length > 512) return false;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return CryptographicOperations.FixedTimeEquals(hash, expected);
    }

    public bool IsLanRequest(HttpContext context) => context.Connection.LocalPort == Port;

    public async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var exactHost = request.Host.Host == Address.ToString() && request.Host.Port == Port;
        if (!request.IsHttps || !exactHost || !IPAddress.TryParse(context.Connection.RemoteIpAddress?.ToString(), out var remote) || !IsPrivateAddress(remote))
        {
            context.Response.StatusCode = 403;
            return;
        }
        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site == "cross-site")
        {
            context.Response.StatusCode = 403;
            return;
        }
        var origin = $"https://{Address}:{Port}";
        if (request.Headers.TryGetValue("Origin", out var requestOrigin) && requestOrigin.ToString() != origin)
        {
            context.Response.StatusCode = 403;
            return;
        }
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers.XContentTypeOptions = "nosniff";
        context.Response.Headers.XFrameOptions = "DENY";
        context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data: https:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";

        if (request.Path == LoginPath && HttpMethods.IsPost(request.Method))
        {
            if (!request.Headers.ContainsKey("Origin") || !request.HasFormContentType || !AllowAttempt(remote.ToString()))
            {
                context.Response.StatusCode = 403;
                return;
            }
            var form = await request.ReadFormAsync(context.RequestAborted);
            // Senha relida a cada tentativa; arquivo ausente/ilegível/inválido nega acesso.
            if (!TryReadPasswordHash(_passwordPath, out var passwordHash) || !MatchesHash(form["password"].ToString(), passwordHash))
            {
                context.Response.StatusCode = 401;
                await ShowLogin(context, "Senha inválida ou limite de tentativas atingido.");
                return;
            }
            var session = CurrentSession(passwordHash).Token;
            context.Response.Cookies.Append(CookieName, session, new CookieOptions
            {
                HttpOnly = true, Secure = true, SameSite = SameSiteMode.Strict, IsEssential = true, Path = "/"
            });
            context.Response.Redirect("/");
            return;
        }
        // Falha ao ler/validar a senha vigente também nega a sessão (fail closed).
        if (!TryReadPasswordHash(_passwordPath, out var currentPassword)
            || !MatchesHash(request.Cookies[CookieName], CurrentSession(currentPassword).Hash))
        {
            if (HttpMethods.IsGet(request.Method) && !request.Path.StartsWithSegments("/api"))
            {
                context.Response.StatusCode = 401;
                await ShowLogin(context, null);
            }
            else context.Response.StatusCode = 401;
            return;
        }
        var mutating = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method));
        if (mutating && (request.Headers["X-Central"] != "1" || !request.Headers.ContainsKey("Origin")))
        {
            context.Response.StatusCode = 403;
            return;
        }
        await next(context);
    }

    static Task ShowLogin(HttpContext context, string? error)
    {
        context.Response.ContentType = "text/html; charset=utf-8";
        var message = error is null ? "" : "<p>Senha inválida ou limite de tentativas atingido.</p>";
        return context.Response.WriteAsync("<!doctype html><html lang=\"pt-BR\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Central de Oportunidades</title><style>*{box-sizing:border-box}body{margin:0;min-height:100svh;display:grid;place-items:center;padding:24px;background:radial-gradient(circle at 20% 15%,#39326b,transparent 45%),radial-gradient(circle at 90% 80%,#064b53,transparent 45%),#090d1d;color:#e8eeff;font:16px system-ui,sans-serif}main{width:min(100%,440px);padding:28px;border:1px solid #a7c0ff33;border-radius:24px;background:#1e2545dc;box-shadow:0 20px 65px #0005}h1{font-size:1.5rem;margin:0 0 12px}p{color:#c0cbe0;line-height:1.5}form,label{display:grid;gap:12px}input,button{width:100%;font:inherit;border-radius:12px;padding:13px}input{background:#10172c;border:1px solid #a7c0ff55;color:white}button{background:linear-gradient(120deg,#775df5,#cd58bb);border:0;color:white;font-weight:700;cursor:pointer}input:focus-visible,button:focus-visible{outline:3px solid #b5a0ff;outline-offset:2px}</style><body><main><h1>Central de Oportunidades</h1><p>Digite a senha de acesso à rede local.</p>" + message + "<form method=\"post\" action=\"/_lan/login\"><label>Senha <input type=\"password\" name=\"password\" required autocomplete=\"current-password\"></label><button type=\"submit\">Entrar</button></form></main></body></html>");
    }
}

