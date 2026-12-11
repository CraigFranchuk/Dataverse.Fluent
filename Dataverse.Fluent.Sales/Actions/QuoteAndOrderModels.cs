using System.Text.Json.Serialization;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// The quote close activity that the WinQuote and CloseQuote actions create.
/// </summary>
public class QuoteCloseRecord
{
    /// <summary>The subject of the activity the action creates.</summary>
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    /// <summary>The description of the activity the action creates.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>The actual end of the activity: the date the record is closed on.</summary>
    [JsonPropertyName("actualend")]
    public DateTime? ActualEnd { get; set; }

    /// <summary>The ID of the quote to close. Set this, or <see cref="QuoteReference"/> for one that does not exist yet.</summary>
    [JsonIgnore]
    public Guid QuoteId { get; set; }

    /// <summary>
    /// The quote an earlier operation of the same batch changeset creates, in place of <see cref="QuoteId"/>
    /// (the bind is <c>"$1"</c>; checked 2026-12-10). The request is for a batch: it cannot be sent on its own.
    /// </summary>
    [JsonIgnore]
    public BatchReference? QuoteReference { get; set; }

    // The bind Dataverse reads: written when the request is built, so a record named twice or not at all fails there.
    [JsonInclude]
    [JsonPropertyName("quoteid@odata.bind")]
    internal string QuoteIdBind => RecordBind.Write("quotes", QuoteId, QuoteReference, nameof(QuoteId), nameof(QuoteReference));
}

/// <summary>
/// Request payload for the WinQuote unbound action. The quote must be active.
/// </summary>
public class WinQuoteRequest
{
    /// <summary>The quote close activity the action creates. It names the quote by its ID.</summary>
    [JsonPropertyName("QuoteClose")]
    public required QuoteCloseRecord QuoteClose { get; set; }

    /// <summary>The status reason of the won quote: a <c>QuoteStatus</c> value of the Won state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}

/// <summary>
/// Request payload for the CloseQuote unbound action, which closes a quote as lost, canceled or revised.
/// </summary>
public class CloseQuoteRequest
{
    /// <summary>The quote close activity the action creates. It names the quote by its ID.</summary>
    [JsonPropertyName("QuoteClose")]
    public required QuoteCloseRecord QuoteClose { get; set; }

    /// <summary>The status reason of the closed quote: a <c>QuoteStatus</c> value of the Closed state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}

/// <summary>
/// The order close activity that the FulfillSalesOrder and CancelSalesOrder actions create.
/// </summary>
public class OrderCloseRecord
{
    // CancelSalesOrder declares the parameter as any record, so the type must be sent.
    [JsonInclude]
    [JsonPropertyName("@odata.type")]
    internal string ODataType { get; } = "Microsoft.Dynamics.CRM.orderclose";

    /// <summary>The subject of the activity the action creates.</summary>
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    /// <summary>The description of the activity the action creates.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>The actual end of the activity: the date the record is closed on.</summary>
    [JsonPropertyName("actualend")]
    public DateTime? ActualEnd { get; set; }

    /// <summary>The ID of the order to close. Set this, or <see cref="SalesOrderReference"/> for one that does not exist yet.</summary>
    [JsonIgnore]
    public Guid SalesOrderId { get; set; }

    /// <summary>
    /// The order an earlier operation of the same batch changeset creates, in place of <see cref="SalesOrderId"/>
    /// (the bind is <c>"$1"</c>; checked 2026-12-10). The request is for a batch: it cannot be sent on its own.
    /// </summary>
    [JsonIgnore]
    public BatchReference? SalesOrderReference { get; set; }

    // The bind Dataverse reads: written when the request is built, so a record named twice or not at all fails there.
    [JsonInclude]
    [JsonPropertyName("salesorderid@odata.bind")]
    internal string SalesOrderIdBind => RecordBind.Write("salesorders", SalesOrderId, SalesOrderReference, nameof(SalesOrderId), nameof(SalesOrderReference));
}

/// <summary>
/// Request payload for the FulfillSalesOrder action, which is bound to the <c>salesorders</c> collection.
/// </summary>
public class FulfillSalesOrderRequest
{
    /// <summary>The order close activity the action creates. It names the order by its ID.</summary>
    [JsonPropertyName("OrderClose")]
    public required OrderCloseRecord OrderClose { get; set; }

    /// <summary>The status reason of the fulfilled order: a <c>SalesOrderStatus</c> value of the Fulfilled state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}

/// <summary>
/// Request payload for the CancelSalesOrder unbound action.
/// </summary>
public class CancelSalesOrderRequest
{
    /// <summary>The order close activity the action creates. It names the order by its ID.</summary>
    [JsonPropertyName("OrderClose")]
    public required OrderCloseRecord OrderClose { get; set; }

    /// <summary>The status reason of the canceled order: a <c>SalesOrderStatus</c> value of the Canceled state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}

/// <summary>
/// Request payload for the ConvertSalesOrderToInvoice unbound action.
/// </summary>
public class ConvertSalesOrderToInvoiceRequest
{
    /// <summary>The order to convert.</summary>
    [JsonPropertyName("SalesOrderId")]
    public required Guid SalesOrderId { get; set; }

    /// <summary>The columns of the created invoice to return.</summary>
    [JsonPropertyName("ColumnSet")]
    public ColumnSetPayload? ColumnSet { get; set; }

    /// <summary>
    /// The business process flow instance to carry over to the created invoice, such as
    /// <c>new DataverseReference("opportunitysalesprocess", id)</c>.
    /// </summary>
    [JsonPropertyName("ProcessInstanceId")]
    public DataverseReference? ProcessInstanceId { get; set; }
}
