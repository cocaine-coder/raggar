using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// A file resource, either a source document or a parse output.
/// </summary>
public sealed class FileObjectModel
{
    /// <summary>
    /// Gets the file identifier.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets the object type, always <c>file</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the file size in bytes.
    /// </summary>
    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    /// <summary>
    /// Gets the creation timestamp.
    /// </summary>
    [JsonPropertyName("created_at")]
    public long CreatedAt { get; set; }

    /// <summary>
    /// Gets the expiry timestamp, when the file expires.
    /// </summary>
    [JsonPropertyName("expires_at")]
    public long? ExpiresAt { get; set; }

    /// <summary>
    /// Gets the original file name.
    /// </summary>
    [JsonPropertyName("filename")]
    public string Filename { get; set; } = string.Empty;

    /// <summary>
    /// Gets the purpose of the file.
    /// </summary>
    [JsonPropertyName("purpose")]
    public FilePurpose Purpose { get; set; }

    /// <summary>
    /// Gets the SHA-256 checksum of the file.
    /// </summary>
    [JsonPropertyName("sha256sum")]
    public string? Sha256Sum { get; set; }
}

/// <summary>
/// A page of files.
/// </summary>
public sealed class FileListResponse
{
    /// <summary>
    /// Gets the object type, always <c>list</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the files in this page.
    /// </summary>
    [JsonPropertyName("data")]
    public List<FileObjectModel> Data { get; set; } = [];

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
/// Result of deleting a file.
/// </summary>
public sealed class FileDeletionResponse
{
    /// <summary>
    /// Gets the identifier of the deleted file.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets the object type, always <c>file</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets a value indicating whether the file was deleted.
    /// </summary>
    [JsonPropertyName("deleted")]
    public bool Deleted { get; set; }
}
