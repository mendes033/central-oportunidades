using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Opportunity.Core;

namespace Opportunity.Infrastructure;

public sealed record ListingSearchResult(List<ListingInput> Listings, string? Error);

public interface IListingSearch
{
    Task<ListingSearchResult> FindAsync(string source, ProfileDto profile, CancellationToken ct);
}

/// <summary>Busca trechos públicos indexados; não consulta diretamente nem autentica nos marketplaces.</summary>
public sealed class TavilyListingSearch : IListingSearch
{
    readonly IHttpClientFactory _http;
    readonly ISecretVault _vault;
    readonly Func<string> _provider;
    static readonly Regex OlxPath = new(@"/[^/]+-\d{6,}/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    static readonly Regex FacebookPath = new(@"^/marketplace/item/\d+/?$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public TavilyListingSearch(IHttpClientFactory http, ISecretVault vault, Func<string> provider)
    {
        _http = http;
        _vault = vault;
        _provider = provider;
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

    public static List<ListingInput> Parse(string source, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var items = new List<ListingInput>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in doc.RootElement.GetProperty("results").EnumerateArray().Take(10))
        {
            var url = entry.TryGetProperty("url", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
            if (!TryListingUrl(source, url, out var uri) || !seen.Add(uri.AbsoluteUri)) continue;
            var title = Text.Line(entry.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null, 300);
            if (title.Length == 0) continue;
            var content = Text.Clean(entry.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null, 3000);
            // O trecho pode citar outros anúncios: um preço isolado não é prova do preço desta URL.
            decimal? price = null;
            // Não se infere localização, estado, validade ou preço ausente a partir do perfil do comprador.
            var description = "Resultado indexado na web; o trecho pode incluir informações de outros anúncios, estar incompleto ou desatualizado. Não confirme especificações nem preço sem conferir o anúncio original.\n" + content;
            items.Add(new ListingInput(source, SourceIds.FromUrl(source, uri.AbsoluteUri), uri.AbsoluteUri, title,
                price, null, description, [], null));
            if (items.Count == 5) break;
        }
        return items;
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
        try
        {
            using var response = await _http.CreateClient("search").SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return new([], $"Pesquisa indexada indisponível (HTTP {(int)response.StatusCode}).");
            var raw = await response.Content.ReadAsStringAsync(ct);
            return new(Parse(source, raw), null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return new([], "Falha na pesquisa indexada: " + Text.Clean(Redact.Secrets(ex.Message), 150));
        }
    }
}
