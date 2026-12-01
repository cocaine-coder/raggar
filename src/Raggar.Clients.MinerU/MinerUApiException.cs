using System.Net;
using Raggar.Clients.MinerU.Models;

namespace Raggar.Clients.MinerU;

/// <summary>
/// The exception thrown when the MinerU API returns an error response.
/// </summary>
public sealed class MinerUApiException : HttpRequestException
{
    /// <summary>
    /// Initializes a new instance of the <see cref="MinerUApiException"/> class.
    /// </summary>
    /// <param name="statusCode">The HTTP status code returned by the API.</param>
    /// <param name="error">The parsed error detail, when the API returned one.</param>
    /// <param name="responseBody">The raw response body.</param>
    public MinerUApiException(HttpStatusCode statusCode, ErrorDetail? error, string? responseBody)
        : base(BuildMessage(statusCode, error, responseBody), inner: null, statusCode)
    {
        Error = error;
        ResponseBody = responseBody;
    }

    /// <summary>
    /// Gets the error detail returned by the API, when the response contained one.
    /// </summary>
    public ErrorDetail? Error { get; }

    /// <summary>
    /// Gets the raw response body.
    /// </summary>
    public string? ResponseBody { get; }

    private static string BuildMessage(HttpStatusCode statusCode, ErrorDetail? error, string? responseBody)
    {
        var message = error?.Message;

        if (string.IsNullOrWhiteSpace(message))
        {
            message = error?.Type;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            // Fall back to the body: a server that fails outside its documented error shape still
            // usually says why, and swallowing that costs an hour of guessing.
            message = Snippet(responseBody);
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            message = "The MinerU API request failed.";
        }

        return $"The MinerU API request failed with status code {(int)statusCode}: {message}";
    }

    private static string? Snippet(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        string flat = body.ReplaceLineEndings(" ").Trim();
        return flat.Length <= 240 ? flat : flat[..240] + "…";
    }
}

