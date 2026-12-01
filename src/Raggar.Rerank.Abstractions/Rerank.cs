namespace Raggar.Rerank;

/// <summary>
/// One candidate passage handed to a reranker, plus whatever the caller wants back
/// unchanged (chunk id, url, document id, ...).
/// </summary>
/// <param name="Text">The passage the cross-encoder will read.</param>
/// <param name="Payload">Opaque caller state, carried through untouched.</param>
/// <param name="RetrievalScore">
/// The score that produced this candidate (vector distance, BM25, a fused score, ...).
/// It is never overwritten: a reranker's score is on its own scale and is not comparable
/// with it, so both are kept to let the caller fuse or fall back.
/// </param>
public readonly record struct RerankCandidate(
    string Text,
    object? Payload = null,
    double? RetrievalScore = null);

/// <summary>
/// One scored candidate. <see cref="Index"/> refers to the position in the candidate
/// list that was passed in, so a caller can map back without relying on echoed text.
/// </summary>
/// <param name="Index">Position in the original candidate list.</param>
/// <param name="Text">The passage, after any truncation the reranker applied.</param>
/// <param name="Payload">The caller's payload, unchanged.</param>
/// <param name="RetrievalScore">The caller's original score, unchanged.</param>
/// <param name="RelevanceScore">
/// The reranker's score, on the scale named by <see cref="RerankResponse.Scale"/>.
/// <see langword="null"/> when the call degraded and no score was produced.
/// </param>
public sealed record RerankItem(
    int Index,
    string Text,
    object? Payload,
    double? RetrievalScore,
    double? RelevanceScore);

/// <summary>What the numbers in <see cref="RerankItem.RelevanceScore"/> mean.</summary>
public enum RerankScoreScale
{
    /// <summary>A 0..1 relevance probability, comparable with a threshold.</summary>
    Probability,

    /// <summary>
    /// An unbounded log-odds value that may be negative. A threshold tuned on
    /// probabilities rejects almost everything on such a backend.
    /// </summary>
    Logit,
}

/// <summary>How a rerank call ended. Every non-<see cref="Reranked"/> value means the
/// caller still got candidates back, in retrieval order.</summary>
public enum RerankOutcome
{
    /// <summary>The candidates were scored and sorted by the model.</summary>
    Reranked,

    /// <summary>Nothing to rerank: the candidate list was empty.</summary>
    NoCandidates,

    /// <summary>The query was empty or whitespace, so the model was not called.</summary>
    EmptyQuery,

    /// <summary>The backend failed; retrieval order was returned unchanged.</summary>
    ModelError,
}

/// <summary>What happened during one rerank call, for logging and for deciding whether
/// to trust the order.</summary>
/// <param name="Outcome">How the call ended.</param>
/// <param name="CandidateCount">Candidates received.</param>
/// <param name="ResultCount">Items returned (after <c>topN</c>).</param>
/// <param name="TruncatedCount">Candidates whose passage was shortened to fit the model.</param>
/// <param name="RequestCount">Requests actually sent to the backend, retries excluded.</param>
/// <param name="ElapsedMilliseconds">Wall-clock time of the whole call.</param>
/// <param name="Scale">What <see cref="RerankItem.RelevanceScore"/> means.</param>
/// <param name="Error">The backend's complaint, when <paramref name="Outcome"/> is
/// <see cref="RerankOutcome.ModelError"/>.</param>
public sealed record RerankDiagnostics(
    RerankOutcome Outcome,
    int CandidateCount,
    int ResultCount,
    int TruncatedCount,
    int RequestCount,
    long ElapsedMilliseconds,
    RerankScoreScale Scale,
    string? Error = null);

/// <summary>The reranked candidates plus what happened while producing them.</summary>
/// <param name="Items">Candidates in rerank order, or in retrieval order after a degradation.</param>
/// <param name="Diagnostics">Call diagnostics.</param>
public sealed record RerankResponse(IReadOnlyList<RerankItem> Items, RerankDiagnostics Diagnostics)
{
    /// <summary>Whether the order came from the model rather than from a degradation.</summary>
    public bool IsReranked => Diagnostics.Outcome == RerankOutcome.Reranked;
}

/// <summary>
/// Rescores search candidates with a cross-encoder and returns them in relevance order.
/// </summary>
/// <remarks>
/// Implementations are expected to keep <see cref="RerankItem.RetrievalScore"/> apart from
/// <see cref="RerankItem.RelevanceScore"/> and to degrade to retrieval order instead of
/// failing the caller's turn.
/// </remarks>
public interface IReranker
{
    /// <summary>Reranks <paramref name="candidates"/> against <paramref name="query"/>.</summary>
    /// <param name="query">The (usually rewritten) user query.</param>
    /// <param name="candidates">Candidates to score, in retrieval order.</param>
    /// <param name="topN">How many to return. Truncation happens locally, after scoring;
    /// <see langword="null"/> or a non-positive value returns everything.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    Task<RerankResponse> RerankAsync(
        string query,
        IReadOnlyList<RerankCandidate> candidates,
        int? topN = null,
        CancellationToken cancellationToken = default);
}