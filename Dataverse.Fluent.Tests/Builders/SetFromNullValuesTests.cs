using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests <c>SetFrom(entity, NullValues.Send)</c>, which writes a null column as null and a null or empty lookup as a null
/// bind, for a write whose model holds the whole record (#382).
/// </summary>
public class SetFromNullValuesTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private const string Everything =
        "{\"new_externalid\":\"E1\",\"firstname\":\"Ann\",\"middlename\":null,\"birthdate\":null,\"new_score\":null,\"creditlimit\":null," +
        "\"parentcustomerid_account@odata.bind\":null,\"ownerid@odata.bind\":null,\"new_tags\":null,\"optionalkey\":null}";

    private const string Omitted = "{\"new_externalid\":\"E1\",\"firstname\":\"Ann\"}";

    private static readonly Guid RecordId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid AccountId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private sealed class NoTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private static DataverseClient Client() => new(new NoTransport());

    private static SyncContact Contact() => new() { ExternalId = "E1", FirstName = "Ann" };

    private static string Json(DataverseRequest request) => request.Payload!.ToJsonString();

    // ────────── What is sent, by operation ──────────

    [Fact]
    public void Send_WritesNullColumnsAndLookupsAsNull_OnUpdate()
    {
        var request = Client().Entity<SyncContact>().WithId(RecordId).SetFrom(Contact(), NullValues.Send).ToUpdateRequest();

        Assert.Equal(Everything, Json(request));
    }

    [Fact]
    public void Send_WritesTheSameNulls_OnADefaultUpsert_ByAlternateKey()
    {
        var request = Client().Entity<SyncContact>()
            .UsingAlternateKey(x => x.ExternalId, "E1")
            .SetFrom(Contact(), NullValues.Send)
            .ToUpsertRequest();

        Assert.Equal(Everything, Json(request));
    }

    [Fact]
    public void Send_WritesTheSameNulls_OnACreate_AndAPreventUpdateUpsert()
    {
        var create = Client().Entity<SyncContact>().SetFrom(Contact(), NullValues.Send).ToCreateRequest();
        var preventUpdate = Client().Entity<SyncContact>().WithId(RecordId).SetFrom(Contact(), NullValues.Send)
            .ToUpsertRequest(UpsertConflictResolution.PreventUpdate);

        Assert.Equal(Everything, Json(create));
        Assert.Equal(Everything, Json(preventUpdate));
    }

    [Fact]
    public async Task Send_IsSentByUpsertAsync()
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Entity<SyncContact>()
            .UsingAlternateKey(x => x.ExternalId, "E1")
            .SetFrom(Contact(), NullValues.Send)
            .UpsertAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(Everything, Assert.Single(handler.Requests).Body);
    }

    [Fact]
    public void Send_LeavesOutWhatIsNeverWritten()
    {
        var request = Client().Entity<SyncContact>().SetFrom(Contact(), NullValues.Send).ToCreateRequest();

        foreach (var absent in new[] { "contactid", "createdon", "scratch", "quiet", "contact_accounts", "_createdby_value" })
            Assert.False(request.Payload!.ContainsKey(absent), absent);
        Assert.DoesNotContain(request.Payload!, p => p.Key.Contains("FormattedValue", StringComparison.Ordinal));
    }

    // ────────── The default is unchanged ──────────

    [Fact]
    public void Omit_AndTheOldOverloads_WriteWhatSetFromWrote()
    {
        var client = Client();
        var plain = Json(client.Entity<SyncContact>().SetFrom(Contact()).ToCreateRequest());

        Assert.Equal(Omitted, plain);
        Assert.Equal(plain, Json(client.Entity<SyncContact>().SetFrom(Contact(), NullValues.Omit).ToCreateRequest()));
        Assert.Equal(plain, Json(client.Entity<SyncContact>().SetFrom(Contact(), NullValues.Omit, "middlename").ToCreateRequest()));
        Assert.Equal(plain, Json(client.Entity<SyncContact>().SetFrom(Contact(), "middlename").ToCreateRequest()));
        Assert.Equal(plain, Json(client.Entity<SyncContact>().SetFrom(Contact(), true).ToCreateRequest()));
        Assert.Equal(plain, Json(client.Entity<SyncContact>().SetFromExcept(Contact(), NullValues.Omit, x => x.MiddleName).ToCreateRequest()));
    }

    [Fact]
    public void TheOverloads_ResolveWithoutAmbiguity()
    {
        var client = Client();
        var e = Contact();

        client.Entity<SyncContact>().SetFrom(e);
        client.Entity<SyncContact>().SetFrom(e, true);
        client.Entity<SyncContact>().SetFrom(e, "firstname");
        client.Entity<SyncContact>().SetFrom(e, NullValues.Send);
        client.Entity<SyncContact>().SetFrom(e, NullValues.Send, "firstname");
        client.Entity<SyncContact>().SetFromExcept(e, x => x.FirstName);
        client.Entity<SyncContact>().SetFromExcept(e, NullValues.Send, x => x.FirstName);
    }

    // ────────── Property kinds ──────────

    [Fact]
    public void Send_PerKindOfProperty()
    {
        var model = new KindsModel
        {
            Empty = "",
            Flag = false,
            Count = 0,
            Choice = Colour.None,
            GuidInUse = Guid.Empty,
            DefaultDate = default,
            NullableGuidAtEmpty = Guid.Empty,
            NullableDateAtDefault = default(DateTime),
            Raw = new JsonObject { ["a"] = 1 },
            Converted = new DateTime(2026, 3, 15, 0, 0, 0, DateTimeKind.Utc)
        };

        var payload = Client().Entity<KindsModel>().SetFrom(model, NullValues.Send).ToCreateRequest().Payload!;

        // Written as null.
        foreach (var column in new[] { "text", "number", "money", "pick", "when", "guid", "multi", "other" })
        {
            Assert.True(payload.ContainsKey(column), column);
            Assert.Null(payload[column]);
        }

        // Written as the value, as SetFrom writes it.
        Assert.Equal("", (string?)payload["empty"]);
        Assert.False((bool)payload["flag"]!);
        Assert.Equal(0, (int)payload["count"]!);
        Assert.Equal(0, (int)payload["choice"]!);
        Assert.Equal(1, (int)payload["raw"]!["a"]!);
        Assert.Equal("2026-03-15", (string?)payload["converted"]);

        // A default Dataverse cannot store is not a null, and stays out as it does today.
        foreach (var column in new[] { "guidinuse", "defaultdate", "guidatempty", "dateatdefault" })
            Assert.False(payload.ContainsKey(column), column);
    }

    [Fact]
    public void Send_WritesANullThroughTheConverterAsNull_AndTheNameTheValueUses()
    {
        var payload = Client().Entity<KindsModel>().SetFrom(new KindsModel(), NullValues.Send).ToCreateRequest().Payload!;

        Assert.True(payload.ContainsKey("converted"));
        Assert.Null(payload["converted"]);
        Assert.True(payload.ContainsKey("new_mapped"));
        Assert.Null(payload["new_mapped"]);
        Assert.False(payload.ContainsKey("Mapped"));
        Assert.False(payload.ContainsKey("mapped"));
    }

    [Fact]
    public void Send_AValueForAColumn_ReplacesAnEarlierNull_AndANullDoesNotReplaceAValue()
    {
        var client = Client();

        var later = client.Entity<SyncContact>()
            .SetFrom(new SyncContact { ExternalId = "E1" }, NullValues.Send)
            .SetFrom(new SyncContact { FirstName = "Bob" })
            .ToCreateRequest();
        var omitAfter = client.Entity<SyncContact>()
            .SetFrom(new SyncContact { FirstName = "Bob" }, NullValues.Send)
            .SetFrom(new SyncContact { ExternalId = "E1" })
            .ToCreateRequest();

        Assert.Equal("Bob", (string?)later.Payload!["firstname"]);
        Assert.Equal("E1", (string?)later.Payload!["new_externalid"]);
        // Omit does not undo what Send wrote for a column it leaves out.
        Assert.True(omitAfter.Payload!.ContainsKey("middlename"));
        Assert.Equal("E1", (string?)omitAfter.Payload!["new_externalid"]);
    }

    // ────────── Lookups ──────────

    [Fact]
    public void Send_ALookupThatIsSet_IsWrittenAsTheBind()
    {
        var contact = Contact();
        contact.Parent = AccountId;
        contact.Owner = RecordId;

        var payload = Client().Entity<SyncContact>().SetFrom(contact, NullValues.Send).ToCreateRequest().Payload!;

        Assert.Equal($"/accounts({AccountId})", (string?)payload["parentcustomerid_account@odata.bind"]);
        Assert.Equal($"/systemusers({RecordId})", (string?)payload["ownerid@odata.bind"]);
    }

    [Fact]
    public void Send_AnEmptyGuidLookup_ClearsIt()
    {
        var contact = Contact();
        contact.Parent = Guid.Empty;

        var payload = Client().Entity<SyncContact>().SetFrom(contact, NullValues.Send).ToCreateRequest().Payload!;

        Assert.Null(payload["parentcustomerid_account@odata.bind"]);
        Assert.Null(payload["ownerid@odata.bind"]);
    }

    [Fact]
    public void ANullBind_DoesNotTripTheBatchReferenceCheck()
    {
        var client = Client();

        client.Batch().Add(client.Entity<SyncContact>().SetFrom(Contact(), NullValues.Send).ToCreateRequest());
    }

    // ────────── Polymorphic lookups ──────────

    [Fact]
    public void Send_ANullPolymorphicLookup_IsOneNullBindOnTheFirstNavigationProperty()
    {
        var payload = Client().Entity<PolyRecord>().SetFrom(new PolyRecord { Name = "x" }, NullValues.Send).ToCreateRequest().Payload!;

        Assert.Equal("{\"name\":\"x\",\"parentcustomerid_account@odata.bind\":null,\"ownerid@odata.bind\":null}", payload.ToJsonString());
    }

    [Fact]
    public void Send_APolymorphicLookupWithAnEmptyId_IsOneNullBind()
    {
        // A response that names the table but carries no ID fills a reference whose ID is empty.
        var record = Read($$"""{ "name": "x", "_parentcustomerid_value@{{ODataPaging.LookupLogicalNameAnnotation}}": "contact" }""");
        Assert.Equal(Guid.Empty, record.Customer!.Id);

        var payload = Client().Entity<PolyRecord>().SetFrom(record, NullValues.Send).ToCreateRequest().Payload!;

        Assert.Equal("{\"name\":\"x\",\"parentcustomerid_account@odata.bind\":null,\"ownerid@odata.bind\":null}", payload.ToJsonString());
    }

    [Fact]
    public void Send_APolymorphicLookupThatIsSet_WritesOnlyItsOwnBind()
    {
        var record = new PolyRecord { Name = "x", Customer = new DataverseReference("contact", AccountId) };

        var payload = Client().Entity<PolyRecord>().SetFrom(record, NullValues.Send).ToCreateRequest().Payload!;

        Assert.Equal($"/contacts({AccountId})", (string?)payload["parentcustomerid_contact@odata.bind"]);
        Assert.False(payload.ContainsKey("parentcustomerid_account@odata.bind"));
        Assert.Null(payload["ownerid@odata.bind"]);
    }

    [Fact]
    public void Send_APolymorphicLookupThatCannotBeBound_StillThrows_AndIsNotCleared()
    {
        var builder = Client().Entity<PolyRecord>().Set(r => r.Name, "x");

        var ex = Assert.Throws<InvalidOperationException>(() =>
            builder.SetFrom(new PolyRecord { Customer = new DataverseReference("lead", AccountId) }, NullValues.Send));

        Assert.Contains("'lead'", ex.Message);

        // The call changed nothing: no bind, and no null for the lookup, on the same builder.
        Assert.Equal("{\"name\":\"x\"}", builder.ToCreateRequest().Payload!.ToJsonString());
    }

    [Fact]
    public void Send_APolymorphicLookupThatCannotBeBound_IsNotAnError_WhenItIsReadOnlyForTheOperation_OrExcluded()
    {
        var unbindable = new DataverseReference("lead", AccountId);

        var readOnly = Client().Entity<PolyRecord>()
            .SetFrom(new PolyRecord { Name = "x", Regarding = unbindable }, NullValues.Send)
            .ToCreateRequest().Payload!;
        var excluded = Client().Entity<PolyRecord>()
            .SetFromExcept(new PolyRecord { Name = "x", Customer = unbindable }, NullValues.Send, r => r.Customer!)
            .ToCreateRequest().Payload!;

        Assert.False(readOnly.ContainsKey("regardingobjectid_account@odata.bind"));
        Assert.False(readOnly.ContainsKey("regardingobjectid_contact@odata.bind"));
        Assert.DoesNotContain(excluded, p => p.Key.StartsWith("parentcustomerid", StringComparison.Ordinal));
    }

    [Fact]
    public void Send_APolymorphicLookup_IsOneColumn_AcrossSetFromCalls()
    {
        var client = Client();
        var viaAccount = new PolyRecord { Name = "x", Customer = DataverseReference.To<PolyAccount>(AccountId) };
        var viaContact = new PolyRecord { Name = "x", Customer = DataverseReference.To<PolyContact>(AccountId) };
        var none = new PolyRecord { Name = "x" };

        var cleared = client.Entity<PolyRecord>().SetFrom(viaAccount).SetFrom(none, NullValues.Send).ToCreateRequest().Payload!;
        var replaced = client.Entity<PolyRecord>().SetFrom(none, NullValues.Send).SetFrom(viaContact).ToCreateRequest().Payload!;
        var twice = client.Entity<PolyRecord>().SetFrom(viaAccount).SetFrom(viaContact).ToCreateRequest().Payload!;

        Assert.Null(cleared["parentcustomerid_account@odata.bind"]);
        Assert.False(cleared.ContainsKey("parentcustomerid_contact@odata.bind"));

        Assert.Equal($"/contacts({AccountId})", (string?)replaced["parentcustomerid_contact@odata.bind"]);
        Assert.False(replaced.ContainsKey("parentcustomerid_account@odata.bind"));

        // Two plain SetFrom calls left two binds for one column.
        Assert.Equal($"/contacts({AccountId})", (string?)twice["parentcustomerid_contact@odata.bind"]);
        Assert.False(twice.ContainsKey("parentcustomerid_account@odata.bind"));
    }

    [Fact]
    public void Send_AnExplicitPolymorphicTarget_BeatsTheNull_InEitherOrder()
    {
        var target = new DataverseReference("contact", AccountId);
        var none = new PolyRecord { Name = "x" };
        var client = Client();

        var before = client.Entity<PolyRecord>().Set(r => r.Customer, target).SetFrom(none, NullValues.Send).ToCreateRequest().Payload!;
        var after = client.Entity<PolyRecord>().SetFrom(none, NullValues.Send).Set(r => r.Customer, target).ToCreateRequest().Payload!;

        foreach (var payload in new[] { before, after })
        {
            Assert.Equal($"/contacts({AccountId})", (string?)payload["parentcustomerid_contact@odata.bind"]);
            Assert.False(payload.ContainsKey("parentcustomerid_account@odata.bind"));
        }
    }

    // ────────── Read-only, per operation ──────────

    [Fact]
    public void Send_ReadOnlyNulls_AreLeftOutAsReadOnlyValuesAre()
    {
        var client = Client();
        var id = Guid.NewGuid();
        var record = new ReadOnlyRecord();

        var create = client.Entity<ReadOnlyRecord>().SetFrom(record, NullValues.Send).ToCreateRequest().Payload!;
        var update = client.Entity<ReadOnlyRecord>(id).SetFrom(record, NullValues.Send).ToUpdateRequest().Payload!;
        var upsert = client.Entity<ReadOnlyRecord>(id).SetFrom(record, NullValues.Send).ToUpsertRequest().Payload!;
        var preventUpdate = client.Entity<ReadOnlyRecord>(id).SetFrom(record, NullValues.Send)
            .ToUpsertRequest(UpsertConflictResolution.PreventUpdate).Payload!;

        // Create-only read-only: gone from every operation that can create.
        Assert.Equal("{\"free\":null,\"updateonly\":null,\"updateonlybind@odata.bind\":null}", create.ToJsonString());
        // Both a create-only and an update-only marker are left out of an update and a default upsert.
        Assert.Equal("{\"free\":null}", update.ToJsonString());
        Assert.Equal("{\"free\":null}", upsert.ToJsonString());
        Assert.Equal("{\"free\":null,\"updateonly\":null,\"updateonlybind@odata.bind\":null}", preventUpdate.ToJsonString());
    }

    [Fact]
    public void SetFrom_WithReadOnlyFilteringOff_IsUnchanged()
    {
        var payload = Client().Entity<ReadOnlyRecord>().SetFrom(new ReadOnlyRecord { CreateOnly = "c" }, excludeReadOnly: false).ToCreateRequest().Payload!;

        Assert.Equal("{\"createonly\":\"c\"}", payload.ToJsonString());
    }

    // ────────── Explicit calls and exclusions ──────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Send_AnExplicitValue_WinsInEitherOrder(bool setFirst)
    {
        var builder = Client().Entity<SyncContact>();

        var write = setFirst
            ? builder.Set(x => x.FirstName, "Bob").Set(x => x.MiddleName, null).SetFrom(new SyncContact(), NullValues.Send)
            : builder.SetFrom(new SyncContact(), NullValues.Send).Set(x => x.FirstName, "Bob").Set(x => x.MiddleName, null);
        var payload = write.ToCreateRequest().Payload!;

        Assert.Equal("Bob", (string?)payload["firstname"]);
        Assert.True(payload.ContainsKey("middlename"));
        Assert.Null(payload["middlename"]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Send_AnExplicitLookup_WinsOverTheNullBind(bool setFirst)
    {
        var builder = Client().Entity<SyncContact>();

        var byId = setFirst
            ? builder.SetLookup(x => x.Parent, AccountId).SetFrom(new SyncContact(), NullValues.Send)
            : builder.SetFrom(new SyncContact(), NullValues.Send).SetLookup(x => x.Parent, AccountId);
        Assert.Equal($"/accounts({AccountId})", (string?)byId.ToCreateRequest().Payload!["parentcustomerid_account@odata.bind"]);

        var byAlternateKey = setFirst
            ? Client().Entity<SyncContact>().SetLookupByAlternateKey(x => x.Parent, (SyncAccount a) => a.Number, "N1").SetFrom(new SyncContact(), NullValues.Send)
            : Client().Entity<SyncContact>().SetFrom(new SyncContact(), NullValues.Send).SetLookupByAlternateKey(x => x.Parent, (SyncAccount a) => a.Number, "N1");
        Assert.Equal("/accounts(number='N1')", (string?)byAlternateKey.ToCreateRequest().Payload!["parentcustomerid_account@odata.bind"]);
    }

    [Fact]
    public void Send_ExcludedProperties_GetNoNull()
    {
        var client = Client();

        var byName = client.Entity<SyncContact>().SetFrom(Contact(), NullValues.Send, "middlename", "parentcustomerid_account").ToCreateRequest().Payload!;
        var byExpression = client.Entity<SyncContact>().SetFromExcept(Contact(), NullValues.Send, x => x.MiddleName!, x => x.Parent!).ToCreateRequest().Payload!;
        var byLogicalName = client.Entity<SyncContact>().SetFrom(Contact(), NullValues.Send, "ownerid").ToCreateRequest().Payload!;

        foreach (var payload in new[] { byName, byExpression })
        {
            Assert.False(payload.ContainsKey("middlename"));
            Assert.False(payload.ContainsKey("parentcustomerid_account@odata.bind"));
            Assert.True(payload.ContainsKey("birthdate"));
            Assert.True(payload.ContainsKey("ownerid@odata.bind"));
        }

        Assert.False(byLogicalName.ContainsKey("ownerid@odata.bind"));
        Assert.True(byLogicalName.ContainsKey("parentcustomerid_account@odata.bind"));
    }

    // ────────── Arguments ──────────

    [Fact]
    public void SetFrom_WithABadArgument_Throws()
    {
        var entity = Client().Entity<SyncContact>();

        Assert.Equal("nulls", Assert.Throws<ArgumentOutOfRangeException>(() => entity.SetFrom(Contact(), (NullValues)7)).ParamName);
        Assert.Equal("nulls", Assert.Throws<ArgumentOutOfRangeException>(() => entity.SetFromExcept(Contact(), (NullValues)7)).ParamName);
        Assert.Throws<ArgumentNullException>(() => entity.SetFrom(null!, NullValues.Send));
        Assert.Throws<ArgumentNullException>(() => entity.SetFromExcept(null!, NullValues.Send));
        Assert.Throws<ArgumentNullException>(() => entity.SetFrom(Contact(), NullValues.Send, null!));
        Assert.Throws<ArgumentNullException>(() => entity.SetFromExcept(Contact(), NullValues.Send, null!));
    }

    // ────────── A column the request is addressed by ──────────

    [Fact]
    public void Send_ANullForAnAlternateKeyColumn_IsLeftOut_InEitherOrder()
    {
        var model = new SyncContact { FirstName = "a" };

        var keyFirst = Client().Entity<SyncContact>()
            .UsingAlternateKey(x => x.ExternalId, "E1")
            .SetFrom(model, NullValues.Send)
            .ToUpsertRequest();
        var keyLast = Client().Entity<SyncContact>()
            .SetFrom(model, NullValues.Send)
            .UsingAlternateKey(x => x.ExternalId, "E1")
            .ToUpsertRequest();

        Assert.False(keyFirst.Payload!.ContainsKey("new_externalid"));
        Assert.False(keyLast.Payload!.ContainsKey("new_externalid"));
        Assert.Contains("\"middlename\":null", keyFirst.Payload.ToJsonString());
        Assert.Equal(keyFirst.Payload.ToJsonString(), keyLast.Payload.ToJsonString());
    }

    [Fact]
    public void Send_AnExplicitNullForAnAlternateKeyColumn_IsStillSent()
    {
        var request = Client().Entity<SyncContact>()
            .UsingAlternateKey(x => x.ExternalId, "E1")
            .SetFrom(new SyncContact { FirstName = "a" }, NullValues.Send)
            .Set(x => x.ExternalId, null)
            .ToUpsertRequest();

        Assert.Contains("\"new_externalid\":null", request.Payload!.ToJsonString());
    }

    // ────────── A batch ──────────

    [Fact]
    public async Task ABatch_TakesTheRequest_WithTheNulls_WhileAddCreateStillOmitsThem()
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
        });

        await client.Batch()
            .Add(client.Entity<SyncContact>().UsingAlternateKey(x => x.ExternalId, "E1").SetFrom(Contact(), NullValues.Send).ToUpsertRequest())
            .AddCreate(Contact())
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(handler.Requests).Body!;
        Assert.Contains(Everything, body);
        Assert.Contains(Omitted, body);
    }

    // ────────── Models ──────────

    private static PolyRecord Read(string json)
        => System.Text.Json.JsonSerializer.Deserialize<PolyRecord>(json, JsonDefaults.CaseInsensitive)!;

    public enum Colour
    {
        None = 0,
        Red = 100000000,
        Green = 100000001
    }

    private sealed class DateOnlyText : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
            => reader.GetDateTime();

        public override void Write(System.Text.Json.Utf8JsonWriter writer, DateTime? value, System.Text.Json.JsonSerializerOptions options)
            => writer.WriteStringValue(value!.Value.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    [DataverseEntity("account", "accounts")]
    private sealed class SyncAccount
    {
        [JsonPropertyName("number")]
        public string? Number { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class SyncContact
    {
        [DataverseReadOnly]
        [JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [JsonPropertyName("new_externalid")]
        public string? ExternalId { get; set; }

        [JsonPropertyName("firstname")]
        public string? FirstName { get; set; }

        [JsonPropertyName("middlename")]
        public string? MiddleName { get; set; }

        [JsonPropertyName("birthdate")]
        public DateTime? BirthDate { get; set; }

        [JsonPropertyName("new_score")]
        public int? Score { get; set; }

        [JsonPropertyName("creditlimit")]
        public decimal? CreditLimit { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; }

        [DataverseLookup("parentcustomerid_account", "accounts")]
        public Guid? Parent { get; set; }

        [DataverseLookup("ownerid", "systemusers")]
        public Guid Owner { get; set; }

        [JsonPropertyName("new_tags")]
        public List<Colour>? Tags { get; set; }

        [JsonPropertyName("optionalkey")]
        public Guid? OptionalKey { get; set; }

        [JsonIgnore]
        public string? Scratch { get; set; }

        [JsonPropertyName("quiet")]
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? Quiet { get; set; }

        [JsonPropertyName("contact_accounts")]
        public List<SyncAccount>? Accounts { get; set; }

        [JsonPropertyName("firstname@OData.Community.Display.V1.FormattedValue")]
        public string? FirstNameFormatted { get; set; }

        [JsonPropertyName("_createdby_value")]
        public Guid? CreatedBy { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class KindsModel
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }

        [JsonPropertyName("empty")]
        public string? Empty { get; set; }

        [JsonPropertyName("number")]
        public int? Number { get; set; }

        [JsonPropertyName("money")]
        public decimal? Money { get; set; }

        [JsonPropertyName("pick")]
        public Colour? Pick { get; set; }

        [JsonPropertyName("when")]
        public DateTime? When { get; set; }

        [JsonPropertyName("guid")]
        public System.Guid? GuidValue { get; set; }

        [JsonPropertyName("multi")]
        public List<Colour>? Multi { get; set; }

        [JsonPropertyName("other")]
        public JsonObject? Other { get; set; }

        [JsonPropertyName("raw")]
        public JsonObject? Raw { get; set; }

        [JsonPropertyName("flag")]
        public bool Flag { get; set; }

        [JsonPropertyName("count")]
        public int Count { get; set; }

        [JsonPropertyName("choice")]
        public Colour Choice { get; set; }

        [JsonPropertyName("guidinuse")]
        public System.Guid GuidInUse { get; set; }

        [JsonPropertyName("defaultdate")]
        public DateTime DefaultDate { get; set; }

        [JsonPropertyName("guidatempty")]
        public System.Guid? NullableGuidAtEmpty { get; set; }

        [JsonPropertyName("dateatdefault")]
        public DateTime? NullableDateAtDefault { get; set; }

        [JsonConverter(typeof(DateOnlyText))]
        [JsonPropertyName("converted")]
        public DateTime? Converted { get; set; }

        [DataverseColumn("new_mapped")]
        public string? Mapped { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    private sealed class PolyAccount;

    [DataverseEntity("contact", "contacts")]
    private sealed class PolyContact;

    [DataverseEntity("task", "tasks")]
    private sealed class PolyRecord
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("parentcustomerid")]
        [DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
        [DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
        public DataverseReference? Customer { get; set; }

        [DataverseLookup("ownerid")]
        [DataverseLookupTarget("systemuser", "systemusers", "ownerid")]
        [DataverseLookupTarget("team", "teams", "ownerid")]
        public DataverseReference? Owner { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [DataverseLookup("regardingobjectid")]
        [DataverseLookupTarget("account", "accounts", "regardingobjectid_account")]
        [DataverseLookupTarget("contact", "contacts", "regardingobjectid_contact")]
        public DataverseReference? Regarding { get; set; }
    }

    [DataverseEntity("task", "tasks")]
    private sealed class ReadOnlyRecord
    {
        [JsonPropertyName("free")]
        public string? Free { get; set; }

        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("createonly")]
        public string? CreateOnly { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [JsonPropertyName("updateonly")]
        public string? UpdateOnly { get; set; }

        [DataverseReadOnly(DataverseOperation.Create)]
        [DataverseLookup("createonlybind", "accounts")]
        public Guid? CreateOnlyLookup { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [DataverseLookup("updateonlybind", "accounts")]
        public Guid? UpdateOnlyLookup { get; set; }
    }
}
