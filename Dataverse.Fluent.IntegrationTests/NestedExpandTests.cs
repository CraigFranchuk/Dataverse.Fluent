using System.Text.Json.Serialization;

namespace Dataverse.Fluent.IntegrationTests;

// Nested expands, the single-valued expand options and SelectAll on a query (#112), against Dataverse. Each test seeds an
// account with two contacts, one of them its primary contact. Records created here are deleted by the fixture when the
// run ends.
[Collection("Dataverse Integration Tests")]
public class NestedExpandTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public NestedExpandTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DataverseEntity("account", "accounts")]
    private sealed class NestAccount
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [JsonPropertyName("primarycontactid")]
        public NestContact? PrimaryContact { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<NestContact>? Contacts { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class NestContact
    {
        [JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [JsonPropertyName("firstname")]
        public string? FirstName { get; set; }

        [JsonPropertyName("owninguser")]
        public NestUser? Owner { get; set; }
    }

    [DataverseEntity("systemuser", "systemusers")]
    private sealed class NestUser
    {
        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }
    }

    private async Task<Guid> SeedAsync()
    {
        var account = (await _fixture.Client.Entity<NestAccount>().Set(a => a.Name, $"Nest {Guid.NewGuid():N}").CreateAsync(Ct)).Id!.Value;
        Guid alice = Guid.Empty;
        foreach (var name in new[] { "Alice", "Bob" })
        {
            var id = (await _fixture.Client.Entity<NestContact>()
                .Set(c => c.FirstName, name)
                .Set("lastname", "NestedExpand")
                .SetLookup("parentcustomerid_account", "accounts", account)
                .CreateAsync(Ct)).Id!.Value;
            if (name == "Alice")
                alice = id;
        }

        await _fixture.Client.Entity<NestAccount>(account).Set(a => a.PrimaryContactId, alice).UpdateAsync(Ct);
        return account;
    }

    // In a query, Dataverse refuses $orderby and $top on a collection with a nested expand (see ExpandContractTests); a
    // retrieve of one record applies them.
    [Fact]
    public async Task InARetrieve_ACollectionWithTopOrderByAndANestedExpand_ReadsTheFirstRecordsOwner()
    {
        var account = await SeedAsync();

        var row = await _fixture.Client.Entity<NestAccount>(account)
            .Select(a => a.Name)
            .Expand(a => a.Contacts, e => e
                .Select(c => c.FirstName)
                .OrderBy(c => c.FirstName, descending: true)
                .Top(1)
                .Expand(c => c.Owner, o => o.Select(u => u.FullName)))
            .RetrieveAsync(Ct);

        Assert.NotNull(row);
        var contact = Assert.Single(row.Contacts!);
        Assert.Equal("Bob", contact.FirstName);
        Assert.False(string.IsNullOrEmpty(contact.Owner?.FullName));
    }

    [Fact]
    public async Task InAQuery_ACollectionWithAFilterAndANestedExpand_ReadsTheRelatedRecordsOwner()
    {
        var account = await SeedAsync();

        var row = Assert.Single(await _fixture.Client.Query<NestAccount>()
            .Select(a => a.Name)
            .Where(a => a.AccountId == account)
            .Expand(a => a.Contacts, e => e
                .Select(c => c.FirstName)
                .Where(c => c.FirstName == "Bob")
                .Expand(c => c.Owner, o => o.Select(u => u.FullName)))
            .GetListAsync(Ct));

        var contact = Assert.Single(row.Contacts!);
        Assert.Equal("Bob", contact.FirstName);
        Assert.False(string.IsNullOrEmpty(contact.Owner?.FullName));
    }

    [Fact]
    public async Task ASingleValuedExpandWithAFilter_ReturnsTheRecord_OrNullWhenItDoesNotMatch()
    {
        var account = await SeedAsync();

        var matched = await _fixture.Client.Entity<NestAccount>(account)
            .Expand(a => a.PrimaryContact, e => e.Select(c => c.FirstName).Where(c => c.FirstName == "Alice").Expand(c => c.Owner))
            .RetrieveAsync(Ct);
        var unmatched = Assert.Single(await _fixture.Client.Query<NestAccount>()
            .Where(a => a.AccountId == account)
            .Expand(a => a.PrimaryContact, e => e.Where(c => c.FirstName == "Nobody"))
            .GetListAsync(Ct));

        Assert.Equal("Alice", matched!.PrimaryContact?.FirstName);
        Assert.NotNull(matched.PrimaryContact!.Owner);
        Assert.Null(unmatched.PrimaryContact);
    }

    [Fact]
    public async Task SelectAll_OnAQuery_ReadsTheMappedColumns()
    {
        var account = await SeedAsync();

        var row = Assert.Single(await _fixture.Client.Query<NestAccount>().SelectAll().Where(a => a.AccountId == account).GetListAsync(Ct));

        Assert.StartsWith("Nest ", row.Name);
        Assert.NotNull(row.PrimaryContactId);
    }
}
