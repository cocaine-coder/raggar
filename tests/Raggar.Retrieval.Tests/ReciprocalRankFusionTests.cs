namespace Raggar.Retrieval.Tests;

public class ReciprocalRankFusionTests
{
    [Fact]
    public void Fuses_by_position_and_sums_candidates_that_appear_in_both_lists()
    {
        string[] vector = ["a", "b", "c"];
        string[] keyword = ["b", "d", "a"];

        IReadOnlyList<FusedCandidate<string>> fused =
            ReciprocalRankFusion.Fuse([vector, keyword], item => item);

        // b wins on 1/62 + 1/61 even though it never ranks first twice.
        Assert.Equal(new[] { "b", "a", "d", "c" }, fused.Select(f => f.Item).ToArray());
        Assert.Equal((1d / 62) + (1d / 61), fused[0].Score, 12);
        Assert.Equal((1d / 61) + (1d / 63), fused[1].Score, 12);
        Assert.Equal(1d / 62, fused[2].Score, 12);

        Assert.Equal(1, fused[0].BestRank);
        Assert.Equal(2, fused[0].ListCount);
        Assert.Equal(1, fused[3].ListCount);
    }

    [Fact]
    public void Identifies_candidates_by_key_not_by_reference()
    {
        Chunk first = new("chunk-1", "text from the vector search");
        Chunk second = new("chunk-1", "text from the keyword search");

        IReadOnlyList<FusedCandidate<Chunk>> fused =
            ReciprocalRankFusion.Fuse<Chunk, string>([[first], [second]], chunk => chunk.Id);

        FusedCandidate<Chunk> only = Assert.Single(fused);
        Assert.Same(first, only.Item);       // first list it appeared in wins
        Assert.Equal(2, only.ListCount);
        Assert.Equal((1d / 61) * 2, only.Score, 12);
    }

    [Fact]
    public void Larger_k_flattens_the_advantage_of_the_top_rank()
    {
        string[] left = ["a", "b"];
        string[] right = ["b"];

        var sharp = ReciprocalRankFusion.Fuse([left, right], x => x, k: 1);
        var flat = ReciprocalRankFusion.Fuse([left, right], x => x, k: 1000);

        double sharpB = 1d / 3 + 1d / 2;      // 0.8333
        double sharpA = 1d / 2;               // 0.5
        double flatB = 1d / 1002 + 1d / 1001; // ~0.0019970
        double flatA = 1d / 1001;             // ~0.0009990

        Assert.Equal(sharpB, sharp.Single(f => f.Item == "b").Score, 12);
        Assert.Equal(sharpA, sharp.Single(f => f.Item == "a").Score, 12);
        Assert.Equal(flatB, flat.Single(f => f.Item == "b").Score, 12);
        Assert.Equal(flatA, flat.Single(f => f.Item == "a").Score, 12);

        // With k = 1 the shared candidate dominates; with a large k the gap narrows.
        Assert.True(sharpB / sharpA > 1.6);
        Assert.True(flatB / flatA < 2.01);
    }

    [Fact]
    public void Weights_let_one_list_outvote_the_other()
    {
        string[] vector = ["a", "b"];
        string[] keyword = ["b", "a"];

        var equal = ReciprocalRankFusion.Fuse([vector, keyword], x => x);
        Assert.Equal("a", equal[0].Item);      // tied score, better best-rank wins

        var keywordHeavy = ReciprocalRankFusion.Fuse([vector, keyword], x => x, weights: [1, 4]);
        Assert.Equal("b", keywordHeavy[0].Item);
    }

    [Fact]
    public void A_zero_weight_drops_a_list()
    {
        string[] vector = ["a", "b"];
        string[] keyword = ["b"];

        IReadOnlyList<FusedCandidate<string>> fused =
            ReciprocalRankFusion.Fuse([vector, keyword], x => x, weights: [0, 1]);

        FusedCandidate<string> only = Assert.Single(fused);
        Assert.Equal("b", only.Item);
        Assert.Equal(1d / 61, only.Score, 12);
    }

    [Fact]
    public void TopN_truncates_after_fusing()
    {
        string[] left = ["a", "b", "c", "d"];

        IReadOnlyList<FusedCandidate<string>> fused =
            ReciprocalRankFusion.Fuse([left], x => x, topN: 2);

        Assert.Equal(new[] { "a", "b" }, fused.Select(f => f.Item).ToArray());
    }

    [Fact]
    public void Equal_scores_break_by_first_appearance()
    {
        // Both rank first, in one list each: the fused scores are identical, so the only
        // thing that can order them is where they were first seen.
        IReadOnlyList<FusedCandidate<string>> fused =
            ReciprocalRankFusion.Fuse([["a"], ["b"]], x => x);

        Assert.Equal(new[] { "a", "b" }, fused.Select(f => f.Item).ToArray());
        Assert.Equal(fused[0].Score, fused[1].Score, 12);
        Assert.Equal(1, fused[0].BestRank);
        Assert.Equal(1, fused[1].BestRank);
    }

    [Fact]
    public void Empty_and_null_lists_are_tolerated()
    {
        IReadOnlyList<FusedCandidate<string>> fused =
            ReciprocalRankFusion.Fuse<string, string>([[/* empty */], [], ["a"]], x => x);

        Assert.Equal("a", Assert.Single(fused).Item);

        Assert.Empty(ReciprocalRankFusion.Fuse<string, string>([], x => x));
    }

    [Fact]
    public void Rejects_invalid_arguments()
    {
        string[] list = ["a"];

        Assert.Throws<ArgumentOutOfRangeException>(
            () => ReciprocalRankFusion.Fuse([list], x => x, k: 0));

        Assert.Throws<ArgumentException>(
            () => ReciprocalRankFusion.Fuse([list, list], x => x, weights: [1]));

        Assert.Throws<ArgumentNullException>(
            () => ReciprocalRankFusion.Fuse<string, string>(null!, x => x));
    }

    private sealed record Chunk(string Id, string Text);
}