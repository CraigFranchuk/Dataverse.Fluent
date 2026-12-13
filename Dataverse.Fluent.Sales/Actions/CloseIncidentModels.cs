using System.Text.Json.Serialization;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Represents an incident resolution activity record used in the CloseIncident action.
/// </summary>
public class IncidentResolutionRecord
{
    /// <summary>The subject of the activity the action creates.</summary>
    [JsonPropertyName("subject")]
    public string Subject { get; set; } = string.Empty;

    /// <summary>The description of the activity the action creates.</summary>
    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>The time spent on the case, in minutes.</summary>
    [JsonPropertyName("timespent")]
    public int? TimeSpent { get; set; }

    /// <summary>The ID of the case to resolve. Set this, or <see cref="IncidentReference"/> for one that does not exist yet.</summary>
    [JsonIgnore]
    public Guid IncidentId { get; set; }

    /// <summary>
    /// The case an earlier operation of the same batch changeset creates, in place of <see cref="IncidentId"/>
    /// (the bind is <c>"$1"</c>; checked 2026-12-10). The request is for a batch: it cannot be sent on its own.
    /// </summary>
    [JsonIgnore]
    public BatchReference? IncidentReference { get; set; }

    // The bind Dataverse reads: written when the request is built, so a record named twice or not at all fails there.
    [JsonInclude]
    [JsonPropertyName("incidentid@odata.bind")]
    internal string IncidentIdBind => RecordBind.Write("incidents", IncidentId, IncidentReference, nameof(IncidentId), nameof(IncidentReference));
}

/// <summary>
/// Request payload for the CloseIncident unbound action.
/// </summary>
public class CloseIncidentRequest
{
    /// <summary>The case resolution activity the action creates. It names the case by its ID.</summary>
    [JsonPropertyName("IncidentResolution")]
    public required IncidentResolutionRecord IncidentResolution { get; set; }

    /// <summary>The status reason of the resolved case: an <c>IncidentStatus</c> value of the Resolved state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}
