using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse does with the OData $apply requests AggregateBuilder sends (#108). Not yet established: run with
// DATAVERSE_RUN_CONTRACT_TESTS=true, then record the date and the outcomes here. Each test writes what Dataverse
// returned to the test output. The library depends on:
// - AggregateBuilder.ThrowIfLookup: a lookup cannot be grouped or aggregated by in $apply, under its _x_value read name
//   or its navigation name, and its message suggests grouping by a column of the related record instead.
// - AggregateBuilder.GetListAsync: whether a result over many groups is paged with @odata.nextLink (it follows them).
// - AggregateBuilder.GetListAsync remarks: what an aggregate over no rows returns (the docs say to use nullable types).
// Needs a table with more than 5,000 rows for the paging test (Account in the reference environment).
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class AggregateContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public AggregateContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private Task<JsonObject> GetAsync(string url)
        => _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, url, ct: TestContext.Current.CancellationToken);

    private static void Report(string outcome) => TestContext.Current.TestOutputHelper?.WriteLine(outcome);

    [Theory]
    [InlineData("groupby((_ownerid_value))")]
    [InlineData("groupby((ownerid))")]
    [InlineData("aggregate(_parentaccountid_value with countdistinct as n)")]
    public async Task ALookup_CannotBeGroupedOrAggregatedBy(string apply)
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() => GetAsync($"accounts?$apply={Uri.EscapeDataString(apply)}"));

        Report($"{apply}: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
        Assert.True((int)ex.StatusCode is >= 400 and < 500, $"Expected a 4xx, got {(int)ex.StatusCode}.");
    }

    [Fact]
    public async Task AColumnOfTheRelatedRecord_CanBeGroupedBy()
    {
        // The alternative ThrowIfLookup's message gives for grouping by a lookup.
        ContractTest.RequireOptIn();

        var page = await GetAsync($"accounts?$apply={Uri.EscapeDataString("groupby((primarycontactid/fullname),aggregate($count as n))")}");

        Report(page.ToJsonString()[..Math.Min(500, page.ToJsonString().Length)]);
        Assert.NotNull(page["value"]);
    }

    [Fact]
    public async Task ManyGroups_ArePagedOrReturnedWhole()
    {
        // Grouping by the primary key makes one group per row: more than 5,000 on Account.
        ContractTest.RequireOptIn();

        var page = await GetAsync($"accounts?$apply={Uri.EscapeDataString("groupby((accountid))")}");

        var rows = page["value"]!.AsArray().Count;
        Report($"{rows} groups on the first page; @odata.nextLink {(page["@odata.nextLink"] is null ? "absent" : "present")}");
        Assert.True(rows > 0);
    }

    [Fact]
    public async Task AnAggregateOverNoRows_ReturnsWhat()
    {
        ContractTest.RequireOptIn();
        var apply = $"filter(name eq '{Guid.NewGuid():N}')/aggregate(revenue with sum as total,revenue with max as highest,$count as n)";

        var page = await GetAsync($"accounts?$apply={Uri.EscapeDataString(apply)}");

        Report(page["value"]!.ToJsonString());
        Assert.True(page["value"]!.AsArray().Count <= 1);
    }
}
