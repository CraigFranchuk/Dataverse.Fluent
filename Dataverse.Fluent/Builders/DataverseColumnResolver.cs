using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// A <see cref="IJsonTypeInfoResolver"/> that applies the same name resolution used for URL building
/// (<see cref="ODataPropertyNameCache"/>) to JSON serialization and deserialization, so that
/// <c>$select</c>/<c>$filter</c> and request payloads always agree on property names.
/// <para>
/// Resolution order: registered <see cref="IDataverseNameResolver"/> strategies →
/// <see cref="DataverseLookupAttribute"/> → <see cref="DataverseColumnAttribute"/> →
/// <see cref="JsonPropertyNameAttribute"/> → lowercase member name.
/// </para>
/// </summary>
/// <remarks>
/// <para>
/// <see cref="CreateRead"/> is used for responses and for payloads that are not entities (action parameters): the
/// lowercase fallback applies only to entity types, so action request types with PascalCase parameter names
/// keep the default naming.
/// </para>
/// <para>
/// <see cref="CreateEntityWrite"/> is used for create and update payloads. Every object is an entity there, so the
/// lowercase fallback always applies; lookups (<see cref="DataverseLookupAttribute"/>) are written as
/// <c>{navigation}@odata.bind</c>; and navigation properties (related records) are never written, so a
/// retrieved record with expanded relations can be sent back with <c>SetFrom</c>.
/// </para>
/// <para>
/// A resolver is created for each set of options, never shared. System.Text.Json shares the type metadata of options
/// that are equivalent, and options with the same settings and the same resolver instance are equivalent. With a
/// shared resolver, the options <see cref="JsonDefaults"/> rebuilds when an <see cref="IDataverseNameResolver"/> is
/// registered would reuse the metadata built before, with the old names.
/// </para>
/// </remarks>
internal sealed class DataverseColumnResolver : DefaultJsonTypeInfoResolver
{
    /// <summary>Creates a resolver that reads responses and writes payloads that are not entities.</summary>
    internal static DataverseColumnResolver CreateRead() => new(Mode.Read);

    /// <summary>Creates a resolver that writes create and update payloads.</summary>
    internal static DataverseColumnResolver CreateEntityWrite() => new(Mode.EntityWrite);

    /// <summary>
    /// Creates a resolver that writes a record in the shape Dataverse returns it, the inverse of
    /// <see cref="CreateRead"/>: the names a read expects, and a polymorphic lookup as its <c>_x_value</c> ID and
    /// <c>lookuplogicalname</c> annotation. Used by <see cref="DataverseResponse.FromEntity{T}"/> for test fakes.
    /// </summary>
    internal static DataverseColumnResolver CreateResponse() => new(Mode.Response);

    private enum Mode { Read, EntityWrite, Response }

    private readonly Mode _mode;

    private DataverseColumnResolver(Mode mode)
    {
        _mode = mode;
    }

    public override JsonTypeInfo GetTypeInfo(Type type, JsonSerializerOptions options)
    {
        var typeInfo = base.GetTypeInfo(type, options);
        if (typeInfo.Kind != JsonTypeInfoKind.Object)
            return typeInfo;

        if (_mode == Mode.EntityWrite)
            ConfigureForWrite(typeInfo);
        else
            ConfigureForRead(typeInfo, type, options, writeReferences: _mode == Mode.Response);

        return typeInfo;
    }

