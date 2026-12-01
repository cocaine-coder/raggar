using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Base type of the document sources accepted by a parse request.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(FileIdSource), "file_id")]
[JsonDerivedType(typeof(UrlSource), "url")]
[JsonDerivedType(typeof(InlineSource), "inline")]
[JsonDerivedType(typeof(LocalSource), "local")]
public abstract class ParseSource
{
}

/// <summary>
/// A document that was already uploaded to the server.
/// </summary>
public sealed class FileIdSource : ParseSource
{
    /// <summary>
    /// Gets or sets the identifier of the uploaded file.
    /// </summary>
    [JsonPropertyName("file_id")]
    public string FileId { get; set; } = string.Empty;
}

/// <summary>
/// A document the server downloads from a URL.
/// </summary>
public sealed class UrlSource : ParseSource
{
    /// <summary>
    /// Gets or sets the URL the document is downloaded from.
    /// </summary>
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;
}

/// <summary>
/// A document sent inline with the request.
/// </summary>
public sealed class InlineSource : ParseSource
{
    /// <summary>
    /// Gets or sets the name of the document.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the content of the document, Base64 encoded.
    /// </summary>
    [JsonPropertyName("data")]
    public string Data { get; set; } = string.Empty;
}

/// <summary>
/// A document stored on the server filesystem.
/// </summary>
public sealed class LocalSource : ParseSource
{
    /// <summary>
    /// Gets or sets the path of the document on the server.
    /// </summary>
    [JsonPropertyName("path")]
    public string Path { get; set; } = string.Empty;
}

/// <summary>
/// A document to parse, together with the pages to select from it.
/// </summary>
public sealed class JobFileEntry
{
    /// <summary>
    /// Gets or sets the source of the document.
    /// </summary>
    [JsonPropertyName("source")]
    public ParseSource Source { get; set; } = null!;

    /// <summary>
    /// Gets or sets the PDF page selection, for example <c>1-5,8,r3-r1</c> or <c>all</c>.
    /// </summary>
    [JsonPropertyName("page_range")]
    public string? PageRange { get; set; }
}

/// <summary>
/// Links related to a parse job.
/// </summary>
public sealed class JobLinks
{
    /// <summary>
    /// Gets the URL of the job resource.
    /// </summary>
    [JsonPropertyName("self")]
    public string Self { get; set; } = string.Empty;

    /// <summary>
    /// Gets the URL used to cancel the job.
    /// </summary>
    [JsonPropertyName("cancel")]
    public string Cancel { get; set; } = string.Empty;
}

/// <summary>
/// Progress counters of a parse job.
/// </summary>
public sealed class JobProgress
{
    /// <summary>
    /// Gets the number of files parsed successfully.
    /// </summary>
    [JsonPropertyName("completed")]
    public int Completed { get; set; }

    /// <summary>
    /// Gets the number of files that failed.
    /// </summary>
    [JsonPropertyName("failed")]
    public int Failed { get; set; }

    /// <summary>
    /// Gets the total number of files.
    /// </summary>
    [JsonPropertyName("total")]
    public int Total { get; set; }
}

/// <summary>
/// Metadata about how a file was parsed.
/// </summary>
public sealed class FileParseInfo
{
    /// <summary>
    /// Gets the model used to parse the file.
    /// </summary>
    [JsonPropertyName("model_used")]
    public string? ModelUsed { get; set; }

    /// <summary>
    /// Gets the parsing duration in milliseconds.
    /// </summary>
    [JsonPropertyName("duration_ms")]
    public long? DurationMs { get; set; }

    /// <summary>
    /// Gets the version of the parser that produced the result.
    /// </summary>
    [JsonPropertyName("parser_version")]
    public string? ParserVersion { get; set; }
}

/// <summary>
/// A reference to a stored output artifact.
/// </summary>
public sealed class OutputFileRef
{
    /// <summary>
    /// Gets the identifier of the stored file.
    /// </summary>
    [JsonPropertyName("file_id")]
    public string FileId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the size of the artifact in bytes.
    /// </summary>
    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }
}

/// <summary>
/// The output artifacts produced for a file.
/// </summary>
public sealed class OutputFiles
{
    /// <summary>
    /// Gets the Markdown output.
    /// </summary>
    [JsonPropertyName("markdown")]
    public OutputFileRef? Markdown { get; set; }

    /// <summary>
    /// Gets the middle JSON output.
    /// </summary>
    [JsonPropertyName("middle_json")]
    public OutputFileRef? MiddleJson { get; set; }

    /// <summary>
    /// Gets the structured content output.
    /// </summary>
    [JsonPropertyName("structured_content")]
    public OutputFileRef? StructuredContent { get; set; }

    /// <summary>
    /// Gets the HTML output.
    /// </summary>
    [JsonPropertyName("html")]
    public OutputFileRef? Html { get; set; }

    /// <summary>
    /// Gets the LaTeX output.
    /// </summary>
    [JsonPropertyName("latex")]
    public OutputFileRef? Latex { get; set; }

    /// <summary>
    /// Gets the DOCX output.
    /// </summary>
    [JsonPropertyName("docx")]
    public OutputFileRef? Docx { get; set; }

