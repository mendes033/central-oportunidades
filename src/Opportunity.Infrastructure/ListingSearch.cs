using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Opportunity.Core;

namespace Opportunity.Infrastructure;

/// <param name="Found">Anúncios individuais válidos encontrados pela pesquisa (já limitados a <see cref="TavilyListingSearch.MaxCandidates"/>).</param>
/// <param name="ExtractAttempts">Chamadas ao Tavily Extract (cada uma consome créditos do Tavily do usuário).</param>
/// <param name="Extracted">Páginas lidas com dados do anúncio.</param>
/// <param name="ExtractFailed">Páginas bloqueadas, removidas, vazias, só com recomendações, URL divergente ou com erro/limite.</param>
/// <param name="ExtractSkipped">Anúncios que já tinham leitura recente (ou importação manual): não gastaram extração.</param>
/// <param name="ExtractStopReason">Preenchido quando as extrações foram interrompidas no meio (limite, chave, falhas seguidas).</param>
public sealed record ListingSearchStats(int Found, int ExtractAttempts, int Extracted, int ExtractFailed, int ExtractSkipped, string? ExtractStopReason);

/// <param name="Unavailable">IDs (da fonte) cuja página foi lida mas estava indisponível/sem dados: alimentam o backoff (não reconsultar sempre). Erros transitórios e limites não entram.</param>
public sealed record ListingSearchResult(List<ListingInput> Listings, string? Error, ListingSearchStats? Stats = null, HashSet<string>? Unavailable = null);

public interface IListingSearch
{
    Task<ListingSearchResult> FindAsync(string source, ProfileDto profile, CancellationToken ct);

    /// <summary>
    /// Lê a página de anúncios indexados JÁ SALVOS (fora ou dentro do topo da busca atual) por URL exata. Devolve apenas os que foram lidos
    /// com dados (nunca recria um anúncio sem leitura); <see cref="ListingSearchResult.Unavailable"/> traz os que a página não permitiu ler.
    /// </summary>
    Task<ListingSearchResult> ReadPagesAsync(string source, IReadOnlyList<ListingInput> candidates, CancellationToken ct) =>
        Task.FromResult(new ListingSearchResult([], "Leitura de páginas não suportada por esta busca."));
}

/// <summary>
/// Pesquisa anúncios públicos indexados (Tavily Search) e lê a página de cada anúncio pela URL exata (Tavily Extract, extract_depth "advanced":
/// a leitura "basic" falhou em teste real da OLX). Não acessa os marketplaces diretamente, não autentica e não contorna bloqueios: página
/// bloqueada, removida, vazia ou que só mostra recomendações é tratada como indisponível, sem inventar dados. Preço, local e descrição vêm
/// somente da página do próprio anúncio. Custo por execução e fonte: 1 pesquisa + até <see cref="MaxCandidates"/> extrações (mais as do
/// backfill, que o chamador limita), cada extração "advanced" custando mais créditos e tempo que a "basic".
/// </summary>
public sealed class TavilyListingSearch : IListingSearch
{
    public const int MaxCandidates = 8;
    public static readonly TimeSpan ReextractAfter = TimeSpan.FromHours(24);
    const int MaxConsecutiveFailures = 3;

