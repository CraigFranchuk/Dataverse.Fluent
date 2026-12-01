using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Recognises a multi-select choice column of the record in a filter (see <see cref="MultiSelectChoices"/>), such as
/// <c>x.Colours</c> in <c>x.Colours.Contains(Colour.Red)</c>.
/// </summary>
internal static class MultiSelectColumn
{
    /// <summary>
    /// Whether <paramref name="expression"/> reads a multi-select column of the lambda parameter, possibly behind a
    /// conversion or the span conversion .NET 10 inserts for an array's <c>Contains</c>.
    /// </summary>
    public static bool TryGet(Expression expression, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MemberExpression? column)
    {
        expression = RecordMember.StripConversions(expression);
        if (expression is MethodCallExpression { Method.Name: "op_Implicit", Arguments: [var converted] })
            expression = RecordMember.StripConversions(converted);

        column = expression is MemberExpression member && RecordMember.IsParameter(member.Expression)
            && MultiSelectChoices.TryGetValueType(member.Type, out _)
            ? member
            : null;
        return column is not null;
    }

    /// <summary>
    /// Whether <paramref name="expression"/> is <c>x.Column.Contains(item)</c> on a multi-select column: the static
    /// <c>Enumerable</c> or <c>MemoryExtensions</c> form, or a collection's instance method.
    /// </summary>
    public static bool TryGetContains(Expression expression, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MemberExpression? column,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out Expression? item)
    {
        (column, item) = (null, null);
        if (RecordMember.StripConversions(expression) is not MethodCallExpression { Method.Name: "Contains" } call)
            return false;

        var (source, value) = call.Object is null
            ? call.Arguments.Count >= 2 ? (call.Arguments[0], call.Arguments[1]) : (null, null)
            : call.Arguments.Count == 1 ? (call.Object, call.Arguments[0]) : (null, null);
        if (source is null || value is null || !TryGet(source, out column))
            return false;

        item = value;
        return true;
    }

    /// <summary>
    /// Throws for <c>==</c> or <c>!=</c> between a multi-select column and a value: Dataverse rejects <c>eq</c> on such a
    /// column (400 0x80040203, checked 2026-12-01). A comparison with <see langword="null"/> is allowed.
    /// </summary>
    public static void ThrowIfCompared(BinaryExpression node)
    {
        if (node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
            return;

        var (column, other) = TryGet(node.Left, out _) ? (node.Left, node.Right)
            : TryGet(node.Right, out _) ? (node.Right, node.Left)
            : (null, null);
        if (column is null || RecordMember.StripConversions(other!) is ConstantExpression { Value: null })
            return;

        throw new NotSupportedException(
            $"'{node}' cannot be filtered: Dataverse does not compare a multi-select choice column with a value. Use " +
            "x.Column.Contains(value), which is sent as ContainValues, or DataverseFunctions.ContainValues and DoesNotContainValues.");
    }
}
