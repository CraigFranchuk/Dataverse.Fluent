using System.Net;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Dataverse compares the names in a request URL with their case, as established on 2026-12-03 (#205). The Testing
// package depends on it: FakeRoute compares a route's path pattern with its case, so a test fails on a request that
// Dataverse would reject. Read-only.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class UrlCaseContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public UrlCaseContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private async Task<HttpStatusCode> StatusOfAsync(string url)
    {
        try
        {
            using var response = await _fixture.Client.Transport.SendAsync(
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
    [InlineData("accounts?$top=1", "Accounts?$top=1")]
    [InlineData("WhoAmI", "whoami")]
    [InlineData("RetrieveTotalRecordCount(EntityNames=@e)?@e=%5B%22account%22%5D", "retrievetotalrecordcount(EntityNames=@e)?@e=%5B%22account%22%5D")]
    [InlineData("EntityDefinitions(LogicalName='account')?$select=PrimaryIdAttribute", "entitydefinitions(LogicalName='account')?$select=PrimaryIdAttribute")]
    [InlineData("EntityDefinitions(LogicalName='account')?$select=PrimaryIdAttribute", "EntityDefinitions(logicalname='account')?$select=PrimaryIdAttribute")]
    public async Task ANameInAnotherCase_IsRejected(string url, string otherCase)
    {
        ContractTest.RequireOptIn();

        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(url));
        Assert.False((int)await StatusOfAsync(otherCase) is >= 200 and < 300);
    }

    [Fact]
    public async Task ABoundFunctionOrNavigationPropertyInAnotherCase_IsRejected()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var me = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, "WhoAmI", ct: ct);
        var user = (string)me["UserId"]!;
        var page = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, "accounts?$select=accountid&$top=1", ct: ct);
        var account = (string)page["value"]![0]!["accountid"]!;
        var target = Uri.EscapeDataString($"{{\"@odata.id\":\"accounts({account})\"}}");
        var function = $"systemusers({user})/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Target=@t)?@t={target}";

        Assert.Equal(HttpStatusCode.OK, await StatusOfAsync(function));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(function.Replace("Microsoft.Dynamics.CRM", "microsoft.dynamics.crm", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(function.Replace("RetrievePrincipalAccess", "retrieveprincipalaccess", StringComparison.Ordinal)));
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync(function.Replace("(Target=", "(target=", StringComparison.Ordinal)));

        Assert.True((int)await StatusOfAsync($"accounts({account})/primarycontactid") is >= 200 and < 300);
        Assert.Equal(HttpStatusCode.NotFound, await StatusOfAsync($"accounts({account})/PrimaryContactId"));
    }
}
