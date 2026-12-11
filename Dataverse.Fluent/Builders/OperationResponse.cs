using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Reads the response of an action or a function as the type the caller asked for.
/// </summary>
/// <remarks>
/// <para>
/// Dataverse answers with a JSON object. One that returns a complex type or a record is that object
/// (<c>{"@odata.context":...,"TimeZoneCode":4}</c>); one that returns a collection or a single value wraps it in
/// <c>value</c> (<c>{"@odata.context":...,"value":[...]}</c>). A collection or value type is therefore read from
/// <c>value</c>, and any other type from the whole body.
/// </para>
/// <para>
/// No body, and an empty object (<c>{}</c>), which Dataverse returns for an action without a result, read as
/// <c>default</c>. A body that cannot be read as the type throws <see cref="JsonException"/> naming the operation
/// and the type.
/// </para>
/// </remarks>
internal static class OperationResponse
{
    /// <summary>
    /// The <c>Prefer</c> value an action or a function must send for its response to be read as
    /// <paramref name="responseType"/>, or <see langword="null"/> when it needs none: the lookup table annotation when
    /// the response is a mapped record, or a collection of one, with a polymorphic lookup. Without it a
    /// <see cref="DataverseReference"/> is read without its table and cannot be written back.
    /// </summary>
    /// <remarks>
    /// Checked on 2026-12-02 (#178): <c>ConvertQuoteToSalesOrder</c> and <c>ConvertSalesOrderToInvoice</c> return
    /// <c>_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname</c> and the owner's only when the preference is
    /// sent, with all columns or a partial column set. Functions accept it (<c>InitializeFrom</c>,
    /// <c>RetrieveUserQueues</c>), but no function was found that returns a lookup value, so its effect there is
    /// unverified.
    /// </remarks>
    public static string? PreferenceFor(Type responseType)
    {
        var type = Nullable.GetUnderlyingType(responseType) ?? responseType;
        if (IsRawJson(type) || type == typeof(string))
            return null;

        var typeInfo = JsonDefaults.CaseInsensitive.GetTypeInfo(type);
        if (typeInfo.Kind == JsonTypeInfoKind.Enumerable && typeInfo.ElementType is { } element)
            type = Nullable.GetUnderlyingType(element) ?? element;

        return DataverseEntityMapping.IsMappedToTable(type) ? ODataPaging.IncludeAnnotationsPreference(type, formattedValues: false) : null;
    }

    /// <summary>
    /// Whether <paramref name="body"/> is an empty JSON object (<c>{}</c>, whatever its white space), which Dataverse
    /// returns for an action without a result. A body that is not valid JSON is not empty: reading it reports the error.
    /// </summary>
    public static bool IsEmptyObject(string body)
    {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(body));
        try
        {
            return reader.Read() && reader.TokenType == JsonTokenType.StartObject
                && reader.Read() && reader.TokenType == JsonTokenType.EndObject;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>Reads <paramref name="response"/> as <typeparamref name="T"/>.</summary>
    /// <exception cref="JsonException">The body cannot be read as <typeparamref name="T"/>.</exception>
    public static async Task<T?> ReadAsync<T>(DataverseResponse response, string operation, CancellationToken ct)
        => Read<T>(await response.ReadJsonNodeAsync(ct).ConfigureAwait(false), operation);

    /// <summary>Reads a parsed body as <typeparamref name="T"/>.</summary>
    /// <exception cref="JsonException">The body cannot be read as <typeparamref name="T"/>.</exception>
    public static T? Read<T>(JsonNode? body, string operation)
    {
        if (body is null or JsonObject { Count: 0 })
            return default;

        var source = body;
        var shape = ShapeOf(typeof(T));

        if (body is JsonObject wrapper)
        {
            if (shape != Shape.Whole)
            {
                if (wrapper.TryGetPropertyValue("value", out var value))
                {
                    if (value is null)
                        return default;
                    source = value;
                }
                else if (shape == Shape.Collection)
                {
                    throw Unreadable<T>(operation, "the response is a JSON object without a 'value' property, so it is not a collection", null);
                }
            }
        }
        else if (shape == Shape.Whole && !IsRawJson(typeof(T)))
        {
            throw Unreadable<T>(operation, $"the response is a JSON {Describe(body)}, not an object", null);
        }

        try
        {
            return source.Deserialize<T>(JsonDefaults.CaseInsensitive);
        }
        catch (JsonException ex)
        {
            throw Unreadable<T>(operation, ex.Message, ex);
        }
    }

    private enum Shape
    {
        /// <summary>Read from the whole body: a class, a dictionary, or raw JSON.</summary>
        Whole,

        /// <summary>Read from <c>value</c>, which must be there.</summary>
        Collection,

        /// <summary>A single value or a type with its own converter: read from <c>value</c> when the body has one.</summary>
        Value
    }

    private static Shape ShapeOf(Type type)
    {
        if (type == typeof(JsonArray))
            return Shape.Collection;
        if (IsRawJson(type))
            return Shape.Whole;

        return JsonDefaults.CaseInsensitive.GetTypeInfo(type).Kind switch
        {
            JsonTypeInfoKind.Enumerable => Shape.Collection,
            JsonTypeInfoKind.None => Shape.Value,
            _ => Shape.Whole
        };
    }

    private static bool IsRawJson(Type type)
        => type == typeof(object) || type == typeof(JsonElement) || type == typeof(JsonDocument) || typeof(JsonNode).IsAssignableFrom(type);

    private static string Describe(JsonNode node) => node switch
    {
        JsonArray => "array",
        JsonObject => "object",
        _ => "value"
    };

    private static JsonException Unreadable<T>(string operation, string reason, Exception? inner)
        => new($"The response of '{operation}' cannot be read as {CSharpTypeName.Of(typeof(T))}: {reason}", inner);
}
