using Microsoft.Extensions.Logging.Abstractions;
using Opportunity.Core;
using Opportunity.Infrastructure;
using Xunit;

namespace Opportunity.Tests;

public class AnalysisIntegrationTests
{
    [Fact]
    public void BundledSqlite_IsAtLeast3502()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        using var connection = db.Open();
        var version = Version.Parse((string)connection.Scalar("SELECT sqlite_version()")!);
        Assert.True(version >= new Version(3, 50, 2), $"SQLite encontrado: {version}");
    }
    [Fact]
    public void ImportWhileRunning_QueuesOneFollowUp()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var p = store.CreateProfile(new ProfileDto { Name = "PC" });
        store.EnqueueRun(p.Id, "manual");
        Assert.NotNull(store.ClaimNextPending());
        store.EnqueueRun(p.Id, "import");
        store.EnqueueRun(p.Id, "import");
        Assert.Single(store.ListRuns(p.Id), r => r.Status == "pending");
    }

    [Fact]
    public void ChangingProfile_InvalidatesPriorAnalyses()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var p = store.CreateProfile(new ProfileDto { Name = "PC" });
        var item = store.UpsertListing(p.Id, new ListingInput("manual", "x", null, "PC", 1000, null, null, [], null));
        store.SaveAnalysis(p.Id, item.ListingId, item.VersionId, new AnalysisDto());
        using (var c = db.Open())
            c.Exec("UPDATE profiles SET updated_at='9999-01-01T00:00:00+00:00' WHERE id=$p", ("$p", p.Id));
        Assert.Contains(item.ListingId, store.ListingsNeedingAnalysis(p.Id));
    }
    [Fact]
    public void ImportWhileRunning_DoesNotQueueForManualOrScheduledKinds()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var p = store.CreateProfile(new ProfileDto { Name = "PC" });
        store.EnqueueRun(p.Id, "manual");
        Assert.NotNull(store.ClaimNextPending());
        Assert.True(store.EnqueueRun(p.Id, "manual").AlreadyActive);
        Assert.DoesNotContain(store.ListRuns(p.Id), r => r.Status == "pending");
        Assert.False(store.EnqueueRun(p.Id, "import").AlreadyActive);
        Assert.True(store.EnqueueRun(p.Id, "import").AlreadyActive);
    }

    [Fact]
    public void ComparableChanges_InvalidateOnlyMatchingAnalysesOfTheSameProfile()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "Monitor" });
        var other = store.CreateProfile(new ProfileDto { Name = "Outro" });
        ListingInput Item(string id, string title, decimal price) =>
            new("manual", id, "https://example.com/" + id, title, price, null, null, [], null);
        void Analyze(params UpsertResult[] items)
        {
            Thread.Sleep(50);
            foreach (var i in items) store.SaveAnalysis(profile.Id, i.ListingId, i.VersionId, new AnalysisDto());
            Thread.Sleep(50);
        }

        var a = store.UpsertListing(profile.Id, Item("a", "Monitor LG 27GP850 usado", 2000));
        var z = store.UpsertListing(profile.Id, Item("z", "Cadeira gamer usada", 500));
        Analyze(a, z);
        Assert.Empty(store.ListingsNeedingAnalysis(profile.Id));

        // Comparável novo no mesmo perfil: ele e o anúncio que o compara precisam de análise; o não relacionado, não.
        var b = store.UpsertListing(profile.Id, Item("b", "Monitor LG 27GP850 usado", 2200));
        var needing = store.ListingsNeedingAnalysis(profile.Id);
        Assert.Contains(a.ListingId, needing);
        Assert.Contains(b.ListingId, needing);
        Assert.DoesNotContain(z.ListingId, needing);
        Analyze(a, b);
        Assert.Empty(store.ListingsNeedingAnalysis(profile.Id));

        // Anúncio comparável em OUTRO perfil não invalida este.
        store.UpsertListing(other.Id, Item("d", "Monitor LG 27GP850 usado", 9000));
        Assert.Empty(store.ListingsNeedingAnalysis(profile.Id));

        // Descartar o comparável muda a mediana: reanalisa o anúncio restante.
        Thread.Sleep(50);
        Assert.True(store.SetState(profile.Id, b.ListingId, "discarded"));
        Assert.Equal(new List<long> { a.ListingId }, store.ListingsNeedingAnalysis(profile.Id));
        Analyze(a);

        // Favoritar não altera comparáveis; mudar só a frequência não altera a análise; mudar a descrição altera.
        Assert.True(store.SetState(profile.Id, a.ListingId, "favorite"));
        var current = store.GetProfile(profile.Id)!;
        store.UpdateProfile(profile.Id, current with { FrequencyMinutes = 720 });
        Assert.Empty(store.ListingsNeedingAnalysis(profile.Id));
        Thread.Sleep(50);
        store.UpdateProfile(profile.Id, current with { Description = "Quero 27 polegadas" });
        Assert.Contains(a.ListingId, store.ListingsNeedingAnalysis(profile.Id));
        Assert.Contains(z.ListingId, store.ListingsNeedingAnalysis(profile.Id));
    }

    [Fact]
    public void ExistingListingLinkedToAnotherProfile_InvalidatesComparablesOfThatProfile()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var one = store.CreateProfile(new ProfileDto { Name = "Um" });
        var two = store.CreateProfile(new ProfileDto { Name = "Dois" });
        ListingInput Item(string id) => new("manual", id, "https://example.com/" + id, "Monitor LG 27GP850 usado", 2000, null, null, [], null);
        var a = store.UpsertListing(two.Id, Item("a"));
        var shared = store.UpsertListing(one.Id, Item("shared"));
        Thread.Sleep(50);
        store.SaveAnalysis(two.Id, a.ListingId, a.VersionId, new AnalysisDto());
        Thread.Sleep(50);
        Assert.Empty(store.ListingsNeedingAnalysis(two.Id));

        store.UpsertListing(two.Id, Item("shared")); // mesmo anúncio, sem versão nova, agora também no perfil dois
        Assert.Contains(a.ListingId, store.ListingsNeedingAnalysis(two.Id));
    }

    [Fact]
    public void FirstSettingsSave_InvalidatesAnalysesMadeWithDefaults()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var p = store.CreateProfile(new ProfileDto { Name = "PC" });
        var item = store.UpsertListing(p.Id, new ListingInput("manual", "x", null, "PC", 1000, null, null, [], null));
        Thread.Sleep(50);
        store.SaveAnalysis(p.Id, item.ListingId, item.VersionId, new AnalysisDto());
        Thread.Sleep(50);
        Assert.Empty(store.ListingsNeedingAnalysis(p.Id));
        store.SaveSettings(store.GetSettings() with { Search = new SearchSettingsDto { Provider = "tavily" } });
        Assert.Contains(item.ListingId, store.ListingsNeedingAnalysis(p.Id));
    }

    private sealed class ApiVault : ISecretVault
    {
        public string? Get(string name) => name is "openai" or "anthropic" ? "test-key" : null;
        public void Put(string name, string? value) { }
    }

    private sealed class AiHttp : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            Assert.Contains("test-model", body);
            string response;
            if (request.RequestUri!.Host == "api.openai.com")
            {
                Assert.Equal("test-key", request.Headers.Authorization?.Parameter);
                response = "{\"status\":\"completed\",\"output\":[{\"type\":\"message\",\"content\":[{\"type\":\"output_text\",\"text\":\"{}\"}]}]}";
            }
            else
            {
                Assert.Equal("test-key", request.Headers.GetValues("x-api-key").Single());
                response = "{\"stop_reason\":\"end_turn\",\"content\":[{\"type\":\"text\",\"text\":\"{}\"}]}";
            }
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(response) };
        }
    }

    private sealed class AiHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new AiHttp());
    }

    [Fact]
    public async Task ApiProviders_SendModelAndReadStructuredResult()
    {
        var factory = new AiHttpFactory();
        var vault = new ApiVault();
        IAiProvider[] providers = [new OpenAiApiProvider(factory, vault), new AnthropicApiProvider(factory, vault)];
        foreach (var provider in providers)
        {
            var result = await provider.CompleteAsync(new AiRequest("sistema", "dados", "test-model"), CancellationToken.None);
            Assert.Null(result.Error);
            Assert.Equal("{}", result.Json);
        }
    }
    [Fact]
    public void Restart_ResumesInterruptedManualRunOnlyOnce()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "PC", FrequencyMinutes = 360 });
        store.EnqueueRun(profile.Id, "manual");
        Assert.NotNull(store.ClaimNextPending());

        store.RecoverAfterRestart();
        store.RecoverAfterRestart();

        var runs = store.ListRuns(profile.Id);
        Assert.Single(runs, r => r.Status == "pending");
        Assert.Single(runs, r => r.Status == "interrupted");
    }
    [Fact]
    public async Task MissingSearch_IsReportedAsUnavailable()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "PC", Sources = ["manual", "olx", "facebook-marketplace"] });
        store.EnqueueRun(profile.Id, "manual");
        var run = store.ClaimNextPending()!;
        var analysis = new AnalysisService(store, null!, new EmptySearch(), new TravelService(new EmptyGeo(), new EmptyRoute()), NullLogger<AnalysisService>.Instance);
        await new RunService(store, analysis, NullLogger<RunService>.Instance).ExecuteAsync(run, CancellationToken.None);

        var result = store.ListRuns(profile.Id).Single();
        Assert.Equal("partial", result.Status);
        Assert.Equal("unavailable", result.SourceStatus.Single(s => s.Source == "olx").Status);
        Assert.Contains("indisponível", result.SourceStatus.Single(s => s.Source == "olx").Message, StringComparison.OrdinalIgnoreCase);
    }
    private sealed class SearchVault : ISecretVault
    {
        public string? Get(string name) => name == "search" ? "test-key" : null;
        public void Put(string name, string? value) { }
    }

    private sealed class SearchHttp : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Assert.Equal("https://api.tavily.com/search", request.RequestUri!.ToString());
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-key", request.Headers.Authorization?.Parameter);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent("{\"results\":[{\"title\":\"RTX4070\",\"url\":\"https://example.com/a\",\"content\":\"usado R$ 2.100,00\"}]}")
            });
        }
    }

    private sealed class SearchHttpFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(new SearchHttp());
    }

    [Fact]
    public async Task Search_ParsesBrazilianPriceAndKeepsReference()
    {
        var search = new TavilyReferenceSearch(new SearchHttpFactory(), new SearchVault(), () => "tavily");
        var (references, error) = await search.FindAsync("RTX4070", CancellationToken.None);
        Assert.Null(error);
        Assert.Single(references);
        Assert.Equal(2100m, references[0].Price);
        Assert.Equal(ItemCondition.Used, references[0].Condition);
        Assert.Equal("https://example.com/a", references[0].Url);
    }
    private sealed class UpgradeSearch : IReferenceSearch
    {
        public Task<(List<ReferencePrice> Refs, string? Error)> FindAsync(string query, CancellationToken ct)
        {
            var refs = query == "RTX4070" ? new List<ReferencePrice>
            {
                new("RTX4070", "https://a.example/one", 2000, ItemCondition.Used, DateTimeOffset.UtcNow, "a.example", null),
                new("RTX4070", "https://b.example/two", 2200, ItemCondition.Used, DateTimeOffset.UtcNow, "b.example", null),
            } : [];
            return Task.FromResult<(List<ReferencePrice>, string?)>((refs, null));
        }
    }

    private sealed class UpgradeAi : IAiProvider
    {
        public string Id => "test";
        public Task<AiResult> CompleteAsync(AiRequest req, CancellationToken ct) => Task.FromResult(new AiResult(
            "{\"summary\":\"teste\",\"requirements\":[],\"upgrades\":[{\"name\":\"RTX4070\",\"value\":10,\"note\":null}],\"uncertainties\":[]}", null));
    }

    [Fact]
    public async Task UpgradeEstimate_UsesResearchNotModelPrice()
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        store.SaveSettings(store.GetSettings() with { Search = new SearchSettingsDto { Provider = "tavily" } });
        var profile = store.CreateProfile(new ProfileDto { Name = "PC", Ai = new AiSelectionDto("codex-cli", null) });
        var listing = store.UpsertListing(profile.Id, new ListingInput("manual", "a", "https://example.com/a", "PC", 3000, null, null, [], null));
        var service = new AnalysisService(store, null!, new UpgradeSearch(), new TravelService(new EmptyGeo(), new EmptyRoute()),
            NullLogger<AnalysisService>.Instance, _ => new UpgradeAi());

        var result = await service.AnalyzeAsync(profile.Id, listing.ListingId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(2100m, result!.Costs.Upgrades.Value);
        Assert.Equal(2, result.References.Count);
        Assert.Null(result.ComparablePrice);
    }
    private sealed class EmptySearch : IReferenceSearch
    {
        public Task<(List<ReferencePrice> Refs, string? Error)> FindAsync(string query, CancellationToken ct) =>
            Task.FromResult<(List<ReferencePrice>, string?)>(([], null));
    }

    private sealed class EmptyGeo : IGeocoder
    {
        public Task<List<GeoResult>> SearchAsync(string query, CancellationToken ct) => Task.FromResult(new List<GeoResult>());
    }

    private sealed class EmptyRoute : IRouteService
    {
        public Task<(double DistanceKm, double DurationMin)?> DriveAsync(GeoPoint a, GeoPoint b, CancellationToken ct) =>
            Task.FromResult<(double, double)?>(null);
    }

    [Fact]
    public async Task ImportedComparableListings_AreUsedOnlyWithinSameProfile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db");
        var db = new Database(path);
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "Monitor" });
        var otherProfile = store.CreateProfile(new ProfileDto { Name = "Outro" });
        ListingInput Item(string id, decimal price) => new("manual", id, "https://example.com/" + id,
            "Monitor LG 27GP850 usado", price, null, "usado", [], null);
        var main = store.UpsertListing(profile.Id, Item("a", 2000));
        store.UpsertListing(profile.Id, Item("b", 2200));
        store.UpsertListing(profile.Id, Item("c", 2400));
        store.UpsertListing(otherProfile.Id, Item("d", 10000));
        var service = new AnalysisService(store, null!, new EmptySearch(),
            new TravelService(new EmptyGeo(), new EmptyRoute()), NullLogger<AnalysisService>.Instance);

        var result = await service.AnalyzeAsync(profile.Id, main.ListingId, CancellationToken.None);

        Assert.NotNull(result);
        Assert.Equal(2, result!.References.Count);
        Assert.Equal(2300m, result.ComparablePrice!.Median);
        Assert.DoesNotContain(result.References, r => r.Url.EndsWith("/d"));
    }

    private sealed class FailingAi(bool malformed) : IAiProvider
    {
        public string Id => "codex-cli";
        public Task<AiResult> CompleteAsync(AiRequest req, CancellationToken ct) =>
            Task.FromResult(malformed ? new AiResult("não é JSON", null) : new AiResult(null, "HTTP 429: limite"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunWithAiFailureIsPartialButKeepsSavedAnalysis(bool malformed)
    {
        var db = new Database(Path.Combine(Path.GetTempPath(), $"opportunity-test-{Guid.NewGuid():N}.db"));
        db.Migrate();
        var store = new Store(db);
        var profile = store.CreateProfile(new ProfileDto { Name = "PC", Ai = new AiSelectionDto("codex-cli", null) });
        var listing = store.UpsertListing(profile.Id, new ListingInput("manual", "1", null, "PC", 3000, null, null, [], null));
        store.EnqueueRun(profile.Id, "import");
        var run = store.ClaimNextPending()!;
        var analysis = new AnalysisService(store, null!, new EmptySearch(), new TravelService(new EmptyGeo(), new EmptyRoute()),
            NullLogger<AnalysisService>.Instance, _ => new FailingAi(malformed));

        await new RunService(store, analysis, NullLogger<RunService>.Instance).ExecuteAsync(run, CancellationToken.None);

        var completed = Assert.Single(store.ListRuns(profile.Id));
        Assert.Equal("partial", completed.Status);
        Assert.Contains("1 com análise parcial por falha de IA", completed.Summary);
        var saved = Assert.Single(store.ListAnalyses(profile.Id, listing.ListingId));
        Assert.Contains(saved.Warnings, w => malformed ? w.StartsWith("Resposta da IA descartada:") : w.StartsWith("IA (codex-cli) falhou:"));
        Assert.Equal(3000, saved.Costs.Listing.Value);
    }
}
