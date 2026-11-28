using System.Collections.Concurrent;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Opportunity.Core;

namespace Opportunity.Infrastructure;

/// <summary>Limita chamadas a um serviço público (política: 1 req/s) de forma assíncrona e global.</summary>
public sealed class RateGate
{
    readonly SemaphoreSlim _lock = new(1, 1);
    DateTime _last = DateTime.MinValue;
    readonly TimeSpan _gap;
    public RateGate(TimeSpan gap) => _gap = gap;

    public async Task WaitAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var wait = _last + _gap - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            _last = DateTime.UtcNow;
        }
        finally { _lock.Release(); }
    }
}

/// <summary>Recuo após 429/403 de serviço público: evita insistir e piorar o bloqueio (honra Retry-After, 5 min no máximo).</summary>
public sealed class Backoff
{
    DateTime _until = DateTime.MinValue;
    public bool Active => DateTime.UtcNow < _until;
    public void Set(HttpResponseMessage r)
    {
        var secs = 60.0;
        if (r.Headers.RetryAfter?.Delta is { } d) secs = d.TotalSeconds;
        _until = DateTime.UtcNow.AddSeconds(Math.Clamp(secs, 30, 300));
    }
}

public static class Http
{
    public const string FallbackUserAgent = "central-oportunidades-local/0.1";

    /// <summary>GET com User-Agent genérico garantido (Nominatim responde 403 sem UA), sem dados pessoais.</summary>
    public static Task<HttpResponseMessage> GetAsync(HttpClient c, string url, CancellationToken ct)
    {
        var msg = new HttpRequestMessage(HttpMethod.Get, url);
        if (!msg.Headers.UserAgent.Any() && !c.DefaultRequestHeaders.UserAgent.Any()) msg.Headers.UserAgent.ParseAdd(FallbackUserAgent);
        return c.SendAsync(msg, ct);
    }
}

public sealed record GeoResult(string Label, double Lat, double Lon);

public interface IGeocoder { Task<List<GeoResult>> SearchAsync(string query, CancellationToken ct); }

public interface IRouteService { Task<(double DistanceKm, double DurationMin)?> DriveAsync(GeoPoint a, GeoPoint b, CancellationToken ct); }

public interface IReferenceSearch
{
    /// <summary>Busca preços de referência. Falha = lista vazia + erro (uso parcial permitido).</summary>
    Task<(List<ReferencePrice> Refs, string? Error)> FindAsync(string query, CancellationToken ct);
}

/// <summary>Nominatim (OSM). Política: 1 req/s, User-Agent identificável sem dados pessoais, cache, sem autocomplete.</summary>
public sealed class NominatimGeocoder : IGeocoder
{
    static readonly RateGate Gate = new(TimeSpan.FromMilliseconds(1100));
    readonly Backoff Blocked = new();
    static readonly ConcurrentDictionary<string, List<GeoResult>> Cache = new();
    readonly IHttpClientFactory _http;
    public NominatimGeocoder(IHttpClientFactory http) => _http = http;

    public async Task<List<GeoResult>> SearchAsync(string query, CancellationToken ct)
    {
        var q = Text.Clean(query, 200);
        if (q.Length < 3) return [];
        var key = q.ToLowerInvariant();
        if (Cache.TryGetValue(key, out var hit)) return hit;
        if (Blocked.Active) return [];
        await Gate.WaitAsync(ct);
        var url = "https://nominatim.openstreetmap.org/search?format=jsonv2&limit=5&countrycodes=br&q=" + Uri.EscapeDataString(q);
        try
        {
            using var resp = await Http.GetAsync(_http.CreateClient("geo"), url, ct);
            if (resp.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.Forbidden) Blocked.Set(resp);
            if (!resp.IsSuccessStatusCode) return [];
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            var list = new List<GeoResult>();
            foreach (var e in doc.RootElement.EnumerateArray().Take(5))
            {
                // lat/lon vêm como string no Nominatim.
                if (double.TryParse(e.GetProperty("lat").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) &&
                    double.TryParse(e.GetProperty("lon").GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) &&
                    new GeoPoint(lat, lon).IsValid)
                    list.Add(new GeoResult(Text.Clean(e.GetProperty("display_name").GetString(), 200), lat, lon));
            }
            if (Cache.Count < 500) Cache[key] = list;
            return list;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return [];
        }
    }
}

