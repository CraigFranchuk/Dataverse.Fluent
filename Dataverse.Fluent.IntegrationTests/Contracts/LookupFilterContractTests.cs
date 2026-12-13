namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Needs live check: this test was written for #352 and has not been run. The library writes a filter on a polymorphic
// lookup reached through a related record (x.PrimaryContact.ParentCustomerId.Id) as a navigation path that ends at
// the lookup value, "primarycontactid/_parentcustomerid_value" (ODataExpressionVisitor.TryGetLookupValuePath). This
// pins that Dataverse accepts that path. It only reads: no record is created.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class LookupFilterContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public LookupFilterContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AFilter_OnALookupValueThroughANavigationProperty_IsAccepted()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        // No record has this parent, so the answer is an empty page; a rejected path would be an error instead.
        var page = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"accounts?$select=accountid&$top=1&$filter=primarycontactid/_parentcustomerid_value eq '{Guid.NewGuid()}'",
            ct: ct);

        Assert.Empty(page["value"]!.AsArray());
    }
}
