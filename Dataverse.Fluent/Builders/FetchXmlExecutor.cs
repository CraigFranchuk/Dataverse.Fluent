using System.Runtime.CompilerServices;
using Dataverse.Fluent.Models;
using System.Xml.Linq;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Handles execution of FetchXML queries against Dataverse Web API.
/// Supports pagination, deserialization, and resilient error handling.
/// </summary>
/// <typeparam name="T">The POCO type to deserialize results into.</typeparam>
internal class FetchXmlExecutor<T>
{
    // Annotations Dataverse only returns when requested via Prefer: odata.include-annotations.
    private const string PagingCookieAnnotation = "Microsoft.Dynamics.CRM.fetchxmlpagingcookie";
    private const string MoreRecordsAnnotation = "Microsoft.Dynamics.CRM.morerecords";

    private readonly IDataverseTransport _client;

    public FetchXmlExecutor(IDataverseTransport client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    /// <summary>
    /// Executes FetchXML and returns all results as a list.
    /// </summary>
    public async Task<List<T>> ExecuteAsync(string fetchXml, FetchXmlOptions options, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();

        var results = new List<T>();

        await foreach (var entity in StreamAsync(fetchXml, options, ct).ConfigureAwait(false))
        {
            results.Add(entity);
        }

        return results;
    }

    /// <summary>
    /// Streams FetchXML results with automatic pagination.
    /// </summary>
    /// <remarks>
    /// Follows the Dataverse paging-cookie protocol: each page sets the <c>page</c> and <c>count</c>
    /// attributes, and when <c>@Microsoft.Dynamics.CRM.morerecords</c> is true, the <c>pagingcookie</c>
    /// attribute of the returned <c>@Microsoft.Dynamics.CRM.fetchxmlpagingcookie</c> element is
    /// URL-decoded twice and set as the next request's <c>paging-cookie</c>. When no cookie is returned,
    /// paging falls back to simple page numbers. Queries with <c>top</c> or an explicit <c>page</c> are executed as a
    /// single request.
    /// <para>
    /// An aggregate (<c>aggregate="true"</c>) is paged too, by page number alone. Measured on 2026-12-02 (#110): an
    /// aggregate with more than 5,000 groups returns 5,000 rows with <c>morerecords</c>, page 2 by number returns the rest
    /// (7,552 groups as 5,000 and 2,552, all distinct, with or without an <c>order</c>), and the cookie it returns holds no
    /// position (<c>last="1" first="1"</c>), so it is not sent. Dataverse refuses an aggregate over more than 50,000 rows
    /// outright.
    /// </para>
    /// </remarks>
    public async IAsyncEnumerable<T> StreamAsync(
        string fetchXml,
        FetchXmlOptions options,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var fetch = XElement.Parse(fetchXml);
        if (options.NoLock)
        {
            fetch.SetAttributeValue("no-lock", "true");
        }
        var headers = BuildHeaders(options);

        if (!SupportsAutoPaging(fetch))
        {
            var single = await ExecuteSinglePageAsync(fetch, options.EntitySet, headers, nextPage: false, ct).ConfigureAwait(false);
            foreach (var entity in single.GetItems())
            {
                yield return entity;
            }
            yield break;
        }

        // An explicit count attribute on the query is honored as the page size.
        if (fetch.Attribute("count") is null)
        {
            fetch.SetAttributeValue("count", Math.Clamp(options.MaxPageSize, 1, ODataPaging.MaxPageSize));
        }

        var page = 1;
        var cookies = new HashSet<string>(StringComparer.Ordinal);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            fetch.SetAttributeValue("page", page);

            var response = await ExecuteSinglePageAsync(fetch, options.EntitySet, headers, nextPage: page > 1, ct).ConfigureAwait(false);
            var entities = response.GetItems();
            foreach (var entity in entities)
            {
                yield return entity;
            }

            // An empty page that claims more records would otherwise loop forever.
            if (!response.MoreRecords || entities.Count == 0)
            {
                yield break;
            }

            // Without a cookie Dataverse falls back to simple paging (page numbers only). An aggregate's cookie holds no
            // position, so an aggregate is always paged by number.
            var cookie = IsAggregate(fetch) ? null : ExtractPagingCookie(response.FetchXmlPagingCookie);

            // A server that hands back a cookie already used would otherwise page forever, as a repeated next link would.
            if (cookie is not null && !cookies.Add(cookie))
            {
                throw new InvalidOperationException(
                    $"Dataverse returned a FetchXML paging cookie that was already used, on page {page}; paging stopped to avoid an infinite loop.");
            }

            fetch.SetAttributeValue("paging-cookie", cookie);
            page++;
        }
    }

