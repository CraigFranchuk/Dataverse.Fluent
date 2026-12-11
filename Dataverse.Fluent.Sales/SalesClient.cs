using System.Text.Json;
using Dataverse.Fluent;
using Dataverse.Fluent.Sales.Actions;
using Dataverse.Fluent.Sales.Entities;

namespace Dataverse.Fluent.Sales;

/// <summary>
/// Fluent Dynamics 365 Sales client built on top of <see cref="IDataverseClient"/>.
/// Provides typed helpers for CRM-specific actions, queries, and entity operations.
/// </summary>
/// <remarks>
/// <para>
/// The underlying <see cref="IDataverseClient"/> is exposed via the <see cref="Dataverse"/> property
/// for generic operations not covered by the Sales-specific helpers.
/// </para>
/// <para>
/// Each method builds an action and sends nothing: <see cref="SalesAction.ExecuteAsync"/> sends it, and
/// <see cref="SalesAction.ToRequestAsync"/> builds its request to queue in a batch
/// (<c>client.Batch().Add(await sales.CloseIncident(caseId).ToRequestAsync())</c>). A call without either does nothing.
/// An action is used once: call the method again for another request, and for a retry. Needs live check (#384): a
/// Sales action in a batch has not been run against a live environment.
/// </para>
/// <para>
/// Each action has two overloads: one that takes the common values as arguments, and one that takes the action's
/// request object, for the parameters the first does not offer. The first calls the second, and every method is
/// virtual, so a derived client can change an action in one place. An override applies to the action whether it is
/// sent directly or queued in a batch.
/// </para>
/// </remarks>
public class SalesClient
{
    private readonly IDataverseClient _dataverse;

    /// <summary>
    /// Access the underlying Dataverse client for generic operations.
    /// </summary>
    public IDataverseClient Dataverse => _dataverse;

    /// <summary>
    /// Creates a client that sends the Sales actions through <paramref name="dataverse"/>.
    /// </summary>
    /// <param name="dataverse">The Dataverse client to send the actions with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="dataverse"/> is <see langword="null"/>.</exception>
    public SalesClient(IDataverseClient dataverse)
    {
        _dataverse = dataverse ?? throw new ArgumentNullException(nameof(dataverse));
    }

    // ───────────────────────── Lead operations ─────────────────────────

    /// <summary>
    /// Builds the QualifyLead action bound to a lead, which qualifies it, optionally creating an Account, Contact,
    /// and/or Opportunity. Nothing is sent until the returned action's
    /// <see cref="SalesAction{TResponse}.ExecuteAsync"/>; <see cref="SalesAction{TResponse}.ToRequestAsync"/> builds its
    /// request for a batch.
    /// </summary>
    /// <param name="leadId">The ID of the lead to qualify.</param>
    /// <param name="createAccount">Whether to create an Account from the lead.</param>
    /// <param name="createContact">Whether to create a Contact from the lead.</param>
    /// <param name="createOpportunity">Whether to create an Opportunity from the lead.</param>
    /// <param name="status">The status reason for the qualified lead. For a status reason the organisation added,
    /// cast its value: <c>(LeadStatus)100000001</c>.</param>
    /// <returns>The action. Its response is the records the action created.</returns>
    public virtual SalesAction<QualifyLeadResponse> QualifyLead(
        Guid leadId,
        bool createAccount = true,
        bool createContact = true,
        bool createOpportunity = true,
        LeadStatus status = LeadStatus.Qualified)
        => QualifyLead(
            leadId,
            new QualifyLeadRequest
            {
                CreateAccount = createAccount,
                CreateContact = createContact,
                CreateOpportunity = createOpportunity,
                Status = (int)status
            });

