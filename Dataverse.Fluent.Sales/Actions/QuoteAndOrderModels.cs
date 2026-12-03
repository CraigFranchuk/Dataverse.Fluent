using System.Text.Json.Serialization;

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

    /// <summary>The quote to close, as <c>/quotes(&lt;id&gt;)</c>.</summary>
    [JsonPropertyName("quoteid@odata.bind")]
    public required string QuoteODataBind { get; set; }
}

/// <summary>
/// Request payload for the WinQuote unbound action. The quote must be active.
/// </summary>
public class WinQuoteRequest
{
    /// <summary>The quote close activity the action creates. Its bind names the quote.</summary>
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
    /// <summary>The quote close activity the action creates. Its bind names the quote.</summary>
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
    /// <summary>The record's type. CancelSalesOrder declares the parameter as any record, so the type must be sent.</summary>
    [JsonPropertyName("@odata.type")]
    public string ODataType { get; set; } = "Microsoft.Dynamics.CRM.orderclose";

    /// <summary>The subject of the activity the action creates.</summary>
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    /// <summary>The description of the activity the action creates.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>The actual end of the activity: the date the record is closed on.</summary>
    [JsonPropertyName("actualend")]
    public DateTime? ActualEnd { get; set; }

    /// <summary>The order to close, as <c>/salesorders(&lt;id&gt;)</c>.</summary>
    [JsonPropertyName("salesorderid@odata.bind")]
    public required string SalesOrderODataBind { get; set; }
}

/// <summary>
/// Request payload for the FulfillSalesOrder action, which is bound to the <c>salesorders</c> collection.
/// </summary>
public class FulfillSalesOrderRequest
{
    /// <summary>The order close activity the action creates. Its bind names the order.</summary>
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
    /// <summary>The order close activity the action creates. Its bind names the order.</summary>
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
}
