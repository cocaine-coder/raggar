namespace Raggar.DataIngestion.Chunking;

/// <summary>One chunk, before it is embedded and written.</summary>
/// <remarks>
/// Deliberately carries no search-index terms: how text is analysed for a keyword index is the
/// storage layer's decision (CJK bigrams for one backend, a parser extension for another), not the
/// chunker's. The platform composes whatever its index needs from <see cref="Context"/> and
/// <see cref="Text"/>.
/// </remarks>
public sealed record ChunkDraft(
    int Position,
    ChunkKind Kind,
    string Text,
    string? Context,
    int? Page,
    int TokenCount);