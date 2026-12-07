using System.Collections;
using System.Text.Json.Nodes;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// What the action and function builders share about parameter values.
/// </summary>
internal static class OperationParameters
{
    /// <summary>Whether <paramref name="value"/> is an enum, or a collection of enums.</summary>
    public static bool IsEnumParameter(object? value) => value switch
    {
        Enum => true,
        string => false,
        IEnumerable => value.GetType() is var type
            && (type.IsArray ? type.GetElementType()!
                : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0]) is { } element
            && (Nullable.GetUnderlyingType(element) ?? element).IsEnum,
        _ => false,
    };

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Text.Json.Serialization.JsonConverter, System.Text.Json.JsonSerializerOptions> ConverterOptions = [];

    /// <summary>The payload options with <paramref name="converter"/> added, to write one value with a property's own converter.</summary>
    public static System.Text.Json.JsonSerializerOptions OptionsWith(System.Text.Json.Serialization.JsonConverter converter)
        => ConverterOptions.GetValue(converter,
            static c => new System.Text.Json.JsonSerializerOptions(JsonDefaults.PayloadSerialization) { Converters = { c } });

    /// <summary>Writes a collection of enums as a JSON array of member names.</summary>
    public static JsonArray EnumMemberNamesArray(IEnumerable items)
        => new(items.Cast<Enum?>().Select(e => e is null ? null : (JsonNode)JsonValue.Create(EnumMemberNames.Format(e))).ToArray());
}
