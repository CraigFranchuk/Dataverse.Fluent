using System.Globalization;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Formats CLR values as OData literals. Shared by <c>$filter</c> translation, alternate-key predicates
/// and function parameters so that a value is written the same way wherever it is used.
/// </summary>
/// <remarks>
/// All output is culture-invariant. Date/time values are written in UTC: a <see cref="DateTimeKind.Local"/>
/// <see cref="DateTime"/> and a <see cref="DateTimeOffset"/> are converted, and a
/// <see cref="DateTimeKind.Unspecified"/> <see cref="DateTime"/> is taken to be UTC already. Fractional seconds are
/// dropped: Dataverse stores date/time columns to the second and itself ignores a literal's fraction (checked
/// 2026-11-18: <c>eq 12:00:01.500Z</c> matches a record created at 12:00:01), so the result is the same. In a filter,
/// <c>&gt;=</c> and <c>&lt;</c> need the value rounded up instead; <see cref="Expressions.ColumnComparisons"/> does that
/// before the value is formatted.
/// </remarks>
internal static class ODataLiteral
{
    /// <summary>
    /// Formats a value as an OData literal: strings are quoted (embedded quotes doubled), numbers,
    /// booleans, dates and enums (by their integer value) are not.
    /// </summary>
    /// <param name="value">The value to format.</param>
    /// <param name="quoteGuids">
    /// Whether a <see cref="Guid"/> is wrapped in single quotes. Dataverse accepts quoted GUIDs in
    /// <c>$filter</c>; key predicates take them bare.
    /// </param>
    public static string Format(object? value, bool quoteGuids = true) => ThrowIfNotFinite(value) switch
    {
        null => "null",
        string s => Quote(s),
        char c => Quote(c.ToString()),
        bool b => b ? "true" : "false",
        Guid g => quoteGuids ? $"'{g}'" : g.ToString(),
        // Choice (option set) values are matched by their integer value, not the enum member name.
        Enum e => Convert.ToString(
            Convert.ChangeType(e, Enum.GetUnderlyingType(e.GetType()), CultureInfo.InvariantCulture),
            CultureInfo.InvariantCulture)!,
        // OData v4 date/time literals are unquoted ISO 8601.
        DateTime dt => FormatDateTime(dt),
        DateTimeOffset dto => FormatDateTime(dto),
        DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        TimeOnly t => t.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
        sbyte or byte or short or ushort or int or uint or long or ulong or decimal or double or float
            => Convert.ToString(value, CultureInfo.InvariantCulture)!,
        IFormattable f => Quote(f.ToString(null, CultureInfo.InvariantCulture)),
        var other => Quote(other.ToString() ?? string.Empty)
    };

    /// <summary>
    /// Returns <paramref name="value"/>, or throws when it is NaN or an infinity: Dataverse has no such number, and
    /// .NET's text for them ("NaN", "Infinity") is not a literal it reads.
    /// </summary>
    /// <exception cref="NotSupportedException">The value is NaN, positive infinity or negative infinity.</exception>
    public static object? ThrowIfNotFinite(object? value)
    {
        if ((value is double d && !double.IsFinite(d)) || (value is float f && !float.IsFinite(f)))
        {
            throw new NotSupportedException(
                $"{value} cannot be used as a value in a Dataverse filter, key or function parameter: Dataverse has no NaN or infinity.");
        }

        return value;
    }

    /// <summary>Formats a <see cref="DateTime"/> as <c>yyyy-MM-ddTHH:mm:ssZ</c> in UTC.</summary>
    public static string FormatDateTime(DateTime value)
        => (value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : value)
            .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>Formats a <see cref="DateTimeOffset"/> as <c>yyyy-MM-ddTHH:mm:ssZ</c> in UTC.</summary>
    public static string FormatDateTime(DateTimeOffset value)
        => value.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    /// <summary>Wraps text in single quotes, doubling any embedded single quote.</summary>
    public static string Quote(string text) => $"'{text.Replace("'", "''")}'";

    /// <summary>
    /// Escapes the SQL LIKE wildcards <c>%</c>, <c>_</c> and <c>[</c> as <c>[%]</c>, <c>[_]</c> and <c>[[]</c>, so the text
    /// matches literally. Dataverse applies these wildcards in OData <c>contains</c>, <c>startswith</c> and
    /// <c>endswith</c>, and in the FetchXML <c>like</c> operator.
    /// </summary>
    public static string EscapeLikeWildcards(string text)
        => text.Replace("[", "[[]").Replace("%", "[%]").Replace("_", "[_]");
}
