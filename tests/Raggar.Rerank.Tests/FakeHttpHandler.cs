using System.Net;
using System.Text;

namespace Raggar.Rerank.Tests;

internal sealed record CapturedRequest(HttpMethod Method, Uri Uri, string Body, string? Authorization);

/// <summary>Transport stub: answers from a queue and records what was actually sent.</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, string, HttpResponseMessage>> _responders = new();
    private readonly Lock _sync = new();

    public List<CapturedRequest> Requests { get; } = [];

    public FakeHttpHandler Respond(Func<HttpRequestMessage, string, HttpResponseMessage> responder)
    {
        _responders.Enqueue(responder);
        return this;
    }

    public FakeHttpHandler RespondJson(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        Respond((_, _) => new HttpResponseMessage(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        });

    public FakeHttpHandler RespondStatus(HttpStatusCode status, string body = "") =>
        Respond((_, _) => new HttpResponseMessage(status)
        {
            Content = new StringContent(body, Encoding.UTF8, "text/plain"),
        });

    public FakeHttpHandler RespondThrow(Exception exception) =>
        Respond((_, _) => throw exception);

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        string body = request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken);

        // Concurrent calls hit this from the concurrency test, so the queue and the log are
        // guarded; a plain Queue<T>/List<T> would corrupt under parallel SendAsync.
        lock (_sync)
        {
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri!,
                body,
                request.Headers.Authorization?.ToString()));

            if (_responders.Count == 0)
            {
                throw new InvalidOperationException(
                    $"FakeHttpHandler has no response queued for request #{Requests.Count}.");
            }

            return _responders.Dequeue()(request, body);
        }
    }
}