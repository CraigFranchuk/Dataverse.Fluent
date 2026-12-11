using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse does with the nulls SetFrom(entity, NullValues.Send) writes (issue #382). Checked 2026-12-10: each
// test writes the outcome to the test output and asserts what was observed, where it is a fact the client relies on.
//
// Already confirmed, and not repeated here:
// - a create sends "primarycontactid@odata.bind": null and Dataverse accepts it (#143, LookupMappingTests);
// - a polymorphic lookup is cleared with one null on one of its navigation properties, whichever table it pointed at
//   (PolymorphicLookupTests, Set(c => c.ParentCustomerId, null).UpdateAsync after pointing it at a contact).
//
// Recorded here: "column": null on a create, null for a required column, null for a column with a default value, and
// a null for the alternate key column in an upsert by that key. Records created by a POST through the fixture's client
// are deleted by it when the run ends; the upsert test deletes its own record, which the fixture does not see.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class SetFromNullValuesContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public SetFromNullValuesContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Report(string outcome) => TestContext.Current.TestOutputHelper?.WriteLine(outcome);

    private static string Name(string label) => $"Nulls {label} {Guid.NewGuid():N}";

    private static readonly Dictionary<string, string> Representation = new() { ["Prefer"] = "return=representation" };

    private async Task<(JsonObject? Record, DataverseException? Rejection)> SendAsync(HttpMethod method, string path, JsonObject body)
    {
        try
        {
            return (await _fixture.Client.Transport.ExecuteRequestAsync(method, path, body, Representation, Ct), null);
        }
        catch (DataverseException ex)
        {
            return (null, ex);
        }
    }

    // Deletes a record the test created. Not cancelled with the test: cleanup runs to the end. A record already gone is
    // not an error; one that cannot be deleted fails the test, so it is never left behind unreported.
    private async Task DeleteAccountAsync(Guid id)
    {
        try
        {
            using var response = await _fixture.Client.Transport.SendAsync(
                new DataverseRequest(HttpMethod.Delete, $"accounts({id})"), CancellationToken.None);
        }
        catch (DataverseException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
        }
    }

    // The accounts with this name, for the case where the response did not name the account.
    private async Task DeleteAccountsNamedAsync(string name)
    {
        var rows = await _fixture.Client.Transport.ExecuteRequestAsync(
            HttpMethod.Get, $"accounts?$select=accountid&$filter={Uri.EscapeDataString($"name eq '{name}'")}", ct: CancellationToken.None);
        foreach (var row in rows["value"]!.AsArray())
            await DeleteAccountAsync(Guid.Parse((string)row!["accountid"]!));
    }

    private static string Describe(DataverseException? rejection, string stored)
        => rejection is null ? $"accepted; stored {stored}" : $"rejected: {(int)rejection.StatusCode} {rejection.ErrorCode} {rejection.Message}";

    [Fact]
    public async Task ANullOptionalColumnAndANullBind_OnCreate()
    {
        ContractTest.RequireOptIn();

        var (record, rejection) = await SendAsync(HttpMethod.Post, "accounts?$select=name,description,_parentaccountid_value",
            new JsonObject { ["name"] = Name("create"), ["description"] = null, ["parentaccountid@odata.bind"] = null });

        Report($"POST accounts with description null and parentaccountid@odata.bind null: {Describe(rejection, $"description {record?["description"]}, parent {record?["_parentaccountid_value"]}")}");
        Assert.Null(rejection);
        Assert.Null(record!["description"]);
        Assert.Null(record["_parentaccountid_value"]);
    }

    [Fact]
    public async Task ANullRequiredColumn_OnCreate()
    {
        ContractTest.RequireOptIn();

        // The name of an account is business required, which the forms enforce and the Web API does not: the create is
        // accepted and the name is stored empty. A client that sends a null for a required column is not stopped by
        // Dataverse, so the null must be meant.
        var (record, rejection) = await SendAsync(HttpMethod.Post, "accounts?$select=name", new JsonObject { ["name"] = null });

        Report($"POST accounts with name null (a required column): {Describe(rejection, $"name {record?["name"]}")}");
        Assert.Null(rejection);
        Assert.Null(record!["name"]);
    }

    [Fact]
    public async Task ANullColumn_OnUpdate_ClearsIt()
    {
        ContractTest.RequireOptIn();

        var (created, _) = await SendAsync(HttpMethod.Post, "accounts?$select=accountid,description",
            new JsonObject { ["name"] = Name("update"), ["description"] = "to be cleared" });
        var id = (string)created!["accountid"]!;

        var (record, rejection) = await SendAsync(HttpMethod.Patch, $"accounts({id})?$select=description",
            new JsonObject { ["description"] = null });

        Report($"PATCH accounts({id}) with description null: {Describe(rejection, $"description {record?["description"]}")}");
        Assert.Null(rejection);
        Assert.Null(record!["description"]);
    }

    [Fact]
    public async Task ANullColumn_WithADefaultValue_OnCreate()
    {
        ContractTest.RequireOptIn();

        // donotemail is a two-option column whose default is false: record whether the null keeps the default or stores null.
        var (record, rejection) = await SendAsync(HttpMethod.Post, "accounts?$select=name,donotemail",
            new JsonObject { ["name"] = Name("default"), ["donotemail"] = null });

        Report($"POST accounts with donotemail null (default false): {Describe(rejection, $"donotemail {record?["donotemail"]?.ToString() ?? "null"}")}");
    }

    [Fact]
    public async Task AnUpsertByAlternateKey_WhoseBodyCarriesTheKeyColumnAsNull()
    {
        ContractTest.RequireOptIn();

        var column = _fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");
        var key = $"k{Guid.NewGuid():N}"[..12];
        var name = Name("key");

        // An upsert that creates the record is not tracked by the fixture, which sees only the creates it sends as a
        // POST, so the record is deleted here. The key column is null on it, so it is found by its unique name.
        JsonObject? record = null;
        DataverseException? rejection = null;
        try
        {
            (record, rejection) = await SendAsync(HttpMethod.Patch, $"accounts({column}='{key}')?$select=accountid,name,{column}",
                new JsonObject { ["name"] = name, [column!] = null });

            Report($"PATCH accounts({column}='{key}') with {column} null in the body: {Describe(rejection, $"{column} {record?[column!]?.ToString() ?? "null"}")}");
        }
        finally
        {
            if (record?["accountid"] is JsonValue id && id.TryGetValue<string>(out var text) && Guid.TryParse(text, out var accountId))
                await DeleteAccountAsync(accountId);

            // Checked 2026-12-10: the upsert answers 404 0x80060891 and still creates the account, so a response without
            // an ID does not mean nothing was created.
            await DeleteAccountsNamedAsync(name);
        }
    }
}
