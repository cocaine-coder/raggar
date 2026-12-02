using System.Text.Json;
using Raggar.Domain;
using Raggar.Persistence;
using Raggar.Retrieval;

namespace Raggar.Chat;

/// <summary>One retrieved chunk as the log records it.</summary>
public sealed record QueryLogHit(Guid ChunkId, double? RerankScore = null);

/// <summary>One answered question as the log stores it.</summary>
public sealed record QueryLogEntry(
    Guid SpaceId,
    string Query,
    string? Rewritten,
    IReadOnlyList<QueryLogHit> Hits,
    bool Answered,
    int AnswerChars,
    long LatencyMilliseconds,
    bool Degraded);

/// <summary>
/// Builds and stores <see cref="QueryLog"/> rows.
/// </summary>
/// <remarks>
/// Persistence failures are swallowed on purpose: the answer has already been computed and paid for,
/// and losing a log row must not lose it. The warning is the record that something is wrong.
/// </remarks>
public sealed class QueryLogWriter(RaggarDbContext dbContext, ILogger<QueryLogWriter> logger)
{
    /// <summary>Adds a log row for this turn; returns its id, or <see cref="Guid.Empty"/> on failure.</summary>
    public async Task<Guid> WriteAsync(QueryLogEntry entry, CancellationToken cancellationToken)
    {
        string tenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("Logging a query requires a tenant.");

        var log = new QueryLog
        {
            TenantId = tenantId,
            SpaceId = entry.SpaceId,
            Query = entry.Query,
            Rewritten = string.Equals(entry.Rewritten, entry.Query, StringComparison.Ordinal) ? null : entry.Rewritten,
            HitKeys = JsonSerializer.Serialize(entry.Hits.Select(hit => hit.ChunkId.ToString("D"))),
            RerankScores = JsonSerializer.Serialize(entry.Hits.Select(hit => hit.RerankScore)),
            HitCount = entry.Hits.Count,
            Answered = entry.Answered,
            AnswerChars = entry.AnswerChars,
            LatencyMilliseconds = entry.LatencyMilliseconds,
            Degraded = entry.Degraded,
        };

        try
        {
            dbContext.QueryLogs.Add(log);
            await dbContext.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return log.Id;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not write the query log for '{Query}'.", entry.Query);
            return Guid.Empty;
        }
    }
}