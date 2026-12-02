using System.Linq.Expressions;
using System.Text;
using System.Text.Json;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for Dataverse server-side aggregations using the OData <c>$apply</c> query option.
/// Supports <c>groupby</c> and the standard aggregate methods (<c>sum</c>, <c>average</c>, <c>min</c>,
/// <c>max</c>, <c>countdistinct</c>) as well as record counting (<c>$count</c>), with an optional
/// leading <c>filter(...)</c> transform.
/// </summary>
/// <typeparam name="T">The POCO type describing the source entity. Property names are resolved using the
/// same conventions as <see cref="QueryBuilder{T}"/> (registered resolvers, <see cref="DataverseColumnAttribute"/>,
/// <c>[JsonPropertyName]</c>, then lowercase member name).</typeparam>
/// <remarks>
/// <para>
/// An alias is an OData identifier: a letter or underscore, then letters, digits or underscores, at most 128 characters.
/// Each alias names one value in a result row, so it must differ from the other aliases and from the grouped columns.
/// </para>
/// <para>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// The terminal method <see cref="GetListAsync{TResult}"/> marks the builder as consumed; subsequent calls will throw
/// <see cref="InvalidOperationException"/>.
/// </para>
/// </remarks>
public sealed class AggregateBuilder<T>
{
    private readonly IDataverseTransport _client;
    private readonly string _entitySet;

    private readonly List<string> _groupByProperties = [];
    private readonly List<string> _aggregateExpressions = [];
    private readonly List<string> _aliases = [];
    private readonly List<string> _filters = [];
    private bool _includeFormattedValues;
    private SingleUseGuard _guard;

    internal AggregateBuilder(IDataverseTransport client, string? entitySet = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _entitySet = entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>();
    }

    /// <summary>
    /// Adds a leading <c>filter(...)</c> transform using a raw OData filter string.
    /// The filter is applied before grouping and aggregation. Repeated calls are combined with <c>and</c>.
    /// </summary>
    public AggregateBuilder<T> Where(string filter)
    {
        if (!string.IsNullOrWhiteSpace(filter))
        {
            _filters.Add(filter);
        }
        return this;
    }

    /// <summary>
    /// Adds a <c>filter(...)</c> group, applied before grouping and aggregation, that matches when <b>any</b> of <paramref name="predicates"/> does: they are joined with <c>or</c>,
    /// and the group is combined with <c>and</c> with the rest of the filter. Use it for a list known only at run time;
    /// for a fixed one, write <c>||</c> inside one <c>Where</c>. A short list can be written inline:
    /// <c>WhereAny([a =&gt; a.StateCode == 0, a =&gt; a.Revenue &gt; 1000])</c>.
    /// </summary>
    /// <param name="predicates">The conditions, at least one. A condition that is always true makes the group always true,
    /// so it adds no filter; one that is always false drops out.</param>
    /// <example>
    /// <code>
    /// var prefixes = new[] { "Con", "Fab" };
    /// client.Aggregate&lt;Account&gt;().WhereAny(prefixes.Select(p =&gt; (Expression&lt;Func&lt;Account, bool&gt;&gt;)(a =&gt; a.Name.StartsWith(p))));
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="predicates"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="predicates"/> or one of them is null.</exception>
    /// <exception cref="NotSupportedException">Every condition is always false, so no record could match.</exception>
    public AggregateBuilder<T> WhereAny(IEnumerable<Expression<Func<T, bool>>> predicates)
        => Where(AnyOf.Combine(predicates, nameof(predicates)));


    /// <summary>
    /// Adds a leading <c>filter(...)</c> transform using a lambda expression converted to OData syntax.
    /// The filter is applied before grouping and aggregation. Repeated calls are combined with <c>and</c>.
    /// </summary>
    /// <param name="predicate">Lambda expression defining the filter condition (e.g., x =&gt; x.Revenue &gt; 1000000).</param>
    public AggregateBuilder<T> Where(Expression<Func<T, bool>> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var visitor = new ODataExpressionVisitor();
        var odataFilter = visitor.ToODataFilter(predicate);

        if (!string.IsNullOrWhiteSpace(odataFilter))
        {
            _filters.Add(odataFilter);
        }

        return this;
    }

