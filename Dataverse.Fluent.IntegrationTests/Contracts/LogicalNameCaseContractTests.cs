using System.Net;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Not yet run (#228). The schema validator reads a model's table with EntityDefinitions(LogicalName='<name>') and
// reports DVS004 when the table it gets has the name in another case. That is right whichever way Dataverse answers a
// name in another case: with the table (the validator compares the names), or with 404 (the model gets DVS001). This
// records which it is, in the test output, and fails on any third answer. UrlCaseContractTests covers the names in a
// URL, not the value of this key. Read-only.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class LogicalNameCaseContractTests(DataverseTestFixture fixture)
{
    [Fact]
    public async Task ALogicalNameInAnotherCase_FindsTheTable_OrNothing()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        var exact = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, "EntityDefinitions(LogicalName='account')?$select=LogicalName", ct: ct);
        Assert.Equal("account", (string?)exact["LogicalName"]);

        try
        {
            var other = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, "EntityDefinitions(LogicalName='Account')?$select=LogicalName", ct: ct);
            TestContext.Current.TestOutputHelper?.WriteLine($"LogicalName='Account' finds the table: {other.ToJsonString()}");
            Assert.Equal("account", (string?)other["LogicalName"]);
        }
        catch (DataverseException ex)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"LogicalName='Account': {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
            Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        }
    }
}