    private static void ConfigureForRead(JsonTypeInfo typeInfo, Type type, JsonSerializerOptions options, bool writeReferences)
    {
        var isEntityType = DataverseTypeMapping.ResolveEntitySetName(type) != null;

        // A snapshot: a polymorphic lookup replaces its property.
        foreach (var property in typeInfo.Properties.ToList())
        {
            if (property.AttributeProvider is not MemberInfo member)
            {
                property.Name = ProvisionalNamingPolicy.Strip(property.Name);
                continue;
            }

            // C# 'required' says what code that creates a record must set. A query selects only the columns it needs,
            // so on a type mapped to a table it does not make a column required in a response. [JsonRequired], which
            // says exactly that, still does. Other types, such as action responses, keep System.Text.Json's rule.
            if (isEntityType && property.IsRequired && !member.IsDefined(typeof(JsonRequiredAttribute), inherit: true))
                property.IsRequired = false;

            // A reference on a type that is not a table, such as an action's request, is a record parameter, which the
            // action builder writes itself (#196). Only a table's reference, or one mapped as a lookup, is a lookup.
            if (property.PropertyType == typeof(DataverseReference) && member is PropertyInfo
                && (isEntityType || member.IsDefined(typeof(DataverseLookupAttribute), inherit: true))
                && EntityTypeMetadata.For(type).Find(member) is { Kind: EntityMemberKind.PolymorphicLookup } polymorphic)
            {
                ReplaceWithReferenceReaders(typeInfo, property, polymorphic, writeReferences);
                continue;
            }

            var resolved = DataverseTypeMapping.ResolvePropertyName(member);
            if (resolved != null)
                property.Name = resolved;
            else if (isEntityType)
                property.Name = member.Name.ToLowerInvariant();
            else
                property.Name = ProvisionalNamingPolicy.Strip(property.Name);

            if (isEntityType)
            {
                RequireADate(property, member);

                // A collection of choice values maps a multi-select column, read as text such as "1,3".
                if (property.CustomConverter is null && MultiSelectChoices.CreateConverter(property.PropertyType) is { } multiSelect)
                    property.CustomConverter = multiSelect;

                RejectNullWithItsName(typeInfo, property, member, options);
            }
        }
    }

    // Dataverse sends null for an empty column (see the contract test NullColumnContractTests). A non-nullable
    // value-type property cannot hold it, and a default would be written back over the empty column by SetFrom, so the
    // read fails, as it does in System.Text.Json and Entity Framework. The error names the property and the column and
    // says to make the property nullable, instead of System.Text.Json's "could not be converted to System.Int32". Only
    // value-type properties read by a value converter are wrapped: a struct read as a JSON object is left as it is, so is
    // a property with number handling, and a property whose own [JsonConverter] handles null still gets the null.
    private static void RejectNullWithItsName(JsonTypeInfo owner, JsonPropertyInfo property, MemberInfo member, JsonSerializerOptions options)
    {
        var type = property.PropertyType;
        if (!type.IsValueType || Nullable.GetUnderlyingType(type) is not null)
            return;

        // System.Text.Json applies [JsonNumberHandling] (numbers read from or written as strings) only around its own
        // converters, so a wrapped property would lose it: such a property keeps System.Text.Json's error.
        var numberHandling = property.NumberHandling ?? owner.NumberHandling ?? options.NumberHandling;
        if (numberHandling != JsonNumberHandling.Strict)
            return;

        var converter = property.CustomConverter;
        if (converter is null)
        {
            var typeInfo = options.GetTypeInfo(type);
            if (typeInfo.Kind != JsonTypeInfoKind.None)
                return;
            converter = typeInfo.Converter;
        }

        // A factory from [JsonConverter] has no single type: left as it is.
        if (converter.Type != type)
            return;

        var typeName = CSharpTypeName.Of(type);
        var message = $"{member.DeclaringType?.Name}.{member.Name} is {typeName}, but Dataverse returned null for " +
            $"'{property.Name}', which it does for an empty column. Make the property {typeName}? to read an empty value.";
        property.CustomConverter = (JsonConverter)Activator.CreateInstance(
            typeof(NonNullableValueConverter<>).MakeGenericType(type), converter, message)!;
    }

    // A DateOnly maps a date-only behaviour column, which Dataverse reads and writes as a bare date. Any other date column
    // holds a date and time, even with the date-only format: a date picked in the Dataverse UI is midnight in the user's
    // time zone, so its UTC date can be the day before (see DateColumnContractTests; checked 2026-12-01). Reading one
    // into a DateOnly would have to guess, so it fails with an error naming the property, as a model whose type does not
    // match the column does in Entity Framework. A property's own [JsonConverter] chooses a conversion instead.
    private static void RequireADate(JsonPropertyInfo property, MemberInfo member)
    {
        if (property.CustomConverter is not null)
            return;

        var context = $"{member.DeclaringType?.Name}.{member.Name}";
        if (property.PropertyType == typeof(DateOnly))
            property.CustomConverter = new BareDateConverter(context, property.Name);
        else if (property.PropertyType == typeof(DateOnly?))
            property.CustomConverter = new NullableBareDateConverter(new BareDateConverter(context, property.Name));
    }

