using System.Text.Json.Serialization;

namespace Raggar.Clients.MinerU.Models;

/// <summary>
/// Request body of the create upload endpoint.
/// </summary>
public sealed class CreateUploadRequest
{
    /// <summary>
    /// Gets or sets the name of the file that will be uploaded.
    /// </summary>
    [JsonPropertyName("filename")]
    public string Filename { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the size of the file in bytes.
    /// </summary>
    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    /// <summary>
    /// Gets or sets the MIME type of the file.
    /// </summary>
    [JsonPropertyName("mime_type")]
    public string MimeType { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the purpose of the upload. Defaults to <c>parse</c>.
    /// </summary>
    [JsonPropertyName("purpose")]
    public UploadPurpose? Purpose { get; set; }

    /// <summary>
    /// Gets or sets the expected SHA-256 checksum of the file.
    /// </summary>
    [JsonPropertyName("sha256sum")]
    public string? Sha256Sum { get; set; }

    /// <summary>
    /// Gets or sets the lifetime of the upload.
    /// </summary>
    [JsonPropertyName("expires_after")]
    public ExpiresAfter? ExpiresAfter { get; set; }
}

/// <summary>
/// Lifetime of an upload session.
/// </summary>
public sealed class ExpiresAfter
{
    /// <summary>
    /// Gets or sets the anchor the lifetime is measured from. Only <c>created_at</c> is supported.
    /// </summary>
    [JsonPropertyName("anchor")]
    public string Anchor { get; set; } = "created_at";

    /// <summary>
    /// Gets or sets the lifetime in seconds. Between 3600 and 2592000.
    /// </summary>
    [JsonPropertyName("seconds")]
    public int Seconds { get; set; } = 3600;
}

/// <summary>
/// An upload session.
/// </summary>
public sealed class UploadResponse
{
    /// <summary>
    /// Gets the upload identifier.
    /// </summary>
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    /// <summary>
    /// Gets the object type, always <c>upload</c>.
    /// </summary>
    [JsonPropertyName("object")]
    public string Object { get; set; } = string.Empty;

    /// <summary>
    /// Gets the declared size of the upload in bytes.
    /// </summary>
    [JsonPropertyName("bytes")]
    public long Bytes { get; set; }

    /// <summary>
    /// Gets the creation timestamp.
    /// </summary>
    [JsonPropertyName("created_at")]
    public long CreatedAt { get; set; }

    /// <summary>
    /// Gets the expiry timestamp.
    /// </summary>
    [JsonPropertyName("expires_at")]
    public long ExpiresAt { get; set; }

    /// <summary>
    /// Gets the file name.
    /// </summary>
    [JsonPropertyName("filename")]
    public string Filename { get; set; } = string.Empty;

    /// <summary>
    /// Gets the purpose of the upload.
    /// </summary>
    [JsonPropertyName("purpose")]
    public FilePurpose Purpose { get; set; }

    /// <summary>
    /// Gets the MIME type of the file.
    /// </summary>
    [JsonPropertyName("mime_type")]
    public string MimeType { get; set; } = string.Empty;

    /// <summary>
    /// Gets the SHA-256 checksum of the uploaded content.
    /// </summary>
    [JsonPropertyName("sha256sum")]
    public string? Sha256Sum { get; set; }

    /// <summary>
    /// Gets the status of the upload.
    /// </summary>
    [JsonPropertyName("status")]
    public UploadStatus Status { get; set; }

    /// <summary>
    /// Gets the URL the content must be sent to.
    /// </summary>
    [JsonPropertyName("upload_url")]
    public string? UploadUrl { get; set; }

    /// <summary>
    /// Gets the HTTP method the content must be sent with.
    /// </summary>
    [JsonPropertyName("upload_method")]
    public string? UploadMethod { get; set; }

    /// <summary>
    /// Gets the headers that must accompany the upload request.
    /// </summary>
    [JsonPropertyName("upload_headers")]
    public Dictionary<string, string>? UploadHeaders { get; set; }

    /// <summary>
    /// Gets the resulting file once the upload is completed.
    /// </summary>
    [JsonPropertyName("file")]
    public FileObjectModel? File { get; set; }
}
