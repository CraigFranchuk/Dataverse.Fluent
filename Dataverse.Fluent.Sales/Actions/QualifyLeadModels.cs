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
    /// contact the action creates, such as <c>DataverseReference.To&lt;Account&gt;(id)</c>.
    /// </summary>
    [JsonPropertyName("OpportunityCustomerId")]
    public DataverseReference? OpportunityCustomerId { get; set; }

    /// <summary>
    /// The currency of the created opportunity: <c>new DataverseReference("transactioncurrency", id)</c>.
    /// </summary>
    [JsonPropertyName("OpportunityCurrencyId")]
    public DataverseReference? OpportunityCurrencyId { get; set; }

    /// <summary>
    /// The campaign the lead came from: <c>new DataverseReference("campaign", id)</c>.
    /// </summary>
    [JsonPropertyName("SourceCampaignId")]
    public DataverseReference? SourceCampaignId { get; set; }

    /// <summary>
    /// The business process flow instance to carry over to the created opportunity, such as
    /// <c>new DataverseReference("leadtoopportunitysalesprocess", id)</c>. Without it, Dataverse carries over the
    /// lead's own flow (checked 2026-12-03, #196).
    /// </summary>
    [JsonPropertyName("ProcessInstanceId")]
    public DataverseReference? ProcessInstanceId { get; set; }
}

/// <summary>
/// Response from the QualifyLead action: the records it created, in the order Dataverse returned them.
/// </summary>
/// <remarks>
/// <c>sales.QualifyLead(...).ExecuteAsync()</c> returns it. When the action is queued in a batch, read it from the
/// operation's result, where it is <see langword="null"/> for an operation without a body:
/// <code>
/// var result = await client.Batch()
///     .Add(await sales.QualifyLead(leadId).ToRequestAsync(), out var qualify)
///     .ExecuteAsync();
/// result.ThrowIfAnyFailed();
/// QualifyLeadResponse? qualified = result[qualify].GetEntity&lt;QualifyLeadResponse&gt;();
/// </code>
/// Either way a created record without its type or its primary key throws <see cref="System.Text.Json.JsonException"/>.
/// <para>
/// Needs live check (#384): a QualifyLead in a batch has not been run against a live environment. That the operation
/// answers with the action's body, the created records in <c>value</c>, is not yet confirmed.
/// </para>
/// <para>
/// The class is read from the action's response, so it serializes in that shape too: a <c>value</c> array of records,
/// each with its <c>@odata.type</c> and its primary key, not a <c>CreatedEntities</c> property. To store or return the
/// created records as JSON of your own shape, map them to a type of your own.
/// </para>
/// </remarks>
public class QualifyLeadResponse
{
    /// <summary>The account, contact and opportunity the action created, as many as it was asked to create.</summary>
    [JsonPropertyName("value")]
    [CreatedRecords]
    public IReadOnlyList<DataverseReference> CreatedEntities { get; init; } = [];
}
