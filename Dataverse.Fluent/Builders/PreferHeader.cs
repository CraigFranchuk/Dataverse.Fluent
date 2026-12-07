namespace Dataverse.Fluent.Builders;

/// <summary>
/// Builds the <c>Prefer</c> header from the preferences a builder sets itself and those a caller passes to
/// <c>WithPrefer</c>.
/// </summary>
/// <remarks>
/// Every <c>odata.include-annotations</c> preference is merged into one. Given two, Dataverse returns only the
/// annotations the first one names, although its <c>Preference-Applied</c> header lists both (checked 2026-12-02,
/// #144): a caller's preference sent before the library's lost the lookup annotation a polymorphic lookup is read by.
/// </remarks>
internal static class PreferHeader
{
    private const string IncludeAnnotations = "odata.include-annotations";

    /// <summary>
    /// Checks a value given to <c>WithPrefer</c>: it must not be blank, and must not set <c>return</c>, which the
    /// builder's own methods set and keep consistent with the rest of the request.
    /// </summary>
    /// <param name="value">The value given to <c>WithPrefer</c>.</param>
    /// <param name="instead">The builder methods that set the return preference, for the message.</param>
    /// <exception cref="ArgumentException">The value is blank, or holds a <c>return</c> preference.</exception>
    public static void Validate(string value, string instead)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        foreach (var preference in Split(value))
        {
            if (string.Equals(Name(preference), "return", StringComparison.OrdinalIgnoreCase))
            {
                throw new ArgumentException(
                    $"'{preference}' cannot be passed to WithPrefer: use {instead}, which keep the return preference " +
                    "consistent with the rest of the request.", nameof(value));
            }
        }
    }

    /// <summary>
    /// Joins preferences into one header value, merging every <c>odata.include-annotations</c> into the first.
    /// A <c>*</c> in any of them includes every annotation.
    /// </summary>
    public static string Join(IEnumerable<string> preferences)
    {
        var joined = new List<string>();
        List<string>? annotations = null;
        var annotationsAt = -1;

        foreach (var preference in preferences.SelectMany(Split))
        {
            if (!string.Equals(Name(preference), IncludeAnnotations, StringComparison.OrdinalIgnoreCase))
            {
                joined.Add(preference);
                continue;
            }

            if (annotations == null)
            {
                annotations = [];
                annotationsAt = joined.Count;
                joined.Add(string.Empty); // replaced below
            }

            var list = preference[(preference.IndexOf('=') + 1)..].Trim().Trim('"');
            foreach (var annotation in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (!annotations.Contains(annotation, StringComparer.Ordinal))
                    annotations.Add(annotation);
            }
        }

        if (annotations != null)
        {
            var list = annotations.Contains("*") ? "*" : string.Join(",", annotations);
            joined[annotationsAt] = $"{IncludeAnnotations}=\"{list}\"";
        }

        return string.Join(",", joined);
    }

    // The preferences in a header value: split at commas outside quotes.
    private static IEnumerable<string> Split(string value)
    {
        var start = 0;
        var quoted = false;
        for (var i = 0; i <= value.Length; i++)
        {
            if (i < value.Length && value[i] == '"')
                quoted = !quoted;

            if (i == value.Length || (value[i] == ',' && !quoted))
            {
                var preference = value[start..i].Trim();
                if (preference.Length > 0)
                    yield return preference;
                start = i + 1;
            }
        }
    }

    // The preference's name: what comes before '=' or ';'.
    private static string Name(string preference)
    {
        var end = preference.IndexOfAny(['=', ';']);
        return (end < 0 ? preference : preference[..end]).Trim();
    }
}
