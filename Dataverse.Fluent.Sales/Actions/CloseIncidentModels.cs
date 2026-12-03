using System.Text.Json.Serialization;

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

    /// <summary>The case to resolve, as <c>/incidents(&lt;id&gt;)</c>.</summary>
    [JsonPropertyName("incidentid@odata.bind")]
    public required string IncidentODataBind { get; set; }
}

/// <summary>
/// Request payload for the CloseIncident unbound action.
/// </summary>
public class CloseIncidentRequest
{
    /// <summary>The case resolution activity the action creates. Its bind names the case.</summary>
    [JsonPropertyName("IncidentResolution")]
    public required IncidentResolutionRecord IncidentResolution { get; set; }

    /// <summary>The status reason of the resolved case: an <c>IncidentStatus</c> value of the Resolved state.</summary>
    [JsonPropertyName("Status")]
    public required int Status { get; set; }
}
