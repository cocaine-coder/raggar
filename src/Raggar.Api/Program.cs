using Microsoft.EntityFrameworkCore;
using MinimalApi.Extensions.EFCore;
using MinimalApi.Extensions.EFCore.Npgsql;
using MinimalApi.Extensions.Security;
using Raggar.Api.Domain;
using Raggar.Api.Endpoints;
using Raggar.Api.Persistence;

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
IConfiguration configuration = builder.Configuration;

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

builder.Services.AddHostedService<SchemaInitializer>();

WebApplication app = builder.Build();

app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok", utc = DateTimeOffset.UtcNow }))
    .AllowAnonymous();

app.MapAuthEndpoints();

app.Run();