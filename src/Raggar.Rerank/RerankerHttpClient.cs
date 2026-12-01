using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Raggar.Rerank.Wire;

namespace Raggar.Rerank;

/// <summary>
/// Reranks candidates by calling an HTTP rerank endpoint. Two wire protocols are spoken:
/// Cohere-compatible (Cohere, Jina, SiliconFlow, vLLM, llama-server, OpenAI-compatible
/// gateways) and TEI.
/// </summary>
/// <remarks>
/// <para>
/// Safe to share: <see cref="RerankAsync"/> keeps no mutable state of its own, so one instance
/// can serve concurrent callers. The one thing that is <em>not</em> thread safe is the
/// <see cref="RerankerHttpOptions"/> instance — it is validated once at construction and read on
/// every call, so treat it as immutable afterwards.
/// </para>
/// <para>
/// The client owns the parts every backend would otherwise reimplement: splitting a
/// candidate set to the service's per-request ceiling, truncating passages to the model's
/// window, bounding concurrency, retrying the failures worth retrying, and degrading to
/// retrieval order when the service is down.
/// </para>
/// <para>
/// The <see cref="HttpClient"/> is borrowed by default, not owned, and its
/// <see cref="HttpClient.BaseAddress"/> and timeout are ignored in favour of
/// <see cref="RerankerHttpOptions"/>. Use <see cref="RerankerHttpClient(RerankerHttpOptions, HttpMessageHandler?)"/>
/// when there is no container to borrow one from, or <c>AddRerankerHttp</c> to let
/// <see cref="IHttpClientFactory"/> manage it.
/// </para>
/// </remarks>
public sealed class RerankerHttpClient : IReranker, IDisposable
{
    private readonly HttpClient _http;
    private readonly RerankerHttpOptions _options;
    private readonly IRerankWire _wire;
    private readonly Uri _endpoint;
    private readonly SemaphoreSlim? _gate;
    private readonly bool _ownsHttpClient;

    /// <summary>Creates a client over a borrowed transport.</summary>
    /// <param name="httpClient">
    /// Borrowed transport. This client never disposes it; its <see cref="HttpClient.BaseAddress"/>
    /// and <see cref="HttpClient.Timeout"/> are not used, because the URL comes from
    /// <see cref="RerankerHttpOptions.BaseUrl"/> and the per-request deadline from
    /// <see cref="RerankerHttpOptions.Timeout"/>.
    /// </param>
    /// <param name="options">Endpoint and governance settings; validated here.</param>
    public RerankerHttpClient(HttpClient httpClient, RerankerHttpOptions options)
        : this(httpClient, options, ownsHttpClient: false)
    {
    }

    /// <summary>
    /// Creates a client that owns its transport, for console apps, scripts and tests that have
    /// no container to borrow one from.
    /// </summary>
    /// <param name="options">Endpoint and governance settings; validated here.</param>
    /// <param name="handler">
    /// Optional transport the owned <see cref="HttpClient"/> is built over (a proxy, a client
    /// certificate handler, a test stub). It is disposed together with this client.
    /// </param>
    public RerankerHttpClient(RerankerHttpOptions options, HttpMessageHandler? handler = null)
        : this(
            handler is null
                ? new HttpClient(CreateDefaultHandler(), disposeHandler: true) { Timeout = System.Threading.Timeout.InfiniteTimeSpan }
                : new HttpClient(handler) { Timeout = System.Threading.Timeout.InfiniteTimeSpan },
            options,
            ownsHttpClient: true)
    {
    }

