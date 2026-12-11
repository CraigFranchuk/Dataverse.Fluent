namespace Dataverse.Fluent.Builders;

/// <summary>
/// Where an alternate-key predicate is written, which decides how its values are encoded.
/// </summary>
internal enum KeyPlacement
{
    /// <summary>
    /// In the URL path, e.g. <c>accounts(accountnumber='A B')</c> addressing a record. Values are percent-encoded.
    /// Also used for the <c>@odata.id</c> of an <c>UpsertMultiple</c> target, which Dataverse URL-decodes although it
    /// is in the body (see <see cref="BulkBuilder{T}.UpsertByAlternateKeyAsync"/>).
    /// </summary>
    UrlPath,

    /// <summary>
    /// In a JSON body: an <c>@odata.bind</c> value, or the <c>@odata.id</c> of an associate. Dataverse does not
    /// URL-decode it, so values are written as is.
    /// </summary>
    JsonBody
}

/// <summary>
/// Formats alternate-key values into OData key predicates.
/// </summary>
/// <remarks>
/// <para>
/// String values are wrapped in single quotes, and an embedded single quote is doubled. In the URL path, characters that
/// would corrupt URL parsing (<c>%</c>, space, <c>&amp;</c>, <c>+</c>, <c>#</c>, <c>?</c>, <c>/</c>) are percent-encoded.
/// In a JSON body nothing is percent-encoded: Dataverse reads the text as is, so <c>%20</c> there would be looked up
/// literally.
/// </para>
/// <para>
/// Some characters cannot be used in a key at all; this was confirmed against Dataverse on 2026-11-18. A value
/// containing them is rejected before anything is sent:
/// </para>
/// <list type="bullet">
/// <item>In the URL path: <c>/</c> and <c>\</c>, which Dataverse's OData parser rejects in any form. A key
/// containing <c>&amp;</c>, <c>?</c> or <c>+</c> can be addressed, but only inside <c>$batch</c>, because IIS rejects
/// them in a request path (see <see cref="RequestSender"/>). Every other ASCII punctuation character can be addressed
/// directly (checked 2026-12-02).</item>
/// <item>In a JSON body: <c>/</c>, <c>\</c>, <c>#</c> and <c>?</c>. For <c>@odata.id</c>, the target of an associate,
/// this was confirmed on 2026-12-02: written as is, <c>#</c> and <c>?</c> are a syntax error; percent-encoded, they are
/// not found, as no percent-encoded value is.</item>
/// </list>
/// </remarks>
internal static class AlternateKeyFormatter
{
    private static readonly char[] UnaddressableInPath = ['/', '\\'];
    private static readonly char[] UnbindableInBody = ['/', '\\', '#', '?'];

    /// <summary>
    /// Formats a single alternate-key value for use inside an OData key predicate.
    /// </summary>
    /// <param name="value">The key value. <see langword="null"/> is rendered as the OData <c>null</c> literal.</param>
    /// <param name="placement">Where the predicate is written.</param>
    /// <returns>The encoded, OData-compliant key value.</returns>
    /// <exception cref="ArgumentException">A string value contains a character Dataverse cannot accept in a key there.</exception>
    public static string FormatValue(object? value, KeyPlacement placement = KeyPlacement.UrlPath)
    {
        ThrowIfUnusable(value, placement);

        if (value is string s)
        {
            var literal = s.Replace("'", "''");
            return placement == KeyPlacement.UrlPath ? $"'{PercentEncodeReserved(literal)}'" : $"'{literal}'";
        }

        // Every other type is formatted as in $filter (dates in UTC, enums by integer value) with GUIDs left bare.
        var formatted = ODataLiteral.Format(value, quoteGuids: false);
        return placement == KeyPlacement.UrlPath ? PercentEncodeReserved(formatted) : formatted;
    }

