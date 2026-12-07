using System.Linq.Expressions;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Configures an expanded navigation property that takes only <c>$select</c>, <c>$filter</c> and a nested
/// <c>$expand</c>: a single-valued navigation property, or any navigation property expanded inside another expand.
/// </summary>
/// <typeparam name="TRelated">The related record type.</typeparam>
/// <remarks>
/// Dataverse refuses <c>$top</c> and <c>$orderby</c> there: "Only $select and $filter clause can be provided while doing
/// $expand on many-to-one relationship or nested one-to-many relationship" (0x80060888, checked 2026-12-02). A collection
/// expanded directly from a query or a retrieve is configured with <see cref="CollectionExpandBuilder{TRelated}"/>, which
/// adds them. Repeated calls follow the rule of the read builders: each adds to what earlier calls set.
/// </remarks>
public sealed class ExpandBuilder<TRelated>
{
    private readonly ExpandClause _clause;

    internal ExpandBuilder(string navigationProperty)
    {
        _clause = new ExpandClause(navigationProperty);
    }

    /// <summary>Adds columns to the expansion's <c>$select</c> by name.</summary>
    public ExpandBuilder<TRelated> Select(params string[] properties)
    {
        _clause.Select(properties);
        return this;
    }

    /// <summary>Adds columns to the expansion's <c>$select</c> using a lambda expression.</summary>
    public ExpandBuilder<TRelated> Select<TProjection>(Expression<Func<TRelated, TProjection>> selector)
    {
        _clause.Select(selector);
        return this;
    }

    /// <summary>Selects every column <typeparamref name="TRelated"/> maps, as <c>SelectAll()</c> does on a query.</summary>
    public ExpandBuilder<TRelated> SelectAll()
    {
        _clause.Select(ODataPropertyNameCache.GetSelectAllProperties<TRelated>());
        return this;
    }

    /// <summary>
    /// Adds a raw <c>$filter</c> to the expansion. Repeated calls are combined with <c>and</c>. On a single-valued
    /// navigation property, a related record that does not match is returned as <see langword="null"/>.
    /// </summary>
    public ExpandBuilder<TRelated> Where(string filter)
    {
        _clause.Where(filter);
        return this;
    }

    /// <summary>
    /// Adds a <c>$filter</c> to the expansion using a lambda expression. Repeated calls are combined with <c>and</c>. On
    /// a single-valued navigation property, a related record that does not match is returned as <see langword="null"/>.
    /// </summary>
    public ExpandBuilder<TRelated> Where(Expression<Func<TRelated, bool>> predicate)
    {
        _clause.Where(predicate);
        return this;
    }

    /// <summary>
    /// Adds a <c>$filter</c> group to the expansion that matches when <b>any</b> of <paramref name="predicates"/> does: they are joined with <c>or</c>,
    /// and the group is combined with <c>and</c> with the rest of the filter. Use it for a list known only at run time;
    /// for a fixed one, write <c>||</c> inside one <c>Where</c>. A short list can be written inline:
    /// <c>WhereAny([a =&gt; a.StateCode == 0, a =&gt; a.Revenue &gt; 1000])</c>.
    /// </summary>
    /// <param name="predicates">The conditions, at least one. A condition that is always true makes the group always true,
    /// so it adds no filter; one that is always false drops out.</param>
    /// <example>
    /// <code>
    /// var prefixes = new[] { "Con", "Fab" };
    /// e.WhereAny(prefixes.Select(p =&gt; (Expression&lt;Func&lt;Contact, bool&gt;&gt;)(c =&gt; c.FullName.StartsWith(p))));
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="predicates"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="predicates"/> or one of them is null.</exception>
    /// <exception cref="NotSupportedException">Every condition is always false, so no record could match.</exception>
    public ExpandBuilder<TRelated> WhereAny(IEnumerable<Expression<Func<TRelated, bool>>> predicates)
        => Where(AnyOf.Combine(predicates, nameof(predicates)));


    /// <summary>Expands a navigation property of the related record, by a raw clause such as <c>owninguser($select=fullname)</c>.</summary>
    /// <exception cref="ArgumentException">The navigation property is already expanded here.</exception>
    public ExpandBuilder<TRelated> Expand(string expand)
    {
        _clause.Expand(expand);
        return this;
    }

