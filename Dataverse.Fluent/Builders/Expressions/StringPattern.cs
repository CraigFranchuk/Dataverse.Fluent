using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Reads the text argument of <c>Contains</c>, <c>StartsWith</c> and <c>EndsWith</c> in a filter.
/// </summary>
internal static class StringPattern
{
    /// <summary>
    /// Throws when the text depends on the record (<c>x.Name.Contains(x.Other)</c>). Run after
    /// <see cref="PartialEvaluator"/>, so a value that does not depend on the record is a constant.
    /// </summary>
    /// <remarks>
    /// Dataverse has no translation for it (checked 2026-12-01): OData <c>contains(name, telephone1)</c> fails with "The
    /// "contains" function isn't supported", and FetchXML <c>like</c> with <c>valueof</c> with "Specified condition
    /// operator "Like" for comparing attributes ... is not supported". FetchXML <c>value</c> would match the column's
    /// name as text.
    /// </remarks>
    /// <exception cref="NotSupportedException">The text is read from the record.</exception>
    public static void ThrowIfColumn(MethodCallExpression node)
    {
        if (node.Object is null || node.Arguments.Count == 0)
            throw new NotSupportedException($"'{node}' is not supported in filters.");

        if (node.Arguments[0] is not ConstantExpression)
        {
            throw new NotSupportedException(
                $"'{node}' cannot be filtered: Dataverse cannot match a column against the text of another column with " +
                $"{node.Method.Name}. Compare the two columns with == instead, or filter the results after reading them.");
        }
    }

    // Dataverse matches text without regard to case, so an overload that asks for anything else cannot be honoured:
    // x.Name.Contains("a", StringComparison.Ordinal) would be sent as the case-insensitive contains(name, 'a'). The
    // overload with no comparison is case-sensitive in C# too, but it is the plain way to write the filter and is
    // translated as it always was.
    private static void ThrowIfCaseSensitive(MethodCallExpression node)
    {
        if (node.Arguments.Count == 1)
            return;

        if (node.Arguments.Count == 2 && node.Arguments[1] is ConstantExpression
            {
                Value: StringComparison.OrdinalIgnoreCase or StringComparison.CurrentCultureIgnoreCase
                    or StringComparison.InvariantCultureIgnoreCase
            })
        {
            return;
        }

        throw new NotSupportedException(
            $"'{node}' cannot be filtered: Dataverse compares text without regard to case, so only {node.Method.Name}(text) " +
            $"and {node.Method.Name}(text, StringComparison.OrdinalIgnoreCase) can be translated.");
    }

    /// <summary>
    /// Returns the text to match, from a <see cref="string"/> or a <see cref="char"/> argument
    /// (<c>x.Name.Contains("50%")</c>, <c>x.Name.Contains('%')</c>). The caller escapes it, whichever type it came from:
    /// a <c>char</c> written as a plain value would leave <c>%</c>, <c>_</c> and <c>[</c> as wildcards.
    /// </summary>
    /// <exception cref="NotSupportedException">The text is read from the record, or is of another type.</exception>
    /// <exception cref="ArgumentNullException">
    /// The text is <see langword="null"/>, which <see cref="string.Contains(string)"/> rejects too. Written as a value it
    /// was <c>contains(name, null)</c> in OData and the text "null" in FetchXML.
    /// </exception>
    public static string Text(MethodCallExpression node)
    {
        ThrowIfColumn(node);
        ThrowIfCaseSensitive(node);

        return ((ConstantExpression)node.Arguments[0]).Value switch
        {
            string text => text,
            char character => character.ToString(),
            null => throw new ArgumentNullException(
                node.Method.GetParameters()[0].Name,
                $"'{node}' cannot be filtered: the text given to {node.Method.Name} is null."),
            var other => throw new NotSupportedException(
                $"'{node}' cannot be filtered: {node.Method.Name} takes text, not a value of type {other.GetType().Name}."),
        };
    }
}
