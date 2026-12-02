using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// The smaller read defects of #111. What Dataverse does was checked on 2026-12-02: it refuses a FetchXML top with page,
/// returns every populated column for FetchXML with no attribute, and refuses <c>$top=0</c>, so a filtered count reads a
/// row.
/// </summary>
public class SmallReadDefectTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(params string[] bodies)
    {
        var handler = new TestHttpMessageHandler();
        foreach (var body in bodies)
        {
            handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json")
            });
        }

        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    // ────────── FetchBuilder Top and Page ──────────

    [Fact]
    public void Fetch_TopAndPage_Throw_InEitherOrder()
    {
        var (client, _) = Create();

        var pageFirst = Assert.Throws<InvalidOperationException>(() => client.FetchBuilder<TestAccount>().Page(2, 10).Top(5));
        Assert.Throws<InvalidOperationException>(() => client.FetchBuilder<TestAccount>().Top(5).Page(2, 10));

        Assert.Contains("Top and Page cannot be combined", pageFirst.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5001)]
    public void Fetch_TopOutside1To5000_Throws(int top)
    {
        var (client, _) = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => client.FetchBuilder<TestAccount>().Top(top));
    }

    [Fact]
    public void Fetch_Top5000_IsSent()
    {
        var (client, _) = Create();

        Assert.Contains("top=\"5000\"", client.FetchBuilder<TestAccount>().Top(5000).BuildFetchXml());
    }

    // ────────── FetchBuilder attributes ──────────

    [Fact]
    public void Fetch_AllAttributes_IncludesAnAttributeAddedBeforeOrAfter()
    {
        // Both orders select every column, so the added attribute is always returned; the order does not matter.
        var (client, _) = Create();

        var after = client.FetchBuilder<TestAccount>().AddAllAttributes().AddAttribute(a => a.Name).BuildFetchXml();
        var before = client.FetchBuilder<TestAccount>().AddAttribute(a => a.Name).AddAllAttributes().BuildFetchXml();

        Assert.Equal(before, after);
        Assert.Contains("<all-attributes />", after);
        Assert.DoesNotContain("<attribute name=\"name\"", after);
    }

    [Fact]
    public void Fetch_NoAttributes_SendsTheEntityAlone()
    {
        // Dataverse then returns every populated column, as with <all-attributes/> (checked 2026-12-02).
        var (client, _) = Create();

        Assert.Contains("<entity name=\"testaccount\" />", client.FetchBuilder<TestAccount>().BuildFetchXml());
    }

    // ────────── FetchXML paging cookie ──────────

    [Fact]
    public async Task Fetch_ARepeatedPagingCookie_Throws_InsteadOfPagingForever()
    {
        const string cookie = "<cookie pagenumber=\\\"2\\\" pagingcookie=\\\"%253ccookie%2520page%253d%25221%2522%253e%253caccountid%2520last%253d%2522%257bAAAA%257d%2522%2520%252f%253e%253c%252fcookie%253e\\\" />";
        var page = $"{{\"value\":[{{\"name\":\"A\"}}],\"@Microsoft.Dynamics.CRM.morerecords\":true,\"@Microsoft.Dynamics.CRM.fetchxmlpagingcookie\":\"{cookie}\"}}";
        var (client, handler) = Create(page, page, page);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Fetch<TestAccount>("<fetch><entity name='account'/></fetch>").ExecuteAsync(Ct));

        Assert.Contains("paging cookie that was already used", ex.Message);
        Assert.Equal(2, handler.Requests.Count);
    }

    // ────────── CountAsync ──────────

    [EntitySet("testaccounts")]
    private sealed class StrictAccount
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        // Non-nullable: a null here fails a read of the row.
        [JsonPropertyName("numberofemployees")]
        public int NumberOfEmployees { get; set; }
    }

    [Fact]
    public async Task CountAsync_WithAFilter_ReadsOnlyTheCount_NotTheRow()
    {
        // The row Dataverse returns with the count used to be read into T, so a row that does not fit failed the count.
        var (client, handler) = Create("""{"@odata.count":42,"value":[{"name":"A","numberofemployees":null}]}""");

        var count = await client.Query<StrictAccount>().Where("statecode eq 0").CountAsync(Ct);

        Assert.Equal(42, count);
        Assert.Null(Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public async Task CountAsync_WithAFilterAndASelect_SelectsThoseColumns()
    {
        var (client, handler) = Create("""{"@odata.count":3,"value":[{"name":"A"}]}""");

        await client.Query<TestAccount>().Select(a => a.Name).Where(a => a.StateCode == 0).CountAsync(Ct);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Equal("true", request.QueryOption("$count"));
    }

    // ────────── A call rejected for its input does not consume the builder ──────────

    [Fact]
    public async Task Query_ARejectedCall_LeavesTheBuilderUsable()
    {
        var (client, handler) = Create("""{"value":[]}""", """{"value":[]}""");
        var query = client.Query<TestAccount>().Top(5).PageSize(10);

        await Assert.ThrowsAsync<InvalidOperationException>(() => query.GetListAsync(Ct));      // Top with PageSize
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => query.GetAllAsync(0, Ct));
        Assert.Throws<ArgumentOutOfRangeException>(() => query.StreamAsync(0, Ct));

        await query.GetAllAsync(ct: Ct);

        Assert.Single(handler.Requests);
        await Assert.ThrowsAsync<InvalidOperationException>(() => query.GetAllAsync(ct: Ct));    // now consumed
    }

    [Fact]
    public async Task Delta_ARejectedPageSize_LeavesTheBuilderUsable()
    {
        var (client, handler) = Create($$"""{"value":[],"@odata.deltaLink":"{{BaseUrl}}/testaccounts?$deltatoken=1"}""");
        var delta = client.Delta<TestAccount>();

        Assert.Throws<ArgumentOutOfRangeException>(() => delta.StreamAsync(0, Ct));
        var results = await delta.ExecuteAsync(Ct);

        Assert.NotNull(results.DeltaLink);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Aggregate_ARejectedAggregation_LeavesTheBuilderUsable()
    {
        var (client, handler) = Create("""{"value":[{"n":3}]}""");
        var aggregate = client.Aggregate<TestAccount>();

        await Assert.ThrowsAsync<InvalidOperationException>(() => aggregate.GetListAsync<TestAccount>(Ct));   // nothing to aggregate
        await aggregate.Count("n").GetListAsync<TestAccount>(Ct);

        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task Retrieve_WithoutAnIdOrKey_LeavesTheBuilderUsable()
    {
        var (client, handler) = Create("""{"name":"A"}""");
        var read = client.Entity<TestAccount>().Select(a => a.Name);

        await Assert.ThrowsAsync<InvalidOperationException>(() => read.RetrieveAsync(Ct));
        var account = await read.WithId(Guid.NewGuid()).RetrieveAsync(Ct);

        Assert.Equal("A", account!.Name);
        Assert.Single(handler.Requests);
    }
}
