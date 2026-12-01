using Microsoft.Extensions.DataIngestion;
using ModelContextProtocol.Client;

namespace Raggar.DataIngestion.MarkItDown;

/// <summary>How <see cref="MarkItDownDocumentReader"/> reaches its MarkItDown MCP server.</summary>
public sealed class MarkItDownOptions
{
    /// <summary>
    /// The MarkItDown MCP endpoint, for example <c>http://localhost:3001/mcp</c>.
    /// </summary>
    /// <remarks>
    /// There is no default on purpose: pointing at the wrong port would otherwise fail one
    /// document at a time, deep inside an ingestion job, instead of at startup.
    /// Start the server with <c>uvx markitdown-mcp --http --port 3001</c>.
    /// </remarks>
    public Uri? ServerUri { get; set; }

    /// <summary>
    /// Per-document budget. Defaults to two minutes.
    /// </summary>
    /// <remarks>
    /// The upstream reader has no timeout of its own, so a conversion that hangs would hang the
    /// ingestion job with it. This is the only thing standing between the two.
    /// </remarks>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Forwarded to the official <see cref="MarkItDownMcpReader"/>, for client name/version or
    /// protocol tuning.
    /// </summary>
    public McpClientOptions? ClientOptions { get; set; }

    internal void Validate()
    {
        if (ServerUri is null)
        {
            throw new InvalidOperationException(
                "MarkItDown ServerUri is not configured. Start the server (uvx markitdown-mcp --http --port 3001) "
                + "and set MarkItDownOptions.ServerUri, for example http://localhost:3001/mcp.");
        }

        if (!ServerUri.IsAbsoluteUri || (ServerUri.Scheme != Uri.UriSchemeHttp && ServerUri.Scheme != Uri.UriSchemeHttps))
        {
            throw new InvalidOperationException(
                $"MarkItDown ServerUri must be an absolute http(s) URI, but was '{ServerUri}'.");
        }

        if (Timeout <= TimeSpan.Zero)
        {
            throw new InvalidOperationException(
                $"MarkItDown Timeout must be positive, but was {Timeout}.");
        }
    }
}