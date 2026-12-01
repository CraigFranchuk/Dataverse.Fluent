using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// C# <c>required</c> constrains code that creates a record, not what a query selects: on a type mapped to a table it
/// does not make a column required in a response (issue #29). <c>[JsonRequired]</c> still does, and other types keep
/// System.Text.Json's rule.
/// </summary>
public class RequiredMemberReadTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        public required string Name { get; set; }

        public required string AccountNumber { get; set; }

        public required int NumberOfEmployees { get; set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public required DataverseReference? ParentCustomerId { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class StrictAccount
    {
        public string? Name { get; set; }

        [JsonRequired]
        public string? AccountNumber { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class StrictLookup
    {
        public string? Name { get; set; }

        [JsonRequired]
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public DataverseReference? CustomerId { get; set; }
    }

    // A positional record keeps its lookup property under a name no response has (issue #26): [JsonRequired] applies to
    // the lookup's ID, not to that property.
    [DataverseEntity("account", "accounts")]
    public record StrictRecord(
        string? Name,
        [property: JsonRequired]
        [property: DataverseLookup("customerid")]
        [property: DataverseLookupTarget("account", "accounts", "customerid_account")]
        DataverseReference? CustomerId);

    // Not mapped to a table: an action or function response.
    public class ActionResponse
    {
        public required string Result { get; set; }
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonDefaults.CaseInsensitive)!;

    [Fact]
    public void RequiredMembers_LeftOutOfTheResponse_AreNotRequired()
    {
        var account = Read<Account>("""{ "name": "Contoso" }""");

        Assert.Equal("Contoso", account.Name);
        Assert.Null(account.AccountNumber);
        Assert.Equal(0, account.NumberOfEmployees);
        Assert.Null(account.ParentCustomerId);
    }

    [Fact]
    public async Task APartialSelect_OfAModelWithRequiredMembers_IsRead()
    {
        var transport = new FakeTransport("""{ "value": [ { "name": "Contoso" } ] }""");

        var accounts = await new DataverseClient(transport).Query<Account>()
            .Select(a => a.Name)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal("Contoso", Assert.Single(accounts).Name);
    }

    [Fact]
    public void JsonRequired_IsStillEnforced()
    {
        var ex = Assert.Throws<JsonException>(() => Read<StrictAccount>("""{ "name": "Contoso" }"""));

        Assert.Contains("accountnumber", ex.Message, StringComparison.Ordinal);
        Assert.Equal("1", Read<StrictAccount>("""{ "accountnumber": "1" }""").AccountNumber);
    }

    [Fact]
    public void JsonRequired_OnAPolymorphicLookup_RequiresItsId()
    {
        Assert.Throws<JsonException>(() => Read<StrictLookup>("""{ "name": "Contoso" }"""));

        var read = Read<StrictLookup>($$"""
            { "_customerid_value": "{{AccountId}}", "_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname": "account" }
            """);
        Assert.Equal(new DataverseReference("account", AccountId), read.CustomerId);
        Assert.Null(Read<StrictLookup>("""{ "_customerid_value": null }""").CustomerId);
    }

    [Fact]
    public void JsonRequired_OnAPositionalRecordsLookup_RequiresItsId_NotTheHiddenProperty()
    {
        Assert.Throws<JsonException>(() => Read<StrictRecord>("""{ "name": "Contoso" }"""));

        var read = Read<StrictRecord>($$"""{ "name": "Contoso", "_customerid_value": "{{AccountId}}" }""");
        Assert.Equal(AccountId, read.CustomerId!.Id);
    }

    [Fact]
    public void ATypeNotMappedToATable_KeepsRequiredMembersRequired()
    {
        var ex = Assert.Throws<JsonException>(() => Read<ActionResponse>("{}"));

        Assert.Contains("Result", ex.Message, StringComparison.Ordinal);
    }

    private sealed class FakeTransport(string response) : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
            => Task.FromResult(DataverseResponse.FromJson(JsonNode.Parse(response)));
    }
}
