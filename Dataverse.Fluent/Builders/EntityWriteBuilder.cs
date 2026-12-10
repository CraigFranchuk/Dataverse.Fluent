using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for writing a single entity (Create, Update, Upsert). Returned by the write methods of
/// <see cref="EntityBuilder{T}"/> (<see cref="EntityBuilder{T}.Set(string, object?)"/>,
/// <see cref="EntityBuilder{T}.SetFrom(T)"/>, <see cref="EntityBuilder{T}.WithETag(string)"/>, ...); it offers
/// only payload, response and concurrency options and the write terminals, so a read option such as
/// <c>Select</c> cannot be chained onto a write.
/// </summary>
/// <typeparam name="T">The POCO type for the entity. Use [JsonPropertyName("logicalname")] attributes for mapping.</typeparam>
/// <remarks>
/// This type is not thread-safe. The terminal methods mark the operation as consumed; subsequent calls throw
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class EntityWriteBuilder<T>
{
    private readonly EntityRequest _request;
    private readonly JsonObject _payload = new();

    // Payload properties copied by SetFrom that are subject to [DataverseReadOnly] filtering. They are
    // filtered when the operation is known, because the attribute's rules depend on it.
    private readonly HashSet<string> _setFromProperties = new(StringComparer.Ordinal);

    // Payload properties written by Set, SetLookup and the like. They are always sent, and SetFrom does not copy over
    // them, so an explicit value wins whichever call came first.
    private readonly HashSet<string> _explicitProperties = new(StringComparer.Ordinal);

    // Polymorphic lookups copied by SetFrom whose reference cannot be bound (see UnwritableReferences), with the error
    // that writing them raises. Like read-only filtering, the decision waits for the operation: a lookup that is
    // read-only for it is not sent, so it is not an error.
    private readonly List<(EntityMember Member, InvalidOperationException Error)> _unwritable = [];

    private static readonly DataverseOperation[] AnyOperation = [DataverseOperation.Create, DataverseOperation.Update];

    // ETag for optimistic concurrency control
    private string? _etag;

    // Properties of the returned representation ($select), set by ReturnRepresentation(selector)
    private readonly List<string> _representationSelect = [];

    internal EntityWriteBuilder(EntityRequest request)
    {
        _request = request;
    }

    /// <summary>
    /// Specifies the ID of the entity to update or upsert.
    /// </summary>
    public EntityWriteBuilder<T> WithId(Guid id)
    {
        _request.EntityId = RecordId.ThrowIfEmpty(id, nameof(id));
        return this;
    }

    /// <inheritdoc cref="EntityBuilder{T}.WithReference(Models.BatchReference)"/>
    public EntityWriteBuilder<T> WithReference(Models.BatchReference reference)
    {
        _request.SetReference(reference);
        return this;
    }

    /// <summary>
    /// Updates or upserts the entity by an alternate key. Call once per key attribute for a composite key.
    /// </summary>
    public EntityWriteBuilder<T> UsingAlternateKey(string keyName, object keyValue)
    {
        _request.AddAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Updates or upserts the entity by an alternate key using a strongly-typed expression.
    /// </summary>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., x => x.AccountNumber)</param>
    /// <param name="keyValue">The alternate key value</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    public EntityWriteBuilder<T> UsingAlternateKey<TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty keyValue)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        _request.AddAlternateKey(EntityRequest.GetJsonPropertyName(propertyExpression), keyValue!);
        return this;
    }

    /// <summary>
    /// Makes <see cref="UpdateAsync"/> conditional on the record's version (optimistic concurrency): the ETag is sent
    /// as <c>If-Match</c>, and Dataverse answers 412 Precondition Failed, changing nothing, when the record has changed
    /// since the ETag was read.
    /// </summary>
    /// <remarks>
    /// Only an update takes an ETag. <see cref="UpsertAsync"/> and <see cref="ToUpsertRequest"/> throw when one was
    /// given, rather than send the write without the condition.
    /// </remarks>
    /// <param name="etag">The ETag from a previous retrieve: <c>RetrieveWithMetadataAsync().ETag</c>, or a property
    /// mapped to <c>@odata.etag</c>.</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <exception cref="ArgumentException"><paramref name="etag"/> is null, empty or whitespace. An update without
    /// the condition would overwrite a concurrent change.</exception>
    public EntityWriteBuilder<T> WithETag(string etag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);

        _etag = etag;
        return this;
    }

    /// <summary>
    /// Sets a property value in the payload.
    /// </summary>
    public EntityWriteBuilder<T> Set(string logicalName, object? value)
    {
        // An explicitly set value is always sent, even for a [DataverseReadOnly] property, and replaces a lookup
        // SetFrom could not write.
        MarkExplicit(logicalName);

        if (value != null)
        {
            var serialized = JsonSerializer.SerializeToNode(value, value.GetType(), JsonDefaults.PayloadSerialization);
            _payload[logicalName] = serialized;
        }
        else
        {
            _payload[logicalName] = null; // Explicit null for clearing fields
        }
        return this;
    }

    /// <summary>
    /// Sets a property value in the payload using a strongly-typed expression.
    /// </summary>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., x => x.Name)</param>
    /// <param name="value">The value to set (use null to clear a field)</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// A <see cref="DataverseLookupAttribute"/> property is written as <c>{navigation}@odata.bind</c>; a
    /// <see langword="null"/> or <see cref="Guid.Empty"/> value clears the lookup. A polymorphic lookup
    /// (<see cref="DataverseReference"/>) is written with the navigation property of the table it points at.
    /// </remarks>
    /// <exception cref="ArgumentException">The property holds related records (a navigation property), or it is one that
    /// <c>SetFrom</c> never writes: <c>[JsonIgnore]</c> or <c>[JsonExtensionData]</c>, an annotation, a lookup mapped by
    /// its <c>_x_value</c> name, or a property without a public getter. <see cref="Set(string, object?)"/> writes any name.</exception>
    /// <exception cref="InvalidOperationException">A <see cref="DataverseReference"/> points at a table that is not one
    /// of the lookup's targets.</exception>
    public EntityWriteBuilder<T> Set<TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty? value)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        var property = Expressions.MemberPathExtractor.GetProperty(propertyExpression);
        var member = EntityTypeMetadata.For(typeof(T)).Find(property);

        switch (member?.Kind)
        {
            case EntityMemberKind.Lookup:
                var target = value is Guid id && id != Guid.Empty
                    ? DataverseColumnResolver.FormatBind(member.Lookup!.TargetEntitySet!, id)
                    : null;
                return Set(member.WriteName, target);

            case EntityMemberKind.PolymorphicLookup:
                // Every navigation property of the lookup writes the same column: drop any earlier value first.
                foreach (var name in member.WriteNames)
                    _payload.Remove(name);

                if (value is DataverseReference reference && reference.Id != Guid.Empty)
                {
                    var (lookupTarget, bind) = member.ResolveBind(reference);
                    return Set($"{lookupTarget.NavigationProperty}@odata.bind", bind);
                }

                // Clearing: null on one navigation property clears the column, whichever table it pointed at.
                return Set(member.WriteName, null);

            case EntityMemberKind.Navigation:
                throw new ArgumentException(
                    $"{typeof(T).Name}.{property.Name} holds related records, which cannot be set as a value. " +
                    "Use SetLookup to point a lookup at an existing record, or Associate() to link records.",
                    nameof(propertyExpression));

            // What SetFrom never writes, Set does not write either.
            case not null when member.WhyNotWritable() is { } reason:
                throw new ArgumentException(reason, nameof(propertyExpression));

            default:
                var column = EntityRequest.GetJsonPropertyName(propertyExpression);

                // A property with its own [JsonConverter] is written as SetFrom writes it.
                if (EntityPayload.TrySerializeWithPropertyConverter(typeof(T), property, value, out var converted))
                {
                    MarkExplicit(column);
                    _payload[column] = converted;
                    return this;
                }

                return Set(column, value);
        }
    }

    /// <summary>
    /// Sets a lookup field to reference an entity by its ID.
    /// </summary>
    /// <param name="lookupField">The lookup field name (e.g., "parentcustomerid_account")</param>
    /// <param name="relatedEntitySet">The related entity set name (e.g., "accounts")</param>
    /// <param name="relatedEntityId">The ID of the related entity</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Create contact linked to account
    /// await client.Entity&lt;Contact&gt;()
    ///     .Set(c => c.FirstName, "John")
    ///     .Set(c => c.LastName, "Doe")
    ///     .SetLookup("parentcustomerid_account", "accounts", parentAccountId)
    ///     .CreateAsync();
    /// </code>
    /// </example>
    public EntityWriteBuilder<T> SetLookup(string lookupField, string relatedEntitySet, Guid relatedEntityId)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));

        var bindingValue = $"/{relatedEntitySet}({relatedEntityId})";
        return Set($"{lookupField}@odata.bind", bindingValue);
    }

    /// <summary>
    /// Sets a <see cref="DataverseLookupAttribute"/> property to reference a record by its ID in an entity set given
    /// at run time. The navigation property comes from the attribute; <paramref name="relatedEntitySet"/> replaces the
    /// attribute's entity set. Use it when one record type is read from several tables (the <c>entitySet</c>
    /// override), so a lookup back to "the same table" points at whichever table the record came from. Otherwise
    /// <see cref="Set{TProperty}(Expression{Func{T, TProperty}}, TProperty)"/> takes both names from the attribute.
    /// </summary>
    /// <typeparam name="TProperty">The type of the lookup property</typeparam>
    /// <param name="lookup">Expression pointing to the lookup property (e.g., x => x.ParentMessage)</param>
    /// <param name="relatedEntitySet">The related entity set name (e.g., "new_messages")</param>
    /// <param name="relatedEntityId">The ID of the related entity</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// A polymorphic lookup (<see cref="DataverseReference"/>) is bound through the navigation property of the target
    /// whose entity set is <paramref name="relatedEntitySet"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">The property is not mapped with <see cref="DataverseLookupAttribute"/>, or
    /// it is a polymorphic lookup and <paramref name="relatedEntitySet"/> is not the entity set of one of its targets.</exception>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, string relatedEntitySet, Guid relatedEntityId)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));

        var property = Expressions.MemberPathExtractor.GetProperty(lookup);
        var member = EntityTypeMetadata.For(typeof(T)).Find(property);
        var name = $"{typeof(T).Name}.{property.Name}";

        switch (member?.Kind)
        {
            case EntityMemberKind.Lookup:
                return SetLookup(member.Lookup!.NavigationProperty, relatedEntitySet, relatedEntityId);

            case EntityMemberKind.PolymorphicLookup:
                var target = member.Targets.FirstOrDefault(t => string.Equals(t.EntitySet, relatedEntitySet, StringComparison.Ordinal))
                    ?? throw new ArgumentException(
                        $"'{relatedEntitySet}' is not the entity set of one of the targets of {name} " +
                        $"({string.Join(", ", member.Targets.Select(t => t.EntitySet))}). Add a [DataverseLookupTarget] for it.",
                        nameof(relatedEntitySet));

                // Every navigation property of the lookup writes the same column: drop any earlier value first.
                foreach (var writeName in member.WriteNames)
                    _payload.Remove(writeName);

                return SetLookup(target.NavigationProperty, relatedEntitySet, relatedEntityId);

            default:
                throw new ArgumentException(
                    $"{name} is not a lookup. Map it with [DataverseLookup(\"logicalname\", \"entityset\")], " +
                    "or name the lookup with SetLookup(lookupField, relatedEntitySet, relatedEntityId).",
                    nameof(lookup));
        }
    }

    /// <summary>
    /// Sets a <see cref="DataverseLookupAttribute"/> property to reference the record an earlier operation of the same
    /// batch changeset creates. The navigation property comes from the attribute, and the bind is the reference
    /// (<c>"parentcustomerid_account@odata.bind": "$1"</c>), which Dataverse resolves to the new record.
    /// </summary>
    /// <typeparam name="TProperty">The type of the lookup property</typeparam>
    /// <param name="lookup">Expression pointing to the lookup property (e.g., x => x.ParentAccount)</param>
    /// <param name="reference">The reference <see cref="BatchBuilder.Add(DataverseRequest, out Models.BatchReference)"/>
    /// or an <c>AddCreate</c> returned for the operation that creates the record.</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// The request exists only for a batch: build it with <see cref="ToCreateRequest"/>, <see cref="ToUpdateRequest"/>
    /// or <see cref="ToUpsertRequest"/> and add it to the changeset of the operation the reference came from.
    /// <see cref="BatchBuilder.Add(DataverseRequest)"/> throws when that operation is not in the current changeset,
    /// and <see cref="CreateAsync"/>, <see cref="UpdateAsync"/> and <see cref="UpsertAsync"/> throw
    /// <see cref="InvalidOperationException"/>. For a polymorphic lookup (<see cref="DataverseReference"/>), name the
    /// target with <see cref="SetLookup{TProperty}(Expression{Func{T, TProperty}}, string, Models.BatchReference)"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// await client.Batch()
    ///     .Add(client.Entity&lt;Account&gt;().Set(a =&gt; a.Name, "Contoso").ToCreateRequest(), out var account)
    ///     .Add(client.Entity&lt;Contact&gt;().Set(c =&gt; c.LastName, "Rivera").SetLookup(c =&gt; c.ParentAccount, account).ToCreateRequest())
    ///     .ExecuteAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">The property is not mapped with <see cref="DataverseLookupAttribute"/>, it
    /// is a polymorphic lookup, which does not say which table the new record is in, or
    /// <paramref name="reference"/> is not one a batch returned.</exception>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, Models.BatchReference reference)
        => SetLookupToReference(lookup, relatedEntitySet: null, reference);

    /// <summary>
    /// Sets a <see cref="DataverseLookupAttribute"/> property to reference the record an earlier operation of the same
    /// batch changeset creates, naming the entity set that record is in: for a polymorphic lookup
    /// (<see cref="DataverseReference"/>), which is bound through the navigation property of the target with that
    /// entity set. See <see cref="SetLookup{TProperty}(Expression{Func{T, TProperty}}, Models.BatchReference)"/>.
    /// </summary>
    /// <typeparam name="TProperty">The type of the lookup property</typeparam>
    /// <param name="lookup">Expression pointing to the lookup property (e.g., x => x.Customer)</param>
    /// <param name="relatedEntitySet">The entity set of the record the reference stands for (e.g., "accounts")</param>
    /// <param name="reference">The reference to the operation that creates the record.</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <exception cref="ArgumentException">The property is not mapped with <see cref="DataverseLookupAttribute"/>, it
    /// is a polymorphic lookup and <paramref name="relatedEntitySet"/> is not the entity set of one of its targets, or
    /// <paramref name="reference"/> is not one a batch returned.</exception>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, string relatedEntitySet, Models.BatchReference reference)
    {
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));

        return SetLookupToReference(lookup, relatedEntitySet, reference);
    }

    private EntityWriteBuilder<T> SetLookupToReference<TProperty>(Expression<Func<T, TProperty>> lookup, string? relatedEntitySet, Models.BatchReference reference)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (reference.ContentId <= 0)
            throw new ArgumentException(
                "The reference is not one a batch returned. Use the reference from BatchBuilder.Add(request, out reference) or AddCreate(entity, out reference).",
                nameof(reference));

        var property = Expressions.MemberPathExtractor.GetProperty(lookup);
        var member = EntityTypeMetadata.For(typeof(T)).Find(property);
        var name = $"{typeof(T).Name}.{property.Name}";

        switch (member?.Kind)
        {
            // The reference names the record, table included, so the attribute's entity set is not written.
            case EntityMemberKind.Lookup:
                return Set($"{member.Lookup!.NavigationProperty}@odata.bind", reference.Token);

            case EntityMemberKind.PolymorphicLookup when relatedEntitySet is null:
                throw new ArgumentException(
                    $"{name} can point at more than one table ({string.Join(", ", member.Targets.Select(t => t.EntitySet))}), " +
                    "and the reference does not say which one the new record is in. Name its entity set: " +
                    "SetLookup(lookup, relatedEntitySet, reference).",
                    nameof(lookup));

            case EntityMemberKind.PolymorphicLookup:
                var target = member.Targets.FirstOrDefault(t => string.Equals(t.EntitySet, relatedEntitySet, StringComparison.Ordinal))
                    ?? throw new ArgumentException(
                        $"'{relatedEntitySet}' is not the entity set of one of the targets of {name} " +
                        $"({string.Join(", ", member.Targets.Select(t => t.EntitySet))}). Add a [DataverseLookupTarget] for it.",
                        nameof(relatedEntitySet));

                // Every navigation property of the lookup writes the same column: drop any earlier value first.
                foreach (var writeName in member.WriteNames)
                    _payload.Remove(writeName);

                return Set($"{target.NavigationProperty}@odata.bind", reference.Token);

            default:
                throw new ArgumentException(
                    $"{name} is not a lookup. Map it with [DataverseLookup(\"logicalname\", \"entityset\")], " +
                    "or write the bind by name: Set(\"navigationproperty@odata.bind\", reference.Token).",
                    nameof(lookup));
        }
    }

    /// <summary>
    /// Sets a lookup field to reference an entity by its alternate key.
    /// </summary>
    /// <param name="lookupField">The lookup field name (e.g., "parentcustomerid_account")</param>
    /// <param name="relatedEntitySet">The related entity set name (e.g., "accounts")</param>
    /// <param name="alternateKeyName">The alternate key attribute name</param>
    /// <param name="alternateKeyValue">The alternate key value</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Create contact linked to account by account number
    /// await client.Entity&lt;Contact&gt;()
    ///     .Set(c => c.FirstName, "John")
    ///     .Set(c => c.LastName, "Doe")
    ///     .SetLookupByAlternateKey("parentcustomerid_account", "accounts",
    ///         "accountnumber", "ACC-001")
    ///     .CreateAsync();
    /// </code>
    /// </example>
    public EntityWriteBuilder<T> SetLookupByAlternateKey(string lookupField, string relatedEntitySet,
        string alternateKeyName, object alternateKeyValue)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        if (string.IsNullOrWhiteSpace(alternateKeyName))
            throw new ArgumentNullException(nameof(alternateKeyName));

        var bindingValue = $"/{relatedEntitySet}({AlternateKeyFormatter.FormatKeyValue(alternateKeyName, alternateKeyValue, KeyPlacement.JsonBody)})";
        return Set($"{lookupField}@odata.bind", bindingValue);
    }

    /// <summary>
    /// Sets a lookup field to reference an entity by its alternate key using strongly-typed expressions.
    /// </summary>
    /// <typeparam name="TRelated">The type of the related entity</typeparam>
    /// <typeparam name="TKey">The type of the alternate key property</typeparam>
    /// <param name="lookupField">The lookup field name (e.g., "parentcustomerid_account")</param>
    /// <param name="relatedEntitySet">The related entity set name (e.g., "accounts")</param>
    /// <param name="keyExpression">Expression pointing to the alternate key property</param>
    /// <param name="keyValue">The alternate key value</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Create contact linked to account by account number (type-safe)
    /// await client.Entity&lt;Contact&gt;()
    ///     .Set(c => c.FirstName, "John")
    ///     .Set(c => c.LastName, "Doe")
    ///     .SetLookupByAlternateKey&lt;Account, string&gt;("parentcustomerid_account", "accounts",
    ///         a => a.AccountNumber, "ACC-001")
    ///     .CreateAsync();
    /// </code>
    /// </example>
    public EntityWriteBuilder<T> SetLookupByAlternateKey<TRelated, TKey>(string lookupField, string relatedEntitySet,
        Expression<Func<TRelated, TKey>> keyExpression, TKey keyValue)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        ArgumentNullException.ThrowIfNull(keyExpression);

        var keyName = EntityRequest.GetJsonPropertyName(keyExpression);
        return SetLookupByAlternateKey(lookupField, relatedEntitySet, keyName, keyValue!);
    }

    /// <summary>
    /// Sets a lookup field to reference an entity by multiple alternate keys (composite key).
    /// </summary>
    /// <param name="lookupField">The lookup field name (e.g., "parentcustomerid_account")</param>
    /// <param name="relatedEntitySet">The related entity set name (e.g., "accounts")</param>
    /// <param name="alternateKeys">Dictionary of alternate key names and values</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Create record linked to entity with composite key
    /// await client.Entity&lt;OrderLine&gt;()
    ///     .Set(ol => ol.Quantity, 5)
    ///     .SetLookupByAlternateKeys("productid", "products",
    ///         new Dictionary&lt;string, object&gt;
    ///         {
    ///             { "dataareaid", "USMF" },
    ///             { "itemnumber", "A0001" }
    ///         })
    ///     .CreateAsync();
    /// </code>
    /// </example>
    public EntityWriteBuilder<T> SetLookupByAlternateKeys(string lookupField, string relatedEntitySet,
        Dictionary<string, object> alternateKeys)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));

        var bindingValue = $"/{relatedEntitySet}({AlternateKeyFormatter.FormatCompositeKey(alternateKeys, KeyPlacement.JsonBody)})";
        return Set($"{lookupField}@odata.bind", bindingValue);
    }

    /// <summary>
    /// Sets a <see cref="DataverseLookupAttribute"/> property to reference a record by its alternate key. The
    /// navigation property and the related entity set come from the attribute.
    /// </summary>
    /// <typeparam name="TProperty">The type of the lookup property</typeparam>
    /// <typeparam name="TRelated">The type of the related entity</typeparam>
    /// <typeparam name="TKey">The type of the alternate key property</typeparam>
    /// <param name="lookup">Expression pointing to the lookup property (e.g., x => x.Employer)</param>
    /// <param name="keyExpression">Expression pointing to the alternate key property of the related entity</param>
    /// <param name="keyValue">The alternate key value</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// A polymorphic lookup (<see cref="DataverseReference"/>) is bound to the target whose table is
    /// <typeparamref name="TRelated"/>'s, as named by its <see cref="DataverseEntityAttribute"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// // [DataverseLookup("parentcustomerid_account", "accounts")] public Guid? ParentAccount { get; set; }
    /// await client.Entity&lt;Contact&gt;()
    ///     .Set(c => c.LastName, "Doe")
    ///     .SetLookupByAlternateKey(c => c.ParentAccount, (Account a) => a.AccountNumber, "ACC-001")
    ///     .CreateAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">The property is not mapped with <see cref="DataverseLookupAttribute"/>, or
    /// it is a polymorphic lookup and <typeparamref name="TRelated"/> is not one of its targets.</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKey<TProperty, TRelated, TKey>(Expression<Func<T, TProperty>> lookup,
        Expression<Func<TRelated, TKey>> keyExpression, TKey keyValue)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(keyExpression);

        var (navigation, relatedEntitySet) = ResolveLookup(lookup, typeof(TRelated));
        return SetLookupByAlternateKey(navigation, relatedEntitySet, EntityRequest.GetJsonPropertyName(keyExpression), keyValue!);
    }

    /// <summary>
    /// Sets a <see cref="DataverseLookupAttribute"/> property to reference a record by multiple alternate keys
    /// (composite key). The navigation property and the related entity set come from the attribute.
    /// </summary>
    /// <typeparam name="TProperty">The type of the lookup property</typeparam>
    /// <param name="lookup">Expression pointing to the lookup property (e.g., x => x.Product)</param>
    /// <param name="alternateKeys">Dictionary of alternate key names and values</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <exception cref="ArgumentException">The property is not mapped with <see cref="DataverseLookupAttribute"/>, it
    /// is a polymorphic lookup (<see cref="DataverseReference"/>), which does not say which table the keys belong to,
    /// or <paramref name="alternateKeys"/> is empty.</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKeys<TProperty>(Expression<Func<T, TProperty>> lookup,
        Dictionary<string, object> alternateKeys)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        var (navigation, relatedEntitySet) = ResolveLookup(lookup, related: null);
        return SetLookupByAlternateKeys(navigation, relatedEntitySet, alternateKeys);
    }

    // The navigation property and entity set a [DataverseLookup] property binds to. A polymorphic lookup binds to the
    // target of the related type's table; its other navigation properties are dropped from the payload, as Set does.
    private (string Navigation, string EntitySet) ResolveLookup<TProperty>(Expression<Func<T, TProperty>> lookup, Type? related)
    {
        var property = Expressions.MemberPathExtractor.GetProperty(lookup);
        var member = EntityTypeMetadata.For(typeof(T)).Find(property);
        var name = $"{typeof(T).Name}.{property.Name}";

        switch (member?.Kind)
        {
            case EntityMemberKind.Lookup:
                return (member.Lookup!.NavigationProperty, member.Lookup.TargetEntitySet!);

            case EntityMemberKind.PolymorphicLookup when related is null:
                throw new ArgumentException(
                    $"{name} can point at more than one table, so the keys do not say which one. " +
                    "Use SetLookupByAlternateKeys(lookupField, relatedEntitySet, alternateKeys).",
                    nameof(lookup));

            case EntityMemberKind.PolymorphicLookup:
                var target = member.FindTarget(AttributeNameResolver.ResolveEntityLogicalName(related))
                    ?? throw new ArgumentException(
                        $"{related.Name} is not one of the targets of {name} " +
                        $"({string.Join(", ", member.Targets.Select(t => t.LogicalName))}). The related type needs " +
                        "[DataverseEntity] with the logical name of a [DataverseLookupTarget] on the property.",
                        nameof(lookup));

                foreach (var writeName in member.WriteNames)
                    _payload.Remove(writeName);

                return (target.NavigationProperty, target.EntitySet);

            default:
                throw new ArgumentException(
                    $"{name} is not a lookup. Map it with [DataverseLookup(\"logicalname\", \"entityset\")], " +
                    "or name the lookup and the entity set with the string overload.",
                    nameof(lookup));
        }
    }

    /// <summary>
    /// Sets all properties from an entity instance.
    /// Uses JsonSerializer to respect [JsonPropertyName] attributes and ignore conditions.
    /// Properties marked with [DataverseReadOnly] are excluded according to the operation that is executed:
    /// <see cref="CreateAsync"/> and a create-only upsert (<see cref="UpsertConflictResolution.PreventUpdate"/>)
    /// leave out properties marked for Create. Every operation that can update a record
    /// (<see cref="UpdateAsync"/> and the default upsert) leaves out properties marked for Create or Update, so
    /// a create-only marker such as the one on <c>statecode</c> never sends a default value over an existing record.
    /// Values set explicitly with <see cref="Set(string, object?)"/>, <c>SetLookup</c> and the like are always sent,
    /// and are kept whether they were set before or after <c>SetFrom</c>: <c>SetFrom</c> does not copy over them.
    /// </summary>
    public EntityWriteBuilder<T> SetFrom(T entity)
    {
        return SetFrom(entity, excludeReadOnly: true);
    }

    /// <summary>
    /// Sets all properties from an entity instance with control over read-only property handling.
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="excludeReadOnly">If true, excludes properties marked with [DataverseReadOnly] attribute
    /// for the operation that is executed (see <see cref="SetFrom(T)"/>)</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    public EntityWriteBuilder<T> SetFrom(T entity, bool excludeReadOnly)
    {
        return CopyFrom(entity, excludeReadOnly, exclude: null);
    }

    /// <summary>
    /// Sets properties from an entity instance, excluding specific properties by name. Properties marked
    /// with [DataverseReadOnly] are also excluded (see <see cref="SetFrom(T)"/>).
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="exclude">Property names (logical names) to exclude</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    public EntityWriteBuilder<T> SetFrom(T entity, params string[] exclude)
    {
        ArgumentNullException.ThrowIfNull(exclude);

        // A lookup is written as a bind, so its logical or read name excludes its bind names too.
        var excluded = new HashSet<string>(exclude, StringComparer.OrdinalIgnoreCase);
        foreach (var member in EntityTypeMetadata.For(typeof(T)).Members)
        {
            if (excluded.Contains(member.LogicalName) || excluded.Contains(member.Name))
                excluded.UnionWith(member.WriteNames);
        }

        return CopyFrom(entity, excludeReadOnly: true, excluded);
    }

    /// <summary>
    /// Sets properties from an entity instance, excluding specific properties by expression. Properties
    /// marked with [DataverseReadOnly] are also excluded (see <see cref="SetFrom(T)"/>).
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="exclude">Expressions pointing to properties to exclude</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    public EntityWriteBuilder<T> SetFromExcept(T entity, params Expression<Func<T, object?>>[] exclude)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var metadata = EntityTypeMetadata.For(typeof(T));
        var excludedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var expr in exclude)
        {
            // A lookup is written under its bind name(s), not the _x_value name it is read by.
            if (metadata.Find(Expressions.MemberPathExtractor.GetProperty(expr)) is { } member)
                excludedNames.UnionWith(member.WriteNames);
            else
                excludedNames.Add(EntityRequest.GetJsonPropertyName(expr));
        }

        return CopyFrom(entity, excludeReadOnly: true, excludedNames);
    }

    private EntityWriteBuilder<T> CopyFrom(T entity, bool excludeReadOnly, HashSet<string>? exclude)
    {
        ArgumentNullException.ThrowIfNull(entity);

        JsonNode? serialized;
        List<(EntityMember Member, InvalidOperationException Error)> unwritable;
        using (var references = UnwritableReferences.Collect())
        {
            serialized = JsonSerializer.SerializeToNode(entity, JsonDefaults.EntityPayload);

            // An excluded lookup is not sent. One that no operation leaves out (no read-only marker, or read-only
            // filtering turned off) is sent whatever the operation, so its error is thrown now, before the builder
            // changes; only one with a read-only marker waits for the operation.
            unwritable = references.Found.FindAll(found => exclude?.Contains(found.Member.WriteName) != true
                && !found.Member.WriteNames.Any(_explicitProperties.Contains));
            foreach (var (member, error) in unwritable)
            {
                if (!excludeReadOnly || !EntityPayload.IsReadOnlyForAny(typeof(T), member, AnyOperation))
                    UnwritableReferences.Throw(error);
            }
        }

        if (serialized is JsonObject obj)
        {
            // The serialized record is not used again, so its values are moved into the payload, not copied (#334).
            // A value belongs to one object at a time: clearing the record frees them all.
            KeyValuePair<string, JsonNode?>[] properties = [.. obj];
            obj.Clear();

            foreach (var prop in properties)
            {
                if (exclude?.Contains(prop.Key) == true || _explicitProperties.Contains(prop.Key))
                    continue;

                _payload[prop.Key] = prop.Value;

                // Almost always empty; the name is declared here so that nothing is allocated when it is.
                if (_unwritable.Count > 0)
                {
                    var written = prop.Key;
                    _unwritable.RemoveAll(u => u.Member.WriteNames.Contains(written, StringComparer.Ordinal));
                }

                if (excludeReadOnly)
                    _setFromProperties.Add(prop.Key);
                else
                    _setFromProperties.Remove(prop.Key);
            }
        }

        // Decided when the operation is known (see BuildPayload).
        foreach (var found in unwritable)
        {
            _unwritable.RemoveAll(u => ReferenceEquals(u.Member, found.Member));
            _unwritable.Add(found);
        }

        return this;
    }

    // Records a name written explicitly. A polymorphic lookup is one column under several names: setting one replaces
    // the others SetFrom copied, which Dataverse would otherwise receive as two values for the column, and none of them
    // is copied by a later SetFrom.
    private void MarkExplicit(string name)
    {
        _explicitProperties.Add(name);
        _setFromProperties.Remove(name);
        _unwritable.RemoveAll(u => u.Member.WriteNames.Contains(name, StringComparer.Ordinal));

        foreach (var member in EntityTypeMetadata.For(typeof(T)).Members)
        {
            if (member.Kind != EntityMemberKind.PolymorphicLookup || !member.WriteNames.Contains(name, StringComparer.Ordinal))
                continue;

            foreach (var other in member.WriteNames)
            {
                if (other != name && !_explicitProperties.Contains(other))
                {
                    _payload.Remove(other);
                    _setFromProperties.Remove(other);
                }
            }

            _explicitProperties.UnionWith(member.WriteNames);
        }
    }

    // The payload for the operations: a copy of the builder's, without the properties copied by SetFrom that are marked
    // [DataverseReadOnly] for any of them. Operations that can update a record pass both Create and Update (see
    // SetFrom(T)). A polymorphic lookup SetFrom could not write is an error unless it is read-only for one of them, and
    // so would not have been sent. The builder's own payload is left as it is, so a call that fails can be corrected and
    // made again, as another operation if need be.
    private JsonObject BuildPayload(params DataverseOperation[] operations)
    {
        foreach (var (member, error) in _unwritable)
        {
            if (!EntityPayload.IsReadOnlyForAny(typeof(T), member, operations))
                UnwritableReferences.Throw(error);
        }

        var payload = _payload.DeepClone().AsObject();
        foreach (var operation in operations)
        {
            if (_setFromProperties.Count == 0)
                break;

            var readOnly = PropertyFilter.GetReadOnlyProperties<T>(operation);
            foreach (var name in _setFromProperties)
            {
                if (readOnly.Contains(name))
                    payload.Remove(name);
            }
        }

        return payload;
    }

    /// <summary>
    /// Requests the full entity representation in the response.
    /// Mutually exclusive with <see cref="ReturnMinimal"/>; last call wins.
    /// </summary>
    public EntityWriteBuilder<T> ReturnRepresentation(bool returnIt = true)
    {
        _representationSelect.Clear();
        if (returnIt)
        {
            _request.Prefer.RemoveAll(p => p.StartsWith("return=", StringComparison.Ordinal));
            _request.Prefer.Add("return=representation");
        }
        else
        {
            _request.Prefer.Remove("return=representation");
        }
        return this;
    }

    /// <summary>
    /// Requests the entity representation in the response, limited to the selected properties ($select).
    /// Repeated calls add to the properties already selected, as <c>Select</c> does on a read; a property selected twice
    /// is sent once. <see cref="ReturnRepresentation(bool)"/> and <see cref="ReturnMinimal"/> clear the selection: between
    /// them and this method, the last call wins.
    /// </summary>
    /// <typeparam name="TProjection">The projection type (typically anonymous type)</typeparam>
    /// <param name="selector">Lambda expression selecting properties (e.g., x => new { x.Name, x.Revenue })</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// var updated = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .Set(a => a.Name, "Contoso")
    ///     .ReturnRepresentation(a => new { a.Name, a.ModifiedOn })
    ///     .UpdateAsync();
    /// </code>
    /// </example>
    public EntityWriteBuilder<T> ReturnRepresentation<TProjection>(Expression<Func<T, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        // Columns first: a selector that names something other than a column throws before anything changes.
        var columns = EntityRequest.ExtractPropertyNames(selector);

        // Not ReturnRepresentation(), which clears the selection: an earlier selector call is added to, not replaced.
        _request.Prefer.RemoveAll(p => p.StartsWith("return=", StringComparison.Ordinal));
        _request.Prefer.Add("return=representation");
        ODataQueryOptions.AddSelect(_representationSelect, columns);
        return this;
    }

    /// <summary>
    /// Requests a minimal response (HTTP 204 No Content) for write operations, reducing response payload.
    /// Mutually exclusive with <see cref="ReturnRepresentation(bool)"/>; last call wins.
    /// </summary>
    public EntityWriteBuilder<T> ReturnMinimal()
    {
        _representationSelect.Clear();
        _request.Prefer.RemoveAll(p => p.StartsWith("return=", StringComparison.Ordinal));
        _request.Prefer.Add("return=minimal");
        return this;
    }

    /// <summary>
    /// Adds a custom Prefer header value (e.g., "odata.continue-on-error"). An <c>odata.include-annotations</c> value
    /// is merged with the annotations the library requests.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="preferValue"/> is blank, or sets <c>return</c>: use
    /// <see cref="ReturnRepresentation(bool)"/> or <see cref="ReturnMinimal"/>, which keep it consistent with the
    /// representation's <c>$select</c>.</exception>
    public EntityWriteBuilder<T> WithPrefer(string preferValue)
    {
        PreferHeader.Validate(preferValue, "ReturnRepresentation() or ReturnMinimal()");
        _request.Prefer.Add(preferValue);
        return this;
    }

    /// <summary>
    /// Creates a new entity.
    /// </summary>
    /// <returns>
    /// The new record's <see cref="Models.DataverseCreateResult{T}.Id"/> (from the <c>OData-EntityId</c>
    /// response header) and, when <see cref="ReturnRepresentation(bool)"/> was requested, the created
    /// <see cref="Models.DataverseCreateResult{T}.Entity"/>. Dataverse omits the <c>OData-EntityId</c>
    /// header when a representation is returned, so read the key from the entity in that case.
    /// </returns>
    /// <exception cref="InvalidOperationException">Thrown when an ID or alternate key was specified.</exception>
    public async Task<Models.DataverseCreateResult<T>> CreateAsync(CancellationToken ct = default)
    {
        _request.ThrowIfAlreadyExecuted();
        var request = BuildCreateRequest();
        BatchReferenceBinds.ThrowIfSentDirectly(request.Payload, "ToCreateRequest");
        _request.MarkExecuted();

        using var response = await RequestSender.SendAsync(_request.Client, request, ct).ConfigureAwait(false);

        // Dataverse returns the new record's URL in OData-EntityId, and the record itself only when a
        // representation was requested.
        var entity = await response.ReadAsync<T>(ct).ConfigureAwait(false);
        return new Models.DataverseCreateResult<T>(response.EntityId, entity, response.EntityUrl);
    }

    /// <summary>
    /// Updates an existing entity (PATCH). The update never creates a record: it fails with a
    /// <see cref="Models.DataverseException"/> (404) when the record does not exist.
    /// </summary>
    /// <remarks>
    /// A Dataverse PATCH without an <c>If-Match</c> header is an upsert, so this method always sends
    /// <c>If-Match</c>: the ETag supplied via <see cref="WithETag"/> (optimistic concurrency, 412 on
    /// mismatch) or <c>*</c> otherwise. Use <see cref="UpsertAsync"/> to create-or-update.
    /// </remarks>
    /// <returns>The updated entity when <see cref="ReturnRepresentation(bool)"/> was requested, otherwise <see langword="null"/>.</returns>
    public async Task<T?> UpdateAsync(CancellationToken ct = default)
    {
        _request.ThrowIfAlreadyExecuted();
        _request.ThrowIfAddressedByReference("Build the request with ToUpdateRequest() and add it to that changeset.");
        var request = BuildUpdateRequest();
        BatchReferenceBinds.ThrowIfSentDirectly(request.Payload, "ToUpdateRequest");
        _request.MarkExecuted();

        using var response = await RequestSender.SendAsync(_request.Client, request, ct).ConfigureAwait(false);
        return await response.ReadEntityAsync<T>(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates the record if it does not exist, and updates it if it does (PATCH to its ID or alternate key).
    /// </summary>
    /// <param name="conflictResolution">What to do when the record exists: update it
    /// (<see cref="UpsertConflictResolution.Upsert"/>, no conditional header), or fail with 412 Precondition Failed
    /// (<see cref="UpsertConflictResolution.PreventUpdate"/>, <c>If-None-Match: *</c>).</param>
    /// <param name="ct">Optional cancellation token</param>
    /// <returns>
    /// The record's ID (from the <c>OData-EntityId</c> header), the entity when
    /// <see cref="ReturnRepresentation(bool)"/> was requested, and whether the upsert created the record.
    /// </returns>
    /// <exception cref="InvalidOperationException">No ID or alternate key was given, or <see cref="WithETag"/> was
    /// called: an upsert cannot be conditional on a version. Use <see cref="UpdateAsync"/>.</exception>
    /// <exception cref="Models.DataverseException">Dataverse rejected the write, e.g. 412 Precondition Failed for
    /// <see cref="UpsertConflictResolution.PreventUpdate"/> on an existing record.</exception>
    /// <remarks>
    /// To update a record only if it exists, use <see cref="UpdateAsync"/>; with <see cref="WithETag"/>, only if it has
    /// not changed since it was read.
    /// <code>
    /// // By alternate key; Dataverse identifies the record by its key, so ask for a representation to learn the ID.
    /// var result = await client.Entity&lt;Account&gt;()
    ///     .UsingAlternateKey(x => x.AccountNumber, "ACC-001")
    ///     .SetFrom(account)
    ///     .ReturnRepresentation(x => x.AccountId)
    ///     .UpsertAsync();
    ///
    /// // Create only: 412 if the record exists
    /// await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .SetFrom(account)
    ///     .UpsertAsync(UpsertConflictResolution.PreventUpdate);
    /// </code>
    /// </remarks>
    public async Task<Models.DataverseUpsertResult<T>> UpsertAsync(
        UpsertConflictResolution conflictResolution = UpsertConflictResolution.Upsert,
        CancellationToken ct = default)
    {
        _request.ThrowIfAlreadyExecuted();
        _request.ThrowIfAddressedByReference("Build the request with ToUpsertRequest() and add it to that changeset.");
        var request = BuildUpsertRequest(conflictResolution);
        BatchReferenceBinds.ThrowIfSentDirectly(request.Payload, "ToUpsertRequest");
        _request.MarkExecuted();

        using var response = await RequestSender.SendAsync(_request.Client, request, ct).ConfigureAwait(false);
        var entity = await response.ReadEntityAsync<T>(ct).ConfigureAwait(false);

        // With a representation Dataverse answers 201 for a create and 200 for an update; without one,
        // both are 204 and the outcome is unknown.
        bool? created = response.StatusCode switch
        {
            System.Net.HttpStatusCode.Created => true,
            System.Net.HttpStatusCode.OK => false,
            _ => null
        };

        return new Models.DataverseUpsertResult<T>(response.EntityId, entity, response.EntityUrl, created);
    }

    // ────────── Requests for batches ──────────

    /// <summary>
    /// Builds the request <see cref="CreateAsync"/> would send, without sending it, so it can be queued in a
    /// batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when an ID, alternate key or batch reference was specified.</exception>
    public DataverseRequest ToCreateRequest()
    {
        _request.ThrowIfAlreadyExecuted();
        var request = BuildCreateRequest();
        _request.MarkExecuted();
        return request;
    }

    /// <summary>
    /// Builds the request <see cref="UpdateAsync"/> would send, without sending it, so it can be queued in a
    /// batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <remarks>
    /// With <see cref="WithReference"/> the update addresses the record an earlier operation of the changeset creates.
    /// </remarks>
    public DataverseRequest ToUpdateRequest()
    {
        _request.ThrowIfAlreadyExecuted();
        var request = BuildUpdateRequest();
        _request.MarkExecuted();
        return request;
    }

    /// <summary>
    /// Builds the request <see cref="UpsertAsync"/> would send, without sending it, so it can be queued in a
    /// batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <param name="conflictResolution">What to do when the record exists (see <see cref="UpsertAsync"/>).</param>
    /// <exception cref="InvalidOperationException">No ID or alternate key was given, or <see cref="WithETag"/> was
    /// called.</exception>
    public DataverseRequest ToUpsertRequest(UpsertConflictResolution conflictResolution = UpsertConflictResolution.Upsert)
    {
        _request.ThrowIfAlreadyExecuted();
        var request = BuildUpsertRequest(conflictResolution);
        _request.MarkExecuted();
        return request;
    }

    private DataverseRequest BuildCreateRequest()
    {
        if (_request.EntityId.HasValue)
            throw new InvalidOperationException("ID should not be set for Create.");
        _request.ThrowIfAddressedByReference("A create addresses no record: use ToUpdateRequest() to write to the record the reference stands for.");
        if (_request.HasAlternateKey)
            throw new InvalidOperationException("Alternate key should not be set for Create. Use UpsertAsync to create a record by alternate key.");

        return CreateRequest(HttpMethod.Post, BuildUrl(), BuildPayload(DataverseOperation.Create), ifMatch: null, ifNoneMatch: null);
    }

    private DataverseRequest BuildUpdateRequest()
    {
        var url = BuildUrl(requireKey: true);

        // A PATCH without If-Match is an upsert, so an update always sends one: the ETag (WithETag rejects a blank
        // one), or * to require only that the record exists.
        return CreateRequest(HttpMethod.Patch, url, BuildPayload(DataverseOperation.Create, DataverseOperation.Update),
            ifMatch: _etag ?? "*", ifNoneMatch: null);
    }

    private DataverseRequest BuildUpsertRequest(UpsertConflictResolution conflictResolution)
    {
        if (conflictResolution is not (UpsertConflictResolution.Upsert or UpsertConflictResolution.PreventUpdate))
            throw new ArgumentOutOfRangeException(nameof(conflictResolution), conflictResolution, "Not an UpsertConflictResolution value.");

        // Sending the upsert without the ETag would overwrite a concurrent change the caller meant to detect.
        if (_etag != null)
        {
            throw new InvalidOperationException(
                "An upsert cannot be conditional on an ETag: it creates the record when the version does not match. " +
                "Use UpdateAsync (or ToUpdateRequest) to update the record only if it has not changed since it was read.");
        }

        var url = BuildUrl(requireKey: true);

        if (conflictResolution == UpsertConflictResolution.PreventUpdate)
        {
            // Create only: 412 when the record exists. Nothing is written over an existing record, so only the
            // properties read-only for Create are left out.
            return CreateRequest(HttpMethod.Patch, url, BuildPayload(DataverseOperation.Create), ifMatch: null, ifNoneMatch: "*");
        }

        // Create or update: no conditional header.
        return CreateRequest(HttpMethod.Patch, url, BuildPayload(DataverseOperation.Create, DataverseOperation.Update),
            ifMatch: null, ifNoneMatch: null);
    }

    private DataverseRequest CreateRequest(HttpMethod method, string url, JsonObject payload, string? ifMatch, string? ifNoneMatch)
    {
        var request = new DataverseRequest(method, url) { Payload = payload };

        var headers = _request.BuildHeaders(ifMatch: ifMatch, ifNoneMatch: ifNoneMatch);
        if (headers != null)
        {
            foreach (var header in headers)
                request.Headers[header.Key] = header.Value;
        }

        return request;
    }

    private string BuildUrl(bool requireKey = false) =>
        EntityRequest.AppendQueryOptions(_request.BuildPath(requireKey), _representationSelect);
}
