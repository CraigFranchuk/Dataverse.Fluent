using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Checks the text argument of <c>Contains</c>, <c>StartsWith</c> and <c>EndsWith</c> in a filter.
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
        if (node.Arguments.Count > 0 && node.Arguments[0] is not ConstantExpression)
        {
            throw new NotSupportedException(
                $"'{node}' cannot be filtered: Dataverse cannot match a column against the text of another column with " +
                $"{node.Method.Name}. Compare the two columns with == instead, or filter the results after reading them.");
        }
    }
}
