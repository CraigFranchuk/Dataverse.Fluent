using System.Net;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests the lookup-binding setters and the Prefer-header options of <see cref="Dataverse.Fluent.Builders.EntityBuilder{T}"/>.
/// </summary>
public class EntityBuilderLookupAndPreferTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static (DataverseClient Client, TestHttpMessageHandler Handler) CreateClient(HttpStatusCode status = HttpStatusCode.NoContent)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(status) { Content = new StringContent(status == HttpStatusCode.NoContent ? "" : "{}") });
        return (new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static string? Bind(CapturedRequest request, string lookupField)
        => request.Json.GetProperty($"{lookupField}@odata.bind").GetString();

    // ────────── Lookups ──────────

    [Fact]
    public async Task SetLookup_BindsById()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestContact>().SetLookup("parentcustomerid_account", "accounts", AccountId).CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"/accounts({AccountId})", Bind(Assert.Single(handler.Requests), "parentcustomerid_account"));
    }

    [Fact]
    public async Task SetLookupByAlternateKey_Typed_UsesThePropertysLogicalName()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestContact>()
            .SetLookupByAlternateKey<TestAccount, string?>("parentcustomerid_account", "accounts", a => a.AccountNumber, "ACC-001")
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/accounts(accountnumber='ACC-001')", Bind(Assert.Single(handler.Requests), "parentcustomerid_account"));
    }

    [Fact]
    public async Task SetLookupByAlternateKeys_Composite_BindsEveryKeyPart()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestContact>()
            .SetLookupByAlternateKeys("productid", "products", new Dictionary<string, object>
            {
                ["dataareaid"] = "USMF",
                ["itemnumber"] = "A0001",
                ["revision"] = 2
            })
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/products(dataareaid='USMF',itemnumber='A0001',revision=2)", Bind(Assert.Single(handler.Requests), "productid"));
    }

    [Fact]
    public async Task SetLookupByAlternateKey_OnALookupProperty_TakesTheNamesFromTheAttribute()
    {
        var (client, handler) = CreateClient();

        await client.Entity<LookupContact>()
            .SetLookupByAlternateKey(c => c.Employer, (TestAccount a) => a.AccountNumber, "ACC-001")
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/accounts(accountnumber='ACC-001')", Bind(Assert.Single(handler.Requests), "new_EmployerId"));
    }

    [Fact]
    public async Task SetLookupByAlternateKeys_OnALookupProperty_BindsEveryKeyPart()
    {
        var (client, handler) = CreateClient();

        await client.Entity<LookupContact>()
            .SetLookupByAlternateKeys(c => c.Employer, new Dictionary<string, object> { ["dataareaid"] = "USMF", ["code"] = "E-1" })
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/accounts(dataareaid='USMF',code='E-1')", Bind(Assert.Single(handler.Requests), "new_EmployerId"));
    }

    [Fact]
    public async Task SetLookupByAlternateKey_OnAPolymorphicLookup_BindsTheTargetOfTheRelatedType()
    {
        var (client, handler) = CreateClient();

        await client.Entity<LookupContact>()
            .Set(c => c.Customer, new DataverseReference("contact", AccountId))
            .SetLookupByAlternateKey(c => c.Customer, (KeyedAccount a) => a.Number, "ACC-001")
            .CreateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("/accounts(accountnumber='ACC-001')", Bind(request, "parentcustomerid_account"));
        Assert.False(request.Json.TryGetProperty("parentcustomerid_contact@odata.bind", out _));
    }

    [Fact]
    public void SetLookupByAlternateKey_OnAPropertyThatCannotBeResolved_Throws()
    {
        var (client, _) = CreateClient();
        var entity = client.Entity<LookupContact>();
        var keys = new Dictionary<string, object> { ["k"] = 1 };

        // Not a lookup.
        var notLookup = Assert.Throws<ArgumentException>(() =>
            entity.SetLookupByAlternateKey(c => c.LastName, (TestAccount a) => a.AccountNumber, "x"));
        Assert.Contains("LookupContact.LastName is not a lookup", notLookup.Message);
        Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.LastName, keys));

        // A polymorphic lookup: the related type is not a target, or there is no related type.
        var notTarget = Assert.Throws<ArgumentException>(() =>
            entity.SetLookupByAlternateKey(c => c.Customer, (TestAccount a) => a.AccountNumber, "x"));
        Assert.Contains("account, contact", notTarget.Message);
        var noTable = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.Customer, keys));
        Assert.Contains("more than one table", noTable.Message);

        Assert.Throws<ArgumentNullException>(() =>
            entity.SetLookupByAlternateKey<Guid?, TestAccount, string?>(null!, a => a.AccountNumber, "x"));
        Assert.Throws<ArgumentNullException>(() =>
            entity.SetLookupByAlternateKey<Guid?, TestAccount, string?>(c => c.Employer, null!, "x"));
        Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.Employer, []));
    }

    [Fact]
    public async Task SetLookup_OnALookupProperty_TakesTheNavigationFromTheAttribute_AndTheSetFromTheArgument()
    {
        var (client, handler) = CreateClient();

        // The attribute names "accounts"; the record came from another table, so the caller names that one.
        await client.Entity<LookupContact>(entitySet: "new_archivedcontacts")
            .SetLookup(c => c.Employer, "new_archivedaccounts", AccountId)
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"/new_archivedaccounts({AccountId})", Bind(Assert.Single(handler.Requests), "new_EmployerId"));
    }

    [Fact]
    public async Task SetLookup_OnAPolymorphicLookup_BindsTheTargetWithThatEntitySet()
    {
        var (client, handler) = CreateClient();

        await client.Entity<LookupContact>()
            .Set(c => c.Customer, new DataverseReference("account", Guid.NewGuid()))
            .SetLookup(c => c.Customer, "contacts", AccountId)
            .CreateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"/contacts({AccountId})", Bind(request, "parentcustomerid_contact"));
        Assert.False(request.Json.TryGetProperty("parentcustomerid_account@odata.bind", out _));
    }

    [Fact]
    public void SetLookup_OnAPropertyThatCannotBeResolved_Throws()
    {
        var (client, _) = CreateClient();
        var entity = client.Entity<LookupContact>();

        var notLookup = Assert.Throws<ArgumentException>(() => entity.SetLookup(c => c.LastName, "accounts", AccountId));
        Assert.Contains("LookupContact.LastName is not a lookup", notLookup.Message);
        var notTarget = Assert.Throws<ArgumentException>(() => entity.SetLookup(c => c.Customer, "leads", AccountId));
        Assert.Contains("accounts, contacts", notTarget.Message);
        Assert.Throws<ArgumentNullException>(() => entity.SetLookup<Guid?>(null!, "accounts", AccountId));
        Assert.ThrowsAny<ArgumentException>(() => entity.SetLookup(c => c.Employer, " ", AccountId));
    }

    [Fact]
    public async Task SetLookup_ThenSetLookup_LastBindingWins()
    {
        var (client, handler) = CreateClient();
        var other = Guid.NewGuid();

        await client.Entity<TestContact>()
            .SetLookup("parentcustomerid_account", "accounts", AccountId)
            .SetLookup("parentcustomerid_account", "accounts", other)
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"/accounts({other})", Bind(Assert.Single(handler.Requests), "parentcustomerid_account"));
    }

    [Theory]
    [InlineData(null, "accounts")]
    [InlineData(" ", "accounts")]
    [InlineData("parentcustomerid_account", null)]
    [InlineData("parentcustomerid_account", "")]
    public void LookupSetters_WithBlankFieldOrEntitySet_Throw(string? lookupField, string? entitySet)
    {
        var (client, _) = CreateClient();
        var entity = client.Entity<TestContact>();

        Assert.ThrowsAny<ArgumentException>(() => entity.SetLookup(lookupField!, entitySet!, AccountId));
        Assert.ThrowsAny<ArgumentException>(() => entity.SetLookupByAlternateKey(lookupField!, entitySet!, "accountnumber", "x"));
        Assert.ThrowsAny<ArgumentException>(() => entity.SetLookupByAlternateKeys(lookupField!, entitySet!, new Dictionary<string, object> { ["k"] = 1 }));
    }

    [Fact]
    public void LookupSetters_WithMissingKeys_Throw()
    {
        var (client, _) = CreateClient();
        var entity = client.Entity<TestContact>();

        Assert.ThrowsAny<ArgumentException>(() => entity.SetLookupByAlternateKey("lookup", "accounts", " ", "x"));
        Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys("lookup", "accounts", []));
        Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys("lookup", "accounts", null!));
        Assert.Throws<ArgumentNullException>(() =>
            entity.SetLookupByAlternateKey<TestAccount, string?>("lookup", "accounts", null!, "x"));
    }

    // ────────── Prefer header ──────────

    [Theory]
    [InlineData("minimal", "return=minimal")]
    [InlineData("representation", "return=representation")]
    [InlineData("representation,minimal", "return=minimal")]        // last call wins
    [InlineData("minimal,representation", "return=representation")]
    [InlineData("representation,representation", "return=representation")] // no duplicate
    [InlineData("representation,!representation", null)]            // ReturnRepresentation(false) turns it off
    public async Task ReturnPreferences_CombineAsDocumented(string calls, string? expectedPrefer)
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK);
        var entity = client.Entity<TestAccount>().Set("name", "x");
        foreach (var call in calls.Split(','))
        {
            entity = call switch
            {
                "minimal" => entity.ReturnMinimal(),
                "representation" => entity.ReturnRepresentation(),
                "!representation" => entity.ReturnRepresentation(false),
                _ => throw new ArgumentOutOfRangeException(nameof(calls))
            };
        }

        await entity.CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(expectedPrefer, Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task ReturnMinimal_IsSentOnUpdate()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestAccount>(AccountId).Set("name", "x").ReturnMinimal().UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("return=minimal", Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task WithPrefer_AndReturnRepresentation_MergeIntoOneHeader()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK);

        await client.Entity<TestAccount>()
            .Set("name", "x")
            .WithPrefer("odata.continue-on-error")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            "odata.continue-on-error,return=representation",
            Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task WithPrefer_AndFormattedValues_MergeIntoOneHeaderOnRetrieve()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK);

        await client.Entity<TestAccount>(AccountId)
            .WithPrefer("odata.maxpagesize=10")
            .IncludeFormattedValues()
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            "odata.maxpagesize=10,odata.include-annotations=\"OData.Community.Display.V1.FormattedValue\"",
            Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task IncludeFormattedValues_False_SendsNoPreferHeader()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK);

        await client.Entity<TestAccount>(AccountId).IncludeFormattedValues().IncludeFormattedValues(false).RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(handler.Requests).Header("Prefer"));
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class LookupContact
    {
        [JsonPropertyName("lastname")]
        public string? LastName { get; set; }

        [DataverseLookup("new_employerid", "accounts", NavigationProperty = "new_EmployerId")]
        public Guid? Employer { get; set; }

        [DataverseLookup("parentcustomerid")]
        [DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
        [DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
        public DataverseReference? Customer { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    private sealed class KeyedAccount
    {
        [JsonPropertyName("accountnumber")]
        public string? Number { get; set; }
    }
}
