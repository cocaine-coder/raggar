namespace Raggar.Api.Retrieval;

/// <summary>How keyword recall is executed.</summary>
public enum KeywordBackend
{
    /// <summary>
    /// Character bigrams written by the application into <c>chunks.search_terms</c>, indexed as a
    /// generated <c>tsv</c> with GIN. Needs no extension and behaves identically everywhere.
    /// </summary>
    TsVector,

    /// <summary>
    /// PGroonga's own index over <c>chunks.text</c>. Segments Chinese with no preprocessing, at the
    /// cost of a heavier index and an extension the server must provide.
    /// </summary>
    PgRoonga,
}

/// <summary>Search tuning that is not per-space.</summary>
public sealed class SearchOptions
{
    public const string SectionName = "Search";

    /// <summary>Which keyword backend to use. Defaults to <see cref="KeywordBackend.PgRoonga"/>.</summary>
    /// <remarks>
    /// Validated at startup against what the server actually has: asking for PGroonga on a server
    /// without the extension fails immediately, instead of silently returning worse results than
    /// the other backend would have.
    /// </remarks>
    public KeywordBackend KeywordBackend { get; set; } = KeywordBackend.PgRoonga;
}