    /// <summary>
    /// Gets the ZIP output.
    /// </summary>
    [JsonPropertyName("zip")]
    public OutputFileRef? Zip { get; set; }
}

/// <summary>
/// The result of parsing a single file.
/// </summary>
public sealed class JobFileResult
{
    /// <summary>
    /// Gets the identifier of the source file.
    /// </summary>
    [JsonPropertyName("file_id")]
    public string? FileId { get; set; }

    /// <summary>
    /// Gets the name of the file.
    /// </summary>
    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Gets the page selection that was parsed.
    /// </summary>
    [JsonPropertyName("page_range")]
    public string PageRange { get; set; } = string.Empty;

    /// <summary>
    /// Gets the status of this file.
    /// </summary>
    [JsonPropertyName("status")]
    public FileParseStatus Status { get; set; }

    /// <summary>
    /// Gets the parsing metadata.
    /// </summary>
    [JsonPropertyName("parse")]
    public FileParseInfo? Parse { get; set; }

    /// <summary>
    /// Gets the output artifacts.
    /// </summary>
    [JsonPropertyName("output_files")]
    public OutputFiles? OutputFiles { get; set; }

    /// <summary>
    /// Gets the error that made this file fail.
    /// </summary>
    [JsonPropertyName("error")]
    public ErrorDetail? Error { get; set; }
}

/// <summary>
/// A parse job.
/// </summary>
public sealed class JobAsyncResponse
{
    /// <summary>
    /// Gets the job identifier.
    /// </summary>
    [JsonPropertyName("job_id")]
    public string JobId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the status of the job.
    /// </summary>
    [JsonPropertyName("status")]
    public JobStatus Status { get; set; }

    /// <summary>
    /// Gets the creation timestamp.
    /// </summary>
    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = string.Empty;

    /// <summary>
    /// Gets the start timestamp.
    /// </summary>
    [JsonPropertyName("started_at")]
    public string? StartedAt { get; set; }

    /// <summary>
    /// Gets the completion timestamp.
    /// </summary>
    [JsonPropertyName("finished_at")]
    public string? FinishedAt { get; set; }

    /// <summary>
    /// Gets the tier the job was submitted with.
    /// </summary>
    [JsonPropertyName("tier")]
    public Tier Tier { get; set; }

    /// <summary>
    /// Gets the requested output formats.
    /// </summary>
    [JsonPropertyName("output_formats")]
    public List<OutputFormat> OutputFormats { get; set; } = [];

    /// <summary>
    /// Gets the access level of the caller.
    /// </summary>
    [JsonPropertyName("access_level")]
    public AccessLevel AccessLevel { get; set; }

    /// <summary>
    /// Gets the progress counters.
    /// </summary>
    [JsonPropertyName("progress")]
    public JobProgress? Progress { get; set; }

    /// <summary>
    /// Gets the per file results.
    /// </summary>
    [JsonPropertyName("files")]
    public List<JobFileResult> Files { get; set; } = [];

    /// <summary>
    /// Gets the links related to the job.
    /// </summary>
    [JsonPropertyName("links")]
    public JobLinks Links { get; set; } = new();
}

/// <summary>
/// A summary of a parse job.
/// </summary>
public sealed class JobListItem
{
    /// <summary>
    /// Gets the job identifier.
    /// </summary>
    [JsonPropertyName("job_id")]
    public string JobId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the status of the job.
    /// </summary>
    [JsonPropertyName("status")]
    public JobStatus Status { get; set; }

    /// <summary>
    /// Gets the creation timestamp.
    /// </summary>
    [JsonPropertyName("created_at")]
    public string CreatedAt { get; set; } = string.Empty;

    /// <summary>
    /// Gets the number of files in the job.
    /// </summary>
    [JsonPropertyName("file_count")]
    public int FileCount { get; set; }
}

/// <summary>
/// A page of parse jobs.
/// </summary>
public sealed class JobListResponse
{
    /// <summary>
    /// Gets the object type, always <c>list</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the jobs in this page.
    /// </summary>
    [JsonPropertyName("data")]
    public List<JobListItem> Data { get; set; } = [];

    /// <summary>
    /// Gets the identifier of the first item in this page.
    /// </summary>
    [JsonPropertyName("first_id")]
    public string? FirstId { get; set; }

    /// <summary>
    /// Gets the identifier of the last item in this page, usable as the next cursor.
    /// </summary>
    [JsonPropertyName("last_id")]
    public string? LastId { get; set; }

    /// <summary>
    /// Gets a value indicating whether more pages are available.
    /// </summary>
    [JsonPropertyName("has_more")]
    public bool HasMore { get; set; }
}

/// <summary>
/// Result of canceling a parse job.
/// </summary>
public sealed class JobCancelResponse
{
    /// <summary>
    /// Gets the job identifier.
    /// </summary>
    [JsonPropertyName("job_id")]
    public string JobId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the status of the job, always <c>canceled</c>.
    /// </summary>
    [JsonPropertyName("status")]
    public string Status { get; set; } = string.Empty;

    /// <summary>
    /// Gets the cancellation timestamp.
    /// </summary>
    [JsonPropertyName("canceled_at")]
    public string CanceledAt { get; set; } = string.Empty;
}
