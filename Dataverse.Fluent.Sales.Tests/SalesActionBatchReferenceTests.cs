using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Sales.Actions;

namespace Dataverse.Fluent.Sales.Tests;

/// <summary>
/// A close record names its record by ID, or by the <see cref="BatchReference"/> of the operation of the same changeset
/// that creates it (#376). Checked 2026-12-10 (CloseIncident, <c>ActionInBatchContractTests</c>): Dataverse resolves
/// <c>"incidentid@odata.bind": "$1"</c> in an action's parameter.
/// </summary>
public class SalesActionBatchReferenceTests
{
    private static readonly Guid Id = Guid.Parse("fa912732-6ad1-f111-a05c-001dd80a6896");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeTransport : IDataverseTransport
    {
        public string BaseUrl => "https://org.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.Empty());
        }
    }

    // A record queued by an earlier operation of a batch, and the client that sends nothing.
    private static (SalesClient Sales, FakeTransport Transport, BatchBuilder Batch, BatchReference Created) Create()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport);
        var batch = client.Batch().Add(new DataverseRequest(HttpMethod.Post, "incidents") { Payload = new JsonObject { ["title"] = "x" } }, out var created);
        return (new SalesClient(client), transport, batch, created);
    }

    // The close records, with the action that takes each, the parameter that holds the record, and its bind.
    public static TheoryData<string> Actions =>
    [
        "CloseIncident", "WinOpportunity", "LoseOpportunity", "WinQuote", "CloseQuote", "FulfillSalesOrder", "CancelSalesOrder"
    ];

    private static SalesAction Build(SalesClient sales, string action, Guid id, BatchReference? reference) => action switch
    {
        "CloseIncident" => sales.CloseIncident(new CloseIncidentRequest
        { IncidentResolution = new IncidentResolutionRecord { Subject = "s", IncidentId = id, IncidentReference = reference }, Status = 5 }),
        "WinOpportunity" => sales.WinOpportunity(new WinOpportunityRequest
        { OpportunityClose = new OpportunityCloseRecord { Subject = "s", OpportunityId = id, OpportunityReference = reference }, Status = 3 }),
        "LoseOpportunity" => sales.LoseOpportunity(new LoseOpportunityRequest
        { OpportunityClose = new OpportunityCloseRecord { Subject = "s", OpportunityId = id, OpportunityReference = reference }, Status = 4 }),
        "WinQuote" => sales.WinQuote(new WinQuoteRequest
        { QuoteClose = new QuoteCloseRecord { Subject = "s", QuoteId = id, QuoteReference = reference }, Status = 4 }),
        "CloseQuote" => sales.CloseQuote(new CloseQuoteRequest
        { QuoteClose = new QuoteCloseRecord { Subject = "s", QuoteId = id, QuoteReference = reference }, Status = 5 }),
        "FulfillSalesOrder" => sales.FulfillSalesOrder(new FulfillSalesOrderRequest
        { OrderClose = new OrderCloseRecord { Subject = "s", SalesOrderId = id, SalesOrderReference = reference }, Status = 4 }),
        "CancelSalesOrder" => sales.CancelSalesOrder(new CancelSalesOrderRequest
        { OrderClose = new OrderCloseRecord { Subject = "s", SalesOrderId = id, SalesOrderReference = reference }, Status = 4 }),
        _ => throw new ArgumentOutOfRangeException(nameof(action))
    };

    // The record parameter and its bind name, and the entity set of the bind, of each action.
    private static (string Record, string Bind, string EntitySet) Shape(string action) => action switch
    {
        "CloseIncident" => ("IncidentResolution", "incidentid@odata.bind", "incidents"),
        "WinOpportunity" or "LoseOpportunity" => ("OpportunityClose", "opportunityid@odata.bind", "opportunities"),
        "WinQuote" or "CloseQuote" => ("QuoteClose", "quoteid@odata.bind", "quotes"),
        _ => ("OrderClose", "salesorderid@odata.bind", "salesorders")
    };

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task ARecordThatExists_IsBoundByItsPath(string action)
    {
        var (sales, _, _, _) = Create();
        var (record, bind, entitySet) = Shape(action);

        var request = await Build(sales, action, Id, reference: null).ToRequestAsync(Ct);

        Assert.Equal($"/{entitySet}({Id})", (string?)request.Payload![record]![bind]);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task ARecordTheChangesetCreates_IsBoundByItsReference_AndJoinsThatChangeset(string action)
    {
        var (sales, transport, batch, created) = Create();
        var (record, bind, _) = Shape(action);

        var request = await Build(sales, action, Guid.Empty, created).ToRequestAsync(Ct);
        batch.Add(request, out var queued);

        Assert.Equal("$1", (string?)request.Payload![record]![bind]);
        Assert.Equal("s", (string?)request.Payload[record]!["subject"]);
        Assert.True(queued.ContentId > created.ContentId);
        Assert.Empty(transport.Requests);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task ARecordTheChangesetCreates_CannotBeSentOnItsOwn(string action)
    {
        var (sales, transport, _, created) = Create();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Build(sales, action, Guid.Empty, created).ExecuteAsync(Ct));

        Assert.Contains("batch reference $1", ex.Message);
        Assert.Empty(transport.Requests);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task ARecordNamedTwiceOrNotAtAll_Throws_WhenTheRequestIsBuilt(string action)
    {
        var (sales, transport, _, created) = Create();

        var both = await Assert.ThrowsAsync<InvalidOperationException>(() => Build(sales, action, Id, created).ToRequestAsync(Ct));
        var neither = await Assert.ThrowsAsync<InvalidOperationException>(() => Build(sales, action, Guid.Empty, reference: null).ToRequestAsync(Ct));

        Assert.Contains("Both", both.Message);
        Assert.Contains("not named", neither.Message);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ARecordTheChangesetCreates_IsRefusedByABatchThatStartedAnotherChangeset()
    {
        var (sales, _, batch, created) = Create();
        batch.NewChangeset();
        var request = await Build(sales, "CloseIncident", Guid.Empty, created).ToRequestAsync(Ct);

        var ex = Assert.Throws<ArgumentException>(() => batch.Add(request));

        Assert.Contains("not an operation in the current changeset", ex.Message);
    }

    [Fact]
    public async Task TheShortFormsOfAnExistingRecord_AreUnchanged()
    {
        var (sales, _, _, _) = Create();

        var request = await sales.CloseIncident(Id, "Fixed").ToRequestAsync(Ct);

        Assert.Equal($"/incidents({Id})", (string?)request.Payload!["IncidentResolution"]!["incidentid@odata.bind"]);
        Assert.Equal("Fixed", (string?)request.Payload["IncidentResolution"]!["subject"]);
    }
}
