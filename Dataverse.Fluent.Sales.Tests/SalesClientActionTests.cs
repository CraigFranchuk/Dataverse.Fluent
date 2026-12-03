using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent;
using Dataverse.Fluent.Sales.Actions;
using Dataverse.Fluent.Sales.Entities;

namespace Dataverse.Fluent.Sales.Tests;

/// <summary>
/// The quote and order actions, the overloads that take an action's request object, and overriding an action.
/// The request shapes are the ones the integration tests run against a live environment.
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
        public string BaseUrl => "https://org.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];
        public List<string> MetadataReads { get; } = [];
        public JsonObject Response { get; set; } = [];
        public bool NoBody { get; set; }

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

    private static readonly Dictionary<string, Func<SalesClient, Task>> ShortForms = new()
    {
        ["QualifyLead"] = s => s.QualifyLeadAsync(Id, ct: Ct),
        ["WinOpportunity"] = s => s.WinOpportunityAsync(Id, 100m, "s", CloseDate, "d", ct: Ct),
        ["LoseOpportunity"] = s => s.LoseOpportunityAsync(Id, "s", CloseDate, "d", ct: Ct),
        ["CloseIncident"] = s => s.CloseIncidentAsync(Id, "s", "d", 30, ct: Ct),
        ["WinQuote"] = s => s.WinQuoteAsync(Id, "s", "d", ct: Ct),
        ["CloseQuote"] = s => s.CloseQuoteAsync(Id, "s", "d", ct: Ct),
        ["ConvertQuoteToSalesOrder"] = s => s.ConvertQuoteToSalesOrderAsync(Id, ct: Ct),
        ["FulfillSalesOrder"] = s => s.FulfillSalesOrderAsync(Id, "s", "d", ct: Ct),
        ["CancelSalesOrder"] = s => s.CancelSalesOrderAsync(Id, "s", "d", ct: Ct),
        ["ConvertSalesOrderToInvoice"] = s => s.ConvertSalesOrderToInvoiceAsync(Id, ct: Ct),
        ["CalculateOpportunityPrice"] = s => s.CalculateOpportunityPriceAsync(Id, Ct),
        ["CalculateQuotePrice"] = s => s.CalculateQuotePriceAsync(Id, Ct),
    };

    private static JsonObject Converted => new() { ["salesorderid"] = OtherId, ["invoiceid"] = OtherId };

    [Theory]
    [InlineData("QualifyLead", "leads({0})/Microsoft.Dynamics.CRM.QualifyLead",
        """{"CreateAccount":true,"CreateContact":true,"CreateOpportunity":true,"Status":3}""")]
    [InlineData("WinOpportunity", "WinOpportunity",
        """{"OpportunityClose":{"subject":"s","actualrevenue":100,"actualend":"2026-11-20T00:00:00Z","description":"d","opportunityid@odata.bind":"/opportunities({0})"},"Status":3}""")]
    [InlineData("LoseOpportunity", "LoseOpportunity",
        """{"OpportunityClose":{"subject":"s","actualend":"2026-11-20T00:00:00Z","description":"d","opportunityid@odata.bind":"/opportunities({0})"},"Status":4}""")]
    [InlineData("CloseIncident", "CloseIncident",
        """{"IncidentResolution":{"subject":"s","description":"d","timespent":30,"incidentid@odata.bind":"/incidents({0})"},"Status":5}""")]
    [InlineData("WinQuote", "WinQuote",
        """{"QuoteClose":{"subject":"s","description":"d","quoteid@odata.bind":"/quotes({0})"},"Status":4}""")]
    [InlineData("CloseQuote", "CloseQuote",
        """{"QuoteClose":{"subject":"s","description":"d","quoteid@odata.bind":"/quotes({0})"},"Status":6}""")]
    [InlineData("ConvertQuoteToSalesOrder", "ConvertQuoteToSalesOrder",
        """{"QuoteId":"{0}","ColumnSet":{"AllColumns":true}}""")]
    [InlineData("FulfillSalesOrder", "salesorders/Microsoft.Dynamics.CRM.FulfillSalesOrder",
        """{"OrderClose":{"@odata.type":"Microsoft.Dynamics.CRM.orderclose","subject":"s","description":"d","salesorderid@odata.bind":"/salesorders({0})"},"Status":100001}""")]
    [InlineData("CancelSalesOrder", "CancelSalesOrder",
        """{"OrderClose":{"@odata.type":"Microsoft.Dynamics.CRM.orderclose","subject":"s","description":"d","salesorderid@odata.bind":"/salesorders({0})"},"Status":4}""")]
    [InlineData("ConvertSalesOrderToInvoice", "ConvertSalesOrderToInvoice",
        """{"SalesOrderId":"{0}","ColumnSet":{"AllColumns":true}}""")]
    [InlineData("CalculateOpportunityPrice", "CalculatePrice",
        """{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.opportunity","opportunityid":"{0}"}}""")]
    [InlineData("CalculateQuotePrice", "CalculatePrice",
        """{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.quote","quoteid":"{0}"}}""")]
    public async Task EachShortForm_PostsTheActionAndParametersDataverseReads(string action, string url, string payload)
    {
        var (sales, transport) = Create(Converted);

        await ShortForms[action](sales);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal(url.Replace("{0}", Id.ToString()), request.Url);
        Assert.Equal(payload.Replace("{0}", Id.ToString()), request.Payload!.ToJsonString());
    }

    private sealed class RecordingSalesClient(IDataverseClient dataverse) : SalesClient(dataverse)
    {
        public List<string> Calls { get; } = [];

        private T Record<T>(string name, T result) { Calls.Add(name); return result; }

        public override Task<QualifyLeadResponse> QualifyLeadAsync(Guid leadId, QualifyLeadRequest request, CancellationToken ct = default)
            => Record("QualifyLead", base.QualifyLeadAsync(leadId, request, ct));
        public override Task WinOpportunityAsync(WinOpportunityRequest request, CancellationToken ct = default)
            => Record("WinOpportunity", base.WinOpportunityAsync(request, ct));
        public override Task LoseOpportunityAsync(LoseOpportunityRequest request, CancellationToken ct = default)
            => Record("LoseOpportunity", base.LoseOpportunityAsync(request, ct));
        public override Task CloseIncidentAsync(CloseIncidentRequest request, CancellationToken ct = default)
            => Record("CloseIncident", base.CloseIncidentAsync(request, ct));
        public override Task WinQuoteAsync(WinQuoteRequest request, CancellationToken ct = default)
            => Record("WinQuote", base.WinQuoteAsync(request, ct));
        public override Task CloseQuoteAsync(CloseQuoteRequest request, CancellationToken ct = default)
            => Record("CloseQuote", base.CloseQuoteAsync(request, ct));
        public override Task<SalesOrder> ConvertQuoteToSalesOrderAsync(ConvertQuoteToSalesOrderRequest request, CancellationToken ct = default)
            => Record("ConvertQuoteToSalesOrder", base.ConvertQuoteToSalesOrderAsync(request, ct));
        public override Task FulfillSalesOrderAsync(FulfillSalesOrderRequest request, CancellationToken ct = default)
            => Record("FulfillSalesOrder", base.FulfillSalesOrderAsync(request, ct));
        public override Task CancelSalesOrderAsync(CancelSalesOrderRequest request, CancellationToken ct = default)
            => Record("CancelSalesOrder", base.CancelSalesOrderAsync(request, ct));
        public override Task<Invoice> ConvertSalesOrderToInvoiceAsync(ConvertSalesOrderToInvoiceRequest request, CancellationToken ct = default)
            => Record("ConvertSalesOrderToInvoice", base.ConvertSalesOrderToInvoiceAsync(request, ct));
        public override Task CalculatePriceAsync(CalculatePriceRequest request, CancellationToken ct = default)
            => Record("CalculatePrice", base.CalculatePriceAsync(request, ct));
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

        await ShortForms[action](sales);

        Assert.Equal([overload], sales.Calls);
        Assert.Single(transport.Requests);
    }

    [Fact]
    public async Task ShortForms_DefaultTheSubject_AndAnOpportunityCloseDateToNow()
    {
        var (sales, transport) = Create(Converted);
        var before = DateTime.UtcNow;

        await sales.WinOpportunityAsync(Id, 100m, ct: Ct);
        await sales.LoseOpportunityAsync(Id, ct: Ct);
        await sales.CloseIncidentAsync(Id, ct: Ct);
        await sales.WinQuoteAsync(Id, ct: Ct);
        await sales.CloseQuoteAsync(Id, ct: Ct);
        await sales.FulfillSalesOrderAsync(Id, ct: Ct);
        await sales.CancelSalesOrderAsync(Id, ct: Ct);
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
    public async Task WinQuoteAsync_PostsTheCloseRecordBoundToTheQuote()
    {
        var (sales, transport) = Create();

        await sales.WinQuoteAsync(Id, description: "Signed", ct: Ct);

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
    public async Task CloseQuoteAsync_SendsTheStatusReason(QuoteStatus status, int expected)
    {
        var (sales, transport) = Create();

        await sales.CloseQuoteAsync(Id, status: status, ct: Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("CloseQuote", request.Url);
        Assert.Equal(expected, request.Payload!["Status"]!.GetValue<int>());
        Assert.Equal($"/quotes({Id})", (string?)request.Payload["QuoteClose"]!["quoteid@odata.bind"]);
    }

    [Fact]
    public async Task ConvertQuoteToSalesOrderAsync_ReturnsTheOrderAsAModel()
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

        var order = await sales.ConvertQuoteToSalesOrderAsync(Id, ct: Ct);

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
    public async Task ConvertQuoteToSalesOrderAsync_WithTheRequest_SendsTheCloseParameters()
    {
        var (sales, transport) = Create(new JsonObject { ["salesorderid"] = OtherId, ["name"] = "Order" });

        await sales.ConvertQuoteToSalesOrderAsync(new ConvertQuoteToSalesOrderRequest
        {
            QuoteId = Id,
            ColumnSet = new ColumnSetPayload { AllColumns = false, Columns = ["name"] },
            QuoteCloseStatus = (int)QuoteStatus.Won,
            QuoteCloseSubject = "Converted"
        }, Ct);

        var payload = Assert.Single(transport.Requests).Payload!;
        Assert.Equal(4, payload["QuoteCloseStatus"]!.GetValue<int>());
        Assert.Equal("Converted", (string?)payload["QuoteCloseSubject"]);
        Assert.Equal(["name"], payload["ColumnSet"]!["Columns"]!.AsArray().Select(c => (string?)c));
        Assert.False(payload.ContainsKey("QuoteCloseDate"));
    }

    // ───────────────────────── Orders ─────────────────────────

    [Fact]
    public async Task FulfillSalesOrderAsync_PostsToTheActionBoundToTheCollection()
    {
        var (sales, transport) = Create();

        await sales.FulfillSalesOrderAsync(Id, ct: Ct);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("salesorders/Microsoft.Dynamics.CRM.FulfillSalesOrder", request.Url);
        Assert.Equal(100001, request.Payload!["Status"]!.GetValue<int>());
        Assert.Equal($"/salesorders({Id})", (string?)request.Payload["OrderClose"]!["salesorderid@odata.bind"]);
    }

    [Fact]
    public async Task CancelSalesOrderAsync_SendsTheCloseRecordWithItsType()
    {
        var (sales, transport) = Create();

        await sales.CancelSalesOrderAsync(Id, description: "Withdrawn", ct: Ct);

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
    public async Task ConvertSalesOrderToInvoiceAsync_ReturnsTheInvoiceAsAModel()
    {
        var (sales, transport) = Create(new JsonObject
        {
            ["invoiceid"] = OtherId,
            ["invoicenumber"] = "INV-1",
            ["statecode"] = 0,
            ["duedate"] = "2026-12-31",
            ["_salesorderid_value"] = Id
        });

        var invoice = await sales.ConvertSalesOrderToInvoiceAsync(Id, columns: ["invoicenumber", "duedate"], ct: Ct);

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

        var toOrder = await Assert.ThrowsAsync<JsonException>(() => sales.ConvertQuoteToSalesOrderAsync(Id, ct: Ct));
        var toInvoice = await Assert.ThrowsAsync<JsonException>(() => sales.ConvertSalesOrderToInvoiceAsync(Id, ct: Ct));

        Assert.Equal("The response of 'ConvertQuoteToSalesOrder' cannot be read as SalesOrder: it holds no record.", toOrder.Message);
        Assert.Equal("The response of 'ConvertSalesOrderToInvoice' cannot be read as Invoice: it holds no record.", toInvoice.Message);
    }

    // ───────────────────────── Prices ─────────────────────────

    [Fact]
    public async Task CalculatePrice_ShortForms_PostTheRecordToTheUnboundAction()
    {
        // The shape Dataverse accepted on 2026-12-03 (#180).
        var (sales, transport) = Create();

        await sales.CalculateOpportunityPriceAsync(Id, Ct);
        await sales.CalculateQuotePriceAsync(OtherId, Ct);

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
    public async Task CalculatePriceAsync_NamesAnyRecord_AndTheParentOfALine()
    {
        var (sales, transport) = Create();

        await sales.CalculatePriceAsync(new CalculatePriceRequest { Target = DataverseReference.To<Invoice>(Id) }, Ct);
        await sales.CalculatePriceAsync(new CalculatePriceRequest { Target = DataverseReference.To<SalesOrderDetail>(OtherId), ParentId = Id }, Ct);

        Assert.Equal(
            $$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.invoice","invoiceid":"{{{Id}}}"}}""",
            transport.Requests[0].Payload!.ToJsonString());
        Assert.Equal(
            $$$"""{"Target":{"@odata.type":"Microsoft.Dynamics.CRM.salesorderdetail","salesorderdetailid":"{{{OtherId}}}"},"ParentId":"{{{Id}}}"}""",
            transport.Requests[1].Payload!.ToJsonString());
        await Assert.ThrowsAsync<ArgumentNullException>(() => sales.CalculatePriceAsync(null!, Ct));
    }

    // ───────────────────────── Request overloads ─────────────────────────

    [Fact]
    public async Task QualifyLeadAsync_WithTheRequest_SendsTheParametersTheShortFormLacks()
    {
        var (sales, transport) = Create();

        await sales.QualifyLeadAsync(Id, new QualifyLeadRequest
        {
            CreateOpportunity = true,
            Status = (int)LeadStatus.Qualified,
            OpportunityCustomerId = DataverseReference.To<Account>(OtherId),
            OpportunityCurrencyId = new DataverseReference("transactioncurrency", OtherId),
            ProcessInstanceId = new DataverseReference("leadtoopportunitysalesprocess", Id)
        }, Ct);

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

        await sales.LoseOpportunityAsync(Id, "s", close, "d", OpportunityStatus.OutSold, Ct);
        await sales.LoseOpportunityAsync(new LoseOpportunityRequest
        {
            OpportunityClose = new OpportunityCloseRecord { Subject = "s", ActualEnd = close, Description = "d", OpportunityId = Id },
            Status = 5
        }, Ct);
        await sales.CloseIncidentAsync(Id, "s", "d", 30, IncidentStatus.InformationProvided, Ct);
        await sales.CloseIncidentAsync(new CloseIncidentRequest
        {
            IncidentResolution = new IncidentResolutionRecord { Subject = "s", Description = "d", TimeSpent = 30, IncidentId = Id },
            Status = 1000
        }, Ct);

        var sent = transport.Requests.Select(r => r.Url + " " + r.Payload!.ToJsonString()).ToList();
        Assert.Equal(sent[1], sent[0]);
        Assert.Equal(sent[3], sent[2]);
    }

    [Fact]
    public async Task NullRequests_AreRejected()
    {
        var (sales, _) = Create();

        await Assert.ThrowsAsync<ArgumentNullException>(() => sales.QualifyLeadAsync(Id, (QualifyLeadRequest)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sales.WinQuoteAsync((WinQuoteRequest)null!, Ct));
        await Assert.ThrowsAsync<ArgumentNullException>(() => sales.CancelSalesOrderAsync((CancelSalesOrderRequest)null!, Ct));
    }

    // ───────────────────────── Overriding an action ─────────────────────────

    private sealed class CampaignSalesClient(IDataverseClient dataverse, Guid campaignId) : SalesClient(dataverse)
    {
        public override Task<QualifyLeadResponse> QualifyLeadAsync(Guid leadId, QualifyLeadRequest request, CancellationToken ct = default)
        {
            request.SourceCampaignId = new DataverseReference("campaign", campaignId);
            return base.QualifyLeadAsync(leadId, request, ct);
        }
    }

    [Fact]
    public async Task OverridingTheRequestOverload_AlsoChangesTheShortForm()
    {
        var transport = new FakeTransport();
        SalesClient sales = new CampaignSalesClient(new DataverseClient(transport), OtherId);

        await sales.QualifyLeadAsync(Id, createContact: false, ct: Ct);

        var payload = Assert.Single(transport.Requests).Payload!;
        Assert.Equal(OtherId, payload["SourceCampaignId"]!["campaignid"]!.GetValue<Guid>());
        Assert.False(payload["CreateContact"]!.GetValue<bool>());
    }
}
