using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Request payload for the CalculatePrice action, which is unbound (<c>POST CalculatePrice</c>): the record is named by
/// <see cref="Target"/>. It recalculates the price of an opportunity, a quote, a sales order or an invoice, or of one
/// of their product lines.
/// </summary>
/// <remarks>
/// With the system pricing calculation, Dataverse already recalculates a record's totals when a line changes; the action
/// runs the custom pricing an organisation has registered for it. Checked against Dataverse on 2026-12-03 (#180): the
/// action is unbound, takes <c>Target</c> and an optional <c>ParentId</c>, and accepts each of the four tables.
/// </remarks>
public class CalculatePriceRequest
{
    /// <summary>
    /// The record to recalculate. Build it with <see cref="ActionRecord.Reference{T}(Guid)"/>, such as
    /// <c>ActionRecord.Reference&lt;Quote&gt;(id)</c>.
    /// </summary>
    [JsonPropertyName("Target")]
    public JsonObject? Target { get; set; }

    /// <summary>The record a product line belongs to, such as the quote of a <c>quotedetail</c> target.</summary>
    [JsonPropertyName("ParentId")]
    public Guid? ParentId { get; set; }
}
