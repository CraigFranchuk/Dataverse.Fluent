using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Dataverse.Fluent.Builders.Expressions;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for delta (change tracking) queries in Dataverse.
/// Supports initial delta queries and subsequent polling with the delta link of a previous result.
/// </summary>
/// <typeparam name="T">The POCO type to deserialize results into.</typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="ExecuteAsync"/>, <see cref="StreamAsync"/>) mark the builder as consumed;
/// subsequent calls will throw <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class DeltaBuilder<T>
{
    private readonly IDataverseTransport _client;
    private readonly string _entitySet;

    private readonly ODataQueryOptions _options = new();
    private string? _deltaLink;
    private bool _includeFormattedValues;
    private readonly Dictionary<string, string> _customHeaders = new(StringComparer.OrdinalIgnoreCase);
    private SingleUseGuard _guard;

    internal DeltaBuilder(IDataverseTransport client, string? entitySet = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));

        _entitySet = entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>();
    }

    /// <summary>
    /// Reads only the changes since a previous delta query, by requesting its delta link.
    /// </summary>
    /// <param name="deltaLink">
    /// The <see cref="DeltaResults{T}.DeltaLink"/> of a previous result: the whole <c>@odata.deltaLink</c> URL, such as
    /// <c>https://org.crm.dynamics.com/api/data/v9.2/accounts?$select=name&amp;$deltatoken=919042!08/22/2017</c>, not
    /// only its <c>$deltatoken</c> value.
    /// </param>
    /// <returns>The current builder instance for chaining.</returns>
    /// <exception cref="ArgumentException"><paramref name="deltaLink"/> is empty, or is not a delta link.</exception>
    /// <exception cref="InvalidOperationException"><see cref="Select(string[])"/> was called: the delta link keeps the
    /// columns of the query that returned it.</exception>
    public DeltaBuilder<T> Since(string deltaLink)
    {
        if (string.IsNullOrWhiteSpace(deltaLink))
        {
            throw new ArgumentException("The delta link cannot be null or empty.", nameof(deltaLink));
        }

        if (!deltaLink.Contains("deltatoken=", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Since takes the DeltaLink of a previous result: the whole @odata.deltaLink URL, which holds the query and a " +
                "$deltatoken. A bare token cannot be sent on its own.", nameof(deltaLink));
        }

        if (_options.Select.Count > 0)
            throw SelectWithSince();

        _deltaLink = deltaLink;
        return this;
    }

    /// <summary>
    /// Adds columns to <c>$select</c> on an initial delta query. Repeated calls add to the columns already selected; a
    /// column selected twice is sent once.
    /// </summary>
    /// <param name="properties">Array of property names to select.</param>
    /// <returns>The current builder instance for chaining.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Since"/> was called: the delta link keeps the columns of the
    /// query that returned it, so a later <c>Select</c> could not take effect.</exception>
    public DeltaBuilder<T> Select(params string[] properties)
    {
        if (properties?.Length > 0)
        {
            ThrowIfSince();
            ODataQueryOptions.AddSelect(_options.Select, properties);
        }
        return this;
    }

    /// <summary>
    /// Adds columns to <c>$select</c> on an initial delta query, using a lambda expression (e.g.,
    /// <c>x =&gt; new { x.Name, x.Revenue }</c>). Repeated calls add to the columns already selected; a column selected
    /// twice is sent once.
    /// </summary>
    /// <typeparam name="TProjection">The projection type (typically an anonymous type with selected properties).</typeparam>
    /// <param name="selector">Lambda expression defining the properties to select.</param>
    /// <returns>The current builder instance for chaining.</returns>
    /// <exception cref="ArgumentException">A selected property is not a column or a lookup.</exception>
    /// <exception cref="InvalidOperationException"><see cref="Since"/> was called.</exception>
    public DeltaBuilder<T> Select<TProjection>(Expression<Func<T, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var columns = MemberPathExtractor.GetColumnNames(selector);
        ThrowIfSince();
        ODataQueryOptions.AddSelect(_options.Select, columns);
        return this;
    }

    /// <summary>
    /// Selects every column <typeparamref name="T"/> maps, on an initial delta query: its columns and lookups, but not its
    /// navigation properties (Dataverse refuses <c>$expand</c> with change tracking), ignored or computed properties, or
    /// annotations. Like <c>Select</c>, it adds to the columns already selected.
    /// </summary>
    /// <returns>The current builder instance for chaining.</returns>
    /// <exception cref="InvalidOperationException"><see cref="Since"/> was called.</exception>
    public DeltaBuilder<T> SelectAll()
    {
        ThrowIfSince();
        ODataQueryOptions.AddSelect(_options.Select, ODataPropertyNameCache.GetSelectAllProperties<T>());
        return this;
    }

    // The delta link carries the $select of the query that returned it, so a Select with Since could never take effect.
    private void ThrowIfSince()
    {
        if (_deltaLink is not null)
            throw SelectWithSince();
    }

    private static InvalidOperationException SelectWithSince() => new(
        "Select cannot be combined with Since: the delta link keeps the columns of the query that returned it. Select the " +
        "columns on the initial query, and start a new one to change them.");

    /// <summary>
    /// Requests formatted values via Prefer header (adds @OData.Community.Display.V1.FormattedValue annotations).
    /// </summary>
    /// <param name="include">Whether to include formatted values (default: true).</param>
    /// <returns>The current builder instance for chaining.</returns>
    public DeltaBuilder<T> IncludeFormattedValues(bool include = true)
    {
        _includeFormattedValues = include;
        return this;
    }

    /// <summary>
    /// Adds custom headers to the request (e.g., for specific Prefer options). Header names are compared ignoring case, and
    /// a <c>Prefer</c> value is combined with the preferences the builder sends.
    /// </summary>
    /// <param name="headers">Dictionary of header name-value pairs.</param>
    /// <returns>The current builder instance for chaining.</returns>
    public DeltaBuilder<T> WithHeaders(IDictionary<string, string> headers)
    {
        if (headers != null)
        {
            foreach (var header in headers)
            {
                _customHeaders[header.Key] = header.Value;
            }
        }
        return this;
    }

    /// <summary>
    /// Executes the delta query and returns the whole change set: every created or changed record and every deletion,
    /// across all pages, with the delta link for the next query.
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>
    /// The changes, the deletions and the delta link. <see cref="DeltaResults{T}.NextLink"/> is always
    /// <see langword="null"/>, because every page has been read.
    /// </returns>
    /// <remarks>
    /// Dataverse returns the delta link only with the last page of a change set (confirmed 2026-11-18), so the pages are
    /// read in full before this returns, and an initial query on a large table holds every row in memory. To process a
    /// large change set a page at a time, use <see cref="StreamAsync"/> and keep the delta link of its last page.
    /// </remarks>
    public async Task<DeltaResults<T>> ExecuteAsync(CancellationToken ct = default)
    {
        _guard.Use();

        var results = new DeltaResults<T>();
        await foreach (var page in PagesAsync(BuildUrl(), BuildHeaders(), ct).ConfigureAwait(false))
        {
            results.Value.AddRange(page.Value);
            results.Deleted.AddRange(page.Deleted);
            results.DeltaLink = page.DeltaLink;
        }

        return results;
    }

    /// <summary>
    /// Streams the change set a page at a time, following <c>@odata.nextLink</c>.
    /// </summary>
    /// <param name="pageSize">Number of records per page (1 to 5,000), sent as <c>Prefer: odata.maxpagesize</c> on every page.</param>
    /// <param name="ct">Optional cancellation token. A token passed with <c>WithCancellation</c> is honoured too.</param>
    /// <returns>
    /// The pages of the change set. Only the last page has a <see cref="DeltaResults{T}.DeltaLink"/>; keep that one for
    /// the next query.
    /// </returns>
    /// <remarks>
    /// The builder is consumed, the page size checked and the request built when this is called, not when the stream is
    /// first read: a later change to the builder does not change what is sent, and a second terminal call throws at once.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="pageSize"/> is outside 1 to 5,000.</exception>
    /// <exception cref="InvalidOperationException">The builder has already been executed.</exception>
    public IAsyncEnumerable<DeltaResults<T>> StreamAsync(int pageSize = 2000, CancellationToken ct = default)
    {
        if (pageSize <= 0 || pageSize > ODataPaging.MaxPageSize)
            throw new ArgumentOutOfRangeException(nameof(pageSize), pageSize, $"Page size must be between 1 and {ODataPaging.MaxPageSize}.");

        _guard.Use();

        // Page size is requested with Prefer: odata.maxpagesize, sent on every page, as Dataverse requires.
        return PagesAsync(BuildUrl(), BuildHeaders(pageSize), ct);
    }

    // Reads the pages of the change set, following @odata.nextLink until the page that carries the delta link. The URL and
    // headers are built by the caller, before the first page is read.
    private async IAsyncEnumerable<DeltaResults<T>> PagesAsync(
        string url,
        Dictionary<string, string>? headers,
        [EnumeratorCancellation] CancellationToken ct)
    {
        string? nextLink = url;
        var followed = new HashSet<string>(StringComparer.Ordinal);

        while (!string.IsNullOrEmpty(nextLink))
        {
            ct.ThrowIfCancellationRequested();

            // The first request is the query or the delta link; every later one is a next link. The page is read, and its
            // document released, before it is returned.
            DeltaResults<T> page;
            using (var document = await RequestSender.ExecuteJsonDocumentAsync(_client, nextLink, headers, nextPage: followed.Count > 0, ct).ConfigureAwait(false))
                page = DeserializeDeltaResults(document?.RootElement ?? default);

            yield return page;

            nextLink = page.NextLink;
            if (!string.IsNullOrEmpty(nextLink))
                ODataPaging.TrackNextLink(followed, nextLink);
        }
    }

    // Builds the URL for the delta query
    private string BuildUrl()
    {
        // A delta link is the whole URL of the next query; the transport sends it under its base URL.
        if (_deltaLink is not null)
        {
            return _deltaLink;
        }

        // Initial delta query: the entity set and $select, the only query option Dataverse accepts with change tracking.
        var parts = new List<string>(1);
        _options.AppendTo(parts);

        var url = parts.Count == 0 ? _entitySet : _entitySet + "?" + string.Join("&", parts);

        // Change tracking is activated via the Prefer: odata.track-changes header
        // (set in BuildHeaders), not via a URL parameter.

        return url;
    }

    // Builds headers including Prefer header for formatted values
    private Dictionary<string, string>? BuildHeaders(int? maxPageSize = null)
    {
        var preferValues = new List<string>();

        if (ODataPaging.IncludeAnnotationsPreference(typeof(T), _includeFormattedValues) is { } annotations)
        {
            preferValues.Add(annotations);
        }

        // Add odata.track-changes preference for delta queries
        preferValues.Add("odata.track-changes");

        if (maxPageSize.HasValue)
        {
            preferValues.Add(ODataPaging.MaxPageSizePreference(maxPageSize.Value));
        }

        var headers = new Dictionary<string, string>(_customHeaders, StringComparer.OrdinalIgnoreCase);

        if (preferValues.Count > 0)
        {
            // Merge with any existing Prefer header
            if (headers.TryGetValue("Prefer", out var existingPrefer))
            {
                headers["Prefer"] = string.Join(",", existingPrefer, string.Join(",", preferValues));
            }
            else
            {
                headers["Prefer"] = string.Join(",", preferValues);
            }
        }

        return headers.Count > 0 ? headers : null;
    }

    // A deleted record in a delta response, or null for a created or changed one. Dataverse sends a deletion as
    // {"@odata.context": "...#competitors/$deletedEntity", "id": "<guid>", "reason": "deleted"} (checked 2026-11-18);
    // the OData 4.01 form {"@removed": {"reason": ...}, "@id": "..."} is read too.
    private static EntityReference? TryReadDeleted(JsonElement record)
    {
        if (record.TryGetProperty("@removed", out _))
            return DataverseClient.DeserializeEntity<EntityReference>(record);

        if (record.TryGetProperty("@odata.context", out var context)
            && context.ValueKind == JsonValueKind.String
            && context.GetString()!.EndsWith("/$deletedEntity", StringComparison.Ordinal))
        {
            return new EntityReference
            {
                Id = record.TryGetProperty("id", out var id) ? ValueText(id) : null,
                Removed = new DeletedReference
                {
                    Reason = record.TryGetProperty("reason", out var reason) ? ValueText(reason) : null
                }
            };
        }

        return null;
    }

    // The text of a string, number or boolean value; null for null, an object or an array.
    private static string? ValueText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
        _ => null
    };

    // Reads a page of the change set: each record of "value" deserialized from the page's own bytes (#328).
    private static DeltaResults<T> DeserializeDeltaResults(JsonElement response)
    {
        var results = new DeltaResults<T>();
        if (response.ValueKind != JsonValueKind.Object)
            return results;

        // Created or changed records, and deleted ones
        if (response.TryGetProperty("value", out var records) && records.ValueKind == JsonValueKind.Array)
        {
            foreach (var record in records.EnumerateArray())
            {
                if (record.ValueKind != JsonValueKind.Object)
                    continue;

                if (TryReadDeleted(record) is { } deletedRef)
                    results.Deleted.Add(deletedRef);
                else if (DataverseClient.DeserializeEntity<T>(record) is { } entity)
                    results.Value.Add(entity);
            }
        }

        // The delta link for the next query
        if (response.TryGetProperty("@odata.deltaLink", out var deltaLink))
            results.DeltaLink = deltaLink.GetString();

        // Extract next link for pagination within the same delta set
        if (response.TryGetProperty("@odata.nextLink", out var nextLink))
            results.NextLink = nextLink.GetString();

        return results;
    }
}
