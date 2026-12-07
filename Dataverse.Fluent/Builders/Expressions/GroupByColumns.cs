using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders.Expressions;

/// <summary>
/// Reads the columns an aggregate groups by: a column of the record (<c>a =&gt; a.StateCode</c>), or a column of a related
/// record reached through a single-valued navigation property (<c>a =&gt; a.Currency!.CurrencyName</c>), sent as
/// <c>transactioncurrencyid/currencyname</c>.
/// </summary>
/// <remarks>
/// As checked against Dataverse on 2026-12-02 (#124): a grouped related column comes back flat, named
/// <c>{related table}_{column}</c> (<c>transactioncurrency_currencyname</c>), and records whose lookup is empty are left
/// out of every group. Dataverse refuses a collection-valued navigation property, a lookup of the related record, and more
/// than one level, so they are rejected here with a message rather than sent.
/// </remarks>
internal static class GroupByColumns
{
    /// <exception cref="ArgumentException">A member is not a column, nor a column of a related record one level away.</exception>
    public static List<string> Read<T>(LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        var body = RecordMember.StripConversions(selector.Body);
        IEnumerable<Expression> parts = body switch
        {
            NewExpression created => created.Arguments,
            MemberInitExpression init => init.NewExpression.Arguments.Concat(init.Bindings.Select(b => b is MemberAssignment assignment
                ? assignment.Expression
                : throw new ArgumentException($"'{b.Member.Name}' in '{selector}' is not an assignment of a column.", nameof(selector)))),
            _ => [body],
        };

        var names = new List<string>();
        foreach (var part in parts)
        {
            names.Add(TryReadRelated<T>(part, selector)
                ?? MemberPathExtractor.GetColumnNames(Expression.Lambda(part, selector.Parameters)).Single());
        }

        return names;
    }

    // "a.Currency.CurrencyName" -> "transactioncurrencyid/currencyname". Null when the part is not a path through a
    // navigation property of the record, for GetColumnNames to read or reject.
    private static string? TryReadRelated<T>(Expression part, LambdaExpression selector)
    {
        // The member accesses from the record outwards: [Currency, CurrencyName].
        var chain = new List<MemberExpression>();
        var current = Unwrap(part);
        while (current is MemberExpression access)
        {
            chain.Insert(0, access);
            current = access.Expression is null ? null : Unwrap(access.Expression);
        }

        if (current is not ParameterExpression || chain.Count < 2)
            return null;

        var navigationMember = RecordMember.Of(chain[0]);
        var navigation = EntityTypeMetadata.For(typeof(T)).Find(navigationMember);
        if (navigation is not { Kind: EntityMemberKind.Navigation })
            return null; // A member of a column, such as a.Name.Length, which GetColumnNames rejects.

        if (chain.Count > 2)
        {
            throw new ArgumentException(
                $"'{part}' in '{selector}' reaches more than one related record. An aggregate can group by a column of a record " +
                "related one level away; Dataverse fails on a longer path.", nameof(selector));
        }

        var (related, isCollection) = EntityTypeMetadata.RelatedRecordType(navigation.Property.PropertyType);
        if (isCollection || related is null)
        {
            throw new ArgumentException(
                $"{typeof(T).Name}.{navigation.Property.Name} holds a collection, so it has no single value to group by. An " +
                "aggregate can group by a column of a record related through a single-valued navigation property.", nameof(selector));
        }

        var columnMember = RecordMember.Of(chain[1]);
        var target = EntityTypeMetadata.For(related).Find(columnMember);
        var name = $"{related.Name}.{columnMember.Name}";
        var why = target switch
        {
            null => $"{name} is not a mapped property of {related.Name}.",
            { Kind: EntityMemberKind.Lookup or EntityMemberKind.PolymorphicLookup } => $"{name} is a lookup, which Dataverse refuses to group by across a relationship.",
            { Kind: EntityMemberKind.Column } when EntityTypeMetadata.IsLookupValueName(target.Name) => $"{name} is a lookup, which Dataverse refuses to group by across a relationship.",
            { Kind: EntityMemberKind.Column } when EntityMember.IsAnnotation(target.Name) => $"{name} reads an annotation, not a column.",
            { Kind: EntityMemberKind.Column } => null,
            _ => $"{name} is not a column of {related.Name}.",
        };
        if (why is not null)
            throw new ArgumentException($"{why} It cannot be grouped by in '{selector}'.", nameof(selector));

        return $"{navigation.Name}/{target!.Name}";
    }

    // Removes conversions, and the .Value of a nullable column, which names the column itself.
    private static Expression Unwrap(Expression expression)
    {
        expression = RecordMember.StripConversions(expression);
        if (expression is MemberExpression { Member.Name: "Value", Expression: { } nullable } && Nullable.GetUnderlyingType(nullable.Type) != null)
            expression = RecordMember.StripConversions(nullable);
        return expression;
    }
}
