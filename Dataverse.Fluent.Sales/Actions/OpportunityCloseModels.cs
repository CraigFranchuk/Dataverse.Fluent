using System.Text.Json.Serialization;
using Dataverse.Fluent.Models;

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

    /// <summary>The ID of the opportunity to close. Set this, or <see cref="OpportunityReference"/> for one that does not exist yet.</summary>
    [JsonIgnore]
    public Guid OpportunityId { get; set; }

    /// <summary>
    /// The opportunity an earlier operation of the same batch changeset creates, in place of <see cref="OpportunityId"/>
    /// (the bind is <c>"$1"</c>; checked 2026-12-10). The request is for a batch: it cannot be sent on its own.
    /// </summary>
    [JsonIgnore]
    public BatchReference? OpportunityReference { get; set; }

    // The bind Dataverse reads: written when the request is built, so a record named twice or not at all fails there.
    [JsonInclude]
    [JsonPropertyName("opportunityid@odata.bind")]
    internal string OpportunityIdBind => RecordBind.Write("opportunities", OpportunityId, OpportunityReference, nameof(OpportunityId), nameof(OpportunityReference));
}

/// <summary>
/// Request payload for the WinOpportunity unbound action.
/// </summary>
public class WinOpportunityRequest
{
    /// <summary>The opportunity close activity the action creates. It names the opportunity by its ID.</summary>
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
    /// <summary>The opportunity close activity the action creates. It names the opportunity by its ID.</summary>
    [JsonPropertyName("OpportunityClose")]
    public required OpportunityCloseRecord OpportunityClose { get; set; }

    /// <summary>The status reason of the lost opportunity: an <c>OpportunityStatus</c> value of the Lost state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}