    // Reads a bare date, "2026-12-01", and rejects a date and time with an error naming the property; writes a bare date.
    private sealed class BareDateConverter(string property, string column) : JsonConverter<DateOnly>
    {
        private const string Format = "yyyy-MM-dd";

        public override DateOnly Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && reader.GetString() is { } text)
            {
                if (DateOnly.TryParseExact(text, Format, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
                    return date;

                if (DateTimeOffset.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
                {
                    throw new JsonException(
                        $"{property} is DateOnly, but Dataverse returned '{text}' for '{column}', a date and time: the column does not have " +
                        "the date-only behaviour. Its date depends on a time zone, so map it as DateTime?, or give the property a " +
                        "[JsonConverter] that chooses the date.");
                }
            }

            throw new JsonException($"{property} is DateOnly, but '{column}' is not a date in the form {Format}.");
        }

        public override void Write(Utf8JsonWriter writer, DateOnly value, JsonSerializerOptions options)
            => writer.WriteStringValue(value.ToString(Format, System.Globalization.CultureInfo.InvariantCulture));
    }

    private sealed class NullableBareDateConverter(BareDateConverter inner) : JsonConverter<DateOnly?>
    {
        public override DateOnly? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.Null ? null : inner.Read(ref reader, typeof(DateOnly), options);

        public override void Write(Utf8JsonWriter writer, DateOnly? value, JsonSerializerOptions options)
        {
            if (value is { } date)
                inner.Write(writer, date, options);
            else
                writer.WriteNullValue();
        }
    }

    // Rejects null with a message that names the property, unless the property's own converter handles null;
    // everything else, and every write, goes to that converter.
    private sealed class NonNullableValueConverter<T>(JsonConverter<T> inner, string nullMessage) : JsonConverter<T>
        where T : struct
    {
        public override bool HandleNull => true;

        public override T Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => reader.TokenType == JsonTokenType.Null && !inner.HandleNull
                ? throw new JsonException(nullMessage)
                : inner.Read(ref reader, typeToConvert, options);

        public override void Write(Utf8JsonWriter writer, T value, JsonSerializerOptions options)
            => inner.Write(writer, value, options);
    }

    private static void ConfigureForWrite(JsonTypeInfo typeInfo)
    {
        var metadata = EntityTypeMetadata.For(typeInfo.Type);

        // A snapshot: a polymorphic lookup replaces its property.
        foreach (var property in typeInfo.Properties.ToList())
        {
            if (property.AttributeProvider is not MemberInfo member)
            {
                property.Name = ProvisionalNamingPolicy.Strip(property.Name);
                continue;
            }

            var mapped = member is PropertyInfo ? metadata.Find(member) : null;
            switch (mapped?.Kind)
            {
                case EntityMemberKind.Navigation:
                case EntityMemberKind.Ignored:
                    property.Name = mapped.Name;
                    property.ShouldSerialize = static (_, _) => false;
                    break;

                case EntityMemberKind.PolymorphicLookup:
                    ReplaceWithBinds(typeInfo, property, mapped);
                    break;

                case EntityMemberKind.Lookup:
                    property.Name = mapped.WriteName;
                    property.CustomConverter = property.PropertyType == typeof(Guid)
                        ? new LookupBindConverter(mapped.Lookup!.TargetEntitySet!)
                        : new NullableLookupBindConverter(mapped.Lookup!.TargetEntitySet!);
                    // An unset lookup is not written; clearing one is an explicit Set(x => x.Lookup, null).
                    property.ShouldSerialize = static (_, value) => value is Guid id && id != Guid.Empty;
                    break;

                default:
                    property.Name = mapped?.Name
                        ?? DataverseTypeMapping.ResolvePropertyName(member)
                        ?? member.Name.ToLowerInvariant();

                    // A column read by a name a write cannot set (an annotation, a lookup's _x_value) is read, never written.
                    if (mapped is { IsWritable: false })
                        property.ShouldSerialize = static (_, _) => false;
                    // A default Dataverse can never store means the property was not set, so it is left out, as an unset
                    // lookup is: Guid.Empty, which Dataverse rejects as a key (400 0x80040203), and a default date,
                    // 0001-01-01, before the 1753-01-01 minimum (400 0x80040239; both checked 2026-12-01, see
                    // DefaultValueContractTests). An explicit Set(x => x.Property, value) still sends it.
                    else if (IsUnsetDefaultType(property.PropertyType))
                        property.ShouldSerialize = static (_, value) => value is not null && !IsUnsetDefault(value);

                    // A collection of choice values maps a multi-select column, written as text such as "1,3"; an
                    // empty one clears it.
                    if (property.CustomConverter is null && MultiSelectChoices.CreateConverter(property.PropertyType) is { } multiSelect)
                        property.CustomConverter = multiSelect;
                    break;
            }
        }
    }

    internal static string FormatBind(string entitySet, Guid id) => $"/{entitySet}({id})";

    // The types whose default value Dataverse can never store, so that it can only mean "not set".
    private static bool IsUnsetDefaultType(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(Guid) || type == typeof(DateTime) || type == typeof(DateTimeOffset) || type == typeof(DateOnly);
    }

    private static bool IsUnsetDefault(object value) => value switch
    {
        Guid id => id == Guid.Empty,
        DateTime dateTime => dateTime == default,
        DateTimeOffset dateTimeOffset => dateTimeOffset == default,
        DateOnly date => date == default,
        _ => false
    };

    // A polymorphic lookup is written under the navigation property of the target it points at, so its name
    // depends on its value. The property is replaced by one computed property per distinct navigation property;
    // only the one matching the reference's table writes a value. An unset reference writes nothing, as SetFrom
    // does for a single-table lookup. A reference that cannot be bound throws, unless a payload builder is collecting
    // such references to decide once it knows which properties it sends.
    private static void ReplaceWithBinds(JsonTypeInfo typeInfo, JsonPropertyInfo property, EntityMember member)
    {
        var get = property.Get;
        typeInfo.Properties.Remove(property);
        if (get is null)
            return;

        foreach (var navigation in member.Targets.Select(t => t.NavigationProperty).Distinct(StringComparer.Ordinal))
        {
            var bind = typeInfo.CreateJsonPropertyInfo(typeof(string), $"{navigation}@odata.bind");
            bind.Get = obj =>
            {
                if (get(obj) is not DataverseReference reference || reference.Id == Guid.Empty)
                    return null;

                DataverseLookupTargetAttribute target;
                string value;
                try
                {
                    (target, value) = member.ResolveBind(reference);
                }
                catch (InvalidOperationException ex) when (UnwritableReferences.TryDefer(member, ex))
                {
                    // A payload builder decides once read-only and excluded properties are known (see UnwritableReferences).
                    return null;
                }

                return string.Equals(target.NavigationProperty, navigation, StringComparison.Ordinal) ? value : null;
            };
            bind.ShouldSerialize = static (_, value) => value is not null;
            typeInfo.Properties.Add(bind);
        }
    }

    // A response carries a polymorphic lookup as its ID (_x_value) and, when requested, the table in the
    // _x_value@Microsoft.Dynamics.CRM.lookuplogicalname annotation, in either order. Each fills its part of the
    // reference; a null ID clears it. With writeReferences (the Response resolver) both are also written, the
    // annotation only when the table is known, as Dataverse sends it.
    //
    // A record whose constructor takes the property (a positional record) still needs a property for the parameter to
    // bind to, so it is kept under a name no response has: the constructor receives null, and the two values then fill
    // the reference through the property's init or set accessor. A property without one cannot be filled that way.
    private static void ReplaceWithReferenceReaders(JsonTypeInfo typeInfo, JsonPropertyInfo property, EntityMember member, bool writeReferences)
    {
        var get = property.Get;
        var set = property.Set;
        var required = property.IsRequired;

        if (IsConstructorParameter(typeInfo, member.Property))
        {
            if (set is null)
            {
                throw new InvalidOperationException(
                    $"{member.Property.DeclaringType?.Name}.{member.Property.Name} is a polymorphic lookup set only by the constructor, which a " +
                    "response cannot fill: it carries the lookup's ID and its table as two values. Give the property an init accessor.");
            }

            property.Name = ProvisionalNames.ConvertName(member.Property.Name);
            property.ShouldSerialize = static (_, _) => false;
            property.IsRequired = false; // no response has its name; the ID below carries [JsonRequired]
        }
        else
        {
            typeInfo.Properties.Remove(property);
        }

        if (get is null || set is null)
            return;

        var id = typeInfo.CreateJsonPropertyInfo(typeof(Guid?), member.Name);
        id.Set = (obj, value) => set(obj, value is Guid g ? DataverseReference.WithId((DataverseReference?)get(obj), g) : null);
        id.IsRequired = required; // [JsonRequired]: the lookup's ID must be in the response.
        if (writeReferences)
            id.Get = obj => get(obj) is DataverseReference { Id: var g } && g != Guid.Empty ? g : null;
        typeInfo.Properties.Add(id);

        var table = typeInfo.CreateJsonPropertyInfo(typeof(string), $"{member.Name}@{ODataPaging.LookupLogicalNameAnnotation}");
        table.Set = (obj, value) => set(obj, DataverseReference.WithLogicalName((DataverseReference?)get(obj), (string?)value));
        if (writeReferences)
        {
            table.Get = obj => (get(obj) as DataverseReference)?.LogicalName;
            table.ShouldSerialize = static (_, value) => value is not null;
        }
        typeInfo.Properties.Add(table);
    }

    // Whether the constructor System.Text.Json creates the type with takes the property as a parameter. Parameters bind to
    // properties by name, ignoring case.
    private static bool IsConstructorParameter(JsonTypeInfo typeInfo, PropertyInfo property)
        => typeInfo.ConstructorAttributeProvider is ConstructorInfo constructor
            && constructor.GetParameters().Any(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The naming policy every option set uses. System.Text.Json rejects duplicate names (case-insensitively,
    /// with <see cref="JsonSerializerOptions.PropertyNameCaseInsensitive"/>) while it builds a type's properties,
    /// before this resolver renames them. A lookup <c>PrimaryContactId</c> next to an expanded record mapped to
    /// <c>"primarycontactid"</c> would collide there although their final names differ (<c>_primarycontactid_value</c>).
    /// The policy gives unmapped CLR names a provisional prefix so they cannot collide; this resolver then sets
    /// every property's final name.
    /// </summary>
    internal static readonly ProvisionalNamingPolicy ProvisionalNames = new();

    internal sealed class ProvisionalNamingPolicy : JsonNamingPolicy
    {
        private const char Marker = '\u0001';

        public override string ConvertName(string name) => Marker + name;

        public static string Strip(string name) => name.Length > 0 && name[0] == Marker ? name[1..] : name;
    }

    // Writes a lookup as the bind reference "/{entityset}({id})". Write-only: responses carry _x_value instead.
    private sealed class LookupBindConverter(string entitySet) : JsonConverter<Guid>
    {
        public override Guid Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("Lookup binds are written, not read.");

        public override void Write(Utf8JsonWriter writer, Guid value, JsonSerializerOptions options)
            => writer.WriteStringValue(FormatBind(entitySet, value));
    }

    private sealed class NullableLookupBindConverter(string entitySet) : JsonConverter<Guid?>
    {
        public override bool HandleNull => true;

        public override Guid? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            => throw new NotSupportedException("Lookup binds are written, not read.");

        public override void Write(Utf8JsonWriter writer, Guid? value, JsonSerializerOptions options)
        {
            if (value is { } id && id != Guid.Empty)
                writer.WriteStringValue(FormatBind(entitySet, id));
            else
                writer.WriteNullValue();
        }
    }
}
