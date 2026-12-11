using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Sales.Actions;
using Dataverse.Fluent.Sales.Entities;

namespace Dataverse.Fluent.Sales.Tests;

/// <summary>
/// The quote and order actions, the overloads that take an action's request object, overriding an action, and
/// building an action's request for a batch. The request shapes are the ones the integration tests run against a
/// live environment.
/// </summary>
public class SalesClientActionTests
{
    private static readonly Guid Id = Guid.Parse("fa912732-6ad1-f111-a05c-001dd80a6896");
    private static readonly Guid OtherId = Guid.Parse("2b922732-6ad1-f111-a05c-001dd80a6896");

    // The primary key columns, as Dataverse's metadata gives them, of the tables whose key is not "<logicalname>id".
    private static readonly Dictionary<string, string> PrimaryKeys = new()
    {
        ["leadtoopportunitysalesprocess"] = "businessprocessflowinstanceid",
    };

    private sealed class FakeTransport : IDataverseTransport
    {
        // A table's primary key is read once per base URL: a test that counts the reads takes its own.
        public string BaseUrl { get; init; } = "https://org.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];
        public List<string> MetadataReads { get; } = [];
        public JsonObject Response { get; set; } = [];
        public bool NoBody { get; set; }

        // What sending an action throws, while it is set. A request that failed is not in Requests.
        public Exception? Failure { get; set; }

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            // A record parameter is named by its table's primary key, read once from the metadata (#196).
            if (request.Url.StartsWith("EntityDefinitions(", StringComparison.Ordinal))
            {
                MetadataReads.Add(request.Url);
                var table = Uri.UnescapeDataString(request.Url).Split('\'')[1];
                var key = PrimaryKeys.GetValueOrDefault(table, table + "id");
                return Task.FromResult(DataverseResponse.FromJson(new JsonObject { ["PrimaryIdAttribute"] = key }));
            }

            if (Failure is not null)
                return Task.FromException<DataverseResponse>(Failure);

