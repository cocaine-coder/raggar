using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.MinerU;

/// <summary>
/// Reads MinerU's parsed output into an <see cref="IngestionDocument"/>.
/// </summary>
/// <remarks>
/// <para>
/// Three inputs are accepted, because MinerU changed shape between major versions and both are
/// still in the wild: the magic-pdf <c>*_content_list.json</c> array (MinerU ≤ 3), the MinerU 4
/// <c>structured_content.json</c> / <c>middle_json.json</c> documents, and the ZIP the API
/// returns, which holds whichever of those the server produced. Running MinerU stays the caller's
/// job — it is a Python tool with heavy model weights, and a library that silently downloads
/// several gigabytes is not one anybody wants.
/// </para>
/// <para>
/// The mapping keeps what the chunkers need: headings become
/// <see cref="IngestionDocumentHeader"/> with their depth and open a new section, tables become
/// <see cref="IngestionDocumentTable"/> with parsed cells <em>and</em> a markdown rendering,
/// images keep their caption and bytes, and every element carries its page number plus the
/// <c>bbox</c> when the format has one.
/// </para>
/// </remarks>
public sealed partial class MinerUContentListReader : IngestionDocumentReader
{
    private static readonly string[] ContentEntrySuffixes =
    [
        "_content_list.json",       // magic-pdf / MinerU 3
        "structured_content.json",  // MinerU 4, flat blocks
        "middle_json.json",         // MinerU 4, nested inline content (kept as a fallback)
    ];

    private readonly string? _imagesRoot;
    private readonly bool _keepPageHeadersAndFooters;

    /// <summary>Creates the reader.</summary>
    /// <param name="imagesRoot">
    /// Directory MinerU's image entries are relative to. Defaults to the directory of the JSON
    /// file, and is ignored for ZIP input (images are read from the archive).
    /// </param>
    /// <param name="keepPageHeadersAndFooters">
    /// Keep MinerU's <c>header</c>/<c>footer</c> blocks (running titles, page numbers). They repeat
    /// on every page and are noise for retrieval, so they are dropped by default.
    /// </param>
    public MinerUContentListReader(string? imagesRoot = null, bool keepPageHeadersAndFooters = false)
    {
        _imagesRoot = imagesRoot;
        _keepPageHeadersAndFooters = keepPageHeadersAndFooters;
    }

    /// <inheritdoc />
    public override async Task<IngestionDocument> ReadAsync(
        FileInfo source,
        string identifier,
        string? mediaType = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        string json = await File.ReadAllTextAsync(source.FullName, cancellationToken).ConfigureAwait(false);

        return Map(json, identifier, new DirectoryImages(_imagesRoot ?? source.DirectoryName));
    }

