using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http.Json;
using Opportunity.Api;
using Opportunity.Core;
using Opportunity.Infrastructure;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddCommandLine(args, new Dictionary<string, string>
{
    ["--data-dir"] = "DataDir",
    ["--port"] = "Port",
});

var dataDir = builder.Configuration["DataDir"]
    ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CentralOportunidades", "data");
Directory.CreateDirectory(dataDir);
int port = int.TryParse(builder.Configuration["Port"], out var p) && p is > 0 and < 65536 ? p : 47831;

// A rede local é opt-in. O arquivo reside na pasta de dados e sobrevive a atualizações.
builder.Configuration.AddJsonFile(Path.Combine(dataDir, "lan.json"), optional: true, reloadOnChange: false);
LanAccess? lan = null;
if (builder.Configuration.GetValue<bool>("Lan:Enabled"))
{
    var lanPort = builder.Configuration.GetValue<int?>("Lan:Port") ?? 47832;
    var lanAddress = builder.Configuration["Lan:Address"] ?? "";
    if (lanPort != port && IPAddress.TryParse(lanAddress, out var parsedAddress) &&
        LanAccess.IsPrivateAddress(parsedAddress) && LanAccess.IsAddressAvailable(parsedAddress) &&
        LanAccess.IsPortAvailable(parsedAddress, lanPort))
    {
        try
        {
            lan = LanAccess.Create(dataDir, lanAddress, lanPort);
            Console.Error.WriteLine($"ATENÇÃO: acesso LAN SEM SENHA ativo em https://{lanAddress}:{lanPort}; qualquer dispositivo da rede local pode ler e alterar os dados.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        { Console.Error.WriteLine("Acesso LAN indisponível; a Central permanece acessível no próprio computador."); }
    }
    else
    {
        Console.Error.WriteLine("Endereço ou porta LAN indisponível; a Central permanece acessível no próprio computador.");
    }
}

builder.WebHost.ConfigureKestrel(o =>
{
    o.Listen(IPAddress.Loopback, port);
    if (lan is not null) o.Listen(lan.Address, lan.Port, endpoint => endpoint.UseHttps(lan.Certificate));
    o.Limits.MaxRequestBodySize = 1_000_000;
    o.AddServerHeader = false;
});

builder.Logging.AddProvider(new FileLoggerProvider(Path.Combine(dataDir, "..", "logs")));

builder.Services.Configure<JsonOptions>(o =>
{
    o.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
    o.SerializerOptions.PropertyNameCaseInsensitive = true;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
    o.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
});

var db = new Database(Path.Combine(dataDir, "central.db"));
db.Migrate();
var store = new Store(db);
builder.Services.AddSingleton(db);
builder.Services.AddSingleton(store);
builder.Services.AddSingleton<ISecretVault, SecretVault>();
foreach (var name in new[] { "ai", "geo", "search" })
    builder.Services.AddHttpClient(name, c =>
    {
        // "search" também faz leituras Tavily Extract com extract_depth "advanced", mais lentas que a "basic".
        c.Timeout = name switch { "ai" => TimeSpan.FromSeconds(240), "search" => TimeSpan.FromSeconds(60), _ => TimeSpan.FromSeconds(25) };
        // Identificação genérica exigida por Nominatim/OSRM; sem dados pessoais.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("central-oportunidades-local/0.1");
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp => new AiCatalog(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ISecretVault>(), dataDir));
builder.Services.AddSingleton<IGeocoder, NominatimGeocoder>();
builder.Services.AddSingleton<IRouteService, OsrmRouteService>();
builder.Services.AddSingleton<IReferenceSearch>(sp => new TavilyReferenceSearch(
    sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ISecretVault>(), () => store.GetSettings().Search.Provider));
builder.Services.AddSingleton<IListingSearch>(sp => new TavilyListingSearch(
    sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ISecretVault>(), () => store.GetSettings().Search.Provider,
    // Só gasta extração (créditos do Tavily) com anúncio novo, sem leitura da página ou com leitura antiga; importação manual nunca é extraída.
    (source, sourceId) => store.NeedsExtraction(source, sourceId, TavilyListingSearch.ReextractAfter)));
builder.Services.AddSingleton<TravelService>();
builder.Services.AddSingleton(sp => new AnalysisService(store, sp.GetRequiredService<AiCatalog>(), sp.GetRequiredService<IReferenceSearch>(),
    sp.GetRequiredService<TravelService>(), sp.GetRequiredService<ILogger<AnalysisService>>()));
builder.Services.AddSingleton<RunService>();
if (builder.Configuration["DisableScheduler"] != "true") builder.Services.AddHostedService<SchedulerService>();

var app = builder.Build();

app.Use((HttpContext context, RequestDelegate next) =>
    lan is not null && lan.IsLanRequest(context) ? lan.HandleAsync(context, next) : next(context));
app.UseWhen(context => lan is null || !lan.IsLanRequest(context), branch => branch.UseMiddleware<LocalOnlyMiddleware>());
app.UseMiddleware<ErrorMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
Endpoints.Map(app, db, store, dataDir);
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program { }
