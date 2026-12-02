using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using MinimalApi.Extensions.EFCore;
using MinimalApi.Extensions.EFCore.Npgsql;
using MinimalApi.Extensions.Security;
using OpenAI;
using Raggar.Chat;
using Raggar.Domain;
using Raggar.Endpoints;
using Raggar.Health;
using Raggar.Ingestion;
using Raggar.Models;
using Raggar.Observability;
using Raggar.Persistence;
using Raggar.Retrieval;
using Raggar.Clients.MinerU;
using Raggar.Clients.MinerU.Models;
using Raggar.DataIngestion.MarkItDown;
using Raggar.DataIngestion.MinerU;
using Raggar.DataIngestion.Routing;
using Raggar.Rerank;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using System.ClientModel;
using System.Threading.RateLimiting;
using System.Text.Json;
using System.Text.Json.Serialization;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
IConfiguration configuration = builder.Configuration;

// Enums travel as names: a client should see "ready", not 5 — the numeric value is an
// implementation detail of the C# declaration order.
builder.Services.ConfigureHttpJsonOptions(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase)));

builder.Services.AddExceptionHandler<ApiExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddHttpContextAccessor();

// One per request (and one per job): the identity everything else is filtered by.
builder.Services.AddScoped<TenantScope>();

// Access tokens live 10 minutes; revocation therefore lags at most that long. Refresh tokens are
// never accepted on the Bearer path (RequireAccessTokenTypeClaim stays on).
builder.Services.AddJwtBearer(configuration.GetSection("Jwt"));

string connectionString = configuration.GetConnectionString("Raggar")
    ?? throw new InvalidOperationException(
        "ConnectionStrings:Raggar is required, for example "
        + "Host=localhost;Database=raggar;Username=raggar;Password=...");

builder.Services.AddPooledDbContext<RaggarDbContext, RaggarDbContextScopedFactory>(options =>
    options.UseNpgsql(connectionString, npgsql =>
    {
        // jsonb columns (jobs.payload, jobs.progress) round-trip as JSON without a global
        // serializer: Npgsql needs dynamic JSON enabled for that.
        npgsql.ConfigureJson();
    }));

// ---- models -------------------------------------------------------------------------------

var embeddingOptions = configuration.GetSection(EmbeddingOptions.SectionName).Get<EmbeddingOptions>()
    ?? new EmbeddingOptions();
builder.Services.AddSingleton(embeddingOptions);

var rerankOptions = configuration.GetSection(RerankOptions.SectionName).Get<RerankOptions>() ?? new RerankOptions();

var parsingOptions = configuration.GetSection(ParsingOptions.SectionName).Get<ParsingOptions>()
    ?? new ParsingOptions();
builder.Services.AddSingleton(parsingOptions);
builder.Services.AddSingleton(rerankOptions);

// A generator per model kind: sharing one OpenAI client between chat and embeddings sends chat
// requests to the embedding port, which answers with a 500 that names an unrelated cause.
// The answering model: its own client, its own endpoint. See ChatModelOptions for why sharing the
// embedding client would be wrong here.
var chatOptions = configuration.GetSection(ChatModelOptions.SectionName).Get<ChatModelOptions>()
    ?? new ChatModelOptions();
builder.Services.AddSingleton(chatOptions);

// Which keyword backend runs is a deployment choice, not a code change: tsvector needs no
// extension, PGroonga segments Chinese itself. Validated against the server at startup.
var searchOptions = configuration.GetSection(SearchOptions.SectionName).Get<SearchOptions>() ?? new SearchOptions();
builder.Services.AddSingleton(searchOptions);

// ---- parsing ------------------------------------------------------------------------------

builder.Services.AddMinerUClient(options => options.BaseAddress = new Uri(parsingOptions.MinerUBaseUrl));

builder.Services.AddSingleton(serviceProvider => new MinerUReader(
    serviceProvider.GetRequiredService<IMinerUClient>(),
    new MinerUReaderOptions
    {
        // MinerU's own tiers: basic needs no device configuration and still reports the layout
        // (headings, tables, figures); standard/advanced depend on the server's model setup.
        Tier = Enum.TryParse(parsingOptions.MinerUTier, ignoreCase: true, out Tier tier) ? tier : Tier.Basic,
    }));

if (!string.IsNullOrWhiteSpace(parsingOptions.MarkItDownMcpUrl))
{
    builder.Services.AddMarkItDownReader(options => options.ServerUri = new Uri(parsingOptions.MarkItDownMcpUrl));
}

builder.Services.AddDocumentRouter((routes, serviceProvider) =>
{
    MinerUReader mineru = serviceProvider.GetRequiredService<MinerUReader>();

    // MinerU keeps the layout of a PDF; MarkItDown covers the office and markup formats.
    routes.Map(".pdf", "mineru", mineru)
          .Map(".png", "mineru", mineru)
          .Map(".jpg", "mineru", mineru)
          .Map(".jpeg", "mineru", mineru);

    if (!string.IsNullOrWhiteSpace(parsingOptions.MarkItDownMcpUrl))
    {
        MarkItDownDocumentReader markitdown = serviceProvider.GetRequiredService<MarkItDownDocumentReader>();
        routes.Map(".docx", "markitdown", markitdown)
              .Map(".pptx", "markitdown", markitdown)
              .Map(".xlsx", "markitdown", markitdown)
              .Map(".html", "markitdown", markitdown)
              .Map(".htm", "markitdown", markitdown)
              .Map(".epub", "markitdown", markitdown)
              .Map(".csv", "markitdown", markitdown)
              .Map(".md", "markitdown", markitdown);
    }
});

