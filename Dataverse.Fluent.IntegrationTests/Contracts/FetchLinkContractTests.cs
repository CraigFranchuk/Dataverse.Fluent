using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Needs live check: this test was written for #355 and has not been run. FetchBuilder<T>.AddLink writes a link-entity,
// and FetchLinkBuilder tells the caller to read a linked attribute by the name "{alias}.{attribute}". This pins that
// the Web API accepts the link and returns the attribute under that name. It only reads: no record is created.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class FetchLinkContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public FetchLinkContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ALinkedAttribute_IsReturnedAsAliasDotAttribute()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        const string fetchXml =
            "<fetch top=\"1\"><entity name=\"account\"><attribute name=\"accountid\" />" +
            "<link-entity name=\"contact\" from=\"contactid\" to=\"primarycontactid\" link-type=\"inner\" alias=\"pc\">" +
            "<attribute name=\"contactid\" /></link-entity></entity></fetch>";

        var page = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"accounts?fetchXml={Uri.EscapeDataString(fetchXml)}", ct: ct);

        // An inner join returns only accounts that have a primary contact, so each row carries the contact's key.
        var rows = page["value"]!.AsArray();
        Assert.SkipWhen(rows.Count == 0, "No account with a primary contact: the name of a linked attribute was not seen.");
        Assert.All(rows, row => Assert.True(((JsonObject)row!).ContainsKey("pc.contactid"), row!.ToJsonString()));
    }
}
