namespace Raggar.Rerank;

/// <summary>Which rerank wire protocol the endpoint speaks.</summary>
public enum RerankWireProtocol
{
    /// <summary>
    /// <c>POST {base}/rerank</c> (or <c>/v1/rerank</c>) with
    /// <c>{model, query, documents, top_n, return_documents}</c>, answering
    /// <c>{results: [{index, relevance_score, document}]}</c>.
    /// Cohere defined this shape; Jina, SiliconFlow, vLLM, llama-server's
    /// <c>--reranking</c> endpoint and most OpenAI-compatible gateways copy it.
    /// </summary>
    CohereCompatible,

    /// <summary>
    /// Hugging Face Text Embeddings Inference: <c>POST {base}/rerank</c> with
    /// <c>{query, texts, truncate, raw_scores}</c>, answering a bare array of
    /// <c>{index, score}</c>. The model is chosen when the TEI server starts, so
    /// <see cref="RerankerHttpOptions.Model"/> is not sent.
    /// </summary>
    Tei,
}

/// <summary>Settings for <see cref="RerankerHttpClient"/>.</summary>
public sealed class RerankerHttpOptions
{
    /// <summary>
    /// Base URL of the rerank service, e.g. <c>http://localhost:8080</c>,
    /// <c>https://api.cohere.com</c> or a gateway root. When it already ends with
    /// <c>/rerank</c> it is used verbatim.
    /// </summary>
    public string BaseUrl { get; set; } = "";

    /// <summary>Wire protocol. Defaults to <see cref="RerankWireProtocol.CohereCompatible"/>.</summary>
    public RerankWireProtocol Protocol { get; set; } = RerankWireProtocol.CohereCompatible;

    /// <summary>Bearer token, sent only when non-empty. TEI needs one only when it was
    /// started with <c>--api-key</c>.</summary>
    public string? ApiKey { get; set; }

    /// <summary>Model name. Required by <see cref="RerankWireProtocol.CohereCompatible"/>,
    /// ignored by <see cref="RerankWireProtocol.Tei"/>.</summary>
    public string? Model { get; set; }

    /// <summary>Endpoint path appended to <see cref="BaseUrl"/>. When unset it defaults to
    /// <c>/v1/rerank</c> for Cohere-compatible and <c>/rerank</c> for TEI.</summary>
    public string? Path { get; set; }

    /// <summary>Passages per request. Defaults to 32, which is TEI's
    /// <c>--max-client-batch-size</c> default; a larger value can make TEI reject the
    /// whole request.</summary>
    public int BatchSize { get; set; } = 32;

    /// <summary>
    /// Longest passage sent to the model, in characters; longer ones are truncated rather
    /// than dropped. Defaults to 2000, a conservative stand-in for a 512-token window.
    /// Zero or less disables truncation.
    /// </summary>
    public int MaxPassageChars { get; set; } = 2000;

    /// <summary>Requests in flight at once. Defaults to 4.</summary>
    public int MaxConcurrency { get; set; } = 4;

    /// <summary>Ask Cohere-compatible backends to echo the documents. Off by default;
    /// callers index into their own list instead.</summary>
    public bool IncludeDocuments { get; set; }

    /// <summary>TEI only: request raw logits instead of a 0..1 probability. Implies
    /// <see cref="RerankScoreScale.Logit"/>, because <c>raw_scores: true</c> is defined to
    /// return log-odds.</summary>
    public bool RawScores { get; set; }

    /// <summary>
    /// What the backend's numbers mean. Defaults to <see cref="RerankScoreScale.Probability"/>,
    /// which is what Cohere, TEI (with <c>raw_scores: false</c>) and most gateways return.
    /// Set it to <see cref="RerankScoreScale.Logit"/> for a backend that answers unbounded
    /// log-odds (llama.cpp-style rerank servers often do): a 0.5 threshold would then reject
    /// almost everything.
    /// </summary>
    public RerankScoreScale ScoreScale { get; set; } = RerankScoreScale.Probability;

    /// <summary>
    /// Converts logits to a 0..1 probability with the logistic function before returning
    /// them, so a relevance threshold keeps its meaning. Requires logit scores; for a single
    /// logit it is exactly what TEI's <c>raw_scores: false</c> does server-side.
    /// </summary>
    public bool SigmoidLogits { get; set; }

    /// <summary>Throw instead of degrading to retrieval order when the backend fails.</summary>
    public bool ThrowOnError { get; set; }

    /// <summary>Retries for 429, 5xx and transport failures. Defaults to 1. Other 4xx
    /// statuses are never retried: they mean the configuration is wrong.</summary>
    public int MaxRetries { get; set; } = 1;

    /// <summary>Per-request timeout. Defaults to 30 seconds.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The scale the backend answers in.</summary>
    internal RerankScoreScale DeclaredScale =>
        Protocol == RerankWireProtocol.Tei && RawScores ? RerankScoreScale.Logit : ScoreScale;

    /// <summary>The scale this client reports scores in.</summary>
    internal RerankScoreScale EffectiveScale =>
        SigmoidLogits ? RerankScoreScale.Probability : DeclaredScale;

    internal string ResolveUrl()
    {
        string baseUrl = BaseUrl.TrimEnd('/');
        if (baseUrl.EndsWith("/rerank", StringComparison.OrdinalIgnoreCase))
        {
            return baseUrl;
        }

        string path = string.IsNullOrWhiteSpace(Path)
            ? Protocol == RerankWireProtocol.Tei ? "/rerank" : "/v1/rerank"
            : Path!.Trim();

        // An OpenAI-style base URL already ends with /v1; appending the default /v1/rerank
        // to it would produce /v1/v1/rerank.
        if (baseUrl.EndsWith("/v1", StringComparison.OrdinalIgnoreCase) &&
            path.StartsWith("/v1/", StringComparison.OrdinalIgnoreCase))
        {
            path = path[3..];
        }

        return baseUrl + (path.StartsWith('/') ? path : "/" + path);
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(BaseUrl))
        {
            throw new ArgumentException("BaseUrl is required.", nameof(BaseUrl));
        }

        if (!Uri.TryCreate(ResolveUrl(), UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("BaseUrl must be an absolute http or https URL.", nameof(BaseUrl));
        }

        if (Protocol == RerankWireProtocol.CohereCompatible && string.IsNullOrWhiteSpace(Model))
        {
            throw new ArgumentException(
                "Model is required for the Cohere-compatible protocol; TEI only would ignore it.",
                nameof(Model));
        }

        if (BatchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(BatchSize), BatchSize, "BatchSize must be positive.");
        }

        if (MaxConcurrency <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxConcurrency), MaxConcurrency, "MaxConcurrency must be positive.");
        }

        if (MaxRetries < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxRetries), MaxRetries, "MaxRetries must not be negative.");
        }

        if (Timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(Timeout), Timeout, "Timeout must be positive.");
        }

        if (SigmoidLogits && DeclaredScale != RerankScoreScale.Logit)
        {
            throw new ArgumentException(
                "SigmoidLogits converts logits, so the scores have to be logits: set " +
                "ScoreScale = Logit (or RawScores = true for TEI).",
                nameof(SigmoidLogits));
        }
    }
}

/// <summary>A rerank backend refused the request or answered something unparseable.</summary>
public sealed class RerankWireException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RerankWireException(
        string message,
        System.Net.HttpStatusCode? statusCode = null,
        string? responseBody = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }

    /// <summary>HTTP status of the failed response, when there was one.</summary>
    public System.Net.HttpStatusCode? StatusCode { get; }

    /// <summary>The first part of the response body, when there was one.</summary>
    public string? ResponseBody { get; }
}