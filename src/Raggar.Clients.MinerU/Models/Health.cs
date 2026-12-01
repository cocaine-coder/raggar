using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Server readiness information.
/// </summary>
public sealed class HealthResponse
{
    /// <summary>
    /// Gets the service status, normally <c>ok</c>.
    /// </summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Gets the server version.
    /// </summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = string.Empty;

    /// <summary>
    /// Gets the features advertised by the server.
    /// </summary>
    [JsonPropertyName("features")]
    public HealthFeatures? Features { get; set; }
}

/// <summary>
/// Capabilities advertised by the server.
/// </summary>
public sealed class HealthFeatures
{
    /// <summary>
    /// Gets a value indicating whether webhook callbacks are supported.
    /// </summary>
    [JsonPropertyName("webhook")]
    public bool Webhook { get; set; }

    /// <summary>
    /// Gets the output formats the server can produce.
    /// </summary>
    [JsonPropertyName("output_formats")]
    public List<OutputFormat> OutputFormats { get; set; } = [];

    /// <summary>
    /// Gets the source kinds the server accepts.
    /// </summary>
    [JsonPropertyName("sources")]
    public List<string> Sources { get; set; } = [];
}
