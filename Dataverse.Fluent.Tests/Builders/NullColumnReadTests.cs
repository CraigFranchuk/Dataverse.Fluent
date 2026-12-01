using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Dataverse sends <c>null</c> for an empty column. A record's non-nullable value-type property cannot hold it, so the
/// read fails with an error that names the property and the column (issue #21); a nullable property reads it as null.
/// </summary>
public class NullColumnReadTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public enum Industry
    {
        Accounting = 1
    }

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        public Guid AccountId { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid PrimaryContactId { get; set; }

        [JsonPropertyName("numberofemployees")]
        public int Employees { get; set; }

        public bool DoNotEmail { get; set; }

        public Industry IndustryCode { get; set; }

        public DateTime CreatedOn { get; set; }

        public decimal Revenue { get; set; }

        public string? Name { get; set; }
    }

    // The same columns, modelled to allow an empty value.
    [DataverseEntity("account", "accounts")]
    public class OptionalAccount
    {
        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [JsonPropertyName("numberofemployees")]
        public int? Employees { get; set; }

        public bool? DoNotEmail { get; set; }

        public Industry? IndustryCode { get; set; }

        public DateTime? CreatedOn { get; set; }

        public decimal? Revenue { get; set; }
    }

    // Reads null as -1: a property's own converter that handles null keeps doing so.
    private sealed class MinusOneForNull : JsonConverter<int>
    {
        public override bool HandleNull => true;

        public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.Null ? -1 : reader.GetInt32();

        public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options) => writer.WriteNumberValue(value);
    }

    [EntitySet("contacts")]
    public class ContactWithConverter
    {
        [JsonConverter(typeof(MinusOneForNull))]
        public int Score { get; set; }
    }

    // Number handling is applied by System.Text.Json around its own converters only, so these properties are not wrapped.
    [EntitySet("contacts")]
    public class ContactWithNumberHandling
    {
        [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
        public int Score { get; set; }
    }

    [EntitySet("contacts")]
    [JsonNumberHandling(JsonNumberHandling.AllowReadingFromString | JsonNumberHandling.WriteAsString)]
    public class ContactWithTypeNumberHandling
    {
        public int Score { get; set; }
    }

    // Not mapped to a table: an action or function response.
    public class ActionResponse
    {
        public int Count { get; set; }
    }

    private const string AllNull = """
        {"_primarycontactid_value":null,"numberofemployees":null,"donotemail":null,"industrycode":null,"createdon":null,
         "revenue":null}
        """;

    private const string AllSet = """
        {"accountid":"11111111-1111-1111-1111-111111111111","_primarycontactid_value":"22222222-2222-2222-2222-222222222222",
         "numberofemployees":12,"donotemail":true,"industrycode":1,"createdon":"2026-11-20T10:00:00Z","revenue":1.10,"name":"n"}
        """;

    private static T? Read<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonDefaults.CaseInsensitive);

    [Theory]
    [InlineData("_primarycontactid_value", nameof(Account.PrimaryContactId), "Guid")]
    [InlineData("numberofemployees", nameof(Account.Employees), "int")]
    [InlineData("donotemail", nameof(Account.DoNotEmail), "bool")]
    [InlineData("industrycode", nameof(Account.IndustryCode), "Industry")]
    [InlineData("createdon", nameof(Account.CreatedOn), "DateTime")]
    [InlineData("revenue", nameof(Account.Revenue), "decimal")]
    public void ANullColumn_InANonNullableProperty_FailsNamingThePropertyAndColumn(string column, string property, string type)
    {
        var ex = Assert.Throws<JsonException>(() => Read<Account>($$"""{"{{column}}":null}"""));

        Assert.StartsWith(
            $"Account.{property} is {type}, but Dataverse returned null for '{column}', which it does for an empty column. " +
            $"Make the property {type}? to read an empty value.",
            ex.Message);
    }

    [Fact]
    public async Task APage_WithAnEmptyColumnInOneRow_FailsNamingTheProperty()
    {
        var client = new DataverseClient(new FakeTransport($$"""{"value":[{{AllSet}},{{AllNull}}]}"""));

        var ex = await Assert.ThrowsAsync<JsonException>(() => client.Query<Account>().GetListAsync(TestContext.Current.CancellationToken));

        Assert.StartsWith("Account.PrimaryContactId is Guid, but Dataverse returned null", ex.Message);
    }

    [Fact]
    public void NullColumns_InNullableProperties_ReadAsNull()
    {
        var account = Read<OptionalAccount>(AllNull)!;

        Assert.Null(account.PrimaryContactId);
        Assert.Null(account.Employees);
        Assert.Null(account.DoNotEmail);
        Assert.Null(account.IndustryCode);
        Assert.Null(account.CreatedOn);
        Assert.Null(account.Revenue);
    }

    [Fact]
    public void Values_AreStillReadByTheTypesConverter()
    {
        var account = Read<Account>(AllSet)!;

        Assert.Equal(Id, account.AccountId);
        Assert.Equal(Guid.Parse("22222222-2222-2222-2222-222222222222"), account.PrimaryContactId);
        Assert.Equal(12, account.Employees);
        Assert.True(account.DoNotEmail);
        Assert.Equal(Industry.Accounting, account.IndustryCode);
        Assert.Equal(new DateTime(2026, 11, 20, 10, 0, 0, DateTimeKind.Utc), account.CreatedOn.ToUniversalTime());
        Assert.Equal(1.10m, account.Revenue);
    }

    [Fact]
    public void AnInvalidValue_StillFailsAsBefore()
        => Assert.Throws<JsonException>(() => Read<Account>("""{"numberofemployees":"many"}"""));

    [Fact]
    public void APropertysOwnConverter_ThatHandlesNull_IsKept()
        => Assert.Equal(-1, Read<ContactWithConverter>("""{"score":null}""")!.Score);

    [Fact]
    public void NumberHandling_OnThePropertyOrItsType_IsKept()
    {
        Assert.Equal(12, Read<ContactWithNumberHandling>("""{"score":"12"}""")!.Score);
        Assert.Equal(12, Read<ContactWithTypeNumberHandling>("""{"score":"12"}""")!.Score);
        Assert.Equal("{\"score\":\"7\"}", JsonSerializer.Serialize(new ContactWithNumberHandling { Score = 7 }, JsonDefaults.Response));
        Assert.Equal("{\"score\":\"7\"}", JsonSerializer.Serialize(new ContactWithTypeNumberHandling { Score = 7 }, JsonDefaults.Response));
    }

    [Fact]
    public void ATypeNotMappedToATable_KeepsSystemTextJsonsError()
    {
        var ex = Assert.Throws<JsonException>(() => Read<ActionResponse>("""{"Count":null}"""));

        Assert.DoesNotContain("Dataverse returned null", ex.Message);
    }

    [Fact]
    public void TheResponseWriter_WritesValuesUnchanged()
    {
        var account = Read<Account>(AllSet)!;

        var written = JsonSerializer.SerializeToNode(account, JsonDefaults.Response)!.AsObject();

        Assert.Equal(12, (int)written["numberofemployees"]!);
        Assert.Equal(1, (int)written["industrycode"]!);
        Assert.Equal(account.Revenue, Read<Account>(written.ToJsonString())!.Revenue);
    }

    private sealed class FakeTransport(string response) : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
            => Task.FromResult(DataverseResponse.FromJson(JsonNode.Parse(response)));
    }
}
