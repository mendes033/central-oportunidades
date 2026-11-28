using System.Net;
using System.Text;
using Microsoft.AspNetCore.Http;
using Opportunity.Api;
using Xunit;

namespace Opportunity.Tests;

public class LanAccessTests
{
    sealed class Fixture : IDisposable
    {
        readonly string _dir = Path.Combine(Path.GetTempPath(), "opportunity-lan-test-" + Guid.NewGuid().ToString("N"));
        public LanAccess Lan { get; }
        public string Password { get; }
        public string PasswordPath => Path.Combine(_dir, "lan-password.txt");
        public Fixture()
        {
            Lan = LanAccess.Create(_dir, "192.168.3.9", 47832);
            Password = File.ReadAllText(PasswordPath);
        }
        public void Dispose()
        {
            Lan.Certificate.Dispose();
            Directory.Delete(_dir, recursive: true);
        }
    }

    static DefaultHttpContext Request(string method = "GET", string path = "/api/profiles")
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.LocalPort = 47832;
        ctx.Connection.RemoteIpAddress = IPAddress.Parse("192.168.3.10");
        ctx.Request.Scheme = "https";
        ctx.Request.Host = new HostString("192.168.3.9", 47832);
        ctx.Request.Method = method;
        ctx.Request.Path = path;
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    static async Task Run(LanAccess lan, HttpContext ctx)
    {
        await lan.HandleAsync(ctx, c => { c.Response.StatusCode = 204; return Task.CompletedTask; });
    }

    static async Task<DefaultHttpContext> Login(LanAccess lan, string password)
    {
        var ctx = Request("POST", "/_lan/login");
        ctx.Request.Headers.Origin = "https://192.168.3.9:47832";
        ctx.Request.ContentType = "application/x-www-form-urlencoded";
        var body = Encoding.UTF8.GetBytes("password=" + Uri.EscapeDataString(password));
        ctx.Request.Body = new MemoryStream(body);
        ctx.Request.ContentLength = body.Length;
        await Run(lan, ctx);
        return ctx;
    }

    static string SessionCookie(HttpContext login) => login.Response.Headers.SetCookie.ToString().Split(';')[0];

    static async Task<int> StatusWithSession(LanAccess lan, string cookie)
    {
        var ctx = Request();
        ctx.Request.Headers.Cookie = cookie;
        await Run(lan, ctx);
        return ctx.Response.StatusCode;
    }

    [Fact]
    public async Task ChangedPasswordFileWorksWithoutRestartAndOldPasswordStops()
    {
        using var fixture = new Fixture();
        var oldPassword = fixture.Password;
        File.WriteAllText(fixture.PasswordPath, "minhasenha\n");
        Assert.Equal(401, (await Login(fixture.Lan, oldPassword)).Response.StatusCode);
        Assert.Equal(302, (await Login(fixture.Lan, "minhasenha")).Response.StatusCode);
    }

