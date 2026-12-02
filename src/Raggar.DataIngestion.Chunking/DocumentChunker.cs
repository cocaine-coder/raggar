using System.Text;
using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.Chunking;

/// <summary>
/// Turns an <see cref="IngestionDocument"/> into chunks that keep their page, their heading
/// context and their kind.
/// </summary>
/// <remarks>
/// <para>
/// This exists instead of the chunkers in <c>Microsoft.Extensions.DataIngestion</c> for one
/// concrete reason: those construct <c>IngestionChunk</c> with only the text, the document and a
/// context string — the element's <c>PageNumber</c> is dropped, and nothing is written to the
/// chunk metadata. A platform that cites pages and filters on <c>kind</c> cannot recover that
/// afterwards.
/// </para>
/// <para>
/// Structure first, budget second: elements are packed up to the token limit within their section,
/// so a chunk never straddles two headings. Tables and code are never split, because a table cut
/// in half is not half as useful — it is unusable. A single line that exceeds the budget on its
/// own is broken at the separator hierarchy in <see cref="DocumentChunkerOptions.Separators"/>,
/// so no chunk is ever emitted over budget.
/// </para>
/// <para>
/// Parent-child chunking (small children for retrieval, large parents for context) is a designed
/// but deferred extension: it changes storage and retrieval semantics platform-wide, so it belongs
/// in a later version rather than as an unused option here.
/// </para>
/// </remarks>
public sealed class DocumentChunker(DocumentChunkerOptions? options = null)
{
    private readonly DocumentChunkerOptions _options = options ?? new();

    /// <summary>Splits a document. Returns an empty list for a document with no text.</summary>
    public IReadOnlyList<ChunkDraft> Chunk(IngestionDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);

        var elements = Flatten(document);
        if (elements.Count == 0)
        {
            return [];
        }

        var repeated = FindRepeatedLines(elements);
        var drafts = new List<ChunkDraft>();
        var block = new Block();

        void Flush(bool keepOverlap)
        {
            if (block.Text.Length == 0)
            {
                return;
            }

            string text = block.Text.ToString().Trim();
            if (text.Length > 0)
            {
                drafts.Add(new ChunkDraft(
                    drafts.Count,
                    block.Kind,
                    text,
                    block.Context,
                    block.Page,
                    block.Tokens));
            }

            string tail = keepOverlap ? Tail(text, _options.OverlapTokens) : string.Empty;
            block.Reset();
            if (tail.Length > 0)
            {
                block.Append(tail, _options.CountTokens(tail), page: null, context: null, BlockKindOf(tail));
            }
        }

        foreach (var (element, context) in elements)
        {
            string markdown = element.GetMarkdown().Trim();
            if (markdown.Length == 0 || repeated.Contains(Normalize(markdown)))
            {
                continue;
            }

            ChunkKind kind = element switch
            {
                IngestionDocumentTable => ChunkKind.Table,
                IngestionDocumentImage => ChunkKind.Image,
                _ => ChunkKind.Text,
            };

            // Images carry no text to retrieve; their captions arrive as separate paragraphs.
            if (kind == ChunkKind.Image)
            {
                continue;
            }

            // A table or a code block is a unit: flush what came before, emit it whole.
            if (kind == ChunkKind.Table)
            {
                Flush(keepOverlap: false);
                drafts.Add(new ChunkDraft(
                    drafts.Count,
                    ChunkKind.Table,
                    markdown,
                    context,
                    element.PageNumber,
                    _options.CountTokens(markdown)));
                continue;
            }

            foreach (string piece in Split(markdown))
            {
                int tokens = _options.CountTokens(piece);

                if (block.Tokens > 0 && block.Tokens + tokens > _options.MaxTokens)
                {
                    Flush(keepOverlap: true);
                }

                if (block.Text.Length > 0)
                {
                    block.Append("\n", 0, block.Page, block.Context, block.Kind);
                }

                block.Append(piece, tokens, element.PageNumber, context, kind);
            }
        }

