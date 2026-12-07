namespace Dataverse.Fluent.Builders;

/// <summary>
/// Names a type the way a C# developer writes it, for error messages: <c>int</c> rather than <c>Int32</c>,
/// <c>int?</c> rather than <c>Nullable`1</c>, and <c>List&lt;Contact&gt;</c> rather than <c>List`1</c>.
/// </summary>
internal static class CSharpTypeName
{
    /// <summary>The C# name of <paramref name="type"/>.</summary>
    public static string Of(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } underlying)
            return Of(underlying) + "?";

        if (type.IsArray)
            return Of(type.GetElementType()!) + "[]";

        if (type.IsGenericType)
        {
            var name = type.Name[..type.Name.IndexOf('`', StringComparison.Ordinal)];
            return $"{name}<{string.Join(", ", type.GetGenericArguments().Select(Of))}>";
        }

        if (type == typeof(object))
            return "object";
        if (type.IsEnum)
            return type.Name;

        return Type.GetTypeCode(type) switch
        {
            TypeCode.Boolean => "bool",
            TypeCode.Byte => "byte",
            TypeCode.SByte => "sbyte",
            TypeCode.Int16 => "short",
            TypeCode.UInt16 => "ushort",
            TypeCode.Int32 => "int",
            TypeCode.UInt32 => "uint",
            TypeCode.Int64 => "long",
            TypeCode.UInt64 => "ulong",
            TypeCode.Single => "float",
            TypeCode.Double => "double",
            TypeCode.Decimal => "decimal",
            TypeCode.Char => "char",
            TypeCode.String => "string",
            _ => type.Name
        };
    }
}
