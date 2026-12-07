using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Checked 2026-12-03 (#233): Dataverse accepts statecode = 1 on a contact create without an error and ignores it (the
// contact comes back with statecode = 0, statuscode = 1). The columns valid for update and not for create were contact
// statecode and lastusedincampaign, and incident statecode. The schema validator reports such a column sent on create
// as DVS042 (info). Each test writes what it finds to the test output.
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
    // the value (the contact is active) or stored it. The test deletes the contact itself and checks that it is gone;
    // the fixture's cleanup would delete it too.
    [Fact]
    public async Task StateCodeOnCreate_IsWrittenOut()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var representation = new Dictionary<string, string> { ["Prefer"] = "return=representation" };
        var body = new JsonObject { ["lastname"] = $"State contract {Guid.NewGuid():N}"[..40], ["statecode"] = 1 };

        string? id = null;
        try
        {
            var contact = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "contacts", body, representation, ct);
            id = (string)contact["contactid"]!;
            TestContext.Current.TestOutputHelper?.WriteLine($"statecode = 1 on create was accepted; the contact has statecode = {contact["statecode"]}, statuscode = {contact["statuscode"]}.");
        }
        catch (DataverseException ex)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"statecode = 1 on create was rejected: {(int)ex.StatusCode} {ex.Message}");
        }
        finally
        {
            if (id is not null)
            {
                await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Delete, $"contacts({id})", ct: CancellationToken.None);
                var gone = await Assert.ThrowsAsync<DataverseException>(
                    () => fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, $"contacts({id})?$select=contactid", ct: CancellationToken.None));
                Assert.Equal(System.Net.HttpStatusCode.NotFound, gone.StatusCode);
                TestContext.Current.TestOutputHelper?.WriteLine($"The contact {id} was deleted.");
            }
        }
    }
}
