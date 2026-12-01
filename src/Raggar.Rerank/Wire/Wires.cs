using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace Raggar.Rerank.Wire;

/// <summary>One document scored by the backend, with an index that the caller rebases.</summary>
internal readonly record struct ScoredDocument(int Index, double Score);

internal static class WireText
{
    /// <summary>The head of a response body, for exception messages.</summary>
    internal static string Snippet(string body) => body.Length <= 2000 ? body : body[..2000];
}

internal interface IRerankWire
{
    HttpRequestMessage CreateRequest(Uri endpoint, string query, IReadOnlyList<string> documents);

    IReadOnlyList<ScoredDocument> ReadResponse(string json, int documentCount);
}

/// <summary>Cohere's rerank shape, copied by Jina, SiliconFlow, vLLM, llama-server and
/// most OpenAI-compatible gateways that serve rerank at all.</summary>
internal sealed class CohereWire(RerankerHttpOptions options) : IRerankWire
{
    public HttpRequestMessage CreateRequest(Uri endpoint, string query, IReadOnlyList<string> documents)
    {
        var payload = new CohereRerankRequest
        {
            Model = options.Model,
            Query = query,
            Documents = [.. documents],

            // top_n is deliberately not sent: its meaning differs between backends
            // (and TEI has no such field at all), so truncation happens locally.
            ReturnDocuments = options.IncludeDocuments ? true : null,
        };

        return new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload, CohereRequestInfo),
        };
    }

    private static readonly JsonTypeInfo<CohereRerankRequest> CohereRequestInfo =
        RerankJsonContext.Default.CohereRerankRequest;

    public IReadOnlyList<ScoredDocument> ReadResponse(string json, int documentCount)
    {
        CohereRerankResponse? response;
        try
        {
            response = JsonSerializer.Deserialize(json, RerankJsonContext.Default.CohereRerankResponse);
        }
        catch (JsonException ex)
        {
            throw new RerankWireException("Rerank response was not valid JSON for the Cohere-compatible shape.", responseBody: WireText.Snippet(json), innerException: ex);
        }

        if (response is null)
        {
            throw new RerankWireException("Rerank response was empty.", responseBody: WireText.Snippet(json));
        }

        if (response.Error is { Length: > 0 } error)
        {
            throw new RerankWireException($"Rerank backend reported an error: {error}", responseBody: WireText.Snippet(json));
        }

        CohereResult[]? results = response.Results;
        if (results is null)
        {
            throw new RerankWireException("Rerank response had no results array.", responseBody: WireText.Snippet(json));
        }

        var scored = new ScoredDocument[results.Length];
        for (int i = 0; i < results.Length; i++)
        {
            CohereResult result = results[i];
            double score = result.RelevanceScore ?? result.Score
                ?? throw new RerankWireException(
                    $"Rerank result at position {i} carried neither relevance_score nor score.",
                    responseBody: WireText.Snippet(json));

            if (result.Index < 0 || result.Index >= documentCount)
            {
                throw new RerankWireException(
                    $"Rerank result index {result.Index} is outside the {documentCount} documents sent.",
                    responseBody: WireText.Snippet(json));
            }

            scored[i] = new ScoredDocument(result.Index, score);
        }

        return scored;
    }
}

/// <summary>
/// Hugging Face Text Embeddings Inference: the model is chosen when the server starts,
/// so the request carries no model field and the response is a bare array.
/// </summary>
internal sealed class TeiWire(RerankerHttpOptions options) : IRerankWire
{
    public HttpRequestMessage CreateRequest(Uri endpoint, string query, IReadOnlyList<string> documents)
    {
        var payload = new TeiRerankRequest
        {
            Query = query,
            Texts = [.. documents],

            // TEI before 1.9 starts with --auto-truncate=false and rejects the whole
            // batch when one passage exceeds the model's window.
            Truncate = true,

            // false squeezes a single-class cross-encoder's logit into 0..1, which is
            // what a relevance threshold expects.
            RawScores = options.RawScores,
        };

        return new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = JsonContent.Create(payload, TeiRequestInfo),
        };
    }

    public IReadOnlyList<ScoredDocument> ReadResponse(string json, int documentCount)
    {
        TeiRerankResult[]? results;
        try
        {
            results = JsonSerializer.Deserialize(json, RerankJsonContext.Default.TeiRerankResultArray);
        }
        catch (JsonException ex)
        {
            throw new RerankWireException("Rerank response was not valid JSON for the TEI shape (a bare array of {index, score}).", responseBody: WireText.Snippet(json), innerException: ex);
        }

        if (results is null)
        {
            throw new RerankWireException("Rerank response was empty.", responseBody: WireText.Snippet(json));
        }

        // TEI answers one entry per text. A different count means the mapping is no
        // longer trustworthy, and silently reordering is worse than failing.
        if (results.Length != documentCount)
        {
            throw new RerankWireException(
                $"TEI returned {results.Length} ranks for {documentCount} documents.",
                responseBody: WireText.Snippet(json));
        }

        var scored = new ScoredDocument[results.Length];
        for (int i = 0; i < results.Length; i++)
        {
            TeiRerankResult result = results[i];
            double score = result.Score
                ?? throw new RerankWireException(
                    $"TEI rank at position {i} carried no score.",
                    responseBody: WireText.Snippet(json));

            if (result.Index < 0 || result.Index >= documentCount)
            {
                throw new RerankWireException(
                    $"TEI rank index {result.Index} is outside the {documentCount} documents sent.",
                    responseBody: WireText.Snippet(json));
            }

            scored[i] = new ScoredDocument(result.Index, score);
        }

        return scored;
    }

    private static readonly JsonTypeInfo<TeiRerankRequest> TeiRequestInfo =
        RerankJsonContext.Default.TeiRerankRequest;
}