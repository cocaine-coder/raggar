namespace Raggar.Retrieval.Tests;

public class ContextAssemblerTests
{
    [Fact]
    public void Renders_citation_numbered_blocks_in_relevance_order()
    {
        var assembler = new ContextAssembler();

        AssembledContext context = assembler.Assemble([Hit("a", "Alpha"), Hit("b", "Beta"), Hit("c", "Gamma")]);

        Assert.Equal("[1] Alpha\n\n[2] Beta\n\n[3] Gamma", context.Text);
        Assert.Equal(new[] { 1, 2, 3 }, context.Blocks.Select(block => block.Citation).ToArray());
        Assert.Equal(new[] { "a", "b", "c" }, context.Blocks.Select(block => block.HitKeys[0]).ToArray());
        Assert.Equal(3, context.Diagnostics.BlockCount);
    }

    [Fact]
    public void Drops_duplicate_text_ignoring_whitespace()
    {
        AssembledContext context = new ContextAssembler().Assemble(
            [Hit("a", "hello   world"), Hit("b", "hello\n world"), Hit("c", "other")]);

        Assert.Equal(2, context.Blocks.Count);
        Assert.Equal(1, context.Diagnostics.DuplicateCount);
        Assert.Equal("a", context.Blocks[0].HitKeys[0]);   // the first occurrence wins
    }

    [Fact]
    public void Merges_adjacent_chunks_of_the_same_document()
    {
        var options = new ContextAssemblerOptions
        {
            DocumentIdSelector = hit => Chunk(hit).DocumentId,
            ChunkPositionSelector = hit => Chunk(hit).Position,
        };

        AssembledContext context = new ContextAssembler(options).Assemble(
        [
            Hit("d0", "part 0", "doc", 0, rerank: 0.90),
            Hit("d1", "part 1", "doc", 1, rerank: 0.80),
            Hit("d2", "part 2", "doc", 2, rerank: 0.70),
            Hit("e0", "other", "other-doc", 0, rerank: 0.60),
        ]);

        Assert.Equal(2, context.Blocks.Count);
        Assert.Equal("[1] part 0\npart 1\npart 2", context.Text.Split("\n\n[2]")[0]);
        Assert.Equal(new[] { "d0", "d1", "d2" }, context.Blocks[0].HitKeys.ToArray());
        Assert.Equal("doc", context.Blocks[0].DocumentId);
        Assert.Equal(0.90, context.Blocks[0].Score!.Value, 12);   // best of the merged hits
        Assert.Equal(2, context.Diagnostics.MergedChunkCount);
        Assert.Equal("other", context.Blocks[1].Text);
    }

    [Fact]
    public void Does_not_merge_gaps_or_different_documents()
    {
        var options = new ContextAssemblerOptions
        {
            DocumentIdSelector = hit => Chunk(hit).DocumentId,
            ChunkPositionSelector = hit => Chunk(hit).Position,
        };

        AssembledContext context = new ContextAssembler(options).Assemble(
        [
            Hit("a", "A", "doc", 0),
            Hit("b", "B", "doc", 3),      // gap
            Hit("c", "C", "other", 1),    // different document
        ]);

        Assert.Equal(3, context.Blocks.Count);
        Assert.Equal(0, context.Diagnostics.MergedChunkCount);
    }

    [Fact]
    public void Budget_skips_an_oversized_block_but_still_fits_a_later_small_one()
    {
        var options = new ContextAssemblerOptions { MaxCharacters = 30 };

        AssembledContext context = new ContextAssembler(options).Assemble(
        [
            Hit("a", new string('a', 10)),
            Hit("b", new string('b', 100)),
            Hit("c", new string('c', 5)),
        ]);

        Assert.Equal(2, context.Blocks.Count);
        Assert.Equal(1, context.Diagnostics.DroppedCount);
        Assert.Equal("c", context.Blocks[1].HitKeys[0]);

        // The budget is the rendered length: prefixes and separators were paid for too.
        Assert.Equal(25, context.Diagnostics.Characters);
        Assert.True(context.Diagnostics.Characters <= options.MaxCharacters);
    }

    [Fact]
    public void First_block_is_truncated_rather_than_dropped_to_keep_the_best_hit()
    {
        var options = new ContextAssemblerOptions { MaxCharacters = 10 };

        AssembledContext context = new ContextAssembler(options).Assemble([Hit("a", new string('x', 50))]);

        ContextBlock block = Assert.Single(context.Blocks);
        Assert.True(block.Truncated);
        Assert.Equal(6, block.Text.Length);          // 10 - "[1] ".Length
        Assert.Equal(1, context.Diagnostics.TruncatedCount);
        Assert.Equal(10, context.Diagnostics.Characters);
    }

