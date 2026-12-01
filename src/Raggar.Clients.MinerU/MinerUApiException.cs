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

    private static string BuildMessage(HttpStatusCode statusCode, ErrorDetail? error)
    {
        var message = error?.Message;

        if (string.IsNullOrWhiteSpace(message))
        {
            message = error?.Type;
        }

        if (string.IsNullOrWhiteSpace(message))
        {
            message = "The MinerU API request failed.";
        }

        return $"The MinerU API request failed with status code {(int)statusCode}: {message}";
    }

    /// <summary>
    /// Builds the message of the exception, falling back to the raw body when the
    /// server did not return a structured error.
    /// </summary>
    /// <param name="statusCode">The HTTP status code returned by the API.</param>
    /// <param name="error">The parsed error detail, when the API returned one.</param>
    /// <param name="responseBody">The raw response body.</param>
    /// <returns>The message of the exception.</returns>
    private static string BuildMessage(HttpStatusCode statusCode, ErrorDetail? error, string? responseBody)
    {
        var message = BuildMessage(statusCode, error);

        if (error is null && !string.IsNullOrWhiteSpace(responseBody))
        {
            var body = responseBody.Length > 512 ? responseBody[..512] + "..." : responseBody;

            message = $"{message} ({body})";
        }

        return message;
    }
}
