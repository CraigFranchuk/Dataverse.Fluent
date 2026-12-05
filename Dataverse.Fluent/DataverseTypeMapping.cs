using System.Reflection;

namespace Dataverse.Fluent;

/// <summary>
/// Global registration point for custom <see cref="IDataverseNameResolver"/> strategies.
/// </summary>
/// <remarks>
/// <para>
/// Register custom resolvers once at application startup. They are consulted in registration
/// order; the built-in <see cref="AttributeNameResolver"/> is always applied last so the
/// library's attributes remain a valid fallback. Each resolver may return <see langword="null"/>
/// to defer to the next resolver in the chain.
/// </para>
/// <para>
/// This enables using POCOs from an external source generator without applying the library's
/// own attributes — register a resolver that understands the generator's conventions.
/// </para>
/// <para>
/// Registration is startup-only: register every resolver before the first query, write or
/// <see cref="DataverseEntityMapping.For(Type)"/>, and do not register while the client is in use.
/// Resolvers are process-wide, so every client maps a type the same way; a later version moves them
/// to per-client options, and <see cref="RegisterResolver(IDataverseNameResolver)"/> and
/// <see cref="ClearResolvers"/> will go.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // Map types generated with [AttributeLogicalName] / [EntityLogicalName]-style attributes.
/// DataverseTypeMapping.RegisterResolver(new MyGeneratedTypeResolver());
/// </code>
/// </example>
public static class DataverseTypeMapping
{
    private static readonly object _sync = new();
    private static IReadOnlyList<IDataverseNameResolver> _customResolvers = [];

    /// <summary>
    /// Raised whenever the set of registered resolvers changes. Consumed internally to
    /// invalidate cached name-resolution results.
    /// </summary>
    internal static event Action? ResolversChanged;

    /// <summary>
    /// The currently registered custom resolvers, in the order they will be consulted.
    /// The built-in <see cref="AttributeNameResolver"/> is applied after these.
    /// </summary>
    internal static IReadOnlyList<IDataverseNameResolver> CustomResolvers => _customResolvers;

    /// <summary>
    /// Registers a custom resolver, appending it to the end of the resolver chain. Call it at startup, before the
    /// first query, write or <see cref="DataverseEntityMapping.For(Type)"/>.
    /// </summary>
    /// <remarks>
    /// A resolver registered later applies to requests built after it, but a request already built, or a
    /// <see cref="DataverseEntityMapping"/> already read, keeps the names it was built with, and a request built
    /// on another thread while the resolver is registered can use either. Resolvers move to per-client options in a
    /// later version, and this method will go.
    /// </remarks>
    /// <param name="resolver">The resolver to register.</param>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="resolver"/> is null.</exception>
    public static void RegisterResolver(IDataverseNameResolver resolver)
    {
        ArgumentNullException.ThrowIfNull(resolver);

        lock (_sync)
        {
            _customResolvers = [.. _customResolvers, resolver];
        }

        ResolversChanged?.Invoke();
    }

    /// <summary>
    /// Removes all registered custom resolvers, restoring the default attribute-based behavior. Meant for test
    /// isolation, between tests that register their own resolvers; an application does not call it.
    /// </summary>
    /// <remarks>
    /// Like <see cref="RegisterResolver(IDataverseNameResolver)"/>, it changes how every client in the process maps
    /// a type, so call it only while no request is being built. Resolvers move to per-client options in a later
    /// version, and this method will go.
    /// </remarks>
    public static void ClearResolvers()
    {
        lock (_sync)
        {
            if (_customResolvers.Count == 0)
            {
                return;
            }

            _customResolvers = [];
        }

        ResolversChanged?.Invoke();
    }

    /// <summary>
    /// Whether <paramref name="type"/> is mapped to a table: a registered resolver, <see cref="DataverseEntityAttribute"/>
    /// or <see cref="EntitySetAttribute"/> gives it an entity set. Unlike <see cref="DataverseEntityMapping.For(Type)"/>,
    /// it reads none of the type's properties, so it does not throw for a type whose property mappings are invalid.
    /// </summary>
    /// <param name="type">The type to look up.</param>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is <see langword="null"/>.</exception>
    public static bool IsMapped(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ResolveEntitySetName(type) is not null;
    }

    /// <summary>
    /// Resolves a property name by consulting custom resolvers in order, then the built-in
    /// attribute resolver. Returns <see langword="null"/> when none can resolve the member.
    /// </summary>
    internal static string? ResolvePropertyName(MemberInfo member)
    {
        var resolvers = _customResolvers;
        for (var i = 0; i < resolvers.Count; i++)
        {
            var name = resolvers[i].ResolvePropertyName(member);
            if (name != null)
            {
                return name;
            }
        }

        return AttributeNameResolver.Instance.ResolvePropertyName(member);
    }

    /// <summary>
    /// Resolves an entity set name by consulting custom resolvers in order, then the built-in
    /// attribute resolver. Returns <see langword="null"/> when none can resolve the type.
    /// </summary>
    internal static string? ResolveEntitySetName(Type type)
    {
        var resolvers = _customResolvers;
        for (var i = 0; i < resolvers.Count; i++)
        {
            var name = resolvers[i].ResolveEntitySetName(type);
            if (name != null)
            {
                return name;
            }
        }

        return AttributeNameResolver.Instance.ResolveEntitySetName(type);
    }

    /// <summary>
    /// Resolves a table's logical name by consulting custom resolvers in order, then the built-in
    /// attribute resolver. Returns <see langword="null"/> when none can resolve the type.
    /// </summary>
    internal static string? ResolveEntityLogicalName(Type type)
    {
        var resolvers = _customResolvers;
        for (var i = 0; i < resolvers.Count; i++)
        {
            var name = resolvers[i].ResolveEntityLogicalName(type);
            if (name != null)
            {
                return name;
            }
        }

        return AttributeNameResolver.Instance.ResolveEntityLogicalName(type);
    }
}
