using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Opportunity.Api;
using Opportunity.Core;
using Opportunity.Infrastructure;
using Xunit;

namespace Opportunity.Tests;

/// <summary>Fixtures 100% sintéticas: nada aqui chama serviço externo real nem toca dados reais da instalação.</summary>
public class ListingQualityTests
{
    static string Lines(params string[] lines) => string.Join("\n", lines);

    // ---------- fixtures de páginas ----------

    // Formato observado da OLX: título, descrição, localização e DEPOIS o preço principal (linha isolada), o valor no Pix e as parcelas.
    static readonly string OlxGood = Lines(
        "# PC Gamer Ryzen 5 5600", "",
        "Descrição", "Computador completo, funcionando perfeitamente, sem placa de vídeo dedicada.", "",
        "Localização", "Ribeirão Preto, SP", "",
        "R$ 3.500", "R$ 3.325", "no Pix", "12x de R$ 291,67", "",
        "Anúncios recomendados", "PS5 Slim R$ 3.999", "Monitor Samsung R$ 899");

    static readonly string FbStructured = Lines(
        "# Notebook Gamer Acer Nitro 5", "", "Price", "R$2,300", "", "Location", "Altinópolis, SP", "",
        "Description", "Notebook em bom estado, bateria dura duas horas.", "",
        "Similar items", "PS5 R$4,000");

    // ---------- leitura da página: preço, Pix/parcelas, recomendações ----------

    [Fact]
    public void Olx_MainPriceComesBeforePixInstallmentsAndRecommendations()
    {
        var page = PageExtraction.Parse("olx", OlxGood);
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Equal("PC Gamer Ryzen 5 5600", page.Title);
        Assert.Equal(3500m, page.Price);
        Assert.Equal("Ribeirão Preto, SP", page.Location);
        Assert.Contains("funcionando perfeitamente", page.Description);
        Assert.DoesNotContain("PS5", page.Description ?? "");
    }

    [Fact]
    public void Olx_ObservedFormat_DescriptionLocationThenMainPricePixAndInstallments()
    {
        var raw = Lines("# PC Gamer Ryzen 5 5600", "", "Descrição", "Computador completo, funcionando perfeitamente.", "",
            "Localização", "Ribeirão Preto, SP", "", "R$ 3.150", "R$ 3.055", "no Pix", "12x de R$ 262,50 sem juros");
        var page = PageExtraction.Parse("olx", raw);
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Equal(3150m, page.Price); // nunca o valor no Pix (3.055) nem a parcela
        Assert.Equal("Ribeirão Preto, SP", page.Location);
        // Também com o valor do Pix na mesma linha.
        var inline = Lines("# PC Gamer Ryzen 5 5600", "Descrição", "Computador completo, funcionando perfeitamente.",
            "Localização", "Ribeirão Preto, SP", "R$ 3.150", "R$ 3.055 no Pix", "12x de R$ 262,50");
        Assert.Equal(3150m, PageExtraction.Parse("olx", inline).Price);
    }

    [Theory]
    [InlineData("ou R$ 3.325 no Pix")]
    [InlineData("12x de R$ 291,67")]
    [InlineData("Use o cupom BEMVINDO e ganhe R$ 50 de desconto")]
    [InlineData("De R$ 4.000 por R$ 3.500")]
    [InlineData("Aceito troca por PS5 R$ 3.999")]
    public void Olx_FirstMoneyLineAfterLocationThatIsNotIsolatedMeansUnknown(string firstPriceLine)
    {
        var raw = Lines("# PC Gamer i5 8GB", "Descrição", "Computador completo e funcionando perfeitamente em ótimo estado.",
            "Localização", "Ribeirão Preto, SP", firstPriceLine, "R$ 3.500");
        var page = PageExtraction.Parse("olx", raw);
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Null(page.Price); // nunca pega parcela, Pix, cupom ou troca como se fosse o preço
    }

    [Fact]
    public void Olx_TradeValueBeforeMainPrice_NeverBecomesThePrice()
    {
        // Valor do console oferecido em troca no texto, ANTES do preço do PC (e antes da localização).
        var withPrice = Lines("# PC Gamer Ryzen 5 5600", "Descrição", "Aceito troca por PS5 de R$ 3.999 mais volta, ou monitor R$ 899.", "",
            "Localização", "Ribeirão Preto, SP", "", "R$ 3.150", "R$ 3.055 no Pix");
        Assert.Equal(3150m, PageExtraction.Parse("olx", withPrice).Price);
        // Sem a estrutura (nenhuma linha de preço depois da localização): desconhecido, nunca o valor da troca.
        var withoutPrice = Lines("# PC Gamer Ryzen 5 5600", "Descrição", "Aceito troca por PS5 de R$ 3.999 mais volta.", "",
            "Localização", "Ribeirão Preto, SP", "", "Publicado em 12/11");
        Assert.Null(PageExtraction.Parse("olx", withoutPrice).Price);
        // Sem seção de localização: sem vínculo estrutural com a página do anúncio.
        var noLocation = Lines("# PC Gamer Ryzen 5 5600", "Aceito troca por PS5 de R$ 3.999", "R$ 3.150", "Descrição", "Computador completo e funcionando.");
        Assert.Null(PageExtraction.Parse("olx", noLocation).Price);
    }

    [Fact]
    public void Olx_InlineRecommendations_NeverBecomeThePrice()
    {
        // Recomendação no meio da linha, após o preço isolado: ignorada; antes dele (sem linha isolada): desconhecido.
        var afterMain = Lines("# PC Gamer Ryzen 5 5600", "Descrição", "Computador completo funcionando perfeitamente.", "Localização", "Ribeirão Preto, SP",
            "R$ 3.150", "Você também pode gostar: PS5 Slim R$ 3.999");
        Assert.Equal(3150m, PageExtraction.Parse("olx", afterMain).Price);
        var onlyInline = Lines("# PC Gamer Ryzen 5 5600", "Descrição", "Computador completo funcionando perfeitamente.", "Localização", "Ribeirão Preto, SP",
            "Patrocinado PC Gamer outro vendedor R$ 2.999", "R$ 3.150");
        Assert.Null(PageExtraction.Parse("olx", onlyInline).Price);
        var sameLine = Lines("# PC Gamer Ryzen 5 5600", "Descrição", "Computador completo funcionando perfeitamente.", "Localização", "Ribeirão Preto, SP",
            "R$ 3.150 PS5 Slim R$ 3.999 Monitor R$ 899");
        Assert.Null(PageExtraction.Parse("olx", sameLine).Price);
    }

    [Fact]
    public void Facebook_OnlyStructuredPriceFieldOrValueRightBelowTheTitle()
    {
        // Sem campo Price e sem valor logo abaixo do título: o primeiro R$ qualquer da página não vale.
        var anyLine = Lines("# Notebook Gamer Acer Nitro 5", "Description", "Notebook em bom estado. Aceito troca por PS5 R$4,000.", "Location", "Altinópolis, SP");
        Assert.Null(PageExtraction.Parse("facebook-marketplace", anyLine).Price);
        // Campo Price com valor de troca em outra linha: só o campo conta.
        var field = Lines("# Notebook Gamer Acer Nitro 5", "Aceito troca por PS5 R$4,000", "", "Price R$2,300", "Location", "Altinópolis, SP");
        Assert.Equal(2300m, PageExtraction.Parse("facebook-marketplace", field).Price);
        // Campo Price cujo valor não é isolado (texto de troca): desconhecido.
        var polluted = Lines("# Notebook Gamer Acer Nitro 5", "Price", "Troca por PS5 R$4,000", "Location", "Altinópolis, SP");
        Assert.Null(PageExtraction.Parse("facebook-marketplace", polluted).Price);
        // Valor isolado logo abaixo do título do próprio anúncio.
        var belowTitle = Lines("# Notebook Gamer Acer Nitro 5", "R$2,300", "Location", "Altinópolis, SP");
        Assert.Equal(2300m, PageExtraction.Parse("facebook-marketplace", belowTitle).Price);
        // Recomendações depois do preço: descartadas.
        var recs = Lines("# Notebook Gamer Acer Nitro 5", "Price", "R$2,300", "Location", "Altinópolis, SP", "Similar items", "PS5 R$4,000");
        Assert.Equal(2300m, PageExtraction.Parse("facebook-marketplace", recs).Price);
    }

    [Fact]
    public void Facebook_StructuredFormat_ReadsPriceAndLocation_And_ThousandsCommaMeans2300()
    {
        var page = PageExtraction.Parse("facebook-marketplace", FbStructured);
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Equal("Notebook Gamer Acer Nitro 5", page.Title);
        Assert.Equal(2300m, page.Price);
        Assert.Equal("Altinópolis, SP", page.Location);
        Assert.DoesNotContain("PS5", page.Description ?? "");
    }

