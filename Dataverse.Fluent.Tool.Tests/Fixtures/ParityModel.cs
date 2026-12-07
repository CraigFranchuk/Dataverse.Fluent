using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tool.Tests.Fixtures;

// One property of every shape. This file is compiled into the tests, where the library classifies the type, and is
// embedded as text, where the scaffolder classifies its source: ParityTests holds the two to the same answer. Add a
// property here when either side learns a new shape.
#pragma warning disable CA1822, CA1051, IDE0032, IDE0044, CS0649, CS0169, CA1823

[DataverseEntity("incident", "incidents")]
public partial class ParityModel : ParityBase
{
    private const JsonIgnoreCondition Always = JsonIgnoreCondition.Always;
    private const JsonIgnoreCondition WhenNull = JsonIgnoreCondition.WhenWritingNull;
    private const string TitleColumn = "ticketnumber";

    private string? _backed;

    // ───── Columns ─────

    public string? Unmapped { get; set; }

    [JsonPropertyName("title")]
    public string? MappedByJson { get; set; }

    [DataverseColumn("description")]
    public string? MappedByColumn { get; set; }

    [DataverseColumn(TitleColumn)]
    public string? MappedByConstant { get; set; }

    // Both: [DataverseColumn] names the column, in either order.
    [JsonPropertyName("title")]
    [DataverseColumn("revenue")]
    public decimal? MappedByBoth { get; set; }

    [DataverseColumn("prioritycode")]
    [JsonPropertyName("title")]
    public int? MappedByBothColumnFirst { get; set; }

    // Its own converter: the type is the converter's to decide, so scaffold does not judge it.
    [DataverseColumn("incidentid")]
    [JsonConverter(typeof(ParityTextIdConverter))]
    public string? Converted { get; set; }

    // A converter on the property's type decides as one on the property does.
    [DataverseColumn("severitycode")]
    public ParityPriority? ConvertedByItsType { get; set; }

    [JsonPropertyName("_subjectid_value")]
    public Guid? LookupValue { get; set; }

    [JsonPropertyName("createdon@OData.Community.Display.V1.FormattedValue")]
    public string? Annotation { get; set; }

    public string? Backed
    {
        get => _backed;
        set => _backed = value;
    }

    public string? GetOnly { get; }

    public string? InitOnly { get; init; }

    public virtual string? Virtual { get; set; }

    public string? PrivateSetter { get; private set; }

    public string Computed => "computed";

    public string ComputedWithBody
    {
        get { return "computed"; }
    }

    // Computed, but mapped explicitly: a column the client writes.
    [DataverseColumn("productserialnumber")]
    public string MappedComputed => "computed";

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? IgnoredWhenNull { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Never)]
    public string? NeverIgnored { get; set; }

    [JsonIgnore(Condition = WhenNull)]
    public string? IgnoredWhenNullByConstant { get; set; }

    // ───── Ignored ─────

    [JsonIgnore]
    public string? Ignored { get; set; }

    [JsonIgnore(Condition = JsonIgnoreCondition.Always)]
    public string? IgnoredAlways { get; set; }

    [JsonIgnore(Condition = Always)]
    public string? IgnoredByConstant { get; set; }

    [JsonIgnore]
    public string IgnoredComputed => "computed";

    [JsonIgnore]
    [DataverseColumn("title")]
    public string? IgnoredAndMapped { get; set; }

    // Captures what the model does not map: filled on read, never selected or written.
    [JsonExtensionData]
    public Dictionary<string, System.Text.Json.JsonElement>? ExtensionData { get; set; }

    // ───── Lookups ─────

    [DataverseLookup("primarycontactid", "contacts")]
    public Guid? Lookup { get; set; }

    [DataverseLookup("customerid")]
    [DataverseLookupTarget("account", "accounts", "customerid_account")]
    [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
    public DataverseReference? PolymorphicLookup { get; set; }

    // ───── Related records ─────

    public ParityRelated? Related { get; set; }

    public List<ParityRelated>? RelatedList { get; set; }

    public ParityRelated[]? RelatedArray { get; set; }

    [JsonPropertyName("Incident_Tasks")]
    public IReadOnlyCollection<ParityRelated>? RelatedMapped { get; set; }

    // ───── Not part of the model ─────

    public static string? Static { get; set; }

    internal string? Internal { get; set; }

    protected string? Protected { get; set; }

    private string? Private { get; set; }

    public string? SetOnly
    {
        set => _backed = value;
    }
}

// Another part of the model: the library reads the type, wherever its properties are written.
public partial class ParityModel
{
    public string? InAnotherPart { get; set; }

    [DataverseColumn("responseby")]
    public override string? Overridden { get; set; }
}

public abstract class ParityBase
{
    public string? Inherited { get; set; }

    [DataverseColumn("createdon")]
    public DateTime? InheritedMapped { get; set; }

    // Declared again in the model: one property, with the model's mapping.
    [DataverseColumn("resolveby")]
    public virtual string? Overridden { get; set; }

    protected string? InheritedProtected { get; set; }
}

public sealed class ParityTextIdConverter : JsonConverter<string>
{
    public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
        => reader.GetString();

    public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options)
        => writer.WriteStringValue(value);
}

[JsonConverter(typeof(JsonStringEnumConverter<ParityPriority>))]
public enum ParityPriority
{
    High = 1
}

[EntitySet("contacts")]
public class ParityRelated
{
    public string? Name { get; set; }
}

// A record: the properties of its positional parameters are declared as parameters, not as properties.
[DataverseEntity("contact", "contacts")]
public sealed record ParityRecord(string? FirstName, [property: DataverseColumn("lastname")] string? Surname)
{
    [DataverseColumn("jobtitle")]
    public string? JobTitle { get; init; }

    public int? NumberOfChildren { get; init; }

    public string FullName => $"{FirstName} {Surname}";
}

// A model whose base class is generic: its properties are declared once, in ParityKeyed<TKey>.
[DataverseEntity("account", "accounts")]
public class ParityGeneric : ParityKeyed<Guid>
{
    public decimal? Revenue { get; set; }
}

public abstract class ParityKeyed<TKey>
{
    [DataverseColumn("accountid")]
    public TKey? Key { get; set; }

    [JsonPropertyName("name")]
    public string? Label { get; set; }

    public DateTime? CreatedOn { get; set; }
}