    /// <summary>
    /// Adds one or more grouping properties to a <c>groupby((...))</c> transform.
    /// Can be a single property (e.g., x =&gt; x.Industry), a projection of several
    /// (e.g., x =&gt; new { x.Industry, x.StateCode }), or a column of a related record reached through a single-valued
    /// navigation property (e.g., x =&gt; x.Currency!.CurrencyName, sent as <c>transactioncurrencyid/currencyname</c>).
    /// </summary>
    /// <typeparam name="TKey">The property or projection type.</typeparam>
    /// <param name="keySelector">Lambda expression selecting the grouping property or properties.</param>
    /// <remarks>
    /// A column of a related record is how to group by a lookup, which <c>$apply</c> cannot group by directly. As checked
    /// against Dataverse on 2026-12-02:
    /// <list type="bullet">
    /// <item>It comes back named <c>{related table}_{column}</c>, such as <c>transactioncurrency_currencyname</c>: map the
    /// result property to that name.</item>
    /// <item>Records whose lookup is empty are left out of every group, so counts and sums cover only records that have a
    /// related record.</item>
    /// <item>A path to a user (<c>owninguser</c>, <c>createdby</c>) fails inside Dataverse. Group those with a FetchXML
    /// aggregate.</item>
    /// </list>
    /// </remarks>
    /// <exception cref="NotSupportedException">A selected property is a lookup: OData <c>$apply</c> cannot group by a
    /// lookup's value. Group by a column of the related record instead.</exception>
    /// <exception cref="ArgumentException">A selected member is not a column, or is a related record's lookup, a collection,
    /// or more than one related record away, which Dataverse refuses.</exception>
    public AggregateBuilder<T> GroupBy<TKey>(Expression<Func<T, TKey>> keySelector)
    {
        ArgumentNullException.ThrowIfNull(keySelector);

        foreach (var name in GroupByColumns.Read<T>(keySelector))
        {
            if (!name.Contains('/', StringComparison.Ordinal))
                ThrowIfLookup(name);
            if (!_groupByProperties.Contains(name))
            {
                _groupByProperties.Add(name);
            }
        }

        return this;
    }

    /// <summary>
    /// Adds a <c>sum</c> aggregate over the selected numeric property.
    /// </summary>
    /// <param name="selector">Lambda expression selecting the property to sum.</param>
    /// <param name="alias">The alias name the aggregated value is projected to in the result.</param>
    public AggregateBuilder<T> Sum<TProperty>(Expression<Func<T, TProperty>> selector, string alias)
        => AddAggregate(selector, "sum", alias);

    /// <summary>
    /// Adds an <c>average</c> aggregate over the selected numeric property.
    /// </summary>
    /// <param name="selector">Lambda expression selecting the property to average.</param>
    /// <param name="alias">The alias name the aggregated value is projected to in the result.</param>
    public AggregateBuilder<T> Average<TProperty>(Expression<Func<T, TProperty>> selector, string alias)
        => AddAggregate(selector, "average", alias);

    /// <summary>
    /// Adds a <c>min</c> aggregate over the selected property.
    /// </summary>
    /// <param name="selector">Lambda expression selecting the property to take the minimum of.</param>
    /// <param name="alias">The alias name the aggregated value is projected to in the result.</param>
    public AggregateBuilder<T> Min<TProperty>(Expression<Func<T, TProperty>> selector, string alias)
        => AddAggregate(selector, "min", alias);

    /// <summary>
    /// Adds a <c>max</c> aggregate over the selected property.
    /// </summary>
    /// <param name="selector">Lambda expression selecting the property to take the maximum of.</param>
    /// <param name="alias">The alias name the aggregated value is projected to in the result.</param>
    public AggregateBuilder<T> Max<TProperty>(Expression<Func<T, TProperty>> selector, string alias)
        => AddAggregate(selector, "max", alias);

    /// <summary>
    /// Adds a <c>countdistinct</c> aggregate over the selected property.
    /// </summary>
    /// <param name="selector">Lambda expression selecting the property to count distinct values of.</param>
    /// <param name="alias">The alias name the aggregated value is projected to in the result.</param>
    public AggregateBuilder<T> CountDistinct<TProperty>(Expression<Func<T, TProperty>> selector, string alias)
        => AddAggregate(selector, "countdistinct", alias);

