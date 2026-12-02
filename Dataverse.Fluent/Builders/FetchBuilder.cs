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

    /// <summary>Adds conditions joined with <c>or</c>; see the overload that takes a list.</summary>
    /// <param name="predicates">The conditions, at least one.</param>
    public FetchBuilder<T> AddFilterAny(params Expression<Func<T, bool>>[] predicates)
        => AddFilterAny((IEnumerable<Expression<Func<T, bool>>>)predicates);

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
    public string BuildFetchXml()
    {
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

        writer.WriteEndElement(); // entity
        writer.WriteEndElement(); // fetch

        writer.Flush();
        return sb.ToString();
    }

    /// <summary>
    /// Builds and executes the FetchXML query, returning all results.
    /// </summary>
    public async Task<List<T>> ExecuteAsync(CancellationToken ct = default)
    {
        var fetchXml = BuildFetchXml();
        _guard.Use();
        var executor = new FetchXmlExecutor<T>(_client);
        return await executor.ExecuteAsync(fetchXml, _options, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Streams results with automatic pagination for large datasets.
    /// </summary>
    public IAsyncEnumerable<T> StreamAsync(CancellationToken ct = default)
    {
        var fetchXml = BuildFetchXml();
        _guard.Use();
        var executor = new FetchXmlExecutor<T>(_client);
        return executor.StreamAsync(fetchXml, _options, ct);
    }

    // A table's logical name is all lowercase; it cannot be derived from the entity set name.
    private static string InferEntityLogicalName()
        => DataverseTypeMapping.ResolveEntityLogicalName(typeof(T)) ?? typeof(T).Name.ToLowerInvariant();
}
