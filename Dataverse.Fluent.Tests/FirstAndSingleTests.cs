using System.Net;
using System.Xml.Linq;

namespace Dataverse.Fluent.Tests;

/// <summary>
/// <c>FirstOrDefaultAsync</c> and <c>SingleOrDefaultAsync</c> on a query and on a FetchXML query (#377): the request
/// says how many rows are wanted ($top=1 or 2, top="1" or "2"), and a second match is an error for Single.
/// </summary>
public class FirstAndSingleTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DataverseClient Client(StubHandler primary)
        => new(new DataverseClientOptions { BaseUrl = BaseUrl, TokenProvider = () => Task.FromResult("t") },
            httpClient: null, primaryHandler: primary, logger: null);

    private static StubHandler Rows(int count, string? nextLink = null)
        => new((_, _) => StubHandler.Json(
            "{" + (nextLink is null ? "" : $"\"@odata.nextLink\":\"{nextLink}\",") + "\"value\":[" +
            string.Join(",", Enumerable.Range(1, count).Select(i => $"{{\"name\":\"Row {i}\"}}")) + "]}"));

    private static string Url(HttpRequestMessage request) => Uri.UnescapeDataString(request.RequestUri!.ToString());

    private static XElement FetchOf(HttpRequestMessage request)
    {
        var url = Url(request);
        var xml = url[(url.IndexOf("fetchXml=", StringComparison.Ordinal) + "fetchXml=".Length)..];
        var end = xml.IndexOf("&", StringComparison.Ordinal);
        return XElement.Parse(end >= 0 ? xml[..end] : xml);
    }

    // ────────── QueryBuilder ──────────

    [Fact]
    public async Task Query_First_SendsTop1_AndReturnsTheRow()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var account = await client.Query<TestAccount>().Where(a => a.Name == "x").FirstOrDefaultAsync(Ct);

        Assert.Equal("Row 1", account!.Name);
        var url = Url(Assert.Single(primary.Requests));
        Assert.Contains("$top=1", url);
        Assert.Contains("$filter=", url);
    }

    [Fact]
    public async Task Query_First_WithNoMatch_IsNull()
    {
        using var client = Client(Rows(0));

        Assert.Null(await client.Query<TestAccount>().FirstOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task Query_First_KeepsTheOrder_AndTheSelect()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        await client.Query<TestAccount>().Select(a => new { a.Name }).OrderBy(a => a.Name, descending: true).FirstOrDefaultAsync(Ct);

        var url = Url(Assert.Single(primary.Requests));
        Assert.Contains("$select=name", url);
        Assert.Contains("$orderby=name desc", url);
        Assert.Contains("$top=1", url);
    }

    [Fact]
    public async Task Query_Single_SendsTop2_AndReturnsTheOnlyRow()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var account = await client.Query<TestAccount>().SingleOrDefaultAsync(Ct);

        Assert.Equal("Row 1", account!.Name);
        Assert.Contains("$top=2", Url(Assert.Single(primary.Requests)));
    }

    [Fact]
    public async Task Query_Single_WithNoMatch_IsNull()
    {
        using var client = Client(Rows(0));

        Assert.Null(await client.Query<TestAccount>().SingleOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task Query_Single_WithTwoMatches_Throws()
    {
        using var client = Client(Rows(2));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().SingleOrDefaultAsync(Ct));

        Assert.Contains("more than one row", ex.Message);
        Assert.Contains("testaccounts", ex.Message);
    }

    [Fact]
    public async Task Query_Single_WithTwoMatchesAndANextLink_ThrowsWithoutFollowingIt()
    {
        var primary = Rows(2, nextLink: $"{BaseUrl}/testaccounts?$skiptoken=abc");
        using var client = Client(primary);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().SingleOrDefaultAsync(Ct));

        Assert.Single(primary.Requests);
    }

    [Fact]
    public async Task Query_FirstAndSingle_AfterTop_Throw_AndSendNothing()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().Top(1).FirstOrDefaultAsync(Ct));
        var single = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().Top(5).SingleOrDefaultAsync(Ct));

        Assert.Contains("Top()", first.Message);
        Assert.Contains("Top()", single.Message);
        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task Query_FirstAndSingle_AfterPageSize_Throw_AndSendNothing()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().PageSize(10).FirstOrDefaultAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Query<TestAccount>().PageSize(10).SingleOrDefaultAsync(Ct));

        Assert.Contains("PageSize()", first.Message);
        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task Query_First_ConsumesTheBuilder_AndAReuseSaysSo()
    {
        var primary = Rows(1);
        using var client = Client(primary);
        var query = client.Query<TestAccount>();

        await query.FirstOrDefaultAsync(Ct);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => query.FirstOrDefaultAsync(Ct));
        Assert.Contains("already been executed", ex.Message);
        Assert.Single(primary.Requests);
    }

    [Fact]
    public async Task Query_First_AfterAFailedCall_ReportsTheReuse_NotTheTop()
    {
        var primary = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var client = Client(primary);
        var query = client.Query<TestAccount>();

        await Assert.ThrowsAsync<Dataverse.Fluent.Models.DataverseException>(() => query.SingleOrDefaultAsync(Ct));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => query.SingleOrDefaultAsync(Ct));
        Assert.Contains("already been executed", ex.Message);
    }

    // ────────── FetchBuilder ──────────

    [Fact]
    public async Task Fetch_First_SendsTop1_AndReturnsTheRow()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var account = await client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).AddFilter(a => a.Name == "x").FirstOrDefaultAsync(Ct);

        Assert.Equal("Row 1", account!.Name);
        var fetch = FetchOf(Assert.Single(primary.Requests));
        Assert.Equal("1", (string?)fetch.Attribute("top"));
        Assert.Null(fetch.Attribute("page"));
    }

    [Fact]
    public async Task Fetch_Single_SendsTop2_AndReturnsTheOnlyRow()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var account = await client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).SingleOrDefaultAsync(Ct);

        Assert.Equal("Row 1", account!.Name);
        Assert.Equal("2", (string?)FetchOf(Assert.Single(primary.Requests)).Attribute("top"));
    }

    [Fact]
    public async Task Fetch_FirstAndSingle_WithNoMatch_AreNull()
    {
        using var client = Client(Rows(0));

        Assert.Null(await client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).FirstOrDefaultAsync(Ct));
        Assert.Null(await client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).SingleOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task Fetch_Single_WithTwoMatches_Throws()
    {
        using var client = Client(Rows(2));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).SingleOrDefaultAsync(Ct));

        Assert.Contains("more than one row", ex.Message);
    }

    [Fact]
    public async Task Fetch_KeepsTheOrderAndFilter_AndTheBuilderStillBuildsWithoutTheTop()
    {
        var primary = Rows(1);
        using var client = Client(primary);
        var builder = client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).AddFilter(a => a.Name == "x").AddOrder(a => a.Name);

        await builder.FirstOrDefaultAsync(Ct);

        var entity = FetchOf(Assert.Single(primary.Requests)).Element("entity")!;
        Assert.NotNull(entity.Element("order"));
        Assert.NotNull(entity.Element("filter"));
        Assert.DoesNotContain("top=", builder.BuildFetchXml()); // the top belongs to the call, not to the builder
    }

    [Fact]
    public async Task Fetch_FirstAndSingle_AfterTop_Throw_AndSendNothing()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchBuilder<TestAccount>().Top(1).FirstOrDefaultAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchBuilder<TestAccount>().Top(5).SingleOrDefaultAsync(Ct));

        Assert.Contains("Top", first.Message);
        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task Fetch_FirstAndSingle_AfterPage_Throw_AndSendNothing()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var first = await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchBuilder<TestAccount>().Page(1, 10).FirstOrDefaultAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.FetchBuilder<TestAccount>().Page(2, 10).SingleOrDefaultAsync(Ct));

        Assert.Contains("Page", first.Message);
        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task Fetch_FirstAndSingle_OfAnAggregate_Throw_AndSendNothing()
    {
        var primary = Rows(1);
        using var client = Client(primary);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.FetchBuilder<TestAccount>().Count(a => a.AccountId, "n").FirstOrDefaultAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.FetchBuilder<TestAccount>().Count(a => a.AccountId, "n").SingleOrDefaultAsync(Ct));

        Assert.Contains("aggregate", ex.Message);
        Assert.Contains("ExecuteAsync<TResult>()", ex.Message);
        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task Fetch_First_ConsumesTheBuilder_AndAReuseSaysSo()
    {
        var primary = Rows(1);
        using var client = Client(primary);
        var builder = client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name);

        await builder.FirstOrDefaultAsync(Ct);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.SingleOrDefaultAsync(Ct));
        Assert.Contains("already been executed", ex.Message);
        Assert.Single(primary.Requests);
    }
}
