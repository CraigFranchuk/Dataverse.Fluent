using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>An account with about twenty mapped columns, a lookup and a collection navigation.</summary>
[DataverseEntity("account", "accounts")]
public class Account
{
    [DataverseColumn("accountid")] public Guid AccountId { get; set; }
    [DataverseColumn("name")] public string? Name { get; set; }
    [DataverseColumn("accountnumber")] public string? AccountNumber { get; set; }
    [DataverseColumn("revenue")] public decimal? Revenue { get; set; }
    [DataverseColumn("numberofemployees")] public int? NumberOfEmployees { get; set; }
    [DataverseColumn("createdon")] public DateTime? CreatedOn { get; set; }
    [DataverseColumn("modifiedon")] public DateTime? ModifiedOn { get; set; }
    [DataverseColumn("statecode")] public int? StateCode { get; set; }
    [DataverseColumn("statuscode")] public int? StatusCode { get; set; }
    [DataverseColumn("telephone1")] public string? Telephone1 { get; set; }
    [DataverseColumn("emailaddress1")] public string? EmailAddress1 { get; set; }
    [DataverseColumn("websiteurl")] public string? WebsiteUrl { get; set; }
    [DataverseColumn("address1_line1")] public string? Address1Line1 { get; set; }
    [DataverseColumn("address1_city")] public string? Address1City { get; set; }
    [DataverseColumn("address1_stateorprovince")] public string? Address1State { get; set; }
    [DataverseColumn("address1_postalcode")] public string? Address1PostalCode { get; set; }
    [DataverseColumn("address1_country")] public string? Address1Country { get; set; }
    [DataverseColumn("description")] public string? Description { get; set; }
    [DataverseColumn("creditlimit")] public decimal? CreditLimit { get; set; }
    [DataverseColumn("industrycode")] public int? IndustryCode { get; set; }
    [DataverseLookup("primarycontactid", "contacts")] public Guid? PrimaryContactId { get; set; }
    [DataverseColumn("contact_customer_accounts")] public List<Contact>? Contacts { get; set; }
}

/// <summary>A contact, expanded from <see cref="Account.Contacts"/>.</summary>
[DataverseEntity("contact", "contacts")]
public class Contact
{
    [DataverseColumn("contactid")] public Guid ContactId { get; set; }
    [DataverseColumn("fullname")] public string? FullName { get; set; }
    [DataverseColumn("firstname")] public string? FirstName { get; set; }
    [DataverseColumn("lastname")] public string? LastName { get; set; }
    [DataverseColumn("emailaddress1")] public string? EmailAddress1 { get; set; }
    [DataverseColumn("telephone1")] public string? Telephone1 { get; set; }
    [DataverseColumn("jobtitle")] public string? JobTitle { get; set; }
    [DataverseColumn("createdon")] public DateTime? CreatedOn { get; set; }
}

/// <summary>A record with a property that has a converter of its own.</summary>
[DataverseEntity("invoice", "invoices")]
public class Invoice
{
    [DataverseColumn("invoiceid")] public Guid InvoiceId { get; set; }
    [DataverseColumn("name")] public string? Name { get; set; }

    [DataverseColumn("duedate")]
    [JsonConverter(typeof(DateOnlyText))]
    public DateTime? DueDate { get; set; }
}

/// <summary>Writes a date-time as a date (<c>2026-12-31</c>), as a date-only column takes it.</summary>
public sealed class DateOnlyText : JsonConverter<DateTime?>
{
    public override DateTime? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        => reader.TokenType == JsonTokenType.Null ? null : DateTime.Parse(reader.GetString()!, CultureInfo.InvariantCulture);

    public override void Write(Utf8JsonWriter writer, DateTime? value, JsonSerializerOptions options)
    {
        if (value is { } date)
            writer.WriteStringValue(date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        else
            writer.WriteNullValue();
    }
}
