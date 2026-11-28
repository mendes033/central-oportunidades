using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Opportunity.Api;
using Xunit;

namespace Opportunity.Tests;

public class LanAccessTests
{
    const string LanIp = "192.168.3.9";
    const int LanPort = 47832;
    const string LanOrigin = "https://192.168.3.9:47832";

    sealed class Fixture : IDisposable
    {
        public string Dir { get; } = Path.Combine(Path.GetTempPath(), "opportunity-lan-test-" + Guid.NewGuid().ToString("N"));
        public LanAccess Lan { get; }
        public Fixture() => Lan = LanAccess.Create(Dir, LanIp, LanPort);
        public void Dispose()
        {
            Lan.Certificate.Dispose();
            Directory.Delete(Dir, recursive: true);
        }
    }

    static DefaultHttpContext Request(string method = "GET", string path = "/api/profiles")
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.LocalPort = LanPort;
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.168.3.10");
        ctx.Request.Scheme = "https";
        ctx.Request.Host = new HostString(LanIp, LanPort);
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    /// <summary>Executa o middleware; 204 indica que a requisição chegou ao aplicativo.</summary>
    static async Task<int> Status(LanAccess lan, HttpContext ctx)
    {
        await lan.HandleAsync(ctx, c => { c.Response.StatusCode = 204; return Task.CompletedTask; });
        return ctx.Response.StatusCode;
    }

    // ---- Sem senha: leitura e mutação legítimas ----

    [Theory]
    [InlineData("/")]
    [InlineData("/index.html")]
    [InlineData("/api/profiles")]
    [InlineData("/api/listings")]
    public async Task GetPageAndApiWorkWithoutPasswordOrCookie(string path)
    {
        using var fixture = new Fixture();
        var ctx = Request("GET", path);
        Assert.Equal(204, await Status(fixture.Lan, ctx));
        Assert.False(ctx.Response.Headers.ContainsKey("Set-Cookie"));
        Assert.Equal("no-store", ctx.Response.Headers.CacheControl.ToString());
        Assert.Equal("DENY", ctx.Response.Headers.XFrameOptions.ToString());
        Assert.Equal("same-origin", ctx.Response.Headers["Cross-Origin-Resource-Policy"].ToString());
    }

    [Theory]
    [InlineData("POST")]
    [InlineData("PUT")]
    [InlineData("PATCH")]
    [InlineData("DELETE")]
    public async Task LegitimateBrowserMutationIsAllowed(string method)
    {
        using var fixture = new Fixture();
        var ctx = Request(method);
        ctx.Request.Headers.Origin = LanOrigin;
        ctx.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        ctx.Request.Headers["X-Central"] = "1";
        Assert.Equal(204, await Status(fixture.Lan, ctx));
    }

    [Fact]
    public async Task MutationDoesNotDependOnOptionalBrowserHeaders()
    {
        using var fixture = new Fixture();
        // Sem Origin e sem Sec-Fetch-Site (navegador antigo, proxy que remove cabeçalhos, cliente não-navegador).
        var ctx = Request("POST");
        ctx.Request.Headers["X-Central"] = "1";
        Assert.Equal(204, await Status(fixture.Lan, ctx));
    }

    [Theory]
    [InlineData("same-origin")]
    [InlineData("none")]
    public async Task NavigationAndSameOriginReadsAreAllowed(string fetchSite)
    {
        using var fixture = new Fixture();
        var ctx = Request("GET", "/");
        ctx.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        Assert.Equal(204, await Status(fixture.Lan, ctx));
    }

    [Fact]
    public async Task GetWithMatchingOriginIsAllowed()
    {
        using var fixture = new Fixture();
        var ctx = Request();
        ctx.Request.Headers.Origin = LanOrigin;
        Assert.Equal(204, await Status(fixture.Lan, ctx));
    }

    // ---- Bloqueios ----

    [Theory]
    [InlineData("https://evil.example")]
    [InlineData("http://192.168.3.9:47832")]   // esquema diferente
    [InlineData("https://192.168.3.9:47831")]  // outra porta (serviço local)
    [InlineData("https://192.168.3.9")]        // sem porta
    [InlineData("https://127.0.0.1:47831")]
    [InlineData("null")]
    public async Task ExternalOriginIsBlockedEvenWithXCentral(string origin)
    {
        using var fixture = new Fixture();
        foreach (var method in new[] { "GET", "POST", "DELETE" })
        {
            var ctx = Request(method);
            ctx.Request.Headers.Origin = origin;
            ctx.Request.Headers["X-Central"] = "1";
            Assert.Equal(403, await Status(fixture.Lan, ctx));
        }
    }