// ---- ingestion and retrieval --------------------------------------------------------------

builder.Services.AddScoped<PgChunkStore>();
builder.Services.AddScoped<IngestionRunner>();
builder.Services.AddScoped<Reindexer>();
builder.Services.AddScoped<SearchService>();
builder.Services.AddScoped<ConversationStore>();
builder.Services.AddScoped<IConversationHistoryStore, ConversationHistoryStore>();
builder.Services.AddScoped<QueryLogWriter>();
builder.Services.AddScoped<ChatService>();
builder.Services.AddSingleton<AgUiAgentFactory>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<AgUiAgentFactory>());
builder.Services.AddScoped<Raggar.Evaluation.EvaluationRunner>();
builder.Services.AddHostedService<IngestionWorker>();

builder.Services.AddMemoryCache();
builder.Services.AddSingleton<ModelCatalog>();
builder.Services.AddSingleton<ModelClientCache>();
builder.Services.AddSingleton<ModelRuntime>();

// Per-tenant token buckets: one policy for ordinary calls, a tighter one for chat, which costs a
// 27B model call per request. Partitioned by the tenant claim so one noisy tenant cannot spend
// another tenant's budget.
// Limits are read per partition rather than captured here: a test host (or a reloaded
// configuration) must be able to change them without the value having been frozen at startup.
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("api", http => RateLimitPartition.GetTokenBucketLimiter(
        Partition(http),
        _ => Bucket(HttpContextLimits(http, "Limits:ApiPerMinute", 120))));

    options.AddPolicy("chat", http => RateLimitPartition.GetTokenBucketLimiter(
        Partition(http),
        _ => Bucket(HttpContextLimits(http, "Limits:ChatPerMinute", 20))));
});

// Liveness stays trivial; readiness gets the checks that matter (database, pgvector, keyword index,
// ingestion backlog). A dead database should stop traffic, not restart the process.
builder.Services.AddHealthChecks()
    .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"])
    .AddCheck<IngestionQueueHealthCheck>("ingestion-queue", tags: ["ready"]);

// Observability is opt-in: the console exporter is for local work, OTLP is for a collector. Both
// are off by default so a bare deployment does not pay for spans nobody collects.
// OTEL_CONSOLE=1 is the conventional spelling, and GetValue<bool> rejects "1".
string? consoleFlag = configuration["OTEL_CONSOLE"];
bool otelConsole = string.Equals(consoleFlag, "1", StringComparison.Ordinal)
    || (bool.TryParse(consoleFlag, out bool consoleEnabled) && consoleEnabled);
bool otelOtlp = !string.IsNullOrWhiteSpace(configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]);

builder.Services.AddOpenTelemetry()
    .ConfigureResource(resource => resource.AddService("raggar-api"))
    .WithTracing(tracing =>
    {
        tracing.AddSource(RaggarDiagnostics.SourceName)
               .AddAspNetCoreInstrumentation()
               .AddHttpClientInstrumentation();

        if (otelConsole) tracing.AddConsoleExporter();
        if (otelOtlp) tracing.AddOtlpExporter();
    })
    .WithMetrics(metrics =>
    {
        metrics.AddMeter(RaggarDiagnostics.MeterName)
               .AddAspNetCoreInstrumentation()
               .AddHttpClientInstrumentation();

        if (otelConsole) metrics.AddConsoleExporter();
        if (otelOtlp) metrics.AddOtlpExporter();
    });

builder.Services.AddHostedService<SchemaMigrator>();
builder.Services.AddHostedService<ModelCatalogSeeder>();
builder.Services.AddHostedService<SearchBackendValidator>();
builder.Services.AddHostedService<DevSeeder>();

WebApplication app = builder.Build();

app.UseExceptionHandler();

// The console is a static page; every API call it makes authenticates itself.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseAuthentication();
// After authentication, because the partition key is the tenant claim.
app.UseRateLimiter();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow }))
    .AllowAnonymous();

app.MapHealthChecks("/health/ready", new Microsoft.AspNetCore.Diagnostics.HealthChecks.HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    // JSON with per-check detail: "Healthy" alone does not say whether the database or the queue is
    // the one that is unhappy.
    ResponseWriter = async (context, report) =>
    {
        context.Response.ContentType = "application/json";
        await context.Response.WriteAsJsonAsync(new
        {
            status = report.Status.ToString(),
            durationMs = (long)report.TotalDuration.TotalMilliseconds,
            checks = report.Entries.Select(entry => new
            {
                name = entry.Key,
                status = entry.Value.Status.ToString(),
                description = entry.Value.Description,
                data = entry.Value.Data,
            }),
        });
    },
}).AllowAnonymous();

app.MapAuthEndpoints();
app.MapSpaceEndpoints();
app.MapChatEndpoints();
app.MapConversationEndpoints();
app.MapModelEndpoints();

app.Run();

static string Partition(HttpContext http) =>
    http.User.FindFirst(TenantScope.TenantClaim)?.Value
    ?? http.Connection.RemoteIpAddress?.ToString()
    ?? "anonymous";

static int HttpContextLimits(HttpContext http, string key, int fallback) =>
    http.RequestServices.GetService<IConfiguration>()?.GetValue(key, fallback) ?? fallback;

static TokenBucketRateLimiterOptions Bucket(int perMinute) => new()
{
    TokenLimit = perMinute,
    TokensPerPeriod = perMinute,
    ReplenishmentPeriod = TimeSpan.FromMinutes(1),
    QueueLimit = 0,
    AutoReplenishment = true,
};

/// <summary>Exposed so the integration tests can host the real application.</summary>
public partial class Program;
