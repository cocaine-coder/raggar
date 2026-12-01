using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using Raggar.Api.Domain;
using Raggar.Api.Observability;
using Raggar.Api.Persistence;

namespace Raggar.Api.Ingestion;

/// <summary>
/// Claims queued jobs and runs them, one at a time, in the background.
/// </summary>
/// <remarks>
/// <para>
/// Claiming uses <c>FOR UPDATE SKIP LOCKED</c>, so two workers (or two API instances) never take
/// the same job: the row is locked while it is being handed out, and locked rows are skipped rather
/// than waited on. This is the whole reason a queue table beats an in-memory channel here — a
/// restart does not lose queued work, and scaling out does not duplicate it.
/// </para>
/// <para>
/// Jobs are claimed without a tenant (a job row is what tells us the tenant), then the worker
/// assumes that tenant before touching anything else. From that point every query and every write
/// passes through the same filters and guards as an HTTP request.
/// </para>
/// </remarks>
public sealed class IngestionWorker(
    IServiceScopeFactory scopeFactory,
    IConfiguration configuration,
    ILogger<IngestionWorker> logger) : BackgroundService
{
    /// <summary>Claims allowed per job before it is marked failed for good.</summary>
    private int MaxAttempts => configuration.GetValue("Jobs:MaxAttempts", 3);

    /// <summary>Base delay between attempts; multiplied by the attempt number.</summary>
    private int RetryDelaySeconds => configuration.GetValue("Jobs:RetryDelaySeconds", 30);

    private static readonly TimeSpan IdleDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ErrorDelay = TimeSpan.FromSeconds(5);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("Ingestion worker started.");

        while (!stoppingToken.IsCancellationRequested)
        {
            bool handled;
            try
            {
                handled = await ProcessNextAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                // A broken job must not stop the loop: the next one may be fine.
                logger.LogError(exception, "Ingestion worker hit an unhandled error; retrying shortly.");
                await Task.Delay(ErrorDelay, stoppingToken).ConfigureAwait(false);
                continue;
            }

            if (!handled)
            {
                await Task.Delay(IdleDelay, stoppingToken).ConfigureAwait(false);
            }
        }
    }

    private async Task<bool> ProcessNextAsync(CancellationToken cancellationToken)
    {
        ClaimedJob? job = await ClaimAsync(cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            return false;
        }

        await using var scope = scopeFactory.CreateAsyncScope();
        var tenantScope = scope.ServiceProvider.GetRequiredService<TenantScope>();
        tenantScope.Assume(job.TenantId);

        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        try
        {
            switch (job.Kind)
            {
                case "reindex":
                    Guid spaceId = ReadGuid(job.Payload, "spaceId");
                    Reindexer.Summary summary = await scope.ServiceProvider.GetRequiredService<Reindexer>()
                        .RunAsync(spaceId, cancellationToken).ConfigureAwait(false);

                    logger.LogInformation(
                        "Reindexed space {SpaceId}: {Processed} document(s), {Failed} failed.",
                        spaceId,
                        summary.Processed,
                        summary.Failed);

                    // A reindex where nothing succeeded must not report success: the retry logic and
                    // the ready check both key off the job's status.
                    if (summary.EverythingFailed)
                    {
                        throw new InvalidOperationException(
                            $"All {summary.Processed} document(s) failed to reindex: "
                            + string.Join(" | ", summary.Errors.Take(3)));
                    }

                    break;

                case "ingest":
                    Guid documentId = ReadDocumentId(job.Payload);
                    await scope.ServiceProvider.GetRequiredService<IngestionRunner>()
                        .RunAsync(documentId, cancellationToken).ConfigureAwait(false);
                    break;

                default:
                    throw new InvalidOperationException($"Unknown job kind '{job.Kind}'.");
            }

            await FinishAsync(dbContext, job.Id, "done", error: null, cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            bool retry = job.Attempts < MaxAttempts;
            int delay = RetryDelaySeconds * job.Attempts;

            logger.LogWarning(
                exception,
                "Job {JobId} ({Kind}) failed on attempt {Attempt}/{Max}; {Outcome}.",
                job.Id,
                job.Kind,
                job.Attempts,
                MaxAttempts,
                retry ? $"retrying in {delay}s" : "giving up");

            if (retry)
            {
                await RequeueAsync(dbContext, job.Id, exception.Message, delay, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            else
            {
                RaggarDiagnostics.JobsFailed.Add(1);
                await FinishAsync(dbContext, job.Id, "failed", exception.Message, CancellationToken.None)
                    .ConfigureAwait(false);
            }

            return true;
        }
    }

    /// <summary>Locks and marks one queued job as running, or returns null when the queue is empty.</summary>
    private async Task<ClaimedJob?> ClaimAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<RaggarDbContext>();

        await dbContext.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var command = dbContext.Database.GetDbConnection().CreateCommand();
            command.CommandText = """
                UPDATE jobs
                   SET status = 'running', started_at = now(), attempts = attempts + 1
                 WHERE id = (
                       SELECT id FROM jobs
                        WHERE status = 'queued'
                          AND (available_at IS NULL OR available_at <= now())
                        ORDER BY created_at
                        FOR UPDATE SKIP LOCKED
                        LIMIT 1)
                RETURNING id, tenant_id, kind, payload::text, attempts
                """;

            await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                return null;
            }

            return new ClaimedJob(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4));
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }

    private static async Task FinishAsync(
        RaggarDbContext dbContext,
        Guid jobId,
        string status,
        string? error,
        CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE jobs SET status = {status}, error = {error}, finished_at = now() WHERE id = {jobId}",
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Puts the job back in the queue behind a delay, so a retry cannot spin the loop.</summary>
    private static async Task RequeueAsync(
        RaggarDbContext dbContext,
        Guid jobId,
        string error,
        int delaySeconds,
        CancellationToken cancellationToken)
    {
        // One interpolated string, not a concatenation: ExecuteSqlAsync takes a FormattableString
        // so the values become parameters.
        await dbContext.Database.ExecuteSqlAsync(
            $"UPDATE jobs SET status = 'queued', error = {error}, finished_at = NULL, available_at = now() + ({delaySeconds} * interval '1 second') WHERE id = {jobId}",
            cancellationToken).ConfigureAwait(false);
    }

    private static Guid ReadDocumentId(string payload) => ReadGuid(payload, "documentId");

    private static Guid ReadGuid(string payload, string property)
    {
        using JsonDocument document = JsonDocument.Parse(payload);
        return document.RootElement.TryGetProperty(property, out JsonElement value)
            ? value.GetGuid()
            : throw new InvalidOperationException($"Job payload has no {property}: {payload}");
    }

    private sealed record ClaimedJob(Guid Id, string TenantId, string Kind, string Payload, int Attempts);
}