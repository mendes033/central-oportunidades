using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

namespace Opportunity.Api;

/// <summary>
/// Acesso LAN opcional (opt-in), em porta HTTPS separada e SEM autenticação: qualquer dispositivo da rede local
/// que alcance o IP privado configurado lê e altera os dados. A proteção restante é contra páginas web de
/// outras origens (CSRF/DNS rebinding), não contra pessoas da rede: Host exato, Origin e Sec-Fetch-Site quando
/// o navegador os envia, e X-Central: 1 em toda mutação (força preflight CORS, que o servidor nunca autoriza).
/// </summary>
public sealed class LanAccess
{
    public IPAddress Address { get; }
    public int Port { get; }
    public X509Certificate2 Certificate { get; }

    LanAccess(IPAddress address, int port, X509Certificate2 certificate)
    {
        Address = address;
        Port = port;
        Certificate = certificate;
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
        return new LanAccess(address, port, loaded);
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

    public bool IsLanRequest(HttpContext context) => context.Connection.LocalPort == Port;

    public async Task HandleAsync(HttpContext context, RequestDelegate next)
    {
        var request = context.Request;
        var exactHost = request.Host.Host == Address.ToString() && request.Host.Port == Port;
        if (!request.IsHttps || !exactHost || context.Connection.RemoteIpAddress is not { } remote || !IsPrivateAddress(remote))
        {
            context.Response.StatusCode = 403;
            return;
        }
        var mutating = !(HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method));
        // Um link de outro aplicativo pode iniciar navegação legítima ao documento inicial.
        // Nunca estendemos essa exceção à API, aos subrecursos ou a alterações de dados.
        if (request.Headers.TryGetValue("Sec-Fetch-Site", out var site))
        {
            var value = site.ToString();
            var destination = request.Headers["Sec-Fetch-Dest"].ToString();
            var initialNavigation = HttpMethods.IsGet(request.Method)
                && (request.Path == "/" || request.Path == "/index.html")
                && request.Headers["Sec-Fetch-Mode"].ToString().Equals("navigate", StringComparison.OrdinalIgnoreCase)
                && (destination.Length == 0 || destination.Equals("document", StringComparison.OrdinalIgnoreCase))
                && (value.Equals("cross-site", StringComparison.OrdinalIgnoreCase) || value.Equals("same-site", StringComparison.OrdinalIgnoreCase));
            var allowed = value.Equals("same-origin", StringComparison.OrdinalIgnoreCase)
                || (!mutating && value.Equals("none", StringComparison.OrdinalIgnoreCase))
                || initialNavigation;
            if (!allowed)
            {
                context.Response.StatusCode = 403;
                return;
            }
        }
        // Origin é opcional (navegadores o omitem em GET same-origin), mas, se presente, precisa ser exatamente esta origem.
        if (request.Headers.TryGetValue("Origin", out var requestOrigin) && requestOrigin.ToString() != $"https://{Address}:{Port}")
        {
            context.Response.StatusCode = 403;
            return;
        }
        // Mutação (inclui OPTIONS/preflight) exige X-Central: 1; não depende de Origin, que pode ser omitido legitimamente.
        if (mutating && request.Headers["X-Central"] != "1")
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
        await next(context);
    }
}
