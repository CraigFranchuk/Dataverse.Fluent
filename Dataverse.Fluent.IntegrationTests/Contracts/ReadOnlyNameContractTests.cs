using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse does with names a model can read but not write, sent in a create or update body: a lookup's
// _x_value (a property mapped by its read name, without [DataverseLookup]) and annotations such as a formatted value or
// @odata.etag. The library depends on none of them being applied: it leaves such properties out of the payloads it
// builds from a record (EntityTypeMetadata, issue #25). Each test also writes to the test output whether Dataverse
// rejected the request or ignored the name. As established on 2026-12-01:
// - a lookup's _x_value is rejected on update and on create, 400 0x80060888 "CRM do not support direct update of Entity
//   Reference properties, Use Navigation properties instead.";
// - a formatted-value annotation after its column is rejected, 400 0x80048d19 ("annotations for a property must be in a
//   single group and must appear before the property"), so a model with one failed every write until #25;
// - the same annotation without its column is accepted and ignored;
// - an @odata.etag in the body is accepted and ignored: it is not a concurrency check, If-Match is.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class ReadOnlyNameContractTests : IClassFixture<DataverseTestFixture>
{
    private const string FormattedValue = "OData.Community.Display.V1.FormattedValue";

    private readonly DataverseTestFixture _fixture;

    public ReadOnlyNameContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Report(string outcome) => TestContext.Current.TestOutputHelper?.WriteLine(outcome);

    private Task<JsonObject> SendAsync(HttpMethod method, string url, JsonObject? body = null, bool returnRecord = false)
        => _fixture.Client.Transport.ExecuteRequestAsync(method, url, body,
            returnRecord ? new Dictionary<string, string> { ["Prefer"] = "return=representation" } : null, Ct);

    // An account with only a name. Deleted by the fixture.
    private async Task<string> CreateAccountAsync(JsonObject? extra = null)
    {
        var body = new JsonObject { ["name"] = $"Read-only names {Guid.NewGuid():N}" };
        foreach (var (key, value) in extra ?? [])
            body[key] = value?.DeepClone();

        return (string)(await SendAsync(HttpMethod.Post, "accounts", body, returnRecord: true))["accountid"]!;
    }

    private Task<JsonObject> GetAsync(string id, string select)
        => SendAsync(HttpMethod.Get, $"accounts({id})?$select={select}");

    // Sends the request; returns the outcome to report, or null when Dataverse accepted it.
    private static async Task<string?> RejectionAsync(Func<Task> send)
    {
        try
        {
            await send();
            return null;
        }
        catch (DataverseException ex)
        {
            return $"rejected: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}";
        }
    }

    [Fact]
    public async Task ALookupValue_IsNotApplied_OnUpdateOrCreate()
    {
        ContractTest.RequireOptIn();
        var parent = await CreateAccountAsync();
        var child = await CreateAccountAsync();
        var value = new JsonObject { ["_parentaccountid_value"] = parent };

        var update = await RejectionAsync(() => SendAsync(HttpMethod.Patch, $"accounts({child})", value));
        var afterUpdate = await GetAsync(child, "_parentaccountid_value");

        string? created = null;
        var create = await RejectionAsync(async () => created = await CreateAccountAsync(value));
        var afterCreate = created is null ? null : await GetAsync(created, "_parentaccountid_value");

        Report($"PATCH with _parentaccountid_value: {update ?? "accepted"}; parent afterwards: {afterUpdate["_parentaccountid_value"]?.ToString() ?? "null"}");
        Report($"POST with _parentaccountid_value: {create ?? "accepted"}; parent afterwards: {afterCreate?["_parentaccountid_value"]?.ToString() ?? "null"}");
        Assert.Null(afterUpdate["_parentaccountid_value"]);
        Assert.Null(afterCreate?["_parentaccountid_value"]);
        Assert.Contains("0x80060888", update, StringComparison.Ordinal);
        Assert.Contains("0x80060888", create, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFormattedValueAnnotation_IsNotApplied_WithOrWithoutItsColumn()
    {
        ContractTest.RequireOptIn();
        var id = await CreateAccountAsync();
        var name = $"Read-only names renamed {Guid.NewGuid():N}";

        // Next to its column: the column's value is what counts.
        var withColumn = await RejectionAsync(() => SendAsync(HttpMethod.Patch, $"accounts({id})",
            new JsonObject { ["name"] = name, [$"name@{FormattedValue}"] = "Something else" }));
        var afterWithColumn = await GetAsync(id, "name");

        // On its own: an annotation of a column the body does not set. Inactive would be statecode 1.
        var alone = await RejectionAsync(() => SendAsync(HttpMethod.Patch, $"accounts({id})",
            new JsonObject { [$"statecode@{FormattedValue}"] = "Inactive" }));
        var afterAlone = await GetAsync(id, "statecode");

        Report($"PATCH with name and name@{FormattedValue}: {withColumn ?? "accepted"}; name afterwards: {afterWithColumn["name"]}");
        Report($"PATCH with statecode@{FormattedValue} alone: {alone ?? "accepted"}; statecode afterwards: {afterAlone["statecode"]}");
        Assert.Contains("0x80048d19", withColumn, StringComparison.Ordinal);
        Assert.NotEqual(name, (string?)afterWithColumn["name"]);
        Assert.Null(alone);
        Assert.Equal(0, (int)afterAlone["statecode"]!);
    }

    [Fact]
    public async Task AnETag_InTheBody_IsNotACondition()
    {
        ContractTest.RequireOptIn();
        var id = await CreateAccountAsync();
        var name = $"Read-only names etag {Guid.NewGuid():N}";

        // A stale ETag in the body: were it a concurrency check like If-Match, the update would fail with 412.
        var outcome = await RejectionAsync(() => SendAsync(HttpMethod.Patch, $"accounts({id})",
            new JsonObject { ["@odata.etag"] = "W/\"1\"", ["name"] = name }));
        var after = await GetAsync(id, "name");

        Report($"PATCH with a stale @odata.etag in the body: {outcome ?? "accepted"}; name afterwards: {after["name"]}");
        Assert.Null(outcome);
        Assert.Equal(name, (string?)after["name"]);
    }
}
