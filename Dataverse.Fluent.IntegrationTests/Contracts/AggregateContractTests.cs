using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse does with the aggregate requests AggregateBuilder and FetchXmlExecutor send (#108, #110), as established
// on 2026-12-02. Each test also writes what Dataverse returned to the test output. The library depends on:
// - AggregateBuilder.ThrowIfLookup: a lookup cannot be grouped or aggregated by in $apply. "_ownerid_value" is refused
//   with 400 0x80041103 ("doesn't contain attribute"), "ownerid" with 400 0x80060888 ("must evaluate to a property
//   access value").
// - AggregateBuilder.GroupBy through a navigation property (#124): groupby((primarycontactid/fullname)) works, and
//   returns the grouped column flat, named {related table}_{column} (contact_fullname, transactioncurrency_currencyname),
//   not nested under the navigation property. Records whose lookup is empty are left out of every group. A path to a
//   user fails (0x80041103, "SystemUser doesn't contain attribute ownerid"), and so do a lookup of the related record
//   (0x80041103), a collection (0x80060888) and two levels.
// - AggregateBuilder.GetListAsync: a result over more than 5,000 groups comes 5,000 at a time with @odata.nextLink.
// - AggregateBuilder.GetListAsync remarks: an aggregate over no rows is left out of the row, not sent as null, so a
//   non-nullable property reads 0 and a nullable one null. A count over no rows is 0.
// - Any aggregate over more than 50,000 rows is refused, 400 0x8004e023.
// - FetchXmlExecutor: a FetchXML aggregate over more than 5,000 groups returns 5,000 with morerecords, and page 2 by
//   number returns the rest, all distinct; its paging cookie holds no position.
// - AggregateBuilder has no OrderBy or Top (#123): $orderby with $apply is refused, by an alias (0x8006088a) and by a
//   grouped column (0x80041134), and so are orderby() and top() transforms; $top is accepted but limits the groups in
//   no chosen order. A FetchXML aggregate sorts by an alias and takes top, which the docs give as the route.
// - AggregateBuilder.IncludeFormattedValues: the formatted-value preference returns the label of a grouped choice column
//   and the display form of an aggregate.
// Needs more than 50,000 accounts, of which 5,001 to 10,000 are named A... (the reference environment has 7,552).
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class AggregateContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public AggregateContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private const string FetchPrefer = "odata.include-annotations=\"Microsoft.Dynamics.CRM.fetchxmlpagingcookie,Microsoft.Dynamics.CRM.morerecords\"";

    // Accounts named A...: more than 5,000 and fewer than 50,000 in the reference environment, so a group per account is
    // more than a page, and Dataverse still aggregates them (it refuses an aggregate over more than 50,000 rows).
    private const string ManyAccounts = "A";

    private Task<JsonObject> GetAsync(string url, string? prefer = null)
        => _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, url,
            headers: prefer is null ? null : new Dictionary<string, string> { ["Prefer"] = prefer },
            ct: TestContext.Current.CancellationToken);

    private static string FetchAggregate(string attributes, string extra = "")
        => Uri.EscapeDataString(
            $"<fetch aggregate='true'{extra}><entity name='account'>{attributes}<filter><condition attribute='name' operator='like' value='{ManyAccounts}%'/></filter></entity></fetch>");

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
        var row = Assert.IsType<JsonObject>(page["value"]!.AsArray()[0]);
        Assert.True(row.ContainsKey("contact_fullname"), $"Expected the grouped column flat as contact_fullname: {row.ToJsonString()}");
        Assert.False(row.ContainsKey("primarycontactid"));
    }

    [Fact]
    public async Task ManyGroups_AreReturned5000AtATimeWithANextLink()
    {
        // Grouping by the primary key makes one group per row.
        ContractTest.RequireOptIn();

        var page = await GetAsync($"accounts?$apply={Uri.EscapeDataString($"filter(startswith(name,'{ManyAccounts}'))/groupby((accountid))")}");

        var rows = page["value"]!.AsArray().Count;
        Report($"{rows} groups on the first page; @odata.nextLink {(page["@odata.nextLink"] is null ? "absent" : "present")}");
        Assert.Equal(5000, rows);
        Assert.NotNull(page["@odata.nextLink"]);
    }

    private static string ApplyOverMany(string transforms) => Uri.EscapeDataString($"filter(startswith(name,'{ManyAccounts}'))/{transforms}");

    [Theory]
    [InlineData("n desc", "0x8006088a")]
    [InlineData("statecode desc", "0x80041134")]
    public async Task OrderByWithApply_IsRefused(string orderBy, string errorCode)
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() =>
            GetAsync($"accounts?$apply={ApplyOverMany("groupby((statecode),aggregate($count as n))")}&$orderby={Uri.EscapeDataString(orderBy)}"));

        Report($"{orderBy}: {ex.ErrorCode} {ex.Message}");
        Assert.Equal(errorCode, ex.ErrorCode);
    }

    [Theory]
    [InlineData("orderby(n desc)")]
    [InlineData("top(1)")]
    public async Task OrderByAndTopTransforms_AreRefused(string transform)
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() =>
            GetAsync($"accounts?$apply={ApplyOverMany($"groupby((statecode),aggregate($count as n))/{transform}")}"));

        Assert.Equal("0x80060888", ex.ErrorCode);
    }

    [Fact]
    public async Task TopWithApply_LimitsTheGroups()
    {
        ContractTest.RequireOptIn();

        var page = await GetAsync($"accounts?$apply={ApplyOverMany("groupby((name),aggregate($count as n))")}&$top=3");

        Assert.Equal(3, page["value"]!.AsArray().Count);
        Assert.Null(page["@odata.nextLink"]);
    }

    [Fact]
    public async Task AFetchXmlAggregate_SortsByAnAlias_AndTakesTop()
    {
        // The route the docs give for the top groups by a value.
        ContractTest.RequireOptIn();
        const string groups = "<attribute name='name' alias='nm' groupby='true'/><attribute name='accountid' alias='n' aggregate='count'/><order alias='n' descending='true'/>";

        var page = await GetAsync($"accounts?fetchXml={FetchAggregate(groups, " top='3'")}");

        var counts = page["value"]!.AsArray().Select(r => (int)r!["n"]!).ToList();
        Report(page["value"]!.ToJsonString());
        Assert.Equal(3, counts.Count);
        Assert.Equal(counts.OrderByDescending(n => n), counts);
    }

    [Fact]
    public async Task FormattedValues_AreReturned_ForAGroupedChoiceAndAnAggregate()
    {
        ContractTest.RequireOptIn();

        var page = await GetAsync($"accounts?$apply={ApplyOverMany("groupby((statecode),aggregate($count as n))")}", "odata.include-annotations=\"OData.Community.Display.V1.FormattedValue\"");

        var row = page["value"]!.AsArray()[0]!.AsObject();
        Report(row.ToJsonString());
        Assert.False(string.IsNullOrEmpty((string?)row["statecode@OData.Community.Display.V1.FormattedValue"]));
        Assert.False(string.IsNullOrEmpty((string?)row["n@OData.Community.Display.V1.FormattedValue"]));
    }

    [Fact]
    public async Task ARelatedColumn_ComesBackFlat_NamedByItsTableAndColumn()
    {
        ContractTest.RequireOptIn();

        var page = await GetAsync($"accounts?$apply={ApplyOverMany("groupby((statecode,transactioncurrencyid/currencyname),aggregate($count as n))")}");

        var row = page["value"]!.AsArray()[0]!.AsObject();
        Report(row.ToJsonString());
        Assert.False(string.IsNullOrEmpty((string?)row["transactioncurrency_currencyname"]));
        Assert.False(row.ContainsKey("transactioncurrencyid"));
    }

    [Fact]
    public async Task RecordsWithAnEmptyLookup_AreLeftOutOfEveryGroup()
    {
        ContractTest.RequireOptIn();
        static int Count(JsonObject page) => (int)page["value"]!.AsArray()[0]!["n"]!;

        var all = Count(await GetAsync($"accounts?$apply={ApplyOverMany("aggregate($count as n)")}"));
        var withParent = Count(await GetAsync($"accounts?$apply={Uri.EscapeDataString($"filter(startswith(name,'{ManyAccounts}') and _parentaccountid_value ne null)/aggregate($count as n)")}"));
        var grouped = (await GetAsync($"accounts?$apply={ApplyOverMany("groupby((parentaccountid/name),aggregate($count as n))")}"))["value"]!.AsArray().Sum(r => (int)r!["n"]!);

        Report($"{all} accounts, {withParent} with a parent account, {grouped} in the groups");
        Assert.SkipWhen(withParent == all, "Every account has a parent account, so none can be left out.");
        Assert.Equal(withParent, grouped);
    }

    [Theory]
    [InlineData("groupby((createdby/fullname),aggregate($count as n))", "0x80041103")]
    [InlineData("groupby((primarycontactid/_parentcustomerid_value),aggregate($count as n))", "0x80041103")]
    [InlineData("groupby((contact_customer_accounts/fullname),aggregate($count as n))", "0x80060888")]
    public async Task UnsupportedRelatedPaths_AreRefused(string transform, string errorCode)
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() => GetAsync($"accounts?$apply={ApplyOverMany(transform)}"));

        Report($"{transform}: {ex.ErrorCode} {ex.Message}");
        Assert.Equal(errorCode, ex.ErrorCode);
    }

    [Fact]
    public async Task APathTwoLevelsDeep_Fails()
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() =>
            GetAsync($"accounts?$apply={ApplyOverMany("groupby((primarycontactid/owninguser/fullname),aggregate($count as n))")}"));

        Report($"{(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
    }

    [Fact]
    public async Task AnAggregateOverMoreThan50000Rows_IsRefused()
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() => GetAsync($"accounts?$apply={Uri.EscapeDataString("groupby((accountid))")}"));

        Report($"{(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
        Assert.Contains("50000", ex.Message);
    }

    [Fact]
    public async Task AFetchXmlAggregateWithManyGroups_IsPagedByPageNumber()
    {
        // FetchXmlExecutor pages an aggregate by number, without the cookie (#110).
        ContractTest.RequireOptIn();
        const string groups = "<attribute name='accountid' alias='id' groupby='true'/><attribute name='accountid' alias='n' aggregate='count'/>";
        var total = (int)(await GetAsync($"accounts?fetchXml={FetchAggregate("<attribute name='accountid' alias='n' aggregate='count'/>")}"))["value"]!.AsArray()[0]!["n"]!;

        var first = await GetAsync($"accounts?fetchXml={FetchAggregate(groups, " count='5000' page='1'")}", FetchPrefer);
        var second = await GetAsync($"accounts?fetchXml={FetchAggregate(groups, " count='5000' page='2'")}", FetchPrefer);

        var ids = first["value"]!.AsArray().Concat(second["value"]!.AsArray()).Select(r => (string)r!["id"]!).ToList();
        Report($"{total} accounts; pages of {first["value"]!.AsArray().Count} and {second["value"]!.AsArray().Count}; cookie {first["@Microsoft.Dynamics.CRM.fetchxmlpagingcookie"]}");
        Assert.True(total is > 5000 and <= 10000, $"Needs 5,001 to 10,000 accounts named {ManyAccounts}%, found {total}.");
        Assert.True((bool)first["@Microsoft.Dynamics.CRM.morerecords"]!);
        Assert.Equal(5000, first["value"]!.AsArray().Count);
        Assert.Equal(total, ids.Count);
        Assert.Equal(total, ids.Distinct().Count());
    }

    [Fact]
    public async Task AnAggregateOverNoRows_IsLeftOutOfTheRow()
    {
        ContractTest.RequireOptIn();
        var apply = $"filter(name eq '{Guid.NewGuid():N}')/aggregate(revenue with sum as total,revenue with max as highest,$count as n)";

        var page = await GetAsync($"accounts?$apply={Uri.EscapeDataString(apply)}");

        Report(page["value"]!.ToJsonString());
        var row = Assert.IsType<JsonObject>(Assert.Single(page["value"]!.AsArray()));
        Assert.Equal(0, (int)row["n"]!);
        Assert.False(row.ContainsKey("total"));
        Assert.False(row.ContainsKey("highest"));
    }
}
