using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Maps a member read in an expression to the property of the record type that the mapping and System.Text.Json use,
/// so names in <c>$select</c>, <c>$filter</c>, <c>$orderby</c> and FetchXML agree with payload names.
/// </summary>
/// <remarks>
/// An expression holds the member the compiler bound to, which is not always the record type's own property: the
/// interface member in a method generic over an interface (<c>where T : IHasName</c>), the base declaration of an
/// overridden property, or the base property hidden by a <c>new</c> one. The attributes that name the column are on the
/// record type's property. The record type is the type of the expression the member is read from, which is the
/// concrete type once a generic method runs.
/// </remarks>
internal static class RecordMember
{
    // Reflection only: the result does not depend on the registered name resolvers.
    private static readonly ConcurrentDictionary<(Type Record, MemberInfo Member), MemberInfo> Cache = new();

    /// <summary>The record type's member read by <paramref name="node"/> (see <see cref="Resolve"/>).</summary>
    public static MemberInfo Of(MemberExpression node)
        => node.Expression is { } receiver ? Resolve(StripConversions(receiver).Type, node.Member) : node.Member;

    /// <summary>
    /// Returns the property of <paramref name="recordType"/> named like <paramref name="member"/> when it is a
    /// different declaration (an implementation, override or hiding property); otherwise <paramref name="member"/>.
    /// </summary>
    public static MemberInfo Resolve(Type recordType, MemberInfo member)
    {
        if (member is not PropertyInfo || member.DeclaringType == recordType)
            return member;

        return Cache.GetOrAdd((recordType, member), static key =>
        {
            var property = EntityTypeMetadata.RecordProperties(key.Record).Find(p => p.Name == key.Member.Name);

            // An inherited property that is not overridden is the same declaration: keep the member as it is. A
            // property the record type does not expose (an explicit interface implementation) keeps it too.
            return property is null || property.DeclaringType == key.Member.DeclaringType ? key.Member : property;
        });
    }

    /// <summary>Whether <paramref name="expression"/> is the lambda parameter, possibly behind a conversion.</summary>
    public static bool IsParameter(Expression? expression)
        => expression is not null && StripConversions(expression) is ParameterExpression;

    /// <summary>Removes the <c>Convert</c> nodes around <paramref name="expression"/>.</summary>
    public static Expression StripConversions(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } convert)
            expression = convert.Operand;
        return expression;
    }
}
