namespace Raggar.DataIngestion.Chunking;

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

    /// <summary>
    /// Separator hierarchy for a single line that exceeds the budget on its own, strongest first.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Line boundaries are handled before this list is consulted; these separators only fire inside
    /// one oversized line. Each is tried in order, and a piece still over budget after a split is
    /// handed to the next weaker separator. The separator stays attached to the piece before it, so
    /// a sentence keeps its full stop. When nothing splits, a proportional character cut is the last
    /// resort — an oversized chunk is never emitted.
    /// </para>
    /// <para>
    /// The defaults cover CJK and Latin sentence and clause boundaries. A Latin full stop also
    /// occurs inside decimals and version numbers; that is the accepted trade-off of separator
    /// splitting, and it only fires on lines that would otherwise overflow the embedding context.
    /// </para>
    /// </remarks>
    public IReadOnlyList<string> Separators { get; set; } =
        ["。", "！", "？", "；", ".", "!", "?", ";", "，", "、", ",", " "];
}