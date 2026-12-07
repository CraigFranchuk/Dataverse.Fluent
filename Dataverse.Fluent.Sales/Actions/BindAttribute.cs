using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Sales.Actions;

/// <summary>
/// Writes a close record's <see cref="Guid"/> as the bind Dataverse reads, <c>"/opportunities(id)"</c>, so the public
/// property is the record's ID and no OData is written by hand (#196).
/// </summary>
[AttributeUsage(AttributeTargets.Property)]
internal sealed class BindAttribute(string entitySet) : JsonConverterAttribute
{
    public override JsonConverter CreateConverter(Type typeToConvert) => new Converter(entitySet);

    private sealed class Converter(string entitySet) : JsonConverter<Guid>
    {
        private readonly string _prefix = $"/{entitySet}(";

        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var bind = reader.GetString();
            return bind is not null && bind.StartsWith(_prefix, StringComparison.Ordinal) && bind.EndsWith(')')
                && Guid.TryParse(bind.AsSpan(_prefix.Length, bind.Length - _prefix.Length - 1), out var id)
                ? id
                : throw new JsonException($"'{bind}' is not a bind of the form {_prefix}<id>).");
        }

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
            => writer.WriteStringValue($"{_prefix}{value})");
    }
}
