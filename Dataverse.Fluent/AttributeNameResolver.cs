using System.Reflection;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent;

/// <summary>
/// Reads how a member or type is mapped from the library's attributes. A property with none maps to its name in
/// lowercase, which the caller applies.
/// </summary>
/// <remarks>
/// <para>
/// A property's name: <see cref="DataverseLookupAttribute"/> (as <c>_{column}_value</c>), then
/// <see cref="DataverseColumnAttribute"/>, then <see cref="JsonPropertyNameAttribute"/>; <see langword="null"/> when it
/// has none.
/// </para>
/// <para>
/// A type's entity set: <see cref="DataverseEntityAttribute"/> or <see cref="EntitySetAttribute"/>. Its logical name:
/// <see cref="DataverseEntityAttribute"/>. Both are <see langword="null"/> without the attribute.
/// </para>
/// </remarks>
internal static class AttributeNameResolver
{
    public static string? ResolvePropertyName(MemberInfo member)
    {
        var lookup = member.GetCustomAttribute<DataverseLookupAttribute>();
        if (lookup != null)
        {
            return lookup.ValueName;
        }

        var dvAttr = member.GetCustomAttribute<DataverseColumnAttribute>();
        if (dvAttr != null)
        {
            return dvAttr.LogicalName;
        }

        var jsonAttr = member.GetCustomAttribute<JsonPropertyNameAttribute>();
        return jsonAttr?.Name;
    }

    public static string? ResolveEntitySetName(Type type)
        => type.GetCustomAttribute<DataverseEntityAttribute>()?.EntitySet
           ?? type.GetCustomAttribute<EntitySetAttribute>()?.Name;

    public static string? ResolveEntityLogicalName(Type type)
        => type.GetCustomAttribute<DataverseEntityAttribute>()?.LogicalName;
}
