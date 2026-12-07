using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Serializes a POCO into the JSON body of a write: columns mapped by the name resolvers, <see langword="null"/>
/// properties left out, lookups written as <c>@odata.bind</c>, and properties marked <see cref="DataverseReadOnlyAttribute"/>
/// for the operation removed. Shared by the batch, bulk and deep insert builders so that all write a record the same way.
/// </summary>
internal static class EntityPayload
{
    /// <summary>
    /// Serializes <paramref name="entity"/>, removing the properties that are read-only for any of
    /// <paramref name="operations"/>.
    /// </summary>
    /// <remarks>
    /// Operations that can update a record pass both Create and Update: a property marked read-only for Create only
    /// (e.g. statecode) must not send its default value over an existing record.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A polymorphic lookup that is written holds a reference it cannot
    /// bind (see <see cref="UnwritableReferences"/>).</exception>
    internal static JsonNode Serialize<T>(T entity, params DataverseOperation[] operations) where T : class
        => Serialize(entity, typeof(T), operations);

    /// <inheritdoc cref="Serialize{T}(T, DataverseOperation[])"/>
    /// <param name="entity">The record.</param>
    /// <param name="type">The type <paramref name="entity"/> is serialized as, usually its runtime type.</param>
    /// <param name="operations">The operations whose read-only properties are removed.</param>
    internal static JsonNode Serialize(object entity, Type type, params DataverseOperation[] operations)
    {
        JsonNode? serialized;
        using (var unwritable = UnwritableReferences.Collect())
        {
            serialized = JsonSerializer.SerializeToNode(entity, type, JsonDefaults.EntityPayload);
            if (serialized is not JsonObject)
                unwritable.ThrowFirst();

            foreach (var (member, error) in unwritable.Found)
            {
                if (!IsReadOnlyForAny(type, member, operations))
                    UnwritableReferences.Throw(error);
            }
        }

        if (serialized is not JsonObject jsonObject)
            return serialized ?? new JsonObject();

        foreach (var operation in operations)
            PropertyFilter.RemoveReadOnlyProperties(type, jsonObject, operation);

        return jsonObject;
    }

    /// <summary>Whether <paramref name="member"/> of <paramref name="type"/> is left out of the payloads of any of
    /// <paramref name="operations"/>.</summary>
    internal static bool IsReadOnlyForAny(Type type, EntityMember member, IEnumerable<DataverseOperation> operations)
        => operations.Any(operation => PropertyFilter.GetReadOnlyProperties(type, operation).Contains(member.WriteName));

    // Options that write a value with one property's converter, built once per converter.
    private static readonly ConditionalWeakTable<JsonConverter, JsonSerializerOptions> ConverterOptions = new();

    // How to write a property that has a converter of its own, for each record type and property name, or null for a
    // property without one: found once, so a Set is one lookup and not a scan of the type's properties.
    private static readonly ConcurrentDictionary<(Type EntityType, string Property), ConverterWrite?> ConverterWrites = new();

    // The options that write with a property's converter, and the type the value is serialized as.
    private sealed record ConverterWrite(JsonSerializerOptions Options, Type PropertyType);

    /// <summary>
    /// Serializes <paramref name="value"/> as the <c>[JsonConverter]</c> on <paramref name="property"/> writes it, so
    /// <c>Set(x =&gt; x.Property, value)</c> sends what <c>SetFrom</c> sends. Returns <see langword="false"/> when the
    /// property has no converter of its own, or the value is <see langword="null"/>.
    /// </summary>
    internal static bool TrySerializeWithPropertyConverter(Type entityType, PropertyInfo property, object? value, out JsonNode? node)
    {
        node = null;
        if (value is null)
            return false;

        if (ConverterWrites.GetOrAdd((entityType, property.Name), static key => FindConverterWrite(key.EntityType, key.Property)) is not { } write)
            return false;

        // Serialized as the property's type: a converter for DateTime? does not handle a boxed DateTime.
        node = JsonSerializer.SerializeToNode(value, write.PropertyType, write.Options);
        return true;
    }

    private static ConverterWrite? FindConverterWrite(Type entityType, string propertyName)
    {
        var info = JsonDefaults.EntityPayload.GetTypeInfo(entityType).Properties
            .FirstOrDefault(p => p.AttributeProvider is PropertyInfo candidate && candidate.Name == propertyName);
        if (info?.CustomConverter is not { } converter)
            return null;

        var options = ConverterOptions.GetValue(converter,
            static c => new JsonSerializerOptions(JsonDefaults.PayloadSerialization) { Converters = { c } });
        return new ConverterWrite(options, info.PropertyType);
    }
}

/// <summary>
/// Collects, while a payload is serialized, the polymorphic lookups whose reference cannot be bound: its table is
/// unknown or is not one of the lookup's targets. The bind is left out instead of failing the serialization, and the
/// builder decides afterwards: a lookup that is read-only for the operation, or excluded, is not sent, so it is not an
/// error; any other is, and the recorded error is thrown.
/// </summary>
/// <remarks>
/// Outside a <see cref="Collect"/> scope an unbindable reference throws as it is serialized, so a path that does not
/// collect still fails rather than dropping the value. The scope is per thread: serialization is synchronous.
/// </remarks>
internal sealed class UnwritableReferences : IDisposable
{
    [ThreadStatic]
    private static UnwritableReferences? t_current;

    private readonly UnwritableReferences? _previous;

    private UnwritableReferences()
    {
        _previous = t_current;
        t_current = this;
    }

    /// <summary>The lookups found, each once, with the error that writing it raises.</summary>
    public List<(EntityMember Member, InvalidOperationException Error)> Found { get; } = [];

    /// <summary>Starts collecting on this thread until the scope is disposed.</summary>
    public static UnwritableReferences Collect() => new();

    /// <summary>
    /// Records <paramref name="error"/> for <paramref name="member"/> when a scope is collecting; returns
    /// <see langword="false"/> otherwise, so the caller throws it.
    /// </summary>
    public static bool TryDefer(EntityMember member, InvalidOperationException error)
    {
        if (t_current is not { } scope)
            return false;

        if (!scope.Found.Exists(f => ReferenceEquals(f.Member, member)))
            scope.Found.Add((member, error));
        return true;
    }

    /// <summary>Throws the first error found, if any.</summary>
    public void ThrowFirst()
    {
        if (Found.Count > 0)
            Throw(Found[0].Error);
    }

    /// <summary>Throws a recorded error with the stack trace from where it was raised.</summary>
    [System.Diagnostics.CodeAnalysis.DoesNotReturn]
    public static void Throw(InvalidOperationException error) => ExceptionDispatchInfo.Throw(error);

    /// <summary>Stops collecting.</summary>
    public void Dispose() => t_current = _previous;
}