    /// <summary>Expands a navigation property of the related record, by name.</summary>
    /// <exception cref="ArgumentException">The navigation property is already expanded here.</exception>
    public ExpandBuilder<TRelated> Expand<TNext>(string navigationProperty, Action<ExpandBuilder<TNext>>? configure = null)
    {
        _clause.Expand(navigationProperty, configure);
        return this;
    }

    /// <summary>Expands a single-valued navigation property of the related record, such as <c>c =&gt; c.Owner</c>.</summary>
    /// <exception cref="ArgumentException">The property is not a navigation property, or is already expanded here.</exception>
    public ExpandBuilder<TRelated> Expand<TNext>(Expression<Func<TRelated, TNext?>> navigation, Action<ExpandBuilder<TNext>>? configure = null)
    {
        _clause.Expand(NavigationPropertyReader.ReadSingle<TRelated>(navigation), configure);
        return this;
    }

    /// <summary>
    /// Expands a collection-valued navigation property of the related record, such as <c>c =&gt; c.Tasks</c>. A nested
    /// collection takes only <c>$select</c>, <c>$filter</c> and <c>$expand</c>.
    /// </summary>
    /// <exception cref="ArgumentException">The property is not a navigation property, or is already expanded here.</exception>
    // When a configure lambda compiles for both overloads, this one is meant: see NavigationPropertyReader.ReadSingle.
    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public ExpandBuilder<TRelated> Expand<TNext>(Expression<Func<TRelated, IEnumerable<TNext>?>> navigation, Action<ExpandBuilder<TNext>>? configure = null)
    {
        _clause.Expand(NavigationPropertyReader.Read<TRelated>(navigation).Name, configure);
        return this;
    }

    internal string Build() => _clause.Build();
}

/// <summary>
/// Configures a collection-valued navigation property expanded directly from a query or a retrieve: <c>$select</c>,
/// <c>$filter</c>, <c>$orderby</c>, <c>$top</c> and a nested <c>$expand</c>.
/// </summary>
/// <typeparam name="TRelated">The related record type.</typeparam>
/// <remarks>
/// <para>
/// Only here does Dataverse accept <c>$orderby</c> and <c>$top</c> in an expand. A navigation property expanded inside
/// this one is configured with <see cref="ExpandBuilder{TRelated}"/>, which does not offer them (see its remarks). Repeated
/// calls follow the rule of the read builders: each adds to what earlier calls set.
/// </para>
/// <para>
/// In a query, a collection that has a nested <c>$expand</c> takes neither: Dataverse refuses them with "Only $select and
/// $filter clause can be provided while doing $expand on many-to-one relationship or nested one-to-many relationship"
/// (0x80060888, checked 2026-12-05). Such an expand also keeps the query from sending <c>$top</c> and <c>$count</c> (see
/// <see cref="QueryBuilder{T}.Top"/>). A retrieve of one record accepts every option. The client leaves these rules to
/// Dataverse, whose error names them.
/// </para>
/// </remarks>
public sealed class CollectionExpandBuilder<TRelated>
{
    private readonly ExpandClause _clause;

    internal CollectionExpandBuilder(string navigationProperty)
    {
        _clause = new ExpandClause(navigationProperty);
    }

    /// <summary>Adds columns to the expansion's <c>$select</c> by name.</summary>
    public CollectionExpandBuilder<TRelated> Select(params string[] properties)
    {
        _clause.Select(properties);
        return this;
    }

    /// <summary>Adds columns to the expansion's <c>$select</c> using a lambda expression.</summary>
    public CollectionExpandBuilder<TRelated> Select<TProjection>(Expression<Func<TRelated, TProjection>> selector)
    {
        _clause.Select(selector);
        return this;
    }

    /// <summary>Selects every column <typeparamref name="TRelated"/> maps, as <c>SelectAll()</c> does on a query.</summary>
    public CollectionExpandBuilder<TRelated> SelectAll()
    {
        _clause.Select(ODataPropertyNameCache.GetSelectAllProperties<TRelated>());
        return this;
    }

