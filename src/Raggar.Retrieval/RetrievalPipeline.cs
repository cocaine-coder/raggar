using System.Diagnostics;
using Raggar.Rerank;

namespace Raggar.Retrieval;

/// <summary>
/// Runs several <see cref="IRetrievalSource"/>s in parallel, fuses their lists with reciprocal
/// rank fusion, then optionally reranks the result.
/// </summary>
/// <remarks>
/// <para>
/// Recall and precision are two different jobs. Sources are cheap and generous — they should
/// over-retrieve — and the cross-encoder is expensive and picky, so only a bounded slice of the
/// fused list reaches it (<see cref="RetrievalPipelineOptions.MaxCandidatesForRerank"/>).
/// </para>
/// <para>
/// A failing source degrades: its list is dropped and the failure is recorded in
/// <see cref="RetrievalDiagnostics.Errors"/>, because a keyword index being down should not take
/// the whole answer with it. Only when every source fails does the call throw
/// <see cref="RetrievalException"/>.
/// </para>
/// </remarks>
public sealed class RetrievalPipeline
{
    private readonly IRetrievalSource[] _sources;
    private readonly IReranker? _reranker;
    private readonly RetrievalPipelineOptions _options;

    /// <summary>Creates the pipeline.</summary>
    /// <param name="sources">Sources to query. At least one, with unique names.</param>
    /// <param name="reranker">Optional second stage. Without one the result is the fused
    /// order.</param>
    /// <param name="options">Fusion and rerank settings.</param>
    public RetrievalPipeline(
        IReadOnlyList<IRetrievalSource> sources,
        IReranker? reranker = null,
        RetrievalPipelineOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(sources);

        if (sources.Count == 0)
        {
            throw new ArgumentException("At least one retrieval source is required.", nameof(sources));
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        var copy = new IRetrievalSource[sources.Count];
        for (int i = 0; i < sources.Count; i++)
        {
            IRetrievalSource source = sources[i]
                ?? throw new ArgumentException($"Source at position {i} is null.", nameof(sources));

            if (string.IsNullOrWhiteSpace(source.Name))
            {
                throw new ArgumentException($"Source at position {i} has no Name.", nameof(sources));
            }

            if (!names.Add(source.Name))
            {
                throw new ArgumentException(
                    $"Duplicate source name '{source.Name}'; names key the weights, so they have to be unique.",
                    nameof(sources));
            }

            copy[i] = source;
        }

        _sources = copy;
        _reranker = reranker;
        _options = options ?? new RetrievalPipelineOptions();
        _options.Validate();
    }

    /// <summary>Retrieves, fuses and (when a reranker is configured) reranks.</summary>
    /// <param name="query">User query, ideally already rewritten.</param>
    /// <param name="topK">Candidates requested from each source. Defaults to 50.</param>
    /// <param name="limit">Hits to return; <see langword="null"/> returns everything that
    /// survived fusion and reranking.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    public async Task<RetrievalResult> RetrieveAsync(
        string query,
        int topK = 50,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(query);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(topK);

        long startedAt = Stopwatch.GetTimestamp();

        Task<SourceOutcome>[] pending = [.. _sources.Select(source => RunSourceAsync(source, query, topK, cancellationToken))];
        SourceOutcome[] outcomes = await Task.WhenAll(pending).ConfigureAwait(false);

        var errors = new List<string>();
        var contributing = new List<SourceOutcome>(outcomes.Length);
        foreach (SourceOutcome outcome in outcomes)
        {
            if (outcome.Error is null)
            {
                contributing.Add(outcome);
            }
            else
            {
                errors.Add(outcome.Error);
            }
        }

        if (contributing.Count == 0)
        {
            // The per-source reasons go into the message, not just into Errors: an exception whose
            // text says "all sources failed" and nothing else costs an hour of poking at logs.
            throw new RetrievalException(
                $"All {_sources.Length} retrieval sources failed: {string.Join(" | ", errors)}",
                errors);
        }

        // The best score any source reported per key, kept because fusion throws scores away.
        var sourceScores = new Dictionary<string, double>(StringComparer.Ordinal);
        int candidateCount = 0;
        foreach (SourceOutcome outcome in contributing)
        {
            foreach (RetrievedCandidate candidate in outcome.Candidates)
            {
                candidateCount++;
                if (candidate.Score is { } score &&
                    (!sourceScores.TryGetValue(candidate.Key, out double best) || score > best))
                {
                    sourceScores[candidate.Key] = score;
                }
            }
        }

        List<RetrievalHit> hits = contributing.Count == 1
            ? [.. contributing[0].Candidates.Select((candidate, rank) => new RetrievalHit(
                candidate.Key,
                candidate.Text,
                candidate.Payload,
                candidate.Score,
                FusionScore: null,
                RerankScore: null,
                ListCount: 1,
                BestRank: rank + 1))]
            : Fuse(contributing, sourceScores);

        bool reranked = false;
        int rerankInputCount = 0;

        if (_reranker is not null && hits.Count > 0)
        {
            int take = Math.Min(_options.MaxCandidatesForRerank, hits.Count);
            var input = new RerankCandidate[take];
            for (int i = 0; i < take; i++)
            {
                RetrievalHit hit = hits[i];

                // The hit travels as the payload so the response can be mapped back by identity
                // rather than by position or by (possibly truncated) text.
                input[i] = new RerankCandidate(hit.Text, Payload: hit, RetrievalScore: hit.FusionScore ?? hit.SourceScore);
            }

            rerankInputCount = take;
            RerankResponse response = await _reranker
                .RerankAsync(query, input, topN: null, cancellationToken)
                .ConfigureAwait(false);

            if (response.IsReranked)
            {
                reranked = true;
                var reordered = new List<RetrievalHit>(take);
                var seen = new HashSet<string>(StringComparer.Ordinal);

                foreach (RerankItem item in response.Items)
                {
                    if (item.Payload is RetrievalHit original && seen.Add(original.Key))
                    {
                        reordered.Add(original with { RerankScore = item.RelevanceScore });
                    }
                }

                // Anything the backend did not score keeps its fused position behind the rest.
                for (int i = 0; i < take; i++)
                {
                    if (seen.Add(hits[i].Key))
                    {
                        reordered.Add(hits[i]);
                    }
                }

                hits = reordered;
            }
            else
            {
                errors.Add($"rerank: {response.Diagnostics.Outcome}"
                    + (string.IsNullOrWhiteSpace(response.Diagnostics.Error) ? "" : $" - {response.Diagnostics.Error}"));
            }
        }

        if (limit is > 0 && hits.Count > limit.Value)
        {
            hits.RemoveRange(limit.Value, hits.Count - limit.Value);
        }

        return new RetrievalResult(
            hits,
            new RetrievalDiagnostics(
                _sources.Length,
                contributing.Count,
                candidateCount,
                rerankInputCount,
                hits.Count,
                reranked,
                (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                errors,
                hits.Count(hit => hit.ListCount > 1)));
    }

    private List<RetrievalHit> Fuse(List<SourceOutcome> contributing, Dictionary<string, double> sourceScores)
    {
        IReadOnlyList<RetrievedCandidate>[] lists = [.. contributing.Select(outcome => outcome.Candidates)];

        double[]? weights = null;
        if (_options.SourceWeights is { Count: > 0 } configured)
        {
            weights = new double[contributing.Count];
            for (int i = 0; i < contributing.Count; i++)
            {
                weights[i] = configured.TryGetValue(contributing[i].Source.Name, out double weight) ? weight : 1d;
            }
        }

        IReadOnlyList<FusedCandidate<RetrievedCandidate>> fused =
            ReciprocalRankFusion.Fuse(lists, candidate => candidate.Key, _options.FusionK, topN: null, weights: weights);

        var hits = new List<RetrievalHit>(fused.Count);
        foreach (FusedCandidate<RetrievedCandidate> entry in fused)
        {
            double? sourceScore = sourceScores.TryGetValue(entry.Item.Key, out double best)
                ? best
                : entry.Item.Score;

            hits.Add(new RetrievalHit(
                entry.Item.Key,
                entry.Item.Text,
                entry.Item.Payload,
                sourceScore,
                entry.Score,
                RerankScore: null,
                ListCount: entry.ListCount,
                BestRank: entry.BestRank));
        }

        return hits;
    }

    private async Task<SourceOutcome> RunSourceAsync(
        IRetrievalSource source,
        string query,
        int topK,
        CancellationToken cancellationToken)
    {
        using CancellationTokenSource? timeout = _options.SourceTimeout is null
            ? null
            : CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        if (timeout is not null)
        {
            timeout.CancelAfter(_options.SourceTimeout!.Value);
        }

        try
        {
            IReadOnlyList<RetrievedCandidate> candidates =
                await source.RetrieveAsync(query, topK, timeout?.Token ?? cancellationToken).ConfigureAwait(false);

            return new SourceOutcome(source, candidates ?? [], Error: null);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (OperationCanceledException)
        {
            return new SourceOutcome(source, [], $"{source.Name}: timed out after {_options.SourceTimeout}");
        }
        catch (Exception exception)
        {
            return new SourceOutcome(source, [], $"{source.Name}: {exception.Message}");
        }
    }

    private readonly record struct SourceOutcome(
        IRetrievalSource Source,
        IReadOnlyList<RetrievedCandidate> Candidates,
        string? Error);
}