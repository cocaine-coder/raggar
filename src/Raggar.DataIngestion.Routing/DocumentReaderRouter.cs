using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.Routing;

/// <summary>
/// Sends each document to the reader that suits its format.
/// </summary>
/// <remarks>
/// <para>
/// Readers are chosen by extension first, then by media type, then by whatever
/// <see cref="DocumentRouterOptions.Otherwise"/> configured. Without that fallback an unknown
/// type fails with the list of supported extensions instead of being handed to a parser that
/// would produce plausible-looking garbage — a wrong parse is worse than a failed one, because
/// nobody looks at a job that succeeded.
/// </para>
/// <para>
/// The router itself holds no state and is safe to register as a singleton; concurrency is
/// whatever the readers it points at support.
/// </para>
/// </remarks>
public sealed class DocumentReaderRouter : IngestionDocumentReader
{
    private readonly Dictionary<string, RouterEntry[]> _byExtension;
    private readonly Dictionary<string, RouterEntry[]> _byMediaType;
    private readonly RouterEntry[] _fallback;

    /// <summary>Creates the router from an options snapshot.</summary>
    /// <exception cref="InvalidOperationException">The options contain no routes.</exception>
    public DocumentReaderRouter(DocumentRouterOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        (_byExtension, _byMediaType, _fallback) = options.Snapshot();
    }

    /// <summary>Extensions this router knows about, for diagnostics and startup logging.</summary>
    public IReadOnlyCollection<string> SupportedExtensions => _byExtension.Keys;

    /// <summary>
    /// Routes a file and reports which reader handled it.
    /// </summary>
    public async Task<DocumentReadResult> ReadWithRouteAsync(
        FileInfo source,
        string identifier,
        string? mediaType = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        var chain = Resolve(Path.GetExtension(source.Name), mediaType);
        return await TryChainAsync(chain, (reader, ct) => reader.ReadAsync(source, identifier, mediaType, ct), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task<IngestionDocument> ReadAsync(
        FileInfo source,
        string identifier,
        string? mediaType = null,
        CancellationToken cancellationToken = default)
        => (await ReadWithRouteAsync(source, identifier, mediaType, cancellationToken).ConfigureAwait(false)).Document;

    /// <summary>
    /// Routes a stream. There is no file name to learn the format from, so this depends on the
    /// media type or the fallback readers.
    /// </summary>
    public async Task<DocumentReadResult> ReadWithRouteAsync(
        Stream source,
        string identifier,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        var chain = Resolve(extension: string.Empty, mediaType);
        return await TryChainAsync(chain, (reader, ct) => reader.ReadAsync(source, identifier, mediaType, ct), cancellationToken)
            .ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override async Task<IngestionDocument> ReadAsync(
        Stream source,
        string identifier,
        string mediaType,
        CancellationToken cancellationToken = default)
        => (await ReadWithRouteAsync(source, identifier, mediaType, cancellationToken).ConfigureAwait(false)).Document;

    private RouterEntry[] Resolve(string? extension, string? mediaType)
    {
        if (!string.IsNullOrEmpty(extension) && _byExtension.TryGetValue(extension, out var byExtension))
        {
            return byExtension;
        }

        if (!string.IsNullOrWhiteSpace(mediaType) && _byMediaType.TryGetValue(mediaType.Trim(), out var byMediaType))
        {
            return byMediaType;
        }

        if (_fallback.Length > 0)
        {
            return _fallback;
        }

        var supported = string.Join(", ", _byExtension.Keys.Order(StringComparer.Ordinal));
        throw new UnsupportedDocumentException(
            $"No reader is mapped for extension '{extension}'"
            + (string.IsNullOrWhiteSpace(mediaType) ? string.Empty : $" or media type '{mediaType}'")
            + $". Supported extensions: {supported}. "
            + "Map it with DocumentRouterOptions.Map, or configure Otherwise(...) for a fallback reader.",
            extension,
            mediaType,
            [.. _byExtension.Keys.Order(StringComparer.Ordinal)]);
    }

    /// <summary>
    /// Tries each reader in order. Every failure is kept, because "both parsers failed" is only
    /// actionable when the log shows why each one did.
    /// </summary>
    private static async Task<DocumentReadResult> TryChainAsync(
        RouterEntry[] chain,
        Func<IngestionDocumentReader, CancellationToken, Task<IngestionDocument>> attempt,
        CancellationToken cancellationToken)
    {
        var failures = new List<string>(chain.Length);
        var exceptions = new List<Exception>(chain.Length);

        foreach (var entry in chain)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var document = await attempt(entry.Reader, cancellationToken).ConfigureAwait(false);
                return new DocumentReadResult(document, entry.Name);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                failures.Add($"{entry.Name}: {ex.Message}");
                exceptions.Add(ex);
            }
        }

        throw new DocumentReadException(
            $"All {chain.Length} mapped reader(s) failed: {string.Join(" | ", failures)}",
            failures,
            new AggregateException(exceptions));
    }
}