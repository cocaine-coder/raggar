using Microsoft.EntityFrameworkCore;
using Raggar.Api.Persistence;
using Raggar.Api.Retrieval;
using Raggar.Evaluation;

namespace Raggar.Api.Evaluation;

/// <summary>
/// Where an answer lives, expressed in something that survives a reindex.
/// </summary>
/// <remarks>
/// Chunk ids are regenerated every time a document is re-ingested, so a corpus written against them
/// goes stale the first time chunking is tuned — which is exactly when it is needed. A document and
/// a page range stays true.
/// </remarks>
public sealed record RelevantSpan(string? DocumentName, int FromPage, int ToPage);

/// <summary>
/// One case as the API accepts it: a question, plus either chunk ids or page spans that answer it.
/// </summary>
public sealed record EvaluationCaseRequest(
    string Query,
    IReadOnlyList<string>? RelevantKeys,
    IReadOnlyList<RelevantSpan>? Relevant,
    string? Id);

/// <summary>What the caller gets back: the metrics plus the misses worth looking at.</summary>
public sealed record EvaluationResponse(
    int CaseCount,
    int K,
    double RecallAtK,
    double Mrr,
    double NdcgAtK,
    IReadOnlyList<MissedCase> Missed);

/// <summary>A question whose answers did not make it into the top k.</summary>
public sealed record MissedCase(string Query, int FirstRelevantRank, int RetrievedCount);

/// <summary>
/// Scores the space's current index against a hand-written corpus.
/// </summary>
/// <remarks>
/// <para>
/// The keys are chunk ids, which is what <c>RetrievalHit.Key</c> already is, so a corpus can be
/// produced by running a few real questions and pasting the ids that should have matched. That is
/// the cheapest possible way to get a baseline; a nicer labelling UI is a product problem, not a
/// metrics problem.
/// </para>
/// <para>
/// This runs the same <see cref="SearchService"/> the API serves, so the numbers include the
/// reranker, the fusion and the filters — measuring a bare vector index would answer a question
/// nobody asked.
/// </para>
/// </remarks>
public sealed class EvaluationRunner(SearchService searchService, RaggarDbContext dbContext)
{
    public async Task<EvaluationResponse> RunAsync(
        Guid spaceId,
        IReadOnlyList<EvaluationCaseRequest> cases,
        int k,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        var outcomes = new List<QueryOutcome>(cases.Count);

        foreach (EvaluationCaseRequest testCase in cases)
        {
            SearchOutcome outcome = await searchService
                .SearchAsync(spaceId, testCase.Query, k, cancellationToken)
                .ConfigureAwait(false);

            IReadOnlyList<string> relevant = testCase.RelevantKeys is { Count: > 0 }
                ? testCase.RelevantKeys
                : await ResolveSpansAsync(spaceId, testCase.Relevant, cancellationToken).ConfigureAwait(false);

            outcomes.Add(new QueryOutcome(
                testCase.Query,
                [.. outcome.Response.Hits.Select(hit => hit.ChunkId.ToString("D"))],
                relevant));
        }

        EvaluationReport report = Evaluator.Evaluate(outcomes, k);

        var missed = report.Cases
            .Where(report => report.FirstRelevantRank == 0)
            .Select(report => new MissedCase(
                report.Query,
                report.FirstRelevantRank,
                outcomes.First(outcome => outcome.Query == report.Query).RetrievedKeys.Count))
            .ToList();

        return new EvaluationResponse(
            report.CaseCount,
            report.K,
            report.RecallAtK,
            report.Mrr,
            report.NdcgAtK,
            missed);
    }

    /// <summary>Turns page spans into the chunk ids that currently hold those pages.</summary>
    private async Task<IReadOnlyList<string>> ResolveSpansAsync(
        Guid spaceId,
        IReadOnlyList<RelevantSpan>? spans,
        CancellationToken cancellationToken)
    {
        if (spans is not { Count: > 0 })
        {
            return [];
        }

        var ids = new List<string>();
        foreach (RelevantSpan span in spans)
        {
            List<Guid> found = await dbContext.Chunks
                .Where(chunk => chunk.SpaceId == spaceId
                    && chunk.Page >= span.FromPage
                    && chunk.Page <= span.ToPage)
                .Where(chunk => span.DocumentName == null || dbContext.Documents
                    .Any(document => document.Id == chunk.DocumentId && document.Name == span.DocumentName))
                .Select(chunk => chunk.Id)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            ids.AddRange(found.Select(id => id.ToString("D")));
        }

        return ids;
    }
}