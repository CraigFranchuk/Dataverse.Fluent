using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Not yet run (#234). The schema reader reads one page of each metadata response and throws when a response carries a
// next link. These tests read the widest metadata the reader asks for and expect no next link. Read-only.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class MetadataPagingContractTests(DataverseTestFixture fixture)
{
    private static void AssertOnePage(JsonObject response, string what)
    {
        var links = response.Where(p => p.Key.EndsWith("@odata.nextLink", StringComparison.Ordinal)).Select(p => p.Key).ToList();
        Assert.True(links.Count == 0, $"{what} is paged: {string.Join(", ", links)}");
    }

    // The tables with the most columns and relationships in a standard environment.
    [Theory]
    [InlineData("account")]
    [InlineData("contact")]
    [InlineData("systemuser")]
    public async Task ATableDefinition_WithItsColumnsAndRelationships_IsOnePage(string logicalName)
    {
        ContractTest.RequireOptIn();

        var definition = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')?$select=LogicalName,SchemaName,EntitySetName" +
            "&$expand=Attributes($select=LogicalName,SchemaName,AttributeType,AttributeTypeName,AttributeOf,IsValidForRead,IsValidForCreate,IsValidForUpdate,RequiredLevel)," +
            "ManyToOneRelationships($select=ReferencingAttribute,ReferencedEntity,ReferencingEntityNavigationPropertyName)," +
            "OneToManyRelationships($select=ReferencingEntity,ReferencedEntityNavigationPropertyName)," +
            "ManyToManyRelationships($select=Entity1LogicalName,Entity2LogicalName,Entity1NavigationPropertyName,Entity2NavigationPropertyName)",
            ct: TestContext.Current.CancellationToken);

        TestContext.Current.TestOutputHelper?.WriteLine(
            $"{logicalName}: {definition["Attributes"]!.AsArray().Count} columns, {definition["ManyToOneRelationships"]!.AsArray().Count} many-to-one, " +
            $"{definition["OneToManyRelationships"]!.AsArray().Count} one-to-many, {definition["ManyToManyRelationships"]!.AsArray().Count} many-to-many relationships.");
        AssertOnePage(definition, $"The definition of {logicalName}");
        Assert.True(definition["Attributes"]!.AsArray().Count > 100);
    }

    [Theory]
    [InlineData("account")]
    [InlineData("systemuser")]
    public async Task TheLookupsAndDatesOfATable_AreOnePage(string logicalName)
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        var lookups = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')/Attributes/Microsoft.Dynamics.CRM.LookupAttributeMetadata?$select=LogicalName,Targets", ct: ct);
        var dates = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='{logicalName}')/Attributes/Microsoft.Dynamics.CRM.DateTimeAttributeMetadata?$select=LogicalName,DateTimeBehavior", ct: ct);

        AssertOnePage(lookups, $"The lookups of {logicalName}");
        AssertOnePage(dates, $"The dates of {logicalName}");
    }

    // Every table's name, which the reader asks for to suggest a name when a table is not found.
    [Fact]
    public async Task TheNamesOfEveryTable_AreOnePage()
    {
        ContractTest.RequireOptIn();

        var tables = await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, "EntityDefinitions?$select=LogicalName,EntitySetName",
            ct: TestContext.Current.CancellationToken);

        TestContext.Current.TestOutputHelper?.WriteLine($"{tables["value"]!.AsArray().Count} tables.");
        AssertOnePage(tables, "The list of tables");
    }
}
