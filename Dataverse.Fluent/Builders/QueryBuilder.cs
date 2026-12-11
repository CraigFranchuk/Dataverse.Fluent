using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders.Expressions;
using Dataverse.Fluent.Models;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for Dataverse queries (RetrieveMultiple via Web API).
/// Supports OData-style querying with optional strong typing to POCOs.
/// </summary>
/// <typeparam name="T">The POCO type to deserialize results into. Use [JsonPropertyName("logicalname")] attributes on properties for mapping.</typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="GetListAsync"/>, <see cref="GetPagedAsync(CancellationToken)"/>, <see cref="GetAllAsync"/>,
/// <see cref="StreamAsync"/>) mark the builder as consumed; subsequent calls will throw
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class QueryBuilder<T>
{
    private readonly IDataverseTransport _client;
    private readonly string _entitySet;

    private readonly ODataQueryOptions _options = new();
    private int? _top;
    private int? _pageSize;
    private bool _includeFormattedValues;
    private bool _includeCount;
    private SingleUseGuard _guard;

    internal QueryBuilder(IDataverseTransport client, string? entitySet = null)
    {
        _client = client;

        _entitySet = entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>();
    }

    /// <summary>
    /// Adds columns to <c>$select</c>. Repeated calls add to the columns already selected; a column selected twice is
    /// sent once.
    /// </summary>
    public QueryBuilder<T> Select(params string[] properties)
    {
        if (properties?.Length > 0)
        {
            ODataQueryOptions.AddSelect(_options.Select, properties);
        }
        return this;
    }

    /// <summary>
    /// Adds columns to <c>$select</c> using a lambda expression that defines which properties to include. Repeated calls
    /// add to the columns already selected; a column selected twice is sent once.
    /// </summary>
    /// <typeparam name="TProjection">The projection type (typically an anonymous type with selected properties).</typeparam>
    /// <param name="selector">Lambda expression defining the properties to select (e.g., e => new { e.Name, e.CreatedOn }).</param>
    public QueryBuilder<T> Select<TProjection>(Expression<Func<T, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        ODataQueryOptions.AddSelect(_options.Select, MemberPathExtractor.GetColumnNames(selector));

        return this;
    }

    /// <summary>
    /// Selects every column <typeparamref name="T"/> maps: its columns and lookups, but not its navigation properties,
    /// ignored or computed properties, or annotations. Without a <c>Select</c>, Dataverse returns every column of the
    /// table. Like <c>Select</c>, it adds to the columns already selected.
    /// </summary>
    public QueryBuilder<T> SelectAll()
    {
        ODataQueryOptions.AddSelect(_options.Select, ODataPropertyNameCache.GetSelectAllProperties<T>());
        return this;
    }

    /// <summary>
    /// Adds a raw $expand clause.
    /// </summary>
    /// <param name="expand">Raw OData expand string (e.g., "contact_customer_accounts($select=firstname,lastname)").</param>
    /// <exception cref="ArgumentException">A navigation property in <paramref name="expand"/> is already expanded.</exception>
    public QueryBuilder<T> Expand(string expand)
    {
        if (!string.IsNullOrWhiteSpace(expand))
        {
            ODataQueryOptions.AddExpand(_options.Expand, expand);
        }
        return this;
    }

    /// <summary>
    /// Adds an $expand clause for a navigation property with nested query options configured via a fluent builder.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
    /// <param name="navigationProperty">The navigation property name (e.g., "contact_customer_accounts").</param>
    /// <param name="configure">Optional action to configure $select, $filter, $orderby, $top and a nested $expand. A name
    /// does not say whether the property is single-valued, so every option is offered: use only $select, $filter and
    /// $expand for a single-valued one, which Dataverse refuses $orderby and $top on.</param>
    /// <exception cref="ArgumentException">The navigation property is already expanded: expand each one once, with all of
    /// its options in that call.</exception>
    public QueryBuilder<T> Expand<TRelated>(string navigationProperty, Action<CollectionExpandBuilder<TRelated>>? configure = null)
    {
        if (string.IsNullOrWhiteSpace(navigationProperty))
            throw new ArgumentException("Navigation property cannot be null or whitespace.", nameof(navigationProperty));

        var builder = new CollectionExpandBuilder<TRelated>(navigationProperty);
        configure?.Invoke(builder);
        ODataQueryOptions.AddExpand(_options.Expand, builder.Build());
        return this;
    }

    /// <summary>
    /// Adds an $expand clause for a single-valued navigation property of the model, such as
    /// <c>x =&gt; x.PrimaryContact</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
    /// <param name="navigation">The navigation property to expand.</param>
    /// <param name="configure">Optional action to configure $select, $filter and a nested $expand: Dataverse refuses
    /// $orderby and $top on a single-valued navigation property.</param>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>, or is
    /// already expanded.</exception>
    public QueryBuilder<T> Expand<TRelated>(Expression<Func<T, TRelated?>> navigation, Action<ExpandBuilder<TRelated>>? configure = null)
    {
        var builder = new ExpandBuilder<TRelated>(NavigationPropertyReader.ReadSingle<T>(navigation));
        configure?.Invoke(builder);
        ODataQueryOptions.AddExpand(_options.Expand, builder.Build());
        return this;
    }

    /// <summary>
    /// Adds an $expand clause for a collection-valued navigation property of the model, such as
    /// <c>x =&gt; x.Contacts</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
    /// <param name="navigation">The navigation property to expand.</param>
    /// <param name="configure">Optional action to configure nested $select, $filter, $orderby, $top on the expansion.</param>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>.</exception>
    /// <example>
    /// <code>
    /// client.Query&lt;Account&gt;().Expand(a =&gt; a.Contacts, e =&gt; e.Select(c =&gt; c.FullName).Top(5));
    /// </code>
    /// </example>
    // When a configure lambda compiles for both overloads, this one is meant: see NavigationPropertyReader.ReadSingle.
    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public QueryBuilder<T> Expand<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation, Action<CollectionExpandBuilder<TRelated>>? configure = null)
        => Expand(NavigationPropertyReader.Read<T>(navigation).Name, configure);

    /// <summary>
    /// Adds $filter clause (raw OData filter string).
    /// </summary>
    public QueryBuilder<T> Where(string filter)
    {
        if (!string.IsNullOrWhiteSpace(filter))
        {
            _options.Filter.Add(filter);
        }
        return this;
    }

    /// <summary>
    /// Adds a <c>$filter</c> group that matches when <b>any</b> of <paramref name="predicates"/> does: they are joined with <c>or</c>,
    /// and the group is combined with <c>and</c> with the rest of the filter. Use it for a list known only at run time;
    /// for a fixed one, write <c>||</c> inside one <c>Where</c>. A short list can be written inline:
    /// <c>WhereAny([a =&gt; a.StateCode == 0, a =&gt; a.Revenue &gt; 1000])</c>.
    /// </summary>
    /// <param name="predicates">The conditions, at least one. A condition that is always true makes the group always true,
    /// so it adds no filter; one that is always false drops out.</param>
    /// <example>
    /// <code>
    /// var prefixes = new[] { "Con", "Fab" };
    /// client.Query&lt;Account&gt;().WhereAny(prefixes.Select(p =&gt; (Expression&lt;Func&lt;Account, bool&gt;&gt;)(a =&gt; a.Name.StartsWith(p))));
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="predicates"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="predicates"/> or one of them is null.</exception>
    /// <exception cref="NotSupportedException">Every condition is always false, so no record could match.</exception>
    public QueryBuilder<T> WhereAny(IEnumerable<Expression<Func<T, bool>>> predicates)
        => Where(AnyOf.Combine(predicates, nameof(predicates)));


    /// <summary>
    /// Adds $filter clause using a lambda expression that is converted to OData syntax.
    /// </summary>
    /// <param name="predicate">Lambda expression defining the filter condition (e.g., x => x.Age > 18).</param>
    public QueryBuilder<T> Where(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var visitor = new ODataExpressionVisitor();
        var odataFilter = visitor.ToODataFilter(predicate);

        if (!string.IsNullOrWhiteSpace(odataFilter))
        {
            _options.Filter.Add(odataFilter);
        }

        return this;
    }

    /// <summary>
    /// Adds sort keys to <c>$orderby</c> (raw OData orderby string). Repeated calls add keys after the earlier ones; a key
    /// given twice is sent once.
    /// </summary>
    /// <exception cref="ArgumentException">A column is already sorted in the other direction.</exception>
    public QueryBuilder<T> OrderBy(string orderBy)
    {
        if (!string.IsNullOrWhiteSpace(orderBy))
        {
            ODataQueryOptions.AddOrderBy(_options.OrderBy, [orderBy]);
        }
        return this;
    }

    /// <summary>
    /// Adds sort keys to <c>$orderby</c> using a lambda expression. Repeated calls add keys after the earlier ones, as
    /// <c>ThenBy</c> would; a key given twice is sent once.
    /// Supports both single properties (e.g., x => x.Name) and multiple properties (e.g., x => new { x.Name, x.Revenue }).
    /// </summary>
    /// <typeparam name="TKey">The property or projection type.</typeparam>
    /// <param name="keySelector">Lambda expression defining the property or properties to order by.</param>
    /// <param name="descending">Whether to sort in descending order (default: false = ascending).</param>
    /// <exception cref="ArgumentException">A column is already sorted in the other direction.</exception>
    public QueryBuilder<T> OrderBy<TKey>(Expression<Func<T, TKey>> keySelector, bool descending = false)
    {
        ArgumentNullException.ThrowIfNull(keySelector);

        var direction = descending ? " desc" : " asc";
        ODataQueryOptions.AddOrderBy(_options.OrderBy, MemberPathExtractor.GetColumnNames(keySelector).Select(name => name + direction));

        return this;
    }

    /// <summary>
    /// Limits the total number of rows returned (<c>$top</c>).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>$top</c> is a limit, not a page size. Use <see cref="PageSize"/> to page through results. With
    /// <see cref="StreamAsync"/> and <see cref="GetAllAsync"/>, <c>Top</c> caps the total number of rows yielded across
    /// pages. Dataverse returns at most 5,000 rows per response, so with a <c>Top</c> above 5,000,
    /// <see cref="GetListAsync"/> and <see cref="GetListWithCountAsync"/> follow the next links to return up to that many.
    /// </para>
    /// <para>
    /// When an expand nests a one-to-many relationship (a collection with a nested expand, or a collection expanded inside
    /// another expand), Dataverse takes only <c>$select</c>, <c>$filter</c> and <c>$orderby</c> on the query: it refuses
    /// <c>$top</c> and <c>$count</c> with "Only $select, $filter and $orderby clauses can be provided at top level while
    /// doing $expand on nested one-to-many relationship" (0x80060888, checked 2026-12-05). <see cref="PageSize"/> is
    /// accepted, and <see cref="StreamAsync"/> and <see cref="GetAllAsync"/> apply <c>Top</c> without sending <c>$top</c>.
    /// </para>
    /// </remarks>
    public QueryBuilder<T> Top(int top)
    {
        _top = top > 0 ? top : throw new ArgumentOutOfRangeException(nameof(top));
        return this;
    }

    /// <summary>
    /// Sets the number of rows per page (<c>Prefer: odata.maxpagesize</c>) for <see cref="GetPagedAsync(CancellationToken)"/>,
    /// <see cref="GetListAsync"/>, and <see cref="GetNextPageAsync(PagedResult{T}, CancellationToken)"/>.
    /// </summary>
    /// <param name="pageSize">Rows per page, from 1 to 5,000 (the Dataverse maximum).</param>
    /// <remarks>
    /// Dataverse ignores <c>$top</c> when a page size is requested, so <see cref="Top"/> and
    /// <see cref="PageSize"/> cannot be combined on single-page requests.
    /// </remarks>
    public QueryBuilder<T> PageSize(int pageSize)
    {
        ThrowIfPageSizeOutOfRange(pageSize);
        _pageSize = pageSize;
        return this;
    }

    /// <summary>
    /// Not supported: the Dataverse Web API does not support the <c>$skip</c> query option.
    /// </summary>
    [Obsolete("Dataverse does not support $skip. Page with PageSize() and GetPagedAsync()/GetNextPageAsync(), or use StreamAsync().", error: true)]
    public QueryBuilder<T> Skip(int skip)
        => throw new NotSupportedException("Dataverse does not support the $skip query option.");

    /// <summary>
    /// Requests formatted values via Prefer header (adds @OData.Community.Display.V1.FormattedValue annotations).
    /// </summary>
    public QueryBuilder<T> IncludeFormattedValues(bool include = true)
    {
        _includeFormattedValues = include;
        return this;
    }

    /// <summary>
    /// Requests <c>@odata.count</c>, the number of records that match the query, with
    /// <see cref="GetPagedAsync(CancellationToken)"/>: it is returned as <see cref="PagedResult{T}.TotalCount"/>.
    /// <see cref="GetListWithCountAsync"/> requests the count itself; to count without reading rows, use
    /// <see cref="CountAsync"/>.
    /// </summary>
    /// <remarks>
    /// Like <c>$top</c>, Dataverse refuses <c>$count</c> when an expand nests a one-to-many relationship (see
    /// <see cref="Top"/>); <see cref="CountAsync"/> sends no expand.
    /// </remarks>
    public QueryBuilder<T> Count(bool include = true)
    {
        _includeCount = include;
        return this;
    }

    /// <summary>
    /// Executes the query and returns a single page of results: at most 5,000 rows, even when more match. To read
    /// every matching row use <see cref="GetAllAsync"/> or <see cref="StreamAsync"/>. With <see cref="Top"/> above
    /// 5,000 it returns up to that many rows, following the next links.
    /// </summary>
    /// <remarks>
    /// When neither <see cref="Top"/> nor <see cref="PageSize"/> is set and Dataverse reports more rows than the page
    /// holds, a warning is logged to the client's logger, because the list is then silently incomplete.
    /// </remarks>
    public async Task<List<T>> GetListAsync(CancellationToken ct = default)
    {
        ThrowIfTopAndPageSizeCombined();
        _guard.Use();
        var url = BuildUrl(includeTop: true, includeCount: _includeCount);
        var page = await ExecuteWithPreferences(url, _pageSize, nextPage: false, ct).ConfigureAwait(false);

        return await CollectUpToTopAsync(page, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the query and returns its first row, or <see langword="null"/> when no row matches. It sends
    /// <c>$top=1</c>, so Dataverse returns one row, not every match.
    /// </summary>
    /// <remarks>
    /// Which row is first is the one the query's order gives: add <see cref="OrderBy{TKey}(Expression{Func{T, TKey}}, bool)"/> when
    /// it matters. Use <see cref="SingleOrDefaultAsync"/> where a second match is a data error.
    /// <see cref="Top"/> and <see cref="PageSize"/> are not combined with it: the method states the limit itself. Like
    /// <see cref="Top"/>, it is refused by Dataverse when an expand nests a one-to-many relationship.
    /// </remarks>
    /// <exception cref="InvalidOperationException"><see cref="Top"/> or <see cref="PageSize"/> was called, or the builder
    /// was already executed.</exception>
    public async Task<T?> FirstOrDefaultAsync(CancellationToken ct = default)
    {
        var rows = await ReadRowsAsync(1, nameof(FirstOrDefaultAsync), ct).ConfigureAwait(false);
        return rows.Count == 0 ? default : rows[0];
    }

    /// <summary>
    /// Executes the query and returns its only row, or <see langword="null"/> when no row matches. It sends
    /// <c>$top=2</c>, and throws when both rows come back: a second match is an error, as it is from LINQ's
    /// <c>SingleOrDefault</c>.
    /// </summary>
    /// <remarks>
    /// See <see cref="FirstOrDefaultAsync"/> for <see cref="Top"/>, <see cref="PageSize"/> and expands. It reads at most
    /// two rows, so it says that more than one row matches, not how many.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The query matches more than one row; <see cref="Top"/> or
    /// <see cref="PageSize"/> was called; or the builder was already executed.</exception>
    public async Task<T?> SingleOrDefaultAsync(CancellationToken ct = default)
    {
        var rows = await ReadRowsAsync(2, nameof(SingleOrDefaultAsync), ct).ConfigureAwait(false);
        return rows.Count switch
        {
            0 => default,
            1 => rows[0],
            _ => throw new InvalidOperationException(
                $"The query on {_entitySet} matches more than one row, and SingleOrDefaultAsync expects at most one. " +
                "Narrow the filter, or use FirstOrDefaultAsync() where any match will do.")
        };
    }

    // Sends the query with a $top of its own. Top() and PageSize() are refused rather than overridden: a caller who set
    // either has stated a limit this method would contradict. A builder already used reports that first.
    private Task<List<T>> ReadRowsAsync(int top, string method, CancellationToken ct)
    {
        _guard.ThrowIfUsed();
        if (_top.HasValue || _pageSize.HasValue)
            throw new InvalidOperationException(
                $"{method} states its own limit, so it cannot follow {(_top.HasValue ? "Top()" : "PageSize()")}. " +
                "Leave it out, or use GetListAsync() to read the rows the query returns.");

        _top = top;
        return GetListAsync(ct);
    }

    /// <summary>
    /// Builds the request <see cref="GetListAsync"/> would send, without sending it, so the query can be queued in a
    /// batch with <see cref="BatchBuilder.Add(DataverseRequest, out BatchReference)"/> and its rows read with
    /// <see cref="BatchOperationResult.GetEntities{T}"/>. The builder is consumed.
    /// </summary>
    /// <remarks>
    /// A batched query is one request, so it returns one page: at most 5,000 rows, or <see cref="PageSize"/>, and
    /// nothing follows a next link. State the limit with <see cref="Top"/> when more rows could match, or run the
    /// query on its own with <see cref="GetAllAsync"/> or <see cref="StreamAsync"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException"><see cref="Top"/> is above 5,000, which takes several requests;
    /// <see cref="Top"/> and <see cref="PageSize"/> are combined; or the builder was already executed.</exception>
    public DataverseRequest ToRequest()
    {
        _guard.ThrowIfUsed();
        ThrowIfTopAndPageSizeCombined();
        if (_top > ODataPaging.MaxPageSize)
            throw new InvalidOperationException(
                $"Top({_top}) takes more than one request: Dataverse returns at most {ODataPaging.MaxPageSize} rows per response, " +
                "and a request built for a batch cannot follow the link to the next page. Use a Top of at most " +
                $"{ODataPaging.MaxPageSize}, or run the query on its own with GetListAsync().");

        var request = new DataverseRequest(HttpMethod.Get, BuildUrl(includeTop: true, includeCount: _includeCount));
        if (BuildPreferHeaders(_pageSize, _includeFormattedValues) is { } headers)
        {
            foreach (var header in headers)
                request.Headers[header.Key] = header.Value;
        }

        _guard.Use();
        return request;
    }

    // Dataverse returns at most 5,000 rows per response. A $top above that comes back as 5,000 rows and a next link
    // (confirmed 2026-11-18), so a single response would silently hold fewer rows than Top asked for.
    private async Task<List<T>> CollectUpToTopAsync(ODataCollectionResponse<T> page, CancellationToken ct)
    {
        var items = page.GetItems();
        WarnIfTruncated(items.Count, page.NextLink);
        if (_top is not { } top || top <= ODataPaging.MaxPageSize)
            return items;

        var followed = new HashSet<string>(StringComparer.Ordinal);
        while (items.Count < top && page.NextLink is { } nextLink)
        {
            ODataPaging.TrackNextLink(followed, nextLink);
            page = await ExecuteWithPreferences(nextLink, _pageSize, nextPage: true, ct).ConfigureAwait(false);
            items.AddRange(page.GetItems());
        }

        if (items.Count > top)
            items.RemoveRange(top, items.Count - top);
        return items;
    }

    /// <summary>
    /// Executes the query and returns a single page of results with pagination metadata.
    /// Pass the returned page to <see cref="GetNextPageAsync(PagedResult{T}, CancellationToken)"/> to fetch subsequent pages.
    /// </summary>
    /// <example>
    /// <code>
    /// var query = client.Query&lt;Account&gt;()
    ///     .Select(a =&gt; new { a.Name })
    ///     .PageSize(50)
    ///     .Count();
    ///
    /// var page = await query.GetPagedAsync();
    /// Console.WriteLine($"Got {page.Items.Count} of {page.TotalCount}");
    ///
    /// while (page.HasMorePages)
    /// {
    ///     page = await query.GetNextPageAsync(page);
    /// }
    /// </code>
    /// </example>
    public Task<PagedResult<T>> GetPagedAsync(CancellationToken ct = default)
        => GetPagedAsync(null, ct);

    /// <summary>
    /// Executes the query and returns the page after the one that gave <paramref name="continuationToken"/>, or the
    /// first page for <see langword="null"/>. For paging across requests, as a web endpoint does: the same query runs
    /// for every page, and the token is the only value carried from one request to the next.
    /// </summary>
    /// <param name="continuationToken">The <see cref="PagedResult{T}.ContinuationToken"/> of the page before, unchanged,
    /// or <see langword="null"/> for the first page.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// <para>
    /// The token is a position in the query, not the query. Build the query the same way for every page: the request
    /// is this builder's filter, order, columns, expands, count, page size and formatted values, with the token's
    /// position added. Dataverse refuses a token whose query has a different order (0x80041129); a different filter
    /// is not refused, and the page is then the rows of the new filter after that position.
    /// </para>
    /// <para>
    /// To page within one method, <see cref="GetNextPageAsync(PagedResult{T}, CancellationToken)"/> takes the page
    /// itself.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// app.MapGet("/accounts", async (string? page, IDataverseClient client, CancellationToken ct) =&gt;
    /// {
    ///     var result = await client.Query&lt;Account&gt;()
    ///         .Where(a =&gt; a.StateCode == 0)
    ///         .OrderBy(a =&gt; a.Name)
    ///         .PageSize(50)
    ///         .GetPagedAsync(page, ct);
    ///
    ///     return new { result.Items, next = result.ContinuationToken };
    /// });
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">A token is given and the query has no <see cref="PageSize"/>: the
    /// token does not hold the page size, and without one Dataverse returns up to 5,000 rows.</exception>
    /// <exception cref="ArgumentException"><paramref name="continuationToken"/> is not a continuation token.</exception>
    public async Task<PagedResult<T>> GetPagedAsync(string? continuationToken, CancellationToken ct = default)
    {
        ThrowIfTopAndPageSizeCombined();
        string? skipToken = null;
        if (continuationToken is not null)
        {
            if (!_pageSize.HasValue)
                throw new InvalidOperationException(
                    "A continuation token needs PageSize(): the token does not hold the page size, and without one Dataverse " +
                    "returns up to 5,000 rows. Call PageSize() with the size the first page was requested with.");
            skipToken = ContinuationToken.ToSkipToken(continuationToken, nameof(continuationToken));
        }

        _guard.Use();
        var url = BuildUrl(includeTop: true, includeCount: _includeCount);
        if (skipToken is not null)
            url += (url.Contains('?') ? "&" : "?") + "$skiptoken=" + Uri.EscapeDataString(skipToken);
        var page = await ExecuteWithPreferences(url, _pageSize, _includeFormattedValues, nextPage: skipToken is not null, ct).ConfigureAwait(false);

        return ToPagedResult(page, _pageSize, _includeFormattedValues);
    }

    /// <summary>
    /// Fetches the page following <paramref name="previousPage"/>, sending the preferences it was requested with: its
    /// page size, which Dataverse requires on every page (a next link alone falls back to 5,000 rows), and formatted
    /// values. A next link carries the query, but not these.
    /// </summary>
    /// <param name="previousPage">A page returned by <see cref="GetPagedAsync(CancellationToken)"/> or a previous call to this method.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// <para>
    /// The page holds what is needed, so this can be called on a new builder of the same type. A preference the builder
    /// sets is sent as well: its <see cref="PageSize"/> when the page has none, and <see cref="IncludeFormattedValues"/>.
    /// To fetch the next page in a later request, where the page is gone, pass its
    /// <see cref="PagedResult{T}.ContinuationToken"/> to <see cref="GetPagedAsync(string?, CancellationToken)"/>.
    /// </para>
    /// <para>
    /// This does not mark the builder as consumed, so it can be called repeatedly after <see cref="GetPagedAsync(CancellationToken)"/>.
    /// </para>
    /// </remarks>
    /// <exception cref="InvalidOperationException">Thrown when <paramref name="previousPage"/> is the last page.</exception>
    public async Task<PagedResult<T>> GetNextPageAsync(PagedResult<T> previousPage, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(previousPage);
        if (previousPage.NextLink is null)
            throw new InvalidOperationException("The previous page is the last page; there is no next page to fetch.");

        var pageSize = previousPage.PageSize ?? _pageSize;
        var formattedValues = previousPage.IncludesFormattedValues || _includeFormattedValues;
        var page = await ExecuteWithPreferences(previousPage.NextLink, pageSize, formattedValues, nextPage: true, ct).ConfigureAwait(false);

        return ToPagedResult(page, pageSize, formattedValues);
    }

    /// <summary>
    /// Fetches all pages automatically and returns the complete list of results.
    /// Follows <c>@odata.nextLink</c> until all pages are consumed.
    /// </summary>
    /// <remarks>
    /// Dataverse limits individual responses to 5,000 records. This method automatically
    /// follows pagination links to retrieve the entire result set (capped by <see cref="Top"/>, if set).
    /// For large datasets, prefer <see cref="StreamAsync"/> to reduce memory pressure.
    /// </remarks>
    /// <param name="pageSize">Records per page (max 5,000). Defaults to 5,000 for maximum throughput.</param>
    /// <param name="ct">Cancellation token.</param>
    public async Task<List<T>> GetAllAsync(int pageSize = 5000, CancellationToken ct = default)
    {
        ThrowIfPageSizeOutOfRange(pageSize);
        _guard.Use();
        var results = new List<T>();

        await foreach (var entity in StartStream(pageSize, ct).ConfigureAwait(false))
        {
            results.Add(entity);
        }

        return results;
    }

    /// <summary>
    /// Streams all results asynchronously with automatic pagination (low memory usage).
    /// </summary>
    /// <param name="pageSize">Records per page (1 to 5,000), sent as <c>Prefer: odata.maxpagesize</c>.</param>
    /// <param name="ct">Cancellation token. A token passed with <c>WithCancellation</c> is honoured too.</param>
    /// <remarks>
    /// <para>If <see cref="Top"/> is set, streaming stops after that many rows.</para>
    /// <para>
    /// The builder is consumed, the page size checked and the request built when this is called, not when the stream is
    /// first read: a later change to the builder does not change what is sent, and a second terminal call throws at once.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageSize"/> is outside 1 to 5,000.</exception>
    /// <exception cref="InvalidOperationException">The builder has already been executed.</exception>
    public IAsyncEnumerable<T> StreamAsync(int pageSize = 2000, CancellationToken ct = default)
    {
        ThrowIfPageSizeOutOfRange(pageSize);
        _guard.Use();

        return StartStream(pageSize, ct);
    }

    /// <summary>
    /// Returns the number of records that match the configured <c>$filter</c>, up to 5,000. <c>$top</c> and
    /// <c>$orderby</c> are ignored.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Without a filter this sends <c>GET {set}/$count</c>. With one it sends
    /// <c>GET {set}?$filter=...&amp;$count=true</c> for a single row and reads only <c>@odata.count</c>: Dataverse
    /// applies a <c>$filter</c> on the <c>/$count</c> segment to the count itself, not to the records. The row is not
    /// read into <typeparamref name="T"/>; a <c>Select</c> on the query limits its columns.
    /// </para>
    /// <para>
    /// Dataverse caps the count at 5,000: a result of 5,000 means "5,000 or more". To count a larger
    /// set, use <see cref="IDataverseClient.Aggregate{T}"/> with <c>Count(alias)</c>, or a FetchXML aggregate.
    /// </para>
    /// </remarks>
    public async Task<long> CountAsync(CancellationToken ct = default)
    {
        _guard.Use();

        if (ODataQueryOptions.CombineFilters(_options.Filter) is { } filter)
        {
            // Dataverse returns at least one row with the count ($top=0 is refused, checked 2026-12-02). Only the count is
            // read, so a row that does not fit T cannot fail the count, and the columns already selected keep the row small.
            var url = $"{_entitySet}?$filter={Uri.EscapeDataString(filter)}&$count=true";
            if (_options.Select.Count > 0)
                url += "&$select=" + Uri.EscapeDataString(string.Join(",", _options.Select));

            var headers = new Dictionary<string, string> { ["Prefer"] = ODataPaging.MaxPageSizePreference(1) };
            var page = await RequestSender.ExecuteAsync<CountOnly>(_client, HttpMethod.Get, url, headers, ct).ConfigureAwait(false);
            return page?.Count
                ?? throw new InvalidOperationException("Dataverse did not return @odata.count for the count request.");
        }

        // $count returns a bare number as text/plain rather than JSON.
        var request = new DataverseRequest(HttpMethod.Get, _entitySet + "/$count") { Headers = { ["Accept"] = "text/plain" } };

        using var response = await RequestSender.SendAsync(_client, request, ct).ConfigureAwait(false);
        var text = await response.ReadStringAsync(ct).ConfigureAwait(false);
        return long.Parse(text.Trim(), System.Globalization.CultureInfo.InvariantCulture);
    }

    // The count of a collection response, without its rows.
    private sealed class CountOnly
    {
        [JsonPropertyName("@odata.count")]
        public long? Count { get; set; }
    }

    /// <summary>
    /// Executes the query and returns results together with the number of records that match it
    /// (<c>@odata.count</c>), which it always requests: <see cref="Count"/> is not needed. Like
    /// <see cref="GetListAsync"/>, this returns a single page of at most 5,000 rows, and logs a warning when rows are left
    /// behind without a limit having been set.
    /// </summary>
    /// <remarks>
    /// The count is of every matching record, not of the rows returned, and Dataverse caps it at 5,000: a count of 5,000
    /// means "5,000 or more". To count a larger set, use <see cref="IDataverseClient.Aggregate{T}"/> with
    /// <c>Count(alias)</c>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Dataverse did not return <c>@odata.count</c>.</exception>
    public async Task<(List<T> Items, long TotalCount)> GetListWithCountAsync(CancellationToken ct = default)
    {
        ThrowIfTopAndPageSizeCombined();
        _guard.Use();
        var url = BuildUrl(includeTop: true, includeCount: true);
        var page = await ExecuteWithPreferences(url, _pageSize, nextPage: false, ct).ConfigureAwait(false);
        var count = page.Count
            ?? throw new InvalidOperationException("Dataverse did not return @odata.count for the query, although it was requested.");
        return (await CollectUpToTopAsync(page, ct).ConfigureAwait(false), count);
    }

    // Takes everything the stream sends from the builder now, then returns the iterator that sends it, so a change to the
    // builder after StreamAsync() or GetAllAsync() was called does not change the request.
    private IAsyncEnumerable<T> StartStream(int pageSize, CancellationToken ct)
    {
        // Page size goes in Prefer: odata.maxpagesize (re-sent on every page, as Dataverse requires).
        // $top is deliberately not sent: it is a total limit that disables paging, and Dataverse
        // ignores it alongside maxpagesize. Top() is therefore enforced client-side.
        var effectivePageSize = _top.HasValue ? Math.Min(pageSize, _top.Value) : pageSize;

        // $count is not requested either: the stream has nowhere to surface it.
        var url = BuildUrl(includeTop: false, includeCount: false);
        return StreamCore(url, effectivePageSize, _top ?? int.MaxValue, _includeFormattedValues, ct);
    }

    private async IAsyncEnumerable<T> StreamCore(
        string url,
        int pageSize,
        int limit,
        bool formattedValues,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
    {
        string? nextLink = url;
        var remaining = limit;
        var followed = new HashSet<string>(StringComparer.Ordinal);

        while (!string.IsNullOrEmpty(nextLink))
        {
            // The first request is the query's own URL; every later one is a next link.
            var page = await ExecuteWithPreferences(nextLink, pageSize, formattedValues, nextPage: followed.Count > 0, ct).ConfigureAwait(false);

            foreach (var entity in page.GetItems())
            {
                yield return entity;
                if (--remaining == 0)
                    yield break;
            }

            nextLink = page.NextLink;
            if (!string.IsNullOrEmpty(nextLink))
                ODataPaging.TrackNextLink(followed, nextLink);
        }
    }

    // With neither Top() nor PageSize(), the caller did not ask for a limit, so a next link means rows were left
    // behind without the caller having said so: the "why do I only have 5,000 records" bug.
    private void WarnIfTruncated(int returned, string? nextLink)
    {
        if (_top.HasValue || _pageSize.HasValue || string.IsNullOrEmpty(nextLink))
            return;

        _client.Logger.LogWarning(
            "The query on {EntitySet} returned {RowCount} rows and Dataverse has more: GetListAsync and GetListWithCountAsync " +
            "return one page, at most 5,000 rows. Use GetAllAsync() or StreamAsync() to read every row, or Top() or " +
            "PageSize() to state the limit.",
            _entitySet, returned);
    }

    private static void ThrowIfPageSizeOutOfRange(int pageSize)
    {
        if (pageSize <= 0 || pageSize > ODataPaging.MaxPageSize)
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, $"Page size must be between 1 and {ODataPaging.MaxPageSize}.");
    }

    // Dataverse ignores $top when odata.maxpagesize is present, so the combination would silently
    // return a full page instead of the requested limit.
    private void ThrowIfTopAndPageSizeCombined()
    {
        if (_top.HasValue && _pageSize.HasValue)
            throw new InvalidOperationException(
                "Top() and PageSize() cannot be combined on a single-page request: Dataverse ignores $top when a page size is requested. " +
                "Use Top() to limit the results, PageSize() to page through them, or StreamAsync()/GetAllAsync() to page with an overall limit.");
    }

    // Builds the relative URL portion (without base)
    private string BuildUrl(bool includeTop, bool includeCount)
    {
        var parts = new List<string>(8);

        _options.AppendTo(parts);

        if (includeCount)
            parts.Add("$count=true");

        if (includeTop && _top.HasValue)
            parts.Add($"$top={_top.Value}");

        return parts.Count == 0 ? _entitySet : _entitySet + "?" + string.Join("&", parts);
    }

    // Executes one page with optional Prefer headers, deserializing the response stream straight into
    // the typed envelope. A next link may be longer than the query's own URL (see RequestSender).
    private Task<ODataCollectionResponse<T>> ExecuteWithPreferences(string url, int? pageSize, bool nextPage, CancellationToken ct)
        => ExecuteWithPreferences(url, pageSize, _includeFormattedValues, nextPage, ct);

    private async Task<ODataCollectionResponse<T>> ExecuteWithPreferences(string url, int? pageSize, bool formattedValues, bool nextPage, CancellationToken ct)
    {
        var headers = BuildPreferHeaders(pageSize, formattedValues);
        if (_options.Expand.Count == 0)
        {
            return await RequestSender.ExecuteAsync<ODataCollectionResponse<T>>(_client, HttpMethod.Get, url, headers, nextPage, ct).ConfigureAwait(false)
                ?? new ODataCollectionResponse<T>();
        }

        // With an expand the page is parsed first, to see whether Dataverse cut an expanded collection short: the link to
        // the rest has nowhere to go in the model (see ExpandedCollections). The records are then read from the parsed
        // page's own bytes (#328).
        using var page = await RequestSender.ExecuteJsonDocumentAsync(_client, url, headers, nextPage, ct).ConfigureAwait(false);
        if (page?.RootElement is not { ValueKind: JsonValueKind.Object } root)
            return new ODataCollectionResponse<T>();

        ExpandedCollections.WarnIfCutShortInQuery(_client.Logger, _entitySet, root);
        return root.Deserialize<ODataCollectionResponse<T>>(JsonDefaults.CaseInsensitive) ?? new ODataCollectionResponse<T>();
    }

    private static Dictionary<string, string>? BuildPreferHeaders(int? pageSize, bool formattedValues)
    {
        var preferValues = new List<string>(2);
        if (ODataPaging.IncludeAnnotationsPreference(typeof(T), formattedValues) is { } annotations)
            preferValues.Add(annotations);
        if (pageSize.HasValue)
            preferValues.Add(ODataPaging.MaxPageSizePreference(pageSize.Value));

        return preferValues.Count > 0
            ? new Dictionary<string, string> { ["Prefer"] = string.Join(",", preferValues) }
            : null;
    }

    private static PagedResult<T> ToPagedResult(ODataCollectionResponse<T> response, int? pageSize, bool formattedValues)
        => new(response.GetItems(), response.NextLink, response.Count, pageSize, formattedValues);
}