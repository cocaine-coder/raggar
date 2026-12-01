namespace Raggar.Retrieval;

/// <summary>One candidate produced by fusing several ranked lists.</summary>
/// <typeparam name="T">Candidate type.</typeparam>
/// <param name="Item">The candidate, taken from the first list it appeared in.</param>
/// <param name="Score">Fused score: the sum of <c>weight / (k + rank)</c> over the lists that
/// contained it. Comparable only with other fused scores from the same call.</param>
/// <param name="BestRank">The best (smallest) 1-based rank it held in any list.</param>
/// <param name="ListCount">How many lists contained it. Two lists out of two is a much
/// stronger signal than two lists out of five.</param>
public sealed record FusedCandidate<T>(T Item, double Score, int BestRank, int ListCount);

/// <summary>
/// Reciprocal rank fusion: combines several ranked lists into one using only the positions,
/// never the scores.
/// </summary>
/// <remarks>
/// <para>
/// This is the fusion to reach for when the lists come from incomparable scorers — a cosine
/// similarity and a BM25 score, or a vector score and a cross-encoder's logit. Adding those
/// numbers would be meaningless; adding <c>1 / (k + rank)</c> is not, because rank is the only
/// thing every retriever can honestly produce.
/// </para>
/// <para>
/// <c>k</c> (default 60, from Cormack et al.) flattens the curve so the top few positions do
/// not dominate: with <c>k = 60</c>, rank 1 scores 0.0164 and rank 10 scores 0.0143.
/// </para>
/// </remarks>
public static class ReciprocalRankFusion
{
    /// <summary>The usual smoothing constant.</summary>
    public const int DefaultK = 60;

    /// <summary>Fuses ranked lists into one, best first.</summary>
    /// <typeparam name="T">Candidate type.</typeparam>
    /// <typeparam name="TKey">Identity used to recognise the same candidate across lists.</typeparam>
    /// <param name="rankedLists">Lists to fuse, each already ordered best first.</param>
    /// <param name="keySelector">Identity of a candidate. Without it, an item in two lists would
    /// be counted as two separate candidates.</param>
    /// <param name="k">Smoothing constant; larger values flatten the contribution of top
    /// ranks. Must be positive.</param>
    /// <param name="topN">How many to return; <see langword="null"/> or non-positive returns
    /// everything.</param>
    /// <param name="weights">Optional per-list weight, e.g. to trust the vector list more than
    /// the keyword list. Defaults to 1 for every list; a weight of 0 drops a list.</param>
    /// <returns>Fused candidates, ordered by score, then by best rank, then by first
    /// appearance.</returns>
    public static IReadOnlyList<FusedCandidate<T>> Fuse<T, TKey>(
        IReadOnlyList<IReadOnlyList<T>> rankedLists,
        Func<T, TKey> keySelector,
        int k = DefaultK,
        int? topN = null,
        IReadOnlyList<double>? weights = null)
        where TKey : notnull
    {
        ArgumentNullException.ThrowIfNull(rankedLists);
        ArgumentNullException.ThrowIfNull(keySelector);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(k);

        if (weights is not null && weights.Count != rankedLists.Count)
        {
            throw new ArgumentException(
                $"weights has {weights.Count} entries but {rankedLists.Count} lists were given.",
                nameof(weights));
        }

        var accumulated = new Dictionary<TKey, Accumulator<T>>(rankedLists.Count * 8);

        for (int listIndex = 0; listIndex < rankedLists.Count; listIndex++)
        {
            IReadOnlyList<T>? list = rankedLists[listIndex];
            if (list is null)
            {
                continue;
            }

            double weight = weights is null ? 1d : weights[listIndex];
            if (weight <= 0)
            {
                continue;
            }

            for (int position = 0; position < list.Count; position++)
            {
                T item = list[position];
                if (item is null)
                {
                    continue;
                }

                int rank = position + 1;
                double contribution = weight / (k + rank);
                TKey key = keySelector(item);

                if (accumulated.TryGetValue(key, out Accumulator<T>? existing))
                {
                    existing.Score += contribution;
                    existing.ListCount++;
                    existing.BestRank = Math.Min(existing.BestRank, rank);
                }
                else
                {
                    accumulated[key] = new Accumulator<T>(item, contribution, rank, order: accumulated.Count);
                }
            }
        }

        var entries = new List<Accumulator<T>>(accumulated.Count);
        entries.AddRange(accumulated.Values);

        // Score decides; ties fall back to the best rank, then to first appearance, so the
        // result never depends on dictionary iteration order.
        entries.Sort(static (left, right) =>
        {
            int byScore = right.Score.CompareTo(left.Score);
            if (byScore != 0)
            {
                return byScore;
            }

            int byRank = left.BestRank.CompareTo(right.BestRank);
            return byRank != 0 ? byRank : left.Order.CompareTo(right.Order);
        });

        int take = topN is > 0 && entries.Count > topN.Value ? topN.Value : entries.Count;
        var fused = new List<FusedCandidate<T>>(take);
        for (int i = 0; i < take; i++)
        {
            Accumulator<T> entry = entries[i];
            fused.Add(new FusedCandidate<T>(entry.Item, entry.Score, entry.BestRank, entry.ListCount));
        }

        return fused;
    }

    private sealed class Accumulator<T>(T item, double score, int bestRank, int order)
    {
        public T Item { get; } = item;
        public double Score { get; set; } = score;
        public int BestRank { get; set; } = bestRank;
        public int ListCount { get; set; } = 1;
        public int Order { get; } = order;
    }
}