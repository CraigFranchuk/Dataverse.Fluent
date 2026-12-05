using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse does with an expanded collection that has more related rows than a page, as established on 2026-12-02
// (#110). ExpandedCollections, which warns when an expanded collection was cut short, depends on each of these:
// - In a query for several records, every record carries {navigation}@odata.nextLink, whether or not its rows were cut
//   off: following it returns the related rows already inline.
// - In a query for several records, a record holds at most 5,000 related rows (ExpandedCollections.QueryLimit).
// - In a retrieve of one record, the link appears only when related rows were left out, and odata.maxpagesize cuts the
//   expanded rows at that size.
// As established on 2026-12-02 (#112), ExpandBuilder and CollectionExpandBuilder depend on these:
// - $top and $orderby are refused on a single-valued expand and on any nested expand, in a query; $filter is accepted,
//   and a single related record that does not match it comes back null.
// - Nested expands work in a query, three levels deep.
// As established on 2026-12-05 (#304), and documented on CollectionExpandBuilder and QueryBuilder.Top, which leave them
// to Dataverse:
// - In a query, a collection with a nested expand takes no $top or $orderby; a retrieve of one record accepts them.
// - In a query whose expand nests a one-to-many relationship (a collection with a nested expand, or a collection expanded
//   inside another expand), $top and $count are refused on the query; $orderby and odata.maxpagesize are accepted. A
//   single-valued expand inside another does not count.
// Needs an account with a contact, an account with a primary contact, and a currency with more than 5,000 accounts (the
// reference environment's US Dollar).
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class ExpandContractTests : IClassFixture<DataverseTestFixture>
{
    private const string Contacts = "contact_customer_accounts";
    private const string CurrencyAccounts = "transactioncurrency_account";

    private readonly DataverseTestFixture _fixture;

    public ExpandContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private Task<JsonObject> GetAsync(string url, string? prefer = null)
        => _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, url,
            headers: prefer is null ? null : new Dictionary<string, string> { ["Prefer"] = prefer },
            ct: TestContext.Current.CancellationToken);

    private async Task<string> AnAccountWithAContactAsync()
    {
        var contact = await GetAsync("contacts?$select=_parentcustomerid_value&$filter=_parentcustomerid_value ne null&$top=1");
        return (string)contact["value"]!.AsArray()[0]!["_parentcustomerid_value"]!;
    }

    // The currency with the most accounts, and its account count from the first page of a grouped query.
    private async Task<JsonObject> TheLargestCurrencyAsync()
    {
        var currencies = await GetAsync($"transactioncurrencies?$select=transactioncurrencyid&$expand={CurrencyAccounts}($select=accountid)");
        return currencies["value"]!.AsArray().Select(c => c!.AsObject()).MaxBy(c => c[CurrencyAccounts]!.AsArray().Count)!;
    }

    [Fact]
    public async Task InAQuery_EveryRecordCarriesTheNestedLink_EvenWithAllItsRows()
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAContactAsync();

        var page = await GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$expand={Contacts}($select=fullname)");
        var record = page["value"]!.AsArray()[0]!.AsObject();
        var rest = await GetAsync((string)record[Contacts + "@odata.nextLink"]!);

        Assert.Equal(record[Contacts]!.AsArray().Count, rest["value"]!.AsArray().Count);
        Assert.Null(rest["@odata.nextLink"]);
    }

    [Fact]
    public async Task InAQuery_ARecordHoldsAtMost5000RelatedRows()
    {
        ContractTest.RequireOptIn();

        var largest = await TheLargestCurrencyAsync();

        Assert.Equal(5000, largest[CurrencyAccounts]!.AsArray().Count);
        Assert.NotNull(largest[CurrencyAccounts + "@odata.nextLink"]);
    }

    [Fact]
    public async Task InAQuery_APageSizeDoesNotCutTheRelatedRows()
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAContactAsync();
        var all = await GetAsync($"accounts({id})/{Contacts}?$select=fullname");

        var page = await GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$expand={Contacts}($select=fullname)", "odata.maxpagesize=1");

        Assert.Equal(all["value"]!.AsArray().Count, page["value"]!.AsArray()[0]![Contacts]!.AsArray().Count);
    }

    [Fact]
    public async Task InARetrieve_TheLinkComesOnlyWhenRowsWereLeftOut()
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAContactAsync();
        var currencyId = (string)(await TheLargestCurrencyAsync())["transactioncurrencyid"]!;

        var few = await GetAsync($"accounts({id})?$select=name&$expand={Contacts}($select=fullname)");
        var many = await GetAsync($"transactioncurrencies({currencyId})?$select=currencyname&$expand={CurrencyAccounts}($select=accountid)");

        Assert.Null(few[Contacts + "@odata.nextLink"]);
        Assert.Equal(5000, many[CurrencyAccounts]!.AsArray().Count);
        Assert.NotNull(many[CurrencyAccounts + "@odata.nextLink"]);
    }

    private async Task<string> AnAccountWithAPrimaryContactAsync()
    {
        var account = await GetAsync("accounts?$select=accountid&$filter=_primarycontactid_value ne null&$top=1");
        return (string)account["value"]!.AsArray()[0]!["accountid"]!;
    }

    [Theory]
    [InlineData("primarycontactid($select=fullname;$top=1)")]
    [InlineData("primarycontactid($select=fullname;$orderby=fullname)")]
    [InlineData("primarycontactid($select=fullname;$expand=contact_customer_contacts($select=fullname;$top=1))")]
    [InlineData("primarycontactid($select=fullname;$expand=contact_customer_contacts($select=fullname;$orderby=fullname))")]
    public async Task TopAndOrderBy_AreRefused_OnASingleValuedOrNestedExpand(string expand)
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAPrimaryContactAsync();

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(() =>
            GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$expand={Uri.EscapeDataString(expand)}"));

        Assert.Equal("0x80060888", ex.ErrorCode);
        Assert.Contains("Only $select and $filter", ex.Message);
    }

    [Fact]
    public async Task AFilterOnASingleValuedExpand_ReturnsNullWhenItDoesNotMatch()
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAPrimaryContactAsync();

        var page = await GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$expand={Uri.EscapeDataString("primarycontactid($select=fullname;$filter=fullname eq 'zz-no-such-name')")}");

        var record = page["value"]!.AsArray()[0]!.AsObject();
        Assert.True(record.ContainsKey("primarycontactid"));
        Assert.Null(record["primarycontactid"]);
    }

    [Fact]
    public async Task NestedExpands_WorkThreeLevelsDeep()
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAPrimaryContactAsync();

        var page = await GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$expand={Uri.EscapeDataString("primarycontactid($select=fullname;$expand=owninguser($select=fullname;$expand=businessunitid($select=name)))")}");

        Assert.NotNull(page["value"]!.AsArray()[0]!["primarycontactid"]!["owninguser"]!["businessunitid"]!["name"]);
    }

    [Theory]
    [InlineData("$top=1")]
    [InlineData("$orderby=fullname")]
    public async Task TopAndOrderBy_AreRefused_OnACollectionWithANestedExpand_InAQueryButNotARetrieve(string option)
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAContactAsync();
        var expand = Uri.EscapeDataString($"{Contacts}($select=fullname;{option};$expand=owninguser($select=fullname))");

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(() =>
            GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$expand={expand}"));
        var record = await GetAsync($"accounts({id})?$select=name&$expand={expand}");

        Assert.Equal("0x80060888", ex.ErrorCode);
        Assert.Contains("Only $select and $filter", ex.Message);
        Assert.NotEmpty(record[Contacts]!.AsArray());
    }

    [Theory]
    [InlineData("contact_customer_accounts($select=fullname;$expand=owninguser($select=fullname))", "$top=1")]
    [InlineData("contact_customer_accounts($select=fullname;$expand=owninguser($select=fullname))", "$count=true")]
    [InlineData("primarycontactid($select=fullname;$expand=contact_customer_contacts($select=fullname))", "$top=1")]
    [InlineData("primarycontactid($select=fullname;$expand=contact_customer_contacts($select=fullname))", "$count=true")]
    public async Task TopAndCount_AreRefused_OnAQueryWhoseExpandNestsAOneToManyRelationship(string expand, string option)
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAPrimaryContactAsync();
        var url = $"accounts?$select=name&$filter=accountid eq {id}&$expand={Uri.EscapeDataString(expand)}";

        var ex = await Assert.ThrowsAsync<Fluent.Models.DataverseException>(() => GetAsync($"{url}&{option}"));
        var page = await GetAsync($"{url}&$orderby=name", "odata.maxpagesize=1");

        Assert.Equal("0x80060888", ex.ErrorCode);
        Assert.Contains("at top level", ex.Message);
        Assert.Single(page["value"]!.AsArray());
    }

    [Fact]
    public async Task TopAndCount_AreAccepted_WithASingleValuedExpandInsideAnother()
    {
        ContractTest.RequireOptIn();
        var id = await AnAccountWithAPrimaryContactAsync();

        var page = await GetAsync($"accounts?$select=name&$filter=accountid eq {id}&$top=1&$count=true&$expand={Uri.EscapeDataString("primarycontactid($select=fullname;$expand=owninguser($select=fullname))")}");

        Assert.NotNull(page["value"]!.AsArray()[0]!["primarycontactid"]!["owninguser"]);
        Assert.Equal(1, (int)page["@odata.count"]!);
    }

    [Fact]
    public async Task InARetrieve_APageSizeCutsTheRelatedRows()
    {
        ContractTest.RequireOptIn();
        var currencyId = (string)(await TheLargestCurrencyAsync())["transactioncurrencyid"]!;

        var record = await GetAsync($"transactioncurrencies({currencyId})?$select=currencyname&$expand={CurrencyAccounts}($select=accountid)", "odata.maxpagesize=10");

        Assert.Equal(10, record[CurrencyAccounts]!.AsArray().Count);
        Assert.NotNull(record[CurrencyAccounts + "@odata.nextLink"]);
    }
}