    /// <summary>
    /// Builds the QualifyLead action bound to a lead, with <paramref name="request"/> as its parameters. Use this
    /// overload for the parameters the other does not offer, such as an existing customer for the opportunity. Nothing
    /// is sent until the returned action's <see cref="SalesAction{TResponse}.ExecuteAsync"/>;
    /// <see cref="SalesAction{TResponse}.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="leadId">The ID of the lead to qualify.</param>
    /// <param name="request">The action's parameters.</param>
    /// <returns>The action. Its response is the records the action created.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A record of <paramref name="request"/> is a
    /// <see cref="DataverseReference"/> read without its table.</exception>
    public virtual SalesAction<QualifyLeadResponse> QualifyLead(Guid leadId, QualifyLeadRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // A response without a body, or {}, is one that created nothing.
        return SalesAction<QualifyLeadResponse>.From(
            _dataverse.ForEntity<Lead>(leadId).Action<QualifyLeadRequest, QualifyLeadResponse>("QualifyLead").WithRequest(request),
            response => response ?? new QualifyLeadResponse());
    }

    // ───────────────────────── Opportunity operations ─────────────────────────

    /// <summary>
    /// Builds the WinOpportunity unbound action, which closes an opportunity as won. Nothing is sent until the returned
    /// action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its request for
    /// a batch.
    /// </summary>
    /// <param name="opportunityId">The ID of the opportunity to close as won.</param>
    /// <param name="actualRevenue">The actual revenue for the closed opportunity.</param>
    /// <param name="subject">Optional subject for the opportunity close activity.</param>
    /// <param name="actualCloseDate">The actual close date. Defaults to UTC now, at this call.</param>
    /// <param name="description">Optional description for the close activity.</param>
    /// <param name="status">The status reason for the won opportunity: <see cref="OpportunityStatus.Won"/>, or a cast
    /// value for one the organisation added.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction WinOpportunity(
        Guid opportunityId,
        decimal actualRevenue,
        string? subject = null,
        DateTime? actualCloseDate = null,
        string? description = null,
        OpportunityStatus status = OpportunityStatus.Won)
        => WinOpportunity(
            new WinOpportunityRequest
            {
                OpportunityClose = new OpportunityCloseRecord
                {
                    Subject = subject ?? "Opportunity Won",
                    ActualRevenue = actualRevenue,
                    ActualEnd = actualCloseDate ?? DateTime.UtcNow,
                    Description = description,
                    OpportunityId = opportunityId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the WinOpportunity action, which closes an opportunity as won, with <paramref name="request"/> as its
    /// parameters. Nothing is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The opportunity is named by the close record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction WinOpportunity(WinOpportunityRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<WinOpportunityRequest>("WinOpportunity").WithRequest(request));
    }

    /// <summary>
    /// Builds the LoseOpportunity unbound action, which closes an opportunity as lost. Nothing is sent until the
    /// returned action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its
    /// request for a batch.
    /// </summary>
    /// <param name="opportunityId">The ID of the opportunity to close as lost.</param>
    /// <param name="subject">Optional subject for the opportunity close activity.</param>
    /// <param name="actualCloseDate">The actual close date. Defaults to UTC now, at this call.</param>
    /// <param name="description">Optional description for the close activity.</param>
    /// <param name="status">The status reason for the lost opportunity: <see cref="OpportunityStatus.Canceled"/> or
    /// <see cref="OpportunityStatus.OutSold"/>, or a cast value for one the organisation added.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction LoseOpportunity(
        Guid opportunityId,
        string? subject = null,
        DateTime? actualCloseDate = null,
        string? description = null,
        OpportunityStatus status = OpportunityStatus.Canceled)
        => LoseOpportunity(
            new LoseOpportunityRequest
            {
                OpportunityClose = new OpportunityCloseRecord
                {
                    Subject = subject ?? "Opportunity Lost",
                    ActualEnd = actualCloseDate ?? DateTime.UtcNow,
                    Description = description,
                    OpportunityId = opportunityId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the LoseOpportunity action, which closes an opportunity as lost, with <paramref name="request"/> as its
    /// parameters. Nothing is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The opportunity is named by the close record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction LoseOpportunity(LoseOpportunityRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<LoseOpportunityRequest>("LoseOpportunity").WithRequest(request));
    }

    /// <summary>
    /// Builds the CalculatePrice action for an opportunity, which recalculates its price. Nothing is sent until the
    /// returned action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its
    /// request for a batch.
    /// </summary>
    /// <param name="opportunityId">The ID of the opportunity to recalculate.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction CalculateOpportunityPrice(Guid opportunityId)
        => CalculatePrice(
            new CalculatePriceRequest
            {
                Target = DataverseReference.To<Opportunity>(opportunityId)
            });

    /// <summary>
    /// Builds the CalculatePrice action, which recalculates the price of a record, with <paramref name="request"/> as
    /// its parameters: an opportunity, a quote, a sales order, an invoice, or one of their product lines. Nothing is
    /// sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">The target of <paramref name="request"/> is a
    /// <see cref="DataverseReference"/> read without its table.</exception>
    public virtual SalesAction CalculatePrice(CalculatePriceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<CalculatePriceRequest>("CalculatePrice").WithRequest(request));
    }

    // ───────────────────────── Incident (Case) operations ─────────────────────────

    /// <summary>
    /// Builds the CloseIncident unbound action, which closes (resolves) a case. Nothing is sent until the returned
    /// action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its request for
    /// a batch, for example to resolve a case in the changeset of the update that precedes it (needs live check, #384:
    /// not yet run against a live environment).
    /// </summary>
    /// <param name="incidentId">The ID of the case to resolve.</param>
    /// <param name="subject">Subject of the resolution activity.</param>
    /// <param name="description">Optional description of the resolution.</param>
    /// <param name="timeSpent">Optional time spent in minutes.</param>
    /// <param name="status">The status reason for the resolved case. For a status reason the organisation added,
    /// cast its value: <c>(IncidentStatus)100000001</c>.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction CloseIncident(
        Guid incidentId,
        string subject = "Case Resolved",
        string? description = null,
        int? timeSpent = null,
        IncidentStatus status = IncidentStatus.ProblemSolved)
        => CloseIncident(
            new CloseIncidentRequest
            {
                IncidentResolution = new IncidentResolutionRecord
                {
                    Subject = subject,
                    Description = description,
                    TimeSpent = timeSpent,
                    IncidentId = incidentId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the CloseIncident action, which resolves a case, with <paramref name="request"/> as its parameters.
    /// Nothing is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The case is named by the resolution record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction CloseIncident(CloseIncidentRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<CloseIncidentRequest>("CloseIncident").WithRequest(request));
    }

    // ───────────────────────── Quote operations ─────────────────────────

    /// <summary>
    /// Builds the WinQuote unbound action, which closes an active quote as won. Nothing is sent until the returned
    /// action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its request for
    /// a batch.
    /// </summary>
    /// <param name="quoteId">The ID of the quote. It must be active.</param>
    /// <param name="subject">Optional subject for the quote close activity.</param>
    /// <param name="description">Optional description for the close activity.</param>
    /// <param name="status">The status reason for the won quote.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction WinQuote(
        Guid quoteId,
        string? subject = null,
        string? description = null,
        QuoteStatus status = QuoteStatus.Won)
        => WinQuote(
            new WinQuoteRequest
            {
                QuoteClose = new QuoteCloseRecord
                {
                    Subject = subject ?? "Quote Won",
                    Description = description,
                    QuoteId = quoteId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the WinQuote action, which closes a quote as won, with <paramref name="request"/> as its parameters.
    /// Nothing is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The quote is named by the close record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction WinQuote(WinQuoteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<WinQuoteRequest>("WinQuote").WithRequest(request));
    }

    /// <summary>
    /// Builds the CloseQuote unbound action, which closes a quote as lost, canceled or revised. Nothing is sent until
    /// the returned action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds
    /// its request for a batch.
    /// </summary>
    /// <param name="quoteId">The ID of the quote.</param>
    /// <param name="subject">Optional subject for the quote close activity.</param>
    /// <param name="description">Optional description for the close activity.</param>
    /// <param name="status">The status reason for the closed quote: <see cref="QuoteStatus.Lost"/>,
    /// <see cref="QuoteStatus.Canceled"/> or <see cref="QuoteStatus.Revised"/>.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction CloseQuote(
        Guid quoteId,
        string? subject = null,
        string? description = null,
        QuoteStatus status = QuoteStatus.Canceled)
        => CloseQuote(
            new CloseQuoteRequest
            {
                QuoteClose = new QuoteCloseRecord
                {
                    Subject = subject ?? "Quote Closed",
                    Description = description,
                    QuoteId = quoteId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the CloseQuote action, which closes a quote, with <paramref name="request"/> as its parameters. Nothing
    /// is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The quote is named by the close record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction CloseQuote(CloseQuoteRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<CloseQuoteRequest>("CloseQuote").WithRequest(request));
    }

    /// <summary>
    /// Builds the ConvertQuoteToSalesOrder action, which converts a quote to a sales order. Nothing is sent until the
    /// returned action's <see cref="SalesAction{TResponse}.ExecuteAsync"/>, which throws <see cref="JsonException"/>
    /// when the response holds no record; <see cref="SalesAction{TResponse}.ToRequestAsync"/> builds its request for a
    /// batch.
    /// </summary>
    /// <param name="quoteId">The ID of the quote to convert.</param>
    /// <param name="columns">The columns of the created order to return, by logical name. If null, all columns are returned.</param>
    /// <returns>The action. Its response is the created sales order.</returns>
    public virtual SalesAction<SalesOrder> ConvertQuoteToSalesOrder(Guid quoteId, IEnumerable<string>? columns = null)
        => ConvertQuoteToSalesOrder(
            new ConvertQuoteToSalesOrderRequest { QuoteId = quoteId, ColumnSet = ToColumnSet(columns) });

    /// <summary>
    /// Builds the ConvertQuoteToSalesOrder action, which converts a quote to a sales order, with
    /// <paramref name="request"/> as its parameters. Use this overload to close the quote as part of the conversion.
    /// Nothing is sent until the returned action's <see cref="SalesAction{TResponse}.ExecuteAsync"/>, which throws
    /// <see cref="JsonException"/> when the response holds no record;
    /// <see cref="SalesAction{TResponse}.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters.</param>
    /// <returns>The action. Its response is the created sales order.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A record of <paramref name="request"/> is a
    /// <see cref="DataverseReference"/> read without its table.</exception>
    public virtual SalesAction<SalesOrder> ConvertQuoteToSalesOrder(ConvertQuoteToSalesOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SalesAction<SalesOrder>.From(
            _dataverse.Action<ConvertQuoteToSalesOrderRequest, SalesOrder>("ConvertQuoteToSalesOrder").WithRequest(request),
            order => Created(order, "ConvertQuoteToSalesOrder"));
    }

    /// <summary>
    /// Builds the CalculatePrice action for a quote, which recalculates its price. Nothing is sent until the returned
    /// action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its request for
    /// a batch.
    /// </summary>
    /// <param name="quoteId">The ID of the quote to recalculate.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction CalculateQuotePrice(Guid quoteId)
        => CalculatePrice(
            new CalculatePriceRequest
            {
                Target = DataverseReference.To<Quote>(quoteId)
            });

    // ───────────────────────── Sales order operations ─────────────────────────

    /// <summary>
    /// Builds the FulfillSalesOrder action, which fulfills a sales order. Nothing is sent until the returned action's
    /// <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="salesOrderId">The ID of the order.</param>
    /// <param name="subject">Optional subject for the order close activity.</param>
    /// <param name="description">Optional description for the close activity.</param>
    /// <param name="status">The status reason for the fulfilled order: <see cref="SalesOrderStatus.Complete"/> or
    /// <see cref="SalesOrderStatus.Partial"/>.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction FulfillSalesOrder(
        Guid salesOrderId,
        string? subject = null,
        string? description = null,
        SalesOrderStatus status = SalesOrderStatus.Complete)
        => FulfillSalesOrder(
            new FulfillSalesOrderRequest
            {
                OrderClose = new OrderCloseRecord
                {
                    Subject = subject ?? "Order Fulfilled",
                    Description = description,
                    SalesOrderId = salesOrderId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the FulfillSalesOrder action, which fulfills a sales order, with <paramref name="request"/> as its
    /// parameters. Nothing is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The order is named by the close record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction FulfillSalesOrder(FulfillSalesOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        // The action is bound to the salesorders collection, not to one order.
        return SalesAction.From(
            _dataverse.Action<FulfillSalesOrderRequest>("salesorders/Microsoft.Dynamics.CRM.FulfillSalesOrder").WithRequest(request));
    }

    /// <summary>
    /// Builds the CancelSalesOrder unbound action, which cancels a sales order. Nothing is sent until the returned
    /// action's <see cref="SalesAction.ExecuteAsync"/>; <see cref="SalesAction.ToRequestAsync"/> builds its request for
    /// a batch.
    /// </summary>
    /// <param name="salesOrderId">The ID of the order.</param>
    /// <param name="subject">Optional subject for the order close activity.</param>
    /// <param name="description">Optional description for the close activity.</param>
    /// <param name="status">The status reason for the canceled order.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    public virtual SalesAction CancelSalesOrder(
        Guid salesOrderId,
        string? subject = null,
        string? description = null,
        SalesOrderStatus status = SalesOrderStatus.NoMoney)
        => CancelSalesOrder(
            new CancelSalesOrderRequest
            {
                OrderClose = new OrderCloseRecord
                {
                    Subject = subject ?? "Order Canceled",
                    Description = description,
                    SalesOrderId = salesOrderId
                },
                Status = (int)status
            });

    /// <summary>
    /// Builds the CancelSalesOrder action, which cancels a sales order, with <paramref name="request"/> as its
    /// parameters. Nothing is sent until the returned action's <see cref="SalesAction.ExecuteAsync"/>;
    /// <see cref="SalesAction.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters. The order is named by the close record.</param>
    /// <returns>The action, to send or to queue in a batch.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    public virtual SalesAction CancelSalesOrder(CancelSalesOrderRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return SalesAction.From(_dataverse.Action<CancelSalesOrderRequest>("CancelSalesOrder").WithRequest(request));
    }

    /// <summary>
    /// Builds the ConvertSalesOrderToInvoice action, which converts a sales order to an invoice. Nothing is sent until
    /// the returned action's <see cref="SalesAction{TResponse}.ExecuteAsync"/>, which throws
    /// <see cref="JsonException"/> when the response holds no record;
    /// <see cref="SalesAction{TResponse}.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="salesOrderId">The ID of the order to convert.</param>
    /// <param name="columns">The columns of the created invoice to return, by logical name. If null, all columns are returned.</param>
    /// <returns>The action. Its response is the created invoice.</returns>
    public virtual SalesAction<Invoice> ConvertSalesOrderToInvoice(Guid salesOrderId, IEnumerable<string>? columns = null)
        => ConvertSalesOrderToInvoice(
            new ConvertSalesOrderToInvoiceRequest { SalesOrderId = salesOrderId, ColumnSet = ToColumnSet(columns) });

    /// <summary>
    /// Builds the ConvertSalesOrderToInvoice action, which converts a sales order to an invoice, with
    /// <paramref name="request"/> as its parameters. Nothing is sent until the returned action's
    /// <see cref="SalesAction{TResponse}.ExecuteAsync"/>, which throws <see cref="JsonException"/> when the response
    /// holds no record; <see cref="SalesAction{TResponse}.ToRequestAsync"/> builds its request for a batch.
    /// </summary>
    /// <param name="request">The action's parameters.</param>
    /// <returns>The action. Its response is the created invoice.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="request"/> is <see langword="null"/>.</exception>
    /// <exception cref="ArgumentException">A record of <paramref name="request"/> is a
    /// <see cref="DataverseReference"/> read without its table.</exception>
    public virtual SalesAction<Invoice> ConvertSalesOrderToInvoice(ConvertSalesOrderToInvoiceRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return SalesAction<Invoice>.From(
            _dataverse.Action<ConvertSalesOrderToInvoiceRequest, Invoice>("ConvertSalesOrderToInvoice").WithRequest(request),
            invoice => Created(invoice, "ConvertSalesOrderToInvoice"));
    }

    // Dataverse answers a conversion with the record it created. A response without one (no body, or {}) is not read as
    // a blank record, whose empty ID the next step would send (#181). This is the direct call's check: a batch result
    // is read by BatchOperationResult.GetEntity<T>, which does not apply it.
    private static T Created<T>(T? record, string action) where T : class
        => record ?? throw new JsonException($"The response of '{action}' cannot be read as {typeof(T).Name}: it holds no record.");

    private static ColumnSetPayload ToColumnSet(IEnumerable<string>? columns)
        => columns != null
            ? new ColumnSetPayload { AllColumns = false, Columns = columns.ToList() }
            : new ColumnSetPayload { AllColumns = true };
}
