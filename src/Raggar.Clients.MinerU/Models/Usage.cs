using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Quota and consumption information of the caller.
/// </summary>
public sealed class UsageResponse
{
    /// <summary>
    /// Gets the object type, always <c>usage</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the access level of the caller.
    /// </summary>
    [JsonPropertyName("access_level")]
    public AccessLevel AccessLevel { get; set; }

    /// <summary>
    /// Gets the billing period the consumption refers to.
    /// </summary>
    [JsonPropertyName("billing_period")]
    public UsageBillingPeriod BillingPeriod { get; set; } = new();

    /// <summary>
    /// Gets the consumption of the current billing period.
    /// </summary>
    [JsonPropertyName("current")]
    public UsageCurrent Current { get; set; } = new();

    /// <summary>
    /// Gets the limits applied to the caller.
    /// </summary>
    [JsonPropertyName("limits")]
    public UsageLimits Limits { get; set; } = new();
}

/// <summary>
/// The billing period the consumption refers to.
/// </summary>
public sealed class UsageBillingPeriod
{
    /// <summary>
    /// Gets the start of the billing period.
    /// </summary>
    [JsonPropertyName("start")]
    public string Start { get; set; } = string.Empty;

    /// <summary>
    /// Gets the end of the billing period.
    /// </summary>
    [JsonPropertyName("end")]
    public string? End { get; set; }
}

/// <summary>
/// The consumption of the current billing period.
/// </summary>
public sealed class UsageCurrent
{
    /// <summary>
    /// Gets the number of processed pages.
    /// </summary>
    [JsonPropertyName("pages_processed")]
    public long PagesProcessed { get; set; }

    /// <summary>
    /// Gets the number of processed files.
    /// </summary>
    [JsonPropertyName("files_processed")]
    public long FilesProcessed { get; set; }

    /// <summary>
    /// Gets the number of created jobs.
    /// </summary>
    [JsonPropertyName("jobs_created")]
    public long JobsCreated { get; set; }
}

/// <summary>
/// The limits applied to the caller.
/// </summary>
public sealed class UsageLimits
{
    /// <summary>
    /// Gets the maximum number of pages per file.
    /// </summary>
    [JsonPropertyName("max_pages_per_file")]
    public long MaxPagesPerFile { get; set; }

    /// <summary>
    /// Gets the maximum file size in bytes.
    /// </summary>
    [JsonPropertyName("max_file_size_bytes")]
    public long MaxFileSizeBytes { get; set; }

    /// <summary>
    /// Gets the maximum number of files per job.
    /// </summary>
    [JsonPropertyName("max_files_per_job")]
    public long MaxFilesPerJob { get; set; }

    /// <summary>
    /// Gets the maximum number of concurrent jobs.
    /// </summary>
    [JsonPropertyName("max_concurrent_jobs")]
    public long MaxConcurrentJobs { get; set; }

    /// <summary>
    /// Gets the number of days files are retained.
    /// </summary>
    [JsonPropertyName("max_file_retention_days")]
    public long? MaxFileRetentionDays { get; set; }
}
