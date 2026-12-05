using System.Buffers.Text;
using System.Text;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Paging across requests: <see cref="PagedResult{T}.ContinuationToken"/> and <c>GetPagedAsync(continuationToken)</c>.
/// The token is the <c>$skiptoken</c> of the next link, and the request is the builder's own query with it added.
/// </summary>
public class ContinuationTokenTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    // The $skiptoken of a standard table, as Dataverse writes it in a next link (escaped) and as it reads (decoded).
    private const string EscapedCookie =
        "%3Ccookie%20pagenumber=%222%22%20pagingcookie=%22%253ccookie%2520page%253d%25221%2522%253e%253cname%2520last%253d%2522A%2526amp%253bB%2522%2520%252f%253e%253c%252fcookie%253e%22%20istracking=%22False%22%20/%3E";
    private const string Cookie =
        "<cookie pagenumber=\"2\" pagingcookie=\"%3ccookie%20page%3d%221%22%3e%3cname%20last%3d%22A%26amp%3bB%22%20%2f%3e%3c%2fcookie%3e\" istracking=\"False\" />";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string TokenFor(string skipToken) => Base64Url.EncodeToString(Encoding.UTF8.GetBytes(skipToken));

    // One response for each next link given (null: a last page), or a single last page.
    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(params string?[] nextLinks)
    {
        var handler = new TestHttpMessageHandler();
        foreach (var link in nextLinks.Length == 0 ? [null] : nextLinks)
        {
            var json = link is null
                ? "{\"value\":[{\"name\":\"A\"}],\"@odata.count\":7}"
                : $"{{\"value\":[{{\"name\":\"A\"}}],\"@odata.count\":7,\"@odata.nextLink\":\"{link}\"}}";
            handler.AddResponse(_ => true, new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") });
        }

        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static Dataverse.Fluent.Builders.QueryBuilder<TestAccount> Query(DataverseClient client)
        => client.Query<TestAccount>().Where(a => a.StateCode == 0).OrderBy(a => a.Name).Select(a => a.Name).Count().PageSize(50);

    // ────────── The token of a page ──────────

    [Fact]
    public void ContinuationToken_IsTheSkipTokenOfTheNextLink_AsBase64Url()
    {
        var page = new PagedResult<TestAccount>([], $"{BaseUrl}/testaccounts?$select=name&$skiptoken={EscapedCookie}", null);

        Assert.Equal(TokenFor(Cookie), page.ContinuationToken);
        Assert.Matches("^[A-Za-z0-9_-]+$", page.ContinuationToken);
    }

    [Theory]
    [InlineData("testaccounts?$skiptoken=2", "2")]
    [InlineData("testaccounts?$skiptoken=2&$select=name", "2")]                // not the last option
    [InlineData("testaccounts?$filter=name eq '$skiptoken'&$skiptoken=3", "3")] // the option, not text that looks like it
    [InlineData("testaccounts?%24skiptoken=a%20b", "a b")]                     // an escaped option name
    public void ContinuationToken_ReadsTheSkipTokenOption(string nextLink, string skipToken)
        => Assert.Equal(TokenFor(skipToken), new PagedResult<TestAccount>([], nextLink, null).ContinuationToken);

    [Theory]
    [InlineData(null)]                               // the last page
    [InlineData("testaccounts?$select=name")]        // a link with no $skiptoken
    [InlineData("testaccounts")]
    [InlineData("testaccounts?$skiptoken=")]
    public void ContinuationToken_IsNull_WithoutASkipToken(string? nextLink)
        => Assert.Null(new PagedResult<TestAccount>([], nextLink, null).ContinuationToken);

    // ────────── The request for a page ──────────

    [Fact]
    public async Task GetPagedAsync_WithNoToken_IsTheFirstPage()
    {
        var (client, handler) = Create($"{BaseUrl}/testaccounts?$select=name&$skiptoken={EscapedCookie}");

        var page = await Query(client).GetPagedAsync(null, Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Null(request.QueryOption("$skiptoken"));
        Assert.Equal("odata.maxpagesize=50", request.Header("Prefer"));
        Assert.Equal(TokenFor(Cookie), page.ContinuationToken);
    }

    [Fact]
    public async Task GetPagedAsync_WithAToken_SendsTheBuildersQueryWithTheSkipToken()
    {
        var (client, handler) = Create();

        var page = await Query(client).GetPagedAsync(TokenFor(Cookie), Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(
            $"{BaseUrl}/testaccounts?$select=name&$filter=statecode eq 0&$orderby=name asc&$count=true&$skiptoken={Cookie}",
            Uri.UnescapeDataString(request.Uri.OriginalString));
        Assert.EndsWith("&$skiptoken=" + Uri.EscapeDataString(Cookie), request.Uri.OriginalString);
        Assert.Equal("odata.maxpagesize=50", request.Header("Prefer"));
        Assert.Equal(7, page.TotalCount);
        Assert.Equal(50, page.PageSize);
        Assert.Null(page.ContinuationToken);
    }

    [Fact]
    public async Task GetPagedAsync_WithAToken_SendsFormattedValuesWhenTheBuilderAsksForThem()
    {
        var (client, handler) = Create();

        await client.Query<TestAccount>().PageSize(10).IncludeFormattedValues().GetPagedAsync(TokenFor("2"), Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"{BaseUrl}/testaccounts?$skiptoken=2", request.Uri.OriginalString);
        Assert.Equal("odata.include-annotations=\"OData.Community.Display.V1.FormattedValue\",odata.maxpagesize=10", request.Header("Prefer"));
    }

    [Fact]
    public async Task EachPagesToken_FetchesTheNext_FromANewBuilder()
    {
        var (client, handler) = Create($"{BaseUrl}/testaccounts?$skiptoken=p2", $"{BaseUrl}/testaccounts?$skiptoken=p3", null);

        string? token = null;
        var pages = 0;
        do
        {
            var page = await Query(client).GetPagedAsync(token, Ct);
            token = page.ContinuationToken;
            pages++;
        }
        while (token is not null);

        Assert.Equal(3, pages);
        Assert.Equal([null, "p2", "p3"], handler.Requests.Select(r => r.QueryOption("$skiptoken")));
        Assert.All(handler.Requests, r => Assert.Equal("odata.maxpagesize=50", r.Header("Prefer")));
        Assert.All(handler.Requests, r => Assert.Equal("statecode eq 0", r.QueryOption("$filter")));
    }

    [Fact]
    public async Task ATokenFromALinkThatChangedTheQuery_SendsTheBuildersQuery()
    {
        // A next link carries the query; the token does not, so nothing in it reaches the request but the position.
        var tampered = new PagedResult<TestAccount>([], $"{BaseUrl}/contacts?$select=secret&$filter=true&$skiptoken=2", null);
        var (client, handler) = Create();

        await Query(client).GetPagedAsync(tampered.ContinuationToken, Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/api/data/v9.2/testaccounts", request.Uri.AbsolutePath);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Equal("statecode eq 0", request.QueryOption("$filter"));
    }

    [Fact]
    public async Task ASkipTokenThatHoldsAnotherOption_StaysInsideTheSkipToken()
    {
        var (client, handler) = Create();

        await Query(client).GetPagedAsync(TokenFor("2&$filter=true&$top=1"), Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("statecode eq 0", request.QueryOption("$filter"));
        Assert.Null(request.QueryOption("$top"));
        Assert.Equal("2&$filter=true&$top=1", request.QueryOption("$skiptoken"));
    }

    [Fact]
    public async Task GetPagedAsync_WithAToken_ConsumesTheBuilder_LikeTheFirstPage()
    {
        var (client, _) = Create();
        var query = Query(client);
        await query.GetPagedAsync(TokenFor("2"), Ct);

        await Assert.ThrowsAsync<InvalidOperationException>(() => query.GetPagedAsync(TokenFor("3"), Ct));
    }

    // ────────── Guards: nothing is sent ──────────

    [Fact]
    public async Task AToken_WithNoPageSize_Throws()
    {
        var (client, handler) = Create();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().GetPagedAsync(TokenFor("2"), Ct));

        Assert.Contains("PageSize()", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a token")]
    [InlineData("<cookie pagenumber=\"2\" />")]                                   // a $skiptoken, not a token
    [InlineData("https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=2")] // a next link
    public async Task AValueThatIsNotAToken_Throws(string value)
    {
        var (client, handler) = Create();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => Query(client).GetPagedAsync(value, Ct));

        Assert.Equal("continuationToken", ex.ParamName);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AToken_WithTop_Throws()
    {
        var (client, handler) = Create();

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().Top(5).PageSize(5).GetPagedAsync(TokenFor("2"), Ct));

        Assert.Empty(handler.Requests);
    }
}