    readonly IHttpClientFactory _http;
    readonly ISecretVault _vault;
    readonly Func<string> _provider;
    readonly Func<string, string, bool>? _needsExtraction;
    static readonly Regex OlxPath = new(@"/[^/]+-\d{6,}/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex FacebookPath = new(@"^/marketplace/item/\d+/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <param name="needsExtraction">(fonte, id) → vale extrair a página? Evita gastar créditos com o que já foi lido ou é importação manual. Null = sempre extrai.</param>
    public TavilyListingSearch(IHttpClientFactory http, ISecretVault vault, Func<string> provider, Func<string, string, bool>? needsExtraction = null)
    {
        _http = http;
        _vault = vault;
        _provider = provider;
        _needsExtraction = needsExtraction;
    }

    public static bool TryListingUrl(string source, string? value, out Uri uri)
    {
        uri = null!;
        if (!SafeUrl.TryHttp(value, out var candidate) || candidate.Scheme != Uri.UriSchemeHttps || !candidate.IsDefaultPort)
            return false;
        var domain = source switch { "olx" => "olx.com.br", "facebook-marketplace" => "facebook.com", _ => "" };
        if (domain.Length == 0 || !(candidate.Host.Equals(domain, StringComparison.OrdinalIgnoreCase) || candidate.Host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (source == "olx" && candidate.AbsolutePath.Contains("/servicos/", StringComparison.OrdinalIgnoreCase)) return false;
        if (!(source == "olx" ? OlxPath.IsMatch(candidate.AbsolutePath) : FacebookPath.IsMatch(candidate.AbsolutePath)))
            return false;
        uri = new Uri(candidate.GetLeftPart(UriPartial.Path).TrimEnd('/'));
        return true;
    }

    /// <summary>
    /// Candidatos da pesquisa, SEM dados da página: o trecho de busca pode citar ofertas de outros produtos, então preço, local e
    /// descrição ficam desconhecidos até a leitura da página do anúncio. Só URLs de anúncios individuais; duplicadas são removidas.
    /// </summary>
    public static List<ListingInput> Parse(string source, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var items = new List<ListingInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in doc.RootElement.GetProperty("results").EnumerateArray().Take(10))
        {
            var url = entry.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
            if (!TryListingUrl(source, url, out var uri)) continue;
            var sourceId = SourceIds.FromUrl(source, uri.AbsoluteUri);
            if (!seen.Add(sourceId)) continue; // mesmo anúncio com outra URL (parâmetros, subdomínio)
            var title = Text.Line(entry.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null, 300);
            items.Add(new ListingInput(source, sourceId, uri.AbsoluteUri, title, null, null, IndexedListing.Compose(false, null), [], null));
            if (items.Count == MaxCandidates) break;
        }
        return items;
    }

    /// <summary>Título vazio ou texto de interface (marketplace, cookies/privacidade, login, navegação): não identifica um anúncio.</summary>
    static bool IsGenericTitle(string title) => PageExtraction.IsGenericHeading(title);

    /// <summary>A página devolvida é a do anúncio pedido? (mesmo ID de anúncio na mesma fonte).</summary>
    public static bool SameListing(string source, string requestedUrl, string? returnedUrl) =>
        TryListingUrl(source, requestedUrl, out var a) && TryListingUrl(source, returnedUrl, out var b)
        && SourceIds.FromUrl(source, a.AbsoluteUri) == SourceIds.FromUrl(source, b.AbsoluteUri);

    /// <summary>
    /// Aplica a leitura da página ao candidato. Um título genérico da página (cookies, privacidade, login) nunca substitui o título do
    /// candidato; título genérico da pesquisa sem título confiável da página: o candidato é descartado (null).
    /// </summary>
    public static ListingInput? ApplyPage(ListingInput candidate, PageData page)
    {
        var title = page.Title is { } pt && !IsGenericTitle(pt) ? pt : candidate.Title;
        if (IsGenericTitle(title)) return null;
        return candidate with
        {
            Title = title,
            Price = page.Price,
            Location = page.Location,
            Description = IndexedListing.Compose(true, page.Description),
        };
    }

    public async Task<ListingSearchResult> FindAsync(string source, ProfileDto profile, CancellationToken ct)
    {
        if (_provider() != "tavily") return new([], "Busca indexada requer Tavily ativado nas configurações.");
        var key = _vault.Get("search");
        if (string.IsNullOrWhiteSpace(key)) return new([], "Busca indexada requer uma chave Tavily configurada.");
        var domain = source switch { "olx" => "olx.com.br", "facebook-marketplace" => "facebook.com", _ => null };
        if (domain is null) return new([], "Fonte não suportada.");
        var terms = profile.Params.Keywords.Count > 0 ? string.Join(' ', profile.Params.Keywords.Take(4)) : profile.Name;
        var location = string.Join(", ", (profile.Params.Location ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(2));
        var query = Text.Line($"{terms} {location} {(source == "facebook-marketplace" ? "marketplace" : "")}", 300);
        var body = JsonSerializer.Serialize(new { query, max_results = 10, search_depth = "basic", include_domains = new[] { domain } });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/search")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        List<ListingInput> candidates;
        try
        {
            using var response = await _http.CreateClient("search").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return new([], $"Pesquisa indexada indisponível (HTTP {(int)response.StatusCode}).");
            var raw = await response.Content.ReadAsStringAsync(ct);
            candidates = Parse(source, raw);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new([], "Falha na pesquisa indexada: " + Text.Clean(Redact.Secrets(ex.Message), 150));
        }

        var (results, stats, unavailable) = await ReadCandidatesAsync(source, candidates, key, _needsExtraction, keepUnread: true, ct);
        return new(results, null, stats, unavailable);
    }

    /// <summary>Backfill: lê as páginas de anúncios já salvos. O chamador escolhe (e limita) os candidatos; aqui só se confere provedor e chave.</summary>
    public async Task<ListingSearchResult> ReadPagesAsync(string source, IReadOnlyList<ListingInput> candidates, CancellationToken ct)
    {
        if (_provider() != "tavily") return new([], "Busca indexada requer Tavily ativado nas configurações.");
        var key = _vault.Get("search");
        if (string.IsNullOrWhiteSpace(key)) return new([], "Busca indexada requer uma chave Tavily configurada.");
        if (source is not ("olx" or "facebook-marketplace")) return new([], "Fonte não suportada.");
        // Só URLs de anúncio individual da própria fonte; o resto nunca gasta extração.
        var valid = candidates.Where(x => x.Url is not null && TryListingUrl(source, x.Url, out var u) && SourceIds.FromUrl(source, u.AbsoluteUri) == x.SourceId).ToList();
        var (results, stats, unavailable) = await ReadCandidatesAsync(source, valid, key, null, keepUnread: false, ct);
        return new(results, null, stats, unavailable);
    }

    /// <summary>
    /// Lê a página de cada candidato (uma chamada por URL exata), parando em limite/chave ou falhas seguidas. keepUnread: o candidato sem
    /// leitura continua na lista (busca nova: é salvo sem dados); falso no backfill, onde só importa quem foi lido.
    /// </summary>
    async Task<(List<ListingInput> Results, ListingSearchStats Stats, HashSet<string> Unavailable)> ReadCandidatesAsync(
        string source, IReadOnlyList<ListingInput> candidates, string key, Func<string, string, bool>? needs, bool keepUnread, CancellationToken ct)
    {
        var results = new List<ListingInput>();
        var unavailable = new HashSet<string>(StringComparer.Ordinal);
        int attempts = 0, extracted = 0, failed = 0, skipped = 0, consecutive = 0;
        string? stopReason = null;
        foreach (var candidate in candidates)
        {
            ct.ThrowIfCancellationRequested();
            if (needs is not null && !needs(source, candidate.SourceId))
            {
                skipped++;
                if (keepUnread) results.Add(candidate);
                continue;
            }
            if (stopReason is not null) { failed++; if (keepUnread) results.Add(candidate); continue; }

            attempts++;
            var (page, fatal, error) = await ExtractAsync(source, candidate.Url!, candidate.Title, key, ct);
            if (page is { Status: PageStatus.Ok } && ApplyPage(candidate, page) is { } enriched)
            {
                extracted++;
                consecutive = 0;
                results.Add(enriched);
                continue;
            }
            failed++;
            consecutive++;
            if (page is not null) unavailable.Add(candidate.SourceId); // a página respondeu sem dados (não foi erro transitório/limite)
            if (fatal) stopReason = error;
            else if (consecutive >= MaxConsecutiveFailures) stopReason = "falhas seguidas ao ler as páginas";
            // Sem leitura da página não há título confiável quando o da pesquisa é genérico: o candidato não é importado.
            if (keepUnread && !IsGenericTitle(candidate.Title)) results.Add(candidate);
        }
        return (results, new ListingSearchStats(candidates.Count, attempts, extracted, failed, skipped, stopReason), unavailable);
    }

    /// <summary>Profundidade da leitura: "basic" falhou em teste real da OLX; "advanced" custa mais créditos e demora mais por página.</summary>
    public const string ExtractDepth = "advanced";

    /// <summary>Uma chamada ao Tavily Extract para a URL exata do anúncio. Fatal = limite/chave: não adianta tentar as demais.</summary>
    async Task<(PageData? Page, bool Fatal, string? Error)> ExtractAsync(string source, string url, string? candidateTitle, string key, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { urls = new[] { url }, extract_depth = ExtractDepth, format = "markdown" });
        using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.tavily.com/extract")
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json")
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        try
        {
            using var response = await _http.CreateClient("search").SendAsync(request, ct);
            var code = (int)response.StatusCode;
            if (!response.IsSuccessStatusCode)
            {
                var hint = code switch
                {
                    401 => "chave de pesquisa inválida",
                    429 => "limite de requisições do Tavily",
                    432 => "limite da chave/plano do Tavily esgotado",
                    433 => "limite pay-as-you-go do Tavily esgotado",
                    _ => "extração indisponível",
                };
                return (null, code is 401 or 429 or 432 or 433, $"Extração interrompida (HTTP {code}: {hint})");
            }
            var raw = await response.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(raw);
            if (doc.RootElement.TryGetProperty("results", out var rs) && rs.ValueKind == JsonValueKind.Array)
                foreach (var e in rs.EnumerateArray())
                {
                    var returned = e.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
                    if (!SameListing(source, url, returned)) return (PageData.Unavailable("a página devolvida não é a do anúncio pedido"), false, null);
                    var content = e.TryGetProperty("raw_content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
                    if (content is { Length: > 60000 }) content = content[..60000];
                    // O título do candidato só serve de âncora (OLX sem cabeçalho/rótulo); a URL já foi conferida acima.
                    return (PageExtraction.Parse(source, content, candidateTitle), false, null);
                }
            return (PageData.Unavailable("o Tavily não conseguiu ler a página"), false, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return (null, false, "falha ao ler a página");
        }
    }
}