/// <summary>
/// OSRM demo (router.project-osrm.org): 1 req/s, sem garantias. Falha => chamador usa linha reta rotulada.
/// Teste ao vivo (2026-11-27): o servidor responde code "Ok" mesmo quando o ponto está longe de qualquer via
/// (ele "gruda" no ponto mais próximo; waypoints[].distance traz esse deslocamento em metros). Acima de
/// MaxSnapMeters a rota é descartada, para não apresentar como rota real algo que partiu de outro lugar.
/// </summary>
public sealed class OsrmRouteService : IRouteService
{
    public const double MaxSnapMeters = 5000;
    static readonly RateGate Gate = new(TimeSpan.FromMilliseconds(1100));
    readonly Backoff Blocked = new();
    static readonly ConcurrentDictionary<string, (double, double)?> Cache = new();
    readonly IHttpClientFactory _http;
    public OsrmRouteService(IHttpClientFactory http) => _http = http;

    public async Task<(double DistanceKm, double DurationMin)?> DriveAsync(GeoPoint a, GeoPoint b, CancellationToken ct)
    {
        if (!a.IsValid || !b.IsValid) return null;
        string F(double d) => Math.Round(d, 4).ToString("0.0000", CultureInfo.InvariantCulture);
        // OSRM usa longitude primeiro.
        var path = $"{F(a.Lon)},{F(a.Lat)};{F(b.Lon)},{F(b.Lat)}";
        if (Cache.TryGetValue(path, out var hit)) return hit;
        if (Blocked.Active) return null;
        await Gate.WaitAsync(ct);
        try
        {
            using var resp = await Http.GetAsync(_http.CreateClient("geo"), $"https://router.project-osrm.org/route/v1/driving/{path}?overview=false", ct);
            if (resp.StatusCode is System.Net.HttpStatusCode.TooManyRequests or System.Net.HttpStatusCode.Forbidden) Blocked.Set(resp);
            if (!resp.IsSuccessStatusCode) return null;
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
            if (doc.RootElement.GetProperty("code").GetString() != "Ok") return null; // NoRoute, InvalidQuery, etc.
            if (doc.RootElement.TryGetProperty("waypoints", out var wps) && wps.ValueKind == JsonValueKind.Array)
                foreach (var w in wps.EnumerateArray())
                    if (w.TryGetProperty("distance", out var sd) && sd.ValueKind == JsonValueKind.Number && sd.GetDouble() > MaxSnapMeters) return null;
            var route = doc.RootElement.GetProperty("routes")[0];
            var km = route.GetProperty("distance").GetDouble() / 1000.0;
            var min = route.GetProperty("duration").GetDouble() / 60.0;
            if (!double.IsFinite(km) || !double.IsFinite(min) || km < 0 || min < 0) return null;
            (double, double)? r = (km, min);
            if (Cache.Count < 500) Cache[path] = r;
            return r;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            return null;
        }
    }
}

public sealed class TravelService
{
    readonly IGeocoder _geo; readonly IRouteService _route;
    public TravelService(IGeocoder geo, IRouteService route) { _geo = geo; _route = route; }

    public async Task<TravelCost> ComputeAsync(OriginDto? origin, string? listingLocation, TravelSettingsDto s, CancellationToken ct)
    {
        if (origin is null) return Travel.Unknown("Origem não configurada.");
        var o = new GeoPoint(origin.Lat, origin.Lon);
        if (!o.IsValid) return Travel.Unknown("Origem com coordenadas inválidas.");
        if (string.IsNullOrWhiteSpace(listingLocation)) return Travel.Unknown("Anúncio sem localização.");
        if (s.ConsumptionKmPerL <= 0 || s.FuelPricePerL < 0) return Travel.Unknown("Consumo deve ser positivo e preço do combustível não negativo.");

        var found = await _geo.SearchAsync(listingLocation, ct);
        if (found.Count == 0) return Travel.Unknown("Localização do anúncio não encontrada.");
        var d = new GeoPoint(found[0].Lat, found[0].Lon);
        var spread = found.Skip(1).Select(f => Travel.HaversineKm(d, new GeoPoint(f.Lat, f.Lon))).DefaultIfEmpty(0).Max();
        string ambiguity = found.Count == 1 ? " Destino aproximado ao centro do local informado."
            : spread > 50 ? $" Localização muito ambígua (há resultados a até {spread:0} km do escolhido): usado o primeiro, o destino pode estar errado; informe cidade e UF."
            : " Localização ambígua: usado o primeiro resultado (centro do local).";

        var r = await _route.DriveAsync(o, d, ct);
        TravelCost t;
        if (r is { } rr) t = Travel.Cost(rr.DistanceKm, rr.DurationMin, TravelMethod.Route, s.ConsumptionKmPerL, s.FuelPricePerL, s.RoundTrip);
        else t = Travel.Cost(Travel.HaversineKm(o, d), null, TravelMethod.StraightLine, s.ConsumptionKmPerL, s.FuelPricePerL, s.RoundTrip);
        return t with { Note = (t.Note ?? "") + ambiguity };
    }
}

