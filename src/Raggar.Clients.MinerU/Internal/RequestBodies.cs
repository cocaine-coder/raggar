using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Internal;

/// <summary>
/// The JSON body shared by the parse job, task and file parse endpoints.
/// </summary>
/// <remarks>
/// Not the same as <see cref="Models.ParseRequest"/>: the endpoints reject unknown properties, and
/// the request carries two fields that belong in the query string instead.
/// </remarks>
internal sealed class JobBody
{
    [JsonPropertyName("files")]
    public IReadOnlyList<Models.JobFileEntry> Files { get; set; } = [];

    [JsonPropertyName("tier")]
    public Models.Tier? Tier { get; set; }

    [JsonPropertyName("ocr_mode")]
    public Models.OcrMode OcrMode { get; set; }

    [JsonPropertyName("output_formats")]
    public IReadOnlyList<Models.OutputFormat> OutputFormats { get; set; } = [];

    [JsonPropertyName("callback")]
    public Models.CallbackConfig? Callback { get; set; }
}

/// <summary>The optional body of the complete upload endpoint.</summary>
internal sealed class CompleteUploadRequest
{
    [JsonPropertyName("sha256sum")]
    public string? Sha256Sum { get; set; }
}