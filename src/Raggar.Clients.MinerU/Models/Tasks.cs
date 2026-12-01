using System.Text.Json;
using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// The result of parsing a single file, including the extracted content.
/// </summary>
public sealed class TaskFileContent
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

    /// <summary>
    /// Gets the extracted content, when the server inlines it in the response.
    /// </summary>
    [JsonPropertyName("content")]
    public JsonElement? Content { get; set; }
}

/// <summary>
/// The status of an asynchronous task.
/// </summary>
public sealed class TaskStatusResponse
{
    /// <summary>
    /// Gets the task identifier.
    /// </summary>
    [JsonPropertyName("task_id")]
    public string TaskId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the status of the task.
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
    /// Gets the tier the task was submitted with.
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
    /// Gets the links related to the task.
    /// </summary>
    [JsonPropertyName("links")]
    public JobLinks Links { get; set; } = new();

    /// <summary>
    /// Gets the URL used to poll the task status.
    /// </summary>
    [JsonPropertyName("status_url")]
    public string StatusUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets the URL used to fetch the task result.
    /// </summary>
    [JsonPropertyName("result_url")]
    public string ResultUrl { get; set; } = string.Empty;
}

/// <summary>
/// The result of an asynchronous task.
/// </summary>
public sealed class TaskResultResponse
{
    /// <summary>
    /// Gets the task identifier.
    /// </summary>
    [JsonPropertyName("task_id")]
    public string TaskId { get; set; } = string.Empty;

    /// <summary>
    /// Gets the status of the task.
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
    /// Gets the tier the task was submitted with.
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
    public List<TaskFileContent> Files { get; set; } = [];

    /// <summary>
    /// Gets the links related to the task.
    /// </summary>
    [JsonPropertyName("links")]
    public JobLinks Links { get; set; } = new();

    /// <summary>
    /// Gets the URL used to poll the task status.
    /// </summary>
    [JsonPropertyName("status_url")]
    public string StatusUrl { get; set; } = string.Empty;

    /// <summary>
    /// Gets the URL used to fetch the task result.
    /// </summary>
    [JsonPropertyName("result_url")]
    public string ResultUrl { get; set; } = string.Empty;
}
