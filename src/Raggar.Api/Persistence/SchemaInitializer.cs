using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Raggar.Api.Persistence;

/// <summary>
/// Applies <c>Schema.sql</c> at startup when it has not been applied yet.
/// </summary>
/// <remarks>
/// P0 ships the schema as one idempotent script rather than as EF migrations, because the parts
/// that matter most (the pgvector column, the HNSW index, the generated tsvector) cannot be
/// expressed in the EF model at all on Npgsql 11. Migrations arrive in P1, when the model stops
/// moving; until then this keeps the script and the model honest with each other because both are
/// read while the API is being written.
/// </remarks>
public sealed class SchemaInitializer(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<SchemaInitializer> logger) : IHostedService
{
    /// <summary>Embedded so a published binary carries its own schema.</summary>
    private static readonly string ResourceName =
        $"{typeof(SchemaInitializer).Assembly.GetName().Name}.Persistence.Sql.Schema.sql";

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (!configuration.GetValue("Database:InitializeSchema", true))
        {
            logger.LogInformation("Schema initialisation is disabled (Database:InitializeSchema=false).");
            return;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        // Executed through a plain command, not ExecuteSqlRawAsync: that overload treats the
        // statement as a composite format string, and this script is full of braces
        // ('{}'::text[], DO $$ ... $$) that have nothing to do with formatting.
        await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = new NpgsqlCommand(ReadScript(), (NpgsqlConnection)dbContext.Database.GetDbConnection());
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
        logger.LogInformation("Schema applied (CREATE EXTENSION vector, tables, HNSW and GIN indexes).");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static string ReadScript()
    {
        using Stream? stream = typeof(SchemaInitializer).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"Embedded schema '{ResourceName}' is missing from the assembly.");

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}