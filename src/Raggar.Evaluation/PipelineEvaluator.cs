using Raggar.Retrieval;

namespace Raggar.Evaluation;

/// <summary>Runs a <see cref="RetrievalPipeline"/> over a corpus and scores it.</summary>
/// <remarks>
/// The pipeline is the thing being measured, so nothing here reaches around it: same sources, same
/// fusion, same reranker, same degradation. If a source is down, the scores get worse — which is
/// the point.
/// </remarks>
public sealed class PipelineEvaluator
{
    private readonly RetrievalPipeline _pipeline;
    private readonly Func<RetrievalHit, string> _keySelector;

    /// <summary>Creates the evaluator.</summary>
    /// <param name="pipeline">Pipeline under test.</param>
    /// <param name="keySelector">Maps a hit to the key the corpus uses. Defaults to
    /// <see cref="RetrievalHit.Key"/>, which is what <c>RetrievedCandidate.Key</c> becomes.</param>
    public PipelineEvaluator(RetrievalPipeline pipeline, Func<RetrievalHit, string>? keySelector = null)
    {
        ArgumentNullException.ThrowIfNull(pipeline);

        _pipeline = pipeline;
        _keySelector = keySelector ?? (hit => hit.Key);
    }

    /// <summary>Runs every case and scores the results at cut-off <paramref name="k"/>.</summary>
    /// <param name="cases">Cases to run.</param>
    /// <param name="k">Cut-off; also the number of hits requested from the pipeline.</param>
    /// <param name="candidatesPerSource">Over-retrieval budget handed to each source, i.e. the
    /// pipeline's <c>topK</c>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<EvaluationReport> RunAsync(
        IReadOnlyList<EvaluationCase> cases,
        int k = 5,
        int candidatesPerSource = 50,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(cases);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(candidatesPerSource);

        var outcomes = new List<QueryOutcome>(cases.Count);

        foreach (EvaluationCase testCase in cases)
        {
            RetrievalResult result = await _pipeline
                .RetrieveAsync(testCase.Query, candidatesPerSource, limit: k, cancellationToken)
                .ConfigureAwait(false);

            outcomes.Add(new QueryOutcome(
                testCase.Query,
                [.. result.Hits.Select(_keySelector)],
                testCase.RelevantKeys));
        }

        return Evaluator.Evaluate(outcomes, k);
    }
}