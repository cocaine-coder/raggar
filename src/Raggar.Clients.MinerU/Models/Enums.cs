using System.Text.Json.Serialization;
using Raggar.Clients.MinerU.Internal;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Parser tier, selecting the quality/speed trade-off.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<Tier>))]
public enum Tier
{
    /// <summary>Fastest tier.</summary>
    Flash,

    /// <summary>Basic tier.</summary>
    Basic,

    /// <summary>Standard tier.</summary>
    Standard,

    /// <summary>Highest quality tier.</summary>
    Advanced,
}

/// <summary>
/// OCR mode applied while parsing.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<OcrMode>))]
public enum OcrMode
{
    /// <summary>Auto-detect between native text and OCR.</summary>
    Auto,

    /// <summary>Use native text only.</summary>
    Txt,

    /// <summary>Force OCR.</summary>
    Ocr,
}

/// <summary>
/// Output artifact produced for each parsed file.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<OutputFormat>))]
public enum OutputFormat
{
    /// <summary>Markdown text.</summary>
    Markdown,

    /// <summary>Middle JSON structure.</summary>
    MiddleJson,

    /// <summary>Structured content.</summary>
    StructuredContent,

    /// <summary>HTML output.</summary>
    Html,

    /// <summary>LaTeX output.</summary>
    Latex,

    /// <summary>DOCX output.</summary>
    Docx,

    /// <summary>ZIP archive of all outputs.</summary>
    Zip,
}

/// <summary>
/// Status of a parse job.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<JobStatus>))]
public enum JobStatus
{
    /// <summary>Waiting to start.</summary>
    Queued,

    /// <summary>Currently parsing.</summary>
    Running,

    /// <summary>All files parsed successfully.</summary>
    Completed,

    /// <summary>Some files parsed successfully, others failed.</summary>
    Partial,

    /// <summary>Parsing failed.</summary>
    Failed,

    /// <summary>Job was canceled.</summary>
    Canceled,
}

/// <summary>
/// Status of a single file inside a parse job.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<FileParseStatus>))]
public enum FileParseStatus
{
    /// <summary>Waiting to start.</summary>
    Queued,

    /// <summary>Currently parsing.</summary>
    Running,

    /// <summary>Parsing succeeded.</summary>
    Completed,

    /// <summary>Parsing failed.</summary>
    Failed,
}

/// <summary>
/// Status of an upload.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<UploadStatus>))]
public enum UploadStatus
{
    /// <summary>Created but content not uploaded yet.</summary>
    Pending,

    /// <summary>Content uploaded and completed.</summary>
    Completed,

    /// <summary>Upload was canceled.</summary>
    Cancelled,

    /// <summary>Upload expired before completion.</summary>
    Expired,
}

/// <summary>
/// Access level of the authenticated caller.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<AccessLevel>))]
public enum AccessLevel
{
    /// <summary>Unauthenticated access.</summary>
    Anonymous,

    /// <summary>Authenticated access.</summary>
    Registered,
}

/// <summary>
/// Purpose of a stored file.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<FilePurpose>))]
public enum FilePurpose
{
    /// <summary>Source document uploaded for parsing.</summary>
    Parse,

    /// <summary>Output artifact produced by a parse job.</summary>
    ParseOutput,

    /// <summary>Input image uploaded for parsing.</summary>
    InputImage,
}

/// <summary>
/// Purpose of an upload session.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<UploadPurpose>))]
public enum UploadPurpose
{
    /// <summary>Document uploaded for parsing.</summary>
    Parse,

    /// <summary>Image uploaded for parsing.</summary>
    InputImage,
}

/// <summary>
/// Sort direction of a list endpoint.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<SortOrder>))]
public enum SortOrder
{
    /// <summary>Oldest first.</summary>
    Asc,

    /// <summary>Newest first.</summary>
    Desc,
}

/// <summary>
/// Format of a parse result.
/// </summary>
[JsonConverter(typeof(SnakeCaseEnumConverter<ResponseFormat>))]
public enum ResponseFormat
{
    /// <summary>JSON payload describing the parse result.</summary>
    Json,

    /// <summary>ZIP archive containing the parse outputs.</summary>
    Zip,
}
