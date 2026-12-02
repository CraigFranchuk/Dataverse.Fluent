using System.Linq.Expressions;
using System.Reflection;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Reads the members named by a property selector (<c>x =&gt; x.Name</c>) or a projection
/// (<c>x =&gt; new { x.Name, x.Revenue }</c>, <c>x =&gt; new Dto { Name = x.Name }</c>).
/// </summary>
/// <remarks>
/// A member is returned as the record type's own property (see <see cref="RecordMember"/>), so its name is the one
/// payloads use. Only direct members of the lambda parameter are accepted. Anything else, such as a computed value
/// (<c>x.Name.ToUpper()</c>) or a member of a related record (<c>x.PrimaryContact.FullName</c>), throws
/// rather than being dropped or mapped to the wrong column.
/// </remarks>
internal static class MemberPathExtractor
{
    /// <summary>
    /// Returns the OData property names selected by a single-member or projection lambda.
    /// </summary>
    public static List<string> GetPropertyNames(LambdaExpression selector)
        => GetMembers(selector).ConvertAll(ODataPropertyNameCache.GetODataPropertyName);

    /// <summary>
    /// Returns the OData property name of a single-property lambda (<c>x =&gt; x.Name</c>).
    /// </summary>
    public static string GetPropertyName(LambdaExpression selector)
        => ODataPropertyNameCache.GetODataPropertyName(GetProperty(selector));

    /// <summary>
    /// Returns the property named by a single-property lambda (<c>x =&gt; x.Name</c>).
    /// </summary>
    public static PropertyInfo GetProperty(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        if (TryGetDirectMember(selector.Body, out var member))
        {
            return member as PropertyInfo
                ?? throw new ArgumentException("Expression must reference a property", nameof(selector));
        }

        throw new ArgumentException(
            "Expression must be a simple property accessor (e.g., x => x.PropertyName)", nameof(selector));
    }

    /// <summary>
    /// Returns the OData names of the columns a selector names, for <c>$select</c>, <c>$orderby</c> and <c>$apply</c>.
    /// </summary>
    /// <exception cref="ArgumentException">A member is not a column or a lookup (see <see cref="GetColumns"/>).</exception>
    public static List<string> GetColumnNames(LambdaExpression selector)
        => GetColumns(selector).ConvertAll(ODataPropertyNameCache.GetODataPropertyName);

    /// <summary>
    /// Returns the members a selector names, in the order written, when each is a column or a lookup: something a
    /// query can select, sort, group or aggregate by.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// A member is a navigation property, which holds related records, or is not mapped to a column: a computed property,
    /// one marked <c>[JsonIgnore]</c> or <c>[JsonExtensionData]</c>, or one that reads an annotation such as a formatted
    /// value. <c>SelectAll()</c> leaves these out, and sent as a column they name nothing in the table.
    /// </exception>
    public static List<MemberInfo> GetColumns(LambdaExpression selector)
    {
        var members = GetMembers(selector);
        foreach (var member in members)
            ThrowIfNotAColumn(selector, member);
        return members;
    }

    /// <summary>
    /// Returns the property a single-property lambda names, when it is a column or a lookup (see <see cref="GetColumns"/>).
    /// </summary>
    public static PropertyInfo GetColumn(LambdaExpression selector)
    {
        var property = GetProperty(selector);
        ThrowIfNotAColumn(selector, property);
        return property;
    }