    [Theory]
    [InlineData("attacker.example", LanPort)]
    [InlineData("localhost", LanPort)]
    [InlineData("127.0.0.1", LanPort)]
    [InlineData("192.168.3.9", 47831)]  // porta diferente
    [InlineData("192.168.3.10", LanPort)] // outro IP
    public async Task InvalidHostIsBlocked(string host, int port)
    {
        using var fixture = new Fixture();
        var ctx = Request();
        ctx.Request.Host = new HostString(host, port);
        Assert.Equal(403, await Status(fixture.Lan, ctx));
        ctx = Request("POST");
        ctx.Request.Host = new HostString(host, port);
        ctx.Request.Headers["X-Central"] = "1";
        Assert.Equal(403, await Status(fixture.Lan, ctx));
    }

    [Fact]
    public async Task HostWithoutPortIsBlocked()
    {
        using var fixture = new Fixture();
        var ctx = Request();
        ctx.Request.Host = new HostString(LanIp);
        Assert.Equal(403, await Status(fixture.Lan, ctx));
    }

    [Theory]
    [InlineData("cross-site")]
    [InlineData("same-site")]   // inclui outra porta do mesmo IP
    [InlineData("unexpected")]
    [InlineData("")]
    public async Task CrossSiteFetchMetadataIsBlockedOnReadsAndWrites(string fetchSite)
    {
        using var fixture = new Fixture();
        var read = Request();
        read.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        Assert.Equal(403, await Status(fixture.Lan, read));
        var write = Request("POST");
        write.Request.Headers["Sec-Fetch-Site"] = fetchSite;
        write.Request.Headers["X-Central"] = "1";
        Assert.Equal(403, await Status(fixture.Lan, write));
    }

    [Theory]
    [InlineData("cross-site", "/", "document")]
    [InlineData("same-site", "/", "document")]
    [InlineData("cross-site", "/index.html", "document")]
    [InlineData("cross-site", "/", null)]
    public async Task ExternalLinkCanNavigateToInitialDocument(string site, string path, string? destination)
    {
        using var fixture = new Fixture();
        var ctx = Request("GET", path);
        ctx.Request.Headers["Sec-Fetch-Site"] = site;
        ctx.Request.Headers["Sec-Fetch-Mode"] = "navigate";
        if (destination is not null) ctx.Request.Headers["Sec-Fetch-Dest"] = destination;
        Assert.Equal(204, await Status(fixture.Lan, ctx));
    }

    [Theory]
    [InlineData("cross-site", "/api/profiles", "navigate", "document", "GET")]
    [InlineData("same-site", "/api/profiles", "navigate", "document", "GET")]
    [InlineData("cross-site", "/", "navigate", "iframe", "GET")]
    [InlineData("cross-site", "/", "no-cors", "document", "GET")]
    [InlineData("cross-site", "/", "navigate", "document", "POST")]
    public async Task ExternalRequestsCannotUseNavigationExceptionForOtherResources(
        string site, string path, string mode, string destination, string method)
    {
        using var fixture = new Fixture();
        var ctx = Request(method, path);
        ctx.Request.Headers["Sec-Fetch-Site"] = site;
        ctx.Request.Headers["Sec-Fetch-Mode"] = mode;
        ctx.Request.Headers["Sec-Fetch-Dest"] = destination;
        ctx.Request.Headers["X-Central"] = "1";
        Assert.Equal(403, await Status(fixture.Lan, ctx));
    }

    [Fact]
    public async Task FetchSiteNoneIsNotAcceptedForMutation()
    {
        using var fixture = new Fixture();
        var ctx = Request("POST");
        ctx.Request.Headers["Sec-Fetch-Site"] = "none";
        ctx.Request.Headers["X-Central"] = "1";
        Assert.Equal(403, await Status(fixture.Lan, ctx));
    }

    [Theory]
    [InlineData("POST", null)]
    [InlineData("POST", "")]
    [InlineData("POST", "0")]
    [InlineData("POST", "true")]
    [InlineData("PUT", null)]
    [InlineData("DELETE", null)]
    [InlineData("PATCH", null)]
    [InlineData("OPTIONS", null)] // preflight CORS nunca é atendido
    public async Task MutationWithoutValidXCentralIsBlocked(string method, string? header)
    {
        using var fixture = new Fixture();
        var ctx = Request(method);
        ctx.Request.Headers.Origin = LanOrigin;
        ctx.Request.Headers["Sec-Fetch-Site"] = "same-origin";
        if (header is not null) ctx.Request.Headers["X-Central"] = header;
        Assert.Equal(403, await Status(fixture.Lan, ctx));
        Assert.False(ctx.Response.Headers.ContainsKey("Access-Control-Allow-Origin"));
    }

