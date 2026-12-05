using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Dataverse's paging behaviour, as established on 2026-11-18. The library depends on each of these:
// - QueryBuilder.ThrowIfTopAndPageSizeCombined: $top is ignored when odata.maxpagesize is present.
// - QueryBuilder/DeltaBuilder re-send odata.maxpagesize on every page: a next link alone falls back to 5,000.
// - ODataPaging.MaxPageSize (5,000): a larger page size is capped, not rejected.
// - QueryBuilder.CollectUpToTopAsync: a $top above 5,000 comes back as 5,000 rows and a next link.
// - GetPagedAsync/GetNextPageAsync: the next link keeps $top (2026-12-02, #110).
// - FetchXmlExecutor: a FetchXML top above 5,000 is refused, so it is one request (2026-12-02, #110).
// - FetchBuilder: top with page is refused; an entity with no attribute returns every populated column (2026-12-02, #111).
// - QueryBuilder.CountAsync: $top=0 is refused, so a filtered count reads one row (2026-12-02, #111).
// - QueryBuilder.GetPagedAsync(continuationToken): a next link is the query with a $skiptoken, and the query sent
//   again with that $skiptoken (as written, or unescaped and escaped again) returns the page the link returns, with
//   $filter, $orderby, $select, $expand and $count. The $skiptoken is a position: another page size or filter is
//   taken from the request, another order is refused (0x80041129), and text that is not one is refused
//   ("Malformed XML") (2026-12-05, #317).
// Needs a table with more than 5,000 rows (Account in the reference environment).
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class PagingContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public PagingContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private Task<JsonObject> GetAsync(string url, string? prefer = null)
        => _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, url,
            headers: prefer is null ? null : new Dictionary<string, string> { ["Prefer"] = prefer },
            ct: TestContext.Current.CancellationToken);

    private static int Rows(JsonObject page) => page["value"]!.AsArray().Count;

    [Fact]
    public async Task TopIsIgnored_WhenAPageSizeIsRequested()
    {
        ContractTest.RequireOptIn();

        var page = await GetAsync("accounts?$select=accountid&$top=3", "odata.maxpagesize=2");

        Assert.Equal(2, Rows(page));
        Assert.NotNull(page["@odata.nextLink"]);
    }

    [Fact]
    public async Task ANextLink_DoesNotKeepThePageSize()
    {
        ContractTest.RequireOptIn();
        var first = await GetAsync("accounts?$select=accountid", "odata.maxpagesize=2");
        var next = (string)first["@odata.nextLink"]!;

        var without = await GetAsync(next);
        var with = await GetAsync(next, "odata.maxpagesize=2");

        Assert.Equal(5000, Rows(without));
        Assert.Equal(2, Rows(with));
    }

    [Fact]
    public async Task APageSizeAbove5000_IsCappedAt5000()
    {
        ContractTest.RequireOptIn();

        var page = await GetAsync("accounts?$select=accountid", "odata.maxpagesize=6000");

        Assert.Equal(5000, Rows(page));
    }

    [Fact]
    public async Task ATopAbove5000_ReturnsOnePageOf5000AndANextLink()
    {
        ContractTest.RequireOptIn();

        var page = await GetAsync("accounts?$select=accountid&$top=6000");

        Assert.Equal(5000, Rows(page));
        Assert.NotNull(page["@odata.nextLink"]);
    }

    // Established 2026-12-02 (#110): the next link keeps $top, so GetPagedAsync and GetNextPageAsync never pass Top.
    [Fact]
    public async Task ATopAbove5000_TheNextPageHoldsOnlyTheRest()
    {
        ContractTest.RequireOptIn();
        var first = await GetAsync("accounts?$select=accountid&$top=5500");

        var second = await GetAsync((string)first["@odata.nextLink"]!);

        Assert.Equal(5000, Rows(first));
        Assert.Equal(500, Rows(second));
        Assert.Null(second["@odata.nextLink"]);
    }

    // Established 2026-12-02 (#110): a FetchXML top above 5,000 is refused, so a top query is always one page.
    [Fact]
    public async Task AFetchXmlTopAbove5000_IsRejected()
    {
        ContractTest.RequireOptIn();
        var fetch = Uri.EscapeDataString("<fetch top='6000'><entity name='account'><attribute name='accountid'/></entity></fetch>");

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(() => GetAsync($"accounts?fetchXml={fetch}"));

        Assert.Contains("between 0 and 5000", ex.Message);
    }

    // Established 2026-12-02 (#111): FetchBuilder.Top and Page throw together, because Dataverse refuses the pair.
    [Fact]
    public async Task AFetchXmlTopWithAPage_IsRejected()
    {
        ContractTest.RequireOptIn();
        var fetch = Uri.EscapeDataString("<fetch top='5' page='2' count='10'><entity name='account'><attribute name='name'/></entity></fetch>");

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(() => GetAsync($"accounts?fetchXml={fetch}"));

        Assert.Contains("top attribute can't be specified with paging attribute page", ex.Message);
    }

    // Established 2026-12-02 (#111): a FetchXML entity with no attribute returns every populated column, as
    // <all-attributes/> does, so FetchBuilder sends it as it is.
    [Fact]
    public async Task AFetchXmlEntityWithNoAttribute_ReturnsEveryPopulatedColumn()
    {
        ContractTest.RequireOptIn();
        var none = await GetAsync($"accounts?fetchXml={Uri.EscapeDataString("<fetch top='1'><entity name='account'/></fetch>")}");
        var id = (string)none["value"]!.AsArray()[0]!["accountid"]!;

        var all = await GetAsync($"accounts?fetchXml={Uri.EscapeDataString($"<fetch top='1'><entity name='account'><all-attributes/><filter><condition attribute='accountid' operator='eq' value='{id}'/></filter></entity></fetch>")}");

        var noneRow = none["value"]!.AsArray()[0]!.AsObject();
        var allRow = all["value"]!.AsArray()[0]!.AsObject();
        Assert.True(noneRow.Count > 3, $"Expected every populated column, got {noneRow.Count} properties.");
        Assert.Equal(allRow.Select(p => p.Key).Order(), noneRow.Select(p => p.Key).Order());
    }

    // Established 2026-12-02 (#111): $top=0 is refused, so QueryBuilder.CountAsync with a filter reads one row with the
    // count, and reads only the count from it.
    [Fact]
    public async Task ATopOfZero_IsRefused()
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(() => GetAsync("accounts?$select=accountid&$count=true&$top=0"));

        Assert.Contains("Invalid value for $top", ex.Message);
    }

    // ────────── Continuation tokens (#317) ──────────

    private static string Ids(JsonObject page) => string.Join(",", page["value"]!.AsArray().Select(r => (string)r!["accountid"]!));

    // The $skiptoken of a next link, as it is written there (escaped).
    private static string SkipToken(JsonObject page)
    {
        var link = (string)page["@odata.nextLink"]!;
        var start = link.IndexOf("$skiptoken=", StringComparison.Ordinal) + "$skiptoken=".Length;
        var end = link.IndexOf('&', start);
        return end < 0 ? link[start..] : link[start..end];
    }

    [Theory]
    [InlineData("accounts?$select=name")]
    [InlineData("accounts?$select=name&$orderby=name asc")]
    [InlineData("accounts?$select=name&$filter=statecode eq 0&$orderby=name desc,createdon asc&$count=true")]
    [InlineData("accounts?$select=name&$filter=contains(name,'a')&$orderby=name asc&$expand=primarycontactid($select=fullname)&$count=true")]
    public async Task TheQueryWithTheSkipTokenOfANextLink_ReturnsThePageTheLinkReturns(string query)
    {
        ContractTest.RequireOptIn();
        const string prefer = "odata.maxpagesize=3";
        var first = await GetAsync(query, prefer);

        // Page 2: the link, the query with the $skiptoken as the link writes it, and with it unescaped and escaped again.
        var linked2 = await GetAsync((string)first["@odata.nextLink"]!, prefer);
        var rebuilt2 = await GetAsync($"{query}&$skiptoken={SkipToken(first)}", prefer);
        var escaped2 = await GetAsync($"{query}&$skiptoken={Uri.EscapeDataString(Uri.UnescapeDataString(SkipToken(first)))}", prefer);

        Assert.Equal(3, Rows(linked2));
        Assert.NotEqual(Ids(first), Ids(linked2));
        Assert.Equal(Ids(linked2), Ids(rebuilt2));
        Assert.Equal(Ids(linked2), Ids(escaped2));
        Assert.Equal(linked2["@odata.count"]?.ToJsonString(), escaped2["@odata.count"]?.ToJsonString());
        Assert.Equal(SkipToken(linked2), SkipToken(escaped2));

        // Page 3, reached through rebuilt queries alone.
        var linked3 = await GetAsync((string)linked2["@odata.nextLink"]!, prefer);
        var rebuilt3 = await GetAsync($"{query}&$skiptoken={Uri.EscapeDataString(Uri.UnescapeDataString(SkipToken(escaped2)))}", prefer);

        Assert.Equal(Ids(linked3), Ids(rebuilt3));
    }

    [Fact]
    public async Task ASkipToken_WithAQueryInAnotherOrder_IsRefused()
    {
        ContractTest.RequireOptIn();
        var first = await GetAsync("accounts?$select=name&$orderby=name asc", "odata.maxpagesize=3");

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(
            () => GetAsync($"accounts?$select=name&$skiptoken={SkipToken(first)}", "odata.maxpagesize=3"));

        Assert.Contains("0x80041129", ex.Message);
    }

    [Fact]
    public async Task ASkipTokenThatIsNotOne_IsRefused()
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(
            () => GetAsync("accounts?$select=name&$skiptoken=abc", "odata.maxpagesize=3"));

        Assert.Contains("Malformed XML", ex.Message);
    }

    // The position is all a $skiptoken holds: the page size and the filter are the request's.
    [Fact]
    public async Task ASkipToken_WithAnotherPageSize_ContinuesFromItsPosition()
    {
        ContractTest.RequireOptIn();
        const string query = "accounts?$select=name&$orderby=name asc";
        var first = await GetAsync(query, "odata.maxpagesize=3");

        var three = await GetAsync($"{query}&$skiptoken={SkipToken(first)}", "odata.maxpagesize=3");
        var five = await GetAsync($"{query}&$skiptoken={SkipToken(first)}", "odata.maxpagesize=5");

        Assert.Equal(5, Rows(five));
        Assert.StartsWith(Ids(three), Ids(five));
    }

    [Fact]
    public async Task ASkipToken_WithAnotherFilter_IsNotRefused_AndReturnsRowsOfThatFilterAfterItsPosition()
    {
        ContractTest.RequireOptIn();
        const string filtered = "accounts?$select=name&$filter=contains(name,'e')&$orderby=name asc";
        var first = await GetAsync("accounts?$select=name&$orderby=name asc", "odata.maxpagesize=3");

        var page = await GetAsync($"{filtered}&$skiptoken={SkipToken(first)}", "odata.maxpagesize=3");

        var matching = Ids(await GetAsync(filtered, "odata.maxpagesize=50")).Split(',');
        var firstPage = Ids(first).Split(',');
        Assert.Equal(3, Rows(page));
        Assert.All(Ids(page).Split(','), id =>
        {
            Assert.Contains(id, matching);
            Assert.DoesNotContain(id, firstPage);
        });
    }
}
