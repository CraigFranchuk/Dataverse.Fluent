using System.Text.RegularExpressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Parses record IDs from the <c>OData-EntityId</c> / <c>Location</c> URLs Dataverse returns for
/// created records, e.g. <c>https://org.crm.dynamics.com/api/data/v9.2/accounts(00000000-0000-0000-0000-000000000001)</c>.
/// </summary>
internal static partial class ODataEntityId
{
    internal const string HeaderName = "OData-EntityId";

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex GuidRegex();

    /// <summary>
    /// Extracts the record ID from an entity URL, or a bare GUID. Returns <see langword="null"/> when the URL does not
    /// identify the record by its ID.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The ID is the whole key (<c>accounts(00000000-...)</c>), or the one unquoted GUID among named keys that is not a
    /// lookup (<c>accounts(accountid=00000000-...,partitionid='p1')</c>, the form of an elastic table).
    /// </para>
    /// <para>
    /// A record written through an alternate key is identified by that key, not its ID (checked 2026-12-01: an upsert,
    /// creating or updating, returns <c>accounts(new_code='...')</c> with the text quoted, an apostrophe doubled and
    /// nothing percent-encoded). Its values are not the ID even when they look like one: text holding a GUID is quoted,
    /// and a lookup in a key is named <c>_x_value</c>. Neither is returned. An alternate key cannot hold a
    /// unique-identifier column, so any other unquoted GUID is the primary key.
    /// </para>
    /// </remarks>
    internal static Guid? TryParse(string? entityIdUrl)
    {
        if (string.IsNullOrWhiteSpace(entityIdUrl))
            return null;

        var trimmed = entityIdUrl.Trim();
        if (AsGuid(trimmed) is { } direct)
            return direct;

        // The key starts at the last '(' before any quoted value, which may itself hold parentheses.
        var firstQuote = trimmed.IndexOf('\'');
        var keyStart = firstQuote >= 0 ? trimmed.LastIndexOf('(', firstQuote) : trimmed.LastIndexOf('(');
        if (keyStart < 0 || !trimmed.EndsWith(')'))
            return null;

        var parts = SplitOutsideQuotes(trimmed[(keyStart + 1)..^1]);
        if (parts.Count == 1 && !parts[0].Contains('='))
            return AsGuid(parts[0]);

        Guid? id = null;
        foreach (var part in parts)
        {
            var separator = part.IndexOf('=');
            if (separator < 0)
                return null;

            var name = part[..separator].Trim();
            if (name.StartsWith('_') && name.EndsWith("_value", StringComparison.Ordinal))
                continue;

            if (AsGuid(part[(separator + 1)..]) is { } value)
            {
                // Two candidates: the URL does not say which is the ID.
                if (id.HasValue)
                    return null;
                id = value;
            }
        }

        return id;
    }

    private static Guid? AsGuid(string text)
    {
        text = text.Trim();
        return GuidRegex().IsMatch(text) ? Guid.Parse(text) : null;
    }

    // Splits a key predicate at the commas that are not inside a quoted value ('' is an apostrophe in one).
    private static List<string> SplitOutsideQuotes(string key)
    {
        var parts = new List<string>();
        var quoted = false;
        var start = 0;
        for (var i = 0; i < key.Length; i++)
        {
            if (key[i] == '\'')
                quoted = !quoted;
            else if (key[i] == ',' && !quoted)
            {
                parts.Add(key[start..i]);
                start = i + 1;
            }
        }

        parts.Add(key[start..]);
        return parts;
    }

    /// <summary>
    /// Reads the <c>OData-EntityId</c> header (preferred) or <c>Location</c> header from a response.
    /// </summary>
    internal static string? GetEntityUrl(HttpResponseMessage response)
    {
        if (response.Headers.TryGetValues(HeaderName, out var values))
        {
            var value = values.FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return response.Headers.Location?.ToString();
    }
}
