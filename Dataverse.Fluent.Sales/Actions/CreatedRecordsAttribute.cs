using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Reads the records an action created, which Dataverse returns as <c>Collection(mscrm.crmbaseentity)</c>, as
/// references: each record carries its type in <c>@odata.type</c> and is keyed by <c>"&lt;logicalname&gt;id"</c>. On the
/// property, so the response class is read the same way by a direct call and from a batch result (#384).
/// </summary>
/// <remarks>
/// The messages do not name the response: a direct call prefixes "The response of 'QualifyLead' cannot be read as
/// QualifyLeadResponse: ", and a batch read adds nothing.
/// </remarks>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class CreatedRecordsAttribute : JsonConverterAttribute
{
    private const string TypePrefix = "#Microsoft.Dynamics.CRM.";

    public override JsonConverter CreateConverter(Type typeToConvert) => new Converter();

    private sealed class Converter : JsonConverter<IReadOnlyList<DataverseReference>>
    {
        // "value": null reads as no records, like a body without "value".
        public override bool HandleNull => true;

        // Until #185 a record that could not be identified was returned with an empty ID; it throws.
        public override IReadOnlyList<DataverseReference> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var created = new List<DataverseReference>();
            if (JsonNode.Parse(ref reader) is not JsonArray records)
                return created;

            foreach (var record in records.OfType<JsonObject>())
            {
                var odataType = record["@odata.type"] is JsonValue type && type.TryGetValue<string>(out var t) ? t : null;
                var logicalName = odataType?[(odataType.LastIndexOf('.') + 1)..];
                if (string.IsNullOrEmpty(logicalName))
                    throw new JsonException("A record created by QualifyLead has no @odata.type.");

                if (record[logicalName + "id"] is not JsonValue key || !key.TryGetValue<string>(out var text)
                    || !Guid.TryParse(text, out var id) || id == Guid.Empty)
                {
                    throw new JsonException($"The {logicalName} created by QualifyLead has no '{logicalName}id'.");
                }

                created.Add(new DataverseReference(logicalName, id));
            }

            return created;
        }

        // The shape Read takes, so a response that is serialized (a cache, a test) reads back the same.
        public override void Write(Utf8JsonWriter writer, IReadOnlyList<DataverseReference> value, JsonSerializerOptions options)
        {
            if (value is null)
            {
                writer.WriteNullValue();
                return;
            }

            writer.WriteStartArray();
            foreach (var record in value)
            {
                if (record is null)
                    continue;
                if (string.IsNullOrEmpty(record.LogicalName))
                    throw new JsonException("A created record without its table cannot be written.");

                writer.WriteStartObject();
                writer.WriteString("@odata.type", TypePrefix + record.LogicalName);
                writer.WriteString(record.LogicalName + "id", record.Id);
                writer.WriteEndObject();
            }

            writer.WriteEndArray();
        }
    }
}
