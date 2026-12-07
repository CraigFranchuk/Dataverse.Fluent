using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Detects an expanded collection that Dataverse cut short, which a model cannot tell: the related rows it left out are
/// behind a <c>{navigation}@odata.nextLink</c> the model has nowhere to hold, so the collection property looks complete.
/// </summary>
/// <remarks>
/// As measured on 2026-12-02 (#110), expanding a collection-valued navigation property with more related rows than a page:
/// <list type="bullet">
/// <item>In a query for several records, each record holds at most <see cref="QueryLimit"/> related rows, whatever page
/// size is asked for. Every record carries the link, whether or not its rows were cut off: one with 2 related rows had
/// it, and following it returned the same 2. So only a full list with a link says rows were left out.</item>
/// <item>In a retrieve of one record, the link appears only when rows were left out. The related rows are cut at 5,000,
/// or at the page size a <c>Prefer: odata.maxpagesize</c> asks for.</item>
/// </list>
/// </remarks>
internal static class ExpandedCollections
{
    /// <summary>The most related rows Dataverse returns for one record in a query for several (measured 2026-12-02).</summary>
    internal const int QueryLimit = 5000;

    private static ReadOnlySpan<byte> NextLinkSuffix => "@odata.nextLink"u8;

    /// <summary>
    /// Logs a warning for each expanded collection that a page of query results holds cut short: one that has
    /// <see cref="QueryLimit"/> rows and a next link, in any record of the page.
    /// </summary>
    public static void WarnIfCutShortInQuery(ILogger logger, string entitySet, JsonElement page)
    {
        if (page.ValueKind != JsonValueKind.Object || !page.TryGetProperty("value", out var records)
            || records.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        // Every record of a query carries the link, so a record allocates nothing unless its collection is full.
        var cutShort = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var record in records.EnumerateArray())
        {
            if (Expanded(record, minRows: QueryLimit) is { } full)
            {
                foreach (var (navigation, _) in full)
                    cutShort.Add(navigation);
            }
        }

        foreach (var navigation in cutShort)
        {
            logger.LogWarning(
                "The query on {EntitySet} expanded {Navigation}, and Dataverse returned {RowCount} related rows for at least one " +
                "record, the most it returns in a query: the rest were left out, and the collection property does not say so. " +
                "To read every related row, query the related table filtered by the record, which pages, instead of expanding.",
                entitySet, navigation, QueryLimit);
        }
    }

    /// <summary>Logs a warning for each expanded collection of a retrieved record that Dataverse cut short.</summary>
    public static void WarnIfCutShortInRecord(ILogger logger, string path, JsonElement record)
    {
        if (Expanded(record, minRows: 0) is not { } cutShort)
            return;

        foreach (var (navigation, count) in cutShort)
        {
            logger.LogWarning(
                "The retrieve of {Path} expanded {Navigation}, and Dataverse returned {RowCount} related rows and left the rest " +
                "out: the collection property does not say so. To read every related row, query the related table filtered by " +
                "the record, which pages, instead of expanding.",
                path, navigation, count);
        }
    }

    // The expanded collections of a record that carry a next link and hold at least minRows rows inline, with the number
    // of rows; null when there are none. Names are matched as UTF-8, and only a collection returned gets a string.
    private static List<(string Navigation, int Count)>? Expanded(JsonElement record, int minRows)
    {
        if (record.ValueKind != JsonValueKind.Object)
            return null;

        List<(string Navigation, int Count)>? found = null;
        foreach (var property in record.EnumerateObject())
        {
            var name = RawPropertyName.Of(property);
            if (name.Length <= NextLinkSuffix.Length || !name.EndsWith(NextLinkSuffix))
                continue;

            var navigation = name[..^NextLinkSuffix.Length];
            if (!record.TryGetProperty(navigation, out var rows) || rows.ValueKind != JsonValueKind.Array)
                continue;

            var count = rows.GetArrayLength();
            if (count >= minRows)
                (found ??= []).Add((Encoding.UTF8.GetString(navigation), count));
        }

        return found;
    }
}