    /// <inheritdoc />
    /// <remarks>
    /// A ZIP is detected from the media type or from the stream's own magic bytes, so passing
    /// MinerU's API result without knowing its content type also works.
    /// </remarks>
    public override async Task<IngestionDocument> ReadAsync(
        Stream source,
        string identifier,
        string mediaType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentException.ThrowIfNullOrEmpty(identifier);

        using var buffer = await CopyToMemoryAsync(source, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;

        if (LooksLikeZip(buffer, mediaType))
        {
            using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
            return ReadArchive(archive, identifier);
        }

        using var reader = new StreamReader(buffer, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        string json = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        return Map(json, identifier, _imagesRoot is null ? NoImages.Instance : new DirectoryImages(_imagesRoot));
    }

    private IngestionDocument ReadArchive(ZipArchive archive, string identifier)
    {
        ZipArchiveEntry entry = PickContentEntry(archive, identifier);

        string json;
        using (var stream = entry.Open())
        using (var reader = new StreamReader(stream, Encoding.UTF8))
        {
            json = reader.ReadToEnd();
        }

        // Image paths are relative to the document's own directory inside the archive, e.g.
        // "<file>/auto/" for the content list and "<file>/structured_content.json" for MinerU 4.
        string baseDirectory = entry.FullName[..(entry.FullName.Length - Path.GetFileName(entry.FullName).Length)];

        return Map(json, identifier, new ArchiveImages(archive, baseDirectory));
    }

    /// <summary>
    /// MinerU writes one set of outputs per parsed file. Several documents in one archive means a
    /// guess would silently ingest the wrong one, so the identifier has to disambiguate.
    /// </summary>
    private static ZipArchiveEntry PickContentEntry(ZipArchive archive, string identifier)
    {
        List<ZipArchiveEntry> entries = [.. archive.Entries];

        foreach (string suffix in ContentEntrySuffixes)
        {
            List<ZipArchiveEntry> matches =
            [
                .. entries.Where(entry => entry.FullName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)),
            ];

            if (matches.Count == 1)
            {
                return matches[0];
            }

            if (matches.Count > 1)
            {
                return PickByDocumentName(matches, identifier);
            }
        }

        throw new InvalidOperationException(
            "The archive contains no " + string.Join(" / ", ContentEntrySuffixes)
            + "; it does not look like MinerU output.");
    }

    private static ZipArchiveEntry PickByDocumentName(List<ZipArchiveEntry> candidates, string identifier)
    {
        string hint = Path.GetFileNameWithoutExtension(identifier)
            .Replace("_content_list", string.Empty, StringComparison.OrdinalIgnoreCase);

        List<ZipArchiveEntry> matching =
        [
            .. candidates.Where(entry => entry.FullName.Contains(hint, StringComparison.OrdinalIgnoreCase)),
        ];

        if (matching.Count == 1)
        {
            return matching[0];
        }

        throw new InvalidOperationException(
            "The archive contains several MinerU outputs ("
            + string.Join(", ", candidates.Select(entry => entry.FullName))
            + $") and none of them matches '{hint}'. Pass the document's own name as the identifier.");
    }

    private IngestionDocument Map(string json, string identifier, IImageSource images)
    {
        List<MinerUBlock> blocks = ReadBlocks(json);

        var document = new IngestionDocument(identifier);
        IngestionDocumentSection? section = null;

        foreach (MinerUBlock block in blocks)
        {
            string type = block.Type?.ToLowerInvariant() ?? string.Empty;

            // Running headers/footers repeat on every page; keeping them only adds noise to
            // retrieval and eats the prompt budget.
            if (!_keepPageHeadersAndFooters
                && type is "header" or "footer" or "page_header" or "page_footer" or "page_number")
            {
                continue;
            }

            if (block.TextLevel is > 0
                && !string.IsNullOrWhiteSpace(block.Text)
                && type is not ("table" or "image" or "code" or "list"))
            {
                var header = new IngestionDocumentHeader(block.Text)
                {
                    Text = block.Text,
                    Level = block.TextLevel,
                };

                Decorate(header, block);

                // A heading opens a new section: HeaderChunker and SectionChunker both assume the
                // elements that follow a heading belong to it.
                section = AddSection(document, header.Text);
                section.Elements.Add(header);
                continue;
            }

            IngestionDocumentElement? element = type switch
            {
                "text" or "equation" or "code" => Paragraph(block.Text),
                "list" => Paragraph(string.Join('\n', (block.ListItems ?? []).Select(item => "- " + item))),
                "table" => CreateTable(block),
                "image" => CreateImage(block, images),
                _ => Paragraph(block.Text),
            };

            if (element is null)
            {
                continue;
            }

            Decorate(element, block);
            (section ??= AddSection(document, null)).Elements.Add(element);
        }

        return document;
    }

    /// <summary>Normalises the three MinerU shapes into one block list.</summary>
    private static List<MinerUBlock> ReadBlocks(string json)
    {
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;

        // MinerU ≤ 3: a flat array of blocks.
        if (root.ValueKind == JsonValueKind.Array)
        {
            return JsonSerializer.Deserialize(json, MinerUJsonContext.Default.MinerUBlockArray)?.ToList() ?? [];
        }

        // MinerU 4: { pages: [ { page_idx, blocks: [ ... ] } ] }.
        if (root.ValueKind == JsonValueKind.Object &&
            root.TryGetProperty("pages", out JsonElement pages) &&
            pages.ValueKind == JsonValueKind.Array)
        {
            var blocks = new List<MinerUBlock>();

            foreach (JsonElement page in pages.EnumerateArray())
            {
                int? pageIdx = TryGetInt32(page, "page_idx");

                if (!page.TryGetProperty("blocks", out JsonElement pageBlocks) ||
                    pageBlocks.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement block in pageBlocks.EnumerateArray())
                {
                    blocks.Add(ReadV4Block(block, pageIdx));
                }
            }

            return blocks;
        }

        throw new InvalidOperationException(
            "Unrecognised MinerU JSON: expected a content list array or a document with 'pages'.");
    }

    private static MinerUBlock ReadV4Block(JsonElement block, int? pageIdx)
    {
        var result = new MinerUBlock
        {
            Type = TryGetString(block, "type"),
            PageIdx = pageIdx,
            Bbox = TryGetDoubles(block, "bbox"),
            TextLevel = TryGetInt32(block, "text_level"),
        };

        switch (result.Type?.ToLowerInvariant())
        {
            case "table":
                ReadTableParts(block, result);
                break;

            case "image":
                result.ImgPath =
                    TryGetString(block, "img_path")
                    ?? TryGetString(block, "image_path")
                    ?? TryGetString(block, "image_source");   // MinerU 4
                result.ImgCaption = ReadCaptionTexts(block, "captions") ?? ReadCaptionTexts(block, "img_caption");
                break;

            // MinerU 4 spells the heading level as a block type, and also carries "level".
            case "doc_title":
            case "paragraph_title":
            case "title":
                result.Text = ReadContentText(block);
                result.TextLevel = TryGetInt32(block, "level")
                    ?? (result.Type is "doc_title" or "title" ? 1 : 2);
                break;

            default:
                result.Text = ReadContentText(block);
                break;
        }

        return result;
    }

    /// <summary>
    /// MinerU 4 tables are either a markdown table (<c>structured_content</c>) or an array of typed
    /// inline parts holding HTML (<c>middle_json</c>); captions may sit beside the body or in
    /// their own arrays.
    /// </summary>
    private static void ReadTableParts(JsonElement block, MinerUBlock target)
    {
        var captions = new List<string>();
        var footnotes = new List<string>();
        string? body = null;

        if (block.TryGetProperty("content", out JsonElement content))
        {
            if (content.ValueKind == JsonValueKind.String)
            {
                body = content.GetString();
            }
            else if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement part in content.EnumerateArray())
                {
                    string? partType = TryGetString(part, "type");
                    string? text = TryGetString(part, "content");

                    if (string.IsNullOrWhiteSpace(text))
                    {
                        continue;
                    }

                    switch (partType?.ToLowerInvariant())
                    {
                        case "table_body":
                            body = body is null ? text : body + "\n" + text;
                            break;
                        case "table_caption":
                            captions.Add(text);
                            break;
                        case "table_footnote":
                            footnotes.Add(text);
                            break;
                        default:
                            body = body is null ? text : body + "\n" + text;
                            break;
                    }
                }
            }
        }