    [Theory]
    [InlineData("2,300", true, "2300")]
    [InlineData("850", true, "850")]
    [InlineData("2.300,00", true, "2300")]
    [InlineData("2,300.50", true, "2300.5")]
    [InlineData("2.300", true, null)]   // milhar ou decimal? ambíguo no Facebook
    [InlineData("2,30", true, null)]    // ambíguo no Facebook
    [InlineData("1.500", false, "1500")]
    [InlineData("1.500,50", false, "1500.5")]
    [InlineData("1,500", false, null)]  // não existe em formato brasileiro
    [InlineData("12.34", false, null)]
    public void ParseAmount_AmbiguityIsUnknown(string text, bool facebook, string? expected)
    {
        var value = PageExtraction.ParseAmount(text, facebook);
        decimal? want = expected is null ? null : decimal.Parse(expected, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal(want, value);
    }

    [Fact]
    public void Facebook_AmbiguousPrice_IsUnknown_NotGuessed()
    {
        var raw = FbStructured.Replace("R$2,300", "R$2.300");
        var page = PageExtraction.Parse("facebook-marketplace", raw);
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Null(page.Price);
    }

    [Theory]
    [InlineData("olx", "Este anúncio foi removido ou não está mais disponível. Veja outros anúncios parecidos na OLX para você.")]
    [InlineData("olx", "Just a moment... Verificando se você é humano. Enable JavaScript and cookies to continue to the site.")]
    [InlineData("facebook-marketplace", "Log in or sign up to view this content. Price R$2,300 Location Altinópolis, SP. Entrar no Facebook")]
    [InlineData("olx", "")]
    [InlineData("olx", "curto")]
    public void BlockedRemovedOrEmptyPages_AreUnavailable(string source, string raw)
    {
        var page = PageExtraction.Parse(source, raw);
        Assert.Equal(PageStatus.Unavailable, page.Status);
        Assert.Null(page.Price);
        Assert.Null(page.Location);
    }

    [Fact]
    public void PageThatOnlyShowsRecommendations_IsUnavailable()
    {
        var raw = Lines("Anúncios recomendados", "PS5 Slim R$ 3.999", "Monitor Samsung R$ 899", "Cadeira gamer R$ 700 em Rio Branco, AC");
        var page = PageExtraction.Parse("olx", raw);
        Assert.Equal(PageStatus.Unavailable, page.Status);
        Assert.Null(page.Price);
    }

    // ---------- cabeçalhos genéricos (cookies/privacidade/login) ----------

    const string RealTitle = "Pc Gamer Completo Novo Na caixa";

    // Cabeçalho de privacidade ANTES do anúncio; descrição sem rótulo "Descrição", seguida de detalhes, localização, preço principal, Pix e recomendações.
    static readonly string OlxWithPrivacyBanner = Lines(
        "## Controle sua privacidade", "",
        "Usamos cookies para melhorar sua experiência. Você pode aceitar ou gerenciar suas preferências.", "Aceitar tudo", "",
        "# " + RealTitle, "",
        "SETUP GAMER COMPLETO - LIGA E JOGA - R$3.150", "Ryzen 5 5600, 16GB de RAM, SSD de 500GB, fonte 600W.", "",
        "Detalhes", "Categoria", "Computadores", "",
        "Localização", "Ribeirão Preto, SP", "",
        "R$ 3.150", "R$ 3.055", "no Pix", "12x de R$ 262,50", "",
        "Anúncios recomendados", "PS5 Slim R$ 3.999", "Monitor Samsung R$ 899");

    [Fact]
    public void Olx_PrivacyHeadingBeforeTheListing_TitleDescriptionAndPriceComeFromTheListing()
    {
        var page = PageExtraction.Parse("olx", OlxWithPrivacyBanner);
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Equal(RealTitle, page.Title);
        Assert.Equal(3150m, page.Price); // nunca o Pix (3.055), a parcela nem o valor de recomendações
        Assert.Equal("Ribeirão Preto, SP", page.Location);
        Assert.StartsWith("SETUP GAMER COMPLETO - LIGA E JOGA - R$3.150", page.Description);
        Assert.Contains("Ryzen 5 5600", page.Description);
        foreach (var leaked in new[] { "privacidade", "cookies", "Aceitar", "Detalhes", "Computadores", "Ribeirão", "PS5", "Samsung" })
            Assert.DoesNotContain(leaked, page.Description ?? "");
    }

    [Fact]
    public void Olx_PrivacyHeadingBeforeTheListing_WithLabeledDescription_StopsAtDetailsAndLocation()
    {
        var raw = Lines("## Controle sua privacidade", "Usamos cookies para melhorar a navegação neste site.", "",
            "# " + RealTitle, "", "Descrição", "SETUP GAMER COMPLETO - LIGA E JOGA - R$3.150", "Ryzen 5 5600, 16GB.", "",
            "Detalhes", "Marca", "Montado", "Localização", "Ribeirão Preto, SP", "", "R$ 3.150", "R$ 3.055", "no Pix", "",
            "Anúncios recomendados", "PS5 Slim R$ 3.999");
        var page = PageExtraction.Parse("olx", raw);
        Assert.Equal(RealTitle, page.Title);
        Assert.Equal(3150m, page.Price);
        Assert.Equal("SETUP GAMER COMPLETO - LIGA E JOGA - R$3.150 Ryzen 5 5600, 16GB.", Regex.Replace(page.Description ?? "", @"\s+", " "));
    }

    [Fact]
    public void Facebook_PrivacyHeadingBeforeTheListing_UsesTheListingTitle_ForTitleAndPrice()
    {
        var below = Lines("## Controle sua privacidade", "Usamos cookies para melhorar sua experiência no site.", "",
            "# Notebook Gamer Acer Nitro 5", "R$2,300", "", "Description", "Notebook em bom estado, bateria dura duas horas.", "",
            "Location", "Altinópolis, SP", "", "Similar items", "PS5 R$4,000");
        var page = PageExtraction.Parse("facebook-marketplace", below);
        Assert.Equal("Notebook Gamer Acer Nitro 5", page.Title);
        Assert.Equal(2300m, page.Price);
        Assert.Equal("Notebook em bom estado, bateria dura duas horas.", page.Description);
        Assert.Equal("Altinópolis, SP", page.Location);

        // Sem rótulo "Description": o texto logo abaixo do título confiável, até o rótulo da próxima seção.
        var unlabeled = Lines("## Privacy and cookies", "We use cookies to improve your experience.", "",
            "# Notebook Gamer Acer Nitro 5", "Notebook em bom estado, bateria dura duas horas.", "", "Location", "Altinópolis, SP");
        var p2 = PageExtraction.Parse("facebook-marketplace", unlabeled);
        Assert.Equal("Notebook Gamer Acer Nitro 5", p2.Title);
        Assert.Equal("Notebook em bom estado, bateria dura duas horas.", p2.Description);
        Assert.Null(p2.Price);
    }

    [Fact]
    public void OnlyPrivacyHeading_IsUnavailable_KeepsCandidateTitle_AndInventsNothing()
    {
        var raw = Lines("## Controle sua privacidade", "",
            "Usamos cookies e tecnologias semelhantes para melhorar sua experiência. Você pode aceitar ou gerenciar suas preferências.", "Aceitar tudo", "Gerenciar preferências");
        foreach (var source in new[] { "olx", "facebook-marketplace" })
        {
            var page = PageExtraction.Parse(source, raw);
            Assert.NotEqual("Controle sua privacidade", page.Title);
            Assert.Null(page.Title);
            Assert.Null(page.Price);
            Assert.Null(page.Location);
            Assert.Null(page.Description); // nunca texto do aviso de cookies
            Assert.Equal(PageStatus.Unavailable, page.Status);
        }
        // Mesmo que uma leitura devolva o cabeçalho genérico como título, o título do candidato é preservado e nada é inventado.
        var candidate = new ListingInput("olx", "111111111", UrlA, RealTitle, null, null, IndexedListing.Compose(false, null), [], null);
        var applied = TavilyListingSearch.ApplyPage(candidate, new PageData(PageStatus.Ok, "Controle sua privacidade", null, null, null, ""));
        Assert.NotNull(applied);
        Assert.Equal(RealTitle, applied!.Title);
        Assert.Null(applied.Price);
        Assert.Null(applied.Location);
        // Sem título confiável em lugar nenhum (candidato também genérico): descartado, não importado com título de interface.
        Assert.Null(TavilyListingSearch.ApplyPage(candidate with { Title = "Controle sua privacidade" }, new PageData(PageStatus.Ok, null, 3150m, null, null, "")));
    }

    [Theory]
    [InlineData("Controle sua privacidade", true)]
    [InlineData("Aviso de cookies", true)]
    [InlineData("Política de Privacidade", true)]
    [InlineData("Gerenciar cookies", true)]
    [InlineData("Privacy and cookies", true)]
    [InlineData("Entrar", true)]
    [InlineData("Menu", true)]
    [InlineData("OLX", true)]
    [InlineData("Facebook Marketplace", true)]
    [InlineData("Detalhes", true)]
    [InlineData("Anúncios", false)]
    [InlineData(RealTitle, false)]
    [InlineData("Capa de privacidade para notebook", false)]
    [InlineData("Notebook com tela de privacidade 15 polegadas", false)]
    [InlineData("PC Gamer Ryzen 5 5600", false)]
    public void GenericHeadings_AreRecognized_RealTitlesAreNot(string text, bool generic) =>
        Assert.Equal(generic, PageExtraction.IsGenericHeading(text));

    [Fact]
    public async Task Search_PrivacyBannerPage_KeepsRealTitleAndReadsPrice_AndPrivacyOnlyPageKeepsCandidateTitle()
    {
        var good = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson((RealTitle, UrlA, "x")))
            : (HttpStatusCode.OK, ExtractJson(Scripted.ExtractUrl(body), OlxWithPrivacyBanner)));
        var ok = (await Search(good).FindAsync("olx", OlxProfile, CancellationToken.None)).Listings.Single();
        Assert.Equal(RealTitle, ok.Title);
        Assert.Equal(3150m, ok.Price);
        Assert.Contains("SETUP GAMER COMPLETO", ok.Description);
        Assert.DoesNotContain("privacidade", ok.Description);

