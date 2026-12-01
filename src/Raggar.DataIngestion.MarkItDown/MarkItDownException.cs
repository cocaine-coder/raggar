namespace Raggar.DataIngestion.MarkItDown;

/// <summary>
/// MarkItDown could not convert a document.
/// </summary>
/// <remarks>
/// The upstream reader reports failures as whatever the MCP transport raised, which is unhelpful
/// on its own: an ingestion job sees "an error occurred" with no hint about which of the two
/// moving parts (the MCP server or the file) was at fault. This type always names the endpoint
/// and keeps the original exception for logs.
/// </remarks>
public sealed class MarkItDownException : Exception
{
    /// <summary>Creates the exception.</summary>
    public MarkItDownException(string message, Uri? serverUri, Exception? innerException = null)
        : base(message, innerException) => ServerUri = serverUri;

    /// <summary>The MCP endpoint that was being used when the conversion failed.</summary>
    public Uri? ServerUri { get; }
}