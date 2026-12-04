using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Not yet run (#232). Three things the schema validator allows for without knowing whether an environment has them.
// Each test writes what it finds to the test output.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class ValidatorAssumptionContractTests(DataverseTestFixture fixture)
{
    // The validator does not hold a mapped table against a lookup whose metadata lists no targets. Read-only.
    [Theory]
    [InlineData("asyncoperation")]
    [InlineData("queueitem")]
    public async Task LookupsWhoseMetadataListsNoTargets_AreWrittenOut(string logicalName)
    {
        ContractTest.RequireOptIn();

        var lookups = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')/Attributes/Microsoft.Dynamics.CRM.LookupAttributeMetadata?$select=LogicalName,Targets",
            ct: TestContext.Current.CancellationToken);

        var without = lookups["value"]!.AsArray().Where(a => a!["Targets"] is not JsonArray { Count: > 0 }).Select(a => (string)a!["LogicalName"]!).ToList();
        TestContext.Current.TestOutputHelper?.WriteLine($"{logicalName}: {without.Count} lookups without targets: {string.Join(", ", without)}");
        Assert.NotEmpty(lookups["value"]!.AsArray());
    }

    // The validator leaves out a relationship that has no navigation property name. Read-only.
    [Fact]
    public async Task RelationshipsWithoutANavigationPropertyName_AreCounted()
    {
        ContractTest.RequireOptIn();

        var relationships = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            "RelationshipDefinitions/Microsoft.Dynamics.CRM.OneToManyRelationshipMetadata?$select=SchemaName&$filter=ReferencingEntityNavigationPropertyName eq null",
            ct: TestContext.Current.CancellationToken);

        var names = relationships["value"]!.AsArray().Select(r => (string)r!["SchemaName"]!).ToList();
        TestContext.Current.TestOutputHelper?.WriteLine($"{names.Count} one-to-many relationships without a referencing navigation property name: {string.Join(", ", names.Take(20))}");
    }

    // The validator accepts "{navigation}@odata.bind" on a collection-valued navigation property. This creates a contact,
    // then an account that binds it through contact_customer_accounts, and expects the contact to point at the account.
    // Both records are deleted by the fixture.
    [Fact]
    public async Task ABindOnACollectionNavigationProperty_RelatesTheRecordsOnCreate()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var representation = new Dictionary<string, string> { ["Prefer"] = "return=representation" };
        var name = $"Bind contract {Guid.NewGuid():N}"[..40];

        var contact = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "contacts", new JsonObject { ["lastname"] = name }, representation, ct);
        var contactId = (string)contact["contactid"]!;

        var account = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "accounts",
            new JsonObject { ["name"] = name, ["contact_customer_accounts@odata.bind"] = new JsonArray($"contacts({contactId})") }, representation, ct);

        var related = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, $"contacts({contactId})?$select=_parentcustomerid_value", ct: ct);
        Assert.Equal((string)account["accountid"]!, (string?)related["_parentcustomerid_value"]);
    }
}
