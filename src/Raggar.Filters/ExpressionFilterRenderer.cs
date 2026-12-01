using System.Linq.Expressions;

namespace Raggar.Filters;

/// <summary>Renders a <see cref="Filter"/> into one backend's query shape.</summary>
/// <typeparam name="TResult">What the backend wants, e.g. a LINQ predicate or a SQL fragment.</typeparam>
/// <remarks>
/// Implement this once per backend (vector store, keyword index, ACL check) and the same filter
/// reaches all of them. Rendering is a pure tree walk, so nothing here needs dynamic code.
/// </remarks>
public interface IFilterRenderer<TResult>
{
    /// <summary>Renders a field comparison.</summary>
    /// <param name="field">Storage field name.</param>
    /// <param name="operator">Comparison to apply.</param>
    /// <param name="values">Right-hand side.</param>
    TResult Comparison(string field, FilterOperator @operator, IReadOnlyList<object?> values);

    /// <summary>Renders a conjunction.</summary>
    /// <param name="children">Rendered children, in source order.</param>
    TResult And(IReadOnlyList<TResult> children);

    /// <summary>Renders a disjunction.</summary>
    /// <param name="children">Rendered children, in source order.</param>
    TResult Or(IReadOnlyList<TResult> children);

    /// <summary>Renders a negation.</summary>
    /// <param name="child">The rendered child.</param>
    TResult Not(TResult child);
}

/// <summary>Extension entry point for rendering.</summary>
public static class FilterRendering
{
    /// <summary>Renders <paramref name="filter"/> with <paramref name="renderer"/>.</summary>
    /// <typeparam name="TResult">Backend query type.</typeparam>
    /// <param name="filter">Filter to render.</param>
    /// <param name="renderer">Backend renderer.</param>
    /// <returns>The backend query.</returns>
    /// <exception cref="InvalidOperationException">The filter tree is malformed.</exception>
    public static TResult Render<TResult>(this Filter filter, IFilterRenderer<TResult> renderer)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(renderer);

        return filter switch
        {
            ComparisonFilter comparison => RenderComparison(comparison, renderer),
            GroupFilter group => RenderGroup(group, renderer),
            _ => throw new InvalidOperationException($"Unsupported filter node {filter.GetType().Name}."),
        };
    }

    private static TResult RenderComparison<TResult>(
        ComparisonFilter comparison,
        IFilterRenderer<TResult> renderer)
    {
        comparison.Validate();
        return renderer.Comparison(comparison.Field, comparison.Operator, comparison.Values);
    }

    private static TResult RenderGroup<TResult>(GroupFilter group, IFilterRenderer<TResult> renderer)
    {
        group.Validate();

        List<TResult> children = [.. group.Filters.Select(child => child.Render(renderer))];

        return group.Composition switch
        {
            FilterComposition.And => renderer.And(children),
            FilterComposition.Or => renderer.Or(children),
            _ => renderer.Not(children[0]),
        };
    }
}

/// <summary>
/// Renders a <see cref="Filter"/> into the LINQ predicate that
/// <c>VectorSearchOptions&lt;TRecord&gt;.Filter</c> expects.
/// </summary>
/// <remarks>
/// <para>
/// Fields are mapped explicitly with <see cref="Map{TValue}"/> rather than by name lookup:
/// name-based member resolution is reflection, which is exactly what trimming and Native AOT
/// remove. Mapping once at start-up keeps the renderer allocation-free per query and type-safe.
/// </para>
/// <para>
/// <see cref="FilterOperator.In"/> is rendered as a chain of ORs instead of
/// <c>values.Contains(x)</c>, because OR is the form every vector store provider translates.
/// </para>
/// </remarks>
/// <typeparam name="TRecord">The record type the store returns.</typeparam>
public sealed class ExpressionFilterRenderer<TRecord> : IFilterRenderer<Expression<Func<TRecord, bool>>>
{
    private readonly Dictionary<string, LambdaExpression> _fields = new(StringComparer.Ordinal);

    /// <summary>Maps a storage field name to the member that holds it.</summary>
    /// <typeparam name="TValue">Member type.</typeparam>
    /// <param name="field">Storage name, for example <c>tenant_id</c>.</param>
    /// <param name="selector">Member accessor, for example <c>r =&gt; r.TenantId</c>.</param>
    /// <returns>This renderer, for chaining.</returns>
    public ExpressionFilterRenderer<TRecord> Map<TValue>(string field, Expression<Func<TRecord, TValue>> selector)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(field);
        ArgumentNullException.ThrowIfNull(selector);

