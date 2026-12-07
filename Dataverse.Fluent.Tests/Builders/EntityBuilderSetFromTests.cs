using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests that <see cref="EntityBuilder{T}.SetFrom(T)"/> and its overloads exclude
/// [DataverseReadOnly] properties according to the operation the builder finally executes.
/// </summary>
public class EntityBuilderSetFromTests
{
    [EntitySet("testaccounts")]
    private class ReadOnlyRulesAccount
    {
        [DataverseReadOnly] // Create (the default)
        [JsonPropertyName("accountid")]
        public Guid? AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("revenue")]
        public decimal? Revenue { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [JsonPropertyName("accountnumber")]
        public string? AccountNumber { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; }
    }

    private static ReadOnlyRulesAccount Sample() => new()
    {
        AccountId = Guid.NewGuid(),
        Name = "Contoso",
        Revenue = 1000m,
        AccountNumber = "ACC-001",
        CreatedOn = DateTime.UtcNow
    };

    [EntitySet("testaccounts")]
    private class LookupAccount
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [DataverseLookup("parentaccountid", "accounts")]
        public Guid? ParentAccountId { get; set; }
    }

    private static LookupAccount LookupSample() => new()
    {
        Name = "Contoso",
        PrimaryContactId = Guid.NewGuid(),
        ParentAccountId = Guid.NewGuid()
    };

    [Fact]
    public async Task SetFromExcept_ExcludesALookup()
    {
        // A lookup is written as "primarycontactid@odata.bind", not under the "_primarycontactid_value" name it is
        // read by, so excluding it by that name left it in the payload.
        var sent = await SentPropertiesAsync<LookupAccount>(b => b.WithId(Guid.NewGuid())
            .SetFromExcept(LookupSample(), x => x.PrimaryContactId!).UpdateAsync());

        Assert.Equal(["name", "parentaccountid@odata.bind"], sent);
    }

    [Theory]
    [InlineData("primarycontactid")]
    [InlineData("_primarycontactid_value")]
    [InlineData("primarycontactid@odata.bind")]
    public async Task SetFrom_ExcludingALookupByName_ExcludesItsBind(string excluded)
    {
        var sent = await SentPropertiesAsync<LookupAccount>(b => b.SetFrom(LookupSample(), excluded).CreateAsync());

        Assert.Equal(["name", "parentaccountid@odata.bind"], sent);
    }

    // ────────── A property's own converter ──────────

    // Writes a DateTime as a date, the way a date-only (Edm.Date) column accepts it.
    private sealed class DateOnlyText : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetDateTime();

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
            => writer.WriteStringValue(value!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [EntitySet("testaccounts")]
    private class ConverterAccount
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonConverter(typeof(DateOnlyText))]
        [JsonPropertyName("closedon")]
        public DateTime? ClosedOn { get; set; }
    }

    private sealed class NoTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public void Set_WithAnExpression_UsesThePropertysConverter_AsSetFromDoes()
    {
        // Until 1.1.1 Set(x => x.ClosedOn, d) ignored the property's [JsonConverter] and sent a date-time, which
        // Dataverse rejects for a date-only column (HTTP 400, "Cannot convert the literal ... to the expected type 'Edm.Date'").
        var client = new DataverseClient(new NoTransport());
        var date = new DateTime(2026, 3, 15, 23, 30, 0, DateTimeKind.Utc);

        var set = client.Entity<ConverterAccount>().Set(x => x.ClosedOn, date).ToCreateRequest().Payload!;
        var setFrom = client.Entity<ConverterAccount>().SetFrom(new ConverterAccount { ClosedOn = date }).ToCreateRequest().Payload!;
        var cleared = client.Entity<ConverterAccount>(Guid.NewGuid()).Set(x => x.ClosedOn, null).ToUpdateRequest().Payload!;

        Assert.Equal("2026-03-15", (string?)set["closedon"]);
        Assert.Equal("2026-03-15", (string?)setFrom["closedon"]);
        Assert.True(cleared.ContainsKey("closedon"));
        Assert.Null(cleared["closedon"]);
    }

    [EntitySet("testaccounts")]
    private class PlainDateAccount
    {
        [JsonPropertyName("closedon")]
        public DateTime? ClosedOn { get; set; }
    }

    [Fact]
    public void Set_WithAnExpression_UsesTheConverterOfItsOwnRecordType()
    {
        // A property's converter is looked up once per record type and property name (#327): a property of the same
        // name on another type is written its own way, and a second Set finds the converter again.
        var client = new DataverseClient(new NoTransport());
        var date = new DateTime(2026, 3, 15, 23, 30, 0, DateTimeKind.Utc);

        var converted = client.Entity<ConverterAccount>().Set(x => x.ClosedOn, date).ToCreateRequest().Payload!;
        var plain = client.Entity<PlainDateAccount>().Set(x => x.ClosedOn, date).ToCreateRequest().Payload!;
        var convertedAgain = client.Entity<ConverterAccount>().Set(x => x.ClosedOn, date).ToCreateRequest().Payload!;

        Assert.Equal("\"2026-03-15\"", converted["closedon"]!.ToJsonString());
        Assert.Equal("\"2026-03-15T23:30:00Z\"", plain["closedon"]!.ToJsonString());
        Assert.Equal("\"2026-03-15\"", convertedAgain["closedon"]!.ToJsonString());
    }

    // Runs the operation and returns the names of the properties in the request body.
    private static Task<string[]> SentPropertiesAsync(Func<EntityBuilder<ReadOnlyRulesAccount>, Task> execute)
        => SentPropertiesAsync<ReadOnlyRulesAccount>(execute);

    private static async Task<string[]> SentPropertiesAsync<T>(Func<EntityBuilder<T>, Task> execute)
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));

        var body = string.Empty;
        handler.AddResponse(
            req => { body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult(); return true; },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await execute(client.Entity<T>());

        using var json = JsonDocument.Parse(body);
        return json.RootElement.EnumerateObject().Select(p => p.Name).Order().ToArray();
    }

    [Fact]
    public async Task SetFrom_OnCreate_ExcludesCreateReadOnlyProperties()
    {
        var sent = await SentPropertiesAsync(b => b.SetFrom(Sample()).CreateAsync());

        Assert.Equal(["accountnumber", "name", "revenue"], sent);
    }

    // Operations that can update a record leave out properties marked for either operation: a
    // create-only marker (e.g. on statecode) must not send a default value over an existing record.

    [Fact]
    public async Task SetFrom_OnUpdate_ExcludesPropertiesReadOnlyForEitherOperation()
    {
        var sent = await SentPropertiesAsync(b => b.WithId(Guid.NewGuid()).SetFrom(Sample()).UpdateAsync());

        Assert.Equal(["name", "revenue"], sent);
    }

    [Fact]
    public async Task SetFrom_OnUpsertThatCanUpdate_ExcludesPropertiesReadOnlyForEitherOperation()
    {
        var sent = await SentPropertiesAsync(b => b.WithId(Guid.NewGuid()).SetFrom(Sample()).UpsertAsync());

        Assert.Equal(["name", "revenue"], sent);
    }

    [Fact]
    public async Task SetFrom_OnUpsertPreventUpdate_AppliesCreateRules()
    {
        var sent = await SentPropertiesAsync(b => b.WithId(Guid.NewGuid()).SetFrom(Sample())
            .UpsertAsync(UpsertConflictResolution.PreventUpdate));

        Assert.Equal(["accountnumber", "name", "revenue"], sent);
    }

    [Fact]
    public async Task SetFrom_WithExcludeReadOnlyFalse_SendsEveryProperty()
    {
        var sent = await SentPropertiesAsync(b => b.SetFrom(Sample(), excludeReadOnly: false).CreateAsync());

        Assert.Equal(["accountid", "accountnumber", "createdon", "name", "revenue"], sent);
    }

    [Fact]
    public async Task Set_AfterSetFrom_SendsTheExplicitValue_EvenForAReadOnlyProperty()
    {
        var sent = await SentPropertiesAsync(b => b.SetFrom(Sample()).Set(x => x.CreatedOn, DateTime.UtcNow).CreateAsync());

        Assert.Equal(["accountnumber", "createdon", "name", "revenue"], sent);
    }

    // ────────── An explicit value wins whatever the order (#142) ──────────

    private static async Task<JsonElement> SentBodyAsync<T>(Func<EntityBuilder<T>, Task> execute)
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));
        var body = string.Empty;
        handler.AddResponse(
            req => { body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult(); return true; },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await execute(client.Entity<T>());

        return JsonDocument.Parse(body).RootElement.Clone();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Set_BeforeSetFrom_SendsTheExplicitValue_ForAReadOnlyProperty(bool entityHoldsAValue)
    {
        // The explicit value was lost when the entity held one: SetFrom copied it over and marked it read-only.
        var entity = Sample();
        if (!entityHoldsAValue)
            entity.CreatedOn = null;

        var body = await SentBodyAsync<ReadOnlyRulesAccount>(b => b.WithId(Guid.NewGuid())
            .Set("createdon", "2020-01-01T00:00:00Z").SetFrom(entity).UpdateAsync());

        Assert.Equal("2020-01-01T00:00:00Z", body.GetProperty("createdon").GetString());
        Assert.Equal("Contoso", body.GetProperty("name").GetString());
        Assert.False(body.TryGetProperty("accountnumber", out _)); // still filtered: only the explicit name is kept
    }

    [Fact]
    public async Task Set_BeforeSetFrom_KeepsTheExplicitValue_OfAColumn()
    {
        var body = await SentBodyAsync<ReadOnlyRulesAccount>(b => b
            .Set(x => x.Name, "Explicit").SetFrom(Sample()).CreateAsync());

        Assert.Equal("Explicit", body.GetProperty("name").GetString());
        Assert.Equal(1000m, body.GetProperty("revenue").GetDecimal());
    }

    [Fact]
    public async Task Set_ToNull_BeforeSetFrom_StillClearsTheColumn()
    {
        var body = await SentBodyAsync<ReadOnlyRulesAccount>(b => b.WithId(Guid.NewGuid())
            .Set(x => x.Revenue, null).SetFrom(Sample()).UpdateAsync());

        Assert.Equal(JsonValueKind.Null, body.GetProperty("revenue").ValueKind);
    }

    [Fact]
    public async Task SetLookup_BeforeSetFrom_KeepsTheExplicitBinding()
    {
        var contact = Guid.NewGuid();

        var body = await SentBodyAsync<LookupAccount>(b => b
            .SetLookup("primarycontactid", "contacts", contact).SetFrom(LookupSample()).CreateAsync());

        Assert.Equal($"/contacts({contact})", body.GetProperty("primarycontactid@odata.bind").GetString());
        Assert.True(body.TryGetProperty("parentaccountid@odata.bind", out _));
    }

    [Fact]
    public async Task SetFrom_BeforeSetFrom_TheLaterCopyWins()
    {
        // Copies are not explicit: between two SetFrom calls the last still wins.
        var second = Sample();
        second.Name = "Second";

        var body = await SentBodyAsync<ReadOnlyRulesAccount>(b => b.SetFrom(Sample()).SetFrom(second).CreateAsync());

        Assert.Equal("Second", body.GetProperty("name").GetString());
    }

    [Fact]
    public async Task SetFrom_WithReadOnlyFilteringOff_DoesNotCopyOverAnExplicitValue()
    {
        var body = await SentBodyAsync<ReadOnlyRulesAccount>(b => b
            .Set(x => x.AccountNumber, "EXPLICIT").SetFrom(Sample(), excludeReadOnly: false).CreateAsync());

        Assert.Equal("EXPLICIT", body.GetProperty("accountnumber").GetString());
    }

    [Fact]
    public async Task SetFrom_BeforeSet_StillSendsTheExplicitValue()
    {
        var body = await SentBodyAsync<ReadOnlyRulesAccount>(b => b
            .SetFrom(Sample()).Set(x => x.Name, "Explicit").CreateAsync());

        Assert.Equal("Explicit", body.GetProperty("name").GetString());
    }

    [Fact]
    public async Task SetFrom_WithExcludedNames_AlsoExcludesReadOnlyProperties()
    {
        var sent = await SentPropertiesAsync(b => b.SetFrom(Sample(), "revenue").CreateAsync());

        Assert.Equal(["accountnumber", "name"], sent);
    }

    [Fact]
    public async Task SetFromExcept_AlsoExcludesReadOnlyProperties()
    {
        var sent = await SentPropertiesAsync(b => b.WithId(Guid.NewGuid()).SetFromExcept(Sample(), x => x.Revenue!).UpdateAsync());

        Assert.Equal(["name"], sent);
    }

    // SetFrom moves the values of the serialized record into the payload (#334): they are the values the record
    // serializes to, in its order, and the record can be copied from again.

    private static DataverseClient Client()
        => new("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(new TestHttpMessageHandler()));

    [Fact]
    public void SetFrom_WritesWhatTheRecordSerializesTo_InItsOrder()
    {
        var record = Sample();
        var expected = JsonSerializer.SerializeToNode(record, JsonDefaults.EntityPayload)!.ToJsonString();

        var payload = Client().Entity<ReadOnlyRulesAccount>().SetFrom(record, excludeReadOnly: false).ToCreateRequest().Payload!;

        Assert.Equal(expected, payload.ToJsonString());
    }

    [Fact]
    public void SetFrom_OfOneRecordTwice_WritesTheSamePayloadEachTime()
    {
        var client = Client();
        var record = Sample();

        var first = client.Entity<ReadOnlyRulesAccount>().SetFrom(record).ToCreateRequest().Payload!;
        var onOneBuilder = client.Entity<ReadOnlyRulesAccount>().SetFrom(record).SetFrom(record).ToCreateRequest().Payload!;

        // Changing one request does not reach the other, or the record.
        first["name"] = "changed";
        var second = client.Entity<ReadOnlyRulesAccount>().SetFrom(record).ToCreateRequest().Payload!;

        Assert.Equal("Contoso", (string?)second["name"]);
        Assert.Equal(second.ToJsonString(), onOneBuilder.ToJsonString());
        Assert.Equal("Contoso", record.Name);
    }

    [Fact]
    public void SetFrom_WithSetBeforeAndAfter_AndAnExclusion_WritesEachValueOnce()
    {
        var payload = Client().Entity<ReadOnlyRulesAccount>()
            .Set("revenue", 5m)
            .SetFromExcept(Sample(), x => x.AccountNumber!)
            .Set("name", "Explicit")
            .ToCreateRequest().Payload!;

        Assert.Equal("""{"revenue":5,"name":"Explicit"}""", payload.ToJsonString());
    }
}