            Requests.Add(request);
            return Task.FromResult(NoBody ? DataverseResponse.Empty() : DataverseResponse.FromJson(Response.DeepClone().AsObject()));
        }
    }

    private static (SalesClient Sales, FakeTransport Transport) Create(JsonObject? response = null)
    {
        var transport = new FakeTransport();
        if (response is not null)
            transport.Response = response;
        return (new SalesClient(new DataverseClient(transport)), transport);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;


    // ───────────────────────── What each short form sends (#187) ─────────────────────────

    // The integration tests run these against a live environment, but CI does not, and comparing a short form with a
    // request built from the same classes cannot catch a misspelt [JsonPropertyName]. These pin the wire format.
    private static readonly DateTime CloseDate = new(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);

    // The two ends of a built action, whichever of the two action types it is.
    private sealed record ShortForm(Func<CancellationToken, Task> ExecuteAsync, Func<CancellationToken, Task<DataverseRequest>> ToRequestAsync)
    {
        public static ShortForm Of(SalesAction action) => new(action.ExecuteAsync, action.ToRequestAsync);
        public static ShortForm Of<TResponse>(SalesAction<TResponse> action) where TResponse : class
            => new(action.ExecuteAsync, action.ToRequestAsync);
    }

    private static readonly Dictionary<string, Func<SalesClient, ShortForm>> ShortForms = new()
    {
        ["QualifyLead"] = s => ShortForm.Of(s.QualifyLead(Id)),
        ["WinOpportunity"] = s => ShortForm.Of(s.WinOpportunity(Id, 100m, "s", CloseDate, "d")),
        ["LoseOpportunity"] = s => ShortForm.Of(s.LoseOpportunity(Id, "s", CloseDate, "d")),
        ["CloseIncident"] = s => ShortForm.Of(s.CloseIncident(Id, "s", "d", 30)),
        ["WinQuote"] = s => ShortForm.Of(s.WinQuote(Id, "s", "d")),
        ["CloseQuote"] = s => ShortForm.Of(s.CloseQuote(Id, "s", "d")),
        ["ConvertQuoteToSalesOrder"] = s => ShortForm.Of(s.ConvertQuoteToSalesOrder(Id)),
        ["FulfillSalesOrder"] = s => ShortForm.Of(s.FulfillSalesOrder(Id, "s", "d")),
        ["CancelSalesOrder"] = s => ShortForm.Of(s.CancelSalesOrder(Id, "s", "d")),
        ["ConvertSalesOrderToInvoice"] = s => ShortForm.Of(s.ConvertSalesOrderToInvoice(Id)),
        ["CalculateOpportunityPrice"] = s => ShortForm.Of(s.CalculateOpportunityPrice(Id)),
        ["CalculateQuotePrice"] = s => ShortForm.Of(s.CalculateQuotePrice(Id)),
    };

    private static JsonObject Converted => new() { ["salesorderid"] = OtherId, ["invoiceid"] = OtherId };

    // The URL and payload of each short form, the same whether it is sent or built for a batch.
    public static TheoryData<string, string, string> ShortFormRequests => new()
    {
        { "QualifyLead", "leads({0})/Microsoft.Dynamics.CRM.QualifyLead",
            """{"CreateAccount":true,"CreateContact":true,"CreateOpportunity":true,"Status":3}""" },
        { "WinOpportunity", "WinOpportunity",
            """{"OpportunityClose":{"subject":"s","actualrevenue":100,"actualend":"2026-11-20T00:00:00Z","description":"d","opportunityid@odata.bind":"/opportunities({0})"},"Status":3}""" },
        { "LoseOpportunity", "LoseOpportunity",
            """{"OpportunityClose":{"subject":"s","actualend":"2026-11-20T00:00:00Z","description":"d","opportunityid@odata.bind":"/opportunities({0})"},"Status":4}""" },
        { "CloseIncident", "CloseIncident",
            """{"IncidentResolution":{"subject":"s","description":"d","timespent":30,"incidentid@odata.bind":"/incidents({0})"},"Status":5}""" },
        { "WinQuote", "WinQuote",
            """{"QuoteClose":{"subject":"s","description":"d","quoteid@odata.bind":"/quotes({0})"},"Status":4}""" },
        { "CloseQuote", "CloseQuote",
            """{"QuoteClose":{"subject":"s","description":"d","quoteid@odata.bind":"/quotes({0})"},"Status":6}""" },
        { "ConvertQuoteToSalesOrder", "ConvertQuoteToSalesOrder",
            """{"QuoteId":"{0}","ColumnSet":{"AllColumns":true}}""" },
        { "FulfillSalesOrder", "salesorders/Microsoft.Dynamics.CRM.FulfillSalesOrder",
            """{"OrderClose":{"@odata.type":"Microsoft.Dynamics.CRM.orderclose","subject":"s","description":"d","salesorderid@odata.bind":"/salesorders({0})"},"Status":100001}""" },
        { "CancelSalesOrder", "CancelSalesOrder",
            """{"OrderClose":{"@odata.type":"Microsoft.Dynamics.CRM.orderclose","subject":"s","description":"d","salesorderid@odata.bind":"/salesorders({0})"},"Status":4}""" },
        { "ConvertSalesOrderToInvoice", "ConvertSalesOrderToInvoice",
            """{"SalesOrderId":"{0}","ColumnSet":{"AllColumns":true}}""" },
        { "CalculateOpportunityPrice", "CalculatePrice",
            """{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.opportunity","opportunityid":"{0}"}}""" },
        { "CalculateQuotePrice", "CalculatePrice",
            """{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.quote","quoteid":"{0}"}}""" },
    };

    [Theory]
    [MemberData(nameof(ShortFormRequests))]
    public async Task EachShortForm_PostsTheActionAndParametersDataverseReads(string action, string url, string payload)
    {
        var (sales, transport) = Create(Converted);

        await ShortForms[action](sales).ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(url.Replace("{0}", Id.ToString()), request.Url);
        Assert.Equal(payload.Replace("{0}", Id.ToString()), request.Payload!.ToJsonString());
        Assert.Equal(ShortFormHeaders(action), request.Headers);
    }

    // The headers of each short form, sent or built for a batch. Only the conversions have one: it asks for the table
    // of a polymorphic lookup, such as the customer of the created order (#178).
    private const string LookupAnnotations = "odata.include-annotations=\"Microsoft.Dynamics.CRM.lookuplogicalname\"";

    private static Dictionary<string, string> ShortFormHeaders(string action)
        => action is "ConvertQuoteToSalesOrder" or "ConvertSalesOrderToInvoice" ? new() { ["Prefer"] = LookupAnnotations } : [];

    private sealed class RecordingSalesClient(IDataverseClient dataverse) : SalesClient(dataverse)
    {
        public List<string> Calls { get; } = [];

        private T Record<T>(string name, T result) { Calls.Add(name); return result; }

        public override SalesAction<QualifyLeadResponse> QualifyLead(Guid leadId, QualifyLeadRequest request)
            => Record("QualifyLead", base.QualifyLead(leadId, request));
        public override SalesAction WinOpportunity(WinOpportunityRequest request)
            => Record("WinOpportunity", base.WinOpportunity(request));
        public override SalesAction LoseOpportunity(LoseOpportunityRequest request)
            => Record("LoseOpportunity", base.LoseOpportunity(request));
        public override SalesAction CloseIncident(CloseIncidentRequest request)
            => Record("CloseIncident", base.CloseIncident(request));
        public override SalesAction WinQuote(WinQuoteRequest request)
            => Record("WinQuote", base.WinQuote(request));
        public override SalesAction CloseQuote(CloseQuoteRequest request)
            => Record("CloseQuote", base.CloseQuote(request));
        public override SalesAction<SalesOrder> ConvertQuoteToSalesOrder(ConvertQuoteToSalesOrderRequest request)
            => Record("ConvertQuoteToSalesOrder", base.ConvertQuoteToSalesOrder(request));
        public override SalesAction FulfillSalesOrder(FulfillSalesOrderRequest request)
            => Record("FulfillSalesOrder", base.FulfillSalesOrder(request));
        public override SalesAction CancelSalesOrder(CancelSalesOrderRequest request)
            => Record("CancelSalesOrder", base.CancelSalesOrder(request));
        public override SalesAction<Invoice> ConvertSalesOrderToInvoice(ConvertSalesOrderToInvoiceRequest request)
            => Record("ConvertSalesOrderToInvoice", base.ConvertSalesOrderToInvoice(request));
        public override SalesAction CalculatePrice(CalculatePriceRequest request)
            => Record("CalculatePrice", base.CalculatePrice(request));
    }

    [Theory]
    [InlineData("QualifyLead", "QualifyLead")]
    [InlineData("WinOpportunity", "WinOpportunity")]
    [InlineData("LoseOpportunity", "LoseOpportunity")]
    [InlineData("CloseIncident", "CloseIncident")]
    [InlineData("WinQuote", "WinQuote")]
    [InlineData("CloseQuote", "CloseQuote")]
    [InlineData("ConvertQuoteToSalesOrder", "ConvertQuoteToSalesOrder")]
    [InlineData("FulfillSalesOrder", "FulfillSalesOrder")]
    [InlineData("CancelSalesOrder", "CancelSalesOrder")]
    [InlineData("ConvertSalesOrderToInvoice", "ConvertSalesOrderToInvoice")]
    [InlineData("CalculateOpportunityPrice", "CalculatePrice")]
    [InlineData("CalculateQuotePrice", "CalculatePrice")]
    public async Task EachShortForm_CallsTheRequestOverload_SoAnOverrideChangesBoth(string action, string overload)
    {
        var transport = new FakeTransport { Response = Converted };
        var sales = new RecordingSalesClient(new DataverseClient(transport));

        await ShortForms[action](sales).ExecuteAsync(Ct);

        Assert.Equal([overload], sales.Calls);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task ShortForms_DefaultTheSubject_AndAnOpportunityCloseDateToNow()
    {
        var (sales, transport) = Create(Converted);
        var before = DateTime.UtcNow;

        await sales.WinOpportunity(Id, 100m).ExecuteAsync(Ct);
        await sales.LoseOpportunity(Id).ExecuteAsync(Ct);
        await sales.CloseIncident(Id).ExecuteAsync(Ct);
        await sales.WinQuote(Id).ExecuteAsync(Ct);
        await sales.CloseQuote(Id).ExecuteAsync(Ct);
        await sales.FulfillSalesOrder(Id).ExecuteAsync(Ct);
        await sales.CancelSalesOrder(Id).ExecuteAsync(Ct);
        var after = DateTime.UtcNow;

        var closes = transport.Requests.Select(r => r.Payload!.Single(p => p.Key != "Status").Value!.AsObject()).ToList();
        Assert.Equal(
            ["Opportunity Won", "Opportunity Lost", "Case Resolved", "Quote Won", "Quote Closed", "Order Fulfilled", "Order Canceled"],
            closes.Select(c => (string?)c["subject"]));
        Assert.All(closes, c => Assert.False(c.ContainsKey("description")));
        foreach (var opportunityClose in closes.Take(2))
        {
            var actualEnd = opportunityClose["actualend"]!.GetValue<DateTime>().ToUniversalTime();
            Assert.InRange(actualEnd, before.AddSeconds(-1), after.AddSeconds(1));
        }
    }

    // ───────────────────────── Quotes ─────────────────────────

    [Fact]
    public async Task WinQuote_PostsTheCloseRecordBoundToTheQuote()
    {
        var (sales, transport) = Create();

        await sales.WinQuote(Id, description: "Signed").ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("WinQuote", request.Url);
        Assert.Equal(4, request.Payload!["Status"]!.GetValue<int>());
        Assert.Equal($"/quotes({Id})", (string?)request.Payload["QuoteClose"]!["quoteid@odata.bind"]);
        Assert.Equal("Quote Won", (string?)request.Payload["QuoteClose"]!["subject"]);
        Assert.Equal("Signed", (string?)request.Payload["QuoteClose"]!["description"]);
    }

    [Theory]
    [InlineData(QuoteStatus.Canceled, 6)]
    [InlineData(QuoteStatus.Lost, 5)]
    [InlineData(QuoteStatus.Revised, 7)]
    public async Task CloseQuote_SendsTheStatusReason(QuoteStatus status, int expected)
    {
        var (sales, transport) = Create();

        await sales.CloseQuote(Id, status: status).ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("CloseQuote", request.Url);
        Assert.Equal(expected, request.Payload!["Status"]!.GetValue<int>());
        Assert.Equal($"/quotes({Id})", (string?)request.Payload["QuoteClose"]!["quoteid@odata.bind"]);
    }

    [Fact]
    public async Task ConvertQuoteToSalesOrder_ReturnsTheOrderAsAModel()
    {
        var (sales, transport) = Create(new JsonObject
        {
            ["salesorderid"] = OtherId,
            ["name"] = "Order",
            ["ordernumber"] = "ORD-1",
            ["statecode"] = 0,
            ["statuscode"] = 1,
            ["_quoteid_value"] = Id
        });

        var order = await sales.ConvertQuoteToSalesOrder(Id).ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("ConvertQuoteToSalesOrder", request.Url);
        Assert.Equal(Id, request.Payload!["QuoteId"]!.GetValue<Guid>());
        Assert.True(request.Payload["ColumnSet"]!["AllColumns"]!.GetValue<bool>());
        Assert.False(request.Payload.ContainsKey("QuoteCloseStatus"));

        Assert.Equal(OtherId, order.SalesOrderId);
        Assert.Equal("ORD-1", order.OrderNumber);
        Assert.Equal(SalesOrderStatus.New, order.StatusCode);
        Assert.Equal(Id, order.QuoteId);
    }

    [Fact]
    public async Task ConvertQuoteToSalesOrder_WithTheRequest_SendsTheCloseParameters()
    {
        var (sales, transport) = Create(new JsonObject { ["salesorderid"] = OtherId, ["name"] = "Order" });

        await sales.ConvertQuoteToSalesOrder(new ConvertQuoteToSalesOrderRequest
        {
            QuoteId = Id,
            ColumnSet = new ColumnSetPayload { AllColumns = false, Columns = ["name"] },
            QuoteCloseStatus = (int)QuoteStatus.Won,
            QuoteCloseSubject = "Converted"
        }).ExecuteAsync(Ct);

        var payload = Assert.Single(transport.Requests).Payload!;
        Assert.Equal(4, payload["QuoteCloseStatus"]!.GetValue<int>());
        Assert.Equal("Converted", (string?)payload["QuoteCloseSubject"]);
        Assert.Equal(["name"], payload["ColumnSet"]!["Columns"]!.AsArray().Select(c => (string?)c));
        Assert.False(payload.ContainsKey("QuoteCloseDate"));
    }

    // ───────────────────────── Orders ─────────────────────────

    [Fact]
    public async Task FulfillSalesOrder_PostsToTheActionBoundToTheCollection()
    {
        var (sales, transport) = Create();

        await sales.FulfillSalesOrder(Id).ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("salesorders/Microsoft.Dynamics.CRM.FulfillSalesOrder", request.Url);
        Assert.Equal(100001, request.Payload!["Status"]!.GetValue<int>());
        Assert.Equal($"/salesorders({Id})", (string?)request.Payload["OrderClose"]!["salesorderid@odata.bind"]);
    }

    [Fact]
    public async Task CancelSalesOrder_SendsTheCloseRecordWithItsType()
    {
        var (sales, transport) = Create();

        await sales.CancelSalesOrder(Id, description: "Withdrawn").ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("CancelSalesOrder", request.Url);
        Assert.Equal(4, request.Payload!["Status"]!.GetValue<int>());

        // The parameter is declared as any record, so Dataverse needs the type to read it.
        var close = request.Payload["OrderClose"]!;
        Assert.Equal("Microsoft.Dynamics.CRM.orderclose", (string?)close["@odata.type"]);
        Assert.Equal($"/salesorders({Id})", (string?)close["salesorderid@odata.bind"]);
        Assert.Equal("Withdrawn", (string?)close["description"]);
    }

    [Fact]
    public async Task ConvertSalesOrderToInvoice_ReturnsTheInvoiceAsAModel()
    {
        var (sales, transport) = Create(new JsonObject
        {
            ["invoiceid"] = OtherId,
            ["invoicenumber"] = "INV-1",
            ["statecode"] = 0,
            ["duedate"] = "2026-12-31",
            ["_salesorderid_value"] = Id
        });

        var invoice = await sales.ConvertSalesOrderToInvoice(Id, columns: ["invoicenumber", "duedate"]).ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("ConvertSalesOrderToInvoice", request.Url);
        Assert.Equal(Id, request.Payload!["SalesOrderId"]!.GetValue<Guid>());
        Assert.False(request.Payload["ColumnSet"]!["AllColumns"]!.GetValue<bool>());

        Assert.Equal(OtherId, invoice.InvoiceId);
        Assert.Equal("INV-1", invoice.InvoiceNumber);
        Assert.Equal(new DateOnly(2026, 12, 31), invoice.DueDate);
        Assert.Equal(Id, invoice.SalesOrderId);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Conversions_ThatReturnNoRecord_Throw_NamingTheAction(bool noBody)
    {
        // Until #181 a response without the created record was returned as a blank model with an empty ID.
        var (sales, transport) = Create();
        transport.NoBody = noBody;

        var toOrder = await Assert.ThrowsAsync<JsonException>(() => sales.ConvertQuoteToSalesOrder(Id).ExecuteAsync(Ct));
        var toInvoice = await Assert.ThrowsAsync<JsonException>(() => sales.ConvertSalesOrderToInvoice(Id).ExecuteAsync(Ct));

        Assert.Equal("The response of 'ConvertQuoteToSalesOrder' cannot be read as SalesOrder: it holds no record.", toOrder.Message);
        Assert.Equal("The response of 'ConvertSalesOrderToInvoice' cannot be read as Invoice: it holds no record.", toInvoice.Message);
    }

    // ───────────────────────── Prices ─────────────────────────

    [Fact]
    public async Task CalculatePrice_ShortForms_PostTheRecordToTheUnboundAction()
    {
        // The shape Dataverse accepted on 2026-12-03 (#180).
        var (sales, transport) = Create();

        await sales.CalculateOpportunityPrice(Id).ExecuteAsync(Ct);
        await sales.CalculateQuotePrice(OtherId).ExecuteAsync(Ct);

        Assert.All(transport.Requests, r => Assert.Equal(HttpMethod.Post, r.Method));
        Assert.Equal(["CalculatePrice", "CalculatePrice"], transport.Requests.Select(r => r.Url));
        Assert.Equal(
            $$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.opportunity","opportunityid":"{{{Id}}}"}}""",
            transport.Requests[0].Payload!.ToJsonString());
        Assert.Equal(
            $$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.quote","quoteid":"{{{OtherId}}}"}}""",
            transport.Requests[1].Payload!.ToJsonString());
    }

    [Fact]
    public async Task CalculatePrice_NamesAnyRecord_AndTheParentOfALine()
    {
        var (sales, transport) = Create();

        await sales.CalculatePrice(new CalculatePriceRequest { Target = DataverseReference.To<Invoice>(Id) }).ExecuteAsync(Ct);
        await sales.CalculatePrice(new CalculatePriceRequest { Target = DataverseReference.To<SalesOrderDetail>(OtherId), ParentId = Id }).ExecuteAsync(Ct);

        Assert.Equal(
            $$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.invoice","invoiceid":"{{{Id}}}"}}""",
            transport.Requests[0].Payload!.ToJsonString());
        Assert.Equal(
            $$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.salesorderdetail","salesorderdetailid":"{{{OtherId}}}"},"ParentId":"{{{Id}}}"}""",
            transport.Requests[1].Payload!.ToJsonString());
    }

    // ───────────────────────── Request overloads ─────────────────────────

    [Fact]
    public async Task QualifyLead_WithTheRequest_SendsTheParametersTheShortFormLacks()
    {
        var (sales, transport) = Create();

        await sales.QualifyLead(Id, new QualifyLeadRequest
        {
            CreateOpportunity = true,
            Status = (int)LeadStatus.Qualified,
            OpportunityCustomerId = DataverseReference.To<Account>(OtherId),
            OpportunityCurrencyId = new DataverseReference("transactioncurrency", OtherId),
            ProcessInstanceId = new DataverseReference("leadtoopportunitysalesprocess", Id)
        }).ExecuteAsync(Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal($"leads({Id})/Microsoft.Dynamics.CRM.QualifyLead", request.Url);

        // Each record is named by its table and primary key, the key read from the metadata (#196).
        Assert.Equal(
            $$$"""{"@odata.type":"Microsoft.Dynamics.CRM.account","accountid":"{{{OtherId}}}"}""",
            request.Payload!["OpportunityCustomerId"]!.ToJsonString());
        Assert.Equal(
            $$$"""{"@odata.type":"Microsoft.Dynamics.CRM.transactioncurrency","transactioncurrencyid":"{{{OtherId}}}"}""",
            request.Payload["OpportunityCurrencyId"]!.ToJsonString());
        Assert.Equal(
            $$$"""{"@odata.type":"Microsoft.Dynamics.CRM.leadtoopportunitysalesprocess","businessprocessflowinstanceid":"{{{Id}}}"}""",
            request.Payload["ProcessInstanceId"]!.ToJsonString());
        Assert.False(request.Payload["CreateAccount"]!.GetValue<bool>());
        Assert.False(request.Payload.ContainsKey("SourceCampaignId"));
    }

    [Fact]
    public async Task ShortForms_SendWhatTheRequestFormsSend()
    {
        var (sales, transport) = Create();
        var close = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);

        await sales.LoseOpportunity(Id, "s", close, "d", OpportunityStatus.OutSold).ExecuteAsync(Ct);
        await sales.LoseOpportunity(new LoseOpportunityRequest
        {
            OpportunityClose = new OpportunityCloseRecord { Subject = "s", ActualEnd = close, Description = "d", OpportunityId = Id },
            Status = 5
        }).ExecuteAsync(Ct);
        await sales.CloseIncident(Id, "s", "d", 30, IncidentStatus.InformationProvided).ExecuteAsync(Ct);
        await sales.CloseIncident(new CloseIncidentRequest
        {
            IncidentResolution = new IncidentResolutionRecord { Subject = "s", Description = "d", TimeSpent = 30, IncidentId = Id },
            Status = 1000
        }).ExecuteAsync(Ct);

        var sent = transport.Requests.Select(r => r.Url + " " + r.Payload!.ToJsonString()).ToList();
        Assert.Equal(sent[1], sent[0]);
        Assert.Equal(sent[3], sent[2]);
    }

    [Fact]
    public void NullRequests_AreRejected_WhenTheActionIsBuilt()
    {
        var (sales, transport) = Create();

        Assert.Throws<ArgumentNullException>(() => sales.QualifyLead(Id, (QualifyLeadRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.WinOpportunity((WinOpportunityRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.LoseOpportunity((LoseOpportunityRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.CalculatePrice(null!));
        Assert.Throws<ArgumentNullException>(() => sales.CloseIncident((CloseIncidentRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.WinQuote((WinQuoteRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.CloseQuote((CloseQuoteRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.ConvertQuoteToSalesOrder((ConvertQuoteToSalesOrderRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.FulfillSalesOrder((FulfillSalesOrderRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.CancelSalesOrder((CancelSalesOrderRequest)null!));
        Assert.Throws<ArgumentNullException>(() => sales.ConvertSalesOrderToInvoice((ConvertSalesOrderToInvoiceRequest)null!));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public void ARequestWithAReferenceWithoutItsTable_ThrowsWhenTheActionIsBuilt()
    {
        // A lookup read without the lookuplogicalname annotation has no table, and cannot name a record.
        var (sales, transport) = Create();
        var readWithoutItsTable = new BatchOperationResult(1, HttpStatusCode.OK, $$"""{"salesorderid":"{{Id}}","_customerid_value":"{{OtherId}}"}""")
            .GetEntity<SalesOrder>()!.CustomerId!;
        Assert.Null(readWithoutItsTable.LogicalName);

        var ex = Assert.Throws<ArgumentException>(() => sales.CalculatePrice(new CalculatePriceRequest { Target = readWithoutItsTable }));

        Assert.Contains("'Target' has no table", ex.Message);
        Assert.Empty(transport.Requests);
        Assert.Empty(transport.MetadataReads);
    }

    // ───────────────────────── Overriding an action ─────────────────────────

    private sealed class CampaignSalesClient(IDataverseClient dataverse, Guid campaignId) : SalesClient(dataverse)
    {
        public override SalesAction<QualifyLeadResponse> QualifyLead(Guid leadId, QualifyLeadRequest request)
        {
            request.SourceCampaignId = new DataverseReference("campaign", campaignId);
            return base.QualifyLead(leadId, request);
        }
    }

    [Fact]
    public async Task OverridingTheRequestOverload_AlsoChangesTheShortForm()
    {
        var transport = new FakeTransport();
        SalesClient sales = new CampaignSalesClient(new DataverseClient(transport), OtherId);

        await sales.QualifyLead(Id, createContact: false).ExecuteAsync(Ct);

        var payload = Assert.Single(transport.Requests).Payload!;
        Assert.Equal(OtherId, payload["SourceCampaignId"]!["campaignid"]!.GetValue<Guid>());
        Assert.False(payload["CreateContact"]!.GetValue<bool>());
    }

    [Fact]
    public async Task AnOverrideOfTheRequestForm_AlsoChangesTheBatchedRequest()
    {
        var transport = new FakeTransport();
        SalesClient sales = new CampaignSalesClient(new DataverseClient(transport), OtherId);

        var request = await sales.QualifyLead(Id).ToRequestAsync(Ct);

        Assert.Equal(OtherId, request.Payload!["SourceCampaignId"]!["campaignid"]!.GetValue<Guid>());
        Assert.Empty(transport.Requests);
    }

    // ───────────────────────── In a batch (#384) ─────────────────────────

    [Theory]
    [MemberData(nameof(ShortFormRequests))]
    public async Task EachShortForm_ToRequestAsync_BuildsWhatExecuteAsyncSends_AndSendsNothing(string action, string url, string payload)
    {
        var transport = new FakeTransport { BaseUrl = $"https://{Guid.NewGuid():N}.crm.dynamics.com/api/data/v9.2", Response = Converted };
        var sales = new SalesClient(new DataverseClient(transport));

        var request = await ShortForms[action](sales).ToRequestAsync(Ct);

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(url.Replace("{0}", Id.ToString()), request.Url);
        Assert.Equal(payload.Replace("{0}", Id.ToString()), request.Payload!.ToJsonString());
        Assert.Equal(ShortFormHeaders(action), request.Headers);
        Assert.Empty(transport.Requests);

        // A record parameter is written with its table's primary key, read once from the metadata (#196): that is the
        // one request building an action can send, and only CalculatePrice's target is such a parameter here.
        var metadataReads = transport.MetadataReads.Select(Uri.UnescapeDataString);
        string[] expectedReads = action switch
        {
            "CalculateOpportunityPrice" => ["EntityDefinitions(LogicalName='opportunity')?$select=PrimaryIdAttribute"],
            "CalculateQuotePrice" => ["EntityDefinitions(LogicalName='quote')?$select=PrimaryIdAttribute"],
            _ => []
        };
        Assert.Equal(expectedReads, metadataReads);
    }

    [Fact]
    public async Task Conversions_ToRequestAsync_CarryThePreferHeaderOfTheDirectCall()
    {
        // The header asks for the table of a polymorphic lookup, such as the customer of the created order (#178).
        var (sales, transport) = Create(Converted);

        var toOrder = await sales.ConvertQuoteToSalesOrder(Id).ToRequestAsync(Ct);
        var toInvoice = await sales.ConvertSalesOrderToInvoice(Id).ToRequestAsync(Ct);
        var qualify = await sales.QualifyLead(Id).ToRequestAsync(Ct);
        await sales.ConvertQuoteToSalesOrder(Id).ExecuteAsync(Ct);
        await sales.ConvertSalesOrderToInvoice(Id).ExecuteAsync(Ct);
        await sales.QualifyLead(Id).ExecuteAsync(Ct);

        Assert.Equal(LookupAnnotations, toOrder.Headers["Prefer"]);
        Assert.Equal(LookupAnnotations, toInvoice.Headers["Prefer"]);
        Assert.Equal(LookupAnnotations, transport.Requests[0].Headers["Prefer"]);
        Assert.Equal(LookupAnnotations, transport.Requests[1].Headers["Prefer"]);
        Assert.Empty(qualify.Headers);
        Assert.Empty(transport.Requests[2].Headers);
    }

    [Fact]
    public void ABatchedConversion_IsReadWithGetEntity_WithTheTableOfItsCustomer()
    {
        var body = new JsonObject
        {
            ["@odata.context"] = "https://org.crm.dynamics.com/api/data/v9.2/$metadata#salesorders/$entity",
            ["salesorderid"] = OtherId,
            ["ordernumber"] = "ORD-1",
            ["_quoteid_value"] = Id,
            ["_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname"] = "account",
            ["_customerid_value"] = Id
        };

        var order = new BatchOperationResult(2, HttpStatusCode.OK, body.ToJsonString()).GetEntity<SalesOrder>();

        Assert.NotNull(order);
        Assert.Equal(OtherId, order.SalesOrderId);
        Assert.Equal("ORD-1", order.OrderNumber);
        Assert.Equal(Id, order.QuoteId);
        Assert.Equal(new DataverseReference("account", Id), order.CustomerId);
    }

    [Fact]
    public async Task ASalesAction_IsSingleUse_AsTheBuilderItWraps()
    {
        var (sales, transport) = Create(Converted);

        var sent = sales.CloseIncident(Id);
        await sent.ExecuteAsync(Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => sent.ExecuteAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sent.ToRequestAsync(Ct));

        var built = sales.ConvertQuoteToSalesOrder(Id);
        await built.ToRequestAsync(Ct);
        await Assert.ThrowsAsync<InvalidOperationException>(() => built.ToRequestAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => built.ExecuteAsync(Ct));

        // Only the first call sent anything.
        Assert.Equal(["CloseIncident"], transport.Requests.Select(r => r.Url));
    }

    [Fact]
    public async Task ASalesAction_WhoseSendFailed_IsUsed_SoARetryBuildsItAgain()
    {
        // The builder is marked as used before it sends, so the action whose send failed cannot be sent again.
        var (sales, transport) = Create(Converted);
        transport.Failure = new HttpRequestException("The connection was reset.");
        var failed = sales.CloseIncident(Id);
        var failedWithResponse = sales.ConvertQuoteToSalesOrder(Id);

        await Assert.ThrowsAsync<HttpRequestException>(() => failed.ExecuteAsync(Ct));
        await Assert.ThrowsAsync<HttpRequestException>(() => failedWithResponse.ExecuteAsync(Ct));
        transport.Failure = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => failed.ExecuteAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => failedWithResponse.ExecuteAsync(Ct));
        Assert.Empty(transport.Requests);

        // The retry is the SalesClient call again.
        await sales.CloseIncident(Id).ExecuteAsync(Ct);
        await sales.ConvertQuoteToSalesOrder(Id).ExecuteAsync(Ct);

        Assert.Equal(["CloseIncident", "ConvertQuoteToSalesOrder"], transport.Requests.Select(r => r.Url));
    }
}
