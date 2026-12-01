using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Webhook invoked when a parse job finishes.
/// </summary>
public sealed class CallbackConfig
{
    /// <summary>
    /// Gets or sets the URL the callback is sent to.
    /// </summary>
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the shared secret used to sign the callback.
    /// </summary>
    [JsonPropertyName("secret")]
    public string? Secret { get; set; }
}

/// <summary>
/// Options shared by the parse, task and file parse endpoints.
/// </summary>
public sealed class ParseRequest
{
    /// <summary>
    /// Gets or sets the documents to parse. Used by the JSON request body variants.
    /// </summary>
    public IReadOnlyList<JobFileEntry>? Files { get; set; }

    /// <summary>
    /// Gets or sets the tier used for parsing.
    /// </summary>
    public Tier? Tier { get; set; }

    /// <summary>
    /// Gets or sets the OCR mode used for parsing.
    /// </summary>
    public OcrMode OcrMode { get; set; } = OcrMode.Auto;

    /// <summary>
    /// Gets or sets the requested output formats.
    /// </summary>
    public IReadOnlyList<OutputFormat> OutputFormats { get; set; } = [OutputFormat.Markdown];

    /// <summary>
    /// Gets or sets the PDF page selection applied to every uploaded file.
    /// Used by the multipart and raw body variants.
    /// </summary>
    public string? PageRange { get; set; }

    /// <summary>
    /// Gets or sets the file name reported for the uploaded document.
    /// Only supported by the raw body variants, the server rejects it for multipart uploads.
    /// </summary>
    public string? Filename { get; set; }

    /// <summary>
    /// Gets or sets the expected SHA-256 checksum of the uploaded document.
    /// Only supported by the raw body variants, the server rejects it for multipart uploads.
    /// </summary>
    public string? Sha256Sum { get; set; }

    /// <summary>
    /// Gets or sets the callback invoked when the parse finishes.
    /// </summary>
    public CallbackConfig? Callback { get; set; }
}

/// <summary>
/// A document uploaded together with a parse request.
/// </summary>
public sealed class ParseFileUpload
{
    /// <summary>
    /// Initializes a new instance of the <see cref="ParseFileUpload"/> class.
    /// </summary>
    /// <param name="fileName">The name of the document.</param>
    /// <param name="content">The content of the document.</param>
    /// <param name="contentType">The MIME type of the document.</param>
    public ParseFileUpload(string fileName, byte[] content, string? contentType = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);

        FileName = fileName;
        Content = content;
        ContentType = contentType;
    }

    /// <summary>
    /// Gets the name of the document.
    /// </summary>
    public string FileName { get; }

    /// <summary>
    /// Gets the content of the document.
    /// </summary>
    public byte[] Content { get; }

    /// <summary>
    /// Gets the MIME type of the document.
    /// </summary>
    public string? ContentType { get; }
}

/// <summary>
/// The outcome of a parse request. The server either returns the finished result
/// or, when the document is still being processed, the status of the task.
/// </summary>
public sealed class MinerUParseResult
{
    /// <summary>
    /// Gets the finished result, when the parse completed.
    /// </summary>
    public TaskResultResponse? Response { get; init; }

    /// <summary>
    /// Gets the task status, when the parse has not completed yet.
    /// </summary>
    public TaskStatusResponse? Status { get; init; }

    /// <summary>
    /// Gets the ZIP archive, when the result was requested in ZIP format.
    /// </summary>
    public byte[]? ZipContent { get; init; }

    /// <summary>
    /// Gets a value indicating whether the parse produced a final result.
    /// </summary>
    public bool IsCompleted => Response is not null || ZipContent is not null;

    /// <summary>
    /// Gets a value indicating whether the result was returned as a ZIP archive.
    /// </summary>
    public bool IsZip => ZipContent is not null;
}
