using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Handles negation of the calls an OData filter sends as <c>Microsoft.Dynamics.CRM.*</c> query functions: the
/// <see cref="DataverseFunctions"/> markers, and <c>list.Contains(x.Column)</c>, which is sent as <c>In</c>.
/// </summary>
/// <remarks>
/// Dataverse rejects <c>not</c> around a query function, at any depth: "Not operator along with the Custom Named
/// Condition operators is not allowed" (0x80060888, checked 2026-12-01 for <c>not (In(...))</c> and
/// <c>not (LastXDays(...))</c>). So a negation that covers one is moved inwards until it reaches the function, which is
/// then sent as its opposite (<c>NotIn</c>), or reaches a condition with no function in it, which keeps its <c>not</c>.
/// </remarks>
internal sealed class QueryFunctions : ExpressionVisitor
{
    private static readonly Dictionary<string, string> Opposites = new(StringComparer.Ordinal)
    {
        [nameof(DataverseFunctions.In)] = nameof(DataverseFunctions.NotIn),
        [nameof(DataverseFunctions.NotIn)] = nameof(DataverseFunctions.In),
        [nameof(DataverseFunctions.ContainValues)] = nameof(DataverseFunctions.DoesNotContainValues),
        [nameof(DataverseFunctions.DoesNotContainValues)] = nameof(DataverseFunctions.ContainValues),
        [nameof(DataverseFunctions.EqualUserId)] = nameof(DataverseFunctions.NotEqualUserId),
        [nameof(DataverseFunctions.NotEqualUserId)] = nameof(DataverseFunctions.EqualUserId),
        [nameof(DataverseFunctions.EqualBusinessId)] = nameof(DataverseFunctions.NotEqualBusinessId),
        [nameof(DataverseFunctions.NotEqualBusinessId)] = nameof(DataverseFunctions.EqualBusinessId),
        [nameof(DataverseFunctions.Under)] = nameof(DataverseFunctions.NotUnder),
        [nameof(DataverseFunctions.NotUnder)] = nameof(DataverseFunctions.Under),
    };

    /// <summary>
    /// Returns <paramref name="expression"/> with every negation that covers a query function moved inwards, so that
    /// <c>!</c> is left only around a single query function or around a condition that holds none.
    /// </summary>
    public static Expression PushNegationInwards(Expression expression) => new QueryFunctions().Visit(expression);

    /// <summary>Whether <paramref name="expression"/> is a call that is sent as a query function.</summary>
    public static bool IsCall(Expression expression, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MethodCallExpression? call)
    {
        call = RecordMember.StripConversions(expression) as MethodCallExpression;
        if (call is null)
            return false;

        if (call.Method.DeclaringType == typeof(DataverseFunctions))
            return true;

        // list.Contains(x.Column), as a static extension method or a collection's own method. string.Contains is the
        // OData contains() function, which can be negated.
        return call.Method.Name == "Contains" && call.Method.DeclaringType != typeof(string)
            && (call.Object is null ? call.Arguments.Count >= 2 : call.Arguments.Count == 1 && call.Object.Type != typeof(string));
    }

    /// <summary>
    /// The name of the <see cref="DataverseFunctions"/> function that matches exactly the records
    /// <paramref name="function"/> does not.
    /// </summary>
    /// <exception cref="NotSupportedException">The function has no opposite.</exception>
    public static string Opposite(MethodCallExpression function)
        => Opposites.TryGetValue(function.Method.Name, out var opposite)
            ? opposite
            : throw new NotSupportedException(
                $"'!{function}' cannot be filtered: Dataverse does not allow not around a query function, and " +
                $"{function.Method.Name} has no opposite function.");

    protected override Expression VisitUnary(UnaryExpression node)
    {
        if (node.NodeType != ExpressionType.Not || node.Type != typeof(bool))
            return base.VisitUnary(node);

        var operand = Visit(node.Operand);
        return Finder.HasFunction(operand) ? Negate(operand) : node.Update(operand);
    }

    // The negation of an expression that holds a query function, with ! only where Dataverse accepts it.
    private static Expression Negate(Expression expression)
    {
        if (!Finder.HasFunction(expression))
            return Expression.Not(expression);

        return RecordMember.StripConversions(expression) switch
        {
            // De Morgan: !(a && b) is !a || !b, and !(a || b) is !a && !b.
            BinaryExpression { NodeType: ExpressionType.AndAlso } and => Expression.OrElse(Negate(and.Left), Negate(and.Right)),
            BinaryExpression { NodeType: ExpressionType.OrElse } or => Expression.AndAlso(Negate(or.Left), Negate(or.Right)),
            UnaryExpression { NodeType: ExpressionType.Not } not => not.Operand,
            // The function itself: the translator sends its opposite.
            MethodCallExpression call => Expression.Not(call),
            var other => throw new NotSupportedException(
                $"'!({other})' cannot be filtered: Dataverse does not allow not around a query function."),
        };
    }

    private sealed class Finder : ExpressionVisitor
    {
        private bool _found;

        public static bool HasFunction(Expression expression)
        {
            var finder = new Finder();
            finder.Visit(expression);
            return finder._found;
        }

        public override Expression? Visit(Expression? node)
        {
            if (_found || node is null)
                return node;

            if (node is MethodCallExpression && IsCall(node, out _))
            {
                _found = true;
                return node;
            }

            return base.Visit(node);
        }
    }
}
