using Microsoft.EntityFrameworkCore;
using Raggar.Api.Domain;
using Raggar.Api.Persistence;

namespace Raggar.Api.Ingestion;

/// <summary>
/// Re-ingests every document in a space under the space's current settings.
/// </summary>
/// <remarks>
/// This is the only way to change what the index contains: chunk size, overlap and the embedding
/// model are stamped onto each chunk at write time, so tuning them means rewriting the chunks. It
/// re-runs the whole pipeline per document rather than re-embedding existing chunks, because the
/// chunk boundaries themselves may be what changed.
/// </remarks>
public sealed class Reindexer(
    RaggarDbContext dbContext,
    IngestionRunner runner,
    ILogger<Reindexer> logger)
{
    /// <summary>Re-ingests the space's documents in order and returns how many were processed.</summary>
    public async Task<int> RunAsync(Guid spaceId, CancellationToken cancellationToken)
    {
        List<Guid> documentIds = await dbContext.Documents
            .Where(document => document.SpaceId == spaceId)
            .OrderBy(document => document.CreatedAt)
            .Select(document => document.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        if (documentIds.Count == 0)
        {
            return 0;
        }

        foreach (Guid documentId in documentIds)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // A document that fails keeps the job going: one unparseable PDF should not stop the
            // other ninety-nine from being re-indexed.
            try
            {
                await runner.RunAsync(documentId, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "Reindex skipped document {DocumentId}: {Error}", documentId, exception.Message);
            }
        }

        return documentIds.Count;
    }
}