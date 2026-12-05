using System.Reflection;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// The resolvers a type is mapped with, in the order they are consulted: the custom ones, then the built-in
/// <see cref="AttributeNameResolver"/>. Each may return <see langword="null"/> to defer to the next.
/// </summary>
internal sealed class NameResolverChain
{
    private readonly Func<IReadOnlyList<IDataverseNameResolver>> _custom;

    /// <summary>The chain of the resolvers registered with <see cref="DataverseTypeMapping"/>, as they are when it is asked.</summary>
    public static NameResolverChain ProcessWide { get; } = new(() => DataverseTypeMapping.CustomResolvers);

    public NameResolverChain(IReadOnlyList<IDataverseNameResolver> custom)
        : this(() => custom)
    {
    }

    private NameResolverChain(Func<IReadOnlyList<IDataverseNameResolver>> custom) => _custom = custom;

    /// <summary>The name a member is read and written by, or <see langword="null"/> when no resolver names it.</summary>
    public string? PropertyName(MemberInfo member)
    {
        var resolvers = _custom();
        for (var i = 0; i < resolvers.Count; i++)
        {
            if (resolvers[i].ResolvePropertyName(member) is { } name)
                return name;
        }

        return AttributeNameResolver.Instance.ResolvePropertyName(member);
    }

    /// <summary>The entity set of a type, or <see langword="null"/> when no resolver maps it to a table.</summary>
    public string? EntitySetName(Type type)
    {
        var resolvers = _custom();
        for (var i = 0; i < resolvers.Count; i++)
        {
            if (resolvers[i].ResolveEntitySetName(type) is { } name)
                return name;
        }

        return AttributeNameResolver.Instance.ResolveEntitySetName(type);
    }

    /// <summary>The logical name of a type's table, or <see langword="null"/> when no resolver gives it.</summary>
    public string? EntityLogicalName(Type type)
    {
        var resolvers = _custom();
        for (var i = 0; i < resolvers.Count; i++)
        {
            if (resolvers[i].ResolveEntityLogicalName(type) is { } name)
                return name;
        }

        return AttributeNameResolver.Instance.ResolveEntityLogicalName(type);
    }
}
