using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Opportunity.Core;

/// <summary>
/// Marcadores no início da descrição que distinguem resultados indexados (achados pela busca na web) de importações manuais.
/// Importações manuais nunca começam com estes textos (o importador neutraliza a colisão).
/// </summary>
public static class IndexedListing
{
    public const string PageDataMarker = "[Resultado indexado: dados lidos da página do anúncio]";
    public const string NoPageDataMarker = "[Resultado indexado: página do anúncio não pôde ser lida]";
    /// <summary>Formato antigo (trecho de busca sem leitura da página): pode conter dados de outros anúncios.</summary>
    public const string LegacyMarker = "Resultado indexado na web;";
    const string Prefix = "[Resultado indexado";

    public static bool IsIndexed(string? description) =>
        description is not null && (description.StartsWith(Prefix, StringComparison.Ordinal) || description.StartsWith(LegacyMarker, StringComparison.Ordinal));

    public static bool HasPageData(string? description) =>
        description is not null && description.StartsWith(PageDataMarker, StringComparison.Ordinal);

    public static bool IsLegacy(string? description) =>
        description is not null && description.StartsWith(LegacyMarker, StringComparison.Ordinal);

    /// <summary>Descrição de um resultado indexado. Sem leitura da página não há trecho de busca: ele pode ser de outro anúncio.</summary>
    public static string Compose(bool pageData, string? pageDescription)
    {
        var sb = new StringBuilder();
        if (pageData)
        {
            sb.AppendLine(PageDataMarker);
            sb.AppendLine("Dados lidos da página deste anúncio por busca indexada; podem estar desatualizados. Confirme preço, local e disponibilidade no anúncio original.");
            if (!string.IsNullOrWhiteSpace(pageDescription)) { sb.AppendLine(); sb.Append(pageDescription); }
        }
        else
        {
            sb.AppendLine(NoPageDataMarker);
            sb.Append("Preço, localização e descrição desconhecidos: confirme tudo no anúncio original.");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>Impede que texto colado manualmente seja confundido com resultado indexado (e depois sobrescrito pela busca).</summary>
    public static string? NeutralizeForManual(string? description) =>
        IsIndexed(description) ? "Texto colado: " + description : description;
}

public enum PageStatus { Ok, Unavailable }

/// <param name="Reason">Motivo em pt-BR quando indisponível (nunca contém conteúdo da página além de rótulos fixos).</param>
public sealed record PageData(PageStatus Status, string? Title, decimal? Price, string? Location, string? Description, string Reason)
{
    public static PageData Unavailable(string reason) => new(PageStatus.Unavailable, null, null, null, null, reason);
}

/// <summary>
/// Leitura conservadora do conteúdo (markdown) da página de UM anúncio, obtido por Tavily Extract.
/// Só aceita título, preço, local e descrição quando inequívocos; o que vem depois de blocos de recomendações é descartado.
/// Na dúvida devolve null (desconhecido), nunca um valor adivinhado.
/// </summary>
public static class PageExtraction
{
    const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled;

    static readonly string[] BlockedMarkers =
    [
        "anuncio removido", "anuncio nao encontrado", "anuncio indisponivel", "anuncio expirado", "anuncio foi removido", "anuncio foi desativado",
        "nao esta mais disponivel", "pagina nao encontrada", "access denied", "captcha", "verify you are human", "verificando se voce e humano",
        "just a moment", "attention required", "enable javascript", "log in or sign up", "log into facebook", "entrar no facebook",
        "faca login", "you must log in", "isn't available", "this content isn", "no longer available", "conteudo nao esta disponivel",
        "este conteudo nao", "listing unavailable", "page not found",
    ];

    static readonly Regex Recommendation = new(
        @"^\W*(?:anuncios?\s+(?:recomendados?|relacionados?|similares?)|recomendad[oa]s?(?:\s+para\s+voce)?|voce\s+tambem\s+pode\s+gostar|veja\s+tambem|outros\s+anuncios|itens?\s+similares?|similar\s+items?|related\s+(?:listings|items)|today'?s\s+picks|sponsored|patrocinado|mais\s+anuncios|mais\s+itens|outros\s+itens)\b",
        Opt);

    static readonly Regex DescriptionStop = new(
        @"^\W*(?:detalhes|caracteristicas|localizacao|location|municipio|cep|anunciante|vendedor|seller|categoria|publicado|codigo\s+do\s+anuncio|compartilhar|denunciar|seguranca|price|preco)\b",
        Opt);

    static readonly Regex Cep = new(@"\b\d{5}-?\d{3}\b", RegexOptions.Compiled);

    public static string Fold(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    /// <param name="candidateTitle">
    /// Título do candidato da busca (opcional). Só é usado na OLX, e apenas para vincular a descrição quando a página não traz cabeçalho
    /// Markdown nem rótulo de descrição (ver <see cref="OlxLinkedDescription"/>). Sem ele o comportamento é o de sempre.
    /// </param>
    public static PageData Parse(string source, string? raw, string? candidateTitle = null)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Trim().Length < 60) return PageData.Unavailable("conteúdo da página vazio");
        var head = Fold(raw.Length > 1500 ? raw[..1500] : raw);
        if (BlockedMarkers.Any(m => head.Contains(m, StringComparison.Ordinal)))
            return PageData.Unavailable("página bloqueada, removida ou exige login");

        var lines = raw.Replace("\r", "").Split('\n');
        var folded = lines.Select(Fold).ToArray();
        int cut = lines.Length;
        for (int i = 0; i < lines.Length; i++)
            if (Recommendation.IsMatch(folded[i])) { cut = i; break; }
        var main = lines.Take(cut).ToArray();
        var mainFolded = folded.Take(cut).ToArray();
        var mainText = string.Join(" ", main.Select(l => Regex.Replace(l, @"[#*_>\[\]()`|-]", " "))).Trim();
        if (Regex.Replace(mainText, @"\s+", " ").Length < 30) return PageData.Unavailable("a página só mostra recomendações ou não traz o anúncio");

        var (title, titleLine) = FindTitle(main);
        decimal? price = source == "facebook-marketplace" ? FacebookPrice(main, mainFolded, titleLine) : OlxPrice(main, mainFolded);
        var location = FindLocation(main, mainFolded);
        var description = FindDescription(main, mainFolded, titleLine);
        // OLX sem cabeçalho válido nem rótulo "Descrição": só o título conhecido do candidato, achado de forma inequívoca na página, ancora a descrição.
        if (source == "olx" && titleLine < 0 && description is null && !HasDescriptionLabel(mainFolded))
            (title, description) = OlxLinkedDescription(main, mainFolded, candidateTitle);
        if (title is null && price is null && location is null && description is null)
            return PageData.Unavailable("não foi possível identificar os dados do anúncio na página");
        return new PageData(PageStatus.Ok, title, price, location, description, "");
    }

    // ---------- cabeçalhos genéricos (interface, não conteúdo do anúncio) ----------

    static readonly HashSet<string> GenericExact = new(StringComparer.Ordinal)
    {
        "facebook", "marketplace", "facebook marketplace", "marketplace facebook", "olx", "olx brasil",
        "entrar", "login", "log in", "sign in", "sign up", "cadastre-se", "cadastrar", "criar conta", "minha conta",
        "menu", "navegacao", "menu de navegacao", "inicio", "home", "ajuda", "anuncie", "anunciar", "meus anuncios", "chat", "categorias",
        "buscar", "busca", "pesquisar", "resultados", "notificacoes", "favoritos", "voltar",
        "detalhes", "descricao", "description", "localizacao", "location", "caracteristicas", "compartilhar", "denunciar", "seguranca",
        "dicas de seguranca", "anunciante", "vendedor", "seller", "price", "preco", "informacoes do anunciante", "sobre este item", "about this item",
    };

    // Banner de cookies/privacidade: "Controle sua privacidade", "Aviso de cookies", "Gerenciar cookies", "Política de privacidade"...
    static readonly Regex PrivacyHeading = new(
        @"^(?:controle|gerencie|gerenciar|sua|suas|seu|aviso|politicas?|preferencias?|configuracoes|central|aceitar|aceite|recusar|usamos|nos\s+usamos|este\s+site|nosso\s+site|termos|your|manage|cookie|privacy)\b.*\b(?:cookies?|privacidade|privacy|lgpd)\b"
        + @"|^(?:cookies?|privacidade|privacy)(?:\s+\w+){0,2}$", Opt);

    /// <summary>
    /// Cabeçalho/título que é texto de interface (cookies, privacidade, login, navegação, nome do marketplace, rótulos de seção) e não o
    /// título de um anúncio. Nunca é prova de identidade do anúncio: não pode substituir um título confiável nem ser usado como título.
    /// </summary>
    public static bool IsGenericHeading(string? text)
    {
        var f = Regex.Replace(Fold(text), @"\s+", " ").Trim(' ', '.', ':', '!', '?', '-', '|', '#', '*', '_');
        if (f.Length == 0) return true;
        return GenericExact.Contains(f) || PrivacyHeading.IsMatch(f);
    }

    static string? HeadingText(string line)
    {
        var t = line.TrimStart();
        if (!t.StartsWith('#')) return null;
        return Text.Line(StripMarkdown(t.TrimStart('#')), 300);
    }

    /// <summary>
    /// Primeiro cabeçalho que parece título de anúncio (ignora cabeçalhos genéricos de cookies/privacidade/login/navegação).
    /// Sem cabeçalho inequívoco: (null, -1), e o chamador mantém o título do candidato.
    /// </summary>
    static (string? Title, int Line) FindTitle(string[] main)
    {
        for (int i = 0; i < main.Length; i++)
        {
            var title = HeadingText(main[i]);
            if (title is null || title.Length < 5 || IsGenericHeading(title)) continue;
            return (title, i);
        }
        return (null, -1);
    }

    static string StripMarkdown(string s)
    {
        s = Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1");
        return Regex.Replace(s, @"[*_`>]", "").Trim();
    }

    // ---------- preço ----------

    /// <summary>Linha que é só um valor em reais ("R$ 3.150", também com **negrito**): sem texto ao redor.</summary>
    static readonly Regex IsolatedMoney = new(@"^\s*R\$\s*([0-9][0-9.,]*)\s*$", RegexOptions.Compiled);

    /// <summary>
    /// Valor de uma linha que é APENAS um preço. Texto ao redor (troca, Pix, parcelas, cupom, recomendações inline) = null.
    /// </summary>
    static decimal? IsolatedPrice(string line, bool facebook)
    {
        var m = IsolatedMoney.Match(StripMarkdown(line));
        if (!m.Success) return null;
        return ParseAmount(m.Groups[1].Value.TrimEnd('.', ','), facebook);
    }

    /// <summary>
    /// OLX: o preço principal só é aceito pela ESTRUTURA da página do anúncio: depois da seção de localização, a primeira linha com R$
    /// precisa ser uma linha monetária isolada (a seguinte costuma ser o valor no Pix e as parcelas, que nunca são o preço).
    /// Valores antes da localização (descrição: troca por console, por exemplo), linhas com texto, ou sem seção de localização = desconhecido.
    /// </summary>
    static decimal? OlxPrice(string[] main, string[] folded)
    {
        var (_, end) = LocateLocation(main, folded);
        if (end < 0) return null;
        for (int i = end + 1; i < main.Length; i++)
        {
            if (main[i].Trim().Length == 0) continue;
            if (!main[i].Contains("R$", StringComparison.Ordinal))
            {
                if (i - end > 6) return null; // longe demais da localização: não há vínculo estrutural
                continue;
            }
            return IsolatedPrice(main[i], facebook: false);
        }
        return null;
    }

    /// <summary>
    /// Facebook: só o campo estruturado "Price/Preço" (valor na mesma linha ou na próxima linha não vazia, isolado), ou um valor isolado
    /// imediatamente abaixo do título do próprio anúncio. Sem isso, ou ambíguo (2.300, 2,30), é desconhecido; nunca vem de outro trecho.
    /// </summary>
    static decimal? FacebookPrice(string[] main, string[] folded, int titleLine)
    {
        for (int i = 0; i < main.Length; i++)
        {
            var m = Regex.Match(folded[i], @"^\W*(?:price|preco)\b\W*(.*)$");
            if (!m.Success) continue;
            // O texto dobrado só remove acentos: o resto da linha original fica no fim da linha.
            var rest = m.Groups[1].Length > 0 && main[i].Length == folded[i].Length ? main[i][^m.Groups[1].Length..] : "";
            if (rest.Trim().Length > 0) return IsolatedPrice(rest, facebook: true);
            for (int j = i + 1; j < Math.Min(main.Length, i + 4); j++)
                if (main[j].Trim().Length > 0) return IsolatedPrice(main[j], facebook: true);
            return null;
        }
        // Sem campo "Price": só vale um valor isolado logo abaixo do título (cabeçalho) do próprio anúncio. Cabeçalho genérico
        // (privacidade, login...) não é título: sem título inequívoco, preço desconhecido.
        if (titleLine < 0) return null;
        for (int j = titleLine + 1; j < Math.Min(main.Length, titleLine + 3); j++)
            if (main[j].Trim().Length > 0) return IsolatedPrice(main[j], facebook: true);
        return null;
    }

    /// <summary>
    /// Valor em reais. OLX usa formato brasileiro (1.500,00). Facebook estruturado usa vírgula de milhar (2,300 = 2300).
    /// Com os dois separadores o último é o decimal. Formatos que não dá para distinguir (2.300 / 2,30 no Facebook) = null.
    /// </summary>
    public static decimal? ParseAmount(string s, bool facebook)
    {
        if (string.IsNullOrEmpty(s)) return null;
        bool dot = s.Contains('.'), comma = s.Contains(',');
        string normalized;
        if (dot && comma)
        {
            bool decimalIsComma = s.LastIndexOf(',') > s.LastIndexOf('.');
            var thousands = decimalIsComma ? '.' : ',';
            var dec = decimalIsComma ? ',' : '.';
            var parts = s.Split(dec);
            if (parts.Length != 2 || parts[1].Length is < 1 or > 2) return null;
            var groups = parts[0].Split(thousands);
            if (groups[0].Length is < 1 or > 3 || groups.Skip(1).Any(g => g.Length != 3)) return null;
            normalized = string.Concat(groups) + "." + parts[1];
        }
        else if (comma)
        {
            if (Regex.IsMatch(s, @"^\d{1,3}(?:,\d{3})+$")) // 2,300
            {
                if (!facebook) return null; // em formato brasileiro "2,300" não existe: ambíguo
                normalized = s.Replace(",", "");
            }
            else if (!facebook && Regex.IsMatch(s, @"^\d+,\d{1,2}$")) normalized = s.Replace(',', '.');
            else return null;
        }
        else if (dot)
        {
            if (facebook) return null; // 2.300 no Facebook: milhar ou decimal? não dá para saber
            if (!Regex.IsMatch(s, @"^\d{1,3}(?:\.\d{3})+$")) return null;
            normalized = s.Replace(".", "");
        }
        else
        {
            if (!Regex.IsMatch(s, @"^\d+$")) return null;
            normalized = s;
        }
        if (!decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) || v <= 0 || v >= 100_000_000) return null;
        // Remove zeros à direita (3000.00 -> 3000): o hash do anúncio e a leitura do banco precisam coincidir.
        return decimal.Parse(v.ToString("0.##########", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
    }

    // ---------- local e descrição ----------

    // Rótulo sozinho na linha (valor na linha seguinte), "Rótulo: valor", ou "Location valor" (rótulo em inglês do Facebook).
    static readonly Regex LocationLabelOnly = new(@"^\W*(?:localizacao|location|municipio|cidade)\W*$", Opt);
    static readonly Regex LocationColon = new(@"^\W*(?:localizacao|location|municipio|cidade)\s*\**\s*:\s*\**\s*(.+)$", Opt);
    static readonly Regex LocationEnglish = new(@"^\W*location\s+(.+)$", Opt);
    static readonly string[] NotLocations = ["ver mapa", "mostrar mapa", "ver no mapa", "location", "localizacao", "map", "mapa"];

    static string? FindLocation(string[] main, string[] folded) => LocateLocation(main, folded).Value;

    /// <summary>Primeiro local válido da página e a linha (índice) onde o valor termina; (null, -1) se não há.</summary>
    static (string? Value, int EndLine) LocateLocation(string[] main, string[] folded)
    {
        for (int i = 0; i < main.Length; i++)
        {
            string? raw = null;
            int endLine = i;
            if (LocationLabelOnly.IsMatch(folded[i]))
            {
                // O valor está na próxima linha não vazia.
                for (int j = i + 1; j < Math.Min(main.Length, i + 3); j++)
                    if (main[j].Trim().Length > 0) { raw = main[j]; endLine = j; break; }
            }
            else
            {
                var m = LocationColon.Match(folded[i]);
                if (!m.Success) m = LocationEnglish.Match(folded[i]);
                // O texto dobrado tem o mesmo tamanho do original (só remove acentos); o valor fica no fim da linha.
                if (m.Success && main[i].Length == folded[i].Length) raw = main[i][^m.Groups[1].Length..];
            }
            if (raw is null) continue;
            var loc = CleanLocation(raw);
            if (loc is not null) return (loc, endLine);
        }
        return (null, -1);
    }

    static string? CleanLocation(string raw)
    {
        var s = StripMarkdown(raw);
        s = Cep.Replace(s, " ");
        s = Text.Line(s.Trim(' ', '-', ',', ':', '|'), 100);
        if (s.Length < 3 || s.Contains("R$", StringComparison.Ordinal)) return null;
        var f = Fold(s);
        if (NotLocations.Contains(f)) return null;
        if (!s.Any(char.IsLetter)) return null;
        return s;
    }

    // Botões/rótulos de interface curtos que aparecem perto do título: nunca fazem parte da descrição.
    static readonly Regex UiLine = new(
        @"^\W*(?:ver|mostrar)\s+(?:telefone|mais|todos)|^\W*(?:chat|enviar\s+mensagem|fazer\s+proposta|favoritar|adicionar\s+aos?\s+favoritos|aceitar|recusar|gerenciar|continuar|entrar|login|cadastre|voltar|menu|ligar|whatsapp|salvar|anuncio\s+(?:verificado|destaque))\b",
        Opt);

    static bool IsHeadingLine(string line) => line.TrimStart().StartsWith('#');

    /// <summary>Fim da descrição: seções seguintes (detalhes, localização, anunciante...) ou cabeçalho genérico de interface.</summary>
    static bool EndsDescription(string line, string folded) =>
        DescriptionStop.IsMatch(folded) || (HeadingText(line) is { } h && IsGenericHeading(h));

    /// <summary>
    /// Descrição da oferta. 1) Seção rotulada ("Descrição"/"Description"). 2) Sem rótulo: o texto logo abaixo do título confiável do
    /// anúncio, até o primeiro rótulo de seção (detalhes/localização...), valor isolado, novo cabeçalho ou botão de interface.
    /// Sem título confiável nem rótulo, ou com interface no caminho: desconhecida (null), nunca texto de cookies/menus/outros anúncios.
    /// </summary>
    static readonly Regex DescriptionLabel = new(@"^\W*(?:descricao|description|sobre este item|about this item)\W*$", Opt);

    static bool HasDescriptionLabel(string[] folded) => folded.Any(f => DescriptionLabel.IsMatch(f));

    static string? FindDescription(string[] main, string[] folded, int titleLine)
    {
        for (int i = 0; i < main.Length; i++)
        {
            if (!DescriptionLabel.IsMatch(folded[i])) continue;
            var sb = new StringBuilder();
            for (int j = i + 1; j < main.Length && sb.Length < 2000; j++)
            {
                if (EndsDescription(main[j], folded[j])) break;
                sb.AppendLine(main[j]);
            }
            var text = Text.Clean(StripMarkdown(sb.ToString()), 2000);
            return text.Length >= 10 ? text : null;
        }
        if (titleLine < 0) return null;
        var acc = new StringBuilder();
        for (int j = titleLine + 1; j < main.Length && acc.Length < 2000; j++)
        {
            if (main[j].Trim().Length == 0) { if (acc.Length > 0) acc.AppendLine(); continue; }
            var plain = StripMarkdown(main[j]);
            if (EndsDescription(main[j], folded[j]) || IsHeadingLine(main[j]) || IsolatedMoney.IsMatch(plain)
                || (plain.Length <= 40 && UiLine.IsMatch(folded[j]))) break;
            acc.AppendLine(main[j]);
        }
        var fallback = Text.Clean(StripMarkdown(acc.ToString()), 2000);
        return fallback.Length >= 10 ? fallback : null;
    }

    // ---------- OLX: descrição ancorada no título conhecido do candidato (página em texto simples, sem "#" nem "Descrição") ----------

    /// <summary>Categorias da OLX que o resultado de busca anexa ao título ("Título - Computadores e Desktops"). Só estas são removidas.</summary>
    static readonly HashSet<string> OlxCategories = new(StringComparer.Ordinal)
    {
        "computadores e desktops", "computadores e acessorios", "computadores", "desktops", "notebooks", "notebooks e netbooks", "tablets",
        "acessorios para computador", "pecas e acessorios para computador", "videogames", "video games", "games", "consoles", "jogos e consoles",
        "celulares e telefonia", "celulares e smartphones", "eletronicos e celulares", "eletronicos", "audio, tv, video e fotografia",
        "informatica", "impressoras", "monitores",
    };

    /// <summary>Publicidade/banner entre o título e as seções do anúncio: encerra a descrição.</summary>
    static readonly Regex AdBreak = new(@"^\W*(?:publicidade|anuncio\s+publicitario|advertisement|patrocinado)\b", Opt);

    /// <summary>Chave de comparação estrita: sem markdown, acentos, caixa, espaços repetidos nem pontuação nas pontas.</summary>
    static string TitleKey(string? text) =>
        Regex.Replace(Fold(StripMarkdown((text ?? "").TrimStart().TrimStart('#'))), @"\s+", " ").Trim(' ', '.', ':', '!', '?', '-', '|', '*', '_');

    /// <summary>
    /// Chave do título do candidato sem o sufixo de categoria da OLX, ou null se não for específica o bastante para identificar um anúncio
    /// (genérico, nome de categoria, com menos de 3 palavras ou 12 caracteres).
    /// </summary>
    static string? OlxTitleKey(string? candidateTitle)
    {
        var title = Text.Line(candidateTitle, 300);
        int cut = title.LastIndexOf(" - ", StringComparison.Ordinal);
        if (cut > 0 && OlxCategories.Contains(TitleKey(title[(cut + 3)..]))) title = title[..cut];
        var key = TitleKey(title);
        if (key.Length < 12 || key.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length < 3) return null;
        if (IsGenericHeading(title) || OlxCategories.Contains(key)) return null;
        return key;
    }

    /// <summary>
    /// Vincula o título do candidato a UMA linha da página (igualdade normalizada estrita; zero ou várias linhas = nada) e devolve o texto
    /// logo abaixo dela, até publicidade/detalhes/localização/novo título/valor isolado/botão. Só olha acima do bloco de recomendações
    /// (<paramref name="main"/>) e nunca antes do título: interface, banners e anúncios de outros vendedores ficam de fora.
    /// Título e descrição só saem juntos; sem descrição aproveitável devolve (null, null).
    /// </summary>
    static (string? Title, string? Description) OlxLinkedDescription(string[] main, string[] folded, string? candidateTitle)
    {
        var key = OlxTitleKey(candidateTitle);
        if (key is null) return (null, null);
        int found = -1;
        for (int i = 0; i < main.Length; i++)
        {
            if (TitleKey(main[i]) != key) continue;
            if (found >= 0) return (null, null); // título repetido: não dá para saber qual linha é o anúncio
            found = i;
        }
        if (found < 0) return (null, null);

        var acc = new StringBuilder();
        for (int j = found + 1; j < main.Length && acc.Length < 2000; j++)
        {
            if (main[j].Trim().Length == 0) { if (acc.Length > 0) acc.AppendLine(); continue; }
            var plain = StripMarkdown(main[j]);
            if (EndsDescription(main[j], folded[j]) || AdBreak.IsMatch(folded[j]) || IsHeadingLine(main[j]) || IsolatedMoney.IsMatch(plain)
                || (plain.Length <= 40 && UiLine.IsMatch(folded[j]))) break;
            acc.AppendLine(main[j]);
        }
        var text = Text.Clean(StripMarkdown(acc.ToString()), 2000);
        if (text.Length < 10) return (null, null);
        return (Text.Line(StripMarkdown(main[found]), 300), text);
    }
}
