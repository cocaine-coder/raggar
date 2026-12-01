namespace Raggar.Filters;

/// <summary>How a <see cref="ComparisonFilter"/> compares.</summary>
public enum FilterOperator
{
    /// <summary>Field equals the value.</summary>
    Equal,

    /// <summary>Field differs from the value.</summary>
    NotEqual,

    /// <summary>Field is one of the values.</summary>
    In,

    /// <summary>Field is none of the values.</summary>
    NotIn,

    /// <summary>Field is greater than the value.</summary>
    GreaterThan,

    /// <summary>Field is greater than or equal to the value.</summary>
    GreaterThanOrEqual,

    /// <summary>Field is less than the value.</summary>
    LessThan,

    /// <summary>Field is less than or equal to the value.</summary>
    LessThanOrEqual,
}

/// <summary>How the children of a <see cref="GroupFilter"/> combine.</summary>
public enum FilterComposition
{
    /// <summary>All children must match.</summary>
    And,

    /// <summary>Any child may match.</summary>
    Or,

    /// <summary>The single child must not match.</summary>
    Not,
}

/// <summary>
/// A record filter expressed as data rather than as a backend-specific query.
/// </summary>
/// <remarks>
/// <para>
/// The same filter has to reach a vector store, a keyword index and a permission check; writing it
/// three times in three dialects is how a tenant leaks data. Build it once with
/// <see cref="And"/>/<see cref="Eq"/> and render it per backend — see
/// <see cref="ExpressionFilterRenderer{TRecord}"/> for the LINQ form that
/// <c>VectorSearchOptions&lt;TRecord&gt;.Filter</c> wants.
/// </para>
/// <para>
/// Field names are the storage names (<c>tenant_id</c>, not <c>TenantId</c>); the renderer maps
/// them to members.
/// </para>
/// </remarks>
public abstract record Filter
{
    /// <summary>Field equals <paramref name="value"/>.</summary>
    /// <param name="field">Storage field name, for example <c>tenant_id</c>.</param>
    /// <param name="value">Value to compare against.</param>
    public static Filter Eq(string field, object? value) =>
        new ComparisonFilter(field, FilterOperator.Equal, [value]);

    /// <summary>Field differs from <paramref name="value"/>. Beware: records missing the field
    /// behave differently per backend, which is why access control is usually written as
    /// <see cref="In"/> of the allowed values instead.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="value">Value to compare against.</param>
    public static Filter Ne(string field, object? value) =>
        new ComparisonFilter(field, FilterOperator.NotEqual, [value]);

    /// <summary>Field is one of <paramref name="values"/>.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="values">Accepted values; an empty list matches nothing (fail-closed, which
    /// is what an access-control filter wants).</param>
    public static Filter In(string field, params object?[] values) =>
        new ComparisonFilter(field, FilterOperator.In, values);

    /// <summary>Field is none of <paramref name="values"/>.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="values">Rejected values.</param>
    public static Filter NotIn(string field, params object?[] values) =>
        new ComparisonFilter(field, FilterOperator.NotIn, values);

    /// <summary>Field is greater than <paramref name="value"/>.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="value">Exclusive lower bound.</param>
    public static Filter GreaterThan(string field, object? value) =>
        new ComparisonFilter(field, FilterOperator.GreaterThan, [value]);

    /// <summary>Field is greater than or equal to <paramref name="value"/>.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="value">Inclusive lower bound.</param>
    public static Filter GreaterThanOrEqual(string field, object? value) =>
        new ComparisonFilter(field, FilterOperator.GreaterThanOrEqual, [value]);

    /// <summary>Field is less than <paramref name="value"/>.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="value">Exclusive upper bound.</param>
    public static Filter LessThan(string field, object? value) =>
        new ComparisonFilter(field, FilterOperator.LessThan, [value]);