    /// <summary>
    /// Requests formatted values: the label of a grouped choice column (<c>statecode</c> 0 as <c>Active</c>) and the
    /// display form of an aggregate (<c>$60,500,000.00</c>). Read one with a result property named
    /// <c>column@OData.Community.Display.V1.FormattedValue</c> or <c>alias@OData.Community.Display.V1.FormattedValue</c>.
    /// </summary>
    /// <param name="include">Whether to request formatted values. Defaults to <c>true</c>.</param>
    /// <remarks>
    /// There is no <c>OrderBy</c> or <c>Top</c>: Dataverse refuses <c>$orderby</c> with <c>$apply</c>, by an alias or a
    /// grouped column, and accepts <c>$top</c> but applies it before any order, so it would return groups in no chosen
    /// order (checked 2026-12-02). To read the top groups by a value, use a FetchXML aggregate with <c>top</c> and
    /// <c>&lt;order alias="..." descending="true"/&gt;</c> through <see cref="IDataverseClient.Fetch{T}"/>.
    /// </remarks>
    public AggregateBuilder<T> IncludeFormattedValues(bool include = true)
    {
        _includeFormattedValues = include;
        return this;
    }

    /// <summary>
    /// Adds a record count aggregate (<c>$count as alias</c>).
    /// </summary>
    /// <param name="alias">The alias name the record count is projected to in the result.</param>
    public AggregateBuilder<T> Count(string alias)
    {
        AddAlias(alias);
        _aggregateExpressions.Add($"$count as {alias}");
        return this;
    }

    private AggregateBuilder<T> AddAggregate<TProperty>(Expression<Func<T, TProperty>> selector, string aggregateMethod, string alias)
    {
        ArgumentNullException.ThrowIfNull(selector);

        ValidateAlias(alias);

        var propertyName = ExtractSinglePropertyName(selector);
        ThrowIfLookup(propertyName);
        AddAlias(alias);
        _aggregateExpressions.Add($"{propertyName} with {aggregateMethod} as {alias}");
        return this;
    }

    /// <summary>
    /// Executes the aggregation and deserializes each result row into <typeparamref name="TResult"/>.
    /// Use <c>[JsonPropertyName("alias")]</c> on the result type's properties to map the aliases
    /// (and grouped property logical names) produced by the query.
    /// </summary>
    /// <typeparam name="TResult">The POCO type to deserialize each aggregation row into.</typeparam>
    /// <param name="ct">Cancellation token.</param>
    /// <remarks>
    /// <para>
    /// Give the result properties nullable types (<c>decimal?</c>, <c>int?</c>). Dataverse leaves an aggregate over rows
    /// that have no value out of the row (measured 2026-12-02): a nullable property then reads <c>null</c>, but a
    /// non-nullable one reads <c>0</c>, even for a <c>max</c>. A grouped column that is empty in some rows is <c>null</c>
    /// too.
    /// </para>
    /// <para>
    /// When Dataverse returns the rows in pages, the next links are followed and every row is returned.
    /// </para>
    /// </remarks>
    /// <exception cref="JsonException">A row could not be read into <typeparamref name="TResult"/>; the message names the
    /// type and, for a <c>null</c> read into a non-nullable property, says to make it nullable.</exception>
    public async Task<List<TResult>> GetListAsync<TResult>(CancellationToken ct = default)
    {
        // Built first: an aggregation that is not valid throws without consuming the builder.
        string? url = _entitySet + "?$apply=" + Uri.EscapeDataString(BuildApply());
        _guard.Use();

        // Sent on every page: a next link carries the query but not the preferences.
        Dictionary<string, string>? headers = _includeFormattedValues
            ? new() { ["Prefer"] = ODataPaging.FormattedValuesPreference }
            : null;
        var rows = new List<TResult>();
        var followed = new HashSet<string>(StringComparer.Ordinal);

        while (url is not null)
        {
            var page = await ReadPageAsync<TResult>(url, headers, nextPage: followed.Count > 0, ct).ConfigureAwait(false);
            if (page is null)
                break;

            rows.AddRange(page.GetItems());
            url = page.NextLink;
            if (url is not null)
                ODataPaging.TrackNextLink(followed, url);
        }

        return rows;
    }

