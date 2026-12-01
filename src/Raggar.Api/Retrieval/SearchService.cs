using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Raggar.Api.Domain;
using Raggar.Api.Models;
using Raggar.Api.Persistence;
using Raggar.Rerank;
using Raggar.Retrieval;

namespace Raggar.Api.Retrieval;

/// <summary>One hit as the API returns it, with every score that produced it.</summary>
public sealed record SearchHit(
    Guid ChunkId,
    Guid DocumentId,
    string DocumentName,
    int? Page,
    ChunkKind Kind,
    string? Context,
    string Text,
    double FusionScore,
    double? RerankScore,
    double? SourceScore,
    int ListCount);

/// <summary>A search answer plus what it took to get there.</summary>
public sealed record SearchResponse(
    string Query,
    int TopK,
    bool Reranked,
    bool Degraded,
    long ElapsedMilliseconds,
    IReadOnlyList<SearchHit> Hits);

/// <summary>
/// Runs the hybrid recall for one query.
/// </summary>
/// <remarks>
/// The pipeline is built per request because its sources carry the tenant and the space. The two
/// sources are ranked independently and fused by reciprocal rank, so their incomparable score
/// scales (cosine similarity against <c>ts_rank</c>) never have to be reconciled — fusion only
/// orders, and the cross-encoder decides the final order when it is configured.
/// </remarks>
/// <summary>The mapped hits plus the pipeline's own output, for callers that need both.</summary>
public sealed record SearchOutcome(SearchResponse Response, IReadOnlyList<RetrievalHit> Hits);

public sealed class SearchService(
    RaggarDbContext dbContext,
    ModelRuntime models,
    SearchOptions searchOptions)
{
    public async Task<SearchOutcome> SearchAsync(
        Guid spaceId,
        string query,
        int? topK,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);

        Space space = await dbContext.Spaces
            .FirstOrDefaultAsync(candidate => candidate.Id == spaceId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Space {spaceId} does not exist in this tenant.");

        string tenantId = dbContext.Scope.TenantId
            ?? throw new InvalidOperationException("Search requires an established tenant.");
        IReadOnlyList<string> groups = dbContext.Scope.Groups;

        int limit = Math.Clamp(topK ?? space.TopK, 1, 50);
        int candidatesPerSource = Math.Max(space.RerankCap, limit);

        var sources = new List<IRetrievalSource>(2);
        try
        {
            var generator = await models.EmbeddingAsync(space.EmbeddingModel, cancellationToken).ConfigureAwait(false);
            sources.Add(new VectorChunkSource(dbContext, generator, tenantId, spaceId, groups));
        }
        catch (InvalidOperationException)
        {
            // No usable embedding model: keyword recall alone still answers something, and the
            // diagnostics will say the vector source was never configured.
        }

        sources.Add(searchOptions.KeywordBackend switch
        {
            KeywordBackend.PgRoonga => new PgRoongaKeywordSource(dbContext, tenantId, spaceId, groups),
            _ => new TsVectorKeywordSource(dbContext, tenantId, spaceId, groups),
        });

        IReranker? reranker = await models.RerankerAsync(cancellationToken).ConfigureAwait(false);
        var pipeline = new RetrievalPipeline(sources, reranker);
        var started = System.Diagnostics.Stopwatch.StartNew();

        RetrievalResult result = await pipeline
            .RetrieveAsync(query, candidatesPerSource, limit, cancellationToken)
            .ConfigureAwait(false);

        started.Stop();

        var hits = new SearchHit[result.Hits.Count];
        for (int i = 0; i < result.Hits.Count; i++)
        {
            RetrievalHit hit = result.Hits[i];
            var reference = (ChunkRef)hit.Payload!;

            hits[i] = new SearchHit(
                reference.ChunkId,
                reference.DocumentId,
                reference.DocumentName,
                reference.Page,
                reference.Kind,
                reference.Context,
                hit.Text,
                hit.FusionScore ?? 0,
                hit.RerankScore,
                hit.SourceScore,
                hit.ListCount);
        }

        var response = new SearchResponse(
            query,
            limit,
            Reranked: result.Diagnostics.Reranked,
            Degraded: result.Diagnostics.Errors.Count > 0,
            started.ElapsedMilliseconds,
            hits);

        return new SearchOutcome(response, result.Hits);
    }
}