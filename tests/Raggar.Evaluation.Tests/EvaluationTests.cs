using Raggar.Retrieval;

namespace Raggar.Evaluation.Tests;

public class EvaluationTests
{
    private static readonly string[] Abc = ["a", "b", "c"];

    [Fact]
    public void Recall_counts_relevant_keys_inside_the_window()
    {
        Assert.Equal(1.0, RetrievalMetrics.Recall(["a", "b", "c"], ["c"], 3), 6);
        Assert.Equal(2d / 3, RetrievalMetrics.Recall(["a", "c"], ["a", "b", "c"], 2), 6);
        Assert.Equal(0.0, RetrievalMetrics.Recall(["a", "b", "c"], ["z"], 3), 6);
        Assert.Equal(0.0, RetrievalMetrics.Recall(["a", "b", "c"], [], 3), 6);
    }

    [Fact]
    public void Recall_ignores_duplicated_relevant_keys()
    {
        Assert.Equal(1.0, RetrievalMetrics.Recall(Abc, ["a", "a", "b"], 3), 6);
    }

    [Fact]
    public void First_relevant_rank_is_one_based_and_zero_when_missing()
    {
        Assert.Equal(3, RetrievalMetrics.FirstRelevantRank(Abc, ["c"], 3));
        Assert.Equal(1, RetrievalMetrics.FirstRelevantRank(Abc, ["a", "z"], 3));
        Assert.Equal(0, RetrievalMetrics.FirstRelevantRank(Abc, ["c"], 2));   // cut before it
        Assert.Equal(0, RetrievalMetrics.FirstRelevantRank(Abc, ["z"], 3));
    }

    [Fact]
    public void Ndcg_penalises_a_late_hit_and_handles_several_relevant_keys()
    {
        // rank 3 of 1 relevant: dcg = 1/log2(4) = 0.5, idcg = 1.
        Assert.Equal(0.5, RetrievalMetrics.Ndcg(Abc, ["c"], 3), 6);

        // retrieved a,c of relevant a,b,c at k=2: the ideal top-2 is a plus one of the others,
        // so the found order is already ideal.
        Assert.Equal(1.0, RetrievalMetrics.Ndcg(["a", "c"], ["a", "b", "c"], 2), 6);

        // The same order at k=3 has a third slot it did not fill.
        double expected = (1 + (1 / Math.Log2(3))) / (1 + (1 / Math.Log2(3)) + 0.5);
        Assert.Equal(expected, RetrievalMetrics.Ndcg(["a", "c"], ["a", "b", "c"], 3), 6);

        Assert.Equal(1.0, RetrievalMetrics.Ndcg(["a", "b"], ["a"], 2), 6);
        Assert.Equal(0.0, RetrievalMetrics.Ndcg(Abc, [], 3), 6);
    }

    [Fact]
    public void Evaluate_averages_the_cases()
    {
        QueryOutcome[] outcomes =
        [
            new("q1", Abc, ["c"]),      // rank 3, recall 1, ndcg 0.5
            new("q2", Abc, ["a"]),      // rank 1, recall 1, ndcg 1
            new("q3", ["x"], ["c"]),    // nothing
        ];

        EvaluationReport report = Evaluator.Evaluate(outcomes, 3);

        Assert.Equal(3, report.CaseCount);
        Assert.Equal(2d / 3, report.RecallAtK, 6);   // q3 found nothing
        Assert.Equal((1d / 3 + 1 + 0) / 3, report.Mrr, 6);
        Assert.Equal((0.5 + 1 + 0) / 3, report.NdcgAtK, 6);
        Assert.Equal(new[] { 3, 1, 0 }, report.Cases.Select(c => c.FirstRelevantRank).ToArray());
        Assert.Contains("recall=", report.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_corpus_reports_zeroes()
    {
        EvaluationReport report = Evaluator.Evaluate([], 5);

        Assert.Equal(0, report.CaseCount);
        Assert.Equal(0.0, report.RecallAtK);
    }

    [Fact]
    public void A_corpus_loads_from_snake_case_json()
    {
        const string json = """
            {
              "name": "mocks",
              "cases": [
                { "id": "q1", "query": "哪个矿区含水率最高？", "relevant_keys": ["page-3", "page-4"] },
                { "query": "技术栈是什么？", "relevant_keys": ["page-1"] }
              ]
            }
            """;

        EvaluationCorpus corpus = EvaluationCorpus.Load(json);

        Assert.Equal("mocks", corpus.Name);
        Assert.Equal(2, corpus.Cases.Count);
        Assert.Equal("q1", corpus.Cases[0].Id);
        Assert.Equal(["page-3", "page-4"], corpus.Cases[0].RelevantKeys);
        Assert.Null(corpus.Cases[1].Id);
    }

    [Fact]
    public async Task A_pipeline_is_scored_through_the_same_metrics()
    {
        var pipeline = new RetrievalPipeline([new FixedSource("a", "b", "c")]);
        var evaluator = new PipelineEvaluator(pipeline);

        EvaluationCase[] cases =
        [
            new("q1", ["c"]),   // rank 3
            new("q2", ["a"]),   // rank 1
        ];

        EvaluationReport report = await evaluator.RunAsync(cases, k: 3);

        Assert.Equal(1.0, report.RecallAtK, 6);   // both cases found their key inside k
        Assert.Equal((1d / 3 + 1) / 2, report.Mrr, 6);
        Assert.Equal((0.5 + 1) / 2, report.NdcgAtK, 6);
    }

    private sealed class FixedSource(params string[] keys) : IRetrievalSource
    {
        public string Name => "fixed";

        public Task<IReadOnlyList<RetrievedCandidate>> RetrieveAsync(
            string query,
            int topK,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RetrievedCandidate>>(
                [.. keys.Take(topK).Select(key => new RetrievedCandidate(key, "text-" + key))]);
    }
}