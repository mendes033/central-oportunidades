using System.Text.Json;
using Opportunity.Core;

namespace Opportunity.Api;

/// <summary>
/// Protege contra DNS rebinding e requisições de outras origens:
/// Host precisa ser loopback; mutações exigem X-Central: 1 (força preflight CORS, que o servidor nunca autoriza)
/// e, se houver Origin, ele precisa ser a própria origem local.
/// </summary>
public sealed class LocalOnlyMiddleware
{
    static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "127.0.0.1", "localhost", "[::1]", "::1" };
    readonly RequestDelegate _next;
    public LocalOnlyMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext ctx)
    {
        var req = ctx.Request;
        if (!Hosts.Contains(req.Host.Host)) { await Deny(ctx, "host_invalido", "Host não permitido."); return; }

        if (req.Headers.TryGetValue("Sec-Fetch-Site", out var site) && site == "cross-site")
        { await Deny(ctx, "origem_externa", "Requisição de origem externa bloqueada."); return; }

        bool mutating = !(HttpMethods.IsGet(req.Method) || HttpMethods.IsHead(req.Method));
        if (mutating)
        {
            if (req.Headers["X-Central"] != "1") { await Deny(ctx, "cabecalho_ausente", "Cabeçalho X-Central ausente."); return; }
            if (req.Headers.TryGetValue("Origin", out var origin) && !SameLocalOrigin(origin.ToString(), req))
            { await Deny(ctx, "origem_externa", "Origem não permitida."); return; }
        }

        ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
        ctx.Response.Headers["X-Frame-Options"] = "DENY";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        ctx.Response.Headers["Cross-Origin-Resource-Policy"] = "same-origin";
        // Respostas da API contêm dados pessoais (perfis, anúncios, preços): nada de cache de navegador/proxy.
        if (req.Path.StartsWithSegments("/api")) ctx.Response.Headers["Cache-Control"] = "no-store";
        ctx.Response.Headers["Content-Security-Policy"] =
            "default-src 'self'; img-src 'self' data: https:; style-src 'self' 'unsafe-inline'; script-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'self'";
        await _next(ctx);
    }

    static bool SameLocalOrigin(string origin, HttpRequest req)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var u)) return false;
        if (!Hosts.Contains(u.Host)) return false;
        int port = req.Host.Port ?? (req.IsHttps ? 443 : 80);
        return u.Port == port && u.Scheme == req.Scheme;
    }

    static Task Deny(HttpContext ctx, string code, string message)
    {
        ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
        ctx.Response.ContentType = "application/json";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new { error = new { code, message } }));
    }
}

public sealed class ErrorMiddleware
{
    readonly RequestDelegate _next; readonly ILogger<ErrorMiddleware> _log;
    public ErrorMiddleware(RequestDelegate next, ILogger<ErrorMiddleware> log) { _next = next; _log = log; }

    public async Task InvokeAsync(HttpContext ctx)
    {
        try { await _next(ctx); }
        catch (ApiException ex) { await Write(ctx, ex.Status, ex.Code, ex.Message); }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        { await Write(ctx, 413, "corpo_grande", "Corpo da requisição grande demais (máx. 1 MB)."); }
        catch (BadHttpRequestException) { await Write(ctx, 400, "requisicao_invalida", "Corpo da requisição inválido."); }
        catch (JsonException) { await Write(ctx, 400, "json_invalido", "JSON inválido."); }
        catch (OperationCanceledException) when (ctx.RequestAborted.IsCancellationRequested) { /* cliente desconectou */ }
        catch (Exception ex)
        {
            _log.LogError(ex, "Erro não tratado em {Path}", Text.Clean(ctx.Request.Path.Value, 200));
            await Write(ctx, 500, "erro_interno", "Erro interno. Veja o log local.");
        }
    }

    static Task Write(HttpContext ctx, int status, string code, string message)
    {
        if (ctx.Response.HasStarted) return Task.CompletedTask;
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        return ctx.Response.WriteAsync(JsonSerializer.Serialize(new { error = new { code, message } }));
    }
}

public sealed class ApiException : Exception
{
    public int Status { get; }
    public string Code { get; }
    public ApiException(int status, string code, string message) : base(message) { Status = status; Code = code; }
}

/// <summary>Log em arquivo (somente Warning+), sem segredos: mensagens vêm do código, nunca de payloads.</summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    readonly string _dir; readonly object _lock = new();
    public FileLoggerProvider(string dir) { _dir = Path.GetFullPath(dir); Directory.CreateDirectory(_dir); }
    public ILogger CreateLogger(string categoryName) => new FileLogger(this, categoryName);
    public void Dispose() { }

    void Write(string line)
    {
        lock (_lock)
        {
            try { File.AppendAllText(Path.Combine(_dir, $"central-{DateTime.UtcNow:yyyyMMdd}.log"), line + Environment.NewLine); }
            catch (IOException) { /* log é best-effort */ }
        }
    }

    sealed class FileLogger : ILogger
    {
        readonly FileLoggerProvider _p; readonly string _cat;
        public FileLogger(FileLoggerProvider p, string cat) { _p = p; _cat = cat; }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => level >= LogLevel.Warning;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? ex, Func<TState, Exception?, string> fmt)
        {
            if (!IsEnabled(level)) return;
            // Defesa em profundidade: mesmo que uma mensagem de exceção carregue uma chave, ela não vai para o arquivo; uma linha por evento.
            var line = $"{DateTime.UtcNow:O} [{level}] {_cat}: {fmt(state, ex)}{(ex is null ? "" : " | " + ex.GetType().Name + ": " + ex.Message)}";
            _p.Write(Text.Clean(Redact.Secrets(line).Replace('\n', ' ').Replace('\r', ' '), 4000));
        }
    }
}
