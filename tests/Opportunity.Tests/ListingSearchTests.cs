using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Opportunity.Infrastructure;
using Xunit;

namespace Opportunity.Tests;

public class ListingSearchTests
{
    [Theory]
    [InlineData("olx", "https://sp.olx.com.br/regiao/informatica/pc-gamer-123456789", true)]
    [InlineData("olx", "https://sp.olx.com.br/regiao/servicos/conserto-123456789", false)]
    [InlineData("olx", "https://www.olx.com.br/brasil?q=pc", false)]
    [InlineData("olx", "https://olx.com.br.evil.test/pc-123456789", false)]
    [InlineData("olx", "https://sp.olx.com.br:444/pc-123456789", false)]
    [InlineData("facebook-marketplace", "https://www.facebook.com/marketplace/item/123456789?ref=search", true)]
    [InlineData("facebook-marketplace", "https://www.facebook.com/marketplace/search/?query=pc", false)]
    [InlineData("facebook-marketplace", "https://evilfacebook.com/marketplace/item/123456789", false)]
    public void OnlyAcceptsIndividualListingUrls(string source, string url, bool expected)
    {
        Assert.Equal(expected, TavilyListingSearch.TryListingUrl(source, url, out _));
    }

    [Fact]
    public void ParseKeepsUnknownPriceAndLocationEvenWhenSnippetMentionsPrice()
    {
        const string json = """
        {"results":[
          {"title":"PC gamer","url":"https://sp.olx.com.br/regiao/pc-gamer-123456789?x=1","content":"Recomendado outro computador R$ 4.500 em Ribeirão Preto"},
          {"title":"Cópia","url":"https://sp.olx.com.br/regiao/pc-gamer-123456789?x=2","content":"R$ 1"},
          {"title":"Busca","url":"https://www.olx.com.br/brasil?q=pc","content":"R$ 3.000"}
        ]}
        """;
        var item = Assert.Single(TavilyListingSearch.Parse("olx", json));
        Assert.Equal("123456789", item.SourceId);
        Assert.Null(item.Price);
        Assert.Null(item.Location);
        Assert.Contains("indexado", item.Description);
        Assert.DoesNotContain("?", item.Url!);
    }

    [Fact]
    public void IndexedResultNeverOverwritesManuallyImportedData()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "PC" });
        var imported = new ListingInput("olx", "123456789", "https://sp.olx.com.br/regiao/pc-123456789", "PC completo", 5000, "Ribeirão Preto", "Descrição original detalhada", [], null);
        var original = store.UpsertListing(profile.Id, imported);
        var result = store.UpsertListing(profile.Id, imported with { Price = null, Title = "PC", Description = "Trecho indexado" }, preserveExisting: true);
        var actual = store.GetListing(profile.Id, original.ListingId)!;
        Assert.Equal(original.VersionId, result.VersionId);
        Assert.False(result.Changed);
        Assert.Equal(5000, actual.Price);
        Assert.Equal("Descrição original detalhada", actual.Description);
    }

    sealed class Vault : ISecretVault
    {
        public string? Get(string name) => "test-key";
        public void Put(string name, string? value) { }
    }
    sealed class Handler : HttpMessageHandler
    {
        public string? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Body = await request.Content!.ReadAsStringAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("{\"results\":[]}") };
        }
    }
    sealed class Factory(Handler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, false);
    }

    [Fact]
    public async Task QueryRestrictsDomainAndUsesProfileCity()
    {
        var handler = new Handler();
        var search = new TavilyListingSearch(new Factory(handler), new Vault(), () => "tavily");
        var profile = new ProfileDto { Name = "PC Gamer", Params = new() { Location = "Ribeirão Preto, São Paulo, Região Sudeste, Brasil" } };
        var result = await search.FindAsync("facebook-marketplace", profile, CancellationToken.None);
        Assert.Null(result.Error);
        Assert.Empty(result.Listings);
        using var body = JsonDocument.Parse(handler.Body!);
        Assert.Contains("Ribeirão Preto, São Paulo", body.RootElement.GetProperty("query").GetString());
        Assert.Equal("facebook.com", body.RootElement.GetProperty("include_domains")[0].GetString());
    }

    sealed class EmptyListingSearch : IListingSearch
    {
        public List<string> Calls = [];
        public Task<ListingSearchResult> FindAsync(string source, ProfileDto profile, CancellationToken ct)
        {
            Calls.Add(source);
            return Task.FromResult(source == "olx"
                ? new ListingSearchResult([], null)
                : new ListingSearchResult([], "Pesquisa indisponível"));
        }
    }

    [Fact]
    public async Task RunReportsZeroResultsAndIndependentSourceFailure()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "PC", Sources = ["olx", "facebook-marketplace"] });
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        var search = new EmptyListingSearch();
        var analysis = new AnalysisService(store, null!, null!, null!, NullLogger<AnalysisService>.Instance);
        await new RunService(store, analysis, NullLogger<RunService>.Instance, search).ExecuteAsync(run, CancellationToken.None);
        var completed = Assert.Single(store.ListRuns(profile.Id));
        Assert.Equal("partial", completed.Status);
        Assert.Equal(2, search.Calls.Count);
        Assert.Equal("ok", completed.SourceStatus.Single(s => s.Source == "olx").Status);
        Assert.Contains("0 anúncio", completed.SourceStatus.Single(s => s.Source == "olx").Message);
        Assert.Equal("error", completed.SourceStatus.Single(s => s.Source == "facebook-marketplace").Status);
    }
}
