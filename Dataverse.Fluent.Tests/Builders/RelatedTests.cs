using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// <c>Entity&lt;T&gt;().Related(...)</c> (#380): a query over a collection of one record, addressed by its ID or alternate
/// key, whose path the library writes: <c>accounts(id)/contact_customer_accounts</c>.
/// </summary>
public class RelatedTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid Id = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DataverseEntity("account", "accounts")]
    private sealed class RelAccount
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("accountnumber")]
        public string? AccountNumber { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<RelContact>? Contacts { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class RelContact
    {
        [JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }
    }

    private static DataverseClient Client(StubHandler primary)
        => new(new DataverseClientOptions { BaseUrl = BaseUrl, TokenProvider = () => Task.FromResult("t") },
            httpClient: null, primaryHandler: primary, logger: null);

    private static StubHandler Rows(int count = 1)
        => new((_, _) => StubHandler.Json("{\"value\":[" +
            string.Join(",", Enumerable.Range(1, count).Select(i => $"{{\"contactid\":\"{Guid.NewGuid()}\",\"fullname\":\"Contact {i}\"}}")) + "]}"));

    private static string Url(HttpRequestMessage request) => Uri.UnescapeDataString(request.RequestUri!.ToString());

    // ────────── The path ──────────

    [Fact]
    public async Task ByIdAndTheModelsNavigation_QueriesThePathOfTheCollection()
    {
        var primary = Rows(2);
        using var client = Client(primary);

        var contacts = await client.Entity<RelAccount>(Id).Related(a => a.Contacts).GetListAsync(Ct);

        Assert.Equal(2, contacts.Count);
        Assert.Equal("Contact 1", contacts[0].FullName);
        var request = Assert.Single(primary.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"{BaseUrl}/accounts({Id})/contact_customer_accounts", request.RequestUri!.ToString());
    }

    [Fact]
    public async Task ByName_QueriesThePathOfTheCollection()
    {
        var primary = Rows();
        using var client = Client(primary);

        await client.Entity<RelAccount>().WithId(Id).Related<RelContact>("contact_customer_accounts").GetListAsync(Ct);

        Assert.Equal($"{BaseUrl}/accounts({Id})/contact_customer_accounts", Assert.Single(primary.Requests).RequestUri!.ToString());
    }

    [Fact]
    public async Task ByAlternateKey_UsesTheFormattingOfARetrieve()
    {
        var primary = Rows();
        using var client = Client(primary);

        await client.Entity<RelAccount>().UsingAlternateKey(a => a.AccountNumber, "ACC-001").Related(a => a.Contacts).GetListAsync(Ct);
        await client.Entity<RelAccount>().UsingAlternateKey(a => a.AccountNumber, "ACC-001").RetrieveAsync(Ct);

        var related = Url(primary.Requests[0]);
        var retrieve = Url(primary.Requests[1]);
        Assert.Equal($"{BaseUrl}/accounts(accountnumber='ACC-001')/contact_customer_accounts", related);
        Assert.Equal($"{BaseUrl}/accounts(accountnumber='ACC-001')", retrieve);
    }

    [Theory]
    [InlineData("O'Brien")]
    [InlineData("100% sure")]
    public async Task ByAlternateKey_WithACharacterThatNeedsEscaping_FormatsTheKeyAsARetrieveDoes(string key)
    {
        var primary = Rows();
        using var client = Client(primary);

        await client.Entity<RelAccount>().UsingAlternateKey(a => a.AccountNumber, key).Related(a => a.Contacts).GetListAsync(Ct);
        await client.Entity<RelAccount>().UsingAlternateKey(a => a.AccountNumber, key).RetrieveAsync(Ct);

        // The record's own path is the same text in both: the key is quoted and escaped once, by the same formatter.
        var related = primary.Requests[0].RequestUri!.AbsoluteUri;
        var retrieve = primary.Requests[1].RequestUri!.AbsoluteUri;
        Assert.Equal(retrieve + "/contact_customer_accounts", related);
        if (key.Contains('\''))
            Assert.Contains("O''Brien", Url(primary.Requests[0]));
    }

    [Fact]
    public async Task ByACompositeAlternateKey_NamesEveryColumn()
    {
        var primary = Rows();
        using var client = Client(primary);

        await client.Entity<RelAccount>()
            .UsingAlternateKey("accountnumber", "A-1").UsingAlternateKey("name", "Contoso")
            .Related<RelContact>("contact_customer_accounts").GetListAsync(Ct);

        var url = Url(Assert.Single(primary.Requests));
        Assert.Contains("accounts(", url);
        Assert.Contains("accountnumber='A-1'", url);
        Assert.Contains("name='Contoso'", url);
        Assert.EndsWith(")/contact_customer_accounts", url);
    }

    // ────────── The query it returns ──────────

    [Fact]
    public async Task TheQueryTakesSelectWhereOrderByAndTop()
    {
        var primary = Rows();
        using var client = Client(primary);

        await client.Entity<RelAccount>(Id).Related(a => a.Contacts)
            .Select(c => new { c.ContactId, c.FullName })
            .Where(c => c.FullName != null)
            .OrderBy(c => c.FullName, descending: true)
            .Top(5)
            .GetListAsync(Ct);

        var url = Url(Assert.Single(primary.Requests));
        Assert.StartsWith($"{BaseUrl}/accounts({Id})/contact_customer_accounts?", url);
        Assert.Contains("$select=contactid,fullname", url);
        Assert.Contains("$filter=", url);
        Assert.Contains("$orderby=fullname desc", url);
        Assert.Contains("$top=5", url);
    }

    [Fact]
    public async Task TheQueryCounts_WithAndWithoutAFilter()
    {
        var calls = new List<string>();
        var primary = new StubHandler((request, _) =>
        {
            calls.Add(Uri.UnescapeDataString(request.RequestUri!.ToString()));
            return request.RequestUri!.AbsolutePath.EndsWith("/$count", StringComparison.Ordinal)
                ? new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("3", System.Text.Encoding.UTF8, "text/plain") }
                : StubHandler.Json("{\"@odata.count\":2,\"value\":[{\"contactid\":\"" + Guid.NewGuid() + "\"}]}");
        });
        using var client = Client(primary);

        var all = await client.Entity<RelAccount>(Id).Related(a => a.Contacts).CountAsync(Ct);
        var some = await client.Entity<RelAccount>(Id).Related(a => a.Contacts).Where(c => c.FullName == "x").CountAsync(Ct);

        Assert.Equal(3, all);
        Assert.Equal(2, some);
        Assert.Equal($"{BaseUrl}/accounts({Id})/contact_customer_accounts/$count", calls[0]);
        Assert.StartsWith($"{BaseUrl}/accounts({Id})/contact_customer_accounts?$filter=", calls[1]);
    }

    [Fact]
    public async Task TheQueryStreamsEveryPage()
    {
        var pages = 0;
        var primary = new StubHandler((_, n) =>
        {
            pages++;
            return n == 1
                ? StubHandler.Json("{\"@odata.nextLink\":\"" + BaseUrl + "/accounts(" + Id + ")/contact_customer_accounts?$skiptoken=p2\",\"value\":[{\"fullname\":\"a\"}]}")
                : StubHandler.Json("{\"value\":[{\"fullname\":\"b\"}]}");
        });
        using var client = Client(primary);

        var all = await client.Entity<RelAccount>(Id).Related(a => a.Contacts).GetAllAsync(ct: Ct);

        Assert.Equal(["a", "b"], all.Select(c => c.FullName));
        Assert.Equal(2, pages);
    }

    [Fact]
    public async Task TheQueryBuildsARequestForABatch()
    {
        var primary = new StubHandler((_, _) => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        using var client = Client(primary);

        var request = client.Entity<RelAccount>(Id).Related(a => a.Contacts).Top(1).ToRequest();

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"accounts({Id})/contact_customer_accounts?$top=1", request.Url);
        Assert.Empty(primary.Requests);
        await Task.CompletedTask;
    }

    // ────────── What it refuses ──────────

    [Fact]
    public void WithNoIdOrKey_Throws_AndLeavesTheBuilderUsable()
    {
        using var client = Client(Rows());
        var entity = client.Entity<RelAccount>();

        var ex = Assert.Throws<InvalidOperationException>(() => entity.Related(a => a.Contacts));
        Assert.Contains("ID or alternate key", ex.Message);

        var query = entity.WithId(Id).Related(a => a.Contacts); // the failed call did not consume it
        Assert.NotNull(query);
    }

    [Fact]
    public void ARelatedQuery_ConsumesTheBuilder()
    {
        using var client = Client(Rows());
        var entity = client.Entity<RelAccount>(Id);

        entity.Related(a => a.Contacts);

        var ex = Assert.Throws<InvalidOperationException>(() => entity.Related(a => a.Contacts));
        Assert.Contains("already been executed", ex.Message);
    }

    [Fact]
    public void AfterAReadOrWriteOption_Throws()
    {
        using var client = Client(Rows());

        var read = client.Entity<RelAccount>(Id);
        read.Select(a => new { a.Name });
        var write = client.Entity<RelAccount>(Id);
        write.Set(a => a.Name, "x");
        var prefer = client.Entity<RelAccount>(Id).WithPrefer("odata.include-annotations=*");

        Assert.Contains("do not apply", Assert.Throws<InvalidOperationException>(() => read.Related(a => a.Contacts)).Message);
        Assert.Contains("do not apply", Assert.Throws<InvalidOperationException>(() => write.Related(a => a.Contacts)).Message);
        Assert.Contains("do not apply", Assert.Throws<InvalidOperationException>(() => prefer.Related(a => a.Contacts)).Message);
    }

    [Fact]
    public void ForARecordAddressedByABatchReference_Throws()
    {
        using var client = Client(Rows());
        client.Batch().Add(client.Entity<RelAccount>().Set("name", "x").ToCreateRequest(), out var created);

        var ex = Assert.Throws<InvalidOperationException>(() => client.Entity<RelAccount>().WithReference(created).Related(a => a.Contacts));

        Assert.Contains("changeset", ex.Message);
    }

    [Fact]
    public void WithAPropertyThatIsNotANavigation_Throws()
    {
        using var client = Client(Rows());

        // A string is an IEnumerable<char>, so it compiles; the model says it is a column.
        var ex = Assert.Throws<ArgumentException>(() => client.Entity<RelAccount>(Id).Related(a => a.Name));

        Assert.Contains("not a navigation property", ex.Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("contacts/$count")]
    [InlineData("contacts(1)")]
    [InlineData("contacts?$top=1")]
    [InlineData("a b")]
    [InlineData("o'neil")]
    [InlineData("a&b")]
    [InlineData("a#b")]
    public void AName_ThatIsBlankOrCarriesAPath_Throws(string name)
    {
        using var client = Client(Rows());

        Assert.Throws<ArgumentException>(() => client.Entity<RelAccount>(Id).Related<RelContact>(name));
    }

    [Fact]
    public void ANullName_Throws()
    {
        using var client = Client(Rows());

        Assert.Throws<ArgumentNullException>(() => client.Entity<RelAccount>(Id).Related<RelContact>((string)null!));
    }

    [Fact]
    public void ABadName_DoesNotConsumeTheBuilder()
    {
        using var client = Client(Rows());
        var entity = client.Entity<RelAccount>(Id);

        Assert.Throws<ArgumentException>(() => entity.Related<RelContact>("a/b"));

        Assert.NotNull(entity.Related<RelContact>("contact_customer_accounts"));
    }
}
