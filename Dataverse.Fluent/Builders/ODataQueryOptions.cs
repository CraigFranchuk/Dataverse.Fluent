namespace Dataverse.Fluent.Builders;

/// <summary>
/// The <c>$select</c>, <c>$filter</c>, <c>$orderby</c> and <c>$expand</c> options of one query. Each option
/// accumulates across calls and is written once: repeated filters are combined with <c>and</c>.
/// </summary>
/// <remarks>
/// Every read builder repeats its options by the same rules (see <see cref="AddSelect"/>, <see cref="AddOrderBy"/> and
/// <see cref="AddExpand"/>): a repeated call adds to what earlier calls set, and a name given twice is sent once.
/// </remarks>
internal sealed class ODataQueryOptions
{
    public List<string> Select { get; } = [];

    public List<string> Filter { get; } = [];

    public List<string> OrderBy { get; } = [];

    public List<string> Expand { get; } = [];

    /// <summary>Adds columns to a <c>$select</c> list. A column already in it is not added again.</summary>
    public static void AddSelect(List<string> select, IEnumerable<string> columns)
    {
        foreach (var column in columns)
        {
            if (!string.IsNullOrWhiteSpace(column) && !select.Contains(column, StringComparer.Ordinal))
                select.Add(column);
        }
    }

    /// <summary>
    /// Adds sort keys to an <c>$orderby</c> list. Each may itself be a comma-separated list (<c>"name desc,revenue"</c>).
    /// A key already in the list, in the same direction, is not added again.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A key sorts a column the list already sorts in the other direction. The first key decides the order, so the second
    /// could never take effect.
    /// </exception>
    public static void AddOrderBy(List<string> orderBy, IEnumerable<string> keys)
    {
        // Built on a copy, so a call that throws leaves the list as it was.
        var combined = new List<string>(orderBy);
        foreach (var key in keys.SelectMany(k => k.Split(',')).Select(k => k.Trim()).Where(k => k.Length > 0))
        {
            var (column, descending) = ParseSortKey(key);
            var existing = combined.Select(ParseSortKey).Where(e => string.Equals(e.Column, column, StringComparison.Ordinal)).ToList();
            if (existing.Count == 0)
            {
                combined.Add(key);
            }
            else if (existing[0].Descending != descending)
            {
                throw new ArgumentException(
                    $"The query is already sorted by '{column}' {(existing[0].Descending ? "descending" : "ascending")}; a second " +
                    "sort on the same column could never take effect. Sort each column once.", nameof(keys));
            }
        }

        orderBy.Clear();
        orderBy.AddRange(combined);
    }

    /// <summary>
    /// Adds an <c>$expand</c> clause: <c>nav</c>, <c>nav($select=...)</c>, or a raw list of them
    /// (<c>"a,b($select=x)"</c>).
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A navigation property is already expanded. Its options cannot be merged with the earlier ones, and Dataverse would
    /// receive the navigation property twice.
    /// </exception>
    public static void AddExpand(List<string> expand, string clause)
    {
        var expanded = expand.SelectMany(TopLevelItems).Select(NavigationOf).ToHashSet(StringComparer.Ordinal);
        foreach (var navigation in TopLevelItems(clause).Select(NavigationOf))
        {
            if (!expanded.Add(navigation))
            {
                throw new ArgumentException(
                    $"'{navigation}' is already expanded. Expand each navigation property once, with all of its options in " +
                    "that one call.", nameof(clause));
            }
        }

        expand.Add(clause);
    }

    // The comma-separated items of an $expand value, not splitting inside a nested option's parentheses or quotes.
    private static IEnumerable<string> TopLevelItems(string value)
    {
        var depth = 0;
        var quoted = false;
        var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            switch (value[i])
            {
                case '\'': quoted = !quoted; break;
                case '(' when !quoted: depth++; break;
                case ')' when !quoted: depth--; break;
                case ',' when !quoted && depth == 0:
                    yield return value[start..i];
                    start = i + 1;
                    break;
            }
        }

        yield return value[start..];
    }

    // "name desc" -> ("name", true); "name" and "name asc" -> ("name", false).
    private static (string Column, bool Descending) ParseSortKey(string key)
    {
        var parts = key.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var descending = parts.Length > 1 && string.Equals(parts[^1], "desc", StringComparison.OrdinalIgnoreCase);
        return (parts.Length == 0 ? key : parts[0], descending);
    }

    // "contact_customer_accounts($select=fullname)" -> "contact_customer_accounts".
    private static string NavigationOf(string clause)
    {
        var open = clause.IndexOf('(', StringComparison.Ordinal);
        return (open < 0 ? clause : clause[..open]).Trim();
    }

    /// <summary>
    /// Combines filter clauses with <c>and</c>, parenthesizing each when there is more than one.
    /// Returns <see langword="null"/> when there are none.
    /// </summary>
    public static string? CombineFilters(IReadOnlyList<string> clauses) => clauses.Count switch
    {
        0 => null,
        1 => clauses[0],
        _ => string.Join(" and ", clauses.Select(f => $"({f})"))
    };

    /// <summary>
    /// Appends the options that are set to <paramref name="parts"/> as percent-encoded
    /// <c>name=value</c> pairs.
    /// </summary>
    /// <remarks>
    /// Values are percent-encoded whole: filter literals and nested <c>$expand</c> options can contain
    /// '&amp;', '#' or '+', which would otherwise split or truncate the URL.
    /// </remarks>
    public void AppendTo(List<string> parts)
    {
        if (Select.Count > 0)
            parts.Add("$select=" + Uri.EscapeDataString(string.Join(",", Select)));

        if (CombineFilters(Filter) is { } filter)
            parts.Add("$filter=" + Uri.EscapeDataString(filter));

        if (OrderBy.Count > 0)
            parts.Add("$orderby=" + Uri.EscapeDataString(string.Join(",", OrderBy)));

        if (Expand.Count > 0)
            parts.Add("$expand=" + Uri.EscapeDataString(string.Join(",", Expand)));
    }
}
