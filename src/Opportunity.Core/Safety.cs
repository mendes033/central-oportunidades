using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Opportunity.Core;

public static class SafeUrl
{
    /// <summary>
    /// Aceita apenas http/https absolutas, sem credenciais embutidas e sem caracteres de controle, até 2048 caracteres.
    /// Para guardar/exibir use <see cref="Uri.AbsoluteUri"/> (forma escapada); <see cref="Uri.ToString"/> pode desfazer escapes.
    /// </summary>
    public static bool TryHttp(string? s, out Uri uri)
    {
        uri = null!;
        if (string.IsNullOrWhiteSpace(s) || s.Length > 2048) return false;
        if (s.Any(char.IsControl)) return false;
        if (!Uri.TryCreate(s.Trim(), UriKind.Absolute, out var u)) return false;
        if (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps) return false;
        if (!string.IsNullOrEmpty(u.UserInfo)) return false;
        if (string.IsNullOrEmpty(u.Host)) return false;
        uri = u;
        return true;
    }
}

public static class Text
{
    static readonly Regex Control = new(@"[\u0000-\u0008\u000B\u000C\u000E-\u001F\u007F-\u009F\u200B-\u200F\u202A-\u202E\u2060-\u2064\u2066-\u2069\uFEFF]", RegexOptions.Compiled);

    /// <summary>Remove caracteres de controle/bidi e limita o tamanho. Usado em todo texto externo.</summary>
    public static string Clean(string? s, int max)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var t = Control.Replace(s, " ").Trim();
        return t.Length <= max ? t : t[..max];
    }

    /// <summary>Como <see cref="Clean"/>, mas em uma única linha (quebras e tabs viram espaço): títulos, nomes e locais.</summary>
    public static string Line(string? s, int max) => Clean(Whitespace.Replace(s ?? "", " "), max);

    static readonly Regex Whitespace = new(@"\s+", RegexOptions.Compiled);
}

/// <summary>Remove padrões de chave/token de mensagens antes de logar ou devolver ao usuário.</summary>
public static class Redact
{
    static readonly Regex Keys = new(
        @"(sk-[A-Za-z0-9_\-]{12,}|sk-ant-[A-Za-z0-9_\-]{12,}|tvly-[A-Za-z0-9_\-]{8,}|(?i:bearer)\s+[A-Za-z0-9._\-~+/=]{12,}|(?i:x-api-key|api[_-]?key|authorization)\s*[:=]\s*\S+)",
        RegexOptions.Compiled);

    public static string Secrets(string? s) => string.IsNullOrEmpty(s) ? "" : Keys.Replace(s, "[segredo removido]");
}

public static class SourceIds
{
    static readonly Regex Digits = new(@"(?:-|/)(\d{6,})(?:[/?#]|$)", RegexOptions.Compiled);
    static readonly Regex FbItem = new(@"/marketplace/item/(\d+)", RegexOptions.Compiled);

    /// <summary>Identificador estável por fonte: ID do anúncio na URL quando existir, senão hash de host+caminho.</summary>
    public static string FromUrl(string source, string? url)
    {
        if (SafeUrl.TryHttp(url, out var u))
        {
            var fb = FbItem.Match(u.AbsolutePath);
            if (fb.Success) return fb.Groups[1].Value;
            var m = Digits.Match(u.AbsolutePath);
            if (m.Success) return m.Groups[1].Value;
            return Hash(u.Host.ToLowerInvariant() + u.AbsolutePath.TrimEnd('/').ToLowerInvariant());
        }
        return "";
    }

    public static string FromText(string title, string? location) =>
        Hash((title ?? "").Trim().ToLowerInvariant() + "|" + (location ?? "").Trim().ToLowerInvariant());

    static string Hash(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s)))[..24].ToLowerInvariant();
}

public static class PriceParser
{
    static readonly Regex Brl = new(@"R\$\s*([0-9]{1,3}(?:\.[0-9]{3})*(?:,[0-9]{1,2})?|[0-9]+(?:,[0-9]{1,2})?)", RegexOptions.Compiled);

    /// <summary>Extrai o primeiro valor "R$ 1.234,56" do texto; null se não houver.</summary>
    public static decimal? FirstBrl(string? text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var m = Brl.Match(text);
        if (!m.Success) return null;
        var raw = m.Groups[1].Value.Replace(".", "").Replace(',', '.');
        return decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v > 0 && v < 100_000_000 ? v : null;
    }

