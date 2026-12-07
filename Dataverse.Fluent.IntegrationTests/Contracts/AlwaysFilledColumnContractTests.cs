using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// The schema validator (DVS043) reports a non-nullable property on a column that can be empty, and takes that from the
// column's requirement level. It leaves out createdon, modifiedon, statuscode and versionnumber (ColumnSchema.CanBeEmpty
// in Dataverse.Fluent.Schema): Dataverse fills them on every record, whatever their requirement level says. This checks
// both halves for account and contact, and writes each requirement level to the test output. Read-only.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class AlwaysFilledColumnContractTests(DataverseTestFixture fixture)
{
    private static readonly string[] Columns = ["createdon", "modifiedon", "statuscode", "versionnumber"];

    [Theory]
    [InlineData("account", "accounts")]
    [InlineData("contact", "contacts")]
    public async Task TheColumnsTheValidatorTakesAsAlwaysFilled_AreNeverEmpty(string logicalName, string entitySet)
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        var filter = string.Join(" or ", Columns.Select(c => $"LogicalName eq '{c}'"));
        var metadata = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')/Attributes?$select=LogicalName,RequiredLevel&$filter={filter}", ct: ct);
        var levels = metadata["value"]!.AsArray().ToDictionary(a => (string)a!["LogicalName"]!, a => (string?)a!["RequiredLevel"]?["Value"]);
        foreach (var column in Columns)
            TestContext.Current.TestOutputHelper?.WriteLine($"{logicalName}.{column}: requirement level {levels.GetValueOrDefault(column) ?? "(not found)"}");

        // No record has one of them empty.
        var empty = string.Join(" or ", Columns.Select(c => $"{c} eq null"));
        var records = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"{entitySet}?$select={string.Join(",", Columns)}&$filter={empty}&$top=1", ct: ct);

        Assert.Equal(Columns.Order(), levels.Keys.Order());
        Assert.Empty(records["value"]!.AsArray());
    }
}