    [Fact]
    public async Task PasswordChangeInvalidatesPreviousSessions()
    {
        using var fixture = new Fixture();
        var oldCookie = SessionCookie(await Login(fixture.Lan, fixture.Password));
        Assert.Equal(204, await StatusWithSession(fixture.Lan, oldCookie));
        File.WriteAllText(fixture.PasswordPath, "outra-senha");
        Assert.Equal(401, await StatusWithSession(fixture.Lan, oldCookie));
        var newCookie = SessionCookie(await Login(fixture.Lan, "outra-senha"));
        Assert.NotEqual(oldCookie, newCookie);
        Assert.Equal(204, await StatusWithSession(fixture.Lan, newCookie));
        Assert.Equal(401, await StatusWithSession(fixture.Lan, oldCookie));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \r\n")]
    [InlineData("1234567")]
    [InlineData("MISSING")]
    [InlineData("TOO-LONG")]
    public async Task InvalidPasswordFileFailsClosed(string content)
    {
        using var fixture = new Fixture();
        var cookie = SessionCookie(await Login(fixture.Lan, fixture.Password));
        Assert.Equal(204, await StatusWithSession(fixture.Lan, cookie));
        if (content == "MISSING") File.Delete(fixture.PasswordPath);
        else File.WriteAllText(fixture.PasswordPath, content == "TOO-LONG" ? new string('a', 129) : content);
        // A própria senha escrita no arquivo (quando existe) não pode autenticar.
        var attempt = content == "MISSING" ? fixture.Password : content.Trim();
        Assert.Equal(401, (await Login(fixture.Lan, attempt)).Response.StatusCode);
        Assert.Equal(401, await StatusWithSession(fixture.Lan, cookie));
    }

    [Fact]
    public async Task EightCharacterPasswordIsAccepted()
    {
        using var fixture = new Fixture();
        File.WriteAllText(fixture.PasswordPath, "12345678");
        Assert.Equal(302, (await Login(fixture.Lan, "12345678")).Response.StatusCode);
    }

    [Theory]
    [InlineData("12345678", true)]
    [InlineData("1234567", false)]
    public void StartupAcceptsOnlyValidExistingPassword(string password, bool valid)
    {
        var dir = Path.Combine(Path.GetTempPath(), "opportunity-lan-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "lan-password.txt"), password);
            if (valid) LanAccess.Create(dir, "192.168.3.9", 47832).Certificate.Dispose();
            else Assert.Throws<InvalidOperationException>(() => LanAccess.Create(dir, "192.168.3.9", 47832));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void GeneratedInitialPasswordRemainsStrong()
    {
        using var fixture = new Fixture();
        Assert.True(fixture.Password.Length >= 32);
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
        using var socket = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        socket.Start();
        int port = ((IPEndPoint)socket.LocalEndpoint).Port;
        Assert.False(LanAccess.IsPortAvailable(IPAddress.Loopback, port));
    }

    [Fact]
    public async Task UnauthenticatedApiAndSpoofedHostAreDenied()
    {
        using var fixture = new Fixture();
        var lan = fixture.Lan;
        var ctx = Request();
        await Run(lan, ctx);
        Assert.Equal(401, ctx.Response.StatusCode);
        ctx = Request();
        ctx.Request.Host = new HostString("attacker.example", 47832);
        await Run(lan, ctx);
        Assert.Equal(403, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task LoginCreatesSecureSessionAndMutationRequiresMatchingOriginAndHeader()
    {
        using var fixture = new Fixture();
        var lan = fixture.Lan;
        var password = fixture.Password;
        var login = Request("POST", "/_lan/login");
        login.Request.Headers.Origin = "https://192.168.3.9:47832";
        login.Request.ContentType = "application/x-www-form-urlencoded";
        var encoded = Encoding.UTF8.GetBytes("password=" + password);
        login.Request.Body = new MemoryStream(encoded);
        login.Request.ContentLength = encoded.Length;
        await Run(lan, login);
        Assert.Equal(302, login.Response.StatusCode);
        var cookie = login.Response.Headers.SetCookie.ToString();
        Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=strict", cookie, StringComparison.OrdinalIgnoreCase);
        var token = cookie.Split(';')[0];

        var get = Request();
        get.Request.Headers.Cookie = token;
        await Run(lan, get);
        Assert.Equal(204, get.Response.StatusCode);
        var evil = Request("POST");
        evil.Request.Headers.Cookie = token;
        evil.Request.Headers.Origin = "https://evil.example";
        evil.Request.Headers["X-Central"] = "1";
        await Run(lan, evil);
        Assert.Equal(403, evil.Response.StatusCode);
        var missingHeader = Request("POST");
        missingHeader.Request.Headers.Cookie = token;
        missingHeader.Request.Headers.Origin = "https://192.168.3.9:47832";
        await Run(lan, missingHeader);
        Assert.Equal(403, missingHeader.Response.StatusCode);
        var good = Request("POST");
        good.Request.Headers.Cookie = token;
        good.Request.Headers.Origin = "https://192.168.3.9:47832";
        good.Request.Headers["X-Central"] = "1";
        await Run(lan, good);
        Assert.Equal(204, good.Response.StatusCode);
    }

    [Fact]
    public async Task FailedLoginsAreLimited()
    {
        using var fixture = new Fixture();
        var lan = fixture.Lan;
        for (int i = 0; i < 6; i++)
        {
            var ctx = Request("POST", "/_lan/login");
            ctx.Request.Headers.Origin = "https://192.168.3.9:47832";
            ctx.Request.ContentType = "application/x-www-form-urlencoded";
            var body = Encoding.UTF8.GetBytes("password=incorrect");
            ctx.Request.Body = new MemoryStream(body);
            ctx.Request.ContentLength = body.Length;
            await Run(lan, ctx);
            Assert.Equal(i < 5 ? 401 : 403, ctx.Response.StatusCode);
        }
    }
}
