using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Npgsql;
using Raggar.Api.Persistence;
using Raggar.Api.Retrieval;

namespace Raggar.Api.Health;

/// <summary>
/// Readiness: the database answers, has pgvector, and has the keyword index the configuration asks
/// for.
/// </summary>
/// <remarks>
/// <para>
/// Separated from liveness on purpose. A pod whose database is down is alive and should not be
/// restarted — restarting it does not bring the database back, it just drops in-flight work. What it
/// should be is <c>ready = false</c>, so it stops receiving traffic.
/// </para>
/// <para>
/// The checks are the three things whose absence produces a working-looking service with silently
/// broken retrieval: no connection, no vector type, no keyword index.
/// </para>
/// </remarks>
public sealed class DatabaseHealthCheck(IServiceScopeFactory scopeFactory, SearchOptions searchOptions) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        try
        {
            await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
            var connection = (NpgsqlConnection)dbContext.Database.GetDbConnection();

            if (!await ScalarExistsAsync(connection, "SELECT 1", cancellationToken).ConfigureAwait(false))
            {
                return HealthCheckResult.Unhealthy("The database did not answer a trivial query.");
            }

            if (!await ScalarExistsAsync(connection, "SELECT 1 FROM pg_extension WHERE extname = 'vector'", cancellationToken)
                    .ConfigureAwait(false))
            {
                return HealthCheckResult.Unhealthy("The pgvector extension is missing; chunks.embedding cannot be used.");
            }

            string indexSql = searchOptions.KeywordBackend == KeywordBackend.PgRoonga
                ? "SELECT 1 FROM pg_indexes WHERE tablename = 'chunks' AND indexdef ILIKE '%pgroonga%'"
                : "SELECT 1 FROM information_schema.columns WHERE table_name = 'chunks' AND column_name = 'tsv'";

            if (!await ScalarExistsAsync(connection, indexSql, cancellationToken).ConfigureAwait(false))
            {
                return HealthCheckResult.Unhealthy(
                    $"The '{searchOptions.KeywordBackend}' keyword index is missing; search would return nothing.");
            }

            return HealthCheckResult.Healthy("Database, pgvector and the keyword index are present.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy("The database is unreachable.", exception);
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task<bool> ScalarExistsAsync(
        NpgsqlConnection connection,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not null;
    }
}

/// <summary>
/// Degraded when the ingestion queue backs up or jobs keep failing.
/// </summary>
/// <remarks>
/// A backlog is not a reason to stop serving search, so this reports <see cref="HealthStatus.Degraded"/>
/// rather than unhealthy — readiness endpoints return 200 for degraded, which is the correct answer
/// here: retrieval still works, ingestion does not.
/// </remarks>
public sealed class IngestionQueueHealthCheck(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        int backlogLimit = configuration.GetValue("Health:QueueBacklogLimit", 100);
        int failedLimit = configuration.GetValue("Health:FailedJobLimit", 10);

        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        int queued = await dbContext.Jobs.CountAsync(job => job.Status == "queued", cancellationToken)
            .ConfigureAwait(false);
        int failed = await dbContext.Jobs.CountAsync(job => job.Status == "failed", cancellationToken)
            .ConfigureAwait(false);

        var data = new Dictionary<string, object> { ["queued"] = queued, ["failed"] = failed };

        if (failed >= failedLimit)
        {
            return HealthCheckResult.Degraded(
                $"{failed} jobs are in a failed state; ingestion is not converging.", data: data);
        }

        if (queued >= backlogLimit)
        {
            return HealthCheckResult.Degraded(
                $"{queued} jobs are queued; ingestion is falling behind acceptance.", data: data);
        }

        return HealthCheckResult.Healthy($"{queued} queued, {failed} failed.", data);
    }
}