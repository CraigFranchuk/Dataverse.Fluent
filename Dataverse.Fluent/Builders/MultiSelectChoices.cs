using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// A multi-select choice column, which the Web API reads and writes as text such as <c>"100000000,100000001"</c>, mapped
/// as a collection of the choice's values: an array, a <see cref="List{T}"/> or an interface it implements, of an enum
/// or an integer type. No other column holds a collection of numbers, so the property's type is enough to tell.
/// </summary>
/// <remarks>
/// Checked against a live environment on 2026-12-01 (see MultiSelectContractTests): Dataverse returns the values sorted
/// and without duplicates, accepts them in any order and with spaces, rejects an empty string (400 0x80060888) and a
/// JSON array or number (400 0x80048d19), and clears the column for <c>null</c>. So an empty collection is written as
/// <c>null</c>.
/// </remarks>
internal static class MultiSelectChoices
{
    /// <summary>Whether <paramref name="type"/> maps a multi-select column, and the type of its values.</summary>
    public static bool TryGetValueType(Type type, out Type valueType)
    {
        valueType = typeof(void);
        Type? element = null;

        if (type.IsArray && type.GetArrayRank() == 1)
        {
            element = type.GetElementType();
        }
        else if (type.IsGenericType && type.GetGenericArguments() is [var argument])
        {
            var definition = type.GetGenericTypeDefinition();
            if (definition == typeof(List<>) || definition == typeof(IEnumerable<>) || definition == typeof(ICollection<>)
                || definition == typeof(IList<>) || definition == typeof(IReadOnlyCollection<>) || definition == typeof(IReadOnlyList<>))
            {
                element = argument;
            }
        }

        if (element is null || !IsChoiceValue(element))
            return false;

        valueType = element;
        return true;
    }

    /// <summary>A converter for a property of <paramref name="type"/>, or <see langword="null"/> when it does not map a multi-select column.</summary>
    public static JsonConverter? CreateConverter(Type type)
        => TryGetValueType(type, out var value)
            ? (JsonConverter)Activator.CreateInstance(typeof(Converter<,>).MakeGenericType(type, value))!
            : null;

    private static bool IsChoiceValue(Type type)
        => type.IsEnum || Type.GetTypeCode(type) is TypeCode.SByte or TypeCode.Byte or TypeCode.Int16 or TypeCode.UInt16
            or TypeCode.Int32 or TypeCode.UInt32 or TypeCode.Int64 or TypeCode.UInt64;

    /// <summary>The values as Dataverse writes them, <c>"1,3"</c>.</summary>
    public static string Format(System.Collections.IEnumerable values)
    {
        var text = new StringBuilder();
        foreach (var value in values)
        {
            if (text.Length > 0)
                text.Append(',');
            text.Append(Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture));
        }

        return text.ToString();
    }

    private sealed class Converter<TCollection, TValue> : JsonConverter<TCollection> where TValue : struct
    {
        public override TCollection? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException($"A multi-select choice column is read as text such as \"1,3\", not {reader.TokenType}.");

            var values = new List<TValue>();
            foreach (var part in reader.GetString()!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!long.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number))
                    throw new JsonException($"'{part}' is not a choice value: a multi-select choice column is read as text such as \"1,3\".");

                values.Add(typeof(TValue).IsEnum
                    ? (TValue)Enum.ToObject(typeof(TValue), number)
                    : (TValue)Convert.ChangeType(number, typeof(TValue), CultureInfo.InvariantCulture));
            }

            return typeof(TCollection).IsArray ? (TCollection)(object)values.ToArray() : (TCollection)(object)values;
        }

        public override void Write(Utf8JsonWriter writer, TCollection value, JsonSerializerOptions options)
        {
            var text = value is null ? "" : Format((System.Collections.IEnumerable)value);

            // Dataverse rejects "" for a multi-select column; null is what clears it.
            if (text.Length == 0)
                writer.WriteNullValue();
            else
                writer.WriteStringValue(text);
        }
    }
}
