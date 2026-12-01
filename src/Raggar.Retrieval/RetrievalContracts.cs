namespace Raggar.Retrieval;

/// <summary>One candidate returned by a source, in the source's own order.</summary>
/// <param name="Key">Stable identity, used to recognise the same passage across sources. Two
/// sources returning the same chunk must use the same key or fusion counts it twice.</param>
/// <param name="Text">Text to rank (and, later, to send to a reranker).</param>
/// <param name="Payload">Opaque caller state (chunk id, url, document id, ...).</param>
/// <param name="Score">The source's own score, kept for diagnostics. Never compared with a
/// different source's score, and never added to one.</param>
public sealed record RetrievedCandidate(
    string Key,
    string Text,
    object? Payload = null,
    double? Score = null);

/// <summary>
/// Something that can produce ranked candidates for a query: a vector index, a keyword index,
/// a database <c>LIKE</c>, an API.
/// </summary>
/// <remarks>
/// Implementations are the caller's, deliberately: this library does not pick a vector store,
/// and does not embed anything. Wrapping whatever you already run is a dozen lines.
/// </remarks>
public interface IRetrievalSource
{
    /// <summary>Name used in diagnostics and in <see cref="RetrievalPipelineOptions.SourceWeights"/>
    /// keys. Must be unique within one pipeline.</summary>
    string Name { get; }

    /// <summary>Returns up to <paramref name="topK"/> candidates, best first.</summary>
    Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
        string query,
        int topK,
        CancellationToken cancellationToken = default);
}

/// <summary>One candidate in the pipeline's result, with every score that produced it.</summary>
/// <param name="Key">Stable identity.</param>
/// <param name="Text">The candidate's original text, never the truncated passage a reranker saw.</param>
/// <param name="Payload">The caller's payload, unchanged.</param>
/// <param name="SourceScore">The best score any source gave it, when the source reported one.</param>
/// <param name="FusionScore">The fused score, when more than one source contributed.
/// <see langword="null"/> for a single source, where the source's own order is kept.</param>
/// <param name="RerankScore">The cross-encoder score, when reranking ran and succeeded.</param>
/// <param name="ListCount">How many sources returned this candidate. With several recall modes
/// this is the strongest signal available — a chunk found by the vector index, the keyword index
/// and a tag match is rarely a false positive.</param>
/// <param name="BestRank">The best 1-based position it held in any source's list.</param>
public sealed record RetrievalHit(
    string Key,
    string Text,
    object? Payload,
    double? SourceScore,
    double? FusionScore,
    double? RerankScore,
    int ListCount = 1,
    int BestRank = 1);

/// <summary>What one pipeline call did.</summary>
/// <param name="SourceCount">Sources configured.</param>
/// <param name="SucceededSourceCount">Sources that answered without throwing.</param>
/// <param name="CandidateCount">Candidates collected before fusion.</param>
/// <param name="RerankInputCount">Candidates handed to the reranker.</param>
/// <param name="ResultCount">Hits returned.</param>
/// <param name="Reranked">Whether the final order came from the reranker.</param>
/// <param name="ElapsedMilliseconds">Wall-clock time.</param>
/// <param name="Errors">One entry per source that failed, or one per failure in the rerank
/// stage. Empty on a fully healthy call.</param>
/// <param name="MultiSourceCount">Candidates at least two sources agreed on. With several
/// sources configured and this at zero, their keys are not aligned — the most common reason a
/// multi-mode pipeline quietly returns the same results as a single-mode one.</param>
public sealed record RetrievalDiagnostics(
    int SourceCount,
    int SucceededSourceCount,
    int CandidateCount,
    int RerankInputCount,
    int ResultCount,
    bool Reranked,
    long ElapsedMilliseconds,
    IReadOnlyList<string> Errors,
    int MultiSourceCount);

/// <summary>Hits plus what the pipeline did to produce them.</summary>
/// <param name="Hits">Final order.</param>
/// <param name="Diagnostics">Call diagnostics.</param>
public sealed record RetrievalResult(IReadOnlyList<RetrievalHit> Hits, RetrievalDiagnostics Diagnostics);

/// <summary>Every source failed, so there was nothing to rank.</summary>
public sealed class RetrievalException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RetrievalException(string message, IReadOnlyList<string> errors)
        : base(message)
    {
        Errors = errors;
    }

    /// <summary>One entry per failed source.</summary>
    public IReadOnlyList<string> Errors { get; }
}