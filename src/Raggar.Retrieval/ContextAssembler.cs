namespace Raggar.Retrieval;

/// <summary>Settings for <see cref="ContextAssembler"/>.</summary>
public sealed class ContextAssemblerOptions
{
    /// <summary>
    /// Hard budget for the assembled text, in characters. Defaults to 6000, which leaves room for
    /// the question, the answer and the system prompt inside a typical 8k–32k window.
    /// </summary>
    /// <remarks>
    /// Characters, not tokens, on purpose: a token count depends on the model's tokenizer and is
    /// only known exactly by that tokenizer. Set <see cref="TokenCounter"/> to have the estimate
    /// reported in diagnostics, and size this budget from that.
    /// </remarks>
    public int MaxCharacters { get; set; } = 6000;

    /// <summary>Optional tokenizer used only to report
    /// <see cref="ContextAssemblerDiagnostics.EstimatedTokens"/>; the budget stays in
    /// characters.</summary>
    public Func<string, int>? TokenCounter { get; set; }

    /// <summary>
    /// Runs two blocks together when they are consecutive chunks of the same document. Without
    /// it every hit is its own block, which is what you want when your payload does not carry
    /// document identity.
    /// </summary>
    public Func<RetrievalHit, string?>? DocumentIdSelector { get; set; }

    /// <summary>The chunk's position inside its document, used with
    /// <see cref="DocumentIdSelector"/> to recognise adjacent pieces.</summary>
    public Func<RetrievalHit, int?>? ChunkPositionSelector { get; set; }

    /// <summary>Joins the texts of chunks merged into one block. Defaults to a newline.</summary>
    public string ChunkSeparator { get; set; } = "\n";

    /// <summary>Separates rendered blocks. Defaults to a blank line.</summary>
    public string BlockSeparator { get; set; } = "\n\n";

    /// <summary>
    /// Drops blocks whose text duplicates an earlier one. Defaults to <see langword="true"/>:
    /// the same passage usually reaches the pipeline through more than one source, and paying
    /// the window twice for it wastes context.
    /// </summary>
    public bool Deduplicate { get; set; } = true;

    /// <summary>Optional filter applied before anything else — a relevance threshold, a tenant
    /// check, a document-type allow list.</summary>
    public Func<RetrievalHit, bool>? Include { get; set; }

    internal void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(MaxCharacters);

        if ((DocumentIdSelector is null) != (ChunkPositionSelector is null))
        {
            throw new ArgumentException(
                "DocumentIdSelector and ChunkPositionSelector have to be set together; either both "
                + "name a document and a position, or neither does.",
                nameof(DocumentIdSelector));
        }
    }
}

/// <summary>One citation-numbered block of the assembled context.</summary>
/// <param name="Citation">The number rendered as <c>[1]</c>, starting at 1.</param>
/// <param name="Text">Block text, already merged and possibly truncated.</param>
/// <param name="DocumentId">Document it belongs to, when the options named one.</param>
/// <param name="HitKeys">Every hit folded into this block, best first.</param>
/// <param name="Score">The best score among those hits.</param>
/// <param name="Truncated">Whether the text was cut to fit the budget.</param>
public sealed record ContextBlock(
    int Citation,
    string Text,
    string? DocumentId,
    IReadOnlyList<string> HitKeys,
    double? Score,
    bool Truncated,
    string? Label = null);

/// <summary>
/// A block that is already finished text rather than a retrieval candidate — a wiki summary, a
/// document abstract, a hand-written FAQ answer.
/// </summary>
/// <remarks>
/// These do not belong in the fusion stage: they are written to be read, not ranked against
/// chunks, and they have no chunk identity to fuse on. Pass them here and they are rendered
/// first, ahead of the retrieved blocks.
/// </remarks>
/// <param name="Text">The text, as is.</param>
/// <param name="Label">Optional short tag rendered as <c>[1] (wiki) ...</c>, so the model can
/// tell a summary from a retrieved passage.</param>
/// <param name="HitKeys">Keys the block came from, for citations.</param>
/// <param name="Score">Score to report, when the source produced one.</param>
public sealed record PreparedContextBlock(
    string Text,
    string? Label = null,
    IReadOnlyList<string>? HitKeys = null,
    double? Score = null);

/// <summary>What assembling one context did.</summary>
/// <param name="InputHitCount">Hits received.</param>
/// <param name="FilteredCount">Hits removed by <see cref="ContextAssemblerOptions.Include"/>.</param>
/// <param name="DuplicateCount">Hits dropped as redundant: either their text duplicated an
/// earlier hit, or they carried no text at all.</param>
/// <param name="MergedChunkCount">Hits folded into an adjacent block rather than rendered alone.</param>
/// <param name="DroppedCount">Blocks that did not fit the budget.</param>
/// <param name="TruncatedCount">Blocks cut to fit.</param>
/// <param name="BlockCount">Blocks rendered.</param>
/// <param name="Characters">Length of the rendered text.</param>
/// <param name="EstimatedTokens">Tokenizer estimate, when one was supplied.</param>
public sealed record ContextAssemblerDiagnostics(
    int InputHitCount,
    int FilteredCount,
    int DuplicateCount,
    int MergedChunkCount,
    int DroppedCount,
    int TruncatedCount,
    int BlockCount,
    int Characters,
    int? EstimatedTokens,
    int PreparedBlockCount = 0);