    /// <summary>
    /// Throws when a string key value contains a character Dataverse cannot accept in a key at
    /// <paramref name="placement"/>, so the caller learns it before a request is sent.
    /// </summary>
    /// <exception cref="ArgumentException">The value cannot be used as a key there.</exception>
    public static void ThrowIfUnusable(object? value, KeyPlacement placement = KeyPlacement.UrlPath)
    {
        if (value is not string s)
        {
            // The types a key column can hold: text, numbers, dates, choices and lookups. Anything else was written with
            // ToString(), such as 'System.Byte[]', and addressed no record.
            if (value is null or char or bool or Guid or Enum or DateTime or DateTimeOffset or DateOnly
                or sbyte or byte or short or ushort or int or uint or long or ulong or decimal or double or float)
            {
                ODataLiteral.ThrowIfNotFinite(value);
                return;
            }

            throw new ArgumentException(
                $"A value of type {CSharpTypeName.Of(value.GetType())} cannot be an alternate key value. A key holds text, a " +
                "number, a date, a choice (an enum or its number) or a lookup's ID.", nameof(value));
        }

        if (placement == KeyPlacement.UrlPath && s.IndexOfAny(UnaddressableInPath) >= 0)
        {
            throw new ArgumentException(
                $"The alternate key value '{s}' cannot be addressed by key: Dataverse rejects '/' and '\\' in a key in a URL. " +
                "Use the record's ID, or find the record with a filter (Query<T>().Where(...)).", nameof(value));
        }

        if (placement == KeyPlacement.JsonBody && s.IndexOfAny(UnbindableInBody) >= 0)
        {
            throw new ArgumentException(
                $"The alternate key value '{s}' cannot be used to bind or link a record: Dataverse rejects '/', '\\', '#' and '?' " +
                "in a key in @odata.bind or @odata.id. Use the record's ID instead (SetLookup, or To(id) on an association).",
                nameof(value));
        }
    }

    /// <summary>
    /// Throws when a key value used to bind a lookup is null, an empty string or <see cref="Guid.Empty"/>: it names no
    /// record. Whitespace is a legal text key, and 0 and false are legal values, so they pass.
    /// </summary>
    /// <param name="keyName">The alternate key's name, for the message.</param>
    /// <param name="value">The key value.</param>
    /// <param name="paramName">The name of the parameter that held the value.</param>
    /// <exception cref="ArgumentException">The value names no record.</exception>
    internal static void ThrowIfNoKeyValue(string keyName, object? value, string paramName)
    {
        var what = value switch
        {
            null => "null",
            string { Length: 0 } => "an empty string",
            Guid g when g == Guid.Empty => "Guid.Empty",
            _ => null
        };

        if (what is not null)
        {
            throw new ArgumentException(
                $"The alternate key '{keyName}' has no value ({what}), which names no record. Pass the value of the key; to clear the lookup, set it to null with Set.",
                paramName);
        }
    }

    private static string PercentEncodeReserved(string value)
    {
        // Encode '%' first so subsequently inserted escape sequences are not re-encoded.
        return value
            .Replace("%", "%25")
            .Replace(" ", "%20")
            .Replace("#", "%23")
            .Replace("&", "%26")
            .Replace("+", "%2B")
            .Replace("/", "%2F")
            .Replace("?", "%3F");
    }

    /// <summary>
    /// Formats a single key name/value pair (e.g., <c>keyname='value'</c>) with the value encoded.
    /// </summary>
    public static string FormatKeyValue(string keyName, object? value, KeyPlacement placement = KeyPlacement.UrlPath)
        => $"{keyName}={FormatValue(value, placement)}";

    /// <summary>
    /// Formats a composite alternate key into a comma-separated OData key predicate body.
    /// </summary>
    public static string FormatCompositeKey(IEnumerable<KeyValuePair<string, object>> alternateKeys, KeyPlacement placement = KeyPlacement.UrlPath)
        => string.Join(",", alternateKeys.Select(kvp => FormatKeyValue(kvp.Key, kvp.Value, placement)));
}
