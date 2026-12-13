using Dataverse.Fluent.Builders;
using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Passed 2026-12-10 (#381). WithRelated on a write builder sends a deep insert: an account with contacts nested under
// contact_customer_accounts, each written by its own builder (an explicit null is sent), by CreateAsync() and in a batch
// changeset. Dataverse accepts the nested payload and creates the contacts. The nested records are not tracked by the
// fixture (it deletes what a POST answered with an ID), so each test deletes the contacts it created, in a finally block,
// by the account they hang from. Not covered: a related record's lookup bound to a batch reference ($n), whose resolution
// inside a nested record has not been checked (needs live check).
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class WriteBuilderRelatedContractTests(DataverseTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private EntityWriteBuilder<Contact> ContactWrite(string lastName)
        => fixture.Client.Entity<Contact>().Set(c => c.LastName, lastName).Set(c => c.JobTitle, null);

    private async Task DeleteContactsOfAsync(Guid account)
    {
        var contacts = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).Select(c => new { c.ContactId }).GetAllAsync(ct: Ct);
        foreach (var contact in contacts)
            await fixture.Client.Entity<Contact>(contact.ContactId).DeleteAsync(Ct);
    }

    [Fact]
    public async Task CreateAsync_CreatesTheAccountWithItsContacts()
    {
        ContractTest.RequireOptIn();
        var name = $"WR {Guid.NewGuid():N}"; // a contact's last name is at most 50 characters, with the suffix
        Guid? account = null;
        try
        {
            account = (await fixture.Client.Entity<Account>().Set(a => a.Name, name)
                .WithRelated(a => a.Contacts, [ContactWrite(name + " one"), ContactWrite(name + " two")])
                .CreateAsync(Ct)).Id;

            var contacts = await fixture.Client.Entity<Account>(account!.Value).Related(a => a.Contacts).Select(c => new { c.LastName }).GetAllAsync(ct: Ct);
            Assert.Equal([name + " one", name + " two"], contacts.Select(c => c.LastName).Order());
        }
        finally
        {
            if (account is { } id)
                await DeleteContactsOfAsync(id);
        }
    }

    [Fact]
    public async Task ARequestInABatchChangeset_CreatesTheAccountWithItsContacts()
    {
        ContractTest.RequireOptIn();
        var name = $"WR {Guid.NewGuid():N}"; // a contact's last name is at most 50 characters, with the suffix
        Guid? account = null;
        try
        {
            var result = await fixture.Client.Batch()
                .Add(fixture.Client.Entity<Account>().Set(a => a.Name, name)
                    .WithRelated(a => a.Contacts, [ContactWrite(name + " one")]).ToCreateRequest(), out var created)
                .ExecuteOrThrowAsync(Ct);
            account = result[created].EntityId;

            var count = await fixture.Client.Entity<Account>(account!.Value).Related(a => a.Contacts).CountAsync(Ct);
            Assert.Equal(1, count);
        }
        finally
        {
            if (account is { } id)
                await DeleteContactsOfAsync(id);
        }
    }
}
