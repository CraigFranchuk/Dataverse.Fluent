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
    /// To fetch the next page of a query an earlier request started, keep its <see cref="NextLink"/>,
    /// <see cref="PageSize"/> and <see cref="IncludesFormattedValues"/>, and pass a page built from them to
    /// <see cref="Builders.QueryBuilder{T}.GetNextPageAsync(PagedResult{T}, CancellationToken)"/>.
    /// </remarks>
    public PagedResult(List<T> items, string? nextLink, long? totalCount, int? pageSize = null, bool includesFormattedValues = false)
    {
        Items = items ?? throw new ArgumentNullException(nameof(items));
        NextLink = nextLink;
        TotalCount = totalCount;
        PageSize = pageSize;
        IncludesFormattedValues = includesFormattedValues;
    }
}
