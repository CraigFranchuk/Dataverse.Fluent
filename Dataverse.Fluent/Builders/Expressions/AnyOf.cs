using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Combines a run-time list of predicates into one, <c>x =&gt; p0(x) || p1(x) || ...</c>, for <c>WhereAny</c> and
/// <c>AddFilterAny</c>.
/// </summary>
/// <remarks>
/// The result goes to the same translators as any <c>Where</c>, so a member that is always true makes the whole group
/// always true (no filter), one that is always false drops out, and a group that is always false throws, as
/// <see cref="ConstantConditionFolder"/> decides for a single predicate.
/// </remarks>
internal static class AnyOf
{
    /// <exception cref="ArgumentNullException"><paramref name="predicates"/> or one of them is null.</exception>
    /// <exception cref="ArgumentException"><paramref name="predicates"/> is empty: "any of nothing" matches nothing,
    /// which a filter cannot say, and dropping the filter would match everything.</exception>
    public static Expression<Func<T, bool>> Combine<T>(IEnumerable<Expression<Func<T, bool>>> predicates, string paramName)
    {
        ArgumentNullException.ThrowIfNull(predicates, paramName);

        var list = predicates.ToList();
        if (list.Count == 0)
        {
            throw new ArgumentException(
                "At least one predicate is needed: any of none would match no record, which a filter cannot express. " +
                "Skip the query when the list is empty.", paramName);
        }

        if (list.Any(p => p is null))
            throw new ArgumentNullException(paramName, "A predicate in the list is null.");

        if (list.Count == 1)
            return list[0];

        var parameter = Expression.Parameter(typeof(T), list[0].Parameters[0].Name);
        var body = list
            .Select(p => new ParameterReplacer(p.Parameters[0], parameter).Visit(p.Body))
            .Aggregate(Expression.OrElse);

        return Expression.Lambda<Func<T, bool>>(body, parameter);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
