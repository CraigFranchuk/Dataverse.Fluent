using System.Text.Json.Serialization;
using Dataverse.Fluent;

namespace Dataverse.Fluent.Sales.Entities;

/// <summary>
/// Dynamics 365 Sales Price List entity (pricelevel).
/// Inherit from this class to add org-specific custom fields.
/// </summary>
[DataverseEntity("pricelevel", "pricelevels")]
public class PriceLevel
{
    [DataverseReadOnly(DataverseOperation.Create)]
    [JsonPropertyName("pricelevelid")]
    public virtual Guid PriceLevelId { get; set; }

    [JsonPropertyName("name")]
    public virtual string? Name { get; set; }

    [JsonPropertyName("description")]
    public virtual string? Description { get; set; }

    [JsonPropertyName("begindate")]
    public virtual DateTime? BeginDate { get; set; }

    [JsonPropertyName("enddate")]
    public virtual DateTime? EndDate { get; set; }

    // ───────────────────────── System fields ─────────────────────────

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    [JsonPropertyName("createdon")]
    public virtual DateTime CreatedOn { get; set; }

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    [JsonPropertyName("modifiedon")]
    public virtual DateTime ModifiedOn { get; set; }

    // Checked on 2026-12-03 (#182): Dataverse rejects statecode on a resolved case even when it is unchanged ("use
    // the CloseIncidentRequest message instead"), so SetFrom never writes the state. statuscode can be written on
    // create and update, and an unchanged one is accepted on every table, closed records included.
    /// <summary>
    /// The state, or <see langword="null"/> when it was not read. <c>SetFrom</c> never writes it: change it with
    /// the table's action, or with <c>Set(x =&gt; x.StateCode, state)</c> together with a status reason of that state.
    /// </summary>
    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    [JsonPropertyName("statecode")]
    public virtual PriceLevelState? StateCode { get; set; }

    /// <summary>
    /// The status reason, or <see langword="null"/> when it was not read. <c>SetFrom</c> writes it when it is set; on
    /// a create it must be a status reason of the state a new record starts in.
    /// </summary>
    [JsonPropertyName("statuscode")]
    public virtual PriceLevelStatus? StatusCode { get; set; }

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    [JsonPropertyName("versionnumber")]
    public virtual long? VersionNumber { get; set; }

    // ───────────────────────── Lookups ─────────────────────────

    /// <summary>The currency of the price list. Set on create; it cannot be changed afterwards.</summary>
    [DataverseReadOnly(DataverseOperation.Update)]
    [DataverseLookup("transactioncurrencyid", "transactioncurrencies")]
    public virtual Guid? TransactionCurrencyId { get; set; }
}