/// <summary>
/// Extração conservadora de UM preço em reais a partir de título+trecho. Na dúvida devolve null (referência descartada):
/// mais de um valor distinto (faixa, "de R$ X por R$ Y", vários produtos), parcelado (12x de), "a partir de", entrada,
/// desconto/frete/cupom/juros, valor mensal e formatos que não são o brasileiro (R$ 12.34, R$ 1.2345).
/// </summary>
public static class ReferencePricing
{
    static readonly Regex Price = new(@"R\$\s*(?:\d{1,3}(?:\.\d{3})+(?:,\d{1,2})?|\d+(?:,\d{1,2})?)(?![\d]|[.,]\d)", RegexOptions.Compiled);
    static readonly Regex Before = new(
        @"(?:\d\s*x\s*(?:de\s*)?|\bparcel\w*[^R]{0,15}|\ba\s+partir\s+de\s*|\bdesde\s*|\bat[eé]\s*|\bentrada\w*[^R]{0,10}|\bdesconto\w*[^R]{0,12}|\bfrete[^R]{0,12}|\bcupom[^R]{0,12}|\bcashback[^R]{0,12}|\bjuros[^R]{0,12}|\btaxa[^R]{0,12})$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex After = new(@"^\s*(?:/\s*m[eê]s|por\s+m[eê]s|ao\s+m[eê]s|mensais?|(?:[-–—]|a|at[eé]|e|ou)\s*(?:R\$\s*)?\d)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex Used = new(@"seminov|usad[oa]|\bused\b|recondicion", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex New = new(@"\bnov[oa]s?\b|lacrad|brand\s+new", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static decimal? Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var ms = Price.Matches(text);
        if (ms.Count == 0) return null;
        var values = new HashSet<decimal>();
        foreach (Match m in ms)
        {
            var v = PriceParser.FirstBrl(m.Value);
            if (v is null) return null;
            values.Add(v.Value);
            if (values.Count > 1) return null;
            var before = text[Math.Max(0, m.Index - 30)..m.Index];
            var after = text[(m.Index + m.Length)..Math.Min(text.Length, m.Index + m.Length + 20)];
            if (Before.IsMatch(before) || After.IsMatch(after)) return null;
        }
        return values.Single();
    }

    /// <summary>Novo/usado só quando o texto não mistura os dois (ex.: "novos e usados" = desconhecido).</summary>
    public static ItemCondition Condition(string? text)
    {
        var u = Used.IsMatch(text ?? ""); var n = New.IsMatch(text ?? "");
        return u && n ? ItemCondition.Unknown : u ? ItemCondition.Used : n ? ItemCondition.New : ItemCondition.Unknown;
    }
}

/// <summary>Tavily Search. Só aceita resultados que tragam preço em R$ no título/trecho; nada é inferido por IA.</summary>
public sealed class TavilyReferenceSearch : IReferenceSearch
{
    readonly IHttpClientFactory _http; readonly ISecretVault _vault; readonly Func<string> _provider;
    public TavilyReferenceSearch(IHttpClientFactory http, ISecretVault vault, Func<string> provider) { _http = http; _vault = vault; _provider = provider; }

    /// <summary>Tavily: 401 chave, 429 limite (Retry-After), 432 limite da chave/plano, 433 limite pay-as-you-go; corpo {"detail":{"error":"..."}}.</summary>
    static string SearchError(System.Net.HttpStatusCode status, string body, string? retryAfter)
    {
        string detail = "sem detalhe";
        try { using var d = JsonDocument.Parse(body); detail = Text.Clean(d.RootElement.GetProperty("detail").GetProperty("error").GetString(), 150); }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException) { /* corpo fora do padrão */ }
        var hint = (int)status switch
        {
            401 => "chave de pesquisa inválida ou ausente",
            429 => "limite de requisições" + (string.IsNullOrWhiteSpace(retryAfter) ? "" : $" (aguarde {Text.Clean(retryAfter, 10)} s)"),
            432 => "limite da chave/plano esgotado",
            433 => "limite pay-as-you-go esgotado",
            >= 500 => "instabilidade do provedor",
            _ => "requisição rejeitada",
        };
        return $"Pesquisa respondeu HTTP {(int)status} ({hint}): {detail}";
    }

    public async Task<(List<ReferencePrice> Refs, string? Error)> FindAsync(string query, CancellationToken ct)
    {
        if (_provider() != "tavily") return ([], "Pesquisa de referências desativada nas configurações.");
        var key = _vault.Get("search");
        if (key is null) return ([], "Chave do provedor de pesquisa não configurada.");
        var body = JsonSerializer.Serialize(new { query = Text.Clean(query, 300), max_results = 8, search_depth = "basic" });
        using var msg = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        msg.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var resp = await _http.CreateClient("search").SendAsync(msg, ct);
            var raw = await resp.Content.ReadAsStringAsync(ct);
            if (!resp.IsSuccessStatusCode) return ([], SearchError(resp.StatusCode, raw, ApiErrors.RetryAfter(resp)));
            using var doc = JsonDocument.Parse(raw);
            var now = DateTimeOffset.UtcNow;
            var refs = new List<ReferencePrice>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in doc.RootElement.GetProperty("results").EnumerateArray().Take(10))
            {
                var url = e.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                if (!SafeUrl.TryHttp(url, out var uri) || !seen.Add(uri.ToString())) continue;
                var title = Text.Clean(e.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : "", 200);
                var content = Text.Clean(e.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : "", 600);
                var price = ReferencePricing.Extract(title + " " + content);
                if (price is null) continue; // sem preço claro e único em R$: descartada, nada é inferido
                refs.Add(new ReferencePrice(title, uri.ToString(), price.Value, ReferencePricing.Condition(title + " " + content), now, uri.Host,
                    content.Length > 160 ? content[..160] : content));
            }
            return (refs, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return ([], "Falha na pesquisa de referências: " + Text.Clean(ex.Message, 120));
        }
    }
}

