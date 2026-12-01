using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.Routing;

/// <summary>One reader in a chain, named so failures can be told apart in a job log.</summary>
internal sealed record RouterEntry(string Name, IngestionDocumentReader Reader);

/// <summary>
/// Which reader handles which file type, and in what order.
/// </summary>
/// <remarks>
/// <para>
/// The reason this exists: no single parser is best at everything. MinerU keeps the layout of a
/// PDF — heading levels, tables, formulas, figure captions — and MarkItDown covers the office and
/// markup formats MinerU does not take. Mapping them per type keeps that knowledge in one place
/// instead of in whichever service happens to call the reader.
/// </para>
/// <para>
/// Several readers may be mapped to the same type. They are tried in the order mapped, so a
/// second entry is a fallback for the case where the first one is down or refuses the file.
/// </para>
/// </remarks>
public sealed class DocumentRouterOptions
{
    private readonly Dictionary<string, List<RouterEntry>> _byExtension = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<RouterEntry>> _byMediaType = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<RouterEntry> _fallback = [];

    /// <summary>
    /// Maps a file extension to a reader. Call it again with the same extension to append a
    /// fallback.
    /// </summary>
    /// <param name="extension">For example <c>.pdf</c> or <c>pdf</c>; normalized to lower case.</param>
    /// <param name="readerName">Short name used in logs and errors, for example <c>mineru</c>.</param>
    /// <param name="reader">The reader to try.</param>
    public DocumentRouterOptions Map(string extension, string readerName, IngestionDocumentReader reader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(extension);
        var entry = CreateEntry(readerName, reader);

        var normalized = extension.Trim().ToLowerInvariant();
        if (!normalized.StartsWith('.'))
        {
            normalized = "." + normalized;
        }

        if (!_byExtension.TryGetValue(normalized, out var chain))
        {
            _byExtension[normalized] = chain = [];
        }

        chain.Add(entry);
        return this;
    }

    /// <summary>
    /// Maps a media type to a reader, for uploads that arrive without a usable file name.
    /// </summary>
    public DocumentRouterOptions MapMediaType(string mediaType, string readerName, IngestionDocumentReader reader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        var entry = CreateEntry(readerName, reader);

        var normalized = mediaType.Trim().ToLowerInvariant();
        if (!_byMediaType.TryGetValue(normalized, out var chain))
        {
            _byMediaType[normalized] = chain = [];
        }

        chain.Add(entry);
        return this;
    }

    /// <summary>
    /// Readers to try when neither the extension nor the media type is mapped. Without this, an
    /// unknown type fails instead of being guessed at.
    /// </summary>
    public DocumentRouterOptions Otherwise(string readerName, IngestionDocumentReader reader)
    {
        _fallback.Add(CreateEntry(readerName, reader));
        return this;
    }

    /// <summary>Copies the mapping so later edits to these options cannot change a live router.</summary>
    internal (Dictionary<string, RouterEntry[]> ByExtension, Dictionary<string, RouterEntry[]> ByMediaType, RouterEntry[] Fallback) Snapshot()
    {
        if (_byExtension.Count == 0 && _byMediaType.Count == 0 && _fallback.Count == 0)
        {
            throw new InvalidOperationException(
                "DocumentRouterOptions has no routes. Map at least one extension or media type, "
                + "for example Map(\".pdf\", \"mineru\", reader).");
        }

        return (
            _byExtension.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
            _byMediaType.ToDictionary(pair => pair.Key, pair => pair.Value.ToArray(), StringComparer.OrdinalIgnoreCase),
            [.. _fallback]);
    }

    private static RouterEntry CreateEntry(string readerName, IngestionDocumentReader reader)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(readerName);
        ArgumentNullException.ThrowIfNull(reader);
        return new RouterEntry(readerName.Trim(), reader);
    }
}