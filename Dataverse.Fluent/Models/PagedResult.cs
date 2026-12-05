namespace Dataverse.Fluent.Models;

/// <summary>
/// Represents a single page of query results from the Dataverse Web API,
/// including pagination metadata for manual page-by-page traversal.
/// </summary>
/// <typeparam name="T">The POCO type for the entities.</typeparam>
public class PagedResult<T>
{
    /// <summary>
    /// The entities on this page.
    /// </summary>
    public List<T> Items { get; }

    /// <summary>
    /// The <c>@odata.nextLink</c> URL for fetching the next page,
    /// or <c>null</c> if this is the last page.
    /// </summary>
    public string? NextLink { get; }

    /// <summary>
    /// Where the next page starts, or <see langword="null"/> on the last page: pass it to
    /// <see cref="Builders.QueryBuilder{T}.GetPagedAsync(string?, CancellationToken)"/> on the same query to fetch the
    /// page after this one, in this request or a later one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The token is opaque: store it or send it to your own caller, and pass it back unchanged. It is safe in a URL
    /// query string as it is. It holds a position in the query, not the query: the filter, columns, page size and
    /// formatted values are the builder's every time, so a token that comes back from a browser cannot change what
    /// is read. It does show the sort values and IDs of the first and last rows of the page it came from, which
    /// that page's reader has already been given.
    /// </para>
    /// <para>
    /// It is taken from the <c>$skiptoken</c> of <see cref="NextLink"/>, and is <see langword="null"/> for a link
    /// that has none; follow such a link with
    /// <see cref="Builders.QueryBuilder{T}.GetNextPageAsync(PagedResult{T}, CancellationToken)"/>.
    /// </para>
    /// </remarks>
    public string? ContinuationToken { get; }

    /// <summary>
    /// The total record count returned by the server when <c>$count=true</c> was requested.
    /// May be <c>null</c> if count was not requested or the server did not include it.
    /// </summary>
    public long? TotalCount { get; }

    /// <summary>
    /// Indicates whether additional pages are available.
    /// </summary>
    public bool HasMorePages => NextLink is not null;

    /// <summary>
    /// The page size (<c>Prefer: odata.maxpagesize</c>) used to request this page, if one was set.
    /// Dataverse requires the same page size on every subsequent page request.
    /// </summary>
    public int? PageSize { get; }

    /// <summary>
    /// Whether formatted values were requested for this page. The next page is requested with them too.
    /// </summary>
    public bool IncludesFormattedValues { get; }

    /// <summary>
    /// Initializes a new <see cref="PagedResult{T}"/>.
    /// </summary>
    /// <param name="items">The entities on this page.</param>
    /// <param name="nextLink">The <c>@odata.nextLink</c> of the next page, or <see langword="null"/> on the last page.</param>
    /// <param name="totalCount">The <c>@odata.count</c>, when it was requested.</param>
    /// <param name="pageSize">The page size the page was requested with, if one was set.</param>
    /// <param name="includesFormattedValues">Whether formatted values were requested for the page.</param>
    /// <remarks>
    /// For tests and fakes. To fetch the next page of a query an earlier request started, keep the page's
    /// <see cref="ContinuationToken"/> and pass it to
    /// <see cref="Builders.QueryBuilder{T}.GetPagedAsync(string?, CancellationToken)"/>.
    /// </remarks>
    public PagedResult(List<T> items, string? nextLink, long? totalCount, int? pageSize = null, bool includesFormattedValues = false)
    {
        Items = items ?? throw new ArgumentNullException(nameof(items));
        NextLink = nextLink;
        ContinuationToken = Models.ContinuationToken.FromNextLink(nextLink);
        TotalCount = totalCount;
        PageSize = pageSize;
        IncludesFormattedValues = includesFormattedValues;
    }
}
