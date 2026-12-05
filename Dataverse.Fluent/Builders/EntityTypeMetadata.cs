using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Builders;

/// <summary>What a POCO property maps to in Dataverse.</summary>
internal enum EntityMemberKind
{
    /// <summary>A column, read and written under the same name.</summary>
    Column,

    /// <summary>A lookup (<see cref="DataverseLookupAttribute"/>): read as <c>_x_value</c>, written as a bind.</summary>
    Lookup,

    /// <summary>
    /// A polymorphic lookup: a <see cref="DataverseReference"/> read from <c>_x_value</c> and its
    /// <c>lookuplogicalname</c> annotation, and written as the bind of the target it points at.
    /// </summary>
    PolymorphicLookup,

    /// <summary>A related record or collection: read from <c>$expand</c>, never written or selected.</summary>
    Navigation,

    /// <summary>
    /// Not a column: excluded with <c>[JsonIgnore]</c>; a <c>[JsonExtensionData]</c> property, filled on read; or a
    /// computed property, with no <c>set</c> or <c>init</c> accessor and no mapping. Never selected or written.
    /// </summary>
    Ignored
}

/// <summary>A POCO property and how it maps to Dataverse.</summary>
/// <param name="Property">The property.</param>
/// <param name="Kind">What it maps to.</param>
/// <param name="Name">The name it is read, selected and filtered by.</param>
/// <param name="LogicalName">The column's logical name, as FetchXML uses it.</param>
/// <param name="Lookup">The lookup mapping, for <see cref="EntityMemberKind.Lookup"/> and
/// <see cref="EntityMemberKind.PolymorphicLookup"/>.</param>
/// <param name="Targets">The tables a <see cref="EntityMemberKind.PolymorphicLookup"/> can point at; empty otherwise.</param>
internal sealed record EntityMember(
    PropertyInfo Property,
    EntityMemberKind Kind,
    string Name,
    string LogicalName,
    DataverseLookupAttribute? Lookup,
    IReadOnlyList<DataverseLookupTargetAttribute> Targets)
{
    /// <summary>
    /// The names the property can be written under in a create or update payload: the column name, the bind of a
    /// lookup, or the bind of each distinct navigation property of a polymorphic lookup.
    /// </summary>
    public IReadOnlyList<string> WriteNames => Kind switch
    {
        EntityMemberKind.Lookup => [Bind(Lookup!.NavigationProperty)],
        EntityMemberKind.PolymorphicLookup => [.. Targets.Select(t => t.NavigationProperty).Distinct(StringComparer.Ordinal).Select(Bind)],
        _ => [Name]
    };

    /// <summary>The name a single-table lookup or a column is written under.</summary>
    public string WriteName => WriteNames[0];

    /// <summary>
    /// Whether payloads built from a record write the property: a column or a lookup, but not a column read by a name a
    /// request body cannot set: an annotation (see <see cref="IsAnnotation"/>), or a lookup's <c>_x_value</c> mapped
    /// without <see cref="DataverseLookupAttribute"/>, which Dataverse rejects with HTTP 400 ("use navigation properties
    /// instead"; checked 2026-11-20, see Dataverse.Fluent.Schema's ModelChecker). Such a property is read and selected.
    /// Nor a property whose getter is not public: System.Text.Json reads it but cannot write it.
    /// </summary>
    public bool IsWritable => Property.GetMethod is { IsPublic: true } && Kind switch
    {
        EntityMemberKind.Lookup or EntityMemberKind.PolymorphicLookup => true,
        EntityMemberKind.Column => !IsAnnotation(Name) && !EntityTypeMetadata.IsLookupValueName(Name),
        _ => false
    };

    /// <summary>
    /// Why <c>Set(x =&gt; x.Property, value)</c> cannot write the property, or <see langword="null"/> when it can. A
    /// navigation property has its own message.
    /// </summary>
    public string? WhyNotWritable()
    {
        var name = $"{Property.DeclaringType?.Name}.{Property.Name}";
        if (Kind == EntityMemberKind.Ignored && Property.DeclaringType is { } owner && EntityTypeMetadata.IsComputed(owner, Property))
            return $"{name} has no set or init accessor, so it is computed rather than a column, and never written. Map it with [DataverseColumn] to write it, or write a column by name with Set(\"logicalname\", value).";
        if (Kind == EntityMemberKind.Ignored)
            return $"{name} is not a column ([JsonIgnore] or [JsonExtensionData]), so it is never written. Write a column by name with Set(\"logicalname\", value).";
        if (Kind != EntityMemberKind.Column || IsWritable)
            return null;
        if (IsAnnotation(Name))
            return $"{name} reads the annotation '{Name}', which a write cannot set.";
        if (EntityTypeMetadata.IsLookupValueName(Name))
            return $"{name} reads the lookup '{LogicalName}' by its value name '{Name}', which Dataverse rejects in a write. Map it with [DataverseLookup] to write it with Set, or use SetLookup.";
        return $"{name} has no public getter, so it is never written.";
    }

    /// <summary>
    /// Whether <paramref name="name"/> is an annotation, such as <c>@odata.etag</c> or
    /// <c>statecode@OData.Community.Display.V1.FormattedValue</c>: it names something Dataverse returns about a
    /// record or a column, not a value a write can set. A <c>{navigation}@odata.bind</c> name is not one: it writes a
    /// lookup.
    /// </summary>
    public static bool IsAnnotation(string name)
        => name.Contains('@', StringComparison.Ordinal) && !name.EndsWith("@odata.bind", StringComparison.Ordinal);

    /// <summary>The target of a polymorphic lookup with the given logical name, or <see langword="null"/>.</summary>
    public DataverseLookupTargetAttribute? FindTarget(string? logicalName)
        => logicalName is null ? null : Targets.FirstOrDefault(t => string.Equals(t.LogicalName, logicalName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The bind value for a polymorphic lookup: the target it points at and <c>/{entityset}({id})</c>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The reference's table is unknown or not a target of the lookup.</exception>
    public (DataverseLookupTargetAttribute Target, string Bind) ResolveBind(DataverseReference reference)
    {
        var target = FindTarget(reference.LogicalName) ?? throw new InvalidOperationException(
            reference.LogicalName is null
                ? $"{Property.DeclaringType?.Name}.{Property.Name} has no table, so it cannot be written. A response read without the " +
                  "Microsoft.Dynamics.CRM.lookuplogicalname annotation does not say which table the lookup points at."
                : $"{Property.DeclaringType?.Name}.{Property.Name} points at '{reference.LogicalName}', which is not one of its targets " +
                  $"({string.Join(", ", Targets.Select(t => t.LogicalName))}). Add a [DataverseLookupTarget] for it.");

        return (target, DataverseColumnResolver.FormatBind(target.EntitySet, reference.Id));
    }

    private static string Bind(string navigationProperty) => $"{navigationProperty}@odata.bind";
}

/// <summary>
/// The mapping of one POCO type, computed once: each public property classified as a column, lookup,
/// navigation property or ignored member. URL building, payload serialization, <c>SelectAll()</c> and
/// read-only filtering all read from this, so they agree on names.
/// </summary>
internal sealed class EntityTypeMetadata
{
    private static readonly ConcurrentDictionary<Type, EntityTypeMetadata> Cache = new();

    private readonly Dictionary<string, EntityMember> _byPropertyName;

    static EntityTypeMetadata()
    {
        DataverseTypeMapping.ResolversChanged += Cache.Clear;
    }

    private EntityTypeMetadata(Type type, NameResolverChain resolvers)
    {
        Type = type;
        RejectIncludedMembersOutsideTheMapping(type);
        var members = RecordProperties(type).ConvertAll(p => Classify(type, p, resolvers));
        RejectMembersSharingAName(type, members);
        Members = members;
        _byPropertyName = members.ToDictionary(m => m.Property.Name, StringComparer.Ordinal);
    }

    // System.Text.Json also reads and writes a field, or a property with no public accessor, marked [JsonInclude]. The
    // mapping, and so $select, read-only filtering and the schema validator, covers public properties only, so such a
    // member is rejected rather than sent without being described.
    private static void RejectIncludedMembersOutsideTheMapping(Type type)
    {
        const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        if (type.GetFields(Instance).FirstOrDefault(f => f.IsDefined(typeof(JsonIncludeAttribute), inherit: true)) is { } field)
        {
            throw new InvalidOperationException(
                $"{type.Name}.{field.Name} is a field marked [JsonInclude]. A model maps columns with public properties: " +
                $"declare it as public {CSharpTypeName.Of(field.FieldType)} {field.Name} {{ get; set; }}, or remove [JsonInclude].");
        }

        if (type.GetProperties(BindingFlags.NonPublic | BindingFlags.Instance).FirstOrDefault(p => p.IsDefined(typeof(JsonIncludeAttribute), inherit: true)) is { } property)
        {
            throw new InvalidOperationException(
                $"{type.Name}.{property.Name} is a property that is not public, marked [JsonInclude]. A model maps columns with public " +
                "properties: make it public, or remove [JsonInclude].");
        }
    }

    // System.Text.Json rejects a type with two properties under one JSON name, on the first read or write, with a
    // message that names one of them ("The JSON property name for 'Incident.title' collides with another property").
    // The names are compared without case, as responses are read. A lookup also holds the names it is written under,
    // and a polymorphic lookup the annotation it reads its table from, so a column mapped by hand to one of those is
    // rejected too. An ignored property holds no name.
    private static void RejectMembersSharingAName(Type type, List<EntityMember> members)
    {
        var holders = new Dictionary<string, EntityMember>(StringComparer.OrdinalIgnoreCase);

        foreach (var member in members)
        {
            if (member.Kind == EntityMemberKind.Ignored)
                continue;

            IEnumerable<string> names = member.Kind switch
            {
                EntityMemberKind.Lookup => [member.Name, .. member.WriteNames],
                EntityMemberKind.PolymorphicLookup => [member.Name, $"{member.Name}@{ODataPaging.LookupLogicalNameAnnotation}", .. member.WriteNames],
                _ => [member.Name]
            };

            foreach (var name in names)
            {
                if (holders.TryAdd(name, member) || holders[name] == member)
                    continue;

                throw new InvalidOperationException(
                    $"{type.Name}.{holders[name].Property.Name} and {type.Name}.{member.Property.Name} are both mapped to '{name}'. " +
                    "A name can be mapped by one property: remove one of them, or exclude it with [JsonIgnore].");
            }
        }
    }

    /// <summary>
    /// The public instance properties of <paramref name="type"/> that are mapped, one per name, in declaration order.
    /// Indexers and properties without a getter are left out. Of a property hidden with <c>new</c> and the one that
    /// hides it, the most derived one is the type's property, as it is for System.Text.Json.
    /// </summary>
    internal static List<PropertyInfo> RecordProperties(Type type)
    {
        var properties = new List<PropertyInfo>();

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0 || property.GetMethod is null)
                continue;

            var hidden = properties.FindIndex(p => p.Name == property.Name);
            if (hidden < 0)
                properties.Add(property);
            else if (properties[hidden].DeclaringType!.IsAssignableFrom(property.DeclaringType))
                properties[hidden] = property;
        }

        return properties;
    }

    /// <summary>The POCO type.</summary>
    public Type Type { get; }

    /// <summary>The type's public instance properties, in declaration order.</summary>
    public IReadOnlyList<EntityMember> Members { get; }

    /// <summary>Returns the mapping of <paramref name="type"/> by the process-wide resolvers, as the client uses it.</summary>
    public static EntityTypeMetadata For(Type type) => Cache.GetOrAdd(type, static t => new EntityTypeMetadata(t, NameResolverChain.ProcessWide));

    /// <summary>
    /// Builds the mapping of <paramref name="type"/> by the given resolvers, for a <see cref="DataverseMappings"/> with
    /// resolvers of its own. Not cached here.
    /// </summary>
    public static EntityTypeMetadata Build(Type type, NameResolverChain resolvers) => new(type, resolvers);

    /// <summary>Returns the mapping of the property named like <paramref name="member"/>, or <see langword="null"/>.</summary>
    public EntityMember? Find(MemberInfo member)
        => _byPropertyName.TryGetValue(member.Name, out var found) ? found : null;

    /// <summary>
    /// Whether reads of this type, or of the related records it holds, must request the
    /// <c>Microsoft.Dynamics.CRM.lookuplogicalname</c> annotation: true when it or any type reachable through its
    /// navigation properties has a polymorphic lookup.
    /// </summary>
    public bool ReadsLookupLogicalNames => _readsLookupLogicalNames ??= ComputeReadsLookupLogicalNames(this, []);

    private bool? _readsLookupLogicalNames;

    private static bool ComputeReadsLookupLogicalNames(EntityTypeMetadata metadata, HashSet<Type> visited)
    {
        if (!visited.Add(metadata.Type))
            return false;

        foreach (var member in metadata.Members)
        {
            if (member.Kind == EntityMemberKind.PolymorphicLookup)
                return true;

            if (member.Kind == EntityMemberKind.Navigation && ElementType(member.Property.PropertyType) is { } related
                && ComputeReadsLookupLogicalNames(For(related), visited))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The names <c>SelectAll()</c> requests: columns and lookups. Navigation properties, ignored members and
    /// write-only annotations (names containing '@') cannot be selected.
    /// </summary>
    public List<string> SelectableNames()
        => Members.Where(m => m.Kind is EntityMemberKind.Column or EntityMemberKind.Lookup or EntityMemberKind.PolymorphicLookup
                && !m.Name.Contains('@', StringComparison.Ordinal))
            .Select(m => m.Name)
            .Distinct(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The FetchXML attribute name of a member: the logical name of a lookup rather than its
    /// <c>_x_value</c> read name.
    /// </summary>
    public static string GetLogicalName(MemberInfo member)
    {
        if (member.DeclaringType is { } declaring && member is PropertyInfo
            && For(declaring).Find(member) is { } mapped)
        {
            return mapped.LogicalName;
        }

        return ToLogicalName(ODataPropertyNameCache.GetODataPropertyName(member));
    }

    private static EntityMember Classify(Type owner, PropertyInfo property, NameResolverChain resolvers)
    {
        var name = resolvers.PropertyName(property) ?? property.Name.ToLowerInvariant();

        if (property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
            return new EntityMember(property, EntityMemberKind.Ignored, name, name, null, []);

        if (IsComputed(owner, property, resolvers))
            return new EntityMember(property, EntityMemberKind.Ignored, name, name, null, []);

        var targets = DeclaredTargets(property);
        var isReference = property.PropertyType == typeof(DataverseReference);

        if (property.GetCustomAttribute<DataverseLookupAttribute>() is { } lookup)
        {
            // A custom resolver can still rename the read name; the logical name comes from the attribute.
            if (isReference)
                return new EntityMember(property, EntityMemberKind.PolymorphicLookup, name, lookup.LogicalName, lookup, ValidateTargets(owner, property, lookup, targets));

            if (property.PropertyType != typeof(Guid) && property.PropertyType != typeof(Guid?))
            {
                throw new InvalidOperationException(
                    $"[DataverseLookup] on {owner.Name}.{property.Name} requires a Guid, Guid? or DataverseReference property, not {property.PropertyType.Name}.");
            }

            if (lookup.TargetEntitySet is null || targets.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{owner.Name}.{property.Name} is a single-table lookup: use [DataverseLookup(\"{lookup.LogicalName}\", \"entityset\")] " +
                    "without [DataverseLookupTarget]. A lookup that can point at more than one table needs a DataverseReference property.");
            }

            return new EntityMember(property, EntityMemberKind.Lookup, name, lookup.LogicalName, lookup, []);
        }

        if (isReference || targets.Count > 0)
        {
            throw new InvalidOperationException(
                $"{owner.Name}.{property.Name} needs [DataverseLookup(\"logicalname\")] to map a DataverseReference or [DataverseLookupTarget].");
        }

        var type = property.PropertyType;

        // Captures what the other properties do not map: annotations such as @odata.etag and formatted values, and
        // columns the model leaves out. It is filled on read, but is not a column: never selected, and never written,
        // so a record read and sent back with SetFrom does not return what it captured.
        if (property.GetCustomAttribute<JsonExtensionDataAttribute>() is not null)
            return new EntityMember(property, EntityMemberKind.Ignored, name, name, null, []);

        // A column's value read as raw JSON, chosen on purpose: written back as it was read.
        if (IsRawJson(type))
            return new EntityMember(property, EntityMemberKind.Column, name, ToLogicalName(name), null, []);

        if (IsDictionary(type))
        {
            throw new InvalidOperationException(
                $"{owner.Name}.{property.Name} is {CSharpTypeName.Of(type)}, which no Dataverse column maps to. Give it the column's type " +
                "(such as string, int?, decimal? or DateTime?), JsonElement? to read the raw value, or a type mapped to the related " +
                "table; or mark it [JsonIgnore].");
        }

        if (ElementType(type) is not { } related)
            return new EntityMember(property, EntityMemberKind.Column, name, ToLogicalName(name), null, []);

        // A class, or a collection of one, holds related records. Unless its type is mapped to a table it would be
        // selected and written as a column, sending the related record as a nested object.
        if (resolvers.EntitySetName(related) is null)
        {
            throw new InvalidOperationException(
                $"{owner.Name}.{property.Name} holds {CSharpTypeName.Of(related)}, which is not mapped to a table. A property that holds a " +
                "related record, or a collection of them, needs a type with [DataverseEntity] or [EntitySet], or one a registered " +
                $"IDataverseNameResolver maps. Map {CSharpTypeName.Of(related)}, or mark the property [JsonIgnore].");
        }

        return new EntityMember(property, EntityMemberKind.Navigation, name, ToLogicalName(name), null, []);
    }

    // The targets of the most derived declaration that has any: an override that declares targets replaces the list of
    // the property it overrides, and one that declares none keeps it. [DataverseLookupTarget] allows several and is
    // inherited, so reading it with inheritance would return both lists together.
    private static List<DataverseLookupTargetAttribute> DeclaredTargets(PropertyInfo property)
    {
        for (var declaration = property; declaration is not null; declaration = Overridden(declaration))
        {
            var targets = declaration.GetCustomAttributes<DataverseLookupTargetAttribute>(inherit: false).ToList();
            if (targets.Count > 0)
                return targets;
        }

        return [];
    }

    // The property an override overrides, declared on the nearest base type; null for a property that overrides
    // nothing, including one that hides another with 'new'.
    private static PropertyInfo? Overridden(PropertyInfo property)
    {
        var accessor = property.GetMethod ?? property.SetMethod;
        if (accessor is null || accessor.GetBaseDefinition().DeclaringType == accessor.DeclaringType)
            return null;

        const BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly;
        for (var type = property.DeclaringType?.BaseType; type is not null; type = type.BaseType)
        {
            if (type.GetProperty(property.Name, Declared) is { } declared)
                return declared;
        }

        return null;
    }

    /// <summary>
    /// Whether <paramref name="property"/> holds a value the model computes: it has no <c>set</c> or <c>init</c>
    /// accessor, so a response never fills it, and sending it is rarely meant. It is a column all the same when it is
    /// mapped explicitly (a mapping attribute, a resolver that names it, or <c>[JsonInclude]</c>), or when the
    /// constructor System.Text.Json creates the type with takes it, so a response does fill it.
    /// </summary>
    internal static bool IsComputed(Type owner, PropertyInfo property)
        => IsComputed(owner, property, NameResolverChain.ProcessWide);

    private static bool IsComputed(Type owner, PropertyInfo property, NameResolverChain resolvers)
        => property.SetMethod is null
            && resolvers.PropertyName(property) is null
            && !property.IsDefined(typeof(JsonIncludeAttribute), inherit: true)
            && !IsFilledByConstructor(owner, property);

    // The constructor System.Text.Json uses: the one marked [JsonConstructor], or the only public one when there is no
    // public parameterless constructor. Its parameters bind to properties by name, ignoring case.
    private static bool IsFilledByConstructor(Type owner, PropertyInfo property)
    {
        var constructors = owner.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        var constructor = constructors.FirstOrDefault(c => c.IsDefined(typeof(JsonConstructorAttribute), inherit: false));
        if (constructor is null)
        {
            var visible = constructors.Where(c => c.IsPublic).ToList();
            if (visible.Count == 1 && visible[0].GetParameters().Length > 0)
                constructor = visible[0];
        }

        return constructor?.GetParameters().Any(p => string.Equals(p.Name, property.Name, StringComparison.OrdinalIgnoreCase)) == true;
    }

    private static List<DataverseLookupTargetAttribute> ValidateTargets(
        Type owner, PropertyInfo property, DataverseLookupAttribute lookup, List<DataverseLookupTargetAttribute> targets)
    {
        if (lookup.TargetEntitySet is not null)
        {
            throw new InvalidOperationException(
                $"{owner.Name}.{property.Name} is a DataverseReference: use [DataverseLookup(\"{lookup.LogicalName}\")] with one " +
                "[DataverseLookupTarget] per table, not a single target entity set.");
        }

        if (targets.Count == 0)
        {
            throw new InvalidOperationException(
                $"{owner.Name}.{property.Name} needs at least one [DataverseLookupTarget(\"logicalname\", \"entityset\", \"navigationproperty\")].");
        }

        var duplicate = targets.GroupBy(t => t.LogicalName, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1);
        if (duplicate is not null)
            throw new InvalidOperationException($"{owner.Name}.{property.Name} declares the target '{duplicate.Key}' more than once.");

        return targets;
    }

    // A type that holds any JSON value: object, JsonElement, JsonDocument or a JsonNode.
    private static bool IsRawJson(Type type)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        return type == typeof(object) || type == typeof(JsonElement) || type == typeof(JsonDocument) || typeof(JsonNode).IsAssignableFrom(type);
    }

    // A map of names to values. No column holds one, and it would be written as a nested object.
    private static bool IsDictionary(Type type)
        => typeof(IDictionary).IsAssignableFrom(type)
            || type.GetInterfaces().Append(type).Any(i => i.IsGenericType
                && (i.GetGenericTypeDefinition() == typeof(IDictionary<,>) || i.GetGenericTypeDefinition() == typeof(IReadOnlyDictionary<,>)));

    /// <summary>The related record type a navigation property holds, and whether it holds a collection of them.</summary>
    internal static (Type? Type, bool IsCollection) RelatedRecordType(Type propertyType)
        => (ElementType(propertyType), propertyType != typeof(string) && typeof(IEnumerable).IsAssignableFrom(propertyType));

    // The record type a property holds: the type itself, or the element type of a collection. Null for scalars.
    private static Type? ElementType(Type type)
    {
        if (type == typeof(string) || type.IsPrimitive || type.IsEnum || Nullable.GetUnderlyingType(type) != null)
            return null;

        var element = type;
        if (typeof(IEnumerable).IsAssignableFrom(type))
        {
            element = type.IsArray
                ? type.GetElementType()
                : type.GetInterfaces().Append(type)
                    .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                    ?.GetGenericArguments()[0];
        }

        return element is { IsClass: true } && element != typeof(string) ? element : null;
    }

    /// <summary>Whether <paramref name="name"/> is a lookup's read name, <c>_{column}_value</c>.</summary>
    internal static bool IsLookupValueName(string name) => !string.Equals(ToLogicalName(name), name, StringComparison.Ordinal);

    // "_primarycontactid_value" → "primarycontactid": a lookup mapped by its read name without [DataverseLookup].
    private static string ToLogicalName(string name)
        => name.Length > "__value".Length && name.StartsWith('_') && name.EndsWith("_value", StringComparison.Ordinal)
            ? name[1..^"_value".Length]
            : name;
}
