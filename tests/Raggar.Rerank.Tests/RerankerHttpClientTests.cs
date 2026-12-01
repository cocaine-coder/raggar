using System.Net;
using System.Text;
using System.Text.Json;

namespace Raggar.Rerank.Tests;

public class RerankerHttpClientTests
{
    // ---- Cohere-compatible -------------------------------------------------------------

    [Fact]
    public async Task Cohere_sorts_by_relevance_and_keeps_the_retrieval_score_apart()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response.json"));
        IReranker reranker = Create(handler);

        RerankCandidate[] candidates =
        [
            new("alpha", "payload-a", 0.90),
            new("beta", "payload-b", 0.50),
            new("gamma", "payload-c", 0.10),
        ];

        RerankResponse response = await reranker.RerankAsync("what is alpha", candidates);

        Assert.True(response.IsReranked);
        Assert.Equal(RerankOutcome.Reranked, response.Diagnostics.Outcome);
        Assert.Equal(new[] { 2, 0, 1 }, response.Items.Select(i => i.Index).ToArray());
        Assert.Equal(new double?[] { 0.9123, 0.4211, 0.0332 }, response.Items.Select(i => i.RelevanceScore).ToArray());
        Assert.Equal(new double?[] { 0.10, 0.90, 0.50 }, response.Items.Select(i => i.RetrievalScore).ToArray());
        Assert.Equal(new object?[] { "payload-c", "payload-a", "payload-b" }, response.Items.Select(i => i.Payload).ToArray());
        Assert.Equal(3, response.Diagnostics.CandidateCount);
        Assert.Equal(3, response.Diagnostics.ResultCount);
        Assert.Equal(1, response.Diagnostics.RequestCount);
        Assert.Equal(RerankScoreScale.Probability, response.Diagnostics.Scale);
    }

    [Fact]
    public async Task Cohere_request_carries_model_query_and_documents_but_never_top_n()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response.json"));
        IReranker reranker = Create(handler, o => o.ApiKey = "secret");

        await reranker.RerankAsync(
            "what is alpha",
            [new("alpha", "a", 0.9), new("beta", "b", 0.5), new("gamma", "c", 0.1)],
            topN: 2);

        CapturedRequest request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://localhost:8080/v1/rerank", request.Uri.ToString());
        Assert.Equal("Bearer secret", request.Authorization);

        using JsonDocument body = JsonDocument.Parse(request.Body);
        Assert.Equal("bge-reranker-v2-m3", body.RootElement.GetProperty("model").GetString());
        Assert.Equal("what is alpha", body.RootElement.GetProperty("query").GetString());
        Assert.Equal(3, body.RootElement.GetProperty("documents").GetArrayLength());

        // top_n is not sent: its meaning differs between backends, truncation is local.
        Assert.False(body.RootElement.TryGetProperty("top_n", out _));
        Assert.False(body.RootElement.TryGetProperty("return_documents", out _));
    }

    [Fact]
    public async Task Cohere_accepts_score_instead_of_relevance_score()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response-score-field.json"));
        IReranker reranker = Create(handler);

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b")]);

        Assert.True(response.IsReranked);
        Assert.Equal(new double?[] { 0.7742, 0.1204 }, response.Items.Select(i => i.RelevanceScore).ToArray());
    }

    [Fact]
    public async Task Cohere_echoes_documents_only_when_asked()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response.json"));
        IReranker reranker = Create(handler, o => o.IncludeDocuments = true);

        await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.True(body.RootElement.GetProperty("return_documents").GetBoolean());
    }

    [Fact]
    public async Task BaseUrl_that_already_names_the_endpoint_is_used_verbatim()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response.json"));
        IReranker reranker = Create(handler, o => o.BaseUrl = "http://localhost:8080/rerank");

        await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        Assert.Equal("http://localhost:8080/rerank", handler.Requests[0].Uri.ToString());
    }

    // ---- TEI ---------------------------------------------------------------------------

    [Fact]
    public async Task Tei_sends_texts_instead_of_documents_and_no_model()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("tei-rerank-response.json"));
        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
        });

        await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        CapturedRequest request = Assert.Single(handler.Requests);
        Assert.Equal("http://localhost:8080/rerank", request.Uri.ToString());

        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal("q", body.RootElement.GetProperty("query").GetString());
        Assert.Equal(3, body.RootElement.GetProperty("texts").GetArrayLength());

        // TEI before 1.9 starts with --auto-truncate=false and rejects the whole batch.
        Assert.True(body.RootElement.GetProperty("truncate").GetBoolean());
        Assert.False(body.RootElement.GetProperty("raw_scores").GetBoolean());
        Assert.False(body.RootElement.TryGetProperty("model", out _));
        Assert.False(body.RootElement.TryGetProperty("documents", out _));
    }

    [Fact]
    public async Task Tei_raw_scores_switch_the_reported_scale_to_logit()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("tei-rerank-response.json"));
        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.RawScores = true;
        });

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.True(body.RootElement.GetProperty("raw_scores").GetBoolean());
        Assert.Equal(RerankScoreScale.Logit, response.Diagnostics.Scale);
    }

    [Fact]
    public async Task Tei_rank_count_mismatch_degrades_instead_of_silently_reordering()
    {
        var handler = new FakeHttpHandler().RespondJson("""[{"index":0,"score":0.9},{"index":1,"score":0.1}]""");
        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
        });

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        Assert.Equal(RerankOutcome.ModelError, response.Diagnostics.Outcome);
        Assert.Contains("2 ranks for 3 documents", response.Diagnostics.Error);
        Assert.Equal(new[] { 0, 1, 2 }, response.Items.Select(i => i.Index).ToArray());
    }

    // ---- batching, truncation, topN ----------------------------------------------------

    [Fact]
    public async Task Splits_at_batch_size_and_rebases_indices()
    {
        var handler = new FakeHttpHandler();
        for (int i = 0; i < 3; i++)
        {
            handler.Respond((_, body) =>
            {
                int count = JsonDocument.Parse(body).RootElement.GetProperty("texts").GetArrayLength();
                string results = JsonSerializer.Serialize(
                    Enumerable.Range(0, count).Reverse().Select(index => new { index, score = (double)index }));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(results, Encoding.UTF8, "application/json"),
                };
            });
        }

        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.BatchSize = 32;
        });

        RerankCandidate[] candidates = [.. Enumerable.Range(0, 70).Select(i => new RerankCandidate($"doc {i}"))];

        RerankResponse response = await reranker.RerankAsync("q", candidates);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(3, response.Diagnostics.RequestCount);
        Assert.Equal(
            new[] { 32, 32, 6 },
            handler.Requests.Select(r => JsonDocument.Parse(r.Body).RootElement.GetProperty("texts").GetArrayLength()).ToArray());

        // Every candidate came back exactly once, and the text still matches its own index:
        // that is what proves the batch offsets were rebased correctly.
        Assert.Equal(70, response.Items.Count);
        Assert.Equal(Enumerable.Range(0, 70).ToArray(), response.Items.Select(i => i.Index).Order().ToArray());
        Assert.All(response.Items, item => Assert.Equal($"doc {item.Index}", item.Text));
    }

    [Fact]
    public async Task Truncates_long_passages_and_reports_how_many()
    {
        var handler = new FakeHttpHandler().Respond((_, body) =>
        {
            int count = JsonDocument.Parse(body).RootElement.GetProperty("texts").GetArrayLength();
            string results = JsonSerializer.Serialize(Enumerable.Range(0, count).Select(index => new { index, score = 0.5 }));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(results, Encoding.UTF8, "application/json"),
            };
        });

        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.MaxPassageChars = 2000;
        });

        RerankResponse response = await reranker.RerankAsync(
            "q",
            [new(new string('x', 3000)), new("short")]);

        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal(2000, body.RootElement.GetProperty("texts")[0].GetString()!.Length);
        Assert.Equal(1, response.Diagnostics.TruncatedCount);
        Assert.Equal(2000, response.Items.Single(i => i.Index == 0).Text.Length);
    }

    [Fact]
    public async Task Truncation_never_splits_a_surrogate_pair()
    {
        var handler = new FakeHttpHandler().Respond((_, body) =>
        {
            int count = JsonDocument.Parse(body).RootElement.GetProperty("texts").GetArrayLength();
            string results = JsonSerializer.Serialize(Enumerable.Range(0, count).Select(index => new { index, score = 0.5 }));
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(results, Encoding.UTF8, "application/json"),
            };
        });

        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.MaxPassageChars = 5;
        });

        // "abcd" + a surrogate pair; cutting at 5 would leave a lone high surrogate.
        await reranker.RerankAsync("q", [new("abcd\U0001F600xyz")]);

        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal("abcd", body.RootElement.GetProperty("texts")[0].GetString());
    }

    [Fact]
    public async Task TopN_truncates_locally_after_scoring()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("tei-rerank-response.json"));
        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
        });

        RerankResponse response = await reranker.RerankAsync(
            "q",
            [new("a"), new("b"), new("c")],
            topN: 2);

        Assert.Equal(new[] { 2, 0 }, response.Items.Select(i => i.Index).ToArray());
        Assert.Equal(2, response.Diagnostics.ResultCount);
        Assert.Equal(3, response.Diagnostics.CandidateCount);

        // All three were scored; the cut happened here, not at the backend.
        using JsonDocument body = JsonDocument.Parse(handler.Requests[0].Body);
        Assert.Equal(3, body.RootElement.GetProperty("texts").GetArrayLength());
    }

    // ---- degradation, retries, guards --------------------------------------------------

    [Fact]
    public async Task Backend_failure_returns_retrieval_order_instead_of_failing_the_turn()
    {
        var handler = new FakeHttpHandler().RespondStatus(HttpStatusCode.InternalServerError, "boom");
        IReranker reranker = Create(handler, o => o.MaxRetries = 0);

        RerankResponse response = await reranker.RerankAsync("q", [new("a", 1, 0.9), new("b", 2, 0.5)]);

        Assert.False(response.IsReranked);
        Assert.Equal(RerankOutcome.ModelError, response.Diagnostics.Outcome);
        Assert.Contains("500", response.Diagnostics.Error);
        Assert.Equal(new[] { 0, 1 }, response.Items.Select(i => i.Index).ToArray());
        Assert.All(response.Items, item => Assert.Null(item.RelevanceScore));

        // The retrieval score survives the degradation, so the caller can still rank.
        Assert.Equal(new double?[] { 0.9, 0.5 }, response.Items.Select(i => i.RetrievalScore).ToArray());
    }

    [Fact]
    public async Task ThrowOnError_surfaces_the_wire_exception()
    {
        var handler = new FakeHttpHandler().RespondStatus(HttpStatusCode.BadRequest, "bad model");
        IReranker reranker = Create(handler, o => o.ThrowOnError = true);

        RerankWireException exception = await Assert.ThrowsAsync<RerankWireException>(
            () => reranker.RerankAsync("q", [new("a")]));

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Equal("bad model", exception.ResponseBody);
    }

    [Fact]
    public async Task Retries_once_on_503_then_succeeds()
    {
        var handler = new FakeHttpHandler()
            .RespondStatus(HttpStatusCode.ServiceUnavailable, "loading model")
            .RespondJson(Golden("tei-rerank-response.json"));

        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.MaxRetries = 1;
        });

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        Assert.True(response.IsReranked);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Does_not_retry_a_client_error()
    {
        var handler = new FakeHttpHandler().RespondStatus(HttpStatusCode.BadRequest, "wrong field");
        IReranker reranker = Create(handler, o => o.MaxRetries = 3);

        RerankResponse response = await reranker.RerankAsync("q", [new("a")]);

        Assert.Equal(RerankOutcome.ModelError, response.Diagnostics.Outcome);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Empty_candidates_never_reach_the_backend()
    {
        var handler = new FakeHttpHandler();
        IReranker reranker = Create(handler);

        RerankResponse response = await reranker.RerankAsync("q", []);

        Assert.Equal(RerankOutcome.NoCandidates, response.Diagnostics.Outcome);
        Assert.Empty(response.Items);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Empty_query_degrades_without_calling_the_backend()
    {
        var handler = new FakeHttpHandler();
        IReranker reranker = Create(handler);

        RerankResponse response = await reranker.RerankAsync("   ", [new("a"), new("b")]);

        Assert.Equal(RerankOutcome.EmptyQuery, response.Diagnostics.Outcome);
        Assert.Equal(new[] { 0, 1 }, response.Items.Select(i => i.Index).ToArray());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void Cohere_compatible_requires_a_model()
    {
        var handler = new FakeHttpHandler();

        Assert.Throws<ArgumentException>(() => Create(handler, o => o.Model = null));
    }

    [Theory]
    [InlineData("")]
    [InlineData("localhost:8080")]
    [InlineData("ftp://localhost")]
    public void BaseUrl_must_be_absolute_http(string baseUrl)
    {
        var handler = new FakeHttpHandler();

        Assert.Throws<ArgumentException>(() => Create(handler, o => o.BaseUrl = baseUrl));
    }

    [Fact]
    public void Batch_size_must_be_positive()
    {
        var handler = new FakeHttpHandler();

        Assert.Throws<ArgumentOutOfRangeException>(() => Create(handler, o => o.BatchSize = 0));
    }

    [Fact]
    public async Task BaseUrl_ending_in_v1_does_not_produce_a_doubled_prefix()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response.json"));
        IReranker reranker = Create(handler, o => o.BaseUrl = "http://localhost:18081/v1");

        await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        Assert.Equal("http://localhost:18081/v1/rerank", handler.Requests[0].Uri.ToString());
    }

    [Fact]
    public async Task Declared_logit_scale_is_reported_untouched()
    {
        var handler = new FakeHttpHandler().RespondJson(
            """{"results":[{"index":0,"relevance_score":7.84},{"index":1,"relevance_score":-11.03}]}""");
        IReranker reranker = Create(handler, o => o.ScoreScale = RerankScoreScale.Logit);

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b")]);

        Assert.Equal(RerankScoreScale.Logit, response.Diagnostics.Scale);
        Assert.Equal(new double?[] { 7.84, -11.03 }, response.Items.Select(i => i.RelevanceScore).ToArray());
    }

    [Fact]
    public async Task SigmoidLogits_turns_logits_into_probabilities_and_says_so()
    {
        var handler = new FakeHttpHandler().RespondJson(
            """{"results":[{"index":0,"relevance_score":7.84},{"index":1,"relevance_score":0},{"index":2,"relevance_score":-11.03}]}""");
        IReranker reranker = Create(handler, o =>
        {
            o.ScoreScale = RerankScoreScale.Logit;
            o.SigmoidLogits = true;
        });

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        // Order is unchanged by a monotonic transform; the numbers are now thresholdable.
        Assert.Equal(new[] { 0, 1, 2 }, response.Items.Select(i => i.Index).ToArray());
        Assert.Equal(0.5, response.Items[1].RelevanceScore!.Value, precision: 10);
        Assert.True(response.Items[0].RelevanceScore > 0.999);
        Assert.True(response.Items[2].RelevanceScore < 0.001);
        Assert.Equal(RerankScoreScale.Probability, response.Diagnostics.Scale);
    }

    [Fact]
    public void SigmoidLogits_requires_logit_scores()
    {
        var handler = new FakeHttpHandler();

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => Create(handler, o => o.SigmoidLogits = true));

        Assert.Contains("ScoreScale", exception.Message);
    }

    [Fact]
    public async Task Tei_raw_scores_are_logits_without_declaring_the_scale()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("tei-rerank-response.json"));
        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.RawScores = true;
        });

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        Assert.Equal(RerankScoreScale.Logit, response.Diagnostics.Scale);
    }

    // ---- concurrency -------------------------------------------------------------------

    [Fact]
    public async Task One_instance_serves_concurrent_calls_without_crossing_state()
    {
        const int calls = 24;
        var handler = new FakeHttpHandler();
        // Two requests per call, because three candidates go out in batches of two.
        const int requestsPerCall = 2;
        for (int i = 0; i < calls * requestsPerCall; i++)
        {
            // Answer with exactly as many ranks as were sent: a fixed golden body would trip
            // the TEI count check on the short last batch.
            handler.Respond((_, body) =>
            {
                int count = JsonDocument.Parse(body).RootElement.GetProperty("texts").GetArrayLength();
                string json = JsonSerializer.Serialize(
                    Enumerable.Range(0, count).Select(index => new { index, score = (double)index }));
                return new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json, Encoding.UTF8, "application/json"),
                };
            });
        }

        // Two requests per call (three candidates, batch size two), so the concurrency gate and
        // the per-batch offset bookkeeping are both exercised in parallel.
        IReranker reranker = Create(handler, o =>
        {
            o.Protocol = RerankWireProtocol.Tei;
            o.Model = null;
            o.BatchSize = 2;
            o.MaxConcurrency = 4;
        });

        Task<RerankResponse>[] pending =
        [
            .. Enumerable.Range(0, calls).Select(call => reranker.RerankAsync(
                $"q{call}",
                [
                    new($"d{call}-0", $"p{call}-0"),
                    new($"d{call}-1", $"p{call}-1"),
                    new($"d{call}-2", $"p{call}-2"),
                ])),
        ];

        RerankResponse[] responses = await Task.WhenAll(pending);

        Assert.All(responses, response => Assert.True(response.IsReranked));
        for (int call = 0; call < calls; call++)
        {
            Assert.Equal(3, responses[call].Items.Count);
            Assert.Equal(
                Enumerable.Range(0, 3).ToArray(),
                responses[call].Items.Select(i => i.Index).Order().ToArray());

            // Every payload still belongs to its own call: no state crossed between them.
            Assert.All(responses[call].Items, item =>
                Assert.StartsWith($"p{call}-", (string)item.Payload!));
        }

        Assert.Equal(calls * 2, handler.Requests.Count);
    }

    // ---- helpers -----------------------------------------------------------------------

    private static RerankerHttpClient Create(FakeHttpHandler handler, Action<RerankerHttpOptions>? configure = null)
    {
        var options = new RerankerHttpOptions
        {
            BaseUrl = "http://localhost:8080",
            Model = "bge-reranker-v2-m3",
        };

        configure?.Invoke(options);

        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        return new RerankerHttpClient(http, options);
    }

    private static string Golden(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", name));
}
