using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A property that holds a class, or a collection of one, holds related records, so its type must be mapped to a table;
/// otherwise it would be selected and written as a column, sending the related record as a nested object (issue #23).
/// </summary>
public class PropertyShapeTests
{
    // A class that is not mapped to a table.
    public class Address
    {
        public string? City { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    public class Contact
    {
        public string? LastName { get; set; }
    }

    // Mapped by the resolver registered below, not by an attribute.
    public class ResolvedContact
    {
        public string? LastName { get; set; }
    }

    private sealed class ResolvedContactResolver : IDataverseNameResolver
    {
        public string? ResolvePropertyName(MemberInfo member) => null;

        public string? ResolveEntitySetName(Type type) => type == typeof(ResolvedContact) ? "contacts" : null;
    }

    [DataverseEntity("account", "accounts")]
    public class AccountWithUnmappedRecord
    {
        public string? Name { get; set; }

        [JsonPropertyName("primarycontactid")]
        public Address? PrimaryContact { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class AccountWithUnmappedRecords
    {
        [JsonPropertyName("contact_customer_accounts")]
        public List<Address>? Contacts { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class AccountWithDictionary
    {
        public Dictionary<string, object>? Values { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class AccountWithReadOnlyDictionary
    {
        public IReadOnlyDictionary<string, int>? Values { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class AccountWithAcceptedShapes
    {
        public string? Name { get; set; }

        public byte[]? EntityImage { get; set; }

        public List<int>? Codes { get; set; }

        public Guid[]? Ids { get; set; }

        public object? Anything { get; set; }

        public JsonElement? Raw { get; set; }

        public JsonNode? Node { get; set; }

        public JsonObject? Object { get; set; }

        public JsonArray? Array { get; set; }

        public JsonDocument? Document { get; set; }

        [JsonIgnore]
        public Address? Helper { get; set; }

        [JsonIgnore]
        public Dictionary<string, object>? Cache { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonPropertyName("primarycontactid")]
        public Contact? PrimaryContact { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<Contact>? Contacts { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class AccountWithResolvedRecord
    {
        [JsonPropertyName("primarycontactid")]
        public ResolvedContact? PrimaryContact { get; set; }
    }

    private static DataverseMemberKind Kind<T>(string property)
        => DataverseTypeMapping.Mappings.For<T>().Members.Single(m => m.Property.Name == property).Kind;

    [Fact]
    public void ARecordOfAnUnmappedType_IsRejected_NamingThePropertyAndTheType()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For<AccountWithUnmappedRecord>());

        Assert.StartsWith("AccountWithUnmappedRecord.PrimaryContact holds Address, which is not mapped to a table.", ex.Message);
        Assert.Contains("Map Address, or mark the property [JsonIgnore].", ex.Message);
    }

    [Fact]
    public void ACollectionOfAnUnmappedType_IsRejected()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For<AccountWithUnmappedRecords>());

        Assert.StartsWith("AccountWithUnmappedRecords.Contacts holds Address, which is not mapped to a table.", ex.Message);
    }

    [Theory]
    [InlineData(typeof(AccountWithDictionary), "AccountWithDictionary.Values is Dictionary<string, object>")]
    [InlineData(typeof(AccountWithReadOnlyDictionary), "AccountWithReadOnlyDictionary.Values is IReadOnlyDictionary<string, int>")]
    public void ADictionary_IsRejected(Type model, string start)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For(model));

        Assert.StartsWith(start + ", which no Dataverse column maps to.", ex.Message);
    }

    [Fact]
    public async Task TheClient_RejectsTheModel_BeforeSendingANestedRecord()
    {
        var transport = new RecordingTransport();
        var client = new DataverseClient(transport);
        var account = new AccountWithUnmappedRecord { Name = "a", PrimaryContact = new Address { City = "c" } };

        Assert.Throws<InvalidOperationException>(() => client.Entity<AccountWithUnmappedRecord>().SetFrom(account));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Entity<AccountWithUnmappedRecord>(Guid.NewGuid()).SelectAll().RetrieveAsync(TestContext.Current.CancellationToken));

        Assert.Empty(transport.Requests);
    }

    [Theory]
    [InlineData(nameof(AccountWithAcceptedShapes.Name), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.EntityImage), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Codes), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Ids), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Anything), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Raw), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Node), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Object), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Array), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Document), DataverseMemberKind.Column)]
    [InlineData(nameof(AccountWithAcceptedShapes.Helper), DataverseMemberKind.Ignored)]
    [InlineData(nameof(AccountWithAcceptedShapes.Cache), DataverseMemberKind.Ignored)]
    [InlineData(nameof(AccountWithAcceptedShapes.PrimaryContact), DataverseMemberKind.Navigation)]
    [InlineData(nameof(AccountWithAcceptedShapes.Contacts), DataverseMemberKind.Navigation)]
    public void AcceptedShapes_AreMapped(string property, DataverseMemberKind kind)
        => Assert.Equal(kind, Kind<AccountWithAcceptedShapes>(property));

    [Fact]
    public void ExtensionData_IsNotRejected_ButIgnored()
        => Assert.Equal(DataverseMemberKind.Ignored, Kind<AccountWithAcceptedShapes>(nameof(AccountWithAcceptedShapes.Extra)));

    [Fact]
    public void ARecordTypeMappedByAResolver_IsANavigationProperty()
    {
        // The resolver answers for ResolvedContact alone, so registering it cannot affect other tests.
        DataverseTypeMapping.RegisterResolver(new ResolvedContactResolver());

        Assert.Equal(DataverseMemberKind.Navigation, Kind<AccountWithResolvedRecord>(nameof(AccountWithResolvedRecord.PrimaryContact)));
    }

    [Fact]
    public void ARawJsonColumn_IsWrittenAsItWasRead()
    {
        var account = new AccountWithAcceptedShapes { Raw = JsonDocument.Parse("\"text\"").RootElement };

        var payload = new DataverseClient(new RecordingTransport()).Entity<AccountWithAcceptedShapes>().SetFrom(account).ToCreateRequest().Payload!;

        Assert.Equal("{\"raw\":\"text\"}", payload.ToJsonString());
    }

    private sealed class RecordingTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(new JsonObject()));
        }
    }
}