    /// <summary>Field is less than or equal to <paramref name="value"/>.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="value">Inclusive upper bound.</param>
    public static Filter LessThanOrEqual(string field, object? value) =>
        new ComparisonFilter(field, FilterOperator.LessThanOrEqual, [value]);

    /// <summary>All filters must match.</summary>
    /// <param name="filters">Children; a single child is returned unwrapped.</param>
    public static Filter And(params Filter[] filters) => Group(FilterComposition.And, filters);

    /// <summary>Any filter may match.</summary>
    /// <param name="filters">Children; a single child is returned unwrapped.</param>
    public static Filter Or(params Filter[] filters) => Group(FilterComposition.Or, filters);

    /// <summary>Negates a filter.</summary>
    /// <param name="filter">The filter to negate.</param>
    public static Filter Not(Filter filter)
    {
        ArgumentNullException.ThrowIfNull(filter);
        return new GroupFilter(FilterComposition.Not, [filter]);
    }

    /// <summary>
    /// The scope every retrieval query of a tenant needs: its own records, optionally narrowed to
    /// a set of knowledge spaces.
    /// </summary>
    /// <param name="tenantId">Tenant the caller belongs to.</param>
    /// <param name="spaceIds">Spaces the caller may search; <see langword="null"/> means every
    /// space of the tenant, an empty list means none.</param>
    /// <param name="tenantField">Storage name of the tenant column.</param>
    /// <param name="spaceField">Storage name of the space column.</param>
    public static Filter ForTenant(
        string tenantId,
        IReadOnlyList<string>? spaceIds = null,
        string tenantField = "tenant_id",
        string spaceField = "space_id")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantId);

        Filter tenant = Eq(tenantField, tenantId);

        return spaceIds is null
            ? tenant
            : And(tenant, In(spaceField, [.. spaceIds.Cast<object?>()]));
    }

    private static Filter Group(FilterComposition composition, Filter[] filters)
    {
        ArgumentNullException.ThrowIfNull(filters);

        Filter[] children = [.. filters.Where(filter => filter is not null)];
        return children.Length switch
        {
            0 => throw new ArgumentException("A filter group needs at least one child.", nameof(filters)),
            1 => children[0],
            _ => new GroupFilter(composition, children),
        };
    }
}

/// <summary>One comparison against one field.</summary>
/// <param name="Field">Storage field name.</param>
/// <param name="Operator">How the values are compared.</param>
/// <param name="Values">Right-hand side; exactly one value for every operator except
/// <see cref="FilterOperator.In"/> / <see cref="FilterOperator.NotIn"/>.</param>
public sealed record ComparisonFilter(string Field, FilterOperator Operator, IReadOnlyList<object?> Values) : Filter
{
    /// <summary>Throws when the shape is not usable, so a renderer never has to guess.</summary>
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Field, nameof(Field));

        bool multi = Operator is FilterOperator.In or FilterOperator.NotIn;
        if (!multi && Values.Count != 1)
        {
            throw new InvalidOperationException(
                $"{Operator} on '{Field}' needs exactly one value, but {Values.Count} were given.");
        }

        // An empty In/NotIn is legal: it renders as "matches nothing" / "matches everything".
        // For access control that is the safe direction — an empty space list denies rather than
        // throwing and accidentally widening the query.
    }
}

/// <summary>A composition of filters.</summary>
/// <param name="Composition">How the children combine.</param>
/// <param name="Filters">Children; <see cref="FilterComposition.Not"/> carries exactly one.</param>
public sealed record GroupFilter(FilterComposition Composition, IReadOnlyList<Filter> Filters) : Filter
{
    /// <summary>Throws when the shape is not usable.</summary>
    public void Validate()
    {
        if (Filters.Count == 0)
        {
            throw new InvalidOperationException($"{Composition} needs at least one child.");
        }

        if (Composition is FilterComposition.Not && Filters.Count != 1)
        {
            throw new InvalidOperationException($"Not takes exactly one child, but got {Filters.Count}.");
        }
    }
}