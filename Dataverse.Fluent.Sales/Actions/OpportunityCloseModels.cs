using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Represents an opportunity close activity record used in WinOpportunity and LoseOpportunity actions.
/// </summary>
public class OpportunityCloseRecord
{
    /// <summary>The subject of the activity the action creates.</summary>
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    /// <summary>The actual revenue of the closed opportunity.</summary>
    [JsonPropertyName("actualrevenue")]
    public decimal? ActualRevenue { get; set; }

    /// <summary>The actual end of the activity: the date the record is closed on.</summary>
    [JsonPropertyName("actualend")]
    public DateTime? ActualEnd { get; set; }

    /// <summary>The description of the activity the action creates.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>The opportunity to close, as <c>/opportunities(&lt;id&gt;)</c>.</summary>
    [JsonPropertyName("opportunityid@odata.bind")]
    public required string OpportunityODataBind { get; set; }
}

/// <summary>
/// Request payload for the WinOpportunity unbound action.
/// </summary>
public class WinOpportunityRequest
{
    /// <summary>The opportunity close activity the action creates. Its bind names the opportunity.</summary>
    [JsonPropertyName("OpportunityClose")]
    public required OpportunityCloseRecord OpportunityClose { get; set; }

    /// <summary>The status reason of the won opportunity: an <c>OpportunityStatus</c> value of the Won state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}

/// <summary>
/// Request payload for the LoseOpportunity unbound action.
/// </summary>
public class LoseOpportunityRequest
{
    /// <summary>The opportunity close activity the action creates. Its bind names the opportunity.</summary>
    [JsonPropertyName("OpportunityClose")]
    public required OpportunityCloseRecord OpportunityClose { get; set; }

    /// <summary>The status reason of the lost opportunity: an <c>OpportunityStatus</c> value of the Lost state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}
