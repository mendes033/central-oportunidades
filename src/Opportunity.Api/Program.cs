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

// Escuta somente em loopback: o serviço nunca é exposto à rede local.
builder.WebHost.ConfigureKestrel(o =>
{
    o.Listen(IPAddress.Loopback, port);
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
        c.Timeout = name == "ai" ? TimeSpan.FromSeconds(240) : TimeSpan.FromSeconds(25);
        // Identificação genérica exigida por Nominatim/OSRM; sem dados pessoais.
        c.DefaultRequestHeaders.UserAgent.ParseAdd("central-oportunidades-local/0.1");
    }).ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddSingleton(sp => new AiCatalog(sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ISecretVault>(), dataDir));
builder.Services.AddSingleton<IGeocoder, NominatimGeocoder>();
builder.Services.AddSingleton<IRouteService, OsrmRouteService>();
builder.Services.AddSingleton<IReferenceSearch>(sp => new TavilyReferenceSearch(
    sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ISecretVault>(), () => store.GetSettings().Search.Provider));
builder.Services.AddSingleton<IListingSearch>(sp => new TavilyListingSearch(
    sp.GetRequiredService<IHttpClientFactory>(), sp.GetRequiredService<ISecretVault>(), () => store.GetSettings().Search.Provider));
builder.Services.AddSingleton<TravelService>();
builder.Services.AddSingleton(sp => new AnalysisService(store, sp.GetRequiredService<AiCatalog>(), sp.GetRequiredService<IReferenceSearch>(),
    sp.GetRequiredService<TravelService>(), sp.GetRequiredService<ILogger<AnalysisService>>()));
builder.Services.AddSingleton<RunService>();
if (builder.Configuration["DisableScheduler"] != "true") builder.Services.AddHostedService<SchedulerService>();

var app = builder.Build();

app.UseMiddleware<LocalOnlyMiddleware>();
app.UseMiddleware<ErrorMiddleware>();
app.UseDefaultFiles();
app.UseStaticFiles();
Endpoints.Map(app, db, store, dataDir);
app.MapFallbackToFile("index.html");

app.Run();

public partial class Program { }
