using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Dataverse's paging behaviour, as established on 2026-11-18. The library depends on each of these:
// - QueryBuilder.ThrowIfTopAndPageSizeCombined: $top is ignored when odata.maxpagesize is present.
// - QueryBuilder/DeltaBuilder re-send odata.maxpagesize on every page: a next link alone falls back to 5,000.
// - ODataPaging.MaxPageSize (5,000): a larger page size is capped, not rejected.
// - QueryBuilder.CollectUpToTopAsync: a $top above 5,000 comes back as 5,000 rows and a next link.
// - GetPagedAsync/GetNextPageAsync: the next link keeps $top (2026-12-02, #110).
// - FetchXmlExecutor: a FetchXML top above 5,000 is refused, so it is one request (2026-12-02, #110).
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
}