        target.TableBody = body;

        target.TableCaption = ReadCaptionTexts(block, "captions") ?? [.. captions];
        target.TableFootnote = ReadCaptionTexts(block, "footnotes") ?? [.. footnotes];
    }

    /// <summary>
    /// Caption/footnote entries are plain strings in the older formats and <c>{bbox, content}</c>
    /// objects in MinerU 4, so both have to be read.
    /// </summary>
    private static string[]? ReadCaptionTexts(JsonElement block, string name)
    {
        if (!block.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        List<string> texts = [];
        foreach (JsonElement item in value.EnumerateArray())
        {
            string? text = item.ValueKind == JsonValueKind.String
                ? item.GetString()
                : TryGetString(item, "content");

            if (!string.IsNullOrWhiteSpace(text))
            {
                texts.Add(text);
            }
        }

        return [.. texts];
    }

    /// <summary>The text of a MinerU 4 block: a string in <c>structured_content</c>, an array of
    /// inline parts in <c>middle_json</c>.</summary>
    private static string? ReadContentText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out JsonElement content))
        {
            return TryGetString(block, "text");
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var parts = new List<string>();
        foreach (JsonElement part in content.EnumerateArray())
        {
            string? text = part.ValueKind == JsonValueKind.String
                ? part.GetString()
                : TryGetString(part, "content");

            if (!string.IsNullOrWhiteSpace(text))
            {
                parts.Add(text);
            }
        }

        return parts.Count == 0 ? null : string.Join('\n', parts);
    }

    private static IngestionDocumentSection AddSection(IngestionDocument document, string? text)
    {
        // The string overload rejects an empty title, which is exactly the case for content that
        // appears before the first heading — hence the parameterless constructor.
        var section = string.IsNullOrEmpty(text)
            ? new IngestionDocumentSection()
            : new IngestionDocumentSection(text) { Text = text };

        document.Sections.Add(section);
        return section;
    }

    private static IngestionDocumentParagraph? Paragraph(string? text) =>
        string.IsNullOrWhiteSpace(text) ? null : new IngestionDocumentParagraph(text) { Text = text };

    /// <summary>Carries page and layout onto the element, so a citation can be precise.</summary>
    private static void Decorate(IngestionDocumentElement element, MinerUBlock block)
    {
        if (block.PageIdx is { } pageIdx)
        {
            element.PageNumber = pageIdx + 1;   // MinerU is 0-based, readers are 1-based
        }

        if (block.Bbox is { Length: 4 } bbox)
        {
            element.Metadata["bbox"] = bbox;
        }

        if (block.Type is { Length: > 0 } type)
        {
            element.Metadata["mineru_type"] = type;
        }
    }

    private static IngestionDocumentTable? CreateTable(MinerUBlock block)
    {
        string body = block.TableBody ?? string.Empty;
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        IngestionDocumentElement?[,] cells = body.Contains("<table", StringComparison.OrdinalIgnoreCase)
            ? ParseHtmlCells(body)
            : ParseMarkdownCells(body);

        string markdown = ToMarkdownTable(cells);
        if (string.IsNullOrEmpty(markdown))
        {
            markdown = body;   // already markdown, or a shape we could not parse into cells
        }

        string caption = string.Join(" ", block.TableCaption ?? []);
        string footnote = string.Join(" ", block.TableFootnote ?? []);

        // Caption and note are part of what the table means: a chunker that keeps only the grid
        // loses "表 3 各矿区含水率", which is exactly what a query would match on.
        string text = string.Join(
            "\n\n",
            new[] { caption, markdown, footnote }.Where(part => !string.IsNullOrWhiteSpace(part)));

        return new IngestionDocumentTable(text, cells) { Text = text };
    }

    /// <summary>MinerU 4 emits markdown tables in <c>structured_content</c>; ragged rows are padded
    /// rather than rejected, because a merged-cell table is still worth chunking.</summary>
    private static IngestionDocumentElement?[,] ParseMarkdownCells(string markdown)
    {
        var rows = new List<List<string>>();
        int width = 0;

        foreach (string line in markdown.Split('\n'))
        {
            string trimmed = line.Trim();
            if (!trimmed.StartsWith('|') || !trimmed.EndsWith('|'))
            {
                continue;
            }

            List<string> cells = [.. trimmed[1..^1].Split('|').Select(cell => cell.Trim())];

            // The separator row ("| --- | --- |") carries no data.
            if (cells.All(cell => cell.Length > 0 && cell.All(c => c is '-' or ':' or ' ')))
            {
                continue;
            }

            width = Math.Max(width, cells.Count);
            rows.Add(cells);
        }

        return ToGrid(rows, width);
    }

    /// <summary>magic-pdf and <c>middle_json</c> emit HTML tables.</summary>
    private static IngestionDocumentElement?[,] ParseHtmlCells(string html)
    {
        var rows = new List<List<string>>();
        int width = 0;

        foreach (Match row in RowRegex().Matches(html))
        {
            var cells = new List<string>(width);
            foreach (Match cell in CellRegex().Matches(row.Value))
            {
                cells.Add(WebUtility.HtmlDecode(TagRegex().Replace(cell.Value, string.Empty)).Trim());
            }

            width = Math.Max(width, cells.Count);
            rows.Add(cells);
        }

        return ToGrid(rows, width);
    }

    private static IngestionDocumentElement?[,] ToGrid(List<List<string>> rows, int width)
    {
        if (rows.Count == 0 || width == 0)
        {
            return new IngestionDocumentElement?[0, 0];
        }

        var grid = new IngestionDocumentElement?[rows.Count, width];
        for (int row = 0; row < rows.Count; row++)
        {
            for (int column = 0; column < width; column++)
            {
                string text = column < rows[row].Count ? rows[row][column] : string.Empty;

                // Padding must be a null cell, not an empty paragraph: the constructors reject an
                // empty markdown string.
                grid[row, column] = text.Length == 0
                    ? null
                    : new IngestionDocumentParagraph(text) { Text = text };
            }
        }

        return grid;
    }

    private static string ToMarkdownTable(IngestionDocumentElement?[,] cells)
    {
        int rows = cells.GetLength(0);
        int columns = cells.GetLength(1);
        if (rows == 0 || columns == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (int row = 0; row < rows; row++)
        {
            builder.Append('|');
            for (int column = 0; column < columns; column++)
            {
                builder.Append(' ').Append(Escape(cells[row, column]?.Text)).Append(" |");
            }

            builder.AppendLine();

            if (row == 0)
            {
                builder.Append('|');
                for (int column = 0; column < columns; column++)
                {
                    builder.Append(" --- |");
                }

                builder.AppendLine();
            }
        }

        return builder.ToString().TrimEnd();
    }

    private static string Escape(string? value) =>
        (value ?? string.Empty).Replace("|", "\\|", StringComparison.Ordinal).Replace('\n', ' ');

    private static IngestionDocumentImage? CreateImage(MinerUBlock block, IImageSource images)
    {
        string caption = string.Join(" ", block.ImgCaption ?? []);
        bool hasPath = block.ImgPath is { Length: > 0 };

        if (caption.Length == 0 && !hasPath)
        {
            return null;
        }

        var image = new IngestionDocumentImage(caption.Length == 0 ? $"![]({block.ImgPath})" : caption)
        {
            Text = caption,
            AlternativeText = caption,
        };

        if (!hasPath || images.TryRead(block.ImgPath!) is not { Length: > 0 } content)
        {
            return image;
        }

        image.Content = content;
        image.MediaType = Path.GetExtension(block.ImgPath!).ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            ".webp" => "image/webp",
            ".bmp" => "image/bmp",
            _ => "application/octet-stream",
        };

        return image;
    }

    private static async Task<MemoryStream> CopyToMemoryAsync(Stream source, CancellationToken cancellationToken)
    {
        var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer;
    }

    private static bool LooksLikeZip(Stream stream, string? mediaType)
    {
        if (mediaType is not null && mediaType.Contains("zip", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        Span<byte> magic = stackalloc byte[2];
        int read = stream.Read(magic);
        stream.Position -= read;

        return read == 2 && magic[0] == (byte)'P' && magic[1] == (byte)'K';
    }

    private static string? TryGetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? TryGetInt32(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.TryGetInt32(out int result) ? result : null;

    private static double[]? TryGetDoubles(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var numbers = new List<double>(4);
        foreach (JsonElement item in value.EnumerateArray())
        {
            if (item.TryGetDouble(out double number))
            {
                numbers.Add(number);
            }
        }

        return [.. numbers];
    }

    private static string[]? TryGetStrings(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value) || value.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        return [.. value.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString()!)
            .Where(text => !string.IsNullOrWhiteSpace(text))];
    }

    [GeneratedRegex("<tr[^>]*>(.*?)</tr>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex RowRegex();

    [GeneratedRegex("<t[dh][^>]*>(.*?)</t[dh]>", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex CellRegex();

    [GeneratedRegex("<[^>]+>", RegexOptions.Singleline)]
    private static partial Regex TagRegex();

    /// <summary>Where an image's bytes come from: a directory, or an archive.</summary>
    private interface IImageSource
    {
        byte[]? TryRead(string relativePath);
    }

    private sealed class DirectoryImages(string? root) : IImageSource
    {
        public byte[]? TryRead(string relativePath)
        {
            if (root is null)
            {
                return null;
            }

            string fullPath = Path.Combine(root, relativePath);
            return File.Exists(fullPath) ? File.ReadAllBytes(fullPath) : null;
        }
    }

    private sealed class ArchiveImages(ZipArchive archive, string baseDirectory) : IImageSource
    {
        public byte[]? TryRead(string relativePath)
        {
            string normalized = (baseDirectory + relativePath).Replace('\\', '/');

            ZipArchiveEntry? entry =
                archive.GetEntry(normalized)
                ?? archive.Entries.FirstOrDefault(candidate =>
                    candidate.FullName.EndsWith(normalized, StringComparison.OrdinalIgnoreCase));

            if (entry is null)
            {
                return null;
            }

            using Stream stream = entry.Open();
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return memory.ToArray();
        }
    }

    private sealed class NoImages : IImageSource
    {
        public static readonly NoImages Instance = new();

        public byte[]? TryRead(string relativePath) => null;
    }
}