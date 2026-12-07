using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// How Dataverse writes, returns and filters a multi-select choice column (issue #33). Needs
// Dataverse:IncidentMultiSelectColumn, a multi-select column on Incident with at least two options. Each test writes what
// it sent and what came back to the test output. Records are deleted by the fixture. As established on 2026-12-01
// (a custom multi-select column on Incident, with options 100000000 to 100000004):
// - the column is text, "100000000,100000001", returned sorted and without duplicates whatever order or spacing was
//   written;
// - "" is rejected, 400 0x80060888 "Edm Object passed should have the options selected."; null clears the column;
// - a JSON array or number is rejected, 400 0x80048d19; a value that is not an option, 400 0x8004431a;
// - ContainValues and DoesNotContainValues take the values as strings, ["1"] or ['1'] (a bare number is rejected), and
//   see a write only after Dataverse indexes it: not at once, but within 10 seconds; FetchXML's contain-values too;
// - eq on the column is rejected, 400 0x80040203, in OData and FetchXML.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class MultiSelectContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public MultiSelectContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Report(string outcome) => TestContext.Current.TestOutputHelper?.WriteLine(outcome);

    private Task<JsonObject> SendAsync(HttpMethod method, string url, JsonObject? body = null, bool returnRecord = false)
        => _fixture.Client.Transport.ExecuteRequestAsync(method, url, body,
            returnRecord ? new Dictionary<string, string> { ["Prefer"] = "return=representation" } : null, Ct);

    private string RequireColumn()
    {
        var column = _fixture.Configuration.IncidentMultiSelectColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column), "Set Dataverse:IncidentMultiSelectColumn to a multi-select choice column on Incident.");
        return column!;
    }

    // The column's option values, from its own or its global option set.
    private async Task<List<int>> OptionsAsync(string column)
    {
        var metadata = await SendAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='incident')/Attributes(LogicalName='{column}')/Microsoft.Dynamics.CRM.MultiSelectPicklistAttributeMetadata" +
            "?$select=LogicalName&$expand=OptionSet($select=Options),GlobalOptionSet($select=Options)");
        var options = (metadata["OptionSet"] ?? metadata["GlobalOptionSet"])!["Options"]!.AsArray();
        return [.. options.Select(o => (int)o!["Value"]!)];
    }

    // A case for a new account, the customer every case needs.
    private async Task<string> CreateCaseAsync()
    {
        var account = await SendAsync(HttpMethod.Post, "accounts", new JsonObject { ["name"] = $"Multi-select {Guid.NewGuid():N}" }, returnRecord: true);
        var incident = await SendAsync(HttpMethod.Post, "incidents", new JsonObject
        {
            ["title"] = $"Multi-select {Guid.NewGuid():N}",
            ["customerid_account@odata.bind"] = $"/accounts({account["accountid"]})"
        }, returnRecord: true);
        return (string)incident["incidentid"]!;
    }

    // Writes one value and returns what Dataverse then returns for the column, or the rejection.
    private async Task<string> WriteAsync(string id, string column, JsonNode? value)
    {
        var sent = value?.ToJsonString() ?? "null";
        try
        {
            await SendAsync(HttpMethod.Patch, $"incidents({id})", new JsonObject { [column] = value });
            var read = await SendAsync(HttpMethod.Get, $"incidents({id})?$select={column}");
            var outcome = $"returned {read[column]?.ToJsonString() ?? "null"}";
            Report($"PATCH {column} = {sent}: {outcome}");
            return outcome;
        }
        catch (DataverseException ex)
        {
            Report($"PATCH {column} = {sent}: rejected, {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
            return $"rejected {ex.ErrorCode}";
        }
    }

    [Fact]
    public async Task ValuesAreWrittenAndReadAsText()
    {
        ContractTest.RequireOptIn();
        var column = RequireColumn();
        var options = await OptionsAsync(column);
        var (a, b) = (options[0], options[1]);
        var id = await CreateCaseAsync();
        Report($"options: {string.Join(",", options)}");

        var both = $"returned \"{a},{b}\"";
        Assert.Equal(both, await WriteAsync(id, column, $"{a},{b}"));
        Assert.Equal(both, await WriteAsync(id, column, $"{b},{a}"));
        Assert.Equal(both, await WriteAsync(id, column, $"{a}, {b}"));
        Assert.Equal(both, await WriteAsync(id, column, $"{a},{b},{b}"));
        Assert.Equal($"returned \"{a}\"", await WriteAsync(id, column, $"{a}"));
        Assert.Equal("rejected 0x80060888", await WriteAsync(id, column, ""));
        Assert.Equal("returned null", await WriteAsync(id, column, null));
        Assert.Equal("rejected 0x80048d19", await WriteAsync(id, column, new JsonArray(a, b)));
        Assert.Equal("rejected 0x80048d19", await WriteAsync(id, column, a));
        Assert.Equal("rejected 0x8004431a", await WriteAsync(id, column, "999999999"));
    }

    [Fact]
    public async Task ValuesAreFilteredWithQueryFunctions()
    {
        ContractTest.RequireOptIn();
        var column = RequireColumn();
        var options = await OptionsAsync(column);
        var (a, b) = (options[0], options[1]);
        var id = await CreateCaseAsync();
        await SendAsync(HttpMethod.Patch, $"incidents({id})", new JsonObject { [column] = $"{a},{b}" });

        async Task<string> Count(string label, string filter)
        {
            try
            {
                var page = await SendAsync(HttpMethod.Get, $"incidents?$select=incidentid&$filter=incidentid eq {id} and {filter}");
                var outcome = $"{page["value"]!.AsArray().Count} match";
                Report($"{label}: {outcome}");
                return outcome;
            }
            catch (DataverseException ex)
            {
                Report($"{label}: rejected, {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
                return $"rejected {ex.ErrorCode}";
            }
        }

        // The values are searchable only once Dataverse has indexed them.
        var contains = $"Microsoft.Dynamics.CRM.ContainValues(PropertyName='{column}',PropertyValues=[\"{a}\"])";
        var waited = TimeSpan.Zero;
        while (await Count($"ContainValues [a] after {waited.TotalSeconds}s", contains) != "1 match")
        {
            Assert.True(waited < TimeSpan.FromSeconds(60), "ContainValues did not see the write within 60 seconds.");
            await Task.Delay(TimeSpan.FromSeconds(5), Ct);
            waited += TimeSpan.FromSeconds(5);
        }

        Assert.Equal("1 match", await Count("ContainValues ['a'] (quoted)", $"Microsoft.Dynamics.CRM.ContainValues(PropertyName='{column}',PropertyValues=['{a}'])"));
        Assert.Equal("1 match", await Count("ContainValues [a, other]", $"Microsoft.Dynamics.CRM.ContainValues(PropertyName='{column}',PropertyValues=[\"{a}\",\"999999999\"])"));
        Assert.Equal("0 match", await Count("DoesNotContainValues [a]", $"Microsoft.Dynamics.CRM.DoesNotContainValues(PropertyName='{column}',PropertyValues=[\"{a}\"])"));
        Assert.Equal("1 match", await Count("DoesNotContainValues [other]", $"Microsoft.Dynamics.CRM.DoesNotContainValues(PropertyName='{column}',PropertyValues=[\"999999999\"])"));
        Assert.StartsWith("rejected", await Count("ContainValues [a] as a number", $"Microsoft.Dynamics.CRM.ContainValues(PropertyName='{column}',PropertyValues=[{a}])"), StringComparison.Ordinal);
        Assert.Equal("rejected 0x80040203", await Count("eq 'a,b'", $"{column} eq '{a},{b}'"));
        Assert.Equal("1 match", await Count("ne null", $"{column} ne null"));
    }
}
