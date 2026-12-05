using System.Collections.Concurrent;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent;

/// <summary>
/// How POCO types map to Dataverse: the source of each type's <see cref="DataverseEntityMapping"/>. A client exposes
/// the one it maps with as <see cref="IDataverseClient.Mappings"/>.
/// </summary>
/// <remarks>
/// <para>
/// In an application, read mappings from the client: <c>client.Mappings.For&lt;Account&gt;()</c> describes what that
/// client sends and reads for the type, by its attributes and the resolvers registered with
/// <see cref="DataverseTypeMapping"/>.
/// </para>
/// <para>
/// Code that runs with no client, such as a tool that checks the models of an assembly it loaded, creates its own:
/// <c>new DataverseMappings(new MyResolver())</c> maps with the resolvers it is given, then the library's
/// attributes, and none of the registered ones. The clients in the process do not use it; pass it to what does, such
/// as <c>SchemaValidationOptions.Mappings</c> in <c>Dataverse.Fluent.Schema</c>.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// var mapping = client.Mappings.For&lt;Incident&gt;();
/// foreach (var member in mapping.Members)
///     Console.WriteLine($"{member.Property.Name}: {member.Kind} {member.LogicalName}");
/// </code>
/// </example>
public sealed class DataverseMappings
{
    private readonly NameResolverChain _resolvers;

    // Null for the process-wide mappings: EntityTypeMetadata caches those, and drops them when a resolver is registered.
    private readonly ConcurrentDictionary<Type, EntityTypeMetadata>? _cache;

    internal static DataverseMappings ProcessWide { get; } = new();

    private DataverseMappings() => _resolvers = NameResolverChain.ProcessWide;

    /// <summary>
    /// Creates mappings that stand alone: by <paramref name="resolvers"/> in the order given, then the library's
    /// attributes. The resolvers registered with <see cref="DataverseTypeMapping"/> are not consulted.
    /// </summary>
    /// <param name="resolvers">The resolvers to map with; none maps by the library's attributes alone.</param>
    /// <exception cref="ArgumentNullException"><paramref name="resolvers"/>, or one of them, is <see langword="null"/>.</exception>
    public DataverseMappings(params IDataverseNameResolver[] resolvers)
    {
        ArgumentNullException.ThrowIfNull(resolvers);
        foreach (var resolver in resolvers)
            ArgumentNullException.ThrowIfNull(resolver, nameof(resolvers));

        _resolvers = new NameResolverChain([.. resolvers]);
        _cache = new ConcurrentDictionary<Type, EntityTypeMetadata>();
    }

    /// <summary>Returns the mapping of <typeparamref name="T"/>.</summary>
    /// <exception cref="InvalidOperationException">A property's mapping attributes are invalid, for example
    /// <see cref="DataverseLookupAttribute"/> on a property that is not a <see cref="Guid"/> or
    /// <see cref="DataverseReference"/>. The same error is thrown when the client first uses the type.</exception>
    public DataverseEntityMapping For<T>() => For(typeof(T));

    /// <summary>Returns the mapping of <paramref name="type"/>.</summary>
    /// <param name="type">The POCO type.</param>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">A property's mapping attributes are invalid, for example
    /// <see cref="DataverseLookupAttribute"/> on a property that is not a <see cref="Guid"/> or
    /// <see cref="DataverseReference"/>. The same error is thrown when the client first uses the type.</exception>
    public DataverseEntityMapping For(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var metadata = _cache is null
            ? EntityTypeMetadata.For(type)
            : _cache.GetOrAdd(type, static (t, resolvers) => EntityTypeMetadata.Build(t, resolvers), _resolvers);
        return DataverseEntityMapping.Create(metadata, _resolvers);
    }

    /// <summary>
    /// Whether <paramref name="type"/> is mapped to a table: a resolver, <see cref="DataverseEntityAttribute"/> or
    /// <see cref="EntitySetAttribute"/> gives it an entity set. Unlike <see cref="For(Type)"/>, it reads none of the
    /// type's properties, so it does not throw for a type whose property mappings are invalid.
    /// </summary>
    /// <param name="type">The type to look up.</param>
    /// <exception cref="ArgumentNullException"><paramref name="type"/> is <see langword="null"/>.</exception>
    public bool IsMapped(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _resolvers.EntitySetName(type) is not null;
    }
}
