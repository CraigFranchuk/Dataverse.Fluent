using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Corrects comparisons whose C# meaning the translators would otherwise lose, because they look through the
/// conversions the compiler puts around a column. Run after <see cref="PartialEvaluator"/>, so the value side of a
/// comparison is a constant.
/// </summary>
internal sealed class ColumnComparisons : ExpressionVisitor
{
    public static Expression Rewrite(Expression expression) => new ColumnComparisons().Visit(expression);

    protected override Expression VisitBinary(BinaryExpression node)
    {
        if (node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual
            or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual
            or ExpressionType.LessThan or ExpressionType.LessThanOrEqual))
        {
            return base.VisitBinary(node);
        }

        var left = Visit(node.Left);
        var right = Visit(node.Right);

        if (IsCharColumn(left))
            right = AsCharacter(right);
        else if (IsCharColumn(right))
            left = AsCharacter(left);

        return node.Update(left, node.Conversion, right);
    }

    // A char column: C# compares characters as numbers, so x.Initial == 'A' arrives as (int)x.Initial == 65.
    private static bool IsCharColumn(Expression expression)
    {
        var inner = RecordMember.StripConversions(expression);
        return inner is not ConstantExpression && inner != expression
            && (Nullable.GetUnderlyingType(inner.Type) ?? inner.Type) == typeof(char);
    }

    // The character a number stands for, kept behind a conversion to the comparison's type. The translators look
    // through the conversion and write the character as text ('A'); the number would be compared with the column's text.
    private static Expression AsCharacter(Expression value)
    {
        if (value is ConstantExpression { Value: not null } constant
            && (Nullable.GetUnderlyingType(constant.Type) ?? constant.Type) == typeof(int)
            && (int)constant.Value is >= char.MinValue and <= char.MaxValue)
        {
            return Expression.Convert(Expression.Constant((char)(int)constant.Value), constant.Type);
        }

        return value;
    }
}
