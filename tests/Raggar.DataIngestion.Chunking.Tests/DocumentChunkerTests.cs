using Microsoft.Extensions.DataIngestion;

namespace Raggar.DataIngestion.Chunking.Tests;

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

/// <summary>
/// The separator hierarchy: a single line over budget must never produce an oversized chunk.
/// </summary>
public class SeparatorHierarchyTests
{
    [Fact]
    public void An_oversized_CJK_line_is_broken_at_sentence_boundaries()
    {
        // Six sentences of six CJK characters; the default estimator counts one token per character.
        string line = string.Concat(Enumerable.Repeat("含水率试验。", 6));
        var document = Document(Paragraph(line, page: 1));

        var chunks = new DocumentChunker(new DocumentChunkerOptions { MaxTokens = 10, OverlapTokens = 0 })
            .Chunk(document);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= 10));
        // The full stop travels with the sentence before it.
        Assert.All(chunks, chunk => Assert.EndsWith("。", chunk.Text, StringComparison.Ordinal));
        Assert.Equal(line, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void An_oversized_Latin_line_is_broken_at_sentence_boundaries()
    {
        const string line = "alpha beta gamma. delta epsilon zeta. eta theta iota. kappa lambda mu.";
        var chunker = new DocumentChunker(new DocumentChunkerOptions
        {
            MaxTokens = 5,
            OverlapTokens = 0,
            CountTokens = text => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length,
        });

        var chunks = chunker.Chunk(Document(Paragraph(line, page: 1)));

        Assert.True(chunks.Count >= 2);
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= 5));
        Assert.Equal(line, string.Join(" ", chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_line_no_separator_divides_is_cut_to_budget_without_losing_text()
    {
        string line = new('x', 100);
        var document = Document(Paragraph(line, page: 1));

        var chunks = new DocumentChunker(new DocumentChunkerOptions { MaxTokens = 10, OverlapTokens = 0 })
            .Chunk(document);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= 10));
        Assert.Equal(line, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void Custom_separators_are_honoured()
    {
        const string line = "aa|bb|cc|dd";
        var chunker = new DocumentChunker(new DocumentChunkerOptions
        {
            MaxTokens = 4,
            OverlapTokens = 0,
            Separators = ["|"],
            CountTokens = text => text.Length,
        });

        var chunks = chunker.Chunk(Document(Paragraph(line, page: 1)));

        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= 4));
        Assert.Equal(line, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_weaker_separator_finishes_what_a_stronger_one_started()
    {
        // One sentence far over budget, then a normal one: the comma hierarchy must catch the long
        // sentence after the full-stop split leaves it still oversized.
        string longSentence = string.Concat(Enumerable.Repeat("含水率，", 8)) + "结束。";
        string line = longSentence + "短句子。";
        var document = Document(Paragraph(line, page: 1));

        var chunks = new DocumentChunker(new DocumentChunkerOptions { MaxTokens = 10, OverlapTokens = 0 })
            .Chunk(document);

        Assert.All(chunks, chunk => Assert.True(chunk.TokenCount <= 10));
        Assert.Equal(line, string.Concat(chunks.Select(chunk => chunk.Text)));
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