    /// <summary>Adds a raw <c>$filter</c> to the expansion. Repeated calls are combined with <c>and</c>.</summary>
    public CollectionExpandBuilder<TRelated> Where(string filter)
    {
        _clause.Where(filter);
        return this;
    }

    /// <summary>Adds a <c>$filter</c> to the expansion using a lambda expression. Repeated calls are combined with <c>and</c>.</summary>
    public CollectionExpandBuilder<TRelated> Where(Expression<Func<TRelated, bool>> predicate)
    {
        _clause.Where(predicate);
        return this;
    }

    /// <summary>
    /// Adds a <c>$filter</c> group to the expansion that matches when <b>any</b> of <paramref name="predicates"/> does: they are joined with <c>or</c>,
    /// and the group is combined with <c>and</c> with the rest of the filter. Use it for a list known only at run time;
    /// for a fixed one, write <c>||</c> inside one <c>Where</c>. A short list can be written inline:
    /// <c>WhereAny([a =&gt; a.StateCode == 0, a =&gt; a.Revenue &gt; 1000])</c>.
    /// </summary>
    /// <param name="predicates">The conditions, at least one. A condition that is always true makes the group always true,
    /// so it adds no filter; one that is always false drops out.</param>
    /// <example>
    /// <code>
    /// var prefixes = new[] { "Con", "Fab" };
    /// e.WhereAny(prefixes.Select(p =&gt; (Expression&lt;Func&lt;Contact, bool&gt;&gt;)(c =&gt; c.FullName.StartsWith(p))));
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="predicates"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="predicates"/> or one of them is null.</exception>
    /// <exception cref="NotSupportedException">Every condition is always false, so no record could match.</exception>
    public CollectionExpandBuilder<TRelated> WhereAny(IEnumerable<Expression<Func<TRelated, bool>>> predicates)
        => Where(AnyOf.Combine(predicates, nameof(predicates)));


    /// <summary>Adds sort keys to the expansion's <c>$orderby</c> (raw OData orderby string).</summary>
    /// <exception cref="ArgumentException">A column is already sorted in the other direction.</exception>
    public CollectionExpandBuilder<TRelated> OrderBy(string orderBy)
    {
        _clause.OrderBy(orderBy);
        return this;
    }

    /// <summary>Adds sort keys to the expansion's <c>$orderby</c> using a lambda expression.</summary>
    /// <exception cref="ArgumentException">A column is already sorted in the other direction.</exception>
    public CollectionExpandBuilder<TRelated> OrderBy<TKey>(Expression<Func<TRelated, TKey>> keySelector, bool descending = false)
    {
        _clause.OrderBy(keySelector, descending);
        return this;
    }

    /// <summary>Limits the number of related rows (<c>$top</c>).</summary>
    public CollectionExpandBuilder<TRelated> Top(int top)
    {
        _clause.Top(top);
        return this;
    }

    /// <summary>Expands a navigation property of the related records, by a raw clause such as <c>owninguser($select=fullname)</c>.</summary>
    /// <exception cref="ArgumentException">The navigation property is already expanded here.</exception>
    public CollectionExpandBuilder<TRelated> Expand(string expand)
    {
        _clause.Expand(expand);
        return this;
    }

    /// <summary>Expands a navigation property of the related records, by name.</summary>
    /// <exception cref="ArgumentException">The navigation property is already expanded here.</exception>
    public CollectionExpandBuilder<TRelated> Expand<TNext>(string navigationProperty, Action<ExpandBuilder<TNext>>? configure = null)
    {
        _clause.Expand(navigationProperty, configure);
        return this;
    }

    /// <summary>Expands a single-valued navigation property of the related records, such as <c>c =&gt; c.Owner</c>.</summary>
    /// <exception cref="ArgumentException">The property is not a navigation property, or is already expanded here.</exception>
    public CollectionExpandBuilder<TRelated> Expand<TNext>(Expression<Func<TRelated, TNext?>> navigation, Action<ExpandBuilder<TNext>>? configure = null)
    {
        _clause.Expand(NavigationPropertyReader.ReadSingle<TRelated>(navigation), configure);
        return this;
    }