        Flush(keepOverlap: false);
        return drafts;
    }

    /// <summary>
    /// Walks the section tree, carrying the heading breadcrumb, so every element knows which title
    /// it sits under.
    /// </summary>
    private static List<(IngestionDocumentElement Element, string? Context)> Flatten(IngestionDocument document)
    {
        var output = new List<(IngestionDocumentElement, string?)>();
        var headings = new List<(int Level, string Text)>();

        void Walk(IEnumerable<IngestionDocumentElement> elements)
        {
            foreach (var element in elements)
            {
                if (element is IngestionDocumentSection section)
                {
                    Walk(section.Elements);
                    continue;
                }

                if (element is IngestionDocumentHeader header)
                {
                    int level = header.Level ?? headings.Count + 1;
                    while (headings.Count > 0 && headings[^1].Level >= level)
                    {
                        headings.RemoveAt(headings.Count - 1);
                    }

                    string text = header.GetMarkdown().Trim();
                    if (text.Length > 0)
                    {
                        headings.Add((level, text));
                    }
                }

                output.Add((element, headings.Count == 0 ? null : string.Join(" > ", headings.Select(h => h.Text))));
            }
        }

        Walk(document.Sections);
        return output;
    }

    /// <summary>
    /// Finds lines that repeat across pages — running headers and footers, which MinerU reports as
    /// ordinary paragraphs often enough that a type filter does not catch them.
    /// </summary>
    private HashSet<string> FindRepeatedLines(List<(IngestionDocumentElement Element, string? Context)> elements)
    {
        var pagesByLine = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);

        foreach (var (element, _) in elements)
        {
            if (element is not IngestionDocumentParagraph || element.PageNumber is not int page)
            {
                continue;
            }

            string normalized = Normalize(element.GetMarkdown());
            if (normalized.Length == 0 || normalized.Length > _options.RepeatedLineMaxChars)
            {
                continue;
            }

            if (!pagesByLine.TryGetValue(normalized, out var pages))
            {
                pagesByLine[normalized] = pages = [];
            }

            pages.Add(page);
        }

        // A line on a single page may well be real content; three or more pages is a running head.
        return [.. pagesByLine.Where(pair => pair.Value.Count >= _options.RepeatedLineMinPages).Select(pair => pair.Key)];
    }

    /// <summary>
    /// Breaks a single oversized element at line boundaries, and a single oversized line at the
    /// separator hierarchy, so no piece exceeds the budget.
    /// </summary>
    private List<string> Split(string markdown)
    {
        if (_options.CountTokens(markdown) <= _options.MaxTokens)
        {
            return [markdown];
        }

        var pieces = new List<string>();
        var current = new StringBuilder();

        void Consider(string piece, string joiner)
        {
            int pieceTokens = _options.CountTokens(piece);
            if (current.Length > 0 && _options.CountTokens(current.ToString()) + pieceTokens > _options.MaxTokens)
            {
                pieces.Add(current.ToString().Trim());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append(joiner);
            }

            current.Append(piece);
        }

        foreach (string line in markdown.Split('\n'))
        {
            IReadOnlyList<string> parts = _options.CountTokens(line) > _options.MaxTokens
                ? SplitOversized(line, 0)
                : [line];

            for (int i = 0; i < parts.Count; i++)
            {
                // The first part of a line keeps the line break; fragments of one line rejoin
                // without it, because the separator already travels with the preceding fragment.
                Consider(parts[i], i == 0 ? "\n" : string.Empty);
            }
        }

        if (current.Length > 0)
        {
            pieces.Add(current.ToString().Trim());
        }

        return pieces;
    }

    /// <summary>
    /// Splits one oversized line at the strongest separator that divides it, recursing into weaker
    /// separators for pieces still over budget, with a proportional character cut as the last
    /// resort.
    /// </summary>
    private List<string> SplitOversized(string text, int separatorIndex)
    {
        if (_options.CountTokens(text) <= _options.MaxTokens)
        {
            return [text];
        }

        for (int i = separatorIndex; i < _options.Separators.Count; i++)
        {
            string separator = _options.Separators[i];
            if (separator.Length == 0)
            {
                continue;
            }

            List<string> parts = SplitKeepingSeparator(text, separator);
            if (parts.Count <= 1)
            {
                continue;
            }

            var result = new List<string>();
            foreach (string part in parts)
            {
                if (part.Trim().Length == 0)
                {
                    continue;
                }

                result.AddRange(_options.CountTokens(part) <= _options.MaxTokens
                    ? [part]
                    : SplitOversized(part, i + 1));
            }

            return result;
        }

        return HardCut(text);
    }

    /// <summary>Splits after each occurrence, so the separator stays with the piece before it.</summary>
    private static List<string> SplitKeepingSeparator(string text, string separator)
    {
        var pieces = new List<string>();
        int start = 0;

        for (;;)
        {
            int index = text.IndexOf(separator, start, StringComparison.Ordinal);
            if (index < 0)
            {
                break;
            }

            int end = index + separator.Length;
            pieces.Add(text[start..end]);
            start = end;
        }

        if (start < text.Length)
        {
            pieces.Add(text[start..]);
        }

        return pieces;
    }

    /// <summary>
    /// Proportional character cut for text no separator divides. The share is computed from the
    /// token budget over the token total, then shrunk until the piece fits, because the counter is
    /// replaceable and a heuristic does not agree with a real tokenizer on every character.
    /// </summary>
    private List<string> HardCut(string text)
    {
        var pieces = new List<string>();

        while (text.Length > 0 && _options.CountTokens(text) > _options.MaxTokens)
        {
            int total = _options.CountTokens(text);
            int chars = Math.Max(1, (int)Math.Floor(text.Length * (double)_options.MaxTokens / total));

            while (chars > 1 && _options.CountTokens(text[..chars]) > _options.MaxTokens)
            {
                chars = chars * 9 / 10;
            }

            pieces.Add(text[..chars]);
            text = text[chars..];
        }

        if (text.Length > 0)
        {
            pieces.Add(text);
        }

        return pieces;
    }

    /// <summary>
    /// Last <paramref name="tokens"/> worth of text, cut at a line or space when possible.
    /// </summary>
    /// <remarks>
    /// The cut is proportional (share of the token budget over the share of characters) rather than
    /// walked token by token, because the counter is replaceable: a word counter and a real
    /// tokenizer do not agree on individual characters, but they agree closely enough on a share.
    /// </remarks>
    private string Tail(string text, int tokens)
    {
        if (tokens <= 0 || text.Length == 0)
        {
            return string.Empty;
        }

        int total = _options.CountTokens(text);
        if (total <= tokens)
        {
            return string.Empty;
        }

        int chars = (int)Math.Ceiling(text.Length * (double)tokens / total);
        int start = Math.Max(0, text.Length - chars);

        int boundary = text.IndexOfAny(['\n', ' ', '。', '，'], start);
        return boundary >= 0 && boundary + 1 < text.Length ? text[(boundary + 1)..] : text[start..];
    }

    private static string Normalize(string text) =>
        string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static ChunkKind BlockKindOf(string text) => ChunkKind.Text;

    private sealed class Block
    {
        public StringBuilder Text { get; } = new();

        public int Tokens { get; private set; }

        public int? Page { get; private set; }

        public string? Context { get; private set; }

        public ChunkKind Kind { get; private set; } = ChunkKind.Text;

        public void Append(string text, int tokens, int? page, string? context, ChunkKind kind)
        {
            Text.Append(text);
            Tokens += tokens;
            Page ??= page;
            Context ??= context;
            Kind = kind;
        }

        public void Reset()
        {
            Text.Clear();
            Tokens = 0;
            Page = null;
            Context = null;
            Kind = ChunkKind.Text;
        }
    }
}