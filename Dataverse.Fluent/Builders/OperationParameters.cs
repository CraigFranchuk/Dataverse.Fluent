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

    /// <summary>
    /// Throws when <paramref name="value"/> is a <see cref="DataverseReference"/>, which cannot be written as a
    /// parameter.
    /// </summary>
    /// <remarks>
    /// Checked on 2026-12-02 (#164): an entity parameter of an action or a function is read as
    /// <c>{"@odata.id":"accounts(id)"}</c> or as <c>{"accountid":"id","@odata.type":"Microsoft.Dynamics.CRM.account"}</c>.
    /// A reference holds neither the entity set nor the primary key column, and serialized as it is
    /// (<c>{"LogicalName":...,"Id":...}</c>) both reject it: "The property 'LogicalName' does not exist on type
    /// 'Microsoft.Dynamics.CRM.crmbaseentity'".
    /// </remarks>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a <see cref="DataverseReference"/>.</exception>
    public static void ThrowIfReference(string parameterName, object? value)
    {
        if (value is not DataverseReference reference)
            return;

        var table = reference.LogicalName ?? "account";
        throw new ArgumentException(
            $"A DataverseReference cannot be passed as the parameter '{parameterName}': it holds the table's logical name, and " +
            "Dataverse needs the record's entity set or primary key column. Pass the record as " +
            $"new Dictionary<string, object> {{ [\"@odata.id\"] = \"<entity set>({reference.Id})\" }}, or as " +
            $"new Dictionary<string, object> {{ [\"<primary key column>\"] = id, [\"@odata.type\"] = \"Microsoft.Dynamics.CRM.{table}\" }}.",
            nameof(value));
    }
}
