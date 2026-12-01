
namespace Raggar.Rerank.Tests;

/// <summary>
/// Talks to a real service. Skipped (returns immediately) unless the three environment
/// variables below are set, so the unit suite never needs a backend and no secret is committed.
/// </summary>
/// <remarks>
/// <code>
/// RAGGAR_RERANK_BASEURL=http://10.168.2.104:18081/v1 \
/// RAGGAR_RERANK_MODEL=tutu-rerank \
/// RAGGAR_RERANK_APIKEY=*** dotnet test
/// </code>
/// </remarks>
public class RerankerHttpLiveTests
{
    private const string BaseUrlVariable = "RAGGAR_RERANK_BASEURL";
    private const string ModelVariable = "RAGGAR_RERANK_MODEL";
    private const string ApiKeyVariable = "RAGGAR_RERANK_APIKEY";

    [Fact]
    public async Task Live_backend_puts_the_relevant_passage_first()
    {
        string? baseUrl = Environment.GetEnvironmentVariable(BaseUrlVariable);
        string? model = Environment.GetEnvironmentVariable(ModelVariable);

        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(model))
        {
            return;
        }

        var options = new RerankerHttpOptions
        {
            BaseUrl = baseUrl,
            Model = model,
            ApiKey = Environment.GetEnvironmentVariable(ApiKeyVariable),

            // llama.cpp-style rerank servers answer unbounded logits; a probability
            // threshold would reject everything on them.
            ScoreScale = RerankScoreScale.Logit,
            Timeout = TimeSpan.FromSeconds(30),
        };

        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        var reranker = new RerankerHttpClient(http, options);

        RerankCandidate[] candidates =
        [
            new("岩石切片是将岩样切割成薄片用于显微镜观察的制样方法。", "relevant", 0.71),
            new("今天天气很好适合出去玩。", "noise-1", 0.68),
            new("切片机的刀片需要定期更换以保证切面平整。", "noise-2", 0.65),
        ];

        RerankResponse response = await reranker.RerankAsync("什么是岩石切片", candidates, topN: 2);

        Assert.True(response.IsReranked, response.Diagnostics.Error);
        Assert.Equal(2, response.Items.Count);
        Assert.Equal("relevant", response.Items[0].Payload);
        Assert.All(response.Items, item => Assert.NotNull(item.RelevanceScore));

        // The retrieval score survives, so the caller can still fuse with RRF.
        Assert.All(response.Items, item => Assert.NotNull(item.RetrievalScore));
    }
}
