using System.Text.Json.Serialization;

namespace Raggar.Rerank.Wire;

// Wire shapes, kept private to the package. Source-generated, because a rerank client
// has to survive Native AOT: reflection-based System.Text.Json would be trimmed away.

internal sealed class CohereRerankRequest
{
    public string? Model { get; set; }
    public string? Query { get; set; }
    public string[]? Documents { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? TopN { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? ReturnDocuments { get; set; }
}

internal sealed class CohereRerankResponse
{
    public CohereResult[]? Results { get; set; }
    public string? Error { get; set; }
}

internal sealed class CohereResult
{
    public int Index { get; set; }

    // Cohere answers relevance_score; a fair number of gateways copy the field
    // name from TEI or from older docs and send score instead.
    public double? RelevanceScore { get; set; }
    public double? Score { get; set; }
}

internal sealed class TeiRerankRequest
{
    public string? Query { get; set; }
    public string[]? Texts { get; set; }
    public bool Truncate { get; set; }
    public bool RawScores { get; set; }
}

internal sealed class TeiRerankResult
{
    public int Index { get; set; }
    public double? Score { get; set; }
}

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(CohereRerankRequest))]
[JsonSerializable(typeof(CohereRerankResponse))]
[JsonSerializable(typeof(TeiRerankRequest))]
[JsonSerializable(typeof(TeiRerankResult[]))]
internal sealed partial class RerankJsonContext : JsonSerializerContext;