using System.Text.Json.Serialization;
using Dataverse.Fluent;

namespace Dataverse.Fluent.Sales.Entities;

/// <summary>
/// Dynamics 365 Sales Account entity (account).
/// Inherit from this class to add org-specific custom fields.
/// </summary>
[DataverseEntity("account", "accounts")]
public class Account
{
    [DataverseReadOnly(DataverseOperation.Create)]
    [JsonPropertyName("accountid")]
    public virtual Guid AccountId { get; set; }

    [JsonPropertyName("name")]
    public virtual string? Name { get; set; }

    [JsonPropertyName("accountnumber")]
    public virtual string? AccountNumber { get; set; }

    [JsonPropertyName("revenue")]
    public virtual decimal? Revenue { get; set; }

    [JsonPropertyName("numberofemployees")]
    public virtual int? NumberOfEmployees { get; set; }

    [JsonPropertyName("industrycode")]
    public virtual Industry? IndustryCode { get; set; }

    [JsonPropertyName("description")]
    public virtual string? Description { get; set; }

    [JsonPropertyName("websiteurl")]
    public virtual string? WebsiteUrl { get; set; }

    [JsonPropertyName("telephone1")]
    public virtual string? PhoneNumber { get; set; }

    [JsonPropertyName("telephone2")]
    public virtual string? OtherPhone { get; set; }

    [JsonPropertyName("fax")]
    public virtual string? Fax { get; set; }

    [JsonPropertyName("emailaddress1")]
    public virtual string? EmailAddress { get; set; }

    // ───────────────────────── Address fields ─────────────────────────

    [JsonPropertyName("address1_line1")]
    public virtual string? Address1Line1 { get; set; }

    [JsonPropertyName("address1_line2")]
    public virtual string? Address1Line2 { get; set; }

    [JsonPropertyName("address1_city")]
    public virtual string? Address1City { get; set; }

    [JsonPropertyName("address1_stateorprovince")]
    public virtual string? Address1StateOrProvince { get; set; }

    [JsonPropertyName("address1_postalcode")]
    public virtual string? Address1PostalCode { get; set; }

    [JsonPropertyName("address1_country")]
    public virtual string? Address1Country { get; set; }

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
    public virtual AccountState? StateCode { get; set; }

    /// <summary>
    /// The status reason, or <see langword="null"/> when it was not read. <c>SetFrom</c> writes it when it is set; on
    /// a create it must be a status reason of the state a new record starts in.
    /// </summary>
    [JsonPropertyName("statuscode")]
    public virtual AccountStatus? StatusCode { get; set; }

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    [JsonPropertyName("versionnumber")]
    public virtual long? VersionNumber { get; set; }

    // ───────────────────────── Lookups ─────────────────────────

    [DataverseLookup("primarycontactid", "contacts")]
    public virtual Guid? PrimaryContactId { get; set; }

    [DataverseLookup("parentaccountid", "accounts")]
    public virtual Guid? ParentAccountId { get; set; }

    /// <summary>
    /// The owner, a user or a team. <c>SetFrom</c> sends it on create only, so writing back a retrieved record never
    /// reassigns the record; assign an existing record with <c>Set(x =&gt; x.OwnerId, reference)</c>.
    /// </summary>
    [DataverseReadOnly(DataverseOperation.Update)]
    [DataverseLookup("ownerid")]
    [DataverseLookupTarget("systemuser", "systemusers", "ownerid")]
    [DataverseLookupTarget("team", "teams", "ownerid")]
    public virtual DataverseReference? OwnerId { get; set; }

    // ───────────────────────── Navigation properties ─────────────────────────

    /// <summary>
    /// Related contacts (1:N). Populated when $expand=contact_customer_accounts is used.
    /// </summary>
    [JsonPropertyName("contact_customer_accounts")]
    public virtual List<Contact>? Contacts { get; set; }

    /// <summary>
    /// Related opportunities (1:N). Populated when $expand=opportunity_customer_accounts is used.
    /// </summary>
    [JsonPropertyName("opportunity_customer_accounts")]
    public virtual List<Opportunity>? Opportunities { get; set; }
}