    // A query with top is one request: Dataverse rejects a top above 5,000. One with an explicit page is the caller's own
    // paging.
    private static bool SupportsAutoPaging(XElement fetch)
        => fetch.Attribute("top") is null && fetch.Attribute("page") is null;

    private static bool IsAggregate(XElement fetch)
        => string.Equals((string?)fetch.Attribute("aggregate"), "true", StringComparison.OrdinalIgnoreCase);

    // The annotation value is an XML element such as
    //   <cookie pagenumber="2" pagingcookie="%253ccookie%2520page..." istracking="False" />
    // whose pagingcookie attribute is URL-encoded twice. XElement handles XML-encoding the decoded
    // value when it is set as the fetch element's paging-cookie attribute.
    internal static string? ExtractPagingCookie(string? cookieXml)
    {
        if (string.IsNullOrEmpty(cookieXml))
            return null;

        var encoded = (string?)XElement.Parse(cookieXml).Attribute("pagingcookie");
        if (string.IsNullOrEmpty(encoded))
            return null;

        return Uri.UnescapeDataString(Uri.UnescapeDataString(encoded));
    }

    private static Dictionary<string, string> BuildHeaders(FetchXmlOptions options)
    {
        return new Dictionary<string, string>
        {
            ["Prefer"] = ODataPaging.IncludeAnnotationsPreference(typeof(T), options.IncludeFormattedValues, PagingCookieAnnotation, MoreRecordsAnnotation)!
        };
    }

    // Writes the query on one line with every tab and line break in a value as a character reference. XElement.ToString
    // writes a carriage return in an element's text as it is, and the parser that reads the query then drops it or
    // turns it into a line feed, so a <value> of "a\r\nb" would arrive as "a\nb".
    internal static string Serialize(XElement fetch)
    {
        var text = new System.Text.StringBuilder();
        var settings = new System.Xml.XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            NewLineHandling = System.Xml.NewLineHandling.Entitize,
        };
        using (var writer = System.Xml.XmlWriter.Create(text, settings))
        {
            fetch.WriteTo(writer);
        }

        return text.ToString();
    }

    /// <summary>
    /// The request for the query as it is written, without the <c>page</c> and <c>count</c> that paging adds: one
    /// request, for a batch. Its URL and headers are those of <see cref="StreamAsync"/>'s first request.
    /// </summary>
    internal static DataverseRequest CreateRequest(string fetchXml, FetchXmlOptions options)
    {
        var fetch = XElement.Parse(fetchXml);
        if (options.NoLock)
        {
            fetch.SetAttributeValue("no-lock", "true");
        }

        var request = new DataverseRequest(HttpMethod.Get, BuildUrl(fetch, options.EntitySet));
        foreach (var header in BuildHeaders(options))
            request.Headers[header.Key] = header.Value;
        return request;
    }

    private static string BuildUrl(XElement fetch, string? entitySet)
        => $"{entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>()}?fetchXml={Uri.EscapeDataString(Serialize(fetch))}";

    // A page after the first holds the paging cookie, so it may be longer than the first (see RequestSender).
    private async Task<ODataCollectionResponse<T>> ExecuteSinglePageAsync(XElement fetch, string? entitySet, Dictionary<string, string> headers, bool nextPage, CancellationToken ct)
    {
        return await RequestSender.ExecuteAsync<ODataCollectionResponse<T>>(_client, HttpMethod.Get, BuildUrl(fetch, entitySet), headers, nextPage, ct).ConfigureAwait(false)
            ?? new ODataCollectionResponse<T>();
    }
}
