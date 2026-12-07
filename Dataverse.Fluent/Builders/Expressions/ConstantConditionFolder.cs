using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Removes conditions that do not depend on the record from a filter: <c>x =&gt; includeAll || x.Age &gt; 1</c> with
/// <c>includeAll</c> false becomes <c>x =&gt; x.Age &gt; 1</c>, and with it true the filter is always true. A condition
/// compared with a constant (<c>x.Name.Contains("a") == false</c>) becomes the condition or its negation.
/// </summary>
/// <remarks>
/// Dataverse accepts a constant in a filter and ignores it (checked 2026-12-01): <c>$filter=false and name eq 'a'</c>
/// and <c>$filter=true or name eq 'a'</c> both filter by the name alone, <c>$filter=false</c> returns every row, and a
/// FetchXML filter holding the text <c>0</c> or <c>1</c> behaves the same way. So a constant must never reach the
/// translators. Run this after <see cref="PartialEvaluator"/>, which turns a captured flag into a constant.
/// </remarks>
internal sealed class ConstantConditionFolder : ExpressionVisitor
{
    private static readonly ConstantExpression True = Expression.Constant(true);
    private static readonly ConstantExpression False = Expression.Constant(false);

    public static Expression Fold(Expression expression)
        => new ConstantConditionFolder().Visit(expression);

    /// <summary>
    /// Whether the folded filter no longer depends on the record. An always-true filter is no filter (an empty string).
    /// </summary>
    /// <exception cref="NotSupportedException">The filter is always false, which Dataverse cannot express.</exception>
    public static bool IsAlwaysTrue(Expression folded)
    {
        var body = folded is LambdaExpression lambda ? lambda.Body : folded;
        if (!IsConstant(body, out var value))
            return false;

        if (value)
            return true;

        throw new NotSupportedException(
            $"The filter '{folded}' is always false for the values it was given, so no record can match it. Dataverse " +
            "ignores a constant condition, which would return every record instead. Skip the query when the condition " +
            "does not hold.");
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        if (node.Type != typeof(bool))
            return base.VisitBinary(node);

        var left = Visit(node.Left);
        var right = Visit(node.Right);

        if (node.NodeType is ExpressionType.Equal or ExpressionType.NotEqual)
            return FoldComparison(node, left, right);

        if (node.NodeType is not (ExpressionType.AndAlso or ExpressionType.OrElse))
            return node.Update(left, node.Conversion, right);

        var isAnd = node.NodeType == ExpressionType.AndAlso;

        // true && X is X, false && X is false; false || X is X, true || X is true. The same with the constant on the right.
        if (IsConstant(left, out var leftValue))
            return leftValue == isAnd ? right : (isAnd ? False : True);
        if (IsConstant(right, out var rightValue))
            return rightValue == isAnd ? left : (isAnd ? False : True);

        return node.Update(left, node.Conversion, right);
    }

    // A condition compared with a constant is the condition or its negation: x.Name.Contains("a") == false is
    // !x.Name.Contains("a"). Sent as a comparison it has no FetchXML form (a condition is not an attribute). A column
    // compared with a constant (x.Flag == true) is a comparison already and is left alone.
    private static Expression FoldComparison(BinaryExpression node, Expression left, Expression right)
    {
        var (condition, constant) = IsConstant(right, out var value) ? (left, true)
            : IsConstant(left, out value) ? (right, true)
            : (left, false);

        if (!constant || !IsCondition(condition))
            return node.Update(left, node.Conversion, right);

        var keep = value == (node.NodeType == ExpressionType.Equal);
        return keep ? condition : Expression.Not(condition);
    }

    // An expression that is translated to a condition, not to a column: a comparison, and/or, a negation, a method
    // (Contains, a query function) or Nullable<T>.HasValue.
    private static bool IsCondition(Expression expression)
        => expression.Type == typeof(bool) && expression switch
        {
            BinaryExpression or MethodCallExpression => true,
            UnaryExpression { NodeType: ExpressionType.Not } => true,
            MemberExpression member => member.Member.Name == "HasValue" && Nullable.GetUnderlyingType(member.Member.DeclaringType!) != null,
            _ => false,
        };

    protected override Expression VisitUnary(UnaryExpression node)
    {
        if (node.NodeType == ExpressionType.Not && node.Type == typeof(bool))
        {
            var operand = Visit(node.Operand);
            return IsConstant(operand, out var value) ? (value ? False : True) : node.Update(operand);
        }

        return base.VisitUnary(node);
    }

    private static bool IsConstant(Expression expression, out bool value)
    {
        if (expression is ConstantExpression { Value: bool constant } && expression.Type == typeof(bool))
        {
            value = constant;
            return true;
        }

        value = false;
        return false;
    }
}
