using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

// An action or a function whose response is read as a record with a polymorphic lookup asks for the lookup's table
// (#178). Without it the reference is read with no table and cannot be written back. Dataverse returns the annotation
// on an action's response only when asked (checked 2026-12-02; see OperationResponse.PreferenceFor).
public class OperationLookupAnnotationTests
{
    private const string Annotations = "odata.include-annotations=\"Microsoft.Dynamics.CRM.lookuplogicalname\"";
    private static readonly Guid Id = Guid.Parse("a4c937d8-dfee-f111-84e7-001dd8015b3a");
    private static readonly Guid CustomerId = Guid.Parse("31f007d3-dfee-f111-84e9-001dd80bcf93");

    [DataverseEntity("salesorder", "salesorders")]
    private sealed class Order
    {
        [System.Text.Json.Serialization.JsonPropertyName("salesorderid")]
        public Guid OrderId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("description")]
        public string? Description { get; set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public DataverseReference? CustomerId { get; set; }
    }

    // A mapped record without a polymorphic lookup needs no annotation.
    [DataverseEntity("account", "accounts")]
    private sealed class Account
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class Request
    {
        public Guid QuoteId { get; set; }
    }

    private sealed class FakeTransport : IDataverseTransport
    {
        public string BaseUrl => "https://org.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];
        public JsonNode Response { get; init; } = new JsonObject();

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(Response.DeepClone()));
        }
    }

    // The order as ConvertQuoteToSalesOrder returned it with the preference (2026-12-02).
    private static JsonObject AnnotatedOrder() => new()
    {
        ["@odata.context"] = "https://org.crm.dynamics.com/api/data/v9.2/$metadata#salesorders/$entity",
        ["salesorderid"] = Id,
        ["_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname"] = "account",
        ["_customerid_value"] = CustomerId
    };

    private static string? Prefer(DataverseRequest request) => request.Headers.TryGetValue("Prefer", out var value) ? value : null;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task AnActionReturningARecordWithAPolymorphicLookup_AsksForItsTable_AndTheRecordCanBeWrittenBack()
    {
        var transport = new FakeTransport { Response = AnnotatedOrder() };
        var client = new DataverseClient(transport);

        var order = await client.Action<Request, Order>("ConvertQuoteToSalesOrder").WithRequest(new Request { QuoteId = Id }).ExecuteAsync(Ct);

        Assert.Equal(Annotations, Prefer(transport.Requests.Single()));
        Assert.Equal(new DataverseReference("account", CustomerId), order!.CustomerId);

        order.Description = "Reviewed";
        var update = client.Entity<Order>(order.OrderId).SetFrom(order).ToUpdateRequest().Payload!;
        Assert.Equal($"/accounts({CustomerId})", (string?)update["customerid_account@odata.bind"]);
    }

    [Fact]
    public async Task EveryEntryPoint_AsksForTheTable_WhenItReadsSuchARecord()
    {
        var transport = new FakeTransport { Response = AnnotatedOrder() };
        var client = new DataverseClient(transport);

        await client.ForEntity<Order>(Id).Action<Request, Order>("Bound").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Action("Untyped").ExecuteAsync<Order>(Ct);
        await client.Function<Order>("AFunction").ExecuteAsync(Ct);
        await client.ForEntity<Order>(Id).Function<Order>("ABoundFunction").ExecuteAsync(Ct);
        var queued = new[]
        {
            await client.Action<Request, Order>("Queued").WithRequest(new Request()).ToRequestAsync(Ct),
            await client.Function<Order>("QueuedFunction").ToRequestAsync(Ct)
        };

        Assert.All(transport.Requests.Concat(queued), r => Assert.Equal(Annotations, Prefer(r)));
    }

    [Fact]
    public async Task ACollectionOfSuchRecords_AsksForTheTable()
    {
        var transport = new FakeTransport { Response = new JsonObject { ["value"] = new JsonArray(AnnotatedOrder()) } };
        var client = new DataverseClient(transport);

        var orders = await client.Action<Request, List<Order>>("Many").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Function<Order[]>("ManyFunction").ExecuteAsync(Ct);

        Assert.All(transport.Requests, r => Assert.Equal(Annotations, Prefer(r)));
        Assert.Equal("account", Assert.Single(orders!).CustomerId!.LogicalName);
    }

    [Fact]
    public async Task OtherResponseTypes_SendNoPreference()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport);

        await client.Action<Request, Account>("MappedWithoutAPolymorphicLookup").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Action<Request, JsonObject>("RawJson").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Action<Request, object>("Object").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Action<Request>("NoResponse").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Action("NoResponseUntyped").ExecuteAsync(Ct);
        await client.Action<Request, Request>("AnUnmappedClass").WithRequest(new Request()).ExecuteAsync(Ct);
        await client.Function<int>("AValue").ExecuteAsync(Ct);
        await client.Function<List<string>>("Strings").ExecuteAsync(Ct);
        var queued = await client.Action("QueuedUntyped").ToRequestAsync(Ct);

        Assert.All(transport.Requests.Append(queued), r => Assert.Null(Prefer(r)));
    }
}
