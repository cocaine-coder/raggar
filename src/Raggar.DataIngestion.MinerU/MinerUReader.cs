using System.Text;
using Microsoft.Extensions.DataIngestion;
using Raggar.Clients.MinerU;
using Raggar.Clients.MinerU.Models;

namespace Raggar.DataIngestion.MinerU;

/// <summary>How <see cref="MinerUReader"/> asks MinerU to parse a document.</summary>
public sealed class MinerUReaderOptions
{
    /// <summary>Quality/speed trade-off. Defaults to <see cref="Tier.Standard"/>, which the
    /// server must advertise under <c>/v1/tiers</c>.</summary>
    public Tier Tier { get; set; } = Tier.Standard;

    /// <summary>OCR mode. Defaults to <see cref="OcrMode.Auto"/>: native text when the PDF has
    /// it, OCR when it does not.</summary>
    public OcrMode OcrMode { get; set; } = OcrMode.Auto;

    /// <summary>PDF page selection, for example <c>1-5,8,r3-r1</c> or <c>all</c>.</summary>
    public string? PageRange { get; set; }

    /// <summary>How long to wait for the parse before giving up, in seconds. The server's own
    /// default applies when unset.</summary>
    public int? WaitTimeoutSeconds { get; set; }

    /// <summary>File name sent to MinerU. Defaults to the identifier's file name, with an
    /// extension inferred from the media type when it has none.</summary>
    public string? FileName { get; set; }

    /// <summary>
    /// Largest inline (base64) payload the server accepts before the reader switches to a
    /// multipart upload. Defaults to 1 MiB, which is the server's own <c>max_inline_bytes</c>;
    /// real PDFs are almost always bigger, so the multipart path is the normal one.
    /// </summary>
    public int MaxInlineBytes { get; set; } = 1024 * 1024;
}

/// <summary>
/// Turns a document into an <see cref="IngestionDocument"/> by letting MinerU parse it.
/// </summary>
/// <remarks>
/// <para>
/// This is the reader an <see cref="IngestionPipeline{T}"/> wants: give it the PDF (or DOCX, or
/// image), and it submits the document to MinerU, waits for the archive, and delegates the
/// mapping to <see cref="MinerUContentListReader"/>. That class stays usable on its own for
/// output that was produced earlier — offline batches, re-processing without paying for the parse
/// again, or artefacts another tool produced.
/// </para>
/// <para>
/// The <see cref="IMinerUClient"/> is borrowed, not owned: register it once (it is a thin
/// <see cref="HttpClient"/> wrapper) and share it.
/// </para>
/// </remarks>
public sealed class MinerUReader : IngestionDocumentReader
{
    private readonly IMinerUClient _client;
    private readonly MinerUReaderOptions _options;
    private readonly MinerUContentListReader _mapper = new();

    /// <summary>Creates the reader.</summary>
    /// <param name="client">Borrowed MinerU client.</param>
    /// <param name="options">Parse settings; defaults are used when omitted.</param>
    public MinerUReader(IMinerUClient client, MinerUReaderOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(client);

        _client = client;
        _options = options ?? new MinerUReaderOptions();
    }

    /// <inheritdoc />
    public override async Task<IngestionDocument> ReadAsync(
        Stream source,
        string identifier,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);

        byte[] bytes = buffer.ToArray();
        string fileName = _options.FileName ?? GuessFileName(identifier, mediaType);

        var request = new ParseRequest
        {
            PageRange = _options.PageRange,
            Tier = _options.Tier,
            OcrMode = _options.OcrMode,

            // The ZIP carries the structured JSON; asking for markdown alone would lose the
            // table structure and the page numbers.
            OutputFormats = [OutputFormat.Zip],
        };

        MinerUParseResult result;

        // Inline sources are capped (max_inline_bytes, 1 MiB by default) — every real PDF is
        // bigger, so the multipart path is the normal one, not the fallback.
        if (Convert.ToBase64String(bytes).Length > _options.MaxInlineBytes)
        {
            result = await _client
                .FileParseMultipartAsync(
                    [new ParseFileUpload(fileName, bytes, mediaType)],
                    request,
                    ResponseFormat.Zip,
                    _options.WaitTimeoutSeconds,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            request.Files =
            [
                new JobFileEntry
                {
                    Source = new InlineSource { Name = fileName, Data = Convert.ToBase64String(bytes) },
                    PageRange = _options.PageRange,
                },
            ];

            result = await _client
                .FileParseAsync(request, ResponseFormat.Zip, _options.WaitTimeoutSeconds, cancellationToken)
                .ConfigureAwait(false);
        }

        byte[] archive = result.ZipContent
            ?? throw new InvalidOperationException(
                "MinerU returned no archive. The server has to support the 'zip' output format.");

        using var archiveStream = new MemoryStream(archive);
        return await _mapper.ReadAsync(archiveStream, identifier, "application/zip", cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>MinerU picks its parser from the file name, so a bare identifier needs an
    /// extension.</summary>
    private static string GuessFileName(string identifier, string mediaType)
    {
        string name = Path.GetFileName(identifier);
        if (Path.HasExtension(name))
        {
            return name;
        }

        string extension = mediaType.ToLowerInvariant() switch
        {
            "application/pdf" => ".pdf",
            "image/png" => ".png",
            "image/jpeg" or "image/jpg" => ".jpg",
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document" => ".docx",
            "application/msword" => ".doc",
            _ => ".pdf",
        };

        return name + extension;
    }
}