    private async Task<Models.ODataCollectionResponse<TResult>?> ReadPageAsync<TResult>(string url, Dictionary<string, string>? headers, bool nextPage, CancellationToken ct)
    {
        try
        {
            return await RequestSender.ExecuteAsync<Models.ODataCollectionResponse<TResult>>(_client, HttpMethod.Get, url, headers, nextPage, ct).ConfigureAwait(false);
        }
        catch (JsonException ex)
        {
            throw new JsonException(
                $"The aggregate results could not be read into {typeof(TResult).Name}: {ex.Message} An aggregate over rows that " +
                "have no value, and a grouped column that is empty, are null: give the result property a nullable type, such " +
                "as decimal? or int?.", ex.Path, ex.LineNumber, ex.BytePositionInLine, ex);
        }
    }

    // Assembles the $apply transform string in canonical order: filter(...)/groupby((...),aggregate(...)).
    internal string BuildApply()
    {
        if (_aggregateExpressions.Count == 0 && _groupByProperties.Count == 0)
        {
            throw new InvalidOperationException(
                "An aggregation must specify at least one aggregate (e.g., Sum/Average/Min/Max/CountDistinct/Count) or a GroupBy.");
        }

        // Checked here rather than when the alias is added, so it does not depend on the order of GroupBy and the aggregates.
        if (_aliases.FirstOrDefault(a => _groupByProperties.Contains(a, StringComparer.Ordinal)) is { } clash)
        {
            throw new InvalidOperationException(
                $"The alias '{clash}' is also a grouped column, so a result row would have two values named '{clash}'. " +
                "Choose another alias.");
        }

        var sb = new StringBuilder();

        if (ODataQueryOptions.CombineFilters(_filters) is { } filter)
        {
            sb.Append("filter(").Append(filter).Append(")/");
        }

        var aggregate = _aggregateExpressions.Count > 0
            ? "aggregate(" + string.Join(",", _aggregateExpressions) + ")"
            : null;

        if (_groupByProperties.Count > 0)
        {
            sb.Append("groupby((").Append(string.Join(",", _groupByProperties)).Append(')');
            if (aggregate != null)
            {
                sb.Append(',').Append(aggregate);
            }
            sb.Append(')');
        }
        else
        {
            sb.Append(aggregate);
        }

        return sb.ToString();
    }

    // An alias is written into $apply as it is, so anything but an identifier would change the query: "total revenue"
    // or "n,name with max as x" add text Dataverse reads as more of the transform.
    private static void ValidateAlias(string alias)
    {
        if (string.IsNullOrWhiteSpace(alias))
        {
            throw new ArgumentException("Aggregate alias cannot be null or whitespace.", nameof(alias));
        }

        if (alias.Length > 128 || !(char.IsLetter(alias[0]) || alias[0] == '_') || !alias.All(c => char.IsLetterOrDigit(c) || c == '_'))
        {
            throw new ArgumentException(
                $"'{alias}' is not a valid aggregate alias. An alias is a letter or underscore followed by letters, digits or " +
                "underscores, at most 128 characters, such as totalrevenue or total_revenue.", nameof(alias));
        }
    }

    private void AddAlias(string alias)
    {
        ValidateAlias(alias);
        if (_aliases.Contains(alias, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"The alias '{alias}' is already used by another aggregate. Each aggregate needs its own alias.", nameof(alias));
        }

        _aliases.Add(alias);
    }

    // Dataverse rejects a lookup in $apply under every name: "_ownerid_value" is not an attribute there, and
    // "ownerid" is a navigation property, not a value. A lookup is read and selected as _{column}_value. Pinned, with the
    // alternative the message gives, by Contracts/AggregateContractTests in the integration tests.
    private static void ThrowIfLookup(string propertyName)
    {
        if (propertyName.Length > "__value".Length && propertyName.StartsWith('_') && propertyName.EndsWith("_value", StringComparison.Ordinal))
        {
            throw new NotSupportedException(
                $"'{propertyName}' is a lookup, which OData $apply cannot group or aggregate by. Group by a column of the " +
                "related record through its navigation property, such as GroupBy(a => a.PrimaryContact!.FullName), or use a " +
                "FetchXML aggregate, which supports lookups (client.Fetch<T>(fetchXml) with <fetch aggregate=\"true\">).");
        }
    }

    private static string ExtractSinglePropertyName<TProperty>(Expression<Func<T, TProperty>> selector)
    {
        var names = MemberPathExtractor.GetColumnNames(selector);
        if (names.Count != 1)
        {
            throw new ArgumentException("Aggregate selector must reference exactly one property.", nameof(selector));
        }
        return names[0];
    }
}