        _fields[field] = selector;
        return this;
    }

    /// <inheritdoc />
    public Expression<Func<TRecord, bool>> Comparison(
        string field,
        FilterOperator @operator,
        IReadOnlyList<object?> values)
    {
        Expression body = Member(field).Body;

        Expression comparison = @operator switch
        {
            FilterOperator.Equal => Expression.Equal(body, Constant(field, values[0], body.Type)),
            FilterOperator.NotEqual => Expression.NotEqual(body, Constant(field, values[0], body.Type)),
            FilterOperator.GreaterThan => Expression.GreaterThan(body, Constant(field, values[0], body.Type)),
            FilterOperator.GreaterThanOrEqual => Expression.GreaterThanOrEqual(body, Constant(field, values[0], body.Type)),
            FilterOperator.LessThan => Expression.LessThan(body, Constant(field, values[0], body.Type)),
            FilterOperator.LessThanOrEqual => Expression.LessThanOrEqual(body, Constant(field, values[0], body.Type)),
            FilterOperator.In => AnyOf(field, body, values),
            FilterOperator.NotIn => Expression.Not(AnyOf(field, body, values)),
            _ => throw new InvalidOperationException($"Unsupported operator {@operator} on '{field}'."),
        };

        return Expression.Lambda<Func<TRecord, bool>>(comparison, Member(field).Parameters);
    }

    /// <inheritdoc />
    public Expression<Func<TRecord, bool>> And(IReadOnlyList<Expression<Func<TRecord, bool>>> children) =>
        Combine(children, Expression.AndAlso);

    /// <inheritdoc />
    public Expression<Func<TRecord, bool>> Or(IReadOnlyList<Expression<Func<TRecord, bool>>> children) =>
        Combine(children, Expression.OrElse);

    /// <inheritdoc />
    public Expression<Func<TRecord, bool>> Not(Expression<Func<TRecord, bool>> child)
    {
        ArgumentNullException.ThrowIfNull(child);
        return Expression.Lambda<Func<TRecord, bool>>(Expression.Not(child.Body), child.Parameters);
    }

    /// <summary>
    /// Combines children, replacing their parameters with a single one so the result is a valid
    /// expression rather than a body referencing several unrelated parameters.
    /// </summary>
    private static Expression<Func<TRecord, bool>> Combine(
        IReadOnlyList<Expression<Func<TRecord, bool>>> children,
        Func<Expression, Expression, BinaryExpression> combine)
    {
        ArgumentNullException.ThrowIfNull(children);

        if (children.Count == 0)
        {
            throw new InvalidOperationException("A filter group cannot be empty.");
        }

        ParameterExpression parameter = Expression.Parameter(typeof(TRecord), "record");
        Expression? body = null;

        foreach (Expression<Func<TRecord, bool>> child in children)
        {
            Expression rebased = new ParameterReplacer(child.Parameters[0], parameter).Visit(child.Body)
                ?? throw new InvalidOperationException("Could not rebind a filter parameter.");

            body = body is null ? rebased : combine(body, rebased);
        }

        return Expression.Lambda<Func<TRecord, bool>>(body!, parameter);
    }

    private static Expression AnyOf(string field, Expression body, IReadOnlyList<object?> values)
    {
        Expression? any = null;

        foreach (object? value in values)
        {
            Expression equals = Expression.Equal(body, Constant(field, value, body.Type));
            any = any is null ? equals : Expression.OrElse(any, equals);
        }

        return any ?? Expression.Constant(false);
    }

    private static Expression Constant(string field, object? value, Type type)
    {
        if (value is null)
        {
            if (type.IsValueType && Nullable.GetUnderlyingType(type) is null)
            {
                throw new InvalidOperationException(
                    $"Field '{field}' is a non-nullable {type.Name} and cannot be compared with null.");
            }

            return Expression.Constant(null, type);
        }

        Type valueType = value.GetType();
        if (valueType == type)
        {
            return Expression.Constant(value, type);
        }

        // Enums arrive as their names, dates as strings, and wide numbers as int — let the
        // conversion throw a clear message instead of failing inside a provider translator.
        try
        {
            Type target = Nullable.GetUnderlyingType(type) ?? type;

            object converted = target.IsEnum
                ? Enum.Parse(target, Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture)!)
                : Convert.ChangeType(value, target, System.Globalization.CultureInfo.InvariantCulture)!;

            return Expression.Constant(converted, type);
        }
        catch (Exception exception) when (exception is InvalidCastException or FormatException or ArgumentException)
        {
            throw new InvalidOperationException(
                $"Value '{value}' cannot be compared with field '{field}' of type {type.Name}.", exception);
        }
    }

    private LambdaExpression Member(string field)
    {
        if (!_fields.TryGetValue(field, out LambdaExpression? selector))
        {
            throw new InvalidOperationException(
                $"Field '{field}' is not mapped. Call Map(\"{field}\", record => record.SomeProperty).");
        }

        return selector;
    }

    /// <summary>Replaces one parameter with another throughout a body.</summary>
    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) =>
            node == from ? to : base.VisitParameter(node);
    }
}