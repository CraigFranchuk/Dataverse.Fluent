using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests the writes that bind a lookup to a record that must exist: <c>SetLookup(x => x.Lookup, id)</c>, and the entity-set
/// and alternate-key forms, which reject an empty ID and a key without a value (#383).
/// </summary>
public class LookupByIdTests
{
    private static string EmptyIdMessage(string lookup, string clearWith) =>
        $"The ID for lookup '{lookup}' is Guid.Empty, which addresses no record. Pass the ID of the record to bind, or clear the lookup with {clearWith}.";

    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid TeamId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class NoTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static DataverseClient Client() => new(new NoTransport());

    private static string Json(DataverseRequest request) => request.Payload!.ToJsonString();

    // ────────── SetLookup(lookup, id) ──────────

    [Fact]
    public void SetLookup_WithAnId_BindsTheAttributesNavigationPropertyAndEntitySet()
    {
        var client = Client();
        var id = Guid.NewGuid();

        var create = client.Entity<LookupContact>().SetLookup(c => c.Employer, AccountId).ToCreateRequest();
        var update = client.Entity<LookupContact>(id).SetLookup(c => c.Employer, AccountId).ToUpdateRequest();
        var upsert = client.Entity<LookupContact>(id).SetLookup(c => c.Employer, AccountId).ToUpsertRequest();

        var expected = $"{{\"new_EmployerId@odata.bind\":\"/accounts({AccountId})\"}}";
        Assert.Equal(expected, Json(create));
        Assert.Equal(expected, Json(update));
        Assert.Equal(expected, Json(upsert));
    }

    [Fact]
    public void SetLookup_WithAnId_OfANonNullableGuidLookup_BindsIt()
    {
        var request = Client().Entity<LookupContact>().SetLookup(c => c.Owner, TeamId).ToCreateRequest();

        Assert.Equal($"{{\"ownerid@odata.bind\":\"/systemusers({TeamId})\"}}", Json(request));
    }

    [Fact]
    public void SetLookup_WithAnId_IsOnTheWriteBuilderToo()
    {
        var request = Client().Entity<LookupContact>().Set(c => c.LastName, "Rivera").SetLookup(c => c.Employer, AccountId).ToCreateRequest();

        Assert.Equal($"{{\"lastname\":\"Rivera\",\"new_EmployerId@odata.bind\":\"/accounts({AccountId})\"}}", Json(request));
    }

    [Fact]
    public void SetLookup_WithAnId_WritesWhatSetWritesForTheSameId()
    {
        var client = Client();

        var strict = client.Entity<LookupContact>().SetLookup(c => c.Employer, AccountId).ToCreateRequest();
        var lenient = client.Entity<LookupContact>().Set(c => c.Employer, AccountId).ToCreateRequest();

        Assert.Equal(Json(lenient), Json(strict));
    }

    [Fact]
    public void SetLookup_WithAnId_ReplacesAnEarlierValueOfTheLookup()
    {
        var request = Client().Entity<LookupContact>()
            .Set(c => c.Employer, Guid.NewGuid())
            .SetLookup(c => c.Employer, AccountId)
            .ToCreateRequest();

        Assert.Equal($"{{\"new_EmployerId@odata.bind\":\"/accounts({AccountId})\"}}", Json(request));
    }

