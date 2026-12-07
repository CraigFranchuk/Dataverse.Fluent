using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests;

// Addressing records by an alternate key whose value contains characters that IIS or Dataverse treat specially in a
// URL path. A 2026-11-18 probe found that &, ? and + failed every key-based request when sent directly (IIS rejects
// them with an HTML error page) but work inside $batch, and that / and \ fail by any route. A 2026-12-02 probe (#84)
// found that every other ASCII punctuation character works directly and inside $batch, including those .NET
// percent-encodes in a path (" < > ^ ` { | }) and those it leaves as they are (: * [ ] ~ ! $ ; = , @).
// A 2026-12-02 probe (#136) found that a key holding % followed by two hex digits (a%20b) fails when sent directly,
// as IIS rejects the double escape, and works inside $batch.
// Needs Dataverse:AccountAlternateKeyColumn. Records are deleted by the tests or by the fixture.
[Collection("Dataverse Integration Tests")]
[Trait("Requires", "AccountAlternateKey")]
public class AlternateKeyTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public AlternateKeyTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    public static TheoryData<string> AddressableValues =>
    [
        "plain", "a b", "o'b", "a&b", "a+b", "a?b", "a#b", "50%", "a:b", "a*b", "a<b>", "é日本", "a=b;c,d", "a(b)@c",
        // #84: the rest of ASCII punctuation, sent directly.
        "a\"b", "a|b", "a{b}", "a[b]", "a^b", "a`b", "a~b", "a!b", "a$b",
        // #136: a % followed by two hex digits, which IIS rejects as double escaping, so it is sent inside $batch.
        "a%20b", "a%41b"
    ];

    [Theory]
    [MemberData(nameof(AddressableValues))]
    public async Task RetrieveUpdateUpsertAndDelete_ByAlternateKey_ReachTheRecord(string text)
    {
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key(text);
        var name = $"AK {text}";
        await _fixture.Client.Entity<Account>().Set(a => a.Name, name).Set(column, key).CreateAsync(ct);

        var retrieved = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Select(a => a.Name).RetrieveAsync(ct);
        await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Set(a => a.Revenue, 10m).UpdateAsync(ct);
        var upserted = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Set(a => a.Revenue, 20m).UpsertAsync(ct: ct);
        var afterWrites = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Select(a => a.Revenue).RetrieveAsync(ct);
        await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).DeleteAsync(ct);

        Assert.Equal(name, retrieved!.Name);
        Assert.Equal(20m, afterWrites!.Revenue);
        Assert.NotEqual(Guid.Empty, upserted.Id);
        Assert.Empty(await _fixture.Client.Query<Account>().Where(a => a.Name == name).GetListAsync(ct));
    }

    [Theory]
    [MemberData(nameof(AddressableValues))]
    public async Task Upsert_ByAlternateKey_CreatesARecordThatDoesNotExist(string text)
    {
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key(text);

        var created = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key)
            .Set(a => a.Name, $"AK new {text}").UpsertAsync(ct: ct);
        var retrieved = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Select(a => a.Name).RetrieveAsync(ct);
        await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).DeleteAsync(ct);

        Assert.Equal($"AK new {text}", retrieved!.Name);
        // Dataverse identifies a record upserted by key by that key in OData-EntityId, so there is no GUID to report.
        Assert.Null(created.Id);
        Assert.Contains($"{column}=", created.EntityUrl);
    }

    [Fact]
    public async Task Upsert_ByAKeyThatHoldsAGuid_DoesNotReportTheKeyAsTheRecordId()
    {
        // Until 2.0 the GUID in the key was returned as the record's ID, for the create and for the update.
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Guid.NewGuid().ToString();

        var created = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Set(a => a.Name, "AK guid").UpsertAsync(ct: ct);
        var updated = await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).Set(a => a.Revenue, 5m).UpsertAsync(ct: ct);
        await _fixture.Client.Entity<Account>().UsingAlternateKey(column, key).DeleteAsync(ct);

        Assert.Null(created.Id);
        Assert.Null(updated.Id);
        Assert.Contains($"{column}='{key}'", created.EntityUrl);
    }

    [Theory]
    [InlineData("a&b")]
    [InlineData("a b")]
    public async Task Associate_FromARecordAddressedByAlternateKey_LinksTheRecords(string text)
    {
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key(text);
        var account = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"AK assoc {text}").Set(column, key).CreateAsync(ct);
        var contact = await _fixture.Client.Entity<Contact>().Set(c => c.LastName, $"AK assoc {Guid.NewGuid():N}"[..30]).CreateAsync(ct);

        await _fixture.Client.Associate()
            .From<Account>(column, key)
            .Via("contact_customer_accounts")
            .To<Contact>(contact.Id!.Value)
            .AssociateAsync(ct);

        var linked = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"contacts({contact.Id})?$select=_parentcustomerid_value", ct: ct);
        Assert.Equal(account.Id, Guid.Parse((string)linked["_parentcustomerid_value"]!));
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("a&b")]
    [InlineData("a+b")]
    [InlineData("50%")]
    [InlineData("o'b")]
    [InlineData("é日本")]
    public async Task Associate_ToARecordAddressedByAlternateKey_LinksTheRecords(string text)
    {
        // The target's key is in @odata.id, which Dataverse does not URL-decode: until #136 it was percent-encoded and
        // a key with a space, %, & or + was not found. Linked through a collection and through a single-valued property.
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key(text);
        var target = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"AK target {text}").Set(column, key).CreateAsync(ct);
        var parent = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"AK parent {text}").CreateAsync(ct);
        var contact = await _fixture.Client.Entity<Contact>().Set(c => c.LastName, $"AK sv {Guid.NewGuid():N}"[..30]).CreateAsync(ct);

        await _fixture.Client.Associate().From<Account>(parent.Id!.Value).Via("account_parent_account")
            .To<Account>(column, key).AssociateAsync(ct);
        await _fixture.Client.Associate().From<Contact>(contact.Id!.Value).ViaSingleValued("parentcustomerid_account")
            .To<Account>(column, key).AssociateAsync(ct);

        Assert.Equal(parent.Id, await ParentAccountAsync(target.Id!.Value, ct));
        var linked = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"contacts({contact.Id})?$select=_parentcustomerid_value", ct: ct);
        Assert.Equal(target.Id, Guid.Parse((string)linked["_parentcustomerid_value"]!));
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("a&b")]
    [InlineData("a#b")]
    [InlineData("a?b")]
    [InlineData("50%")]
    [InlineData("a%20b")]
    public async Task Disassociate_FromARecordAddressedByAlternateKey_UnlinksIt(string text)
    {
        // The target's key is in the URL path here, so it is percent-encoded, and # and ? work.
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key(text);
        var parent = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"AK parent {text}").CreateAsync(ct);
        var target = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"AK target {text}").Set(column, key)
            .SetLookup("parentaccountid", "accounts", parent.Id!.Value).CreateAsync(ct);

        await _fixture.Client.Associate().From<Account>(parent.Id!.Value).Via("account_parent_account")
            .To<Account>(column, key).DisassociateAsync(ct);

        Assert.Null(await ParentAccountAsync(target.Id!.Value, ct));
    }

    [Theory]
    [InlineData("a#b")]
    [InlineData("a?b")]
    public async Task Associate_ToAKeyDataverseCannotReadInTheBody_IsRejectedBeforeSending(string text)
    {
        var column = RequireAlternateKeyColumn();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => _fixture.Client.Associate().From<Account>(Guid.NewGuid())
            .Via("account_parent_account").To<Account>(column, Key(text)).AssociateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("cannot be used to bind or link", ex.Message);
    }

    private async Task<Guid?> ParentAccountAsync(Guid accountId, CancellationToken ct)
    {
        var record = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"accounts({accountId})?$select=_parentaccountid_value", ct: ct);
        return (string?)record["_parentaccountid_value"] is { } id ? Guid.Parse(id) : null;
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void AKeyThatDataverseCannotAddress_IsRejectedBeforeSending(string text)
    {
        var column = RequireAlternateKeyColumn();

        var ex = Assert.Throws<ArgumentException>(() => _fixture.Client.Entity<Account>().UsingAlternateKey(column, Key(text)));

        Assert.Contains("cannot be addressed", ex.Message);
    }

    [Theory]
    [InlineData("a b")]
    [InlineData("a&b")]
    [InlineData("a+b")]
    [InlineData("50%")]
    [InlineData("o'b")]
    [InlineData("é日本")]
    public async Task SetLookupByAlternateKey_BindsTheRecord(string text)
    {
        // A bind carries the key in the JSON body, which Dataverse does not URL-decode, so it is written as is.
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key(text);
        var parent = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"AK parent {text}").Set(column, key).CreateAsync(ct);

        var contact = await _fixture.Client.Entity<Contact>()
            .Set(c => c.LastName, $"AK child {Guid.NewGuid():N}"[..30])
            .SetLookupByAlternateKey("parentcustomerid_account", "accounts", column, key)
            .CreateAsync(ct);
        var linked = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"contacts({contact.Id})?$select=_parentcustomerid_value", ct: ct);

        Assert.Equal(parent.Id, Guid.Parse((string)linked["_parentcustomerid_value"]!));
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a#b")]
    [InlineData("a?b")]
    public void SetLookupByAlternateKey_WithAKeyDataverseCannotBind_IsRejectedBeforeSending(string text)
    {
        var column = RequireAlternateKeyColumn();

        var ex = Assert.Throws<ArgumentException>(() => _fixture.Client.Entity<Contact>()
            .SetLookupByAlternateKey("parentcustomerid_account", "accounts", column, Key(text)));

        Assert.Contains("cannot be used to bind or link", ex.Message);
    }

    [Fact]
    public async Task Update_ByAMissingAlternateKey_Is404_AndCreatesNothing()
    {
        // #143: UpdateAsync sends If-Match: *, so a key that matches nothing is not an upsert.
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = Key("missing");

        var ex = await Assert.ThrowsAsync<Dataverse.Fluent.Models.DataverseException>(() => _fixture.Client.Entity<Account>()
            .UsingAlternateKey(column, key).Set(a => a.Name, $"AK missing {key}").UpdateAsync(ct));

        Assert.Equal(System.Net.HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80060891", ex.ErrorCode); // "A record with the specified key values does not exist"
        var found = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"accounts?$select=accountid&$filter={column} eq '{key}'", ct: ct);
        Assert.Empty(found["value"]!.AsArray());
    }

    private string RequireAlternateKeyColumn()
    {
        var column = _fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");
        return column!;
    }

    private static string Key(string text) => $"k{Guid.NewGuid().ToString("N")[..6]}{text}";
}
