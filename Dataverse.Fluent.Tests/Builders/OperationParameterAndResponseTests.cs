using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

// What the action and function builders share (#164): the parameter forms Dataverse reads, and how a response is read
// as the type the caller asked for. The live tests are in Dataverse.Fluent.IntegrationTests (FunctionParameterTests,
// ActionAndFunctionTests).
public class OperationParameterAndResponseTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    [Flags]
    private enum EntityFilters { Entity = 1, Attributes = 2 }

    private sealed class Item
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class DatedRequest
    {
        [JsonPropertyName("On")]
        [JsonConverter(typeof(DateOnlyTextConverter))]
        public DateTime? On { get; set; }

        [JsonPropertyName("Target")]
        public object? Target { get; set; }
    }

    private sealed class DateOnlyTextConverter : JsonConverter<DateTime?>
    {
        public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.GetString() is { } text ? DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture) : null;

        public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
            => writer.WriteStringValue(value?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
    }

    private static (DataverseClient Client, TestHttpMessageHandler Handler) ClientAnswering(string body)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ────────── Function literals ──────────

    [Fact]
    public void ACharParameter_IsSingleQuotedText_NotAJsonString()
    {
        // Dataverse: "Syntax error: character '"' is not valid at position 0".
        Assert.Equal("'a'", FunctionBuilder<object>.FormatLiteral('a'));
        Assert.Equal("''''", FunctionBuilder<object>.FormatLiteral('\''));
    }

    [Fact]
    public void ATimeOnlyParameter_IsAnUnquotedTimeOfDay()
        => Assert.Equal("12:30:05", FunctionBuilder<object>.FormatLiteral(new TimeOnly(12, 30, 5)));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void ANonFiniteNumber_IsRejected(double value)
    {
        Assert.Throws<NotSupportedException>(() => FunctionBuilder<object>.FormatLiteral(value));
        Assert.Throws<NotSupportedException>(() => FunctionBuilder<object>.FormatLiteral((float)value));
    }

    [Fact]
    public void ACollectionOfEnums_IsWrittenByMemberName_AsASingleEnumIs()
    {
        Assert.Equal("[\"Entity\",\"Attributes\"]", FunctionBuilder<object>.FormatLiteral(new[] { EntityFilters.Entity, EntityFilters.Attributes }));
        Assert.Equal("[\"Entity, Attributes\"]", FunctionBuilder<object>.FormatLiteral(new List<EntityFilters> { EntityFilters.Entity | EntityFilters.Attributes }));
    }

    // ────────── A record as a parameter (#196) ──────────

    [DataverseEntity("account", "accounts")]
    private sealed class Account;

    /// <summary>An environment of its own (the primary keys read are cached per environment), whose tables have these keys.</summary>
    private sealed class FakeEnvironment(Dictionary<string, string> keys) : IDataverseTransport
    {
        public string BaseUrl { get; } = $"https://t{Guid.NewGuid():N}.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];
        public IEnumerable<string> MetadataReads => Requests.Select(r => Uri.UnescapeDataString(r.Url)).Where(u => u.StartsWith("EntityDefinitions(", StringComparison.Ordinal));
        public IEnumerable<DataverseRequest> Operations => Requests.Where(r => !r.Url.StartsWith("EntityDefinitions(", StringComparison.Ordinal));

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            var url = Uri.UnescapeDataString(request.Url);
            JsonObject body = url.StartsWith("EntityDefinitions(", StringComparison.Ordinal)
                ? new() { ["PrimaryIdAttribute"] = keys[url.Split('\'')[1]] }
                : [];
            return Task.FromResult(DataverseResponse.FromJson(body));
        }
    }

    private static string Record(string table, string key, Guid id) => $$$"""{"@odata.type":"Microsoft.Dynamics.CRM.{{{table}}}","{{{key}}}":"{{{id}}}"}""";

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK)
        => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    [Fact]
    public async Task ARecord_IsSentAsItsTypeAndPrimaryKey_InEveryForm()
    {
        // Until #196 a DataverseReference was rejected, and the caller wrote {"@odata.id":...}, which QualifyLead ignores
        // for SourceCampaignId (checked 2026-12-03), or ActionRecord's "<logicalname>id", the wrong key for a task.
        var id = Guid.NewGuid();
        var record = new DataverseReference("task", id);
        var environment = new FakeEnvironment(new() { ["task"] = "activityid" });
        var client = new DataverseClient(environment);

        await client.Action("GenerateSharedLink").WithParameter("Target", record).ExecuteAsync(Ct);
        await client.Function<JsonObject>("CalculateRollupField").WithParameter("Target", record).WithParameter("FieldName", "opendeals").ExecuteAsync(Ct);
        var typed = await client.Action<DatedRequest>("new_Do").WithParameter(r => r.Target, record).ToRequestAsync(Ct);
        var request = await client.Action<DatedRequest>("new_Do").WithRequest(new DatedRequest { Target = record }).ToRequestAsync(Ct);
        var function = await client.Function<JsonObject>("new_Read").WithParameter("Target", record).ToRequestAsync(Ct);

        var expected = Record("task", "activityid", id);
        Assert.Equal(["EntityDefinitions(LogicalName='task')?$select=PrimaryIdAttribute"], environment.MetadataReads);
        var (action, read) = (environment.Operations.First(), environment.Operations.Last());
        Assert.Equal($$$"""{"Target":{{{expected}}}}""", action.Payload!.ToJsonString());
        Assert.Contains("?@p1=" + Uri.EscapeDataString(expected), read.Url);
        Assert.Equal(expected, typed.Payload!["Target"]!.ToJsonString());
        Assert.Equal(expected, request.Payload!["Target"]!.ToJsonString());
        Assert.Contains("?@p1=" + Uri.EscapeDataString(expected), function.Url);
    }

    [Fact]
    public async Task ARecordOfAMappedTable_IsNamedByItsMapping_AndItsKeyIsStillRead()
    {
        // A mapping names the table but not its primary key column.
        var id = Guid.NewGuid();
        var environment = new FakeEnvironment(new() { ["account"] = "accountid" });

        var request = await new DataverseClient(environment).Action("new_Do").WithParameter("Target", DataverseReference.To<Account>(id)).ToRequestAsync(Ct);

        Assert.Equal(Record("account", "accountid", id), request.Payload!["Target"]!.ToJsonString());
        Assert.Single(environment.MetadataReads);
    }

    [Fact]
    public async Task ATablesKey_IsReadOncePerEnvironment()
    {
        var keys = new Dictionary<string, string> { ["account"] = "accountid", ["contact"] = "contactid" };
        var (first, second) = (new FakeEnvironment(keys), new FakeEnvironment(keys));

        foreach (var environment in new[] { first, first, second })
        {
            await new DataverseClient(environment).Action("new_Do")
                .WithParameter("Account", new DataverseReference("account", Guid.NewGuid()))
                .WithParameter("Contact", new DataverseReference("contact", Guid.NewGuid()))
                .WithParameter("Other", new DataverseReference("account", Guid.NewGuid()))
                .ExecuteAsync(Ct);
        }

        Assert.Equal(2, first.MetadataReads.Count());
        Assert.Equal(2, second.MetadataReads.Count());
    }

    [Fact]
    public async Task ARecordOfATableTheEnvironmentDoesNotHave_Throws_NamingTheParameterAndTable()
    {
        var table = $"new_t{Guid.NewGuid():N}";
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, Json(
            $$$"""{"error":{"code":"0x80060888","message":"EntityMetadata With Id = LogicalName='{{{table}}}' does not exist."}}""", HttpStatusCode.NotFound));
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.Action("new_Do").WithParameter("Target", new DataverseReference(table, Guid.NewGuid())).ExecuteAsync(Ct));

        Assert.Equal($"The parameter 'Target' names a record of the table '{table}', which the environment does not have.", ex.Message);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void ARecordReadWithoutItsTable_IsRejected()
    {
        var (client, _) = ClientAnswering("{}");
        var record = DataverseReference.WithId(null, Guid.NewGuid());

        var function = Assert.Throws<ArgumentException>(() => client.Function<JsonObject>("new_Read").WithParameter("Target", record));
        var byName = Assert.Throws<ArgumentException>(() => client.Action("new_Do").WithParameter("Target", record));
        var request = Assert.Throws<ArgumentException>(() => client.Action<DatedRequest>("new_Do").WithRequest(new DatedRequest { Target = record }));

        Assert.All(new[] { function, byName, request }, ex => Assert.Contains("'Target' has no table", ex.Message));
    }

    [Fact]
    public async Task ARecordParameter_KeepsItsPlace_AndIsReplacedByALaterValue()
    {
        var id = Guid.NewGuid();
        var environment = new FakeEnvironment(new() { ["account"] = "accountid" });
        var client = new DataverseClient(environment);

        var replaced = await client.Action("new_Do")
            .WithParameter("Target", new DataverseReference("account", id))
            .WithParameter("Target", "text")
            .ToRequestAsync(Ct);
        Assert.Empty(environment.Requests);

        var inPlace = await client.Action<DatedRequest>("new_Do")
            .WithRequest(new DatedRequest { Target = new DataverseReference("account", id) })
            .WithParameter("After", 1)
            .ToRequestAsync(Ct);

        Assert.Equal("""{"Target":"text"}""", replaced.Payload!.ToJsonString());
        Assert.Equal($$$"""{"Target":{{{Record("account", "accountid", id)}}},"After":1}""", inPlace.Payload!.ToJsonString());
    }

    // ────────── A property's converter ──────────

    [Fact]
    public async Task WithParameter_UsesThePropertysConverter_AsWithRequestDoes()
    {
        var (client, _) = ClientAnswering("{}");
        var on = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        var byParameter = await client.Action<DatedRequest>("new_Do").WithParameter(r => r.On, on).ToRequestAsync(Ct);
        var byRequest = await client.Action<DatedRequest>("new_Do").WithRequest(new DatedRequest { On = on }).ToRequestAsync(Ct);

        Assert.Equal("""{"On":"2026-01-02"}""", byParameter.Payload!.ToJsonString());
        Assert.Equal(byRequest.Payload!.ToJsonString(), byParameter.Payload.ToJsonString());
    }

    [Fact]
    public async Task WithParameter_ANullValue_IsNull_WhateverTheConverter()
    {
        var (client, _) = ClientAnswering("{}");

        var request = await client.Action<DatedRequest>("new_Do").WithParameter(r => r.On, null).ToRequestAsync(Ct);

        Assert.Equal("""{"On":null}""", request.Payload!.ToJsonString());
    }

    // ────────── Responses ──────────

    [Fact]
    public async Task ACollectionResponse_IsReadFromValue()
    {
        const string body = """{"@odata.context":"https://x/$metadata#queues","value":[{"name":"a"},{"name":"b"}]}""";

        var list = await ClientAnswering(body).Client.Function<List<Item>>("RetrieveUserQueues").ExecuteAsync(Ct);
        var array = await ClientAnswering(body).Client.Function<Item[]>("RetrieveUserQueues").ExecuteAsync(Ct);
        var json = await ClientAnswering(body).Client.Function<JsonArray>("RetrieveUserQueues").ExecuteAsync(Ct);
        var fromAction = await ClientAnswering(body).Client.Action("new_List").ExecuteAsync<IReadOnlyList<Item>>(Ct);

        Assert.Equal(["a", "b"], list!.Select(i => i.Name));
        Assert.Equal(["a", "b"], array!.Select(i => i.Name));
        Assert.Equal(2, json!.Count);
        Assert.Equal(["a", "b"], fromAction!.Select(i => i.Name));
    }

    [Fact]
    public async Task ASingleValueResponse_IsReadFromValue()
    {
        Assert.Equal(5, await ClientAnswering("""{"@odata.context":"x#Edm.Int32","value":5}""").Client.Function<int>("new_Count").ExecuteAsync(Ct));
        Assert.Equal("ok", await ClientAnswering("""{"@odata.context":"x#Edm.String","value":"ok"}""").Client.Function<string>("new_Text").ExecuteAsync(Ct));
        Assert.Null(await ClientAnswering("""{"@odata.context":"x#Edm.Int32","value":null}""").Client.Function<int?>("new_Count").ExecuteAsync(Ct));
    }

    [Fact]
    public async Task AClassResponse_IsReadFromTheWholeBody_EvenWithAValueProperty()
    {
        var item = await ClientAnswering("""{"name":"a","value":[1]}""").Client.Function<Item>("new_Item").ExecuteAsync(Ct);

        Assert.Equal("a", item!.Name);
    }

    [Fact]
    public async Task ACollectionType_OnAResponseWithoutValue_SaysSo()
    {
        var ex = await Assert.ThrowsAsync<JsonException>(() => ClientAnswering("""{"name":"a"}""").Client.Function<List<Item>>("new_Item").ExecuteAsync(Ct));

        Assert.Contains("'new_Item'", ex.Message);
        Assert.Contains("Item", ex.Message);
        Assert.Contains("without a 'value' property", ex.Message);
    }

    [Fact]
    public async Task ABodyThatIsNotAnObject_IsAnError_NotNull()
    {
        // It was read as an empty object, and so returned null.
        var ex = await Assert.ThrowsAsync<JsonException>(() => ClientAnswering("[1,2]").Client.Function<Item>("new_Item").ExecuteAsync(Ct));
        var fromAction = await Assert.ThrowsAsync<JsonException>(() => ClientAnswering("\"text\"").Client.Action<DatedRequest, Item>("new_Do").ExecuteAsync(Ct));

        Assert.Contains("'new_Item'", ex.Message);
        Assert.Contains("JSON array, not an object", ex.Message);
        Assert.Contains("JSON value, not an object", fromAction.Message);
        // A collection or raw JSON type can hold it.
        Assert.Equal([1, 2], await ClientAnswering("[1,2]").Client.Function<List<int>>("new_Numbers").ExecuteAsync(Ct));
        Assert.Equal(JsonValueKind.Array, (await ClientAnswering("[1,2]").Client.Function<JsonElement>("new_Numbers").ExecuteAsync(Ct)).ValueKind);
    }

    [Fact]
    public async Task ABodyThatDoesNotFitTheType_NamesTheOperationAndTheType()
    {
        var ex = await Assert.ThrowsAsync<JsonException>(() => ClientAnswering("""{"name":{"x":1}}""").Client.Function<Item>("new_Item").ExecuteAsync(Ct));

        Assert.StartsWith("The response of 'new_Item' cannot be read as ", ex.Message);
        Assert.IsType<JsonException>(ex.InnerException);
    }

    [Fact]
    public async Task ObjectAsTheResponseType_IsTheRawJson_ThroughEveryEntryPoint()
    {
        // Function<object> and Action<TRequest, object> returned null; Action(name).ExecuteAsync<object>() a JsonElement.
        const string body = """{"Score":7}""";

        var function = await ClientAnswering(body).Client.Function<object>("new_Score").ExecuteAsync(Ct);
        var action = await ClientAnswering(body).Client.Action<DatedRequest, object>("new_Score").ExecuteAsync(Ct);
        var byName = await ClientAnswering(body).Client.Action("new_Score").ExecuteAsync<object>(Ct);

        Assert.All(new[] { function, action, byName }, result =>
            Assert.Equal(7, Assert.IsType<JsonElement>(result).GetProperty("Score").GetInt32()));
        Assert.Null(await ClientAnswering("{}").Client.Function<object>("new_Score").ExecuteAsync(Ct));
    }

    [Fact]
    public async Task AnActionWithoutAResponseType_DoesNotReadTheBody()
    {
        var (byName, first) = ClientAnswering("not json");
        var (byRequest, second) = ClientAnswering("not json");

        await byName.Action("new_Touch").ExecuteAsync(Ct);
        await byRequest.Action<DatedRequest>("new_Touch").ExecuteAsync(Ct);

        Assert.Single(first.Requests);
        Assert.Single(second.Requests);
    }
}