    /// <summary>
    /// Transport defaults shared with the DI registration. <c>PooledConnectionLifetime</c> is
    /// the one that matters for a client that lives as long as the process does: without it a
    /// reused connection keeps its original IP forever, so a backend that moves or fails over
    /// is never re-resolved.
    /// </summary>
    internal static SocketsHttpHandler CreateDefaultHandler() => new()
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.All,
    };

    private RerankerHttpClient(HttpClient httpClient, RerankerHttpOptions options, bool ownsHttpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _http = httpClient;
        _options = options;
        _ownsHttpClient = ownsHttpClient;
        _wire = options.Protocol switch
        {
            RerankWireProtocol.Tei => new TeiWire(options),
            _ => new CohereWire(options),
        };
        _endpoint = new Uri(options.ResolveUrl());
        _gate = options.MaxConcurrency > 1 ? new SemaphoreSlim(options.MaxConcurrency, options.MaxConcurrency) : null;
    }

    /// <inheritdoc />
    public async Task<RerankResponse> RerankAsync(
        string query,
        IReadOnlyList<RerankCandidate> candidates,
        int? topN = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(candidates);

        long startedAt = Stopwatch.GetTimestamp();

        if (candidates.Count == 0)
        {
            return Degraded([], RerankOutcome.NoCandidates, startedAt, requestCount: 0, truncatedCount: 0);
        }

        // A pure-image or empty rewrite carries nothing to score. Calling the backend with
        // an empty query only earns a rejection, so the retrieval order is returned instead.
        if (string.IsNullOrWhiteSpace(query))
        {
            return Degraded(candidates, RerankOutcome.EmptyQuery, startedAt, requestCount: 0, truncatedCount: 0);
        }

        var passages = new string[candidates.Count];
        int truncatedCount = 0;
        for (int i = 0; i < candidates.Count; i++)
        {
            passages[i] = Truncate(candidates[i].Text, _options.MaxPassageChars, ref truncatedCount);
        }

        int batchSize = _options.BatchSize;
        int batchCount = (passages.Length + batchSize - 1) / batchSize;
        var scored = new ScoredDocument?[passages.Length];

        try
        {
            if (batchCount == 1)
            {
                await SendBatchAsync(query, passages, offset: 0, scored, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                var pending = new Task[batchCount];
                for (int b = 0; b < batchCount; b++)
                {
                    int batch = b;
                    pending[b] = SendBatchGatedAsync(query, passages, batch * batchSize, scored, cancellationToken);
                }

                await Task.WhenAll(pending).ConfigureAwait(false);
            }
        }
        catch (Exception ex) when (!_options.ThrowOnError && IsDegradable(ex) && !cancellationToken.IsCancellationRequested)
        {
            return Degraded(candidates, RerankOutcome.ModelError, startedAt, batchCount, truncatedCount, ex.Message);
        }

        var items = new List<RerankItem>(passages.Length);
        for (int i = 0; i < passages.Length; i++)
        {
            items.Add(new RerankItem(
                Index: i,
                Text: passages[i],
                Payload: candidates[i].Payload,
                RetrievalScore: candidates[i].RetrievalScore,
                RelevanceScore: Convert(scored[i]?.Score)));
        }

        // Descending relevance, ties broken by the retrieval order so the result is stable.
        items.Sort(static (x, y) =>
        {
            int byScore = Nullable.Compare(y.RelevanceScore, x.RelevanceScore);
            return byScore != 0 ? byScore : x.Index.CompareTo(y.Index);
        });

        if (topN is > 0 && items.Count > topN.Value)
        {
            items.RemoveRange(topN.Value, items.Count - topN.Value);
        }

        return new RerankResponse(
            items,
            new RerankDiagnostics(
                RerankOutcome.Reranked,
                candidates.Count,
                items.Count,
                truncatedCount,
                batchCount,
                Elapsed(startedAt),
                _options.EffectiveScale));
    }

    private async Task SendBatchGatedAsync(
        string query,
        string[] passages,
        int offset,
        ScoredDocument?[] scored,
        CancellationToken cancellationToken)
    {
        if (_gate is null)
        {
            await SendBatchAsync(query, passages, offset, scored, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SendBatchAsync(query, passages, offset, scored, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SendBatchAsync(
        string query,
        string[] passages,
        int offset,
        ScoredDocument?[] scored,
        CancellationToken cancellationToken)
    {
        int take = Math.Min(_options.BatchSize, passages.Length - offset);
        string[] documents = passages.AsSpan(offset, take).ToArray();

        for (int attempt = 0; ; attempt++)
        {
            using HttpRequestMessage request = _wire.CreateRequest(_endpoint, query, documents);
            if (!string.IsNullOrEmpty(_options.ApiKey))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _options.ApiKey);
            }

            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            attemptCts.CancelAfter(_options.Timeout);

            try
            {
                using HttpResponseMessage response = await _http
                    .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, attemptCts.Token)
                    .ConfigureAwait(false);

                string body = await response.Content.ReadAsStringAsync(attemptCts.Token).ConfigureAwait(false);

                if (!response.IsSuccessStatusCode)
                {
                    var failure = new RerankWireException(
                        $"Rerank endpoint returned {(int)response.StatusCode} {response.ReasonPhrase}.",
                        response.StatusCode,
                        WireText.Snippet(body));

                    if (attempt < _options.MaxRetries && IsRetryable(response.StatusCode))
                    {
                        await BackoffAsync(attempt, cancellationToken).ConfigureAwait(false);
                        continue;
                    }

                    throw failure;
                }

                IReadOnlyList<ScoredDocument> results = _wire.ReadResponse(body, documents.Length);
                for (int i = 0; i < results.Count; i++)
                {
                    ScoredDocument result = results[i];

                    // Rebase the batch-relative index before storing: each batch is scored
                    // against the same query, so the scores are comparable across batches.
                    scored[offset + result.Index] = new ScoredDocument(offset + result.Index, result.Score);
                }

                return;
            }
            catch (Exception ex) when (attempt < _options.MaxRetries && IsTransportFailure(ex) && !cancellationToken.IsCancellationRequested)
            {
                await BackoffAsync(attempt, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    private static string Truncate(string text, int maxChars, ref int truncatedCount)
    {
        if (maxChars <= 0 || text.Length <= maxChars)
        {
            return text;
        }

        truncatedCount++;

        // Never split a surrogate pair: a lone high surrogate is invalid UTF-16 and some
        // backends reject the whole request over it.
        int cut = char.IsHighSurrogate(text[maxChars - 1]) ? maxChars - 1 : maxChars;
        return text[..cut];
    }

    private static Task BackoffAsync(int attempt, CancellationToken cancellationToken) =>
        Task.Delay(TimeSpan.FromMilliseconds(200 * (attempt + 1)), cancellationToken);

    private static bool IsRetryable(HttpStatusCode status) =>
        status == HttpStatusCode.TooManyRequests || (int)status >= 500;

    private static bool IsTransportFailure(Exception ex) =>
        ex is HttpRequestException or IOException or TaskCanceledException;

    private static bool IsDegradable(Exception ex) =>
        ex is RerankWireException or HttpRequestException or IOException or TaskCanceledException or JsonException;

    private double? Convert(double? score)
    {
        if (score is not { } value)
        {
            return null;
        }

        return _options.SigmoidLogits ? 1d / (1d + Math.Exp(-value)) : value;
    }

    private RerankResponse Degraded(
        IReadOnlyList<RerankCandidate> candidates,
        RerankOutcome outcome,
        long startedAt,
        int requestCount,
        int truncatedCount,
        string? error = null)
    {
        var items = new RerankItem[candidates.Count];
        for (int i = 0; i < candidates.Count; i++)
        {
            items[i] = new RerankItem(
                Index: i,
                Text: candidates[i].Text,
                Payload: candidates[i].Payload,
                RetrievalScore: candidates[i].RetrievalScore,
                RelevanceScore: null);
        }

        return new RerankResponse(
            items,
            new RerankDiagnostics(
                outcome,
                candidates.Count,
                items.Length,
                truncatedCount,
                requestCount,
                Elapsed(startedAt),
                _options.EffectiveScale,
                error));
    }

    private static long Elapsed(long startedAt) => (long)Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds;

    /// <summary>
    /// Disposes the transport when this client created it. A borrowed <see cref="HttpClient"/> is
    /// left alone. Call it only after outstanding <see cref="RerankAsync"/> calls have finished:
    /// disposing an <see cref="HttpClient"/> under an in-flight request cancels that request.
    /// </summary>
    /// <remarks>
    /// The concurrency gate is deliberately not disposed. <see cref="SemaphoreSlim.Dispose"/> makes
    /// a concurrent <see cref="SemaphoreSlim.Release"/> throw <see cref="ObjectDisposedException"/>,
    /// which would turn a shutdown race into a failed query; the semaphore holds no unmanaged
    /// resource here (no <c>AvailableWaitHandle</c> is ever requested), so letting the GC take it
    /// is both safe and quieter.
    /// </remarks>
    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }
}