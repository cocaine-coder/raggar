using Microsoft.Extensions.DataIngestion;
using ModelContextProtocol;
using ModelContextProtocol.Client;

namespace Raggar.DataIngestion.MarkItDown;

/// <summary>
/// Turns a document into an <see cref="IngestionDocument"/> by letting a MarkItDown MCP server
/// convert it to Markdown.
/// </summary>
/// <remarks>
/// <para>
/// MarkItDown and MinerU answer different questions. This reader covers breadth — DOCX, PPTX,
/// XLSX, HTML, EPUB, CSV — where MinerU only takes PDFs and images. It does not replace MinerU
/// for PDFs: MarkItDown extracts text without a layout model, so tables lose their grid,
/// formulas are lost, and figures are dropped, which is exactly what MinerU preserves.
/// Use <c>Raggar.DataIngestion.Routing</c> to send each file to the reader that suits it.
/// </para>
/// <para>
/// The official reader is wrapped rather than reimplemented, because it already owns the
/// Markdown-to-<see cref="IngestionDocument"/> mapping. What the wrapper adds is the part that
/// matters inside a job queue: a per-document timeout (the upstream reader has none, so one hung
/// conversion holds the job open forever) and a failure type that names the endpoint.
/// </para>
/// <para>
/// One thing the wrapper cannot fix, and callers should know: the upstream reader builds a fresh
/// MCP client — and therefore a fresh HTTP connection and handshake — for every document. That is
/// roughly a few tens of milliseconds per file against a local server; for bulk imports it is
/// worth measuring before tuning anything else.
/// </para>
/// </remarks>
public sealed class MarkItDownDocumentReader : IngestionDocumentReader
{
    private readonly MarkItDownMcpReader _reader;
    private readonly TimeSpan _timeout;
    private readonly Uri _serverUri;

    /// <summary>Creates the reader from validated options.</summary>
    /// <exception cref="InvalidOperationException">The options are incomplete or inconsistent.</exception>
    public MarkItDownDocumentReader(MarkItDownOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _serverUri = options.ServerUri!;
        _timeout = options.Timeout;
        _reader = new MarkItDownMcpReader(_serverUri, options.ClientOptions);
    }

    /// <summary>The MCP endpoint this reader converts through.</summary>
    public Uri ServerUri => _serverUri;

    /// <inheritdoc />
    public override Task<IngestionDocument> ReadAsync(
        FileInfo source,
        string identifier,
        string? mediaType = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (!source.Exists)
        {
            throw new FileNotFoundException("The specified file does not exist.", source.FullName);
        }

        return ExecuteAsync(token => _reader.ReadAsync(source, identifier, mediaType, token), identifier, cancellationToken);
    }

    /// <inheritdoc />
    public override Task<IngestionDocument> ReadAsync(
        Stream source,
        string identifier,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        return ExecuteAsync(token => _reader.ReadAsync(source, identifier, mediaType, token), identifier, cancellationToken);
    }

    private async Task<IngestionDocument> ExecuteAsync(
        Func<CancellationToken, Task<IngestionDocument>> read,
        string identifier,
        CancellationToken cancellationToken)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(_timeout);

        try
        {
            return await read(timeoutSource.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new MarkItDownException(
                $"MarkItDown did not finish '{identifier}' within {_timeout}. Raise MarkItDownOptions.Timeout, "
                + $"or check that the MCP server at {_serverUri} is responding.",
                _serverUri);
        }
        catch (Exception ex) when (ex is HttpRequestException or McpException or InvalidOperationException or NotSupportedException or IOException)
        {
            throw new MarkItDownException(
                $"MarkItDown could not convert '{identifier}' through {_serverUri}: {ex.Message}",
                _serverUri,
                ex);
        }
    }
}