    [Fact]
    public async Task NonHttpsAndPublicRemoteAreBlocked()
    {
        using var fixture = new Fixture();
        var http = Request();
        http.Request.Scheme = "http";
        Assert.Equal(403, await Status(fixture.Lan, http));
        foreach (var remote in new[] { "8.8.8.8", "127.0.0.1", "169.254.1.1" })
        {
            var ctx = Request();
            ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote);
            Assert.Equal(403, await Status(fixture.Lan, ctx));
        }
        var none = Request();
        none.Connection.RemoteIpAddress = null;
        Assert.Equal(403, await Status(fixture.Lan, none));
    }

    [Fact]
    public async Task BlockedRequestsNeverReachTheApplication()
    {
        using var fixture = new Fixture();
        var reached = false;
        var ctx = Request("POST");
        ctx.Request.Headers.Origin = "https://evil.example";
        ctx.Request.Headers["X-Central"] = "1";
        await fixture.Lan.HandleAsync(ctx, _ => { reached = true; return Task.CompletedTask; });
        Assert.False(reached);
        Assert.Equal(403, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task OldLoginRouteAndCookieHaveNoSpecialMeaning()
    {
        using var fixture = new Fixture();
        // Rota antiga de login não existe mais: GET passa como qualquer outra (o app decide), POST exige X-Central.
        var get = Request("GET", "/_lan/login");
        Assert.Equal(204, await Status(fixture.Lan, get));
        Assert.False(get.Response.Headers.ContainsKey("Set-Cookie"));
        var post = Request("POST", "/_lan/login");
        post.Request.Headers.Origin = LanOrigin;
        Assert.Equal(403, await Status(fixture.Lan, post));
        // Cookie de sessão antigo é ignorado: não é necessário nem concede nada além do que já é público na LAN.
        var stale = Request();
        stale.Request.Headers.Cookie = "central_lan=qualquer";
        Assert.Equal(204, await Status(fixture.Lan, stale));
    }

    // ---- Inicialização, certificado e arquivos ----

    [Fact]
    public void CreateDoesNotCreateReadOrTouchPasswordFile()
    {
        using var fixture = new Fixture();
        Assert.False(File.Exists(Path.Combine(fixture.Dir, "lan-password.txt")));
        Assert.Equal(new[] { "lan-192-168-3-9.pfx" }, Directory.GetFiles(fixture.Dir).Select(Path.GetFileName).ToArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData("curta")]
    [InlineData("senha-antiga-valida-123456")]
    public void LegacyPasswordFileIsIgnoredAndLeftUntouched(string content)
    {
        var dir = Path.Combine(Path.GetTempPath(), "opportunity-lan-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var legacy = Path.Combine(dir, "lan-password.txt");
            File.WriteAllText(legacy, content);
            var before = File.GetLastWriteTimeUtc(legacy);
            var lan = LanAccess.Create(dir, LanIp, LanPort);
            lan.Certificate.Dispose();
            Assert.Equal(content, File.ReadAllText(legacy));
            Assert.Equal(before, File.GetLastWriteTimeUtc(legacy));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void PersistentCertificateIsReusedAcrossRestarts()
    {
        using var fixture = new Fixture();
        var pfx = Path.Combine(fixture.Dir, "lan-192-168-3-9.pfx");
        var bytes = File.ReadAllBytes(pfx);
        var thumbprint = fixture.Lan.Certificate.Thumbprint;
        var again = LanAccess.Create(fixture.Dir, LanIp, LanPort);
        try
        {
            Assert.Equal(thumbprint, again.Certificate.Thumbprint);
            Assert.Equal(bytes, File.ReadAllBytes(pfx));
            Assert.True(again.Certificate.HasPrivateKey);
        }
        finally { again.Certificate.Dispose(); }
    }

    [Theory]
    [InlineData("0.0.0.0")]
    [InlineData("127.0.0.1")]
    [InlineData("8.8.8.8")]
    [InlineData("::1")]
    [InlineData("não-é-ip")]
    public void CreateRefusesNonPrivateOrInvalidAddress(string ip)
    {
        var dir = Path.Combine(Path.GetTempPath(), "opportunity-lan-test-" + Guid.NewGuid().ToString("N"));
        try { Assert.Throws<InvalidOperationException>(() => LanAccess.Create(dir, ip, LanPort)); }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true); }
    }

    [Theory]
    [InlineData("0.0.0.0", false)]
    [InlineData("127.0.0.1", false)]
    [InlineData("8.8.8.8", false)]
    [InlineData("192.168.3.9", true)]
    [InlineData("10.0.0.2", true)]
    [InlineData("172.31.1.1", true)]
    public void OnlyPrivateIpIsAllowed(string ip, bool expected) => Assert.Equal(expected, LanAccess.IsPrivateAddress(IPAddress.Parse(ip)));

    [Fact]
    public void UnavailableAddressAndOccupiedPortAreDetected()
    {
        Assert.False(LanAccess.IsAddressAvailable(IPAddress.Parse("10.254.253.252")));
        using var socket = new TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        int port = ((IPEndPoint)socket.LocalEndpoint).Port;
        Assert.False(LanAccess.IsPortAvailable(IPAddress.Loopback, port));
    }

    // ---- Requisições reais (Kestrel + HTTPS + HttpClient) ----

    static IPAddress? LocalPrivateAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(a => a.OperationalStatus == OperationalStatus.Up && a.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .SelectMany(a => a.GetIPProperties().UnicastAddresses)
        .Select(u => u.Address)
        .FirstOrDefault(LanAccess.IsPrivateAddress);

    static int FreePort(IPAddress address)
    {
        using var l = new TcpListener(address, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    /// <summary>
    /// Sobe um Kestrel HTTPS real no IP privado desta máquina, com o mesmo encadeamento de Program.cs (middleware LAN antes do app),
    /// e exercita com HttpClient. Se a máquina não tiver IPv4 privado ativo, não há onde ligar a porta e o teste termina sem verificar.
    /// </summary>
    [Fact]
    public async Task RealHttpsRequestsFollowTheSamePolicy()
    {
        var address = LocalPrivateAddress();
        if (address is null) return;
        var port = FreePort(address);
        var dir = Path.Combine(Path.GetTempPath(), "opportunity-lan-test-" + Guid.NewGuid().ToString("N"));
        var lan = LanAccess.Create(dir, address.ToString(), port);
        var builder = WebApplication.CreateBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(o => o.Listen(address, port, e => e.UseHttps(lan.Certificate)));
        var app = builder.Build();
        var writes = 0;
        app.Use((HttpContext ctx, RequestDelegate next) => lan.IsLanRequest(ctx) ? lan.HandleAsync(ctx, next) : next(ctx));
        app.MapGet("/", () => "pagina");
        app.MapGet("/api/profiles", () => Results.Json(new[] { "perfil" }));
        app.MapPost("/api/profiles", () => { Interlocked.Increment(ref writes); return Results.Json(new { ok = true }); });
        await app.StartAsync();
        try
        {
            using var handler = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, cert, _, _) => cert?.Thumbprint == lan.Certificate.Thumbprint };
            using var http = new HttpClient(handler);
            var origin = $"https://{address}:{port}";

            Assert.Equal("pagina", await http.GetStringAsync(origin + "/"));
            Assert.Contains("perfil", await http.GetStringAsync(origin + "/api/profiles"));

            HttpRequestMessage Post(Action<HttpRequestMessage>? tweak = null)
            {
                var m = new HttpRequestMessage(HttpMethod.Post, origin + "/api/profiles") { Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json") };
                m.Headers.TryAddWithoutValidation("X-Central", "1");
                tweak?.Invoke(m);
                return m;
            }

            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post(m => { m.Headers.Add("Origin", origin); m.Headers.Add("Sec-Fetch-Site", "same-origin"); }))).StatusCode);
            Assert.Equal(1, writes);
            Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(Post())).StatusCode); // sem Origin/Sec-Fetch-Site
            Assert.Equal(2, writes);

            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(m => m.Headers.Add("Origin", "https://evil.example")))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(m => m.Headers.Add("Sec-Fetch-Site", "cross-site")))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(m => m.Headers.Remove("X-Central")))).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await http.SendAsync(Post(m => m.Headers.Host = "attacker.example:" + port))).StatusCode);
            var preflight = new HttpRequestMessage(HttpMethod.Options, origin + "/api/profiles");
            preflight.Headers.Add("Origin", "https://evil.example");
            preflight.Headers.Add("Access-Control-Request-Method", "POST");
            preflight.Headers.Add("Access-Control-Request-Headers", "x-central");
            var pre = await http.SendAsync(preflight);
            Assert.Equal(HttpStatusCode.Forbidden, pre.StatusCode);
            Assert.False(pre.Headers.Contains("Access-Control-Allow-Origin"));
            Assert.Equal(2, writes); // nenhum bloqueio chegou ao aplicativo
        }
        finally
        {
            await app.StopAsync();
            await app.DisposeAsync();
            lan.Certificate.Dispose();
            Directory.Delete(dir, recursive: true);
        }
    }
}
