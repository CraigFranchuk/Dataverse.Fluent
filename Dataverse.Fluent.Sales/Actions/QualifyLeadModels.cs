using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Request payload for the QualifyLead action, which is bound to the lead
/// (<c>leads(&lt;id&gt;)/Microsoft.Dynamics.CRM.QualifyLead</c>); the lead is identified by the URL, not the payload.
/// </summary>
public class QualifyLeadRequest
{
    /// <summary>Whether to create an account from the lead.</summary>
    [JsonPropertyName("CreateAccount")]
    public bool CreateAccount { get; set; }

    /// <summary>Whether to create a contact from the lead.</summary>
    [JsonPropertyName("CreateContact")]
    public bool CreateContact { get; set; }

    /// <summary>Whether to create an opportunity from the lead.</summary>
    [JsonPropertyName("CreateOpportunity")]
    public bool CreateOpportunity { get; set; }

    /// <summary>The status reason of the qualified lead: a <c>LeadStatus</c> value of the Qualified state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }

    /// <summary>
    /// An existing account or contact to make the customer of the created opportunity, instead of the account or
    /// contact the action creates. Build it with <see cref="ActionRecord.Reference{T}(Guid)"/>.
    /// </summary>
    [JsonPropertyName("OpportunityCustomerId")]
    public JsonObject? OpportunityCustomerId { get; set; }

    /// <summary>
    /// The currency of the created opportunity. Build it with <c>ActionRecord.Reference("transactioncurrency", id)</c>.
    /// </summary>
    [JsonPropertyName("OpportunityCurrencyId")]
    public JsonObject? OpportunityCurrencyId { get; set; }

    /// <summary>
    /// The campaign the lead came from. Build it with <c>ActionRecord.Reference("campaign", id)</c>.
    /// </summary>
    [JsonPropertyName("SourceCampaignId")]
    public JsonObject? SourceCampaignId { get; set; }
}

/// <summary>
/// Response from the QualifyLead action: the records it created, in the order Dataverse returned them.
/// </summary>
public class QualifyLeadResponse
{
    /// <summary>The account, contact and opportunity the action created, as many as it was asked to create.</summary>
    public IReadOnlyList<DataverseReference> CreatedEntities { get; init; } = [];
}
