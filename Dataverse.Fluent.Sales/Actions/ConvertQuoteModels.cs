using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Request payload for the ConvertQuoteToSalesOrder action.
/// </summary>
public class ConvertQuoteToSalesOrderRequest
{
    /// <summary>The quote to convert: a won quote, or an active one that the same call closes as won (see <see cref="QuoteCloseDate"/>).</summary>
    [JsonPropertyName("QuoteId")]
    public required Guid QuoteId { get; set; }

    /// <summary>The columns of the created order to return.</summary>
    [JsonPropertyName("ColumnSet")]
    public ColumnSetPayload? ColumnSet { get; set; }

    /// <summary>When set, an active quote is closed as won on this date as part of the conversion.</summary>
    [JsonPropertyName("QuoteCloseDate")]
    public DateTimeOffset? QuoteCloseDate { get; set; }

    /// <summary>The status reason to close the quote with: a <c>QuoteStatus</c> value of the Won state.</summary>
    [JsonPropertyName("QuoteCloseStatus")]
    public int? QuoteCloseStatus { get; set; }

    /// <summary>The subject of the quote close activity.</summary>
    [JsonPropertyName("QuoteCloseSubject")]
    public string? QuoteCloseSubject { get; set; }

    /// <summary>The description of the quote close activity.</summary>
    [JsonPropertyName("QuoteCloseDescription")]
    public string? QuoteCloseDescription { get; set; }

    /// <summary>
    /// The business process flow instance to carry over to the created order, such as
    /// <c>new DataverseReference("opportunitysalesprocess", id)</c>.
    /// </summary>
    [JsonPropertyName("ProcessInstanceId")]
    public DataverseReference? ProcessInstanceId { get; set; }
}

/// <summary>
/// Represents the column set for specifying which columns to return.
/// </summary>
public class ColumnSetPayload
{
    /// <summary>Whether to return every column of the created record.</summary>
    [JsonPropertyName("AllColumns")]
    public bool AllColumns { get; set; }

    /// <summary>The logical names of the columns to return, when <see cref="AllColumns"/> is <see langword="false"/>.</summary>
    [JsonPropertyName("Columns")]
    public List<string>? Columns { get; set; }
}
