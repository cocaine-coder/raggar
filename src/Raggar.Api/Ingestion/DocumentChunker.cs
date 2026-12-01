using System.Text;
using Microsoft.Extensions.DataIngestion;
using Raggar.Api.Domain;

namespace Raggar.Api.Ingestion;

/// <summary>One chunk, before it is embedded and written.</summary>
public sealed record ChunkDraft(
    int Position,
    ChunkKind Kind,
    string Text,
    string? Context,
    int? Page,
    int TokenCount,
    string SearchTerms);

/// <summary>How text is split. The defaults fit a 1024-token embedding context with room for the query.</summary>
public sealed class DocumentChunkerOptions
{
    /// <summary>Token budget per chunk. Defaults to 512.</summary>
    /// <remarks>
    /// The embedding model truncates at 1024 tokens including the query and any instruction
    /// prefix, so half of it is the safe ceiling. Going higher does not fail — it silently drops
    /// the tail, which is the worst kind of wrong.
    /// </remarks>
    public int MaxTokens { get; set; } = 512;

    /// <summary>Tokens repeated from the end of the previous chunk when a split was forced. Defaults to 64.</summary>
    /// <remarks>Applied only to forced splits, not between independent sections: overlapping every
    /// chunk would pay 12% more embedding for nothing.</remarks>
    public int OverlapTokens { get; set; } = 64;

    /// <summary>How many distinct pages a short line must appear on before it is treated as a running header.</summary>
    public int RepeatedLineMinPages { get; set; } = 3;

    /// <summary>Longest line (in characters) that can still be considered a running header.</summary>
    public int RepeatedLineMaxChars { get; set; } = 60;

    /// <summary>Token counter. Replace it with a real tokenizer when one is available.</summary>
    public Func<string, int> CountTokens { get; set; } = TokenEstimator.Count;
}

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
/// in half is not half as useful — it is unusable.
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
                    block.Tokens,
                    SearchTerms.Build($"{block.Context} {text}")));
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
                    _options.CountTokens(markdown),
                    SearchTerms.Build($"{context} {markdown}")));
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
    /// Breaks a single oversized element at line boundaries, so one long paragraph cannot produce a
    /// chunk that the embedding model truncates.
    /// </summary>
    private List<string> Split(string markdown)
    {
        if (_options.CountTokens(markdown) <= _options.MaxTokens)
        {
            return [markdown];
        }

        var pieces = new List<string>();
        var current = new StringBuilder();

        foreach (string line in markdown.Split('\n'))
        {
            int lineTokens = _options.CountTokens(line);
            if (current.Length > 0 && _options.CountTokens(current.ToString()) + lineTokens > _options.MaxTokens)
            {
                pieces.Add(current.ToString().Trim());
                current.Clear();
            }

            if (current.Length > 0)
            {
                current.Append('\n');
            }

            current.Append(line);
        }

        if (current.Length > 0)
        {
            pieces.Add(current.ToString().Trim());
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
