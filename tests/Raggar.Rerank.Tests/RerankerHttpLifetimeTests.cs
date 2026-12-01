using System.Net;
using Microsoft.Extensions.DependencyInjection;

namespace Raggar.Rerank.Tests;

public class RerankerHttpLifetimeTests
{
    [Fact]
    public async Task AddRerankerHttp_registers_a_singleton_backed_by_the_named_client()
    {
        var handler = new FakeHttpHandler().RespondJson(Golden("cohere-rerank-response.json"));
        var services = new ServiceCollection();

        services.AddRerankerHttp(o =>
        {
            o.BaseUrl = "http://localhost:8080";
            o.Model = "bge-reranker-v2-m3";
        }).ConfigurePrimaryHttpMessageHandler(() => handler);

        await using ServiceProvider provider = services.BuildServiceProvider();

        IReranker reranker = provider.GetRequiredService<IReranker>();
        Assert.Same(reranker, provider.GetRequiredService<IReranker>());
        Assert.IsType<RerankerHttpClient>(reranker);

        RerankResponse response = await reranker.RerankAsync("q", [new("a"), new("b"), new("c")]);

        Assert.True(response.IsReranked);
        Assert.Equal("http://localhost:8080/v1/rerank", Assert.Single(handler.Requests).Uri.ToString());
    }

    [Fact]
    public void AddRerankerHttp_leaves_httpclient_timeout_to_the_options()
    {
        var services = new ServiceCollection();
        services.AddRerankerHttp(o =>
        {
            o.BaseUrl = "http://localhost:8080";
            o.Model = "m";
            o.Timeout = TimeSpan.FromMinutes(2);
        });

        using ServiceProvider provider = services.BuildServiceProvider();
        using HttpClient client = provider
            .GetRequiredService<IHttpClientFactory>()
            .CreateClient(RerankerHttpServiceCollectionExtensions.DefaultClientName);

        // A 100 second HttpClient default would pre-empt a two minute rerank deadline.
        Assert.Equal(Timeout.InfiniteTimeSpan, client.Timeout);
        Assert.Null(client.BaseAddress);
    }

    [Fact]
    public void AddRerankerHttp_validates_the_options_at_registration()
    {
        var services = new ServiceCollection();

        ArgumentException exception = Assert.Throws<ArgumentException>(
            () => services.AddRerankerHttp(o => o.Model = "m"));

        Assert.Contains("BaseUrl", exception.Message);
    }

    [Fact]
    public void Owning_constructor_disposes_the_transport_it_was_given()
    {
        var handler = new DisposableHandler();
        var options = new RerankerHttpOptions { BaseUrl = "http://localhost:8080", Model = "m" };

        using (var client = new RerankerHttpClient(options, handler))
        {
            Assert.False(handler.Disposed);
        }

        Assert.True(handler.Disposed);
    }

    [Fact]
    public void Disposing_a_client_over_a_borrowed_transport_leaves_it_alive()
    {
        var handler = new DisposableHandler();
        var options = new RerankerHttpOptions { BaseUrl = "http://localhost:8080", Model = "m" };

        var borrowed = new HttpClient(handler);
        var client = new RerankerHttpClient(borrowed, options);
        client.Dispose();

        Assert.False(handler.Disposed);
        borrowed.Dispose();
        Assert.True(handler.Disposed);
    }

    private static string Golden(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Golden", name));

    private sealed class DisposableHandler : HttpMessageHandler
    {
        public bool Disposed { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            throw new NotSupportedException("This stub only exists to observe disposal.");

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
        }
    }
}
