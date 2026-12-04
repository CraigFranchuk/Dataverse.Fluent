using System.Net;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Checked 2026-12-03 (#226): both columns are rejected in a $select with 400 "Could not find a property named …".
// email's "to" is a PartyList whose metadata says IsValidForRead = true; contact's "isprivate" says IsValidForRead =
// false. The scaffolder answers NotFound for such a column (ColumnSchema.IsProperty). This asks Dataverse: a retrieve of
// an ID that does not exist answers 404 when every selected column is accepted, and 400 when one is not. The metadata
// of each column is written to the test output. Read-only.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class UnreadableColumnContractTests(DataverseTestFixture fixture)
{
    private async Task<HttpStatusCode> StatusOfAsync(string url)
    {
        try
        {
            using var response = await fixture.Client.Transport.SendAsync(
                new DataverseRequest(HttpMethod.Get, url), TestContext.Current.CancellationToken);
            return response.StatusCode;
        }
        catch (DataverseException ex)
        {
            TestContext.Current.TestOutputHelper?.WriteLine($"{url}: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
            return ex.StatusCode;
        }
    }

    [Theory]
    [InlineData("email", "emails", "subject", "to")]
    [InlineData("contact", "contacts", "fullname", "isprivate")]
    public async Task AColumnTheWebApiDoesNotExpose_IsRejectedInASelect(string logicalName, string entitySet, string ordinary, string column)
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        var metadata = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')/Attributes?$select=LogicalName,AttributeType,IsValidForRead&$filter=LogicalName eq '{column}'", ct: ct);
        TestContext.Current.TestOutputHelper?.WriteLine(metadata["value"]!.ToJsonString());

        var id = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync($"{entitySet}({id})?$select={ordinary}"));
        Assert.Equal(HttpStatusCode.BadRequest, await StatusOfAsync($"{entitySet}({id})?$select={column}"));
    }
}