    // Flexão de gênero/número ("usada", "novos") e limites de palavra: "renovado"/"inovador" não são "novo".
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;
    static readonly Regex NeverUsed = new(@"\b(nunca|n[aã]o|sem)\s+(foi\s+|foram\s+)?us(ad[oa]s?|o)\b", Opt);
    static readonly Regex UsedWords = new(@"\b(semi\s?nov[oa]s?|usad[oa]s?|used|recondicionad[oa]s?|refurbished|open\s?box|segunda\s+m[aã]o)\b", Opt);
    static readonly Regex NewWords = new(@"\b(nov[oa]s?|lacrad[oa]s?|brand\s+new|zero\s?km|0\s?km)\b", Opt);

    /// <summary>Condição explícita no texto. "Usado" vence quando ambos aparecem ("usado, parece novo"); sem indício: Unknown.</summary>
    public static ItemCondition Condition(string? text)
    {
        var t = text ?? "";
        bool never = NeverUsed.IsMatch(t);
        t = NeverUsed.Replace(t, " ");
        if (UsedWords.IsMatch(t)) return ItemCondition.Used;
        if (never || NewWords.IsMatch(t)) return ItemCondition.New;
        return ItemCondition.Unknown;
    }
}

/// <summary>Fatos extraídos pela IA a partir de texto NÃO CONFIÁVEL. Tudo é validado e limitado aqui.</summary>
public sealed record AiFacts(
    string Summary,
    IReadOnlyList<Requirement> Requirements,
    IReadOnlyList<UpgradeEstimate> Upgrades,
    IReadOnlyList<string> Uncertainties);

public static class AiOutput
{
    /// <summary>
    /// Esquema esperado: { summary, requirements:[{text,status,note}], upgrades:[{name,value,kind,note}], uncertainties:[] }.
    /// Qualquer desvio gera erro recuperável (nunca exceção não tratada).
    /// </summary>
    public static bool TryParse(string? json, out AiFacts facts, out string error)
    {
        facts = new AiFacts("", [], [], []);
        error = "";
        if (string.IsNullOrWhiteSpace(json)) { error = "Resposta vazia da IA."; return false; }
        var s = json.Trim();
        // Remove cercas de código markdown, comuns em respostas de modelos.
        if (s.StartsWith("```"))
        {
            int nl = s.IndexOf('\n');
            int end = s.LastIndexOf("```", StringComparison.Ordinal);
            if (nl > 0 && end > nl) s = s[(nl + 1)..end].Trim();
        }
        try
        {
            using var doc = JsonDocument.Parse(s, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { error = "A resposta da IA não é um objeto JSON."; return false; }

            string summary = Text.Clean(Str(root, "summary"), 600);
            var reqs = new List<Requirement>();
            if (root.TryGetProperty("requirements", out var ra) && ra.ValueKind == JsonValueKind.Array)
                foreach (var e in ra.EnumerateArray().Take(30))
                {
                    var text = Text.Clean(Str(e, "text"), 200);
                    if (text.Length == 0) continue;
                    var st = Str(e, "status").ToLowerInvariant() switch
                    {
                        "met" => RequirementStatus.Met,
                        "unmet" => RequirementStatus.Unmet,
                        _ => RequirementStatus.Unknown,
                    };
                    reqs.Add(new Requirement(text, st, NullIfEmpty(Text.Clean(Str(e, "note"), 300))));
                }
            var ups = new List<UpgradeEstimate>();
            if (root.TryGetProperty("upgrades", out var ua) && ua.ValueKind == JsonValueKind.Array)
                foreach (var e in ua.EnumerateArray().Take(20))
                {
                    var name = Text.Clean(Str(e, "name"), 160);
                    if (name.Length == 0) continue;
                    decimal? val = null;
                    if (e.TryGetProperty("value", out var vv) && vv.ValueKind == JsonValueKind.Number && vv.TryGetDecimal(out var d) && d >= 0 && d < 10_000_000)
                        val = d;
                    var kind = val is null ? CostKind.Unknown : CostKind.Estimated; // IA nunca produz custo "conhecido"
                    ups.Add(new UpgradeEstimate(name, val, kind, NullIfEmpty(Text.Clean(Str(e, "note"), 300))));
                }
            var unc = new List<string>();
            if (root.TryGetProperty("uncertainties", out var xa) && xa.ValueKind == JsonValueKind.Array)
                foreach (var e in xa.EnumerateArray().Take(20))
                    if (e.ValueKind == JsonValueKind.String) { var c = Text.Clean(e.GetString(), 300); if (c.Length > 0) unc.Add(c); }

            facts = new AiFacts(summary, reqs, ups, unc);
            return true;
        }
        catch (JsonException ex)
        {
            error = "JSON inválido na resposta da IA: " + Text.Clean(ex.Message, 120);
            return false;
        }
    }

    static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;
}
