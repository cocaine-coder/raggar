namespace Raggar.Retrieval.Tests;

using Raggar.Rerank;

public class RetrievalPipelineTests
{
    [Fact]
    public async Task Fuses_two_sources_and_keeps_both_scores_apart()
    {
        var pipeline = new RetrievalPipeline(
            [new FakeSource("vector", "b", "a") { StartScore = 0.8 }, new FakeSource("keyword", "a", "c")]);

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        // a: 1/61 (keyword rank 1) + 1/62 (vector rank 2); b: 1/61; c: 1/62
        Assert.Equal(new[] { "a", "b", "c" }, result.Hits.Select(h => h.Key).ToArray());
        Assert.Equal(1d / 61 + 1d / 62, result.Hits[0].FusionScore!.Value, 12);
        Assert.Null(result.Hits[0].RerankScore);

        // The best score any source gave, kept beside the fusion score and never summed.
        Assert.Equal(1.0, result.Hits[0].SourceScore!.Value, 12);   // keyword: a ranks first
        Assert.Equal(0.8, result.Hits[1].SourceScore!.Value, 12);   // vector: b ranks first
        Assert.Equal(0.9, result.Hits[2].SourceScore!.Value, 12);   // keyword: c ranks second
    }

    [Fact]
    public async Task Single_source_keeps_its_order_and_reports_no_fusion_score()
    {
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "x", "y", "z")]);

        RetrievalResult result = await pipeline.RetrieveAsync("q", topK: 3);

        Assert.Equal(new[] { "x", "y", "z" }, result.Hits.Select(h => h.Key).ToArray());
        Assert.All(result.Hits, hit => Assert.Null(hit.FusionScore));
        Assert.False(result.Diagnostics.Reranked);
    }

    [Fact]
    public async Task Reranker_reorders_and_the_original_text_survives()
    {
        var reranker = new FakeReranker((_, input) => Reranked(input, text => text == "text-b" ? 0.9 : 0.1));
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "a", "b")], reranker);

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        Assert.True(result.Diagnostics.Reranked);
        Assert.Equal("b", result.Hits[0].Key);
        Assert.Equal(0.9, result.Hits[0].RerankScore!.Value, 12);
        Assert.Equal("text-b", result.Hits[0].Text);   // not the (possibly truncated) rerank text
        Assert.Equal(2, result.Diagnostics.RerankInputCount);
    }

    [Fact]
    public async Task Reranker_failure_keeps_the_fused_order_and_is_reported()
    {
        var reranker = new FakeReranker((_, input) => Degraded(input.Count));
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "b", "a")], reranker);

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        Assert.False(result.Diagnostics.Reranked);
        Assert.Equal(new[] { "b", "a" }, result.Hits.Select(h => h.Key).ToArray());
        Assert.All(result.Hits, hit => Assert.Null(hit.RerankScore));
        Assert.Contains(result.Diagnostics.Errors, error => error.StartsWith("rerank:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_failing_source_degrades_instead_of_failing_the_call()
    {
        var broken = new FakeSource("keyword", ["ignored"]) { Throw = new InvalidOperationException("index offline") };
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "a", "b"), broken]);

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        Assert.Equal(new[] { "a", "b" }, result.Hits.Select(h => h.Key).ToArray());
        Assert.Equal(2, result.Diagnostics.SourceCount);
        Assert.Equal(1, result.Diagnostics.SucceededSourceCount);
        Assert.Contains("keyword: index offline", result.Diagnostics.Errors);
    }

    [Fact]
    public async Task Every_source_failing_throws_instead_of_returning_nothing()
    {
        var pipeline = new RetrievalPipeline
        ([
            new FakeSource("one", []) { Throw = new InvalidOperationException("boom-1") },
            new FakeSource("two", []) { Throw = new InvalidOperationException("boom-2") },
        ]);

        RetrievalException exception = await Assert.ThrowsAsync<RetrievalException>(
            () => pipeline.RetrieveAsync("q"));

        Assert.Equal(2, exception.Errors.Count);
        Assert.Contains(exception.Errors, error => error.Contains("boom-1", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Rerank_input_is_capped_while_every_candidate_is_still_fused()
    {
        var reranker = new FakeReranker((_, input) => Reranked(input, _ => 0.5));
        var pipeline = new RetrievalPipeline(
            [new FakeSource("vector", "a", "b", "c", "d", "e"), new FakeSource("keyword", "e", "d", "c", "b", "a")],
            reranker,
            new RetrievalPipelineOptions { MaxCandidatesForRerank = 3 });

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        Assert.Equal(3, Assert.Single(reranker.InputCounts));
        Assert.Equal(3, result.Diagnostics.RerankInputCount);
        Assert.Equal(10, result.Diagnostics.CandidateCount);
    }

    [Fact]
    public async Task Limit_truncates_the_final_hits()
    {
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "a", "b", "c", "d")]);

        RetrievalResult result = await pipeline.RetrieveAsync("q", limit: 2);

        Assert.Equal(new[] { "a", "b" }, result.Hits.Select(h => h.Key).ToArray());
        Assert.Equal(2, result.Diagnostics.ResultCount);
    }

    [Fact]
    public async Task TopK_and_weights_reach_the_sources_and_the_fusion()
    {
        var vector = new FakeSource("vector", "a", "b");
        var keyword = new FakeSource("keyword", "b", "a");

        var pipeline = new RetrievalPipeline(
            [vector, keyword],
            options: new RetrievalPipelineOptions { SourceWeights = new Dictionary<string, double> { ["keyword"] = 5 } });

        RetrievalResult result = await pipeline.RetrieveAsync("q", topK: 7);

        Assert.Equal(7, vector.LastTopK);
        Assert.Equal(7, keyword.LastTopK);

        // Equal fusion would rank "a" first (it wins the first list on best rank);
        // the keyword weight puts "b" on top instead.
        Assert.Equal("b", result.Hits[0].Key);
    }

    [Fact]
    public void Rejects_a_pipeline_without_usable_sources()
    {
        Assert.Throws<ArgumentException>(() => new RetrievalPipeline([]));

        Assert.Throws<ArgumentException>(
            () => new RetrievalPipeline([new FakeSource("dup", "a"), new FakeSource("dup", "b")]));

        Assert.Throws<ArgumentException>(
            () => new RetrievalPipeline([null!]));
    }

    [Fact]
    public async Task Rejects_an_empty_query_and_a_non_positive_topK()
    {
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "a")]);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => pipeline.RetrieveAsync("   "));
        await Assert.ThrowsAnyAsync<ArgumentOutOfRangeException>(() => pipeline.RetrieveAsync("q", topK: 0));
    }

    [Fact]
    public async Task Agreement_between_sources_is_surfaced_on_each_hit()
    {
        var pipeline = new RetrievalPipeline(
            [new FakeSource("vector", "shared", "a-only"), new FakeSource("keyword", "shared", "b-only")]);

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        RetrievalHit first = result.Hits[0];
        Assert.Equal("shared", first.Key);
        Assert.Equal(2, first.ListCount);      // both modes found it
        Assert.Equal(1, first.BestRank);

        Assert.All(result.Hits.Skip(1), hit => Assert.Equal(1, hit.ListCount));
        Assert.Equal(1, result.Diagnostics.MultiSourceCount);
    }

    [Fact]
    public async Task A_single_source_reports_list_count_one_and_its_own_ranks()
    {
        var pipeline = new RetrievalPipeline([new FakeSource("vector", "x", "y", "z")]);

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        Assert.Equal(new[] { 1, 2, 3 }, result.Hits.Select(hit => hit.BestRank).ToArray());
        Assert.All(result.Hits, hit => Assert.Equal(1, hit.ListCount));
        Assert.Equal(0, result.Diagnostics.MultiSourceCount);
    }

    [Fact]
    public async Task A_slow_source_times_out_and_degrades_like_a_failing_one()
    {
        var slow = new FakeSource("tag", ["tag-only"]) { Delay = TimeSpan.FromSeconds(30) };
        var pipeline = new RetrievalPipeline(
            [new FakeSource("vector", "a", "b"), slow],
            options: new RetrievalPipelineOptions { SourceTimeout = TimeSpan.FromMilliseconds(50) });

        RetrievalResult result = await pipeline.RetrieveAsync("q");

        Assert.Equal(new[] { "a", "b" }, result.Hits.Select(hit => hit.Key).ToArray());
        Assert.Equal(1, result.Diagnostics.SucceededSourceCount);
        Assert.Contains(result.Diagnostics.Errors, error => error.Contains("timed out", StringComparison.Ordinal));
    }

    [Fact]
    public void Source_timeout_must_be_positive()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new RetrievalPipeline(
            [new FakeSource("vector", "a")],
            options: new RetrievalPipelineOptions { SourceTimeout = TimeSpan.Zero }));
    }

    // ---- fakes -------------------------------------------------------------------------

    private sealed class FakeSource(string name, params string[] keys) : IRetrievalSource
    {
        public string Name => name;

        public Exception? Throw { get; init; }

        /// <summary>Score of the first candidate; later ones step down by 0.1.</summary>
        public double StartScore { get; init; } = 1.0;

        public int? LastTopK { get; private set; }

        /// <summary>Simulates a source that answers slowly.</summary>
        public TimeSpan Delay { get; init; }

        public async Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
            string query,
            int topK,
            CancellationToken cancellationToken = default)
        {
            if (Throw is not null)
            {
                throw Throw;
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            LastTopK = topK;

            IReadOnlyList<RetrievedCandidate> candidates =
            [
                .. keys.Select((key, position) => new RetrievedCandidate(
                    key,
                    $"text-{key}",
                    Payload: $"payload-{key}",
                    Score: Math.Round(StartScore - (position * 0.1), 2))),
            ];

            return candidates;
        }
    }

    private sealed class FakeReranker(Func<string, IReadOnlyList<RerankCandidate>, RerankResponse> respond) : IReranker
    {
        public List<int> InputCounts { get; } = [];

        public Task<RerankResponse> RerankAsync(
            string query,
            IReadOnlyList<RerankCandidate> candidates,
            int? topN = null,
            CancellationToken cancellationToken = default)
        {
            InputCounts.Add(candidates.Count);
            return Task.FromResult(respond(query, candidates));
        }
    }

    private static RerankResponse Reranked(IReadOnlyList<RerankCandidate> input, Func<string, double> score)
    {
        RerankItem[] items =
        [
            .. input
                .Select((candidate, index) => new RerankItem(
                    index,

                    // A real backend sees a truncated passage; the pipeline must not hand that back.
                    "TRUNCATED",
                    candidate.Payload,
                    candidate.RetrievalScore,
                    score(candidate.Text)))
                .OrderByDescending(item => item.RelevanceScore),
        ];

        return new RerankResponse(
            items,
            new RerankDiagnostics(RerankOutcome.Reranked, input.Count, items.Length, 0, 1, 1, RerankScoreScale.Probability));
    }

    private static RerankResponse Degraded(int count) =>
        new(
            [.. Enumerable.Range(0, count).Select(index => new RerankItem(index, "text", null, null, null))],
            new RerankDiagnostics(RerankOutcome.ModelError, count, count, 0, 1, 1, RerankScoreScale.Probability, "backend down"));
}