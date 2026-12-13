using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// A lookup bound to a Content-ID reference ("x@odata.bind": "$1") from a request the write builders build (#369).
// BatchTests checks the bind on a create added with AddCreate. Checked 2026-12-10: Dataverse resolves the bind for
// - A create from the builder, its [DataverseLookup] property bound with SetLookup(x => x.Lookup, reference).
// - A polymorphic lookup bound through the target named by its entity set.
// - An update of an existing record that binds its lookup to the record created just before.
// Each test deletes the records it creates; the fixture's own cleanup is the fallback.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class LookupReferenceContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public LookupReferenceContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [DataverseEntity("account", "accounts")]
    private sealed class NewAccount
    {
        public string Name { get; set; } = string.Empty;
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class NewContact
    {
        public string LastName { get; set; } = string.Empty;

        // The customer lookup through its account navigation property.
        [DataverseLookup("parentcustomerid", "accounts", NavigationProperty = "parentcustomerid_account")]
        public Guid? ParentAccountId { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class PolymorphicContact
    {
        public string LastName { get; set; } = string.Empty;

        [DataverseLookup("parentcustomerid")]
        [DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
        [DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
        public DataverseReference? Customer { get; set; }
    }

    private static string Name(string label) => $"Lookup reference {label} {Guid.NewGuid():N}";

    private static string Describe(BatchResult result)
        => string.Join(" | ", result.Results.Select(e => $"{e.ContentId}: {e.Outcome} {(int)e.StatusCode} {e.Body}"));

    // Deletes the records in the order given, so a child goes before its parent. A record that was never created (no
    // ID) is skipped, and one already gone is not an error. Not cancelled with the test: cleanup runs to the end.
    private async Task DeleteAsync(params (string EntitySet, Guid? Id)[] records)
    {
        foreach (var (entitySet, id) in records)
        {
            if (id is { } existing)
                await _fixture.Client.Batch().ContinueOnError().AddDelete(entitySet, existing).ExecuteAsync(CancellationToken.None);
        }
    }

    private async Task<Guid?> ParentOfAsync(Guid contactId, CancellationToken ct)
    {
        var contact = await _fixture.Client.Transport.ExecuteRequestAsync(
            HttpMethod.Get, $"contacts({contactId})?$select=_parentcustomerid_value", ct: ct);
        return (string?)contact["_parentcustomerid_value"] is { } parent ? Guid.Parse(parent) : null;
    }

    [Fact]
    public async Task ACreateFromTheBuilder_WithItsLookupBoundToAReference_PointsAtTheRecordCreatedBefore()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null, contactId = null;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<NewAccount>().Set(a => a.Name, Name("account")).ToCreateRequest(), out var account)
                .Add(client.Entity<NewContact>()
                    .Set(c => c.LastName, Name("contact")[..40])
                    .SetLookup(c => c.ParentAccountId, account)
                    .ToCreateRequest())
                .ExecuteAsync(ct);
            accountId = result.Results[0].EntityId;
            contactId = result.Results[1].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            Assert.Equal(Assert.NotNull(accountId), await ParentOfAsync(Assert.NotNull(contactId), ct));
        }
        finally
        {
            await DeleteAsync(("contacts", contactId), ("accounts", accountId));
        }
    }

    [Fact]
    public async Task APolymorphicLookup_BoundToAReferenceThroughItsEntitySet_PointsAtTheRecordCreatedBefore()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null, contactId = null;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<NewAccount>().Set(a => a.Name, Name("account")).ToCreateRequest(), out var account)
                .Add(client.Entity<PolymorphicContact>()
                    .Set(c => c.LastName, Name("polymorphic")[..40])
                    .SetLookup(c => c.Customer, "accounts", account)
                    .ToCreateRequest())
                .ExecuteAsync(ct);
            accountId = result.Results[0].EntityId;
            contactId = result.Results[1].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            Assert.Equal(Assert.NotNull(accountId), await ParentOfAsync(Assert.NotNull(contactId), ct));
        }
        finally
        {
            await DeleteAsync(("contacts", contactId), ("accounts", accountId));
        }
    }

    [Fact]
    public async Task AnUpdateOfAnExistingRecord_WithItsLookupBoundToAReference_PointsAtTheRecordCreatedBefore()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null;
        var contactId = (await client.Entity<NewContact>().Set(c => c.LastName, Name("existing")[..40]).CreateAsync(ct)).Id;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<NewAccount>().Set(a => a.Name, Name("account")).ToCreateRequest(), out var account)
                .Add(client.Entity<NewContact>(Assert.NotNull(contactId)).SetLookup(c => c.ParentAccountId, account).ToUpdateRequest())
                .ExecuteAsync(ct);
            accountId = result.Results[0].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            Assert.Equal(Assert.NotNull(accountId), await ParentOfAsync(contactId.Value, ct));
        }
        finally
        {
            await DeleteAsync(("contacts", contactId), ("accounts", accountId));
        }
    }
}