/// <summary>Context ready to be pasted into a prompt, with its citations.</summary>
/// <param name="Text">Rendered blocks, <c>[1] ...</c> separated by the configured separator.</param>
/// <param name="Blocks">The blocks behind that text, for logging or for linking citations back
/// to documents.</param>
/// <param name="Diagnostics">What assembling did.</param>
public sealed record AssembledContext(
    string Text,
    IReadOnlyList<ContextBlock> Blocks,
    ContextAssemblerDiagnostics Diagnostics);

/// <summary>
/// Turns reranked hits into numbered context blocks that fit a budget.
/// </summary>
/// <remarks>
/// <para>
/// This is the step between "we retrieved the right chunks" and "the model can read them":
/// adjacent chunks of one document are joined back into a paragraph, duplicates are dropped, and
/// whatever does not fit the window is cut in relevance order rather than silently truncating
/// the prompt.
/// </para>
/// <para>
/// The output is citation-numbered (<c>[1]</c>, <c>[2]</c>, ...) so the answer can point back at
/// <see cref="ContextBlock.HitKeys"/> — which is what makes a RAG answer checkable instead of
/// merely plausible.
/// </para>
/// </remarks>
public sealed class ContextAssembler
{
    private readonly ContextAssemblerOptions _options;

    /// <summary>Creates an assembler.</summary>
    /// <param name="options">Budget, merging and filtering settings.</param>
    public ContextAssembler(ContextAssemblerOptions? options = null)
    {
        _options = options ?? new ContextAssemblerOptions();
        _options.Validate();
    }

    /// <summary>Assembles the hits into a budgeted, citation-numbered context.</summary>
    /// <param name="hits">Hits in final order, best first.</param>
    /// <param name="preparedBlocks">Already-finished text (wiki pages, summaries, FAQ answers) to
    /// render ahead of the retrieved blocks.</param>
    public AssembledContext Assemble(
        IReadOnlyList<RetrievalHit> hits,
        IReadOnlyList<PreparedContextBlock>? preparedBlocks = null)
    {
        ArgumentNullException.ThrowIfNull(hits);

        int filtered = 0;
        int duplicates = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var kept = new List<RetrievalHit>(hits.Count);

        foreach (RetrievalHit hit in hits)
        {
            if (_options.Include is not null && !_options.Include(hit))
            {
                filtered++;
                continue;
            }

            if (_options.Deduplicate)
            {
                string fingerprint = Normalize(hit.Text);
                if (fingerprint.Length == 0 || !seen.Add(fingerprint))
                {
                    duplicates++;
                    continue;
                }
            }

            kept.Add(hit);
        }

        List<Unit> units = BuildUnits(kept);
        int merged = kept.Count - units.Count;

        var items = new List<RenderItem>((preparedBlocks?.Count ?? 0) + units.Count);
        int prepared = 0;

        if (preparedBlocks is not null)
        {
            foreach (PreparedContextBlock block in preparedBlocks)
            {
                if (string.IsNullOrWhiteSpace(block.Text))
                {
                    continue;
                }

                prepared++;
                items.Add(new RenderItem(block.Text, block.Label, block.HitKeys ?? [], block.Score, DocumentId: null));
            }
        }

        foreach (Unit unit in units)
        {
            items.Add(new RenderItem(unit.Text, Label: null, unit.Keys, unit.Score, unit.DocumentId));
        }

        int remaining = _options.MaxCharacters;
        var blocks = new List<ContextBlock>(items.Count);
        int dropped = 0;
        int truncated = 0;

        foreach (RenderItem item in items)
        {
            // The budget is the rendered length, so the citation prefix, the label and the
            // separator count: otherwise Diagnostics.Characters could quietly exceed the budget.
            int citation = blocks.Count + 1;
            int prefixLength = citation.ToString(System.Globalization.CultureInfo.InvariantCulture).Length + 3
                + (item.Label is null ? 0 : item.Label.Length + 3);
            int separatorLength = blocks.Count == 0 ? 0 : _options.BlockSeparator.Length;
            int available = remaining - prefixLength - separatorLength;

            if (available <= 0)
            {
                dropped++;
                continue;
            }

            string text = item.Text;
            bool wasTruncated = false;

            if (text.Length > available)
            {
                // The first block is cut to fit — dropping the best hit to save room for a worse
                // one would be the wrong trade. Later blocks are skipped, and the loop keeps
                // going so a short block further down still gets in.
                if (blocks.Count == 0)
                {
                    int cut = char.IsHighSurrogate(text[available - 1]) ? available - 1 : available;
                    if (cut <= 0)
                    {
                        dropped++;
                        continue;
                    }

                    text = text[..cut];
                    wasTruncated = true;
                    truncated++;
                }
                else
                {
                    dropped++;
                    continue;
                }
            }

            remaining -= prefixLength + separatorLength + text.Length;

            blocks.Add(new ContextBlock(
                blocks.Count + 1,
                text,
                item.DocumentId,
                item.Keys,
                item.Score,
                wasTruncated,
                item.Label));
        }

        string rendered = string.Join(
            _options.BlockSeparator,
            blocks.Select(block => block.Label is null
                ? $"[{block.Citation}] {block.Text}"
                : $"[{block.Citation}] ({block.Label}) {block.Text}"));

        return new AssembledContext(
            rendered,
            blocks,
            new ContextAssemblerDiagnostics(
                hits.Count,
                filtered,
                duplicates,
                merged,
                dropped,
                truncated,
                blocks.Count,
                rendered.Length,
                _options.TokenCounter?.Invoke(rendered),
                prepared));
    }

