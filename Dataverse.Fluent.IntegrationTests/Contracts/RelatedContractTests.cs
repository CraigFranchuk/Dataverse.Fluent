using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Passed 2026-12-10 (#380). Entity<T>().Related(...) queries accounts(id)/contact_customer_accounts and
// accounts(key='value')/contact_customer_accounts: Dataverse answers a list, a filter, GetAllAsync() and CountAsync() on
// both paths, with and without a filter, for a key whose value holds an apostrophe, and a record with no related records
// lists none. Each test creates an account and a contact (deleted by the fixture) and associates them.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class RelatedContractTests(DataverseTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<(Guid Account, Guid Contact, string LastName)> AccountWithAContactAsync(Action<Builders.EntityWriteBuilder<Account>>? configure = null)
    {
        var write = fixture.Client.Entity<Account>().Set(a => a.Name, $"Related contract {Guid.NewGuid():N}");
        configure?.Invoke(write);
        var account = (await write.CreateAsync(Ct)).Id!.Value;
        var lastName = $"Related contract {Guid.NewGuid():N}";
        var contact = (await fixture.Client.Entity<Contact>().Set(c => c.LastName, lastName).CreateAsync(Ct)).Id!.Value;
        await fixture.Client.Associate().From<Account>(account).Via(a => a.Contacts).To<Contact>(contact).AssociateAsync(Ct);
        return (account, contact, lastName);
    }

    [Fact]
    public async Task ByIdAndTheModelsNavigation_ListsFiltersAndCountsTheRelatedRecords()
    {
        ContractTest.RequireOptIn();
        var (account, contact, lastName) = await AccountWithAContactAsync();

        var contacts = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).Select(c => new { c.ContactId, c.LastName }).GetAllAsync(ct: Ct);
        var filtered = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).Where(c => c.LastName == lastName).GetListAsync(Ct);
        var none = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).Where(c => c.LastName == "nobody " + Guid.NewGuid()).GetListAsync(Ct);
        var count = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).CountAsync(Ct);
        var filteredCount = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).Where(c => c.LastName == lastName).CountAsync(Ct);

        Assert.Equal(contact, Assert.Single(contacts).ContactId);
        Assert.Single(filtered);
        Assert.Empty(none);
        Assert.Equal(1, count);
        Assert.Equal(1, filteredCount);
    }

    [Fact]
    public async Task ByAnAlternateKeyWithAnApostrophe_ListsAndCountsTheRelatedRecords()
    {
        ContractTest.RequireOptIn();
        var column = fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");
        var key = $"O'Brien {Guid.NewGuid():N}";
        var (_, contact, _) = await AccountWithAContactAsync(w => w.Set(column!, key));

        var contacts = await fixture.Client.Entity<Account>().UsingAlternateKey(column!, key)
            .Related<Contact>("contact_customer_accounts").Select(c => new { c.ContactId }).GetAllAsync(ct: Ct);
        var count = await fixture.Client.Entity<Account>().UsingAlternateKey(column!, key).Related<Contact>("contact_customer_accounts").CountAsync(Ct);

        Assert.Equal(contact, Assert.Single(contacts).ContactId);
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ARecordWithNoRelatedRecords_ListsNone()
    {
        ContractTest.RequireOptIn();
        var account = (await fixture.Client.Entity<Account>().Set(a => a.Name, $"Related contract {Guid.NewGuid():N}").CreateAsync(Ct)).Id!.Value;

        var contacts = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).GetListAsync(Ct);
        var count = await fixture.Client.Entity<Account>(account).Related(a => a.Contacts).CountAsync(Ct);

        Assert.Empty(contacts);
        Assert.Equal(0, count);
    }
}
