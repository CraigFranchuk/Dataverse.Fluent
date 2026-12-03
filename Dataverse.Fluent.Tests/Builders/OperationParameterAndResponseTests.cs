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

    // ────────── A DataverseReference as a parameter ──────────

    [Fact]
    public void AReferenceParameter_IsRejected_WithTheFormsDataverseReads()
    {
        var (client, _) = ClientAnswering("{}");
        var reference = new DataverseReference("account", Guid.NewGuid());

        var function = Assert.Throws<ArgumentException>(() => client.Function<JsonObject>("CalculateRollupField").WithParameter("Target", reference));
        var byName = Assert.Throws<ArgumentException>(() => client.Action("GenerateSharedLink").WithParameter("Target", reference));
        var typed = Assert.Throws<ArgumentException>(() => client.Action<DatedRequest>("new_Do").WithParameter(r => r.Target, reference));
        var request = Assert.Throws<ArgumentException>(() => client.Action<DatedRequest>("new_Do").WithRequest(new DatedRequest { Target = reference }));

        Assert.All(new[] { function, byName, typed, request }, ex =>
        {
            Assert.Contains("'Target'", ex.Message);
            Assert.Contains($"[\"@odata.id\"] = \"<entity set>({reference.Id})\"", ex.Message);
            Assert.Contains("ActionRecord.Reference(\"account\", id)", ex.Message);
        });
    }

    // ────────── ActionRecord ──────────

    [DataverseEntity("account", "accounts")]
    private sealed class Account;

    [Fact]
    public void ActionRecord_IsTheTypeAndThePrimaryKey_WhichAnActionSends()
    {
        var id = Guid.NewGuid();
        var (client, _) = ClientAnswering("{}");

        var request = client.Action("CalculatePrice").WithParameter("Target", ActionRecord.Reference<Account>(id)).ToRequest();

        Assert.Equal($$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.account","accountid":"{{{id}}}"}}""", request.Payload!.ToJsonString());
    }

    [Fact]
    public void ActionRecord_LowerCasesTheName_AndRejectsAnEmptyOne_OrAnEmptyId()
    {
        // Until #185 (as Dataverse.Fluent.Sales.Actions.ActionRecord) "Account" gave "Microsoft.Dynamics.CRM.Account" and
        // "Accountid", which Dataverse cannot read, and an empty ID was accepted.
        var id = Guid.NewGuid();

        Assert.Equal(ActionRecord.Reference("account", id).ToJsonString(), ActionRecord.Reference("Account", id).ToJsonString());
        Assert.Throws<ArgumentException>(() => ActionRecord.Reference(" ", id));
        Assert.Throws<ArgumentException>(() => ActionRecord.Reference("account", Guid.Empty));
        Assert.Throws<ArgumentException>(() => ActionRecord.Reference<Account>(Guid.Empty));
    }

    // ────────── A property's converter ──────────

    [Fact]
    public void WithParameter_UsesThePropertysConverter_AsWithRequestDoes()
    {
        var (client, _) = ClientAnswering("{}");
        var on = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

        var byParameter = client.Action<DatedRequest>("new_Do").WithParameter(r => r.On, on).ToRequest();
        var byRequest = client.Action<DatedRequest>("new_Do").WithRequest(new DatedRequest { On = on }).ToRequest();

        Assert.Equal("""{"On":"2026-01-02"}""", byParameter.Payload!.ToJsonString());
        Assert.Equal(byRequest.Payload!.ToJsonString(), byParameter.Payload.ToJsonString());
    }

    [Fact]
    public void WithParameter_ANullValue_IsNull_WhateverTheConverter()
    {
        var (client, _) = ClientAnswering("{}");

        var request = client.Action<DatedRequest>("new_Do").WithParameter(r => r.On, null).ToRequest();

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
