using System.Text.Json;
using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Error payload returned by the API.
/// </summary>
public sealed class ErrorResponse
{
    /// <summary>
    /// Gets the error detail.
    /// </summary>
    [JsonPropertyName("error")]
    public ErrorDetail Error { get; set; } = new();
}

/// <summary>
/// Describes a single error.
/// </summary>
public sealed class ErrorDetail
{
    /// <summary>
    /// Gets the error category, for example <c>invalid_request_error</c>.
    /// </summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Gets the optional machine readable error code.
    /// </summary>
    [JsonPropertyName("code")]
    public string? Code { get; set; }

    /// <summary>
    /// Gets the human readable error message.
    /// </summary>
    [JsonPropertyName("message")]
    public string Message { get; set; } = string.Empty;

    /// <summary>
    /// Gets the request parameter the error refers to.
    /// </summary>
    [JsonPropertyName("param")]
    public string? Param { get; set; }
}

/// <summary>
/// Validation error payload returned with HTTP 422.
/// </summary>
public sealed class HttpValidationError
{
    /// <summary>
    /// Gets the individual validation failures.
    /// </summary>
    [JsonPropertyName("detail")]
    public List<ValidationError> Detail { get; set; } = [];
}

/// <summary>
/// A single request validation failure.
/// </summary>
public sealed class ValidationError
{
    /// <summary>
    /// Gets the location of the invalid value inside the request.
    /// </summary>
    [JsonPropertyName("loc")]
    public List<JsonElement> Loc { get; set; } = [];

    /// <summary>
    /// Gets the failure message.
    /// </summary>
    [JsonPropertyName("msg")]
    public string Msg { get; set; } = string.Empty;

    /// <summary>
    /// Gets the failure type.
    /// </summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = string.Empty;

    /// <summary>
    /// Gets the rejected input value, when echoed back by the server.
    /// </summary>
    [JsonPropertyName("input")]
    public JsonElement? Input { get; set; }

    /// <summary>
    /// Gets additional context about the failure.
    /// </summary>
    [JsonPropertyName("ctx")]
    public Dictionary<string, JsonElement>? Ctx { get; set; }
}
