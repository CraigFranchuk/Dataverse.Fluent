using System.Text.Json.Nodes;
using Dataverse.Fluent;
using Dataverse.Fluent.IntegrationTests;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Sales;
using Dataverse.Fluent.Sales.Actions;
using Dataverse.Fluent.Sales.Entities;

namespace Dataverse.Fluent.Sales.IntegrationTests;

/// <summary>
/// Integration tests for the <see cref="SalesClient"/> action wrappers. Registration is tested in the unit tests.
/// </summary>
[Collection("Dataverse Integration Tests")]
public class SalesClientTests : IAsyncDisposable
{
    private readonly DataverseTestFixture _fixture;
    private readonly SalesClient _sales;

    private readonly List<Guid> _createdLeadIds = new();
    private readonly List<Guid> _createdAccountIds = new();
    private readonly List<Guid> _createdContactIds = new();
    private readonly List<Guid> _createdOpportunityIds = new();
    private readonly List<Guid> _createdIncidentIds = new();
    private readonly List<Guid> _createdQuoteIds = new();
    private readonly List<Guid> _createdOrderIds = new();
    private readonly List<Guid> _createdInvoiceIds = new();

    public SalesClientTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
        _sales = new SalesClient(_fixture.Client);
    }

    // ───────────────────────── QualifyLead ─────────────────────────

    [Fact]
    public async Task QualifyLead_CreatesAccountContactAndOpportunity()
    {
        var lead = (await _fixture.Client.Entity<Lead>(entitySet: "leads")
            .Set(l => l.Subject, $"Integration Test Lead {Guid.NewGuid():N}")
            .Set(l => l.FirstName, "Test")
            .Set(l => l.LastName, "QualifyLead")
            .Set(l => l.CompanyName, "Test Company")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdLeadIds.Add(lead.LeadId);

        var response = await _sales.QualifyLead(
            lead.LeadId,
            createAccount: true,
            createContact: true,
            createOpportunity: true).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);

        // Track created entities for cleanup
        foreach (var entity in response.CreatedEntities)
        {
            switch (entity.LogicalName)
            {
                case "account": _createdAccountIds.Add(entity.Id); break;
                case "contact": _createdContactIds.Add(entity.Id); break;
                case "opportunity": _createdOpportunityIds.Add(entity.Id); break;
            }
        }

        Assert.Equal(["account", "contact", "opportunity"], response.CreatedEntities.Select(e => e.LogicalName).Order());

        var opportunityId = response.CreatedEntities.Single(e => e.LogicalName == "opportunity").Id;
        var opportunity = await _fixture.Client.Entity<Opportunity>(entitySet: "opportunities")
            .WithId(opportunityId)
            .RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(opportunity);
        Assert.Equal(lead.LeadId, opportunity.OriginatingLeadId);

        var qualified = await _fixture.Client.Entity<Lead>(entitySet: "leads")
            .WithId(lead.LeadId)
            .RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(qualified);
        Assert.Equal(LeadState.Qualified, qualified.StateCode);
        Assert.Equal(LeadStatus.Qualified, qualified.StatusCode);

        // A qualified lead cannot be qualified again (#187). Dataverse's reason depends on the environment: with the
        // lead's business process flow it is "Active stage is not on 'lead' entity" (0x80100002, checked 2026-12-03).
        var ex = await Assert.ThrowsAsync<DataverseException>(() => _sales.QualifyLead(lead.LeadId, createAccount: false, createContact: false).ExecuteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, ex.StatusCode);
    }

    [Fact]
    public async Task QualifyLead_WithAProcessInstance_CarriesItOverToTheOpportunity()
    {
        // A process flow's key is businessprocessflowinstanceid, which ActionRecord got wrong until #196; the record is
        // now named by its entity set, read from the metadata. Dataverse starts the lead's flow when the lead is created.
        var lead = (await _fixture.Client.Entity<Lead>()
            .SetFrom(new Lead { Subject = $"Flow Lead {Guid.NewGuid():N}", LastName = "Flow" })
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;
        _createdLeadIds.Add(lead.LeadId);
        var flows = await _fixture.Client.Query<JsonObject>("leadtoopportunitysalesprocesses")
            .Select("businessprocessflowinstanceid")
            .Where($"_leadid_value eq {lead.LeadId}")
            .GetListAsync(TestContext.Current.CancellationToken);
        if (flows.Count == 0)
            Assert.Skip("The environment does not start the Lead to Opportunity Sales Process for a new lead.");
        var flow = flows[0]["businessprocessflowinstanceid"]!.GetValue<Guid>();

        var response = await _sales.QualifyLead(lead.LeadId, new QualifyLeadRequest
        {
            CreateAccount = false,
            CreateContact = false,
            CreateOpportunity = true,
            Status = (int)LeadStatus.Qualified,
            ProcessInstanceId = new DataverseReference("leadtoopportunitysalesprocess", flow)
        }).ExecuteAsync(TestContext.Current.CancellationToken);
        var created = Assert.Single(response.CreatedEntities);
        _createdOpportunityIds.Add(created.Id);

        using var read = await _fixture.Client.Transport.SendAsync(
            new DataverseRequest(HttpMethod.Get, $"leadtoopportunitysalesprocesses({flow})?$select=_opportunityid_value"), TestContext.Current.CancellationToken);
        Assert.Equal(created.Id, (await read.ReadJsonObjectAsync(TestContext.Current.CancellationToken))["_opportunityid_value"]!.GetValue<Guid>());
    }

    [Fact]
    public async Task QualifyLead_WithACurrencyAndACampaign_SetsThemOnTheOpportunity()
    {
        var currency = (await _fixture.Client.Query<JsonObject>("transactioncurrencies").Select("transactioncurrencyid").Top(1).GetListAsync(TestContext.Current.CancellationToken))
            .Single()["transactioncurrencyid"]!.GetValue<Guid>();
        var campaign = (await _fixture.Client.Entity<JsonObject>(entitySet: "campaigns")
            .Set("name", $"Test Campaign {Guid.NewGuid():N}")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!["campaignid"]!.GetValue<Guid>();
        var lead = (await _fixture.Client.Entity<Lead>()
            .SetFrom(new Lead { Subject = $"Campaign Lead {Guid.NewGuid():N}", LastName = "Campaign" })
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;
        _createdLeadIds.Add(lead.LeadId);

        var response = await _sales.QualifyLead(lead.LeadId, new QualifyLeadRequest
        {
            CreateAccount = false,
            CreateContact = false,
            CreateOpportunity = true,
            Status = (int)LeadStatus.Qualified,
            OpportunityCurrencyId = new DataverseReference("transactioncurrency", currency),
            SourceCampaignId = new DataverseReference("campaign", campaign)
        }).ExecuteAsync(TestContext.Current.CancellationToken);
        var created = Assert.Single(response.CreatedEntities);
        _createdOpportunityIds.Add(created.Id);

        using var read = await _fixture.Client.Transport.SendAsync(
            new DataverseRequest(HttpMethod.Get, $"opportunities({created.Id})?$select=_transactioncurrencyid_value,_campaignid_value"), TestContext.Current.CancellationToken);
        var opportunity = await read.ReadJsonObjectAsync(TestContext.Current.CancellationToken);
        Assert.Equal(currency, opportunity["_transactioncurrencyid_value"]!.GetValue<Guid>());
        Assert.Equal(campaign, opportunity["_campaignid_value"]!.GetValue<Guid>());
    }

    // ───────────────────────── WinOpportunity / LoseOpportunity ─────────────────────────

    [Fact]
    public async Task WinOpportunity_ClosesOpportunityAsWon()
    {
        var opportunity = (await _fixture.Client.Entity<Opportunity>(entitySet: "opportunities")
            .Set(o => o.Name, $"Win Test Opp {Guid.NewGuid():N}")
            .Set(o => o.EstimatedValue, 50000m)
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdOpportunityIds.Add(opportunity.OpportunityId);

        await _sales.WinOpportunity(
            opportunity.OpportunityId,
            actualRevenue: 48000m,
            subject: "Integration test win",
            actualCloseDate: new DateTime(2026, 11, 20, 12, 0, 0, DateTimeKind.Utc)).ExecuteAsync(TestContext.Current.CancellationToken);

        // Verify it's won (statecode = 1 Won, statuscode = 3 Won)
        var closed = await _fixture.Client.Entity<Opportunity>(entitySet: "opportunities")
            .WithId(opportunity.OpportunityId)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(closed);
        Assert.Equal(OpportunityState.Won, closed.StateCode);
        Assert.Equal(OpportunityStatus.Won, closed.StatusCode);
        // The close record's revenue and date are written to the opportunity (#187).
        Assert.Equal(48000m, closed.ActualValue);
        Assert.Equal(new DateOnly(2026, 11, 20), closed.ActualCloseDate);
    }

    [Fact]
    public async Task LoseOpportunity_ClosesOpportunityAsLost()
    {
        var opportunity = (await _fixture.Client.Entity<Opportunity>(entitySet: "opportunities")
            .Set(o => o.Name, $"Lose Test Opp {Guid.NewGuid():N}")
            .Set(o => o.EstimatedValue, 30000m)
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdOpportunityIds.Add(opportunity.OpportunityId);

        await _sales.LoseOpportunity(
            opportunity.OpportunityId,
            subject: "Integration test loss",
            description: "Did not meet requirements").ExecuteAsync(TestContext.Current.CancellationToken);

        // Verify it's lost (statecode = 2 Lost)
        var closed = await _fixture.Client.Entity<Opportunity>(entitySet: "opportunities")
            .WithId(opportunity.OpportunityId)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(closed);
        Assert.Equal(OpportunityState.Lost, closed.StateCode);
        Assert.Equal(OpportunityStatus.Canceled, closed.StatusCode);
    }

    [Fact]
    public async Task LoseOpportunity_WithAStatusReason_IsLostWithIt()
    {
        var opportunity = await CreateOpportunityAsync("Out-sold");

        await _sales.LoseOpportunity(opportunity, status: OpportunityStatus.OutSold).ExecuteAsync(TestContext.Current.CancellationToken);

        var closed = await _fixture.Client.Entity<Opportunity>(opportunity).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(OpportunityState.Lost, closed!.StateCode);
        Assert.Equal(OpportunityStatus.OutSold, closed.StatusCode);
    }

    [Fact]
    public async Task AStatusReasonTheOrganisationAdded_IsSent()
    {
        // A cast value such as (OpportunityStatus)100000001 is sent as its number. This environment may have none: the
        // test uses the first one it finds for a won or lost opportunity, and is skipped otherwise.
        var request = new DataverseRequest(HttpMethod.Get,
            "EntityDefinitions(LogicalName='opportunity')/Attributes(LogicalName='statuscode')/Microsoft.Dynamics.CRM.StatusAttributeMetadata" +
            "?$select=LogicalName&$expand=OptionSet($select=Options)");
        using var response = await _fixture.Client.Transport.SendAsync(request, TestContext.Current.CancellationToken);
        var added = (await response.ReadJsonObjectAsync(TestContext.Current.CancellationToken))["OptionSet"]!["Options"]!.AsArray()
            .Select(o => (Value: o!["Value"]!.GetValue<int>(), State: o["State"]!.GetValue<int>()))
            .FirstOrDefault(o => o.Value >= 100000000 && o.State is 1 or 2);
        if (added == default)
            Assert.Skip("The environment has no status reason of its own for a won or lost opportunity.");

        var opportunity = await CreateOpportunityAsync("Added status");
        if (added.State == 1)
            await _sales.WinOpportunity(opportunity, 1m, status: (OpportunityStatus)added.Value).ExecuteAsync(TestContext.Current.CancellationToken);
        else
            await _sales.LoseOpportunity(opportunity, status: (OpportunityStatus)added.Value).ExecuteAsync(TestContext.Current.CancellationToken);

        var closed = await _fixture.Client.Entity<Opportunity>(opportunity).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(added.Value, (int)closed!.StatusCode!.Value);
    }

    [Fact]
    public async Task AnOpportunityWhoseCustomerChanged_IsWrittenBack()
    {
        var first = await CreateAccountAsync("First Customer");
        var second = await CreateAccountAsync("Second Customer");
        var created = (await _fixture.Client.Entity<Opportunity>()
            .SetFrom(new Opportunity { Name = $"Customer Change {Guid.NewGuid():N}", CustomerId = DataverseReference.To<Account>(first.AccountId) })
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;
        _createdOpportunityIds.Add(created.OpportunityId);

        var opportunity = await _fixture.Client.Entity<Opportunity>(created.OpportunityId).RetrieveAsync(TestContext.Current.CancellationToken);
        opportunity!.CustomerId = DataverseReference.To<Account>(second.AccountId);
        await _fixture.Client.Entity<Opportunity>(created.OpportunityId).SetFrom(opportunity).UpdateAsync(TestContext.Current.CancellationToken);

        var updated = await _fixture.Client.Entity<Opportunity>(created.OpportunityId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(new DataverseReference("account", second.AccountId), updated!.CustomerId);
        Assert.Equal(second.AccountId, updated.ParentAccountId);
    }

    // ───────────────────────── CloseIncident ─────────────────────────

    [Fact]
    public async Task CloseIncident_ResolvesCase()
    {
        // Create a customer (required for incident)
        var account = (await _fixture.Client.Entity<Account>(entitySet: "accounts")
            .Set(a => a.Name, $"Case Test Account {Guid.NewGuid():N}")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdAccountIds.Add(account.AccountId);

        // Create an incident linked to the account
        var incident = (await _fixture.Client.Entity<Incident>(entitySet: "incidents")
            .Set(i => i.Title, $"Test Case {Guid.NewGuid():N}")
            .Set(i => i.CustomerId, DataverseReference.To<Account>(account.AccountId))
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdIncidentIds.Add(incident.IncidentId);

        await _sales.CloseIncident(
            incident.IncidentId,
            subject: "Integration test resolution",
            description: "Resolved via automated test",
            timeSpent: 30).ExecuteAsync(TestContext.Current.CancellationToken);

        // Verify it's resolved (statecode = 1 Resolved)
        var resolved = await _fixture.Client.Entity<Incident>(entitySet: "incidents")
            .WithId(incident.IncidentId)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(resolved);
        Assert.Equal(IncidentState.Resolved, resolved.StateCode);
        Assert.Equal(IncidentStatus.ProblemSolved, resolved.StatusCode);

        // Dataverse resolves a resolved case again without an error: it adds a second resolution and takes its status
        // reason (checked 2026-12-03, #187). SalesClient does not check the case's state first.
        await _sales.CloseIncident(incident.IncidentId, subject: "Second resolution", status: IncidentStatus.InformationProvided).ExecuteAsync(TestContext.Current.CancellationToken);

        var again = await _fixture.Client.Entity<Incident>(incident.IncidentId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(IncidentState.Resolved, again!.StateCode);
        Assert.Equal(IncidentStatus.InformationProvided, again.StatusCode);
        using var resolutions = await _fixture.Client.Transport.SendAsync(new DataverseRequest(HttpMethod.Get,
            $"incidentresolutions?$filter=_incidentid_value eq {incident.IncidentId}&$select=subject"), TestContext.Current.CancellationToken);
        Assert.Equal(2, (await resolutions.ReadJsonObjectAsync(TestContext.Current.CancellationToken))["value"]!.AsArray().Count);
    }

    // ───────────────────────── QualifyLead with the request object ─────────────────────────

    [Fact]
    public async Task QualifyLead_WithAnExistingCustomer_UsesItForTheOpportunity()
    {
        var account = await CreateAccountAsync("Qualify Customer");
        var lead = (await _fixture.Client.Entity<Lead>()
            .Set(l => l.Subject, $"Request Lead {Guid.NewGuid():N}")
            .Set(l => l.LastName, "Requested")
            .Set(l => l.CompanyName, "Requested Co")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;
        _createdLeadIds.Add(lead.LeadId);

        var response = await _sales.QualifyLead(lead.LeadId, new QualifyLeadRequest
        {
            CreateAccount = false,
            CreateContact = false,
            CreateOpportunity = true,
            Status = (int)LeadStatus.Qualified,
            OpportunityCustomerId = DataverseReference.To<Account>(account.AccountId)
        }).ExecuteAsync(TestContext.Current.CancellationToken);

        var created = Assert.Single(response.CreatedEntities);
        Assert.Equal("opportunity", created.LogicalName);
        _createdOpportunityIds.Add(created.Id);

        var opportunity = await _fixture.Client.Entity<Opportunity>(created.Id).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(account.AccountId, opportunity!.CustomerId!.Id);
        Assert.Equal("account", opportunity.CustomerId.LogicalName);
    }

    // ───────────────────────── Quotes, orders and invoices ─────────────────────────

    [Fact]
    public async Task Quote_WonThenConverted_BecomesAnOrderAndAnInvoice_AndTheOrderIsFulfilled()
    {
        var account = await CreateAccountAsync("Quote Customer");
        var quote = await CreateActiveQuoteAsync(account.AccountId);

        await _sales.WinQuote(quote.QuoteId, subject: "Integration test win").ExecuteAsync(TestContext.Current.CancellationToken);

        var won = await _fixture.Client.Entity<Quote>(quote.QuoteId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(QuoteState.Won, won!.StateCode);
        Assert.Equal(QuoteStatus.Won, won.StatusCode);

        var order = await _sales.ConvertQuoteToSalesOrder(quote.QuoteId).ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(Guid.Empty, order.SalesOrderId);
        _createdOrderIds.Add(order.SalesOrderId);
        Assert.Equal(quote.QuoteId, order.QuoteId);
        // The customer is read with its table, so the order can be written back (#178).
        Assert.Equal(new DataverseReference("account", account.AccountId), order.CustomerId);
        Assert.Equal(SalesOrderState.Active, order.StateCode);
        Assert.False(string.IsNullOrEmpty(order.OrderNumber));
        // The order as returned can be written back unchanged (#178, #187).
        await _fixture.Client.Entity<SalesOrder>(order.SalesOrderId).SetFrom(order).UpdateAsync(TestContext.Current.CancellationToken);

        var invoice = await _sales.ConvertSalesOrderToInvoice(order.SalesOrderId, columns: ["name", "invoicenumber", "salesorderid", "statecode", "customerid"]).ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(Guid.Empty, invoice.InvoiceId);
        _createdInvoiceIds.Add(invoice.InvoiceId);
        Assert.Equal(order.SalesOrderId, invoice.SalesOrderId);
        Assert.Equal(new DataverseReference("account", account.AccountId), invoice.CustomerId);
        Assert.Equal(InvoiceState.Active, invoice.StateCode);
        Assert.False(string.IsNullOrEmpty(invoice.InvoiceNumber));
        await _fixture.Client.Entity<Invoice>(invoice.InvoiceId).SetFrom(invoice).UpdateAsync(TestContext.Current.CancellationToken);

        // The README's sequence: invoicing leaves the order active, so it can still be fulfilled (checked 2026-12-03,
        // #186: the order read Active with the status reason New after ConvertSalesOrderToInvoice).
        var invoiced = await _fixture.Client.Entity<SalesOrder>(order.SalesOrderId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SalesOrderState.Active, invoiced!.StateCode);

        await _sales.FulfillSalesOrder(order.SalesOrderId, status: SalesOrderStatus.Partial).ExecuteAsync(TestContext.Current.CancellationToken);

        var fulfilled = await _fixture.Client.Entity<SalesOrder>(order.SalesOrderId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SalesOrderState.Fulfilled, fulfilled!.StateCode);
        Assert.Equal(SalesOrderStatus.Partial, fulfilled.StatusCode);
    }

    [Fact]
    public async Task ConvertQuoteToSalesOrder_WithCloseParameters_WinsAnActiveQuote()
    {
        var account = await CreateAccountAsync("Convert Customer");
        var quote = await CreateActiveQuoteAsync(account.AccountId);

        var order = await _sales.ConvertQuoteToSalesOrder(new ConvertQuoteToSalesOrderRequest
        {
            QuoteId = quote.QuoteId,
            ColumnSet = new ColumnSetPayload { AllColumns = false, Columns = ["name", "quoteid"] },
            QuoteCloseDate = DateTimeOffset.UtcNow,
            QuoteCloseStatus = (int)QuoteStatus.Won,
            QuoteCloseSubject = "Converted by the integration test"
        }).ExecuteAsync(TestContext.Current.CancellationToken);
        _createdOrderIds.Add(order.SalesOrderId);

        Assert.Equal(quote.QuoteId, order.QuoteId);
        var closed = await _fixture.Client.Entity<Quote>(quote.QuoteId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(QuoteState.Won, closed!.StateCode);
    }

    [Fact]
    public async Task ADraftQuote_CannotBeWonOrConverted()
    {
        var account = await CreateAccountAsync("Draft Quote Customer");
        var quote = (await _fixture.Client.Entity<Quote>()
            .Set(q => q.Name, $"Draft Quote {Guid.NewGuid():N}")
            .Set(q => q.CustomerId, DataverseReference.To<Account>(account.AccountId))
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;
        _createdQuoteIds.Add(quote.QuoteId);

        // Checked 2026-12-03 (#187): "Quote can't be closed because it is in Draft state. Only Active Quote can be
        // closed." and "The quote cannot be converted to sales order because it is not in won state", both 0x80040233.
        var win = await Assert.ThrowsAsync<DataverseException>(() => _sales.WinQuote(quote.QuoteId).ExecuteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, win.StatusCode);
        Assert.Equal("0x80040233", win.ErrorCode);
        Assert.Contains("Draft", win.Message);

        var convert = await Assert.ThrowsAsync<DataverseException>(() => _sales.ConvertQuoteToSalesOrder(quote.QuoteId).ExecuteAsync(TestContext.Current.CancellationToken));
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, convert.StatusCode);
        Assert.Equal("0x80040233", convert.ErrorCode);
        Assert.Contains("won state", convert.Message);
    }

    [Theory]
    [InlineData(QuoteStatus.Canceled)]
    [InlineData(QuoteStatus.Revised)]
    public async Task CloseQuote_WithAStatusReason_ClosesTheQuoteWithIt(QuoteStatus status)
    {
        var quote = await CreateActiveQuoteAsync((await CreateAccountAsync("Close Quote Status")).AccountId);

        await _sales.CloseQuote(quote.QuoteId, status: status).ExecuteAsync(TestContext.Current.CancellationToken);

        var closed = await _fixture.Client.Entity<Quote>(quote.QuoteId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(QuoteState.Closed, closed!.StateCode);
        Assert.Equal(status, closed.StatusCode);
    }

    [Fact]
    public async Task CloseQuote_ClosesAnActiveQuoteAsLost()
    {
        var account = await CreateAccountAsync("Close Quote Customer");
        var quote = await CreateActiveQuoteAsync(account.AccountId);

        await _sales.CloseQuote(quote.QuoteId, description: "Lost to a competitor", status: QuoteStatus.Lost).ExecuteAsync(TestContext.Current.CancellationToken);

        var closed = await _fixture.Client.Entity<Quote>(quote.QuoteId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(QuoteState.Closed, closed!.StateCode);
        Assert.Equal(QuoteStatus.Lost, closed.StatusCode);
    }

    [Fact]
    public async Task FulfillSalesOrder_FulfillsTheOrder()
    {
        var order = await CreateOrderAsync((await CreateAccountAsync("Fulfill Customer")).AccountId);

        await _sales.FulfillSalesOrder(order.SalesOrderId, subject: "Shipped", status: SalesOrderStatus.Partial).ExecuteAsync(TestContext.Current.CancellationToken);

        var fulfilled = await _fixture.Client.Entity<SalesOrder>(order.SalesOrderId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SalesOrderState.Fulfilled, fulfilled!.StateCode);
        Assert.Equal(SalesOrderStatus.Partial, fulfilled.StatusCode);
    }

    [Fact]
    public async Task FulfillSalesOrder_AsComplete_FulfillsTheOrderWithIt()
    {
        var order = await CreateOrderAsync((await CreateAccountAsync("Complete Customer")).AccountId);

        await _sales.FulfillSalesOrder(order.SalesOrderId, status: SalesOrderStatus.Complete).ExecuteAsync(TestContext.Current.CancellationToken);

        var fulfilled = await _fixture.Client.Entity<SalesOrder>(order.SalesOrderId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SalesOrderState.Fulfilled, fulfilled!.StateCode);
        Assert.Equal(SalesOrderStatus.Complete, fulfilled.StatusCode);
    }

    [Fact]
    public async Task CancelSalesOrder_CancelsTheOrder()
    {
        var order = await CreateOrderAsync((await CreateAccountAsync("Cancel Customer")).AccountId);

        await _sales.CancelSalesOrder(order.SalesOrderId, description: "Customer withdrew").ExecuteAsync(TestContext.Current.CancellationToken);

        var canceled = await _fixture.Client.Entity<SalesOrder>(order.SalesOrderId).RetrieveAsync(TestContext.Current.CancellationToken);
        Assert.Equal(SalesOrderState.Canceled, canceled!.StateCode);
        Assert.Equal(SalesOrderStatus.NoMoney, canceled.StatusCode);
    }

    // ───────────────────────── Prices ─────────────────────────

    [Fact]
    public async Task CalculatePrice_IsAcceptedForEachPricedTable()
    {
        // CalculatePrice runs the custom pricing an organisation registers; with the system pricing calculation
        // Dataverse has already totalled a record's lines, so the totals are checked as they stand (checked 2026-12-03,
        // #180). Without a price list the system calculation prices every line at 0. Records the test does not track
        // (the price list and the lines) are deleted by the fixture.
        var account = await CreateAccountAsync("Price Customer");
        var customer = DataverseReference.To<Account>(account.AccountId);

        var opportunity = (await _fixture.Client.Entity<Opportunity>()
            .Set(o => o.Name, $"Price Opportunity {Guid.NewGuid():N}")
            .Set(o => o.CustomerId, customer)
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;
        _createdOpportunityIds.Add(opportunity.OpportunityId);
        var priceList = (await _fixture.Client.Entity<PriceLevel>()
            .Set(p => p.Name, $"Price List {Guid.NewGuid():N}")
            .Set(p => p.TransactionCurrencyId, opportunity.TransactionCurrencyId)
            .CreateAsync(TestContext.Current.CancellationToken)).Id!.Value;
        await _fixture.Client.Entity<Opportunity>(opportunity.OpportunityId).Set(o => o.PriceLevelId, priceList).UpdateAsync(TestContext.Current.CancellationToken);
        await _fixture.Client.Entity<OpportunityProduct>()
            .SetFrom(new OpportunityProduct { OpportunityId = opportunity.OpportunityId, IsProductOverridden = true, IsPriceOverridden = true, ProductDescription = "Write-in", PricePerUnit = 100m, Quantity = 2m })
            .CreateAsync(TestContext.Current.CancellationToken);

        var quote = (await _fixture.Client.Entity<Quote>()
            .SetFrom(new Quote { Name = $"Price Quote {Guid.NewGuid():N}", CustomerId = customer, PriceLevelId = priceList })
            .CreateAsync(TestContext.Current.CancellationToken)).Id!.Value;
        _createdQuoteIds.Add(quote);
        var quoteLine = (await _fixture.Client.Entity<QuoteDetail>()
            .SetFrom(new QuoteDetail { QuoteId = quote, IsProductOverridden = true, IsPriceOverridden = true, ProductDescription = "Write-in", PricePerUnit = 100m, Quantity = 2m })
            .CreateAsync(TestContext.Current.CancellationToken)).Id!.Value;

        var order = (await _fixture.Client.Entity<SalesOrder>()
            .SetFrom(new SalesOrder { Name = $"Price Order {Guid.NewGuid():N}", CustomerId = customer, PriceLevelId = priceList })
            .CreateAsync(TestContext.Current.CancellationToken)).Id!.Value;
        _createdOrderIds.Add(order);
        await _fixture.Client.Entity<SalesOrderDetail>()
            .SetFrom(new SalesOrderDetail { SalesOrderId = order, IsProductOverridden = true, IsPriceOverridden = true, ProductDescription = "Write-in", PricePerUnit = 100m, Quantity = 2m })
            .CreateAsync(TestContext.Current.CancellationToken);

        var invoice = (await _fixture.Client.Entity<Invoice>()
            .SetFrom(new Invoice { Name = $"Price Invoice {Guid.NewGuid():N}", CustomerId = customer, PriceLevelId = priceList })
            .CreateAsync(TestContext.Current.CancellationToken)).Id!.Value;
        _createdInvoiceIds.Add(invoice);
        await _fixture.Client.Entity<InvoiceDetail>()
            .SetFrom(new InvoiceDetail { InvoiceId = invoice, IsProductOverridden = true, IsPriceOverridden = true, ProductDescription = "Write-in", PricePerUnit = 100m, Quantity = 2m })
            .CreateAsync(TestContext.Current.CancellationToken);

        await _sales.CalculateOpportunityPrice(opportunity.OpportunityId).ExecuteAsync(TestContext.Current.CancellationToken);
        await _sales.CalculateQuotePrice(quote).ExecuteAsync(TestContext.Current.CancellationToken);
        await _sales.CalculatePrice(new CalculatePriceRequest { Target = DataverseReference.To<QuoteDetail>(quoteLine), ParentId = quote }).ExecuteAsync(TestContext.Current.CancellationToken);
        await _sales.CalculatePrice(new CalculatePriceRequest { Target = DataverseReference.To<SalesOrder>(order) }).ExecuteAsync(TestContext.Current.CancellationToken);
        await _sales.CalculatePrice(new CalculatePriceRequest { Target = DataverseReference.To<Invoice>(invoice) }).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(200m, (await _fixture.Client.Entity<Opportunity>(opportunity.OpportunityId).Select(o => o.TotalAmount).RetrieveAsync(TestContext.Current.CancellationToken))!.TotalAmount);
        Assert.Equal(200m, (await _fixture.Client.Entity<Quote>(quote).Select(q => q.TotalAmount).RetrieveAsync(TestContext.Current.CancellationToken))!.TotalAmount);
        Assert.Equal(200m, (await _fixture.Client.Entity<SalesOrder>(order).Select(o => o.TotalAmount).RetrieveAsync(TestContext.Current.CancellationToken))!.TotalAmount);
        Assert.Equal(200m, (await _fixture.Client.Entity<Invoice>(invoice).Select(i => i.TotalAmount).RetrieveAsync(TestContext.Current.CancellationToken))!.TotalAmount);
    }

    private async Task<Account> CreateAccountAsync(string name)
    {
        var account = (await _fixture.Client.Entity<Account>()
            .Set(a => a.Name, $"{name} {Guid.NewGuid():N}")
            .ReturnRepresentation()
            .CreateAsync()).Entity!;
        _createdAccountIds.Add(account.AccountId);
        return account;
    }

    private async Task<Guid> CreateOpportunityAsync(string name)
    {
        var opportunity = (await _fixture.Client.Entity<Opportunity>()
            .Set(o => o.Name, $"{name} {Guid.NewGuid():N}")
            .ReturnRepresentation()
            .CreateAsync()).Entity!;
        _createdOpportunityIds.Add(opportunity.OpportunityId);
        return opportunity.OpportunityId;
    }

    // A quote is created as a draft; WinQuote, CloseQuote and ConvertQuoteToSalesOrder need it active.
    private async Task<Quote> CreateActiveQuoteAsync(Guid accountId)
    {
        var quote = (await _fixture.Client.Entity<Quote>()
            .Set(q => q.Name, $"Test Quote {Guid.NewGuid():N}")
            .Set(q => q.CustomerId, DataverseReference.To<Account>(accountId))
            .ReturnRepresentation()
            .CreateAsync()).Entity!;
        _createdQuoteIds.Add(quote.QuoteId);

        await _fixture.Client.Entity<Quote>(quote.QuoteId)
            .Set(q => q.StateCode, QuoteState.Active)
            .Set(q => q.StatusCode, QuoteStatus.InProgressActive)
            .UpdateAsync();
        return quote;
    }

    private async Task<SalesOrder> CreateOrderAsync(Guid accountId)
    {
        var order = (await _fixture.Client.Entity<SalesOrder>()
            .Set(o => o.Name, $"Test Order {Guid.NewGuid():N}")
            .Set(o => o.CustomerId, DataverseReference.To<Account>(accountId))
            .ReturnRepresentation()
            .CreateAsync()).Entity!;
        _createdOrderIds.Add(order.SalesOrderId);
        return order;
    }

    // ───────────────────────── Notes ─────────────────────────

    [Fact]
    public async Task Annotation_RegardingOpportunityByLogicalName_BindsToThePluralEntitySet()
    {
        var opportunity = (await _fixture.Client.Entity<Opportunity>(entitySet: "opportunities")
            .Set(o => o.Name, $"Note Test Opp {Guid.NewGuid():N}")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdOpportunityIds.Add(opportunity.OpportunityId);

        // "opportunity" must bind to /opportunities(...), not /opportunitys(...).
        var note = await _fixture.Client.Annotation()
            .Regarding("opportunity", opportunity.OpportunityId)
            .WithSubject("Opportunity note")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(opportunity.OpportunityId, note.ObjectId);
        Assert.Equal("opportunity", note.ObjectTypeCode);
    }

    // ───────────────────────── Dataverse passthrough ─────────────────────────

    [Fact]
    public async Task DataversePassthrough_CanQueryWithSalesEntities()
    {
        // Verify that the Dataverse passthrough works for generic operations
        var accounts = await _sales.Dataverse.Query<Account>("accounts")
            .Select(a => new { a.AccountId, a.Name })
            .Top(1)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(accounts);
    }

    [Fact]
    public async Task DataversePassthrough_CanCreateAndRetrieveEntity()
    {
        var accountName = $"Passthrough Test {Guid.NewGuid():N}";

        var account = (await _sales.Dataverse.Entity<Account>(entitySet: "accounts")
            .Set(a => a.Name, accountName)
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken)).Entity!;

        _createdAccountIds.Add(account.AccountId);

        Assert.NotNull(account);
        Assert.Equal(accountName, account.Name);

        var retrieved = await _sales.Dataverse.Entity<Account>(entitySet: "accounts")
            .WithId(account.AccountId)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(retrieved);
        Assert.Equal(accountName, retrieved.Name);
    }

    // ───────────────────────── Entity model inheritance ─────────────────────────

    [Fact]
    public async Task CustomEntityPoco_CanQueryViaDataversePassthrough()
    {
        // Verify that a custom POCO extending the base entity works
        var accounts = await _sales.Dataverse.Query<CustomAccount>("accounts")
            .Select(a => new { a.AccountId, a.Name })
            .Top(1)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(accounts);
    }

    // ───────────────────────── Cleanup ─────────────────────────

    public async ValueTask DisposeAsync()
    {
        // Records created by an action (orders, invoices, and what QualifyLead creates) are not tracked by the
        // fixture, so a delete that fails here leaves them in the environment. Until #187 every failure was ignored;
        // now one fails the test. A record already gone (deleted by a cascade) is not a failure.
        //
        // A delete can return an error and still take effect: on 2026-12-05 deleting a qualified lead returned
        // 0x80040251 ("There is no active transaction") and the lead was gone when read afterwards (#324). So a delete
        // that fails is followed by a read, and only a record that is still there is reported.
        //
        // The same error can also come from a delete that did not take effect: on 2026-12-06 deleting an opportunity
        // just closed as won returned it, and the opportunity was still there (#347). The test had passed in earlier
        // runs, so the delete is sent again after a wait before the record is reported (see DeleteOrReportAsync).
        var failed = new List<string>();
        async Task DeleteAsync(string entitySet, IEnumerable<Guid> ids, Func<Guid, Task> delete)
        {
            foreach (var id in ids)
            {
                if (await DeleteOrReportAsync(entitySet, id, delete) is { } errors)
                    failed.Add($"{entitySet}({id}): {errors}");
            }
        }

        // Invoices, orders and quotes before the opportunities and accounts they refer to.
        await DeleteAsync("invoices", _createdInvoiceIds, id => _fixture.Client.Entity<Invoice>(id).DeleteAsync());
        await DeleteAsync("salesorders", _createdOrderIds, id => _fixture.Client.Entity<SalesOrder>(id).DeleteAsync());
        await DeleteAsync("quotes", _createdQuoteIds, id => _fixture.Client.Entity<Quote>(id).DeleteAsync());
        await DeleteAsync("opportunities", _createdOpportunityIds, id => _fixture.Client.Entity<Opportunity>(id).DeleteAsync());
        await DeleteAsync("incidents", _createdIncidentIds, id => _fixture.Client.Entity<Incident>(id).DeleteAsync());
        await DeleteAsync("contacts", _createdContactIds, id => _fixture.Client.Entity<Contact>(id).DeleteAsync());
        await DeleteAsync("leads", _createdLeadIds, id => _fixture.Client.Entity<Lead>(id).DeleteAsync());
        await DeleteAsync("accounts", _createdAccountIds, id => _fixture.Client.Entity<Account>(id).DeleteAsync());

        if (failed.Count > 0)
            throw new InvalidOperationException($"{failed.Count} records were left in the environment:\n" + string.Join("\n", failed));
    }

    // The waits before a delete that failed is sent again. A delete is safe to repeat.
    private static readonly TimeSpan[] DeleteRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    // Deletes a record a test created. Returns null when the record is gone, whatever the delete returned, and the
    // error of each attempt when it is still there after the last one.
    //
    // Not yet confirmed against a live environment: that a delete sent again succeeds after 0x80040251 (#347). The
    // error cannot be produced on demand, so the report of a record still there is the record of what happens.
    private async Task<string?> DeleteOrReportAsync(string entitySet, Guid id, Func<Guid, Task> delete)
    {
        var errors = new List<string>();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                await delete(id);
                return null;
            }
            catch (DataverseException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                return null;
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                if (!await StillThereAsync(entitySet, id))
                    return null;
            }

            if (attempt == DeleteRetryDelays.Length)
                return $"still there after {errors.Count} deletes. {string.Join(" | ", errors.Distinct())}";

            await Task.Delay(DeleteRetryDelays[attempt]);
        }
    }

    // Whether the record is still in the environment. A read that fails for any other reason counts as still there,
    // so a record is never left behind without a report.
    private async Task<bool> StillThereAsync(string entitySet, Guid id)
    {
        try
        {
            using var response = await _fixture.Client.Transport.SendAsync(new DataverseRequest(HttpMethod.Get, $"{entitySet}({id})?$select=createdon"));
            return true;
        }
        catch (DataverseException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    // ───────────────────────── Test POCOs ─────────────────────────

    /// <summary>
    /// Custom account extending the base entity model — validates
    /// that inheritance works with virtual properties and the Dataverse passthrough.
    /// </summary>
    private class CustomAccount : Account
    {
        // Simulates an org-specific custom field
        public string? CustomField { get; set; }
    }
}
