using System.Net;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Schema.Metadata;

namespace Dataverse.Fluent.Schema.Tests;

/// <summary><see cref="SchemaReader"/> against a fake environment: what it requests, what it keeps, and how it fails.</summary>
public class SchemaReaderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeEnvironment Environment()
    {
        var environment = FakeEnvironment.WithStandardTables();
        environment.Table("incident", "incidents")
            .Column("incidentid", "Uniqueidentifier", update: false)
            .Column("title", "String")
            .Lookup("primarycontactid", "Lookup", ("contact", "primarycontactid"));
        return environment;
    }

    private static int NameRequests(FakeEnvironment environment)
        => environment.Transport.Requests.Count(r => r.Path == "EntityDefinitions");

    [DataverseEntity("incident", "incidents")]
    public class Case
    {
        [DataverseColumn("title")]
        public string? Title { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }
    }

    [Fact]
    public async Task AMetadataRequestThatFails_IsThrown_NotReported()
    {
        var environment = Environment();
        environment.MetadataFailure = _ => FakeEnvironment.Error(HttpStatusCode.Forbidden, "Principal user is missing prvReadEntity privilege.", "0x80040220");

        var ex = await Assert.ThrowsAsync<DataverseException>(() => environment.ValidateAsync(typeof(Case)));

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    [Fact]
    public async Task AMetadataRequestThatFails_AfterTheTableWasRead_IsThrownToo()
    {
        var environment = Environment();
        environment.MetadataFailure = r => r.Path == "EntityDefinitions" ? FakeEnvironment.Error(HttpStatusCode.Forbidden, "No access.") : null;

        // The entity set of the lookup's target is read with a filter on EntityDefinitions.
        var ex = await Assert.ThrowsAsync<DataverseException>(() => environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(Case)));

        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    // The reader reads one page; a paged response would leave the rest out without a sign.
    [Theory]
    [InlineData("EntityDefinitions(LogicalName='incident')", "Attributes@odata.nextLink")]
    [InlineData("EntityDefinitions(LogicalName='incident')/Attributes/Microsoft.Dynamics.CRM.LookupAttributeMetadata", "@odata.nextLink")]
    [InlineData("EntityDefinitions", "@odata.nextLink")]
    public async Task APagedMetadataResponse_IsRejected(string path, string property)
    {
        var environment = Environment();
        environment.NextLinkProperty = r => r.Path == path ? property : null;

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(Case)));

        Assert.Contains($"is paged ('{property}'), and the schema reader reads one page", ex.Message);
    }

    [Fact]
    public async Task EntitySets_AreAskedFor25AtATime_AndKept()
    {
        var environment = Environment();
        using var reader = new SchemaReader(environment.Transport, 4);
        string[] names = ["account", "contact", .. Enumerable.Range(1, 28).Select(i => $"new_table{i}")];

        var sets = await reader.GetEntitySetsAsync(names, Ct);

        Assert.Equal(30, sets.Count);
        Assert.Equal(("accounts", "contacts", null), (sets["account"], sets["contact"], sets["new_table28"]));
        Assert.Equal([25, 5], environment.Transport.Requests.Select(r => r.GetQueryOption("$filter")!.Split(" or ").Length));

        // Asked again, with one new name: only that one is requested. A table that does not exist is remembered too.
        await reader.GetEntitySetsAsync([.. names, "team"], Ct);
        Assert.Equal("LogicalName eq 'team'", environment.Transport.Requests[^1].GetQueryOption("$filter"));
        Assert.Equal(3, environment.Transport.Requests.Count);
    }

    [Fact]
    public async Task ATableFoundByItsEntitySet_IsAskedForOnce()
    {
        var environment = Environment();
        using var reader = new SchemaReader(environment.Transport, 4);

        Assert.Equal("incident", await reader.FindLogicalNameAsync("incidents", Ct));
        Assert.Equal("incident", await reader.FindLogicalNameAsync("incidents", Ct));
        Assert.Null(await reader.FindLogicalNameAsync("nosuchset", Ct));
        Assert.Null(await reader.FindLogicalNameAsync("nosuchset", Ct));

        Assert.Equal(2, NameRequests(environment));

        // The answer also holds the table's entity set.
        Assert.Equal("incidents", (await reader.GetEntitySetsAsync(["incident"], Ct))["incident"]);
        Assert.Equal(2, NameRequests(environment));
    }

    [Fact]
    public async Task ATableThatWasRead_IsKnownByItsEntitySet_WithoutARequest()
    {
        var environment = Environment();
        using var reader = new SchemaReader(environment.Transport, 4);

        await reader.GetTableAsync("contact", Ct);
        await reader.GetTableAsync("contact", Ct);

        Assert.Equal("contact", await reader.FindLogicalNameAsync("contacts", Ct));
        Assert.Equal(0, NameRequests(environment));
        Assert.Single(environment.Transport.Requests, r => r.Path == "EntityDefinitions(LogicalName='contact')");
    }

    [EntitySet("incidents")]
    public class CaseBySet
    {
        [DataverseColumn("title")]
        public string? Title { get; set; }
    }

    [Fact]
    public async Task AModelMappedByEntitySetAlone_IsValidatedAgainstItsTable()
    {
        var environment = Environment();

        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(CaseBySet));

        Assert.True(report.Findings.Count == 0, report.ToString());
        Assert.Equal("EntitySetName eq 'incidents'", Assert.Single(environment.Transport.Requests, r => r.Path == "EntityDefinitions").GetQueryOption("$filter"));
        Assert.Single(environment.Transport.Requests, r => r.Path == "EntityDefinitions(LogicalName='incident')");
    }
}