    private static void ThrowIfNotAColumn(LambdaExpression selector, MemberInfo member)
    {
        var recordType = selector.Parameters[0].Type;
        var metadata = EntityTypeMetadata.For(recordType);
        if (metadata.Find(member) is not { } mapped)
            return;

        var name = $"{recordType.Name}.{member.Name}";
        var why = mapped.Kind switch
        {
            EntityMemberKind.Navigation =>
                $"{name} is a navigation property: it holds related records, not a column. Read it with Expand(x => x.{member.Name}).",
            EntityMemberKind.Ignored when EntityTypeMetadata.IsComputed(recordType, mapped.Property) =>
                $"{name} has no set or init accessor, so it is computed rather than a column. Map it with [DataverseColumn] if it is one.",
            EntityMemberKind.Ignored =>
                $"{name} is not a column ([JsonIgnore] or [JsonExtensionData]).",
            EntityMemberKind.Column when EntityMember.IsAnnotation(mapped.Name) =>
                $"{name} reads the annotation '{mapped.Name}', not a column. {HowToReadAnnotation(metadata, mapped.Name)}",
            _ => null
        };

        if (why is not null)
            throw new ArgumentException($"{why} It cannot be selected, sorted, grouped or aggregated by in '{selector}'.", nameof(selector));
    }

    // An annotation is returned with the column it annotates ("createdon@OData.Community.Display.V1.FormattedValue"), or
    // with the record ("@odata.etag"). Says which column to select, by its property when the model maps it.
    private static string HowToReadAnnotation(EntityTypeMetadata metadata, string annotationName)
    {
        var at = annotationName.IndexOf('@', StringComparison.Ordinal);
        var column = annotationName[..at];
        if (column.Length == 0)
            return "Dataverse returns it with the record.";

        var target = metadata.Members.FirstOrDefault(m => m.Kind != EntityMemberKind.Navigation && string.Equals(m.Name, column, StringComparison.Ordinal)) is { } owner
            ? $"{metadata.Type.Name}.{owner.Property.Name}"
            : $"the column '{column}'";

        return annotationName.AsSpan(at + 1).Equals(ODataPaging.FormattedValueAnnotation, StringComparison.Ordinal)
            ? $"Select {target} and call IncludeFormattedValues() to fill it."
            : $"Select {target}; Dataverse returns the annotation with it.";
    }

    /// <summary>
    /// Returns the members selected by a single-member or projection lambda, in the order written.
    /// </summary>
    public static List<MemberInfo> GetMembers(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var members = new List<MemberInfo>();
        var body = StripConversions(selector.Body);

        switch (body)
        {
            case NewExpression created:
                AddArguments(created, members);
                break;

            case MemberInitExpression initializer:
                AddArguments(initializer.NewExpression, members);
                foreach (var binding in initializer.Bindings)
                {
                    if (binding is not MemberAssignment assignment)
                        throw Unsupported(selector, binding.Member.Name);

                    members.Add(GetDirectMember(assignment.Expression, selector));
                }
                break;

            default:
                members.Add(GetDirectMember(body, selector));
                break;
        }

        return members;

        void AddArguments(NewExpression created, List<MemberInfo> target)
        {
            foreach (var argument in created.Arguments)
                target.Add(GetDirectMember(argument, selector));
        }
    }

    private static MemberInfo GetDirectMember(Expression expression, LambdaExpression selector)
        => TryGetDirectMember(expression, out var member) ? member : throw Unsupported(selector, expression.ToString());

    private static bool TryGetDirectMember(Expression expression, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out MemberInfo? member)
    {
        expression = StripConversions(expression);

        // x.Revenue.Value on a nullable column selects the column itself.
        if (expression is MemberExpression { Member.Name: "Value", Expression: { } nullable }
            && Nullable.GetUnderlyingType(nullable.Type) != null)
        {
            expression = StripConversions(nullable);
        }

        if (expression is MemberExpression { Expression: { } owner } access && RecordMember.IsParameter(owner))
        {
            member = RecordMember.Of(access);
            return true;
        }

        member = null;
        return false;
    }

    private static Expression StripConversions(Expression expression) => RecordMember.StripConversions(expression);

    private static ArgumentException Unsupported(LambdaExpression selector, string part)
        => new(
            $"'{part}' in '{selector}' is not a property of the entity. Select properties directly " +
            "(e.g., x => x.Name or x => new { x.Name, x.Revenue }); computed values are not supported, and " +
            "properties of a related record are selected with Expand().",
            nameof(selector));
}
