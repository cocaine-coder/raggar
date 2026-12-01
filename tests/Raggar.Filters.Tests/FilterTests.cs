namespace Raggar.Filters.Tests;

public class FilterTests
{
    [Fact]
    public void ForTenant_limits_to_the_tenant_and_the_allowed_spaces()
    {
        Func<Doc, bool> match = Predicate(Filter.ForTenant("acme", ["space-a", "space-b"]));

        Assert.True(match(new Doc("acme", "space-a", 1, Kind.Text, null)));
        Assert.True(match(new Doc("acme", "space-b", 1, Kind.Text, null)));
        Assert.False(match(new Doc("acme", "space-c", 1, Kind.Text, null)));
        Assert.False(match(new Doc("globex", "space-a", 1, Kind.Text, null)));
    }

    [Fact]
    public void ForTenant_without_spaces_allows_every_space_of_that_tenant()
    {
        Func<Doc, bool> match = Predicate(Filter.ForTenant("acme"));

        Assert.True(match(new Doc("acme", "anything", 1, Kind.Text, null)));
        Assert.False(match(new Doc("globex", "anything", 1, Kind.Text, null)));
    }

    [Fact]
    public void An_empty_space_list_matches_nothing_instead_of_throwing()
    {
        // Fail-closed: a caller with no spaces gets no rows, not all of them.
        Func<Doc, bool> match = Predicate(Filter.ForTenant("acme", []));

        Assert.False(match(new Doc("acme", "space-a", 1, Kind.Text, null)));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(3, false)]
    public void Comparison_operators_reach_the_member(int page, bool expected)
    {
        Func<Doc, bool> match = Predicate(Filter.GreaterThan("page", 3));

        Assert.Equal(expected, match(new Doc("acme", "s", page, Kind.Text, null)));
    }

    [Fact]
    public void In_and_NotIn_accept_enums_as_their_wire_names()
    {
        Func<Doc, bool> policy = Predicate(Filter.In("kind", "Policy"));
        Func<Doc, bool> notPolicy = Predicate(Filter.NotIn("kind", "Policy"));

        Assert.True(policy(new Doc("t", "s", 1, Kind.Policy, null)));
        Assert.False(policy(new Doc("t", "s", 1, Kind.Text, null)));
        Assert.True(notPolicy(new Doc("t", "s", 1, Kind.Text, null)));
    }

    [Fact]
    public void Nested_groups_and_negation_work()
    {
        Filter filter = Filter.And(
            Filter.Eq("tenant_id", "acme"),
            Filter.Or(
                Filter.GreaterThanOrEqual("page", 10),
                Filter.And(Filter.Eq("kind", "Policy"), Filter.LessThan("page", 2))),
            Filter.Not(Filter.Eq("space_id", "blocked")));

        Assert.True(Predicate(filter)(new Doc("acme", "s", 12, Kind.Text, null)));
        Assert.True(Predicate(filter)(new Doc("acme", "s", 1, Kind.Policy, null)));
        Assert.False(Predicate(filter)(new Doc("acme", "s", 5, Kind.Policy, null)));   // policy but page >= 2
        Assert.False(Predicate(filter)(new Doc("acme", "blocked", 12, Kind.Text, null)));
    }

    [Fact]
    public void An_unmapped_field_says_how_to_map_it()
    {
        var renderer = new ExpressionFilterRenderer<Doc>().Map("tenant_id", d => d.TenantId);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => Filter.Eq("space_id", "x").Render(renderer));

        Assert.Contains("Map(\"space_id\"", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_null_against_a_non_nullable_member_fails_loudly()
    {
        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => Predicate(Filter.Eq("page", null)));

        Assert.Contains("non-nullable", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_nullable_member_accepts_null()
    {
        Assert.True(Predicate(Filter.Eq("revision", null))(new Doc("t", "s", 1, Kind.Text, null)));
        Assert.False(Predicate(Filter.Eq("revision", null))(new Doc("t", "s", 1, Kind.Text, 2)));
    }

    [Fact]
    public void Wrong_comparison_arity_is_rejected_before_rendering()
    {
        var malformed = new ComparisonFilter("page", FilterOperator.Equal, [1, 2]);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => malformed.Render(Renderer()));

        Assert.Contains("exactly one value", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_renderer_can_be_reused_and_parameters_do_not_leak_between_queries()
    {
        ExpressionFilterRenderer<Doc> renderer = Renderer();

        Func<Doc, bool> acme = Filter.ForTenant("acme", ["s1"]).Render(renderer).Compile();
        Func<Doc, bool> globex = Filter.ForTenant("globex", ["s1"]).Render(renderer).Compile();

        Assert.True(acme(new Doc("acme", "s1", 1, Kind.Text, null)));
        Assert.False(acme(new Doc("globex", "s1", 1, Kind.Text, null)));
        Assert.True(globex(new Doc("globex", "s1", 1, Kind.Text, null)));
    }

    // ---- helpers -----------------------------------------------------------------------

    private enum Kind
    {
        Text,
        Policy,
    }

    private sealed record Doc(string TenantId, string SpaceId, int Page, Kind Kind, int? Revision);

    private static ExpressionFilterRenderer<Doc> Renderer() =>
        new ExpressionFilterRenderer<Doc>()
            .Map("tenant_id", doc => doc.TenantId)
            .Map("space_id", doc => doc.SpaceId)
            .Map("page", doc => doc.Page)
            .Map("kind", doc => doc.Kind)
            .Map("revision", doc => doc.Revision);

    private static Func<Doc, bool> Predicate(Filter filter) => filter.Render(Renderer()).Compile();
}

internal static class FilterTestExtensions
{
    /// <summary>Keeps the nested-group test readable without a second filter shape.</summary>
    public static Filter WhereNothing(this Filter filter) => Filter.Not(filter);
}