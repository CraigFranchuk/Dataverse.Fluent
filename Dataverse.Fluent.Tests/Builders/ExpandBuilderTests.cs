using System.Text.Json;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// The read builder gaps of #112: <c>SelectAll()</c> on queries and delta queries, nested expands, and the split of the
/// expand builder by what Dataverse accepts. Checked on 2026-12-02: <c>$top</c> and <c>$orderby</c> are refused on a
/// single-valued expand and on any nested expand, <c>$filter</c> is accepted there, and nested expands work three levels
/// deep in a query and a retrieve.
/// </summary>
public class ExpandBuilderTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    [DataverseEntity("account", "accounts")]
    private sealed class NavAccount
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [JsonPropertyName("primarycontactid")]
        public NavContact? PrimaryContact { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<NavContact>? Contacts { get; set; }

        public string Display => Name + "!";

        [JsonIgnore]
        public string? Hidden { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class NavContact
    {
        [JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }

        [JsonPropertyName("owninguser")]
        public NavUser? Owner { get; set; }

        [JsonPropertyName("contact_customer_contacts")]
        public List<NavContact>? Children { get; set; }
    }

    [DataverseEntity("systemuser", "systemusers")]
    private sealed class NavUser
    {
        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }

        [JsonPropertyName("businessunitid")]
        public NavUnit? Unit { get; set; }
    }

    [DataverseEntity("businessunit", "businessunits")]
    private sealed class NavUnit
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(object? body = null)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddJsonResponse(_ => true, body ?? new { value = Array.Empty<object>() });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    // ────────── SelectAll ──────────

    [Fact]
    public async Task Query_SelectAll_SelectsTheMappedColumns_AndCombinesWithSelect()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>().Select("revenue").SelectAll().Select(a => a.Name).GetListAsync(Ct);

        // Navigation, computed, [JsonIgnore] and [JsonExtensionData] properties are left out; name is sent once.
        Assert.Equal("revenue,accountid,name,_primarycontactid_value", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public async Task Delta_SelectAll_SelectsTheMappedColumns()
    {
        var (client, handler) = Create(new Dictionary<string, object> { ["value"] = Array.Empty<object>(), ["@odata.deltaLink"] = BaseUrl + "/accounts?$deltatoken=1" });

        await client.Delta<NavAccount>().SelectAll().ExecuteAsync(Ct);

        Assert.Equal("accountid,name,_primarycontactid_value", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public void Delta_SelectAll_WithSince_Throws()
    {
        var (client, _) = Create();

        Assert.Throws<InvalidOperationException>(() => client.Delta<NavAccount>().Since(BaseUrl + "/accounts?$deltatoken=1").SelectAll());
    }

    [Fact]
    public async Task Expand_SelectAll_SelectsTheRelatedTypesColumns()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>().Expand(a => a.Contacts, e => e.SelectAll()).GetListAsync(Ct);

        Assert.Equal("contact_customer_accounts($select=contactid,fullname)", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public async Task NestedExpand_SelectAll_OnACollection_SelectsTheRelatedTypesColumns()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>().Expand(a => a.PrimaryContact, e => e.Expand(c => c.Children, k => k.SelectAll())).GetListAsync(Ct);

        Assert.Equal("primarycontactid($expand=contact_customer_contacts($select=contactid,fullname))", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public void TheSingleValuedOverload_ReachedWithACollection_Throws()
    {
        // A configure lambda that only compiles against List<NavContact> itself picks the single-valued overload; it would
        // otherwise select List's own members.
        var (client, _) = Create();

        var ex = Assert.Throws<ArgumentException>(() => client.Query<NavAccount>().Expand(a => a.Contacts, e => e.Select(l => l.Capacity)));

        Assert.Contains("NavAccount.Contacts holds a collection", ex.Message);
    }

    // ────────── Which options each expand offers ──────────

    [Fact]
    public void ASingleValuedOrNestedExpand_OffersNoOrderByOrTop()
    {
        // Dataverse refuses both there (0x80060888); a collection expanded from the query takes them.
        Assert.Null(typeof(ExpandBuilder<NavContact>).GetMethod("Top"));
        Assert.Null(typeof(ExpandBuilder<NavContact>).GetMethod("OrderBy"));
        Assert.NotNull(typeof(CollectionExpandBuilder<NavContact>).GetMethod("Top"));
        Assert.Contains(typeof(CollectionExpandBuilder<NavContact>).GetMethods(), m => m.Name == "OrderBy");
    }

    [Fact]
    public async Task ASingleValuedExpand_TakesSelectAndFilter()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>()
            .Expand(a => a.PrimaryContact, e => e.Select(c => c.FullName).Where(c => c.FullName != null))
            .GetListAsync(Ct);

        Assert.Equal("primarycontactid($select=fullname;$filter=fullname ne null)", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public async Task ACollectionExpand_StillTakesOrderByAndTop()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>()
            .Expand(a => a.Contacts, e => e.Select(c => c.FullName).OrderBy(c => c.FullName, descending: true).Top(5))
            .GetListAsync(Ct);

        Assert.Equal("contact_customer_accounts($select=fullname;$orderby=fullname desc;$top=5)", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    // ────────── Nested expands ──────────

    [Fact]
    public async Task Query_NestedExpands_AreWrittenInsideTheirParent()
    {
        var (client, handler) = Create();

        await client.Query<NavAccount>()
            .Expand(a => a.Contacts, e => e
                .Select(c => c.FullName)
                .Expand(c => c.Owner, o => o.Select(u => u.FullName).Expand(u => u.Unit, b => b.Select(x => x.Name)))
                .Expand(c => c.Children, k => k.Select(c => c.FullName).Where(c => c.FullName != null)))
            .Expand(a => a.PrimaryContact, e => e.Expand("owninguser($select=fullname)"))
            .GetListAsync(Ct);

        Assert.Equal(
            "contact_customer_accounts($select=fullname;$expand=owninguser($select=fullname;$expand=businessunitid($select=name))," +
            "contact_customer_contacts($select=fullname;$filter=fullname ne null))," +
            "primarycontactid($expand=owninguser($select=fullname))",
            Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public async Task Retrieve_NestedExpandByName_IsWrittenInsideItsParent()
    {
        var (client, handler) = Create(new { accountid = Guid.Empty });

        await client.Entity<NavAccount>(Guid.NewGuid())
            .Expand<NavContact>("contact_customer_accounts", e => e.Expand<NavUser>("owninguser", o => o.Select("fullname")))
            .RetrieveAsync(Ct);

        Assert.Equal("contact_customer_accounts($expand=owninguser($select=fullname))", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public async Task Retrieve_ACollectionWithANestedExpand_SendsOrderByAndTop()
    {
        // A retrieve accepts them; a query refuses them on a collection with a nested expand (0x80060888, checked 2026-12-05).
        var (client, handler) = Create(new { accountid = Guid.Empty });

        await client.Entity<NavAccount>(Guid.NewGuid())
            .Expand(a => a.Contacts, e => e.OrderBy(c => c.FullName, descending: true).Top(1).Expand(c => c.Owner))
            .RetrieveAsync(Ct);

        Assert.Equal("contact_customer_accounts($orderby=fullname desc;$top=1;$expand=owninguser)", Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public void ANestedNavigationExpandedTwice_Throws()
    {
        var (client, _) = Create();

        var ex = Assert.Throws<ArgumentException>(() => client.Query<NavAccount>()
            .Expand(a => a.Contacts, e => e.Expand(c => c.Owner).Expand("owninguser($select=fullname)")));

        Assert.Contains("'owninguser' is already expanded", ex.Message);
    }

    [Fact]
    public void ANestedExpandOfAColumn_Throws()
    {
        var (client, _) = Create();

        Assert.Throws<ArgumentException>(() => client.Query<NavAccount>().Expand(a => a.Contacts, e => e.Expand(c => c.FullName)));
    }
}