public sealed record SourceInfo(string Id, string Label, string Feasibility, string Mode, string Note, string? SearchUrlTemplate);

/// <summary>Estado de viabilidade das fontes conforme docs/research/fontes-de-anuncios.md (2026-11-27).</summary>
public static class SourceCatalog
{
    public static readonly IReadOnlyList<SourceInfo> All =
    [
        new("manual", "Importação manual", "viable", "Você cola os dados do anúncio que abriu",
            "Sem acesso automatizado: você cola URL, título, preço e descrição. Sem restrições de termos.", null),
        new("olx", "OLX", "limited", "Busca na web + importação manual",
            "Busca anúncios públicos indexados com Tavily e lê a página de cada anúncio (até 8 por execução; cada leitura consome créditos do seu Tavily). Não acessa login nem contorna bloqueios. A cobertura é parcial e pode estar desatualizada: o preço encontrado deve ser confirmado no anúncio.",
            "https://www.olx.com.br/brasil?q={q}"),
        new("facebook-marketplace", "Facebook Marketplace", "limited", "Busca na web + importação manual",
            "Busca anúncios públicos indexados com Tavily e lê a página de cada anúncio (até 8 por execução; cada leitura consome créditos do seu Tavily); não acessa sua sessão no Facebook. Muitas páginas exigem login e ficam indisponíveis. A cobertura é parcial: o preço encontrado deve ser confirmado no anúncio.",
            "https://www.facebook.com/marketplace/search/?query={q}"),
    ];

    public static SourceInfo? Find(string id) => All.FirstOrDefault(s => s.Id == id);

    public static string? BuildSearchUrl(string sourceId, string query)
    {
        var s = Find(sourceId);
        if (s?.SearchUrlTemplate is null) return null;
        return s.SearchUrlTemplate.Replace("{q}", Uri.EscapeDataString(Text.Clean(query, 200)));
    }
}
