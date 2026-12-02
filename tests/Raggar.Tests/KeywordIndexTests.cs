using Microsoft.Extensions.DataIngestion;
using Raggar.DataIngestion.Chunking;
using Raggar.Ingestion;
using Raggar.Retrieval;

namespace Raggar.Tests;

/// <summary>
/// Keyword-index preparation: the platform's own concern, composed from the chunker's output.
/// </summary>
/// <remarks>
/// The chunker package deliberately carries no search terms — how text is analysed for a keyword
/// index is the storage layer's decision. These tests cover the platform side of that boundary.
/// </remarks>
public class SearchTermsTests
{
    [Fact]
    public void Chinese_text_becomes_overlapping_bigrams()
    {
        Assert.Equal("含水 水率 率试 试验", SearchTerms.Build("含水率试验"));
    }

    [Fact]
    public void Latin_words_are_lower_cased_and_split_on_punctuation()
    {
        Assert.Equal("water content", SearchTerms.Build("Water, CONTENT!"));
    }

    [Fact]
    public void Scripts_do_not_bleed_into_each_other()
    {
        Assert.Equal("含水 water", SearchTerms.Build("含水water"));
    }

    [Fact]
    public void Single_letters_and_symbols_are_dropped()
    {
        Assert.Equal(string.Empty, SearchTerms.Build("a - | # 1"));
    }

    [Fact]
    public void Empty_text_produces_no_terms()
    {
        Assert.Equal(string.Empty, SearchTerms.Build(null));
        Assert.Equal(string.Empty, SearchTerms.Build("   "));
    }

    [Fact]
    public void The_ingestion_composes_terms_from_heading_and_body()
    {
        // The wiring contract IngestionRunner relies on: the breadcrumb travels in Context, the
        // body in Text, and the index terms are built from both — so a table's thin text is still
        // findable by the title above it.
        var section = new IngestionDocumentSection();
        section.Elements.Add(new IngestionDocumentHeader("含水率") { Level = 1, PageNumber = 2 });
        section.Elements.Add(new IngestionDocumentParagraph("sample value 15.8") { PageNumber = 2 });

        var document = new IngestionDocument("doc");
        document.Sections.Add(section);

        var chunk = Assert.Single(
            new DocumentChunker(new DocumentChunkerOptions { MaxTokens = 100 }).Chunk(document));

        string terms = SearchTerms.Build($"{chunk.Context} {chunk.Text}");

        Assert.Contains("含水 水率", terms, StringComparison.Ordinal);
        Assert.Contains("sample", terms, StringComparison.Ordinal);
    }
}

public class KeywordQueryTests
{
    [Fact]
    public void The_tsvector_query_or_joins_bigrams()
    {
        Assert.Equal("含水 | 水率", KeywordQuery.ToTsQuery("含水率"));
    }

    [Fact]
    public void The_groonga_query_or_joins_raw_terms()
    {
        // PGroonga segments Chinese itself, so no bigrams are needed here.
        Assert.Equal("\"含水率\" OR \"试验\"", KeywordQuery.ToGroongaQuery("含水率 试验"));
    }

    [Fact]
    public void Groonga_terms_cannot_inject_operators()
    {
        // Quotes and backslashes are stripped and every term is quoted, so an "OR" typed by the
        // user becomes a literal term instead of an operator.
        Assert.Equal("\"a\" OR \"OR\" OR \"b\"", KeywordQuery.ToGroongaQuery("a\" OR b\\"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("!?")]
    public void Queries_without_terms_produce_no_query(string query)
    {
        Assert.Null(KeywordQuery.ToTsQuery(query));
        Assert.Null(KeywordQuery.ToGroongaQuery(query));
    }
}