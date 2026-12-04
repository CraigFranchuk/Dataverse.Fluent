using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Not yet run (#233). The schema validator reports a column that cannot be updated (DVS040) and one that cannot be
// written at all (DVS041), but not one that can be updated and not created, such as statecode. Whether to report it
// depends on what Dataverse does with such a column on create. Each test writes what it finds to the test output.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class CreateOnlyColumnContractTests(DataverseTestFixture fixture)
{
    // Which columns of a table can be updated and not created. Read-only.
    [Theory]
    [InlineData("contact")]
    [InlineData("incident")]
    public async Task ColumnsValidForUpdateAndNotForCreate_AreWrittenOut(string logicalName)
    {
        ContractTest.RequireOptIn();

        var attributes = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')/Attributes?$select=LogicalName,IsValidForCreate,IsValidForUpdate&$filter=IsValidForCreate eq false and IsValidForUpdate eq true",
            ct: TestContext.Current.CancellationToken);

        var names = attributes["value"]!.AsArray().Select(a => (string)a!["LogicalName"]!).Order(StringComparer.Ordinal).ToList();
        TestContext.Current.TestOutputHelper?.WriteLine($"{logicalName}: {names.Count} columns valid for update and not for create: {string.Join(", ", names)}");
    }

    // Creates a contact with statecode = 1 (inactive) and writes out whether Dataverse rejected the request, ignored
    // the value (the contact is active) or stored it. The contact is deleted by the fixture.
    [Fact]
    public async Task StateCodeOnCreate_IsWrittenOut()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var representation = new Dictionary<string, string> { ["Prefer"] = "return=representation" };
        var body = new JsonObject { ["lastname"] = $"State contract {Guid.NewGuid():N}"[..40], ["statecode"] = 1 };

        try
        {
            var contact = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "contacts", body, representation, ct);
            TestContext.Current.TestOutputHelper?.WriteLine($"statecode = 1 on create was accepted; the contact has statecode = {contact["statecode"]}, statuscode = {contact["statuscode"]}.");
        }
        catch (DataverseException ex)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"statecode = 1 on create was rejected: {(int)ex.StatusCode} {ex.Message}");
        }
    }
}