    /// <summary>
    /// Expands a collection-valued navigation property of the related records. A nested collection takes only
    /// <c>$select</c>, <c>$filter</c> and <c>$expand</c>.
    /// </summary>
    /// <exception cref="ArgumentException">The property is not a navigation property, or is already expanded here.</exception>
    // When a configure lambda compiles for both overloads, this one is meant: see NavigationPropertyReader.ReadSingle.
    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public CollectionExpandBuilder<TRelated> Expand<TNext>(Expression<Func<TRelated, IEnumerable<TNext>?>> navigation, Action<ExpandBuilder<TNext>>? configure = null)
    {
        _clause.Expand(NavigationPropertyReader.Read<TRelated>(navigation).Name, configure);
        return this;
    }

    internal string Build() => _clause.Build();
}

/// <summary>The options of one expanded navigation property, written as <c>nav($select=...;$filter=...;...)</c>.</summary>
internal sealed class ExpandClause
{
    private readonly string _navigationProperty;
    private readonly List<string> _select = [];
    private readonly List<string> _filters = [];
    private readonly List<string> _orderBy = [];
    private readonly List<string> _expand = [];
    private int? _top;

    public ExpandClause(string navigationProperty)
    {
        _navigationProperty = navigationProperty;
    }

    public void Select(IEnumerable<string>? properties)
    {
        if (properties is not null)
            ODataQueryOptions.AddSelect(_select, properties);
    }

    public void Select(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);
        ODataQueryOptions.AddSelect(_select, MemberPathExtractor.GetColumnNames(selector));
    }

    public void Where(string filter)
    {
        if (!string.IsNullOrWhiteSpace(filter))
            _filters.Add(filter);
    }

    public void Where(LambdaExpression predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var filter = new ODataExpressionVisitor().ToODataFilter(predicate);
        if (!string.IsNullOrWhiteSpace(filter))
            _filters.Add(filter);
    }

    public void OrderBy(string orderBy)
    {
        if (!string.IsNullOrWhiteSpace(orderBy))
            ODataQueryOptions.AddOrderBy(_orderBy, [orderBy]);
    }

    public void OrderBy(LambdaExpression keySelector, bool descending)
    {
        ArgumentNullException.ThrowIfNull(keySelector);

        var direction = descending ? " desc" : " asc";
        ODataQueryOptions.AddOrderBy(_orderBy, MemberPathExtractor.GetColumnNames(keySelector).Select(name => name + direction));
    }

    public void Top(int top) => _top = top > 0 ? top : throw new ArgumentOutOfRangeException(nameof(top));

    public void Expand(string expand)
    {
        if (!string.IsNullOrWhiteSpace(expand))
            ODataQueryOptions.AddExpand(_expand, expand);
    }

    public void Expand<TNext>(string navigationProperty, Action<ExpandBuilder<TNext>>? configure)
    {
        if (string.IsNullOrWhiteSpace(navigationProperty))
            throw new ArgumentException("Navigation property cannot be null or whitespace.", nameof(navigationProperty));

        var nested = new ExpandBuilder<TNext>(navigationProperty);
        configure?.Invoke(nested);
        ODataQueryOptions.AddExpand(_expand, nested.Build());
    }

    /// <summary>Builds the clause, such as <c>contact_customer_accounts($select=firstname,lastname;$top=5)</c>.</summary>
    public string Build()
    {
        var options = new List<string>();

        if (_select.Count > 0)
            options.Add($"$select={string.Join(",", _select)}");

        if (ODataQueryOptions.CombineFilters(_filters) is { } filter)
            options.Add($"$filter={filter}");

        if (_orderBy.Count > 0)
            options.Add($"$orderby={string.Join(",", _orderBy)}");

        if (_top.HasValue)
            options.Add($"$top={_top.Value}");

        if (_expand.Count > 0)
            options.Add($"$expand={string.Join(",", _expand)}");

        return options.Count > 0 ? $"{_navigationProperty}({string.Join(";", options)})" : _navigationProperty;
    }
}