        var onlyPrivacy = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson((RealTitle, UrlA, "x")))
            : (HttpStatusCode.OK, ExtractJson(Scripted.ExtractUrl(body), "## Controle sua privacidade\n\nUsamos cookies e tecnologias semelhantes para melhorar sua experiência neste site.\n\nAceitar tudo")));
        var kept = (await Search(onlyPrivacy).FindAsync("olx", OlxProfile, CancellationToken.None)).Listings.Single();
        Assert.Equal(RealTitle, kept.Title);
        Assert.Null(kept.Price);
        Assert.Null(kept.Location);
        Assert.StartsWith(IndexedListing.NoPageDataMarker, kept.Description);
        Assert.DoesNotContain("cookies", kept.Description);
    }

    // ---------- OLX em texto simples: descrição ancorada no título conhecido do candidato ----------

    const string PlainCandidate = RealTitle + " - Computadores e Desktops";
    const string PlainDesc = "SETUP GAMER COMPLETO - LIGA E JOGA - R$3.150 Processador: Intel Core i3 9ª 9100 Placa de vídeo: GTX 1650 Memória: 16GB RAM SSD 480GB Fonte 500W";

    // Detalhes, localização, preço principal (+ Pix/parcelas) e recomendações — inclusive um card recomendado com o MESMO título.
    static readonly string[] PlainTail =
    [
        "Detalhes", "Categoria", "Computadores", "", "Localização", "Ribeirão Preto, SP", "",
        "R$ 3.150", "R$ 3.055", "no Pix", "12x de R$ 262,50", "",
        "Anúncios recomendados", "PS5 Slim R$ 3.999", RealTitle, "Outro PC Ryzen R$ 2.000",
    ];

    static string PlainPage(string[] head, params string[] body) => Lines([.. head, .. body, .. PlainTail]);

    static readonly string[] PlainHead = ["Voltar", "Início > Computadores e Desktops", "Baixe o app da OLX e anuncie grátis", ""];

    // Formato real observado: sem "#", sem "Descrição". Título, parágrafo, publicidade, Detalhes, Localização, preço principal.
    static readonly string OlxPlainText = PlainPage(PlainHead, RealTitle, "", PlainDesc, "", "publicidade", "Anuncie aqui a sua marca", "");

    static void AssertNoInterfaceOrOtherAds(string? description)
    {
        foreach (var leaked in new[] { "publicidade", "Anuncie", "Baixe", "Voltar", "Início", "Detalhes", "Categoria", "Computadores", "Ribeirão", "PS5", "Samsung", "Outro PC", "Pix", "12x" })
            Assert.DoesNotContain(leaked, description ?? "");
    }

    [Fact]
    public void Olx_PlainTextPage_LinksCandidateTitleAndExtractsDescriptionAndPrice()
    {
        var page = PageExtraction.Parse("olx", OlxPlainText, PlainCandidate); // candidato com sufixo de categoria da OLX
        Assert.Equal(PageStatus.Ok, page.Status);
        Assert.Equal(RealTitle, page.Title);
        Assert.Equal(3150m, page.Price); // nunca o valor do Pix, a parcela, nem o R$3.150 que está dentro da descrição
        Assert.Equal("Ribeirão Preto, SP", page.Location);
        Assert.Equal(PlainDesc, Regex.Replace(page.Description ?? "", @"\s+", " "));
        Assert.Contains("Processador: Intel Core i3", page.Description);
        Assert.Contains("Memória: 16GB RAM", page.Description);
        AssertNoInterfaceOrOtherAds(page.Description);

        // Também com o título do candidato sem sufixo, em outra caixa e com acentos/markdown diferentes na página.
        var page2 = PageExtraction.Parse("olx", PlainPage(PlainHead, "**" + RealTitle.ToUpperInvariant() + "**", PlainDesc, "Publicidade"), RealTitle);
        Assert.Equal(PlainDesc, Regex.Replace(page2.Description ?? "", @"\s+", " "));
        Assert.Equal(3150m, page2.Price);
    }

    [Fact]
    public void Olx_PlainTextPage_WithoutCandidateTitle_OrForFacebook_KeepsPreviousBehavior()
    {
        var noTitle = PageExtraction.Parse("olx", OlxPlainText); // chamada antiga: sem título do candidato
        Assert.Null(noTitle.Description);
        Assert.Null(noTitle.Title);
        Assert.Equal(3150m, noTitle.Price);
        Assert.Equal("Ribeirão Preto, SP", noTitle.Location);

        var facebook = PageExtraction.Parse("facebook-marketplace", OlxPlainText, PlainCandidate);
        Assert.Null(facebook.Description);
        Assert.Null(facebook.Title);
    }

    [Theory]
    [InlineData("Notebook Dell Inspiron 15 Core i5 - Computadores e Desktops")] // título de outro anúncio
    [InlineData("Pc Gamer Completo Novo Na caixa com garantia - Computadores e Desktops")] // a página tem só parte do título
    [InlineData("Pc Gamer Completo Novo - Computadores e Desktops")]                        // o título é só parte da linha: sem busca por trecho
    [InlineData("Pc Gamer Completo Novo Na caixa - Eletrodomésticos")]                      // sufixo desconhecido não é removido: sem correspondência
    [InlineData("Pc Gamer Completo Novo Na caixa - Computadores e Desktops - OLX")]
    [InlineData("Computadores e Desktops")]                                                   // nome de categoria
    [InlineData("Controle sua privacidade")]                                                  // texto de interface
    [InlineData("OLX")]
    [InlineData("")]
    [InlineData(null)]
    public void Olx_PlainTextPage_DivergentGenericOrEmptyCandidateTitle_InfersNoDescription(string? candidateTitle)
    {
        var page = PageExtraction.Parse("olx", OlxPlainText, candidateTitle);
        Assert.Null(page.Description);
        Assert.Null(page.Title);
        Assert.Equal(3150m, page.Price); // preço e local continuam vindo da estrutura da página
        Assert.Equal("Ribeirão Preto, SP", page.Location);
    }

    [Fact]
    public void Olx_PlainTextPage_ShortOrVagueTitle_IsNotSpecificEnough()
    {
        // A linha existe e é única, mas "Pc Gamer" (2 palavras) não identifica um anúncio.
        var raw = PlainPage(PlainHead, "Pc Gamer", "Computador completo funcionando perfeitamente em ótimo estado.", "publicidade");
        foreach (var candidate in new[] { "Pc Gamer", "Pc Gamer - Computadores e Desktops", "PC" })
        {
            var page = PageExtraction.Parse("olx", raw, candidate);
            Assert.Null(page.Description);
            Assert.Null(page.Title);
        }
    }

    [Fact]
    public void Olx_PlainTextPage_RepeatedTitleLine_IsAmbiguous_AndInfersNoDescription()
    {
        var raw = PlainPage(PlainHead, RealTitle, PlainDesc, "publicidade", RealTitle, "Texto de outro bloco da página sobre garantia e entrega.");
        var page = PageExtraction.Parse("olx", raw, PlainCandidate);
        Assert.Null(page.Description);
        Assert.Null(page.Title);
        Assert.Equal(3150m, page.Price);
    }

    [Fact]
    public void Olx_PlainTextPage_TitleWithHyphenIsKept_OnlyTheOlxCategorySuffixIsRemoved()
    {
        const string title = "SETUP GAMER - LIGA E JOGA completo i3 16GB";
        var raw = PlainPage(PlainHead, title, "Processador Intel Core i3, memória 16GB, SSD 480GB, fonte 500W.", "publicidade");
        var page = PageExtraction.Parse("olx", raw, title + " - Computadores e Desktops");
        Assert.Equal(title, page.Title);
        Assert.Equal("Processador Intel Core i3, memória 16GB, SSD 480GB, fonte 500W.", page.Description);
        // Cortar no último hífen sem ser categoria da OLX não vincula nada.
        Assert.Null(PageExtraction.Parse("olx", raw, title + " - Eletrodomésticos").Description);
    }

    [Fact]
    public void Olx_PlainTextPage_ExplicitDescriptionLabel_WinsOverTheLinkedTitle()
    {
        var raw = PlainPage(PlainHead, RealTitle, "Linha solta logo abaixo do título que não é a descrição rotulada.", "Descrição", "Texto rotulado da descrição do anúncio, em ótimo estado.");
        var page = PageExtraction.Parse("olx", raw, PlainCandidate);
        Assert.Equal("Texto rotulado da descrição do anúncio, em ótimo estado.", page.Description);
        Assert.Null(page.Title);
    }

    [Fact]
    public void Olx_PlainTextPage_ValidMarkdownHeading_StillWinsOverTheCandidateTitle()
    {
        var raw = PlainPage(["# Outro Titulo Valido Do Anuncio", ""], PlainDesc, "publicidade");
        var page = PageExtraction.Parse("olx", raw, PlainCandidate);
        Assert.Equal("Outro Titulo Valido Do Anuncio", page.Title);
        Assert.StartsWith("SETUP GAMER COMPLETO", page.Description);
    }

    [Fact]
    public void Olx_PlainTextPage_BannersRecommendationsAndOtherAds_NeverEnterTheDescription()
    {
        // Banner de cookies antes do título; publicidade logo abaixo do título (sem descrição); recomendações com o mesmo título e preços.
        var banner = PlainPage(["Controle sua privacidade", "Usamos cookies para melhorar sua experiência.", "Aceitar tudo", ""],
            RealTitle, "", "publicidade", "Anuncie na OLX e venda mais rápido", "");
        var p1 = PageExtraction.Parse("olx", banner, PlainCandidate);
        Assert.Null(p1.Description); // nada entre o título e a publicidade: não se inventa descrição
        Assert.Null(p1.Title);
        Assert.Equal(3150m, p1.Price);

        // Descrição seguida direto pelo bloco de recomendações: o bloco inteiro (e o card com o mesmo título) fica de fora.
        var recs = Lines("Início > Computadores e Desktops", "", RealTitle, "", PlainDesc, "",
            "Anúncios recomendados", "PS5 Slim R$ 3.999", RealTitle, "Monitor Samsung R$ 899");
        var p2 = PageExtraction.Parse("olx", recs, PlainCandidate);
        Assert.Equal(PlainDesc, Regex.Replace(p2.Description ?? "", @"\s+", " "));
        Assert.Null(p2.Price); // sem seção de localização, o valor das recomendações nunca vira preço
        AssertNoInterfaceOrOtherAds(p2.Description);

        // Valor isolado, botão de interface e rótulos de seção também encerram a descrição.
        foreach (var stop in new[] { "R$ 3.150", "Ver telefone", "Enviar mensagem", "Localização", "Detalhes", "Compartilhar" })
        {
            var page = PageExtraction.Parse("olx", PlainPage(PlainHead, RealTitle, PlainDesc, stop, "Texto que não pertence à descrição do anúncio."), PlainCandidate);
            Assert.Equal(PlainDesc, Regex.Replace(page.Description ?? "", @"\s+", " "));
            Assert.DoesNotContain("não pertence", page.Description);
        }
    }

    [Fact]
    public async Task Search_OlxPlainTextPage_ShowsSpecsAndPrice_ButNeverDataFromAnotherUrl()
    {
        var good = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson((PlainCandidate, UrlA, "Recomendado: outro PC por R$ 1")))
            : (HttpStatusCode.OK, ExtractJson(Scripted.ExtractUrl(body), OlxPlainText)));
        var ok = (await Search(good).FindAsync("olx", OlxProfile, CancellationToken.None)).Listings.Single();
        Assert.Equal(RealTitle, ok.Title); // título da página, sem o sufixo de categoria do resultado de busca
        Assert.Equal(3150m, ok.Price);
        Assert.Equal("Ribeirão Preto, SP", ok.Location);
        Assert.StartsWith(IndexedListing.PageDataMarker, ok.Description);
        Assert.Contains("Memória: 16GB RAM", ok.Description);
        Assert.DoesNotContain("PS5", ok.Description);
        Assert.DoesNotContain("R$ 1 ", ok.Description);

        // A página devolvida é de outro anúncio: nada dela (título, preço, local, descrição) é aceito.
        var other = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson((PlainCandidate, UrlA, "x")))
            : (HttpStatusCode.OK, ExtractJson("https://sp.olx.com.br/regiao/outro-pc-999999999", OlxPlainText)));
        var result = await Search(other).FindAsync("olx", OlxProfile, CancellationToken.None);
        var kept = result.Listings.Single();
        Assert.Equal(PlainCandidate, kept.Title);
        Assert.Null(kept.Price);
        Assert.Null(kept.Location);
        Assert.StartsWith(IndexedListing.NoPageDataMarker, kept.Description);
        Assert.DoesNotContain("SETUP", kept.Description);
        Assert.Contains("111111111", result.Unavailable!);
    }

    [Fact]
    public async Task ReadPages_OlxPlainTextPage_UsesTheStoredTitleAsAnchor()
    {
        var handler = new Scripted((path, body) => (HttpStatusCode.OK, ExtractJson(Scripted.ExtractUrl(body), OlxPlainText)));
        var stored = new ListingInput("olx", "111111111", UrlA, RealTitle, null, null, IndexedListing.Compose(false, null), [], null);
        var read = Assert.Single((await Search(handler).ReadPagesAsync("olx", [stored], CancellationToken.None)).Listings);
        Assert.Equal(3150m, read.Price);
        Assert.Contains("Processador: Intel Core i3", read.Description);
    }

    // ---------- alerta de preço suspeito (fonte do alerta no cartão) ----------

    [Fact]
    public void PriceSanity_FlagsSymbolicPrice_ButNotCommonBargains()
    {
        Assert.NotNull(PriceSanity.Check(1m, null)); // R$ 1: simbólico
        Assert.NotNull(PriceSanity.Check(1m, new ComparablePrice(1600m, 3, -99.9)));
        Assert.Null(PriceSanity.Check(3150m, null));
        Assert.Null(PriceSanity.Check(960m, new ComparablePrice(1600m, 3, -40))); // pechincha comum (40% abaixo): sem alerta
        Assert.Null(PriceSanity.Check(null, null));
    }

    // ---------- URL divergente ----------

    [Fact]
    public void ReturnedUrlMustBeTheSameListing()
    {
        const string requested = "https://sp.olx.com.br/regiao/pc-gamer-ryzen-5-111111111";
        Assert.True(TavilyListingSearch.SameListing("olx", requested, "https://sp.olx.com.br/regiao/pc-gamer-ryzen-5-111111111?x=1"));
        Assert.True(TavilyListingSearch.SameListing("olx", requested, "https://rj.olx.com.br/regiao/outro-slug-111111111"));
        Assert.False(TavilyListingSearch.SameListing("olx", requested, "https://sp.olx.com.br/regiao/outro-pc-999999999"));
        Assert.False(TavilyListingSearch.SameListing("olx", requested, null));
        Assert.False(TavilyListingSearch.SameListing("olx", requested, "https://evil.test/pc-111111111"));
    }

    // ---------- busca + extração (HTTP simulado) ----------

    const string UrlA = "https://sp.olx.com.br/regiao/pc-gamer-ryzen-5-111111111";
    const string UrlB = "https://sp.olx.com.br/regiao/computador-i5-222222222";
    const string UrlC = "https://sp.olx.com.br/regiao/pc-completo-333333333";

    sealed class Vault(string? key) : ISecretVault
    {
        public string? Get(string name) => key;
        public void Put(string name, string? value) { }
    }

    sealed class Scripted(Func<string, string, (HttpStatusCode Status, string Body)> respond) : HttpMessageHandler
    {
        public readonly List<string> Calls = [];
        public readonly List<string> ExtractBodies = [];
        public static string ExtractUrl(string body)
        {
            using var d = JsonDocument.Parse(body);
            return d.RootElement.GetProperty("urls")[0].GetString()!;
        }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = await request.Content!.ReadAsStringAsync(ct);
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/extract", StringComparison.Ordinal)) ExtractBodies.Add(body);
            Calls.Add(path.EndsWith("/extract", StringComparison.Ordinal) ? "extract:" + ExtractUrl(body) : path.TrimStart('/'));
            var (status, text) = respond(path, body);
            return new HttpResponseMessage(status) { Content = new StringContent(text) };
        }
    }

    sealed class Factory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    static string SearchJson(params (string Title, string Url, string Content)[] items) =>
        JsonSerializer.Serialize(new { results = items.Select(i => new { title = i.Title, url = i.Url, content = i.Content }) });

    static string ExtractJson(string url, string raw) =>
        JsonSerializer.Serialize(new { results = new[] { new { url, raw_content = raw } }, failed_results = Array.Empty<object>() });

    static readonly ProfileDto OlxProfile = new() { Name = "PC Gamer", Sources = ["olx"] };

    static TavilyListingSearch Search(Scripted handler, Func<string, string, bool>? needs = null, string provider = "tavily", string? key = "test-key") =>
        new(new Factory(handler), new Vault(key), () => provider, needs);

    static (HttpStatusCode, string) ThreeCandidates(string path, string body, Func<string, (HttpStatusCode, string)> extract)
    {
        if (path.EndsWith("/search", StringComparison.Ordinal))
            return (HttpStatusCode.OK, SearchJson(
                ("PC Gamer Ryzen 5 5600", UrlA, "Recomendado: outro PC por R$ 1 em Rio Branco, AC"),
                ("Computador i5 completo", UrlB, "R$ 99"),
                ("PC completo", UrlC, "R$ 12.345")));
        return extract(Scripted.ExtractUrl(body));
    }

    [Fact]
    public async Task PartialExtractionErrors_AreReportedAndNeverInventData()
    {
        var handler = new Scripted((path, body) => ThreeCandidates(path, body, url => url switch
        {
            UrlA => (HttpStatusCode.OK, ExtractJson(url, OlxGood)),
            UrlB => (HttpStatusCode.OK, ExtractJson(url, "Este anúncio foi removido ou não está mais disponível. Veja outros anúncios parecidos.")),
            _ => (HttpStatusCode.OK, ExtractJson("https://sp.olx.com.br/regiao/outro-999999999", OlxGood)), // URL divergente
        }));
        var result = await Search(handler).FindAsync("olx", OlxProfile, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal(3, result.Listings.Count);
        var good = result.Listings.Single(l => l.SourceId == "111111111");
        Assert.Equal(3500m, good.Price);
        Assert.Equal("Ribeirão Preto, SP", good.Location);
        Assert.StartsWith(IndexedListing.PageDataMarker, good.Description);
        foreach (var bad in result.Listings.Where(l => l.SourceId != "111111111"))
        {
            Assert.Null(bad.Price); // nem o trecho de busca, nem a página de outro anúncio
            Assert.Null(bad.Location);
            Assert.StartsWith(IndexedListing.NoPageDataMarker, bad.Description);
            Assert.DoesNotContain("R$", bad.Description);
        }
        var stats = result.Stats!;
        Assert.Equal(3, stats.Found);
        Assert.Equal(3, stats.ExtractAttempts);
        Assert.Equal(1, stats.Extracted);
        Assert.Equal(2, stats.ExtractFailed);
        Assert.Equal(0, stats.ExtractSkipped);
        Assert.Null(stats.ExtractStopReason);
        // Uma pesquisa e uma extração por URL exata do anúncio.
        Assert.Equal(new[] { "search", "extract:" + UrlA, "extract:" + UrlB, "extract:" + UrlC }, handler.Calls.ToArray());
    }

    [Fact]
    public async Task RateLimitStopsFurtherExtractions_ButKeepsCandidates()
    {
        var handler = new Scripted((path, body) => ThreeCandidates(path, body, url => url == UrlA
            ? (HttpStatusCode.OK, ExtractJson(url, OlxGood))
            : (HttpStatusCode.TooManyRequests, "{\"detail\":{\"error\":\"limite\"}}")));
        var result = await Search(handler).FindAsync("olx", OlxProfile, CancellationToken.None);
        var stats = result.Stats!;
        Assert.Equal(3, result.Listings.Count);
        Assert.Equal(2, stats.ExtractAttempts); // a terceira não foi tentada
        Assert.Equal(1, stats.Extracted);
        Assert.Equal(2, stats.ExtractFailed);
        Assert.Contains("429", stats.ExtractStopReason);
    }

    [Fact]
    public async Task Extraction_UsesAdvancedDepth_OneExactUrlPerRequest_Markdown()
    {
        var handler = new Scripted((path, body) => ThreeCandidates(path, body, url => (HttpStatusCode.OK, ExtractJson(url, OlxGood))));
        var result = await Search(handler).FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Equal(3, result.Stats!.Extracted);
        Assert.Equal(3, handler.ExtractBodies.Count);
        foreach (var body in handler.ExtractBodies)
        {
            using var d = JsonDocument.Parse(body);
            Assert.Equal("advanced", d.RootElement.GetProperty("extract_depth").GetString()); // "basic" falhou em teste real da OLX
            Assert.Equal("markdown", d.RootElement.GetProperty("format").GetString());
            Assert.Equal(1, d.RootElement.GetProperty("urls").GetArrayLength());
        }
        Assert.Equal(new[] { UrlA, UrlB, UrlC }, handler.ExtractBodies.Select(Scripted.ExtractUrl).ToArray());
        Assert.Equal("advanced", TavilyListingSearch.ExtractDepth);
    }

    [Theory]
    [InlineData(401, true)]
    [InlineData(429, true)]
    [InlineData(432, true)]
    [InlineData(433, true)]
    [InlineData(500, false)]
    [InlineData(503, false)]
    public async Task ExtractHttpErrors_AreClassified_FatalStopsImmediately_TransientStopsAfterThreeInARow(int status, bool fatal)
    {
        var handler = new Scripted((path, body) => ThreeCandidates(path, body, _ => ((HttpStatusCode)status, "{\"detail\":{\"error\":\"x\"}}")));
        var result = await Search(handler).FindAsync("olx", OlxProfile, CancellationToken.None);
        var stats = result.Stats!;
        Assert.Null(result.Error);
        Assert.Equal(3, result.Listings.Count); // candidatos salvos sem dados, nunca perdidos
        Assert.All(result.Listings, l => { Assert.Null(l.Price); Assert.StartsWith(IndexedListing.NoPageDataMarker, l.Description); });
        Assert.Equal(0, stats.Extracted);
        Assert.Equal(3, stats.ExtractFailed);
        Assert.Equal(fatal ? 1 : 3, stats.ExtractAttempts);
        Assert.NotNull(stats.ExtractStopReason);
        if (fatal) Assert.Contains(status.ToString(), stats.ExtractStopReason);
        Assert.Empty(result.Unavailable!); // erro/limite não é "página indisponível": não entra no backoff
    }

    [Fact]
    public async Task ExtractNetworkErrorOrMalformedJson_IsAFailure_NotAnException_AndNotUnavailable()
    {
        var network = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson(("PC Gamer Ryzen 5 5600", UrlA, "x")))
            : throw new HttpRequestException("rede fora do ar"));
        var r1 = await Search(network).FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Null(r1.Error);
        Assert.Equal(1, r1.Stats!.ExtractFailed);
        Assert.Empty(r1.Unavailable!);

        var malformed = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson(("PC Gamer Ryzen 5 5600", UrlA, "x")))
            : (HttpStatusCode.OK, "isto não é json"));
        var r2 = await Search(malformed).FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Equal(1, r2.Stats!.ExtractFailed);
        Assert.Equal(IndexedListing.NoPageDataMarker, r2.Listings.Single().Description!.Split('\n')[0].TrimEnd());
        Assert.Empty(r2.Unavailable!);
    }

    [Fact]
    public async Task ExtractWithoutResults_OrUnreadablePage_IsUnavailable_AndFeedsTheBackoff()
    {
        var handler = new Scripted((path, body) => ThreeCandidates(path, body, url => url switch
        {
            UrlA => (HttpStatusCode.OK, "{\"results\":[],\"failed_results\":[{\"url\":\"" + url + "\",\"error\":\"blocked\"}]}"),
            UrlB => (HttpStatusCode.OK, ExtractJson(url, "Just a moment... Enable JavaScript and cookies to continue to the site.")),
            _ => (HttpStatusCode.OK, ExtractJson(url, OlxGood)),
        }));
        var result = await Search(handler).FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Equal(new[] { "111111111", "222222222" }, result.Unavailable!.OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.Equal(1, result.Stats!.Extracted);
    }

    [Fact]
    public async Task ReadPages_ReadsOnlyValidExactUrls_WithoutSearching_AndReturnsOnlyReadListings()
    {
        var handler = new Scripted((path, body) => Scripted.ExtractUrl(body) switch
        {
            UrlA => (HttpStatusCode.OK, ExtractJson(UrlA, OlxGood)),
            _ => (HttpStatusCode.OK, ExtractJson(Scripted.ExtractUrl(body), "Este anúncio foi removido ou não está mais disponível. Veja outros anúncios.")),
        });
        ListingInput Old(string id, string url) => new("olx", id, url, "PC Gamer Ryzen 5 5600", null, null, IndexedListing.Compose(false, null), [], null);
        var candidates = new[] { Old("111111111", UrlA), Old("222222222", UrlB), Old("999999999", "https://evil.test/pc-999999999"), Old("888888888", "https://sp.olx.com.br/servicos/pc-888888888") };
        var result = await Search(handler).ReadPagesAsync("olx", candidates, CancellationToken.None);

        Assert.Null(result.Error);
        Assert.Equal(new[] { "extract:" + UrlA, "extract:" + UrlB }, handler.Calls.ToArray()); // nenhuma pesquisa; URL inválida nunca gasta extração
        Assert.All(handler.ExtractBodies, b => Assert.Contains("\"advanced\"", b));
        var read = Assert.Single(result.Listings);
        Assert.Equal(3500m, read.Price);
        Assert.Equal(new[] { "222222222" }, result.Unavailable!.ToArray());
        Assert.Equal(1, result.Stats!.Extracted);
        Assert.Equal(2, result.Stats.ExtractAttempts);

        var off = await Search(handler, provider: "none").ReadPagesAsync("olx", candidates, CancellationToken.None);
        Assert.Contains("Tavily", off.Error);
        Assert.Equal(2, handler.Calls.Count); // sem novas chamadas
    }

    [Fact]
    public async Task CancellationStopsBeforeSpendingMoreExtractions()
    {
        using var cts = new CancellationTokenSource();
        var handler = new Scripted((path, body) =>
        {
            var r = ThreeCandidates(path, body, url => (HttpStatusCode.OK, ExtractJson(url, OlxGood)));
            if (!path.EndsWith("/search", StringComparison.Ordinal)) cts.Cancel(); // usuário cancela durante a primeira extração
            return r;
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Search(handler).FindAsync("olx", OlxProfile, cts.Token));
        Assert.Single(handler.Calls, c => c.StartsWith("extract:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AlreadyReadOrManualListings_AreNotExtractedAgain()
    {
        var handler = new Scripted((path, body) => ThreeCandidates(path, body, url => (HttpStatusCode.OK, ExtractJson(url, OlxGood))));
        var result = await Search(handler, needs: (_, id) => id != "222222222").FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Equal(1, result.Stats!.ExtractSkipped);
        Assert.Equal(2, result.Stats.ExtractAttempts);
        Assert.DoesNotContain("extract:" + UrlB, handler.Calls);
        Assert.Equal(3, result.Listings.Count);
    }

    [Fact]
    public async Task DuplicateResultsAreDeduplicated_AndCandidatesAreLimited()
    {
        var items = Enumerable.Range(0, 12).Select(i => ($"PC {i}", $"https://sp.olx.com.br/regiao/pc-{i}-1000000{i:00}", "x"))
            .Append(("PC duplicado", "https://rj.olx.com.br/outra/slug-100000000", "x")).ToArray();
        var handler = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson(items))
            : (HttpStatusCode.OK, ExtractJson(Scripted.ExtractUrl(body), "curto")));
        var result = await Search(handler).FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Equal(TavilyListingSearch.MaxCandidates, result.Listings.Count);
        Assert.Equal(result.Listings.Count, result.Listings.Select(l => l.SourceId).Distinct().Count());
        Assert.True(handler.Calls.Count(c => c.StartsWith("extract:", StringComparison.Ordinal)) <= TavilyListingSearch.MaxCandidates);
    }

    [Fact]
    public async Task GenericSearchTitleWithoutReadablePage_IsNotImported()
    {
        const string fb = "https://www.facebook.com/marketplace/item/123456789";
        var handler = new Scripted((path, body) => path.EndsWith("/search", StringComparison.Ordinal)
            ? (HttpStatusCode.OK, SearchJson(("Facebook", fb, "Marketplace")))
            : (HttpStatusCode.OK, ExtractJson(fb, "Log in or sign up to view this content. Entrar no Facebook para continuar usando.")));
        var result = await Search(handler).FindAsync("facebook-marketplace", OlxProfile, CancellationToken.None);
        Assert.Empty(result.Listings);
        Assert.Equal(1, result.Stats!.ExtractFailed);
    }

    [Fact]
    public async Task MissingSearchProviderOrKey_IsReportedWithoutAnyHttpCall()
    {
        var handler = new Scripted((_, _) => (HttpStatusCode.OK, "{}"));
        var off = await Search(handler, provider: "none").FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Contains("Tavily", off.Error);
        var noKey = await Search(handler, key: null).FindAsync("olx", OlxProfile, CancellationToken.None);
        Assert.Contains("chave", noKey.Error);
        Assert.Empty(handler.Calls);
    }

    // ---------- armazenamento: melhorar dados indexados sem perder nada ----------

    static (Database Db, Store Store) NewStore()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        return (db, new Store(db));
    }

    static ListingInput Indexed(string id, string title, decimal? price, string? location, bool page) =>
        new("olx", id, $"https://sp.olx.com.br/regiao/pc-{id}", title, price, location, IndexedListing.Compose(page, page ? "Descrição lida da página" : null), [], null);

    [Fact]
    public void BetterIndexedData_ReplacesIncompleteOne_KeepsStateAndInvalidatesAnalysis()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var first = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer", null, null, false), preserveExisting: true, improveIndexed: true);
        store.SetState(profile.Id, first.ListingId, "favorite");
        store.SaveAnalysis(profile.Id, first.ListingId, first.VersionId, new AnalysisDto());
        Thread.Sleep(30);

        var better = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5", 3500, "Altinópolis, SP", true), preserveExisting: true, improveIndexed: true);
        Assert.True(better.Changed);
        Assert.NotEqual(first.VersionId, better.VersionId);
        var listing = store.GetListing(profile.Id, first.ListingId)!;
        Assert.Equal(3500m, listing.Price);
        Assert.Equal("Altinópolis, SP", listing.Location);
        Assert.Equal("favorite", listing.State); // estado do usuário preservado
        Assert.True(listing.Indexed);
        Assert.Contains(first.ListingId, store.ListingsNeedingAnalysis(profile.Id)); // análise anterior invalidada
        Assert.Equal(3500m, Assert.Single(listing.PriceHistory).Price);

        // Uma nova leitura que falhou nunca apaga o que já foi lido.
        var failedRead = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer", null, null, false), preserveExisting: true, improveIndexed: true);
        Assert.False(failedRead.Changed);
        Assert.Equal(better.VersionId, failedRead.VersionId);
        Assert.Equal(3500m, store.GetListing(profile.Id, first.ListingId)!.Price);

        // Uma nova leitura com preço diferente cria versão nova (e histórico).
        var cheaper = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5", 3200, "Altinópolis, SP", true), preserveExisting: true, improveIndexed: true);
        Assert.True(cheaper.Changed);
        Assert.True(cheaper.PriceChanged);
    }

    [Fact]
    public void LegacyIndexedResult_IsUpgraded_AndLosesTheMisleadingSnippet()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var legacyText = IndexedListing.LegacyMarker + " o trecho pode incluir outros anúncios.\nRecomendado: outro PC por R$ 1";
        var legacy = store.UpsertListing(profile.Id, new ListingInput("olx", "111111111", "https://sp.olx.com.br/regiao/pc-111111111", "PC", null, null, legacyText, [], null));
        Assert.True(store.GetListing(profile.Id, legacy.ListingId)!.Indexed);
        Assert.True(store.NeedsExtraction("olx", "111111111", TimeSpan.FromHours(24)));

        var up = store.UpsertListing(profile.Id, Indexed("111111111", "PC", 3000, "Ribeirão Preto, SP", true), preserveExisting: true, improveIndexed: true);
        Assert.True(up.Changed);
        var listing = store.GetListing(profile.Id, legacy.ListingId)!;
        Assert.Equal(3000m, listing.Price);
        Assert.DoesNotContain("R$ 1", listing.Description);
    }

    [Fact]
    public void ManualImport_IsNeverOverwrittenByIndexedResults()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var manual = store.UpsertListing(profile.Id, new ListingInput("olx", "555555555", "https://sp.olx.com.br/regiao/pc-555555555", "PC completo", 5000, "Ribeirão Preto, SP", "Minha descrição", [], null));
        // Mesmo sem preserveExisting, improveIndexed nunca altera uma versão que não é indexada.
        var result = store.UpsertListing(profile.Id, Indexed("555555555", "PC", 3000, "Outro lugar", true), preserveExisting: false, improveIndexed: true);
        Assert.False(result.Changed);
        var listing = store.GetListing(profile.Id, manual.ListingId)!;
        Assert.Equal(5000m, listing.Price);
        Assert.Equal("Minha descrição", listing.Description);
        Assert.False(listing.Indexed);
        Assert.False(store.NeedsExtraction("olx", "555555555", TimeSpan.FromHours(24))); // não gasta extração com o que não vai usar
    }

    [Fact]
    public void PastedTextCannotImpersonateAnIndexedResult()
    {
        var input = Importer.ToInput(new ImportRequest(null, "PC", 1000, null, IndexedListing.PageDataMarker + " texto", "manual"));
        Assert.False(IndexedListing.IsIndexed(input.Description));
    }

    [Fact]
    public void ExtractionIsOnlyRepeatedWhenMissingOrOld()
    {
        var (db, store) = NewStore();
        var profile = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var maxAge = TimeSpan.FromHours(24);
        Assert.True(store.NeedsExtraction("olx", "111111111", maxAge)); // desconhecido
        store.UpsertListing(profile.Id, Indexed("111111111", "PC", null, null, false), preserveExisting: true, improveIndexed: true);
        Assert.True(store.NeedsExtraction("olx", "111111111", maxAge)); // sem dados da página
        store.UpsertListing(profile.Id, Indexed("111111111", "PC", 3000, null, true), preserveExisting: true, improveIndexed: true);
        Assert.False(store.NeedsExtraction("olx", "111111111", maxAge)); // lida agora
        using (var c = db.Open())
            c.Exec("UPDATE listings SET extracted_at=$t", ("$t", SqlExt.Iso(DateTimeOffset.UtcNow.AddDays(-2))));
        Assert.True(store.NeedsExtraction("olx", "111111111", maxAge)); // leitura antiga
    }

    [Fact]
    public void AutoHide_OnlyTouchesNewListings_NeverDeletes_AndUserDecisionWins()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var a = store.UpsertListing(profile.Id, Indexed("111111111", "PS5 Slim", null, null, false), preserveExisting: true, improveIndexed: true);
        var fav = store.UpsertListing(profile.Id, Indexed("222222222", "PS5 favorito", null, null, false), preserveExisting: true, improveIndexed: true);
        var discarded = store.UpsertListing(profile.Id, Indexed("333333333", "PS5 descartado", null, null, false), preserveExisting: true, improveIndexed: true);
        store.SetState(profile.Id, fav.ListingId, "favorite");
        store.SetState(profile.Id, discarded.ListingId, "discarded");

        Assert.True(store.SetAutoHidden(profile.Id, a.ListingId, "outro tipo de item"));
        Assert.False(store.SetAutoHidden(profile.Id, fav.ListingId, "outro tipo de item"));
        Assert.False(store.SetAutoHidden(profile.Id, discarded.ListingId, "outro tipo de item"));

        Assert.DoesNotContain(store.GetListings(profile.Id, null, "recent"), l => l.Id == a.ListingId);
        Assert.Contains(store.GetListings(profile.Id, "irrelevant", "recent"), l => l.Id == a.ListingId);
        Assert.Equal(3, store.GetListings(profile.Id, "all", "recent").Count); // nada foi apagado
        Assert.DoesNotContain(a.ListingId, store.ListingsNeedingAnalysis(profile.Id)); // não gasta análise
        var counts = store.GetProfile(profile.Id)!.Counts;
        Assert.Equal(1, counts.Irrelevant);
        Assert.Equal(1, counts.Favorite);
        Assert.Equal(1, counts.Discarded);
        Assert.Equal(0, counts.New);

        Assert.False(store.SetAutoHidden(profile.Id, a.ListingId, "outro tipo de item")); // sem mudança
        Assert.True(store.SetAutoHidden(profile.Id, a.ListingId, null)); // deixou de ser irrelevante
        store.SetAutoHidden(profile.Id, a.ListingId, "de novo");
        store.SetState(profile.Id, a.ListingId, "favorite"); // decisão do usuário vence
        Assert.Null(store.GetListing(profile.Id, a.ListingId)!.IrrelevantReason);
    }

    // ---------- tipo de item ----------

    [Theory]
    [InlineData("PS5 Slim 1TB com 2 controles", true)]
    [InlineData("Console PlayStation 5 digital", true)]
    [InlineData("Monitor Gamer 144hz 24 polegadas", true)]
    [InlineData("PC Gamer Ryzen 5 RTX 3060", false)]
    [InlineData("PC gamer aceito troca por PS5", false)]
    [InlineData("PC completo com monitor 24 teclado e mouse", false)]
    [InlineData("Computador sem placa de vídeo, precisa de upgrade", false)]
    [InlineData("Gamer Ryzen 5 5600 RTX 3060 completo aceito PS5", false)] // sem a palavra PC, mas com componentes do tipo procurado
    [InlineData("PC Gamer barato R$ 300", false)]                          // preço baixo não exclui
    [InlineData("Vendo urgente", false)]                                    // título vago = incerto
    public void PcGamerProfile_RejectsOnlyClearlyOtherItemTypes(string title, bool irrelevant)
    {
        var v = ListingRelevance.AssessCategory("PC Gamer", ["pc gamer"], "Quero um PC para jogos; aceito comprar para fazer upgrade", title);
        Assert.Equal(irrelevant, v.Kind == Relevance.Irrelevant);
        if (irrelevant) Assert.False(string.IsNullOrWhiteSpace(v.Reason));
    }

    [Fact]
    public void CategoryCriterionIsGeneric_NotTiedToPcExamples()
    {
        Assert.Equal(Relevance.Irrelevant, ListingRelevance.AssessCategory("Monitor 144hz", ["monitor"], "", "Notebook Dell i5 8GB").Kind);
        Assert.Equal(Relevance.Irrelevant, ListingRelevance.AssessCategory("Celular Samsung", [], "", "Geladeira Brastemp 400L").Kind);
        Assert.Equal(Relevance.Relevant, ListingRelevance.AssessCategory("Monitor 144hz", ["monitor"], "", "Monitor LG 27 polegadas").Kind);
        // Perfil de tipo não reconhecido: nunca exclui.
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessCategory("Violão clássico", [], "", "PS5 Slim").Kind);
    }

    // ---------- região ----------

    static readonly GeoPoint Ribeirao = new(-21.1775, -47.8103);

    [Fact]
    public void RegionVerdicts_UseRadius_AndNeverConfirmUnknownLocation()
    {
        Assert.Equal(Relevance.Relevant, ListingRelevance.AssessRegion(Ribeirao, 200, 60, "SP").Kind);
        Assert.Equal(Relevance.Irrelevant, ListingRelevance.AssessRegion(Ribeirao, 200, null, "AC").Kind); // só o estado, objetivamente longe
        Assert.Equal(Relevance.Irrelevant, ListingRelevance.AssessRegion(Ribeirao, 200, 2300, "AC").Kind);
        Assert.Equal(Relevance.Irrelevant, ListingRelevance.AssessRegion(Ribeirao, 200, 400, "SP").Kind);
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(Ribeirao, 200, 250, "SP").Kind);   // um pouco fora: incerto
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(Ribeirao, 200, null, null).Kind);  // local desconhecido
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(Ribeirao, 200, null, "SP").Kind);  // só o estado não confirma o raio
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(null, 200, 60, "SP").Kind);        // perfil sem origem
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(Ribeirao, null, 2300, "AC").Kind); // perfil sem raio
        var far = ListingRelevance.AssessRegion(Ribeirao, 200, null, "AC");
        Assert.Contains("AC", far.Reason);
        Assert.Contains("200", far.Reason); // motivo fundamentado
    }

    [Fact]
    public void RegionVerdict_GeocodingAndStateContradiction_IsUncertain_NeverHidden()
    {
        // Geocodificação diz 60 km, mas o estado informado (AC) fica a mais de 1.500 km: homônimo ou UF errada; não oculta.
        var contra = ListingRelevance.AssessRegion(Ribeirao, 200, 60, "AC");
        Assert.Equal(Relevance.Uncertain, contra.Kind);
        Assert.Contains("contradizem", contra.Reason);
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(Ribeirao, 200, 100, "AC").Kind);
        // Consistentes (geocodificação em geral igual ou maior que a distância mínima até o estado): segue valendo a geocodificação.
        Assert.Equal(Relevance.Irrelevant, ListingRelevance.AssessRegion(Ribeirao, 200, 2300, "AC").Kind);
        Assert.Equal(Relevance.Relevant, ListingRelevance.AssessRegion(Ribeirao, 200, 60, "SP").Kind);
        // A distância mínima até a caixa do estado nunca prova estar dentro do raio: só o estado (origem dentro dele) continua incerto.
        Assert.Equal(0.0, Regions.DistanceToStateKm(Ribeirao, "SP")!.Value, 6);
        var onlyState = ListingRelevance.AssessRegion(Ribeirao, 200, null, "SP");
        Assert.Equal(Relevance.Uncertain, onlyState.Kind);
        Assert.NotEqual(Relevance.Relevant, onlyState.Kind);
        // Estado vizinho com a caixa encostando na origem: também só incerto.
        Assert.Equal(Relevance.Uncertain, ListingRelevance.AssessRegion(Ribeirao, 200, null, "MG").Kind);
    }

    [Fact]
    public void StateHelpers()
    {
        Assert.Equal("SP", Regions.UfFromText("Altinópolis, SP"));
        Assert.Equal("SP", Regions.UfFromText("Ribeirão Preto - SP"));
        Assert.Equal("AC", Regions.UfFromText("Rio Branco, Acre"));
        Assert.Null(Regions.UfFromText("São Paulo"));
        Assert.Null(Regions.UfFromText("Centro"));
        Assert.Equal("AC", Regions.UfFromOlxUrl("https://ac.olx.com.br/regiao/pc-123456789"));
        Assert.Null(Regions.UfFromOlxUrl("https://www.olx.com.br/regiao/pc-123456789"));
        Assert.True(Regions.DistanceToStateKm(Ribeirao, "AC") > 1500);
        Assert.Equal(0.0, Regions.DistanceToStateKm(Ribeirao, "SP")!.Value, 6);
        Assert.Equal(0.0, Regions.DistanceToStateKm(Ribeirao, "MG")!.Value, 6); // caixas generosas: nunca superestimam a distância
    }

    // ---------- ranking ----------

    [Fact]
    public void IndexedPriceIsEstimatedInRanking_NeverKnown()
    {
        var input = new RankingInput(3500m, null, ItemCondition.Unknown, [], [], Travel.Unknown("sem origem"), [], [], ListingPriceUnconfirmed: true);
        var r = Ranking.Compute(input);
        Assert.Equal(CostKind.Estimated, r.Costs.Listing.Kind);
        Assert.Equal(3500m, r.Costs.Listing.Value);
        Assert.Equal(CostKind.Estimated, r.Costs.Total.Kind);
        Assert.NotEqual(Confidence.High, r.Confidence);
        Assert.Contains(r.Uncertainties, u => u.Contains("busca indexada"));
        var manual = Ranking.Compute(input with { ListingPriceUnconfirmed = false });
        Assert.Equal(CostKind.Known, manual.Costs.Listing.Kind);
    }

    // ---------- execução completa (pesquisa simulada, geocodificação simulada) ----------

    sealed class FixedSearch(ListingSearchResult result) : IListingSearch
    {
        public Task<ListingSearchResult> FindAsync(string source, ProfileDto profile, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }

    sealed class StubGeocoder : IGeocoder
    {
        public readonly List<string> Queries = [];
        public Task<List<GeoResult>> SearchAsync(string query, CancellationToken ct)
        {
            Queries.Add(query);
            var q = query.ToLowerInvariant();
            if (q.Contains("rio branco")) return Task.FromResult(new List<GeoResult> { new("Rio Branco, Acre", -9.97, -67.81) });
            if (q.Contains("altin")) return Task.FromResult(new List<GeoResult> { new("Altinópolis, SP", -21.02, -47.37) });
            if (q.Contains("ribeir")) return Task.FromResult(new List<GeoResult> { new("Ribeirão Preto, SP", -21.1775, -47.8103) });
            return Task.FromResult(new List<GeoResult>());
        }
    }

    sealed class NoRoute : IRouteService
    {
        public Task<(double DistanceKm, double DurationMin)?> DriveAsync(GeoPoint a, GeoPoint b, CancellationToken ct) =>
            Task.FromResult<(double DistanceKm, double DurationMin)?>(null);
    }

    sealed class NoRefs : IReferenceSearch
    {
        public Task<(List<ReferencePrice> Refs, string? Error)> FindAsync(string query, CancellationToken ct) =>
            Task.FromResult((new List<ReferencePrice>(), (string?)null));
    }

    static RunService NewRunService(Store store, IListingSearch? search, StubGeocoder geo)
    {
        var analysis = new AnalysisService(store, null!, new NoRefs(), new TravelService(geo, new NoRoute()), NullLogger<AnalysisService>.Instance);
        return new RunService(store, analysis, NullLogger<RunService>.Instance, search, geo);
    }

    static ProfileDto RibeiraoProfile() => new()
    {
        Name = "PC Gamer",
        Sources = ["olx"],
        Params = new() { Location = "Ribeirão Preto, SP", RadiusKm = 200 },
        Origin = new OriginDto("Ribeirão Preto", -21.1775, -47.8103),
    };

    static ListingInput Candidate(string id, string title, decimal? price, string? location, bool page, string sub = "sp") =>
        new("olx", id, $"https://{sub}.olx.com.br/regiao/item-{id}", title, price, location, IndexedListing.Compose(page, null), [], null);

    [Fact]
    public async Task Run_ImportsRelevantOnes_SkipsWrongTypeAndRegion_AndReportsClearStatus()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var geo = new StubGeocoder();
        var candidates = new List<ListingInput>
        {
            Candidate("111111111", "PC Gamer Ryzen 5 5600", 3500, "Altinópolis, SP", true),
            Candidate("222222222", "PS5 Slim com 2 controles", null, null, false),
            Candidate("333333333", "Computador i5 completo", 2000, "Rio Branco, AC", true, sub: "ac"),
            Candidate("444444444", "Computador gamer completo", null, null, false),
        };
        var found = new ListingSearchResult(candidates, null, new ListingSearchStats(4, 4, 2, 2, 0, null));
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        await NewRunService(store, new FixedSearch(found), geo).ExecuteAsync(run, CancellationToken.None);

        var saved = store.GetListings(profile.Id, "all", "recent");
        Assert.Equal(new[] { "111111111", "444444444" }, saved.Select(l => l.SourceId).OrderBy(x => x, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain(saved, l => l.Title.Contains("PS5"));
        Assert.DoesNotContain(saved, l => l.Location is not null && l.Location.Contains("Rio Branco"));

        var completed = Assert.Single(store.ListRuns(profile.Id));
        Assert.Equal("partial", completed.Status);
        var source = Assert.Single(completed.SourceStatus);
        Assert.Equal("partial", source.Status);
        Assert.Contains("4 anúncio(s) encontrado(s)", source.Message);
        Assert.Contains("2 útil(eis)", source.Message);
        Assert.Contains("2 ignorado(s) por tipo ou região", source.Message);
        Assert.Contains("1 sem preço conhecido", source.Message);
        Assert.Contains("2 indisponível(eis) ou com falha", source.Message);
        Assert.Contains("créditos", source.Message);

        // Preço encontrado entra no ranking como estimativa, nunca como custo conhecido.
        var good = store.GetListing(profile.Id, saved.Single(l => l.SourceId == "111111111").Id)!;
        Assert.True(good.Indexed);
        Assert.Equal(3500m, good.Price);
        Assert.NotNull(good.Analysis);
        Assert.Equal(CostKind.Estimated, good.Analysis!.Costs.Listing.Kind);
        Assert.Equal(CostKind.Estimated, good.Analysis.Costs.Total.Kind);
        // Local desconhecido nunca foi tratado como local: o anúncio sem local continua sem local.
        var unknownLocation = saved.Single(l => l.SourceId == "444444444");
        Assert.Null(unknownLocation.Location);
        Assert.Null(unknownLocation.Price);
    }

    [Fact]
    public async Task Run_ReclassifiesOldIndexedResults_WithoutTouchingManualFavoritesOrDeleting()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var legacyText = IndexedListing.LegacyMarker + " trecho antigo.";
        ListingInput Legacy(string id, string title) => new("olx", id, $"https://sp.olx.com.br/regiao/item-{id}", title, null, null, legacyText, [], null);
        var oldPs5 = store.UpsertListing(profile.Id, Legacy("666666666", "PS5 Slim"));
        var favPs5 = store.UpsertListing(profile.Id, Legacy("777777777", "Console PS5 Digital"));
        store.SetState(profile.Id, favPs5.ListingId, "favorite");
        var manualPs5 = store.UpsertListing(profile.Id, new ListingInput("olx", "888888888", "https://sp.olx.com.br/regiao/item-888888888", "PS5 importado por mim", 3000, null, "Importei manualmente", [], null));
        var oldPc = store.UpsertListing(profile.Id, Legacy("999999999", "Computador gamer"));

        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        await NewRunService(store, new FixedSearch(new ListingSearchResult([], null)), new StubGeocoder()).ExecuteAsync(run, CancellationToken.None);

        Assert.Equal(4, store.GetListings(profile.Id, "all", "recent").Count); // nada apagado
        Assert.NotNull(store.GetListing(profile.Id, oldPs5.ListingId)!.IrrelevantReason);
        Assert.DoesNotContain(store.GetListings(profile.Id, null, "recent"), l => l.Id == oldPs5.ListingId);
        Assert.Null(store.GetListing(profile.Id, favPs5.ListingId)!.IrrelevantReason);
        Assert.Equal("favorite", store.GetListing(profile.Id, favPs5.ListingId)!.State);
        Assert.Null(store.GetListing(profile.Id, manualPs5.ListingId)!.IrrelevantReason); // importação manual é decisão do usuário
        Assert.Equal(3000m, store.GetListing(profile.Id, manualPs5.ListingId)!.Price);
        Assert.Null(store.GetListing(profile.Id, oldPc.ListingId)!.IrrelevantReason);
    }

    [Fact]
    public async Task Run_Cancellation_IsRecordedAsInterrupted()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await NewRunService(store, new FixedSearch(new ListingSearchResult([], null)), new StubGeocoder()).ExecuteAsync(run, cts.Token);
        Assert.Equal("interrupted", Assert.Single(store.ListRuns(profile.Id)).Status);
    }

    [Fact]
    public async Task Run_WithoutSearchService_ReportsSourceUnavailable()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        await NewRunService(store, null, new StubGeocoder()).ExecuteAsync(run, CancellationToken.None);
        var completed = Assert.Single(store.ListRuns(profile.Id));
        Assert.Equal("partial", completed.Status);
        Assert.Equal("unavailable", Assert.Single(completed.SourceStatus).Status);
    }

    [Fact]
    public async Task Run_SourceError_IsReportedAndKeepsPreviousData()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var existing = store.UpsertListing(profile.Id, Candidate("111111111", "PC Gamer Ryzen 5 5600", 3500, "Altinópolis, SP", true));
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        await NewRunService(store, new FixedSearch(new ListingSearchResult([], "Pesquisa indisponível")), new StubGeocoder()).ExecuteAsync(run, CancellationToken.None);
        var completed = Assert.Single(store.ListRuns(profile.Id));
        Assert.Equal("error", Assert.Single(completed.SourceStatus).Status);
        Assert.Equal(3500m, store.GetListing(profile.Id, existing.ListingId)!.Price);
    }

    // ---------- merge: leitura nova sem o preço que já existia ----------

    [Fact]
    public void IndexedMerge_PageWithoutThePriceThatExisted_KeepsThePreviousVersionWhole()
    {
        var old = Indexed("111111111", "PC Gamer Ryzen 5", 3500, "Altinópolis, SP", true);
        var incoming = Indexed("111111111", "PC Gamer Ryzen 5 título novo", null, "Cravinhos, SP", true);
        var merged = IndexedMerge.Merge(incoming, old.Title, old.Price, old.Location, old.Description);
        Assert.Equal(old.Title, merged.Title);
        Assert.Equal(3500m, merged.Price);
        Assert.Equal("Altinópolis, SP", merged.Location); // nada da leitura nova se mistura com o preço antigo
        Assert.Equal(old.Description, merged.Description);
        // Com preço novo, a leitura nova vale; sem preço antigo, a nova (sem preço) também.
        Assert.Equal(3200m, IndexedMerge.Merge(Indexed("111111111", "PC", 3200, null, true), old.Title, old.Price, old.Location, old.Description).Price);
        var noOldPrice = IndexedMerge.Merge(incoming, "PC", null, null, IndexedListing.Compose(false, null));
        Assert.Null(noOldPrice.Price);
        Assert.Equal("Cravinhos, SP", noOldPrice.Location);
        // Formato antigo: o preço dele nunca é preservado (era trecho de busca).
        var legacy = IndexedMerge.Merge(incoming, "PC", 1m, null, IndexedListing.LegacyMarker + " trecho");
        Assert.Null(legacy.Price);
    }

    [Fact]
    public void PageReadWithoutPrice_NeverLooksFreshlyRead_AndNeverErasesData()
    {
        var (db, store) = NewStore();
        var profile = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var first = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5", 3500, "Altinópolis, SP", true), preserveExisting: true, improveIndexed: true);
        var longAgo = SqlExt.Iso(DateTimeOffset.UtcNow.AddDays(-2));
        using (var c = db.Open()) c.Exec("UPDATE listings SET extracted_at=$t", ("$t", longAgo));
        store.SaveAnalysis(profile.Id, first.ListingId, first.VersionId, new AnalysisDto { Score = 70 });

        var noPrice = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5 novo", null, "Altinópolis, SP", true), preserveExisting: true, improveIndexed: true);

        Assert.False(noPrice.Changed);
        Assert.Equal(first.VersionId, noPrice.VersionId); // nenhuma versão nova com o preço antigo copiado
        var listing = store.GetListing(profile.Id, first.ListingId)!;
        Assert.Equal(3500m, listing.Price);
        Assert.Equal("PC Gamer Ryzen 5", listing.Title);
        Assert.NotNull(listing.Analysis); // análise segue válida: nada mudou
        using (var c = db.Open())
        {
            Assert.Equal(longAgo, c.Scalar("SELECT extracted_at FROM listings") as string); // continua com a data da leitura que de fato trouxe o preço
            Assert.Equal(1L, Convert.ToInt64(c.Scalar("SELECT extract_failures FROM listings")));
            Assert.Equal(1L, Convert.ToInt64(c.Scalar("SELECT COUNT(*) FROM listing_versions")));
        }
        Assert.False(store.NeedsExtraction("olx", "111111111", TimeSpan.FromHours(24))); // espera o backoff em vez de gastar créditos de novo
    }

    // ---------- análise de versão anterior ----------

    [Fact]
    public void OutdatedAnalysis_IsNeverShownAsCurrent_NorKeepsRank_ForAnyProfileSharingTheListing()
    {
        var (_, store) = NewStore();
        var p1 = store.CreateProfile(new ProfileDto { Name = "PC Gamer" });
        var p2 = store.CreateProfile(new ProfileDto { Name = "PC Gamer 2" });
        var a1 = store.UpsertListing(p1.Id, Indexed("111111111", "PC Gamer A", null, null, false), preserveExisting: true, improveIndexed: true);
        var b1 = store.UpsertListing(p1.Id, Indexed("222222222", "PC Gamer B", 2000, "Altinópolis, SP", true), preserveExisting: true, improveIndexed: true);
        store.UpsertListing(p2.Id, Indexed("111111111", "PC Gamer A", null, null, false), preserveExisting: true, improveIndexed: true); // p2 compartilha A
        store.SaveAnalysis(p1.Id, a1.ListingId, a1.VersionId, new AnalysisDto { Score = 90 });
        store.SaveAnalysis(p1.Id, b1.ListingId, b1.VersionId, new AnalysisDto { Score = 50 });
        store.SaveAnalysis(p2.Id, a1.ListingId, a1.VersionId, new AnalysisDto { Score = 80 });

        Assert.Equal(1, store.GetListing(p1.Id, a1.ListingId)!.Analysis!.Rank);
        Assert.Equal(2, store.GetListing(p1.Id, b1.ListingId)!.Analysis!.Rank);
        Assert.False(store.GetListing(p1.Id, a1.ListingId)!.AnalysisOutdated);

        // Dados novos de A (outro perfil/busca): preço lido. A análise de A, de ANTES, deixou de ser a atual.
        var better = store.UpsertListing(p2.Id, Indexed("111111111", "PC Gamer A", 3150, "Altinópolis, SP", true), preserveExisting: true, improveIndexed: true);
        Assert.True(better.Changed);

        foreach (var profile in new[] { p1, p2 })
        {
            var a = store.GetListing(profile.Id, a1.ListingId)!;
            Assert.Null(a.Analysis); // não aparece como nota atual
            Assert.True(a.AnalysisOutdated); // sinalizada
            Assert.Equal(3150m, a.Price);
            Assert.Contains(a1.ListingId, store.ListingsNeedingAnalysis(profile.Id));
        }
        // B passa a ser a #1 de verdade: a análise velha de A não segura a posição nem desloca as demais.
        Assert.Equal(1, store.GetListing(p1.Id, b1.ListingId)!.Analysis!.Rank);
        Assert.Equal(new[] { b1.ListingId, a1.ListingId }, store.GetListings(p1.Id, "all", "rank").Select(l => l.Id).ToArray());
        Assert.Single(store.ListAnalyses(p1.Id, a1.ListingId)); // histórico preservado

        // Reanalisada sobre a versão atual, volta a valer e a ranquear.
        store.SaveAnalysis(p1.Id, a1.ListingId, better.VersionId, new AnalysisDto { Score = 95 });
        var again = store.GetListing(p1.Id, a1.ListingId)!;
        Assert.NotNull(again.Analysis);
        Assert.False(again.AnalysisOutdated);
        Assert.Equal(1, again.Analysis!.Rank);
    }

    // ---------- backfill de anúncios antigos fora do topo da busca ----------

    sealed class BackfillSearch(ListingSearchResult found, Func<IReadOnlyList<ListingInput>, ListingSearchResult> read) : IListingSearch
    {
        public readonly List<string> ReadIds = [];
        public Task<ListingSearchResult> FindAsync(string source, ProfileDto profile, CancellationToken ct) => Task.FromResult(found);
        public Task<ListingSearchResult> ReadPagesAsync(string source, IReadOnlyList<ListingInput> candidates, CancellationToken ct)
        {
            ReadIds.AddRange(candidates.Select(x => x.SourceId));
            var result = read(candidates);
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }

    static ListingSearchResult ReadOk(params ListingInput[] listings) =>
        new(listings.ToList(), null, new ListingSearchStats(listings.Length, listings.Length, listings.Length, 0, 0, null), []);

    async Task RunOnce(Store store, long profileId, IListingSearch search)
    {
        store.EnqueueRun(profileId, "manual");
        var run = store.ClaimNextPending()!;
        await NewRunService(store, search, new StubGeocoder()).ExecuteAsync(run, CancellationToken.None);
    }

    [Fact]
    public async Task Backfill_OldListingOutsideTheCurrentTop_GetsPriceAndItsAnalysisIsInvalidated_WithoutTouchingManualOrState()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var old = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5 5600", null, null, false), preserveExisting: true, improveIndexed: true);
        store.SetState(profile.Id, old.ListingId, "favorite");
        store.SaveAnalysis(profile.Id, old.ListingId, old.VersionId, new AnalysisDto { Score = 10 }); // análise da versão sem dados
        var manual = store.UpsertListing(profile.Id, new ListingInput("olx", "555555555", "https://sp.olx.com.br/regiao/pc-555555555", "PC Gamer manual", 5000, "Ribeirão Preto, SP", "Minha descrição", [], null));
        var seenBefore = store.GetListing(profile.Id, old.ListingId)!.LastSeenAt;

        // A busca de agora traz OUTRO anúncio (o antigo caiu fora do topo).
        var top = Candidate("222222222", "PC Gamer i5", 2500, "Ribeirão Preto, SP", true);
        var search = new BackfillSearch(new ListingSearchResult([top], null, new ListingSearchStats(1, 1, 1, 0, 0, null)),
            cands => ReadOk(Candidate("111111111", "PC Gamer Ryzen 5 5600", 3150, "Ribeirão Preto, SP", true)));
        await RunOnce(store, profile.Id, search);

        Assert.Equal(new[] { "111111111" }, search.ReadIds.ToArray()); // nem o do topo (já lido), nem a importação manual
        var updated = store.GetListing(profile.Id, old.ListingId)!;
        Assert.Equal(3150m, updated.Price);
        Assert.Equal("Ribeirão Preto, SP", updated.Location);
        Assert.Equal("favorite", updated.State); // estado do usuário preservado
        Assert.Equal(seenBefore, updated.LastSeenAt); // não foi "visto" na busca de agora
        Assert.Equal(3150m, Assert.Single(updated.PriceHistory).Price);
        // A análise de antes (sem preço) foi invalidada e refeita sobre os dados novos: nova versão de análise, com o preço.
        Assert.NotNull(updated.Analysis);
        Assert.Equal(2, updated.Analysis!.Version);
        Assert.Equal(3150m, updated.Analysis.Costs.Listing.Value);
        Assert.Equal(CostKind.Estimated, updated.Analysis.Costs.Listing.Kind); // preço indexado: estimado
        var kept = store.GetListing(profile.Id, manual.ListingId)!;
        Assert.Equal(5000m, kept.Price);
        Assert.Equal("Minha descrição", kept.Description);
        Assert.False(kept.Indexed);

        var source = Assert.Single(store.ListRuns(profile.Id)).SourceStatus.Single();
        Assert.Contains("1 relido(s)", source.Message);
        Assert.Contains("1 atualizado(s)", source.Message);
        Assert.Contains("extração(ões) Tavily adicional(is)", source.Message);
    }

    [Fact]
    public async Task Backfill_HasPerRunCeiling_AndUnavailableOnesAreNotRequeriedForever()
    {
        var (db, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        for (int i = 0; i < 6; i++)
            store.UpsertListing(profile.Id, Indexed($"10000000{i}", "PC Gamer Ryzen 5 5600", null, null, false), preserveExisting: true, improveIndexed: true);

        // Nenhuma página legível: todas indisponíveis.
        var search = new BackfillSearch(new ListingSearchResult([], null, new ListingSearchStats(0, 0, 0, 0, 0, null)),
            cands => new ListingSearchResult([], null, new ListingSearchStats(cands.Count, cands.Count, 0, cands.Count, 0, null), cands.Select(x => x.SourceId).ToHashSet()));
        await RunOnce(store, profile.Id, search);
        Assert.Equal(RunService.BackfillMaxPerRun, search.ReadIds.Count); // teto por execução

        // Logo depois: os 4 já tentados esperam o backoff; só os 2 restantes são lidos.
        search.ReadIds.Clear();
        await RunOnce(store, profile.Id, search);
        Assert.Equal(2, search.ReadIds.Count);
        // Terceira execução: todos em backoff, nenhuma extração.
        search.ReadIds.Clear();
        await RunOnce(store, profile.Id, search);
        Assert.Empty(search.ReadIds);

        // Passado o backoff (24 h) voltam a ser candidatos; depois de falhas demais, nunca mais automaticamente.
        using (var c = db.Open()) c.Exec("UPDATE listings SET extract_attempted_at=$t", ("$t", SqlExt.Iso(DateTimeOffset.UtcNow.AddDays(-2))));
        Assert.Equal(RunService.BackfillMaxPerRun, store.BackfillCandidates(profile.Id, "olx", RunService.BackfillMaxPerRun).Count);
        using (var c = db.Open()) c.Exec("UPDATE listings SET extract_failures=$f, extract_attempted_at=$t", ("$f", Store.MaxExtractFailures), ("$t", SqlExt.Iso(DateTimeOffset.UtcNow.AddDays(-90))));
        Assert.Empty(store.BackfillCandidates(profile.Id, "olx", RunService.BackfillMaxPerRun));
        Assert.False(store.NeedsExtraction("olx", "100000000", TimeSpan.FromHours(24)));
        Assert.Equal(6, store.GetListings(profile.Id, "all", "recent").Count); // nada apagado
    }

    [Fact]
    public void BackfillCandidates_OnlyActiveIndexedListingsWithoutPageData()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var noData = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer A", null, null, false), preserveExisting: true, improveIndexed: true);
        store.UpsertListing(profile.Id, Indexed("222222222", "PC Gamer B", 2000, "Ribeirão Preto, SP", true), preserveExisting: true, improveIndexed: true); // já lido
        store.UpsertListing(profile.Id, new ListingInput("olx", "333333333", "https://sp.olx.com.br/regiao/pc-333333333", "PC manual", 1000, null, "manual", [], null)); // manual
        var discarded = store.UpsertListing(profile.Id, Indexed("444444444", "PC Gamer D", null, null, false), preserveExisting: true, improveIndexed: true);
        store.SetState(profile.Id, discarded.ListingId, "discarded");
        var hidden = store.UpsertListing(profile.Id, Indexed("555555555", "PC Gamer E", null, null, false), preserveExisting: true, improveIndexed: true);
        store.SetAutoHidden(profile.Id, hidden.ListingId, "motivo");
        var legacy = store.UpsertListing(profile.Id, new ListingInput("olx", "666666666", "https://sp.olx.com.br/regiao/pc-666666666", "PC Gamer F", null, null, IndexedListing.LegacyMarker + " trecho", [], null));
        var badUrl = store.UpsertListing(profile.Id, new ListingInput("olx", "777777777", "https://sp.olx.com.br/servicos/pc-777777777", "PC Gamer G", null, null, IndexedListing.Compose(false, null), [], null));
        var fav = store.UpsertListing(profile.Id, Indexed("888888888", "PC Gamer H", null, null, false), preserveExisting: true, improveIndexed: true);
        store.SetState(profile.Id, fav.ListingId, "favorite");

        var ids = store.BackfillCandidates(profile.Id, "olx", 10).Select(x => x.SourceId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
        Assert.Equal(new[] { "111111111", "666666666", "888888888" }, ids);
        Assert.DoesNotContain("111111111", store.BackfillCandidates(profile.Id, "olx", 10, new HashSet<string> { "111111111" }).Select(x => x.SourceId));
        Assert.Empty(store.BackfillCandidates(profile.Id, "olx", 0));
        Assert.Empty(store.BackfillCandidates(profile.Id, "facebook-marketplace", 10));
        Assert.NotEqual(0, noData.ListingId + legacy.ListingId + badUrl.ListingId);
    }

    [Fact]
    public async Task Backfill_Cancellation_IsRecordedAsInterrupted_AndKeepsData()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var old = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5 5600", null, null, false), preserveExisting: true, improveIndexed: true);
        using var cts = new CancellationTokenSource();
        var search = new BackfillSearch(new ListingSearchResult([], null, new ListingSearchStats(0, 0, 0, 0, 0, null)), cands =>
        {
            cts.Cancel(); // usuário cancela durante a releitura
            return ReadOk(Candidate("111111111", "PC Gamer Ryzen 5 5600", 3150, "Ribeirão Preto, SP", true));
        });
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        await NewRunService(store, search, new StubGeocoder()).ExecuteAsync(run, cts.Token);

        Assert.Equal("interrupted", Assert.Single(store.ListRuns(profile.Id)).Status);
        Assert.Null(store.GetListing(profile.Id, old.ListingId)!.Price); // nada foi gravado pela leitura cancelada
    }

    [Fact]
    public async Task Backfill_WithoutReadSupportOrWithError_ReportsPartial_AndNeverErasesData()
    {
        var (_, store) = NewStore();
        var profile = store.CreateProfile(RibeiraoProfile());
        var old = store.UpsertListing(profile.Id, Indexed("111111111", "PC Gamer Ryzen 5 5600", null, null, false), preserveExisting: true, improveIndexed: true);
        var search = new BackfillSearch(new ListingSearchResult([], null, new ListingSearchStats(0, 0, 0, 0, 0, null)),
            cands => new ListingSearchResult([], "Busca indexada requer uma chave Tavily configurada."));
        await RunOnce(store, profile.Id, search);
        var completed = Assert.Single(store.ListRuns(profile.Id));
        Assert.Equal("partial", completed.Status);
        Assert.Contains("Releitura não feita", completed.SourceStatus.Single().Message);
        Assert.NotNull(store.GetListing(profile.Id, old.ListingId));
        Assert.Equal(1, store.GetListings(profile.Id, "all", "recent").Count);
    }
}
