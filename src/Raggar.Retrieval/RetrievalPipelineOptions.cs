namespace Raggar.Retrieval;

/// <summary>Settings for <see cref="RetrievalPipeline"/>.</summary>
public sealed class RetrievalPipelineOptions
{
    /// <summary>Smoothing constant for reciprocal rank fusion. Defaults to
    /// <see cref="ReciprocalRankFusion.DefaultK"/>.</summary>
    public int FusionK { get; set; } = ReciprocalRankFusion.DefaultK;

    /// <summary>
    /// Per-source weight, keyed by <see cref="IRetrievalSource.Name"/>, e.g. to trust the vector
    /// list more than the keyword list. Sources not named here weigh 1; a weight of 0 drops the
    /// source from fusion without skipping its call (useful while tuning).
    /// </summary>
    public IReadOnlyDictionary<string, double>? SourceWeights { get; set; }

    /// <summary>
    /// How many fused candidates to hand to the reranker. Defaults to 50: a cross-encoder
    /// scores every (query, passage) pair, so its cost is linear in this number, while the gain
    /// flattens out well before it.
    /// </summary>
    public int MaxCandidatesForRerank { get; set; } = 50;

    /// <summary>
    /// How long one source may take before it is treated as failed. <see langword="null"/> (the
    /// default) waits as long as the source needs.
    /// </summary>
    /// <remarks>
    /// Sources run in parallel, so without a limit the slowest one sets the latency of every
    /// query — and a tag lookup joining through a database easily costs ten times what a vector
    /// search does. A timed-out source degrades like a throwing one: its list is dropped and the
    /// reason lands in diagnostics.
    /// </remarks>
    public TimeSpan? SourceTimeout { get; set; }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(FusionK);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxCandidatesForRerank);

        if (SourceTimeout is { } sourceTimeout && sourceTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(SourceTimeout), SourceTimeout, "SourceTimeout must be positive when set.");
        }

        if (SourceWeights is not null)
        {
            foreach (KeyValuePair<string, double> weight in SourceWeights)
            {
                if (double.IsNaN(weight.Value) || weight.Value < 0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(SourceWeights),
                        weight.Value,
                        $"Weight for source '{weight.Key}' must not be negative.");
                }
            }
        }
    }
}