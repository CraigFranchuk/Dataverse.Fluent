using System.Collections;
using System.Text.Json.Nodes;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Builds the body of a deep insert: a record written as for a create, with the related records its navigation
/// properties hold written as nested records, at any depth. Shared by <see cref="DeepInsertBuilder{T}"/> and
/// <c>BatchBuilder.AddDeepInsert</c>.
/// </summary>
/// <remarks>
/// <para>
/// Other writes (<c>SetFrom</c>, batches, bulk operations) leave navigation properties out: they update or create one
/// record, and a record read with <c>$expand</c> holds related records that are not meant to be written again.
/// </para>
/// <para>
/// Checked against Dataverse on 2026-12-02 (#138): nested records are created at a second level too (an account, its
/// contacts and their tasks in one request), and a navigation property that has both an <c>@odata.bind</c> and a nested
/// record is rejected with HTTP 400 ("has both the 'odata.bind' property annotation as well as a value").
/// </para>
/// </remarks>
internal static class DeepInsertPayload
{
    /// <summary>
    /// Serializes <paramref name="record"/> as <paramref name="type"/> for a create, with the records its navigation
    /// properties hold nested in it.
    /// </summary>
    /// <exception cref="ArgumentException">A record holds itself, directly or through the records it holds, or binds a
    /// lookup and holds a new record for the same navigation property.</exception>
    public static JsonObject Serialize(object record, Type type)
        => Serialize(record, type, new HashSet<object>(ReferenceEqualityComparer.Instance));

    /// <summary>
    /// Adds the related records in <paramref name="related"/> (a record, or a collection of them) to
    /// <paramref name="payload"/> under <paramref name="navigationProperty"/>, as <c>WithRelated</c> gives them. An empty
    /// collection adds nothing.
    /// </summary>
    /// <param name="payload">The body of the record the related records are created with.</param>
    /// <param name="owner">That record, so a related record that holds it is reported rather than written forever.</param>
    /// <param name="navigationProperty">The navigation property of <paramref name="owner"/>'s table.</param>
    /// <param name="related">A related record or a collection of them.</param>
    /// <exception cref="ArgumentException">See <see cref="Add"/>, and the exceptions of <see cref="Serialize(object, Type)"/>.</exception>
    public static void AddRelated(JsonObject payload, object owner, string navigationProperty, object related)
    {
        var path = new HashSet<object>(ReferenceEqualityComparer.Instance) { owner };
        if (SerializeRelated(related, path) is { } node)
            Add(payload, navigationProperty, node);
    }

    private static JsonObject Serialize(object record, Type type, HashSet<object> path)
    {
        if (!path.Add(record))
        {
            throw new ArgumentException(
                $"A {type.Name} holds itself through its navigation properties. A deep insert creates every record it holds, so a " +
                "related record cannot hold the record it is created with, or one of that record's own. Remove the reference back.");
        }

        var payload = EntityPayload.Serialize(record, type, DataverseOperation.Create) as JsonObject ?? new JsonObject();

        foreach (var member in EntityTypeMetadata.For(type).Members)
        {
            if (member.Kind != EntityMemberKind.Navigation || member.Property.GetMethod is not { IsPublic: true }
                || EntityPayload.IsReadOnlyForAny(type, member, [DataverseOperation.Create]))
            {
                continue;
            }

            if (member.Property.GetValue(record) is { } related && SerializeRelated(related, path) is { } node)
                Add(payload, member.Name, node, $"{type.Name}.{member.Property.Name}");
        }

        path.Remove(record);
        return payload;
    }

    // A record as a nested object, or a collection as an array of them; null for an empty collection, which creates nothing.
    // Each record is serialized by its runtime type, so its own mapping and read-only properties apply.
    private static JsonNode? SerializeRelated(object related, HashSet<object> path)
    {
        if (related is not IEnumerable collection || related is string)
            return Serialize(related, related.GetType(), path);

        var array = new JsonArray();
        foreach (var item in collection)
        {
            if (item is not null)
                array.Add(Serialize(item, item.GetType(), path));
        }

        return array.Count > 0 ? array : null;
    }

    // Adds related records under a navigation property. Records for one collection-valued property add up, from the
    // record's own property and any number of WithRelated calls; a single-valued one creates one record.
    private static void Add(JsonObject payload, string navigationProperty, JsonNode related, string? source = null)
    {
        var name = source is null ? $"'{navigationProperty}'" : $"{source} ('{navigationProperty}')";

        if (payload.ContainsKey(navigationProperty + "@odata.bind"))
        {
            throw new ArgumentException(
                $"The navigation property {name} is given a new related record, but the record already links it to an existing " +
                "one with its lookup. Dataverse rejects both together. Leave the lookup empty to create the related record, or " +
                "leave the related record out to link the existing one.");
        }

        if (!payload.TryGetPropertyValue(navigationProperty, out var existing))
        {
            payload[navigationProperty] = related;
            return;
        }

        if (existing is JsonArray records && related is JsonArray more)
        {
            foreach (var record in more.ToArray())
            {
                more.Remove(record);
                records.Add(record);
            }

            return;
        }

        if (existing is not (JsonObject or JsonArray))
        {
            throw new ArgumentException(
                $"The navigation property {name} is given related records, but the record already writes a column under that name.");
        }

        throw new ArgumentException(existing is JsonArray || related is JsonArray
            ? $"The navigation property {name} is given both a single related record and a collection of them. A navigation " +
              "property holds one or the other: give a collection-valued one a collection, and a single-valued one a record."
            : $"The navigation property {name} is given a related record twice. A single-valued navigation property creates one " +
              "related record.");
    }
}
