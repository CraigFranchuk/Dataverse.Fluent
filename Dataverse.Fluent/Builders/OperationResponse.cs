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
