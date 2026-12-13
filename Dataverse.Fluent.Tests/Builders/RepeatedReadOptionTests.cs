using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Repeated <c>Select</c>, <c>OrderBy</c> and <c>Expand</c> calls follow one rule in every read builder (#105): a call
/// adds to what earlier calls set, and a name given twice is sent once. A second sort on a column in the other direction,
/// and a second expand of a navigation property, throw. They used to combine in some builders and replace in others.
/// </summary>
public class RepeatedReadOptionTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private const string Contacts = "contact_customer_accounts";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(object? body = null)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddJsonResponse(_ => true, body ?? new { value = Array.Empty<object>() });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    // ────────── Select ──────────

    [Fact]
    public async Task Query_Select_CombinesCalls_AndSendsEachColumnOnce()
    {
        var (client, handler) = Create();

        await client.Query<TestAccount>().Select("name").Select(a => a.Name).Select(a => new { a.Revenue, a.Name }).GetListAsync(Ct);

        Assert.Equal("name,revenue", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public async Task Entity_SelectAll_ThenSelect_CombinesWithoutRepeats()
    {
        var (client, handler) = Create(new { accountid = Guid.Empty });

        await client.Entity<NavAccount>(Guid.NewGuid()).Select(a => a.Name).SelectAll().Select("revenue").RetrieveAsync(Ct);

        Assert.Equal("name,accountid,revenue", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public async Task Entity_SelectWithNoArguments_LeavesTheSelectionAsItWas()
    {
        var (client, handler) = Create(new { accountid = Guid.Empty });

        await client.Entity<TestAccount>(Guid.NewGuid()).Select(a => a.Name).Select().RetrieveAsync(Ct);

        Assert.Equal("name", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public async Task Expand_Select_CombinesCalls_AndSendsEachColumnOnce()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>()
            .Expand(a => a.Contacts, e => e.Select(c => c.FullName).Select("lastname", "fullname"))
            .GetListAsync(Ct);

        Assert.Equal($"{Contacts}($select=fullname,lastname)", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public async Task Delta_Select_SendsEachColumnOnce()
    {
        var (client, handler) = Create();

        await client.Delta<TestAccount>().Select("name", "revenue").Select("name").ExecuteAsync(Ct);

        Assert.Equal("name,revenue", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    // ────────── OrderBy ──────────

    [Fact]
    public async Task Query_OrderBy_CombinesCalls_AndSendsARepeatedKeyOnce()
    {
        var (client, handler) = Create();

        await client.Query<TestAccount>()
            .OrderBy("name desc,revenue")
            .OrderBy(a => a.Revenue)                       // the same as "revenue", which sorts ascending
            .OrderBy(a => a.Name, descending: true)        // the same as "name desc"
            .OrderBy(a => a.CreatedOn)
            .GetListAsync(Ct);

        Assert.Equal("name desc,revenue,createdon asc", Assert.Single(handler.Requests).QueryOption("$orderby"));
    }

    [Fact]
    public void Query_OrderBy_TheSameColumnInTheOtherDirection_Throws_AndKeepsTheEarlierKeys()
    {
        var (client, _) = Create();
        var query = client.Query<TestAccount>().OrderBy(a => a.Name);

        var ex = Assert.Throws<ArgumentException>(() => query.OrderBy("createdon,name desc"));

        Assert.Contains("already sorted by 'name' ascending", ex.Message);
    }

    [Fact]
    public async Task Query_OrderBy_AFailedCallAddsNothing()
    {
        var (client, handler) = Create();
        var query = client.Query<TestAccount>().OrderBy(a => a.Name);

        Assert.Throws<ArgumentException>(() => query.OrderBy("createdon,name desc"));
        await query.GetListAsync(Ct);

        Assert.Equal("name asc", Assert.Single(handler.Requests).QueryOption("$orderby"));
    }

    [Fact]
    public async Task Expand_OrderBy_CombinesCalls()
    {
        // The second OrderBy inside an expand used to replace the first.
        var (client, handler) = Create();

        await client.Query<NavAccount>()
            .Expand(a => a.Contacts, e => e.OrderBy(c => c.LastName).OrderBy(c => c.FullName, descending: true))
            .GetListAsync(Ct);

        Assert.Equal($"{Contacts}($orderby=lastname asc,fullname desc)", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public void Expand_OrderBy_TheSameColumnInTheOtherDirection_Throws()
    {
        var (client, _) = Create();

        Assert.Throws<ArgumentException>(() =>
            client.Query<NavAccount>().Expand(a => a.Contacts, e => e.OrderBy(c => c.LastName).OrderBy("lastname desc")));
    }

    [Fact]
    public void Fetch_AddOrder_SendsARepeatedOrderOnce_AndRejectsTheOtherDirection()
    {
        var (client, _) = Create();

        var fetchXml = client.FetchBuilder<TestAccount>().AddOrder(a => a.Name).AddOrder(a => a.Revenue).AddOrder(a => a.Name).BuildFetchXml();
        var ex = Assert.Throws<ArgumentException>(() => client.FetchBuilder<TestAccount>().AddOrder(a => a.Name).AddOrder(a => a.Name, descending: true));

        Assert.Contains("<order attribute=\"name\" /><order attribute=\"revenue\" />", fetchXml);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(fetchXml, "attribute=\"name\""));
        Assert.Contains("already ordered by 'name' ascending", ex.Message);
    }

    // ────────── Expand ──────────

    public static TheoryData<string> RepeatedExpands =>
    [
        "typed twice", "string twice", "raw then typed", "typed then raw with options", "raw list then typed",
    ];

    [Theory]
    [MemberData(nameof(RepeatedExpands))]
    public void Query_ExpandingANavigationPropertyTwice_Throws(string repeat)
    {
        var (client, _) = Create();
        var query = client.Query<NavAccount>();

        var ex = Assert.Throws<ArgumentException>(() => _ = repeat switch
        {
            "typed twice" => query.Expand(a => a.Contacts, e => e.Top(1)).Expand(a => a.Contacts, e => e.Select(c => c.FullName)),
            "string twice" => query.Expand<NavContact>(Contacts).Expand<NavContact>(Contacts),
            "raw then typed" => query.Expand(Contacts).Expand(a => a.Contacts),
            "typed then raw with options" => query.Expand(a => a.Contacts).Expand($"{Contacts}($select=fullname)"),
            _ => query.Expand($"primarycontactid($select=fullname),{Contacts}").Expand(a => a.Contacts),
        });

        Assert.Contains($"'{Contacts}' is already expanded", ex.Message);
    }

    [Fact]
    public void Entity_ExpandingANavigationPropertyTwice_Throws()
    {
        var (client, _) = Create();

        Assert.Throws<ArgumentException>(() => client.Entity<NavAccount>(Guid.NewGuid()).Expand(a => a.Contacts).Expand(Contacts));
    }

    [Fact]
    public async Task Expand_DifferentNavigationProperties_AreAllSent()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>()
            .Expand("primarycontactid($select=fullname;$filter=contains(fullname,'a,b'))")
            .Expand(a => a.Contacts, e => e.Select(c => c.FullName))
            .GetListAsync(Ct);

        Assert.Equal(
            $"primarycontactid($select=fullname;$filter=contains(fullname,'a,b')),{Contacts}($select=fullname)",
            Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [DataverseEntity("account", "accounts")]
    private sealed class NavAccount
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<NavContact>? Contacts { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class NavContact
    {
        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }

        [JsonPropertyName("lastname")]
        public string? LastName { get; set; }
    }
}
