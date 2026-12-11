using System.Globalization;
using System.Text.Json.Nodes;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Finds the lookups of a write payload that are bound to a batch reference: <c>"x@odata.bind": "$1"</c>, the record
/// an earlier operation of the changeset creates. Dataverse resolves such a bind only inside that changeset.
/// </summary>
internal static class BatchReferenceBinds
{
    private const string BindSuffix = "@odata.bind";

    /// <summary>
    /// Every lookup of <paramref name="payload"/> bound to a reference, with the Content-ID it names. The related records
    /// a deep insert nests in the payload are searched too: their lookups are resolved, or refused, as the record's own.
    /// </summary>
    internal static IEnumerable<(string NavigationProperty, int ContentId)> FindAll(JsonObject? payload)
        => FindIn(payload);

    private static IEnumerable<(string NavigationProperty, int ContentId)> FindIn(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject record:
                foreach (var (name, value) in record)
                {
                    if (name.EndsWith(BindSuffix, StringComparison.Ordinal)
                        && value is JsonValue json
                        && json.TryGetValue<string>(out var bind)
                        && bind.Length > 1 && bind[0] == '$'
                        && int.TryParse(bind.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var contentId))
                    {
                        yield return (name[..^BindSuffix.Length], contentId);
                    }
                    else if (value is JsonObject or JsonArray)
                    {
                        foreach (var nested in FindIn(value))
                            yield return nested;
                    }
                }

                break;

            case JsonArray records:
                foreach (var item in records)
                {
                    foreach (var nested in FindIn(item))
                        yield return nested;
                }

                break;
        }
    }

    /// <summary>Throws when <paramref name="reference"/> is not one a batch returned (its Content-ID is not positive).</summary>
    /// <param name="reference">The reference to check.</param>
    /// <param name="paramName">The name of the parameter that held it.</param>
    internal static void ThrowIfNotABatchReference(Models.BatchReference reference, string paramName = "reference")
    {
        if (reference.ContentId <= 0)
            throw new ArgumentException(
                "The reference is not one a batch returned. Use the reference from BatchBuilder.Add(request, out reference) or AddCreate(entity, out reference).",
                paramName);
    }

    /// <summary>Throws for a request about to be sent on its own while a lookup is bound to a reference.</summary>
    /// <param name="payload">The request's payload.</param>
    /// <param name="toRequest">The method that builds the request for a batch, to end the message.</param>
    internal static void ThrowIfSentDirectly(JsonObject? payload, string toRequest)
    {
        foreach (var (navigationProperty, contentId) in FindAll(payload))
        {
            throw new InvalidOperationException(
                $"The lookup '{navigationProperty}' is bound to the batch reference ${contentId}, which Dataverse resolves only " +
                $"inside the changeset of the operation that creates the record. Build the request with {toRequest}() and add " +
                "it to that changeset.");
        }
    }
}
