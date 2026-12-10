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

    /// <summary>The first lookup of <paramref name="payload"/> bound to a reference, with the Content-ID it names.</summary>
    internal static (string NavigationProperty, int ContentId)? Find(JsonObject? payload)
    {
        if (payload is null)
            return null;

        foreach (var (name, value) in payload)
        {
            if (name.EndsWith(BindSuffix, StringComparison.Ordinal)
                && value is JsonValue json
                && json.TryGetValue<string>(out var bind)
                && bind.Length > 1 && bind[0] == '$'
                && int.TryParse(bind.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var contentId))
            {
                return (name[..^BindSuffix.Length], contentId);
            }
        }

        return null;
    }

    /// <summary>Throws for a request about to be sent on its own while a lookup is bound to a reference.</summary>
    /// <param name="payload">The request's payload.</param>
    /// <param name="toRequest">The method that builds the request for a batch, to end the message.</param>
    internal static void ThrowIfSentDirectly(JsonObject? payload, string toRequest)
    {
        if (Find(payload) is var (navigationProperty, contentId))
            throw new InvalidOperationException(
                $"The lookup '{navigationProperty}' is bound to the batch reference ${contentId}, which Dataverse resolves only " +
                $"inside the changeset of the operation that creates the record. Build the request with {toRequest}() and add " +
                "it to that changeset.");
    }
}