    private List<Unit> BuildUnits(List<RetrievalHit> hits)
    {
        if (_options.DocumentIdSelector is null || _options.ChunkPositionSelector is null)
        {
            return [.. hits.Select((hit, order) => new Unit(hit.Text, order, [hit.Key], null, Preferred(hit)))];
        }

        var units = new List<Unit>(hits.Count);
        var grouped = new Dictionary<string, List<(int Order, RetrievalHit Hit, int Position)>>(StringComparer.Ordinal);

        for (int order = 0; order < hits.Count; order++)
        {
            RetrievalHit hit = hits[order];
            string? documentId = _options.DocumentIdSelector(hit);
            int? position = _options.ChunkPositionSelector(hit);

            if (string.IsNullOrEmpty(documentId) || position is null)
            {
                units.Add(new Unit(hit.Text, order, [hit.Key], null, Preferred(hit)));
                continue;
            }

            if (!grouped.TryGetValue(documentId, out List<(int Order, RetrievalHit Hit, int Position)>? members))
            {
                grouped[documentId] = members = [];
            }

            members.Add((order, hit, position.Value));
        }

        foreach (KeyValuePair<string, List<(int Order, RetrievalHit Hit, int Position)>> group in grouped)
        {
            (int Order, RetrievalHit Hit, int Position)[] sorted =
                [.. group.Value.OrderBy(member => member.Position)];

            int start = 0;
            for (int i = 1; i <= sorted.Length; i++)
            {
                bool stillAdjacent = i < sorted.Length && sorted[i].Position == sorted[i - 1].Position + 1;
                if (stillAdjacent)
                {
                    continue;
                }

                units.Add(MergeRun(group.Key, sorted[start..i]));
                start = i;
            }
        }

        units.Sort(static (left, right) => left.Order.CompareTo(right.Order));
        return units;
    }

    private Unit MergeRun(string documentId, (int Order, RetrievalHit Hit, int Position)[] run)
    {
        var keys = new string[run.Length];
        double? best = null;
        int order = int.MaxValue;

        for (int i = 0; i < run.Length; i++)
        {
            keys[i] = run[i].Hit.Key;
            order = Math.Min(order, run[i].Order);

            double? score = Preferred(run[i].Hit);
            if (score is { } value && (best is null || value > best))
            {
                best = value;
            }
        }

        string text = string.Join(_options.ChunkSeparator, run.Select(member => member.Hit.Text));
        return new Unit(text, order, keys, documentId, best);
    }

    private static double? Preferred(RetrievalHit hit) => hit.RerankScore ?? hit.FusionScore ?? hit.SourceScore;

    /// <summary>Whitespace-insensitive fingerprint, so a block that differs only in line breaks
    /// or trailing spaces is still recognised as a duplicate.</summary>
    private static string Normalize(string text)
    {
        char[] buffer = new char[text.Length];
        int length = 0;
        bool pendingSpace = false;

        foreach (char c in text)
        {
            if (char.IsWhiteSpace(c))
            {
                pendingSpace = length > 0;
                continue;
            }

            if (pendingSpace)
            {
                buffer[length++] = ' ';
                pendingSpace = false;
            }

            buffer[length++] = c;
        }

        return new string(buffer[..length]);
    }

    private readonly record struct Unit(
        string Text,
        int Order,
        IReadOnlyList<string> Keys,
        string? DocumentId,
        double? Score);

    /// <summary>One thing to render: a prepared block, or a merged group of hits.</summary>
    private readonly record struct RenderItem(
        string Text,
        string? Label,
        IReadOnlyList<string> Keys,
        double? Score,
        string? DocumentId);
}