    [Fact]
    public void Include_predicate_filters_before_anything_else()
    {
        var options = new ContextAssemblerOptions { Include = hit => hit.RerankScore > 0.5 };

        AssembledContext context = new ContextAssembler(options).Assemble(
            [Hit("a", "kept", rerank: 0.9), Hit("b", "dropped", rerank: 0.1)]);

        Assert.Equal("kept", Assert.Single(context.Blocks).Text);
        Assert.Equal(1, context.Diagnostics.FilteredCount);
    }

    [Fact]
    public void Token_counter_only_feeds_diagnostics()
    {
        var options = new ContextAssemblerOptions
        {
            MaxCharacters = 100,
            TokenCounter = text => text.Length / 4,
        };

        AssembledContext context = new ContextAssembler(options).Assemble([Hit("a", new string('x', 40))]);

        Assert.Equal(context.Diagnostics.Characters / 4, context.Diagnostics.EstimatedTokens);
        Assert.Equal(44, context.Diagnostics.Characters);   // budget stayed in characters
    }

    [Fact]
    public void Prepared_blocks_render_ahead_of_retrieved_hits_with_their_label()
    {
        var assembler = new ContextAssembler(new ContextAssemblerOptions { MaxCharacters = 200 });

        AssembledContext context = assembler.Assemble(
            [Hit("h1", "retrieved text")],
            [new PreparedContextBlock("这是 wiki 摘要。", Label: "wiki", HitKeys: ["wiki-1"])]);

        Assert.Equal("[1] (wiki) 这是 wiki 摘要。\n\n[2] retrieved text", context.Text);
        Assert.Equal("wiki", context.Blocks[0].Label);
        Assert.Equal(new[] { "wiki-1" }, context.Blocks[0].HitKeys.ToArray());
        Assert.Null(context.Blocks[1].Label);
        Assert.Equal(1, context.Diagnostics.PreparedBlockCount);
    }

    [Fact]
    public void Prepared_blocks_share_the_same_budget()
    {
        // "[1] " (4) + "(wiki) " (7) = 11 of the 40, leaving 29 for the text.
        var assembler = new ContextAssembler(new ContextAssemblerOptions { MaxCharacters = 40 });

        AssembledContext context = assembler.Assemble(
            [Hit("h1", "retrieved")],
            [
                new PreparedContextBlock(new string('x', 30), Label: "wiki"),
                new PreparedContextBlock(new string('y', 30), Label: "wiki"),
            ]);

        ContextBlock only = Assert.Single(context.Blocks);
        Assert.True(only.Truncated);
        Assert.Equal(29, only.Text.Length);
        Assert.Equal(2, context.Diagnostics.PreparedBlockCount);   // both were supplied
        Assert.Equal(2, context.Diagnostics.DroppedCount);         // the second and the hit
        Assert.Equal(1, context.Diagnostics.TruncatedCount);
        Assert.Equal(40, context.Diagnostics.Characters);
    }

    [Fact]
    public void Empty_input_produces_an_empty_context()
    {
        AssembledContext context = new ContextAssembler().Assemble([]);

        Assert.Equal("", context.Text);
        Assert.Empty(context.Blocks);
        Assert.Equal(0, context.Diagnostics.BlockCount);
    }

    [Fact]
    public void Rejects_inconsistent_options()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ContextAssembler(new ContextAssemblerOptions { MaxCharacters = 0 }));

        // A document without a position cannot be merged, so half the pair is an error.
        Assert.Throws<ArgumentException>(
            () => new ContextAssembler(new ContextAssemblerOptions { DocumentIdSelector = _ => "doc" }));
    }

    // ---- helpers -----------------------------------------------------------------------

    private sealed record ChunkReference(string DocumentId, int Position);

    private static ChunkReference Chunk(RetrievalHit hit) => (ChunkReference)hit.Payload!;

    private static RetrievalHit Hit(
        string key,
        string text,
        string? documentId = null,
        int position = 0,
        double? rerank = null) =>
        new(key, text, new ChunkReference(documentId ?? key, position), SourceScore: null, FusionScore: null, RerankScore: rerank);
}