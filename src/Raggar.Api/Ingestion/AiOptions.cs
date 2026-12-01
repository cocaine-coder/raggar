namespace Raggar.Api.Ingestion;

/// <summary>Where the embedding model lives. One endpoint per model kind — see the note below.</summary>
/// <remarks>
/// The embedding and chat endpoints are different ports on the same host in this deployment, and
/// the OpenAI client carries its base address. Sharing one client between the two would send chat
/// requests to the embedding server, which answers with a 500 that says nothing about the real
/// cause. Each kind gets its own client.
/// </remarks>
public sealed class EmbeddingOptions
{
    public const string SectionName = "Models:Embedding";

    public string BaseUrl { get; set; } = "http://localhost:8080/v1";

    public string Model { get; set; } = "tutu-embed";

    public string? ApiKey { get; set; }

    /// <summary>
    /// Vector width the space must match. The <c>chunks.embedding</c> column is
    /// <c>vector(1024)</c>, so this is not a preference — a mismatched model cannot be written.
    /// </summary>
    public int Dimensions { get; set; } = 1024;

    /// <summary>Texts per embedding request.</summary>
    public int BatchSize { get; set; } = 32;
}

/// <summary>Optional cross-encoder stage. Off when <see cref="BaseUrl"/> is empty.</summary>
public sealed class RerankOptions
{
    public const string SectionName = "Models:Rerank";

    public string BaseUrl { get; set; } = "";

    public string Model { get; set; } = "tutu-rerank";

    public string? ApiKey { get; set; }

    /// <summary>
    /// <c>logit</c> or <c>probability</c>. This backend returns raw logits (7.84, -11.03), so
    /// treating them as probabilities would make every threshold meaningless.
    /// </summary>
    public string ScoreScale { get; set; } = "logit";

    public bool Enabled => !string.IsNullOrWhiteSpace(BaseUrl);
}

/// <summary>Where documents get parsed. Mirrors <c>MinerUReaderOptions</c> plus the endpoint.</summary>
public sealed class ParsingOptions
{
    public const string SectionName = "Parsing";

    public string MinerUBaseUrl { get; set; } = "http://localhost:8000";

    /// <summary>Tier passed to MinerU: <c>basic</c>, <c>standard</c>, <c>advanced</c>, <c>flash</c>.</summary>
    public string MinerUTier { get; set; } = "basic";

    /// <summary>Optional MarkItDown MCP endpoint for office formats; PDFs still go to MinerU.</summary>
    public string? MarkItDownMcpUrl { get; set; }
}