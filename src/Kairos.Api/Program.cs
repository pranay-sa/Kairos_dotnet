using DotNetEnv;
using Kairos.Api.Configuration;
using Kairos.Api.Endpoints;
using Kairos.Api.Jobs;
using Kairos.Api.Rag;
using Kairos.Api.Services;

// Mirrors `copy .env.example .env` + python-dotenv: load a .env file from the working
// directory (if present) into process environment variables before reading settings.
Env.TraversePath().Load();

var builder = WebApplication.CreateBuilder(args);

var settings = KairosSettingsLoader.Load();
builder.Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(settings));

builder.Services.AddHttpClient("kairos-model-download");
builder.Services.AddHttpClient("kairos-llm");
builder.Services.AddHttpClient("kairos-jira");
builder.Services.AddHttpClient("kairos-ms-graph");
builder.Services.AddHttpClient("kairos-azure-monitor");
builder.Services.AddHttpClient("kairos-github");

builder.Services.AddSingleton<EmbeddingService>();
builder.Services.AddSingleton<QdrantService>();
builder.Services.AddSingleton<LlmService>();
builder.Services.AddSingleton<JiraService>();
builder.Services.AddSingleton<MsGraphService>();
builder.Services.AddSingleton<AzureMonitorService>();
builder.Services.AddSingleton<TeamsGraphHelper>();
builder.Services.AddSingleton<InvestigationAgent>();
builder.Services.AddSingleton<IngestOperations>();

builder.Services.AddHostedService<AzureMonitorPollerService>();
builder.Services.AddHostedService<TeamsGraphPollerService>();
builder.Services.AddHostedService<StartupBackfillService>();

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy => policy.AllowAnyOrigin().AllowAnyMethod().AllowAnyHeader());
});

// Matches pydantic's snake_case field names (confidence_score, insufficient_data, ...) so the
// existing frontend, written against the FastAPI JSON contract, works against this port unchanged.
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = new SnakeCaseNamingPolicy();
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c => c.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo { Title = "KAIROS", Version = "0.1.0" }));

var app = builder.Build();

app.UseCors();

app.UseSwagger();
app.UseSwaggerUI(c =>
{
    c.SwaggerEndpoint("/swagger/v1/swagger.json", "KAIROS v0.1.0");
    c.RoutePrefix = "docs";
});

// Mirrors backend/main.py's lifespan: best-effort Qdrant collection init before serving traffic.
using (var startupScope = app.Services.CreateScope())
{
    var qdrant = startupScope.ServiceProvider.GetRequiredService<QdrantService>();
    try
    {
        await qdrant.EnsureCollectionAsync();
    }
    catch (Exception exc)
    {
        Console.WriteLine($"[kairos] Qdrant init warning: {exc.Message}");
    }
}

app.MapInvestigateEndpoints();
app.MapIngestEndpoints();
app.MapWebhookEndpoints();
app.MapTeamsTestEndpoints();
app.MapPrEndpoints();

app.MapGet("/health", (Microsoft.Extensions.Options.IOptions<KairosSettings> opts) =>
    Results.Ok(new { status = "ok", confidence_threshold = opts.Value.ConfidenceThreshold }));

app.MapGet("/", () => Results.Ok(new { service = "KAIROS", docs = "/docs" }));

app.Run();
