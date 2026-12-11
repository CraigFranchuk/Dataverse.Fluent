using System.Linq.Expressions;
using Dataverse.Fluent.Builders.Expressions;
using System.Text;
using System.Xml;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for constructing and executing FetchXML queries with strong typing.
/// </summary>
/// <typeparam name="T">The POCO type to deserialize results into.</typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="ExecuteAsync"/>, <see cref="StreamAsync"/>) mark the builder as consumed;
/// subsequent calls will throw <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class FetchBuilder<T>
{
    private readonly IDataverseTransport _client;
    private readonly string _entityLogicalName;
    private readonly List<string> _attributes = [];
    private readonly List<(string attribute, bool descending)> _orders = [];
    private readonly List<string> _filters = [];
    private readonly List<FetchLink> _links = [];
    private readonly List<FetchAggregate> _aggregates = [];
    private readonly List<(string alias, bool descending)> _aliasOrders = [];

    private bool _allAttributes;
    private int? _top;
    private int? _pageNumber;
    private int? _pageSize;
    private bool _noLock;
    private bool _distinct;
    private FetchXmlOptions _options = FetchXmlOptions.Default;
    private SingleUseGuard _guard;

    internal FetchBuilder(IDataverseTransport client, string? entityLogicalName = null, FetchXmlOptions? options = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _entityLogicalName = entityLogicalName ?? InferEntityLogicalName();
        _options = options ?? FetchXmlOptions.Default;
    }

    /// <summary>
    /// Adds an attribute (column) to select using a property expression. Without any attribute, Dataverse returns every
    /// column that has a value, as <see cref="AddAllAttributes"/> does.
    /// </summary>
    /// <param name="selector">Expression selecting the property to include.</param>
    public FetchBuilder<T> AddAttribute<TProperty>(Expression<Func<T, TProperty>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var propertyName = EntityTypeMetadata.GetLogicalName(MemberPathExtractor.GetColumn(selector));
        if (!_attributes.Contains(propertyName))
        {
            _attributes.Add(propertyName);
        }
        
        return this;
    }

    /// <summary>
    /// Adds multiple attributes to select using a projection expression.
    /// </summary>
    /// <param name="selector">Expression selecting multiple properties (e.g., e => new { e.Name, e.CreatedOn }).</param>
    public FetchBuilder<T> AddAttributes<TProjection>(Expression<Func<T, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var propertyNames = MemberPathExtractor.GetColumns(selector).ConvertAll(EntityTypeMetadata.GetLogicalName);
        foreach (var propertyName in propertyNames)
        {
            if (!_attributes.Contains(propertyName))
            {
                _attributes.Add(propertyName);
            }
        }
        
        return this;
    }

    /// <summary>
    /// Selects every column (<c>&lt;all-attributes/&gt;</c>). It includes any attribute added before or after, so the
    /// order of the calls does not matter.
    /// </summary>
    public FetchBuilder<T> AddAllAttributes()
    {
        _allAttributes = true;
        _attributes.Clear();
        return this;
    }

    /// <summary>
    /// Adds a <c>&lt;filter type="or"&gt;</c> group that matches when <b>any</b> of <paramref name="predicates"/> does: they are joined with <c>or</c>,
    /// and the group is combined with <c>and</c> with the rest of the filter. Use it for a list known only at run time;
    /// for a fixed one, write <c>||</c> inside one <c>AddFilter</c>.
    /// </summary>
    /// <param name="predicates">The conditions, at least one. A condition that is always true makes the group always true,
    /// so it adds no filter; one that is always false drops out.</param>
    /// <example>
    /// <code>
    /// var prefixes = new[] { "Con", "Fab" };
    /// client.FetchBuilder&lt;Account&gt;().AddFilterAny(prefixes.Select(p =&gt; (Expression&lt;Func&lt;Account, bool&gt;&gt;)(a =&gt; a.Name.StartsWith(p))));
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="predicates"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="predicates"/> or one of them is null.</exception>
    /// <exception cref="NotSupportedException">Every condition is always false, so no record could match.</exception>
    public FetchBuilder<T> AddFilterAny(IEnumerable<Expression<Func<T, bool>>> predicates)
        => AddFilter(AnyOf.Combine(predicates, nameof(predicates)));


    /// <summary>
    /// Adds a filter condition using a predicate expression. Repeated calls are combined with <c>and</c>; write
    /// <c>||</c> inside one predicate for <c>or</c>.
    /// </summary>
    /// <param name="predicate">Expression defining the filter condition.</param>
    public FetchBuilder<T> AddFilter(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var visitor = new FetchXmlFilterVisitor();
        var filterXml = visitor.ToFetchXmlFilter(predicate);

        if (!string.IsNullOrWhiteSpace(filterXml))
        {
            _filters.Add(filterXml);
        }

        return this;
    }

    /// <summary>
    /// Joins a related table (<c>link-entity</c>): the rows of <typeparamref name="TLinked"/> whose
    /// <paramref name="from"/> column equals this table's <paramref name="to"/> column. The join is inner unless
    /// <paramref name="configure"/> says otherwise; there it also takes an alias, filters and attributes of the linked
    /// table, and further links.
    /// </summary>
    /// <typeparam name="TProperty">The type of the column on this table.</typeparam>
    /// <typeparam name="TLinked">The linked table's model; its <see cref="DataverseEntityAttribute"/> names the table.</typeparam>
    /// <typeparam name="TLinkedProperty">The type of the column on the linked table.</typeparam>
    /// <param name="to">The column of this table to join on, such as a lookup (<c>m =&gt; m.Employer</c>).</param>
    /// <param name="from">The column of the linked table to join on, such as its key (<c>(Account a) =&gt; a.AccountId</c>).</param>
    /// <param name="configure">Configures the link.</param>
    /// <example>
    /// <code>
    /// client.FetchBuilder&lt;Message&gt;()
    ///     .AddAttribute(m =&gt; m.Subject)
    ///     .AddLink(m =&gt; m.Employer, (Account a) =&gt; a.AccountId, link =&gt; link
    ///         .AddFilter(a =&gt; a.PortalEmployerId == "E-1001"));
    /// </code>
    /// </example>
    public FetchBuilder<T> AddLink<TProperty, TLinked, TLinkedProperty>(
        Expression<Func<T, TProperty>> to,
        Expression<Func<TLinked, TLinkedProperty>> from,
        Action<FetchLinkBuilder<TLinked>>? configure = null)
    {
        _links.Add(FetchLink.Create(to, from, configure));
        return this;
    }

    /// <summary>
    /// Adds an order clause using a property expression. Repeated calls add orders after the earlier ones; the same
    /// order given twice is sent once.
    /// </summary>
    /// <param name="selector">Expression selecting the property to order by.</param>
    /// <param name="descending">Whether to sort in descending order.</param>
    /// <exception cref="ArgumentException">The column is already ordered in the other direction.</exception>
    public FetchBuilder<T> AddOrder<TProperty>(Expression<Func<T, TProperty>> selector, bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var propertyName = EntityTypeMetadata.GetLogicalName(MemberPathExtractor.GetColumn(selector));
        var existing = _orders.FindIndex(o => string.Equals(o.attribute, propertyName, StringComparison.Ordinal));
        if (existing < 0)
        {
            _orders.Add((propertyName, descending));
        }
        else if (_orders[existing].descending != descending)
        {
            throw new ArgumentException(
                $"The query is already ordered by '{propertyName}' {(_orders[existing].descending ? "descending" : "ascending")}; " +
                "a second order on the same column could never take effect. Order by each column once.", nameof(selector));
        }

        return this;
    }

    /// <summary>
    /// Counts the rows (<c>aggregate="count"</c>), and makes the query an aggregate. The count comes back under
    /// <paramref name="alias"/>, read by a property of the result type mapped to that name.
    /// </summary>
    /// <param name="selector">A column every row has, such as the primary key.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"count"</c>); give one when the query has the same function twice.</param>
    public FetchBuilder<T> Count<TProperty>(Expression<Func<T, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "count"));

    /// <summary>
    /// Counts the rows that have a value in the column (<c>aggregate="countcolumn"</c>), or its different
    /// values with <paramref name="distinct"/>.
    /// </summary>
    /// <param name="selector">The column to count.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores.</param>
    /// <param name="distinct">Whether to count each different value once.</param>
    public FetchBuilder<T> CountColumn<TProperty>(Expression<Func<T, TProperty>> selector, string? alias = null, bool distinct = false)
        => AddAggregate(FetchAggregate.Of(selector, alias, "countcolumn", distinct));

    /// <summary>Sums a column (<c>aggregate="sum"</c>).</summary>
    /// <param name="selector">The column to sum.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"sum"</c>); give one when the query has the same function twice.</param>
    public FetchBuilder<T> Sum<TProperty>(Expression<Func<T, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "sum"));

    /// <summary>Averages a column (<c>aggregate="avg"</c>).</summary>
    /// <param name="selector">The column to average.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"average"</c>); give one when the query has the same function twice.</param>
    public FetchBuilder<T> Average<TProperty>(Expression<Func<T, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "avg"));

    /// <summary>Takes the smallest value of a column (<c>aggregate="min"</c>).</summary>
    /// <param name="selector">The column.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"min"</c>); give one when the query has the same function twice.</param>
    public FetchBuilder<T> Min<TProperty>(Expression<Func<T, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "min"));

    /// <summary>Takes the largest value of a column (<c>aggregate="max"</c>).</summary>
    /// <param name="selector">The column.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores. Left out, it is the method's name in
    /// lowercase (<c>"max"</c>); give one when the query has the same function twice.</param>
    public FetchBuilder<T> Max<TProperty>(Expression<Func<T, TProperty>> selector, string? alias = null)
        => AddAggregate(FetchAggregate.Of(selector, alias, "max"));

    /// <summary>
    /// Groups the aggregates by a column (<c>groupby="true"</c>): one row per value, which comes back under
    /// <paramref name="alias"/>.
    /// </summary>
    /// <param name="selector">The column to group by.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores.</param>
    public FetchBuilder<T> GroupBy<TProperty>(Expression<Func<T, TProperty>> selector, string alias)
        => AddAggregate(FetchAggregate.Group(selector, alias));

    /// <summary>
    /// Groups the aggregates by a part of a date column (<c>groupby="true"</c> with <c>dategrouping</c>): one row
    /// per month, year and so on. The part comes back under <paramref name="alias"/>: a number, except a fiscal
    /// period, which is text such as <c>"2026-04"</c> (checked 2026-12-09).
    /// </summary>
    /// <param name="selector">The date column to group by.</param>
    /// <param name="dateGrouping">The part of the date.</param>
    /// <param name="alias">The name of the result: letters, digits and underscores.</param>
    public FetchBuilder<T> GroupBy<TProperty>(Expression<Func<T, TProperty>> selector, FetchDateGrouping dateGrouping, string alias)
        => AddAggregate(FetchAggregate.Group(selector, alias, dateGrouping));

    private FetchBuilder<T> AddAggregate(FetchAggregate aggregate)
    {
        _aggregates.Add(aggregate);
        return this;
    }

    /// <summary>
    /// Orders an aggregate query by the alias of one of its aggregates or groups, whether it was added here or inside
    /// a link. An aggregate is ordered by alias, not by attribute. Repeated calls add orders after the earlier ones.
    /// </summary>
    /// <remarks>
    /// The order is written where the alias is declared: on the table, or inside the link. FetchXML has no single list
    /// of orders across the two, so an order on the table's own alias and one on a link's alias are not a first and a
    /// second sort key in the order of the calls.
    /// </remarks>
    /// <param name="alias">The alias given to the aggregate or the group.</param>
    /// <param name="descending">Whether to sort in descending order.</param>
    /// <exception cref="ArgumentException">The alias is empty or not an alias, or it is already ordered.</exception>
    public FetchBuilder<T> AddOrder(string alias, bool descending = false)
    {
        FetchAggregate.ValidateAlias(alias, nameof(alias));
        if (_aliasOrders.Exists(o => string.Equals(o.alias, alias, StringComparison.Ordinal)))
            throw new ArgumentException($"The query is already ordered by '{alias}'. Order by each alias once.", nameof(alias));

        _aliasOrders.Add((alias, descending));
        return this;
    }

    /// <summary>
    /// Sets the maximum number of records to retrieve (top N), from 1 to 5,000.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="count"/> is outside 1 to 5,000: Dataverse refuses a
    /// larger <c>top</c>. To read more rows, leave out <c>Top</c>, and the query is paged.</exception>
    /// <exception cref="InvalidOperationException"><see cref="Page"/> was called: Dataverse refuses <c>top</c> together
    /// with <c>page</c>.</exception>
    public FetchBuilder<T> Top(int count)
    {
        if (count <= 0 || count > ODataPaging.MaxPageSize)
            throw new ArgumentOutOfRangeException(nameof(count), count, $"Top must be between 1 and {ODataPaging.MaxPageSize}: Dataverse refuses a larger top. Leave it out to page through every row.");

        if (_pageNumber.HasValue)
            throw TopWithPage();

        _top = count;
        return this;
    }

    /// <summary>
    /// Sets the page number and page size for pagination.
    /// </summary>
    /// <param name="page">The page number (1-based).</param>
    /// <param name="pageSize">The number of records per page.</param>
    /// <exception cref="InvalidOperationException"><see cref="Top"/> was called: Dataverse refuses <c>top</c> together
    /// with <c>page</c>.</exception>
    public FetchBuilder<T> Page(int page, int pageSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pageSize);

        if (_top.HasValue)
            throw TopWithPage();

        _pageNumber = page;
        _pageSize = pageSize;
        return this;
    }

    // Dataverse refuses the combination: "The top attribute can't be specified with paging attribute page" (0x80040203,
    // checked 2026-12-02).
    private static InvalidOperationException TopWithPage() => new(
        "Top and Page cannot be combined: Dataverse refuses a top attribute with a page attribute. Use Top to limit the " +
        "rows, or Page to read one page of them.");

    /// <summary>
    /// Sets whether to use no-lock hint for the query.
    /// </summary>
    public FetchBuilder<T> NoLock(bool enabled = true)
    {
        _noLock = enabled;
        return this;
    }

    /// <summary>
    /// Sets whether to include distinct results.
    /// </summary>
    public FetchBuilder<T> Distinct(bool enabled = true)
    {
        _distinct = enabled;
        return this;
    }

    /// <summary>
    /// Builds the FetchXML string without executing it.
    /// </summary>
    /// <exception cref="InvalidOperationException">The query combines what Dataverse refuses: an aggregate or group
    /// with plain attributes or with an order by attribute; the same alias twice; an order
    /// by an alias that is not an aggregate's or a group's; or a link that reads attributes without an alias.</exception>
    public string BuildFetchXml()
    {
        var aggregate = ValidateAggregates();

        var sb = new StringBuilder();
        using var writer = XmlWriter.Create(sb, new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false });

        writer.WriteStartElement("fetch");
        
        if (_top.HasValue)
        {
            writer.WriteAttributeString("top", _top.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        if (_distinct)
        {
            writer.WriteAttributeString("distinct", "true");
        }

        if (aggregate)
        {
            writer.WriteAttributeString("aggregate", "true");
        }

        if (_noLock)
        {
            writer.WriteAttributeString("no-lock", "true");
        }

        if (_pageNumber.HasValue && _pageSize.HasValue)
        {
            writer.WriteAttributeString("page", _pageNumber.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
            writer.WriteAttributeString("count", _pageSize.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        writer.WriteStartElement("entity");
        writer.WriteAttributeString("name", _entityLogicalName);

        // Attributes
        if (_allAttributes)
        {
            writer.WriteStartElement("all-attributes");
            writer.WriteEndElement();
        }
        else if (_attributes.Count > 0)
        {
            foreach (var attribute in _attributes)
            {
                writer.WriteStartElement("attribute");
                writer.WriteAttributeString("name", attribute);
                writer.WriteEndElement();
            }
        }

        foreach (var attribute in _aggregates)
        {
            attribute.Write(writer);
        }

        // Filters
        if (_filters.Count > 0)
        {
            writer.WriteStartElement("filter");
            writer.WriteAttributeString("type", "and");
            
            foreach (var filter in _filters)
            {
                writer.WriteRaw(filter);
            }
            
            writer.WriteEndElement();
        }

        // Orders
        foreach (var (attribute, descending) in _orders)
        {
            writer.WriteStartElement("order");
            writer.WriteAttributeString("attribute", attribute);
            if (descending)
            {
                writer.WriteAttributeString("descending", "true");
            }
            writer.WriteEndElement();
        }

        // An order by alias is written in the element that declares the alias: Dataverse refuses an order on the
        // entity that names an alias of a link-entity ("alias specified in order does not exist", 0x8004110a, checked
        // 2026-12-09).
        foreach (var order in _aliasOrders.Where(o => _aggregates.Exists(a => a.Alias == o.alias)))
        {
            FetchLink.WriteAliasOrder(writer, order);
        }

        // Links
        foreach (var link in _links)
        {
            link.Write(writer, _aliasOrders);
        }

        writer.WriteEndElement(); // entity
        writer.WriteEndElement(); // fetch

        writer.Flush();
        return sb.ToString();
    }

    // Checks the combinations Dataverse refuses in an aggregate query, and returns whether the query is one.
    private bool ValidateAggregates()
    {
        var links = AllLinks(_links).ToList();
        var aggregates = _aggregates.Concat(links.SelectMany(l => l.Aggregates)).ToList();

        if (aggregates.Count == 0)
        {
            if (_aliasOrders.Count > 0)
            {
                throw new InvalidOperationException(
                    $"The query is ordered by the alias '{_aliasOrders[0].alias}' but has no aggregate or group. " +
                    "Order by a column with AddOrder(x => x.Column), or add the aggregate the alias names.");
            }

            return false;
        }

        if (_allAttributes || _attributes.Count > 0 || links.Exists(l => l.HasAttributes))
        {
            throw new InvalidOperationException(
                "An aggregate query cannot also read plain attributes (AddAttribute, AddAttributes, AddAllAttributes). " +
                "Read a column in an aggregate query by grouping by it: GroupBy(x => x.Column, \"alias\").");
        }

        if (_orders.Count > 0)
        {
            throw new InvalidOperationException(
                $"An aggregate query is ordered by alias, not by attribute ('{_orders[0].attribute}'). " +
                "Use AddOrder(\"alias\") with the alias of an aggregate or a group.");
        }

        var repeated = aggregates.GroupBy(a => a.Alias, StringComparer.Ordinal).FirstOrDefault(g => g.Count() > 1);
        if (repeated is not null)
            throw new InvalidOperationException($"The alias '{repeated.Key}' is used more than once. Give each aggregate and group its own alias.");

        var unknown = _aliasOrders.FindIndex(o => !aggregates.Exists(a => string.Equals(a.Alias, o.alias, StringComparison.Ordinal)));
        if (unknown >= 0)
        {
            throw new InvalidOperationException(
                $"The query is ordered by '{_aliasOrders[unknown].alias}', which is not the alias of an aggregate or a group " +
                $"({string.Join(", ", aggregates.Select(a => a.Alias))}).");
        }

        return true;
    }

    private static IEnumerable<FetchLink> AllLinks(IEnumerable<FetchLink> links)
        => links.SelectMany(l => AllLinks(l.Links).Prepend(l));

    /// <summary>
    /// Builds and executes the FetchXML query, returning all results.
    /// </summary>
    /// <exception cref="InvalidOperationException">The query is an aggregate: its rows are not <typeparamref name="T"/>.
    /// Use <see cref="ExecuteAsync{TResult}(CancellationToken)"/>.</exception>
    public async Task<List<T>> ExecuteAsync(CancellationToken ct = default)
    {
        var fetchXml = BuildFetchXml();
        ThrowIfAggregate(nameof(ExecuteAsync));
        _guard.Use();
        var executor = new FetchXmlExecutor<T>(_client);
        return await executor.ExecuteAsync(fetchXml, _options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the query and returns its first row, or <see langword="null"/> when no row matches. It sends
    /// <c>top="1"</c>, so Dataverse returns one row, not every page of matches.
    /// </summary>
    /// <remarks>
    /// Which row is first is the one the query's order gives: add <see cref="AddOrder{TProperty}(Expression{Func{T, TProperty}}, bool)"/>
    /// when it matters. Use <see cref="SingleOrDefaultAsync"/> where a second match is a data error.
    /// </remarks>
    /// <exception cref="InvalidOperationException"><see cref="Top"/> or <see cref="Page"/> was called, which the method
    /// would contradict; the query is an aggregate, whose rows are not <typeparamref name="T"/> (use
    /// <see cref="ExecuteAsync{TResult}(CancellationToken)"/>); or the builder was already executed.</exception>
    public async Task<T?> FirstOrDefaultAsync(CancellationToken ct = default)
    {
        var rows = await ReadRowsAsync(1, nameof(FirstOrDefaultAsync), ct).ConfigureAwait(false);
        return rows.Count == 0 ? default : rows[0];
    }

    /// <summary>
    /// Executes the query and returns its only row, or <see langword="null"/> when no row matches. It sends
    /// <c>top="2"</c>, and throws when both rows come back: a second match is an error, as it is from LINQ's
    /// <c>SingleOrDefault</c>.
    /// </summary>
    /// <remarks>
    /// See <see cref="FirstOrDefaultAsync"/>. It reads at most two rows, so it says that more than one row matches, not
    /// how many.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The query matches more than one row; <see cref="Top"/> or
    /// <see cref="Page"/> was called; the query is an aggregate; or the builder was already executed.</exception>
    public async Task<T?> SingleOrDefaultAsync(CancellationToken ct = default)
    {
        var rows = await ReadRowsAsync(2, nameof(SingleOrDefaultAsync), ct).ConfigureAwait(false);
        return rows.Count switch
        {
            0 => default,
            1 => rows[0],
            _ => throw new InvalidOperationException(
                $"The query on {typeof(T).Name} matches more than one row, and SingleOrDefaultAsync expects at most one. " +
                "Narrow the filter, or use FirstOrDefaultAsync() where any match will do.")
        };
    }

    // Sends the query with a top of its own. Top and Page are refused rather than overridden: a caller who set either has
    // stated a limit this method would contradict. A builder already used reports that first.
    private async Task<List<T>> ReadRowsAsync(int top, string method, CancellationToken ct)
    {
        _guard.ThrowIfUsed();
        if (_top.HasValue || _pageNumber.HasValue)
            throw new InvalidOperationException(
                $"{method} states its own limit, so it cannot follow {(_top.HasValue ? "Top" : "Page")}. " +
                "Leave it out, or use ExecuteAsync() to read the rows the query returns.");

        // The top is in the FetchXML only: the builder is consumed, and a query that fails to build is left as it was.
        _top = top;
        string fetchXml;
        try
        {
            fetchXml = BuildFetchXml();
            if (_aggregates.Count > 0 || AllLinks(_links).Any(l => l.Aggregates.Count > 0))
                throw new InvalidOperationException(
                    $"The query is an aggregate, whose rows are not {typeof(T).Name} records, so {method} cannot read it. " +
                    "Read its rows with ExecuteAsync<TResult>(), with a type whose properties are mapped to the aliases.");
        }
        finally
        {
            _top = null;
        }

        _guard.Use();
        return await new FetchXmlExecutor<T>(_client).ExecuteAsync(fetchXml, _options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Streams results with automatic pagination for large datasets.
    /// </summary>
    /// <exception cref="InvalidOperationException">The query is an aggregate: its rows are not <typeparamref name="T"/>.
    /// Use <see cref="StreamAsync{TResult}(CancellationToken)"/>.</exception>
    public IAsyncEnumerable<T> StreamAsync(CancellationToken ct = default)
    {
        var fetchXml = BuildFetchXml();
        ThrowIfAggregate(nameof(StreamAsync));
        _guard.Use();
        var executor = new FetchXmlExecutor<T>(_client);
        return executor.StreamAsync(fetchXml, _options, ct);
    }

    /// <summary>
    /// Builds and executes the query, reading each row as <typeparamref name="TResult"/>: the rows of an aggregate
    /// query, whose properties are mapped to the aliases (<c>[JsonPropertyName("count")]</c>). The query is sent to
    /// the entity set of <typeparamref name="T"/> (or <see cref="FetchXmlOptions.EntitySet"/>), so
    /// <typeparamref name="TResult"/> needs no table mapping.
    /// </summary>
    /// <typeparam name="TResult">The type of a result row.</typeparam>
    public async Task<List<TResult>> ExecuteAsync<TResult>(CancellationToken ct = default)
    {
        var fetchXml = BuildFetchXml();
        _guard.Use();
        return await new FetchXmlExecutor<TResult>(_client).ExecuteAsync(fetchXml, OptionsForResult(), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Streams the query's rows as <typeparamref name="TResult"/>, page by page. See
    /// <see cref="ExecuteAsync{TResult}(CancellationToken)"/>.
    /// </summary>
    /// <typeparam name="TResult">The type of a result row.</typeparam>
    public IAsyncEnumerable<TResult> StreamAsync<TResult>(CancellationToken ct = default)
    {
        var fetchXml = BuildFetchXml();
        _guard.Use();
        return new FetchXmlExecutor<TResult>(_client).StreamAsync(fetchXml, OptionsForResult(), ct);
    }

    /// <summary>
    /// Builds the request for the query, without sending it, so it can be queued in a batch with
    /// <see cref="BatchBuilder.Add(DataverseRequest, out Models.BatchReference)"/> and its rows read with
    /// <see cref="Models.BatchOperationResult.GetEntities{T}"/>. The builder is consumed.
    /// </summary>
    /// <remarks>
    /// A batched query is one request, so it returns one page, where <see cref="ExecuteAsync"/> reads every page:
    /// the rows of <see cref="Top"/> or <see cref="Page"/>, and without them as many as Dataverse returns in one
    /// response (5,000). State the limit with <see cref="Top"/> when more rows could match.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The query is an aggregate: its rows are not <typeparamref name="T"/>.
    /// Use <see cref="ToRequest{TResult}"/>.</exception>
    // Checked 2026-12-10 (BatchReadContractTests): a query without top, page or count answers in a batch with one
    // response that carries morerecords. Needs live check: that the response stops at 5,000 rows.
    public DataverseRequest ToRequest()
    {
        var fetchXml = BuildFetchXml();
        ThrowIfAggregate(nameof(ToRequest));
        _guard.Use();
        return FetchXmlExecutor<T>.CreateRequest(fetchXml, _options);
    }

    /// <summary>
    /// Builds the request for a query whose rows are read as <typeparamref name="TResult"/>, such as an aggregate,
    /// without sending it: see <see cref="ToRequest"/> and <see cref="ExecuteAsync{TResult}(CancellationToken)"/>.
    /// Read the rows with <see cref="Models.BatchOperationResult.GetEntities{T}"/> of <typeparamref name="TResult"/>.
    /// The builder is consumed.
    /// </summary>
    /// <typeparam name="TResult">The type of a result row.</typeparam>
    public DataverseRequest ToRequest<TResult>()
    {
        var fetchXml = BuildFetchXml();
        _guard.Use();
        return FetchXmlExecutor<TResult>.CreateRequest(fetchXml, OptionsForResult());
    }

    // A result row has no table of its own: the query goes to the entity set of the table it reads.
    private FetchXmlOptions OptionsForResult() => new()
    {
        NoLock = _options.NoLock,
        IncludeFormattedValues = _options.IncludeFormattedValues,
        MaxPageSize = _options.MaxPageSize,
        EntitySet = _options.EntitySet ?? ODataPropertyNameCache.GetEntitySetName<T>()
    };

    private void ThrowIfAggregate(string method)
    {
        if (_aggregates.Count > 0 || AllLinks(_links).Any(l => l.Aggregates.Count > 0))
        {
            throw new InvalidOperationException(
                $"The query is an aggregate, whose rows are not {typeof(T).Name} records. Call {method}<TResult>() with a " +
                "type whose properties are mapped to the aliases.");
        }
    }

    // A table's logical name is all lowercase; it cannot be derived from the entity set name.
    private static string InferEntityLogicalName()
        => AttributeNameResolver.ResolveEntityLogicalName(typeof(T)) ?? typeof(T).Name.ToLowerInvariant();
}
