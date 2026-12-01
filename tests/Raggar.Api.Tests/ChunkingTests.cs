using Microsoft.Extensions.DataIngestion;
using Raggar.Api.Domain;
using Raggar.Api.Ingestion;
using Raggar.Api.Retrieval;

namespace Raggar.Api.Tests;

public class DocumentChunkerTests
{
    // Word counting keeps the tests about boundaries instead of about the token estimator's
    // accuracy; the estimator has its own test.
    private static DocumentChunker Chunker(int maxTokens, int overlapTokens = 0, int repeatedMinPages = 3) =>
        new(new DocumentChunkerOptions
        {
            MaxTokens = maxTokens,
            OverlapTokens = overlapTokens,
            RepeatedLineMinPages = repeatedMinPages,
            CountTokens = text => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length,
        });

    [Fact]
    public void Paragraphs_are_packed_until_the_budget_is_reached()
    {
        var document = Document(
            Paragraph("one two three", page: 1),
            Paragraph("four five six", page: 1),
            Paragraph("seven eight nine", page: 2));

        var chunks = Chunker(maxTokens: 6).Chunk(document);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("one two three\nfour five six", chunks[0].Text);
        Assert.Equal("seven eight nine", chunks[1].Text);
    }

    [Fact]
    public void A_table_is_emitted_whole_and_alone()
    {
        var document = Document(
            Paragraph("before the table", page: 1),
            Table("| a | b |\n| 1 | 2 |", page: 1),
            Paragraph("after the table", page: 1));

        var chunks = Chunker(maxTokens: 50).Chunk(document);

        Assert.Equal(3, chunks.Count);
        Assert.Equal(ChunkKind.Text, chunks[0].Kind);
        Assert.Equal(ChunkKind.Table, chunks[1].Kind);
        Assert.Equal("| a | b |\n| 1 | 2 |", chunks[1].Text);
        Assert.Equal([0, 1, 2], chunks.Select(chunk => chunk.Position));
    }

    [Fact]
    public void A_table_bigger_than_the_budget_is_still_not_split()
    {
        string wide = string.Join(' ', Enumerable.Repeat("cell", 40));
        var document = Document(Table(wide, page: 3));

        var chunk = Assert.Single(Chunker(maxTokens: 5).Chunk(document));

        Assert.Equal(ChunkKind.Table, chunk.Kind);
        Assert.True(chunk.TokenCount > 5);
        Assert.Equal(40, chunk.Text.Split(' ').Length);
    }

    [Fact]
    public void Running_headers_are_dropped()
    {
        var document = Document(
            Paragraph("内部资料 第 1 页", page: 1),
            Paragraph("real content one", page: 1),
            Paragraph("内部资料 第 1 页", page: 2),
            Paragraph("real content two", page: 2),
            Paragraph("内部资料 第 1 页", page: 3),
            Paragraph("real content three", page: 3));

        var chunks = Chunker(maxTokens: 100).Chunk(document);

        Assert.DoesNotContain("内部资料", string.Join("\n", chunks.Select(chunk => chunk.Text)), StringComparison.Ordinal);
        Assert.Contains("real content three", chunks[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_line_on_fewer_pages_survives()
    {
        var document = Document(
            Paragraph("a line that matters", page: 1),
            Paragraph("a line that matters", page: 2),
            Paragraph("filler", page: 3));

        var chunks = Chunker(maxTokens: 100).Chunk(document);

        Assert.Contains("a line that matters", chunks[0].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void The_heading_breadcrumb_becomes_the_chunk_context()
    {
        var section = new IngestionDocumentSection();
        // A heading sits at the top of the page its section starts on.
        section.Elements.Add(Header("1 工程概况", level: 1, page: 4));
        section.Elements.Add(Paragraph("正文第一段", page: 5));

        var document = new IngestionDocument("doc");
        document.Sections.Add(section);

        var chunk = Assert.Single(Chunker(maxTokens: 100).Chunk(document));

        Assert.Equal("1 工程概况", chunk.Context);
        Assert.Equal(4, chunk.Page);
        Assert.Contains("正文第一段", chunk.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void Overlap_is_added_when_a_split_is_forced()
    {
        var document = Document(
            Paragraph("aa bb cc", page: 1),
            Paragraph("dd ee ff", page: 1));

        var chunks = Chunker(maxTokens: 3, overlapTokens: 1).Chunk(document);

        Assert.Equal(2, chunks.Count);
        Assert.Equal("aa bb cc", chunks[0].Text);
        Assert.StartsWith("cc", chunks[1].Text, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_document_produces_no_chunks()
    {
        Assert.Empty(Chunker(maxTokens: 10).Chunk(new IngestionDocument("empty")));
    }

    [Fact]
    public void Search_terms_carry_the_heading_as_well_as_the_body()
    {
        var section = new IngestionDocumentSection();
        section.Elements.Add(Header("含水率", level: 1, page: 2));
        section.Elements.Add(Paragraph("sample value 15.8", page: 2));

        var document = new IngestionDocument("doc");
        document.Sections.Add(section);

        var chunk = Assert.Single(Chunker(maxTokens: 100).Chunk(document));

        Assert.Contains("含水 水率", chunk.SearchTerms, StringComparison.Ordinal);
        Assert.Contains("sample", chunk.SearchTerms, StringComparison.Ordinal);
    }

    private static IngestionDocument Document(params IngestionDocumentElement[] elements)
    {
        var section = new IngestionDocumentSection();
        foreach (var element in elements)
        {
            section.Elements.Add(element);
        }

        var document = new IngestionDocument("doc");
        document.Sections.Add(section);
        return document;
    }

    private static IngestionDocumentParagraph Paragraph(string text, int page) =>
        new(text) { PageNumber = page };

    private static IngestionDocumentTable Table(string markdown, int page) =>
        new(markdown, new IngestionDocumentElement?[1, 1]) { PageNumber = page };

    private static IngestionDocumentHeader Header(string text, int level, int page) =>
        new(text) { Level = level, PageNumber = page };
}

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
}

public class TokenEstimatorTests
{
    [Fact]
    public void Chinese_costs_about_one_token_per_character()
    {
        Assert.Equal(4, TokenEstimator.Count("含水率试"));
    }

    [Fact]
    public void Latin_costs_about_one_token_per_four_characters()
    {
        Assert.Equal(2, TokenEstimator.Count("abcdefgh"));
        Assert.Equal(3, TokenEstimator.Count("abcdefghi"));
    }

    [Fact]
    public void Mixed_text_adds_both_estimates()
    {
        // 3 CJK characters + 8 latin characters (2 tokens).
        Assert.Equal(5, TokenEstimator.Count("含水率abcdefgh"));
    }

    [Fact]
    public void Empty_text_is_zero()
    {
        Assert.Equal(0, TokenEstimator.Count(null));
        Assert.Equal(0, TokenEstimator.Count(string.Empty));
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