    [Fact]
    public void Set_WithAnEmptyIdOrNull_StillClearsTheLookup()
    {
        var client = Client();

        var empty = client.Entity<LookupContact>().Set(c => c.Employer, Guid.Empty).ToCreateRequest();
        var nothing = client.Entity<LookupContact>().Set(c => c.Employer, null).ToCreateRequest();

        Assert.Equal("{\"new_EmployerId@odata.bind\":null}", Json(empty));
        Assert.Equal("{\"new_EmployerId@odata.bind\":null}", Json(nothing));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetLookup_WithAnId_IsNotReplacedBySetFrom(bool setFromFirst)
    {
        var copied = new LookupContact { LastName = "Smith", Employer = Guid.NewGuid() };
        var builder = Client().Entity<LookupContact>();

        var write = setFromFirst
            ? builder.SetFrom(copied).SetLookup(c => c.Employer, AccountId)
            : builder.SetLookup(c => c.Employer, AccountId).SetFrom(copied);

        Assert.Equal($"/accounts({AccountId})", (string?)write.ToCreateRequest().Payload!["new_EmployerId@odata.bind"]);
    }

    [Fact]
    public void SetLookup_WithAnId_AndAReference_AreTwoCallsOfOneMethod()
    {
        var client = Client();
        var batch = client.Batch().Add(client.Entity<LookupAccount>().Set(a => a.Name, "Contoso").ToCreateRequest(), out var account);

        DataverseRequest Build(BatchReference? newAccount) => newAccount.HasValue
            ? client.Entity<LookupContact>().SetLookup(c => c.Employer, newAccount.Value).ToCreateRequest()
            : client.Entity<LookupContact>().SetLookup(c => c.Employer, AccountId).ToCreateRequest();

        Assert.Equal("{\"new_EmployerId@odata.bind\":\"$1\"}", Json(Build(account)));
        Assert.Equal($"{{\"new_EmployerId@odata.bind\":\"/accounts({AccountId})\"}}", Json(Build(null)));
        Assert.NotNull(batch);
    }

    [Fact]
    public void TheNewOverloads_ResolveWithoutAmbiguity()
    {
        var client = Client();
        var batch = client.Batch().Add(client.Entity<LookupAccount>().Set(a => a.Name, "Contoso").ToCreateRequest(), out var reference);
        var write = client.Entity<LookupContact>().Set(c => c.LastName, "x");

        write.SetLookup(c => c.Employer, AccountId);
        write.SetLookup(c => c.Employer, reference);
        write.SetLookup("new_EmployeeId", reference);
        write.SetLookup("new_EmployeeId", "accounts", AccountId);
        write.SetLookup(c => c.Employer, "accounts", AccountId);

        Assert.NotNull(batch);
    }

    // ────────── Guid.Empty ──────────

    [Fact]
    public void SetLookup_WithAnEmptyId_Throws()
    {
        var entity = Client().Entity<LookupContact>();

        var ex = Assert.Throws<EmptyRecordIdException>(() => entity.SetLookup(c => c.Employer, Guid.Empty));

        Assert.Equal("relatedEntityId", ex.ParamName);
        Assert.Equal("Employer", ex.Lookup);
        Assert.Equal(EmptyIdMessage("Employer", "Set(x => x.Employer, null)") + " (Parameter 'relatedEntityId')", ex.Message);
    }

    [Fact]
    public void SetLookup_WithAnEntitySetAndAnEmptyId_Throws()
    {
        var entity = Client().Entity<LookupContact>();

        var typed = Assert.Throws<EmptyRecordIdException>(() => entity.SetLookup(c => c.Employer, "accounts", Guid.Empty));
        var polymorphic = Assert.Throws<EmptyRecordIdException>(() => entity.SetLookup(c => c.Customer, "accounts", Guid.Empty));
        var named = Assert.Throws<EmptyRecordIdException>(() => entity.SetLookup("lookup", "accounts", Guid.Empty));

        Assert.Equal("relatedEntityId", typed.ParamName);
        Assert.Equal("Employer", typed.Lookup);
        Assert.Equal(EmptyIdMessage("Employer", "Set(x => x.Employer, null)") + " (Parameter 'relatedEntityId')", typed.Message);
        Assert.Equal("Customer", polymorphic.Lookup);
        Assert.Equal(EmptyIdMessage("Customer", "Set(x => x.Customer, null)") + " (Parameter 'relatedEntityId')", polymorphic.Message);
        Assert.Equal("relatedEntityId", named.ParamName);
        Assert.Equal("lookup", named.Lookup);
        Assert.Equal(EmptyIdMessage("lookup", "Set(\"lookup@odata.bind\", null)") + " (Parameter 'relatedEntityId')", named.Message);
    }

    [Fact]
    public void ACallThatThrows_ChangesNothing_AndTheBuilderStaysUsable()
    {
        var customer = new DataverseReference("account", AccountId);
        var write = Client().Entity<LookupContact>()
            .Set(c => c.LastName, "Rivera")
            .Set(c => c.Customer, customer);
        var key = new Dictionary<string, object> { ["accountnumber"] = "" };

        // The polymorphic lookup's earlier bind is not dropped by a call that goes on to throw.
        Assert.Throws<EmptyRecordIdException>(() => write.SetLookup(c => c.Customer, "contacts", Guid.Empty));
        Assert.Throws<EmptyRecordIdException>(() => write.SetLookup(c => c.Customer, Guid.Empty));
        Assert.Throws<ArgumentException>(() => write.SetLookup(c => c.Customer, TeamId));
        Assert.Throws<ArgumentException>(() => write.SetLookupByAlternateKey(c => c.Customer, (LookupAccount a) => a.AccountNumber, null));
        Assert.Throws<ArgumentException>(() => write.SetLookupByAlternateKeys(c => c.Customer, key));
        Assert.Throws<EmptyRecordIdException>(() => write.SetLookup(c => c.Employer, Guid.Empty));

        var contact = Guid.NewGuid();
        var payload = write.SetLookup("new_EmployerId", "accounts", contact).ToCreateRequest().Payload!;
        Assert.Equal(
            $"{{\"lastname\":\"Rivera\",\"parentcustomerid_account@odata.bind\":\"/accounts({AccountId})\",\"new_EmployerId@odata.bind\":\"/accounts({contact})\"}}",
            payload.ToJsonString());
    }

    // ────────── A lookup that cannot be bound by ID ──────────

    [Fact]
    public void SetLookup_OfAPolymorphicLookup_WithAnId_Throws_AndPointsAtTheOverloadsThatName_TheTable()
    {
        var write = Client().Entity<LookupContact>().Set(c => c.Customer, new DataverseReference("contact", TeamId));

        var ex = Assert.Throws<ArgumentException>(() => write.SetLookup(c => c.Customer, AccountId));

        Assert.Equal("lookup", ex.ParamName);
        Assert.Contains("LookupContact.Customer", ex.Message);
        Assert.Contains("accounts, contacts", ex.Message);
        Assert.Contains("SetLookup(lookup, relatedEntitySet, id)", ex.Message);
        Assert.Contains("DataverseReference", ex.Message);
        Assert.Equal($"{{\"parentcustomerid_contact@odata.bind\":\"/contacts({TeamId})\"}}", Json(write.ToCreateRequest()));
    }

    [Fact]
    public void SetLookup_OfAPropertyThatIsNotALookup_Throws()
    {
        var entity = Client().Entity<LookupContact>();

        foreach (var ex in new[]
        {
            Assert.Throws<ArgumentException>(() => entity.SetLookup(c => c.LastName, AccountId)),
            Assert.Throws<ArgumentException>(() => entity.SetLookup(c => c.Accounts, AccountId)),
            Assert.Throws<ArgumentException>(() => entity.SetLookup(c => c.Scratch, AccountId))
        })
        {
            Assert.Equal("lookup", ex.ParamName);
            Assert.Contains("is not a lookup", ex.Message);
        }
    }

    [Fact]
    public void SetLookup_WithoutAnExpression_Throws()
        => Assert.Throws<ArgumentNullException>(() => Client().Entity<LookupContact>().SetLookup<Guid?>(null!, AccountId));

    // ────────── Alternate keys ──────────

    [Theory]
    [InlineData(null, "null")]
    [InlineData("", "an empty string")]
    public void SetLookupByAlternateKey_WithNoKeyValue_Throws(string? value, string what)
    {
        var entity = Client().Entity<LookupContact>();
        var expected = $"The alternate key 'accountnumber' has no value ({what}), which names no record. " +
            "Pass the value of the key; to clear the lookup, set it to null with Set.";

        var named = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKey("lookup", "accounts", "accountnumber", value!));
        var typedKey = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKey("lookup", "accounts", (LookupAccount a) => a.AccountNumber, value));
        var typedLookup = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKey(c => c.Employer, (LookupAccount a) => a.AccountNumber, value));

        Assert.Equal("alternateKeyValue", named.ParamName);
        Assert.Equal(expected + " (Parameter 'alternateKeyValue')", named.Message);
        Assert.Equal("keyValue", typedKey.ParamName);
        Assert.Equal(expected + " (Parameter 'keyValue')", typedKey.Message);
        Assert.Equal("keyValue", typedLookup.ParamName);
        Assert.Equal(expected + " (Parameter 'keyValue')", typedLookup.Message);
    }

    [Fact]
    public void SetLookupByAlternateKey_WithAnEmptyGuid_Throws()
    {
        var entity = Client().Entity<LookupContact>();
        var expected = "The alternate key 'accountid' has no value (Guid.Empty), which names no record. " +
            "Pass the value of the key; to clear the lookup, set it to null with Set.";

        var named = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKey("lookup", "accounts", "accountid", Guid.Empty));
        var typedKey = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKey("lookup", "accounts", (LookupAccount a) => a.AccountId, Guid.Empty));
        var typedLookup = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKey(c => c.Employer, (LookupAccount a) => a.AccountId, Guid.Empty));

        Assert.Equal(expected + " (Parameter 'alternateKeyValue')", named.Message);
        Assert.Equal(expected + " (Parameter 'keyValue')", typedKey.Message);
        Assert.Equal(expected + " (Parameter 'keyValue')", typedLookup.Message);
    }

    [Fact]
    public void SetLookupByAlternateKeys_WithOneKeyWithoutAValue_Throws_NamingTheKey()
    {
        var entity = Client().Entity<LookupContact>();
        var keys = new Dictionary<string, object> { ["dataareaid"] = "USMF", ["itemnumber"] = "" };
        var expected = "The alternate key 'itemnumber' has no value (an empty string), which names no record. " +
            "Pass the value of the key; to clear the lookup, set it to null with Set. (Parameter 'alternateKeys')";

        var named = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys("lookup", "accounts", keys));
        var typed = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.Employer, keys));
        keys["itemnumber"] = Guid.Empty;
        var emptyGuid = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys("lookup", "accounts", keys));
        keys["itemnumber"] = null!;
        var nothing = Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.Employer, keys));

        Assert.Equal("alternateKeys", named.ParamName);
        Assert.Equal(expected, named.Message);
        Assert.Equal(expected, typed.Message);
        Assert.Contains("(Guid.Empty)", emptyGuid.Message);
        Assert.Contains("(null)", nothing.Message);
    }

    [Fact]
    public void SetLookupByAlternateKeys_WithNoKeys_KeepsItsError()
    {
        var entity = Client().Entity<LookupContact>();

        foreach (var ex in new[]
        {
            Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys("lookup", "accounts", [])),
            Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys("lookup", "accounts", null!)),
            Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.Employer, [])),
            Assert.Throws<ArgumentException>(() => entity.SetLookupByAlternateKeys(c => c.Employer, null!))
        })
        {
            Assert.Equal("At least one alternate key must be specified. (Parameter 'alternateKeys')", ex.Message);
        }
    }

    [Fact]
    public void AKeyValueThatIsWhitespaceZeroOrFalse_StillBinds()
    {
        var client = Client();

        var whitespace = client.Entity<LookupContact>().SetLookupByAlternateKey("lookup", "accounts", "accountnumber", "  ").ToCreateRequest();
        var zero = client.Entity<LookupContact>().SetLookupByAlternateKey("lookup", "accounts", "code", 0).ToCreateRequest();
        var no = client.Entity<LookupContact>().SetLookupByAlternateKey("lookup", "accounts", (LookupAccount a) => a.IsActive, false).ToCreateRequest();
        var composite = client.Entity<LookupContact>()
            .SetLookupByAlternateKeys(c => c.Employer, new Dictionary<string, object> { ["accountnumber"] = "  ", ["code"] = 0 })
            .ToCreateRequest();

        Assert.Equal("/accounts(accountnumber='  ')", (string?)whitespace.Payload!["lookup@odata.bind"]);
        Assert.Equal("/accounts(code=0)", (string?)zero.Payload!["lookup@odata.bind"]);
        Assert.Equal("/accounts(isactive=false)", (string?)no.Payload!["lookup@odata.bind"]);
        Assert.Equal("/accounts(accountnumber='  ',code=0)", (string?)composite.Payload!["new_EmployerId@odata.bind"]);
    }

    [Fact]
    public void AKeyValue_StillBindsByAlternateKey()
    {
        var request = Client().Entity<LookupContact>()
            .SetLookupByAlternateKey(c => c.Employer, (LookupAccount a) => a.AccountNumber, "ACC-001")
            .ToCreateRequest();

        Assert.Equal("/accounts(accountnumber='ACC-001')", (string?)request.Payload!["new_EmployerId@odata.bind"]);
    }

    [DataverseEntity("account", "accounts")]
    private sealed class LookupAccount
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("accountnumber")]
        public string? AccountNumber { get; set; }

        [JsonPropertyName("isactive")]
        public bool IsActive { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class LookupContact
    {
        [JsonPropertyName("lastname")]
        public string? LastName { get; set; }

        [DataverseLookup("new_employerid", "accounts", NavigationProperty = "new_EmployerId")]
        public Guid? Employer { get; set; }

        [DataverseLookup("ownerid", "systemusers")]
        public Guid Owner { get; set; }

        [DataverseLookup("parentcustomerid")]
        [DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
        [DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
        public DataverseReference? Customer { get; set; }

        [JsonPropertyName("contact_accounts")]
        public List<LookupAccount>? Accounts { get; set; }

        [JsonIgnore]
        public string? Scratch { get; set; }
    }
}
