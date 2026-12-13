using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders.Expressions;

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

    // The related records WithRelated adds, by navigation property: the arrays are in _payload under the same name.
    private readonly Dictionary<string, JsonArray> _related = new(StringComparer.Ordinal);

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
        ThrowIfRelatedRecordsAreWrittenUnder(logicalName);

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
    /// (<see cref="DataverseReference"/>) is written with the navigation property of the table it points at. To bind a
    /// lookup that must name a record, and throw for <see cref="Guid.Empty"/> instead of clearing it, use
    /// <see cref="SetLookup{TProperty}(Expression{Func{T, TProperty}}, Guid)"/>.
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
    /// <exception cref="Models.EmptyRecordIdException"><paramref name="relatedEntityId"/> is <see cref="Guid.Empty"/>, which
    /// addresses no record; <see cref="Models.EmptyRecordIdException.Lookup"/> is <paramref name="lookupField"/>. Clear a lookup
    /// with <c>Set("{lookupField}@odata.bind", null)</c>.</exception>
    public EntityWriteBuilder<T> SetLookup(string lookupField, string relatedEntitySet, Guid relatedEntityId)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        RecordId.ThrowIfEmptyLookupTarget(relatedEntityId, nameof(relatedEntityId), lookupField, $"Set(\"{lookupField}@odata.bind\", null)");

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
    /// <exception cref="Models.EmptyRecordIdException"><paramref name="relatedEntityId"/> is <see cref="Guid.Empty"/>, which
    /// addresses no record (clear a lookup with <c>Set(x =&gt; x.Lookup, null)</c>); <see cref="Models.EmptyRecordIdException.Lookup"/>
    /// is the property's name.</exception>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, string relatedEntitySet, Guid relatedEntityId)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));

        var property = Expressions.MemberPathExtractor.GetProperty(lookup);

        // Before the polymorphic branch drops the lookup's earlier value: a call that throws changes nothing.
        RecordId.ThrowIfEmptyLookupTarget(relatedEntityId, nameof(relatedEntityId), property.Name, $"Set(x => x.{property.Name}, null)");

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
    /// Binds a <see cref="DataverseLookupAttribute"/> property to the record with this ID. The navigation property and
    /// the entity set come from the attribute.
    /// </summary>
    /// <typeparam name="TProperty">The type of the lookup property</typeparam>
    /// <param name="lookup">Expression pointing to the lookup property (e.g., x => x.PrimaryContact)</param>
    /// <param name="relatedEntityId">The ID of the record to bind; <see cref="Guid.Empty"/> throws <see cref="Models.EmptyRecordIdException"/>.</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// Unlike <c>Set(x => x.Lookup, id)</c>, which sets or clears (<see cref="Guid.Empty"/> and null clear the lookup),
    /// this method says the lookup must name a record: an empty ID is a bug upstream, such as a lookup that found
    /// nothing, and throws instead of clearing. Clear a lookup with <c>Set(x => x.Lookup, null)</c>. A <c>Guid?</c> does
    /// not compile here: pass its <c>.Value</c>, or use <c>Set</c>. The bind is written the same on create, update and upsert.
    /// </remarks>
    /// <example>
    /// <code>
    /// await client.Entity&lt;Account&gt;().Set(a =&gt; a.Name, "Contoso").SetLookup(a =&gt; a.PrimaryContact, contactId).CreateAsync();
    /// </code>
    /// </example>
    /// <exception cref="Models.EmptyRecordIdException"><paramref name="relatedEntityId"/> is <see cref="Guid.Empty"/>;
    /// <see cref="Models.EmptyRecordIdException.Lookup"/> is the property's name.</exception>
    /// <exception cref="ArgumentException">The property is a polymorphic lookup (<see cref="DataverseReference"/>), which
    /// does not say which table the ID is in: name it with <c>SetLookup(lookup, relatedEntitySet, id)</c> or use
    /// <c>Set</c> with a <see cref="DataverseReference"/>; or the property is not mapped with
    /// <see cref="DataverseLookupAttribute"/>.</exception>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, Guid relatedEntityId)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        var property = Expressions.MemberPathExtractor.GetProperty(lookup);

        // Before anything is resolved or removed: a call that throws changes nothing.
        RecordId.ThrowIfEmptyLookupTarget(relatedEntityId, nameof(relatedEntityId), property.Name, $"Set(x => x.{property.Name}, null)");

        var member = EntityTypeMetadata.For(typeof(T)).Find(property);
        var name = $"{typeof(T).Name}.{property.Name}";

        switch (member?.Kind)
        {
            // The string overload writes /{set}({id}), as Set does for an ID that is not empty, and marks it explicit.
            case EntityMemberKind.Lookup:
                return SetLookup(member.Lookup!.NavigationProperty, member.Lookup.TargetEntitySet!, relatedEntityId);

            case EntityMemberKind.PolymorphicLookup:
                throw new ArgumentException(
                    $"{name} can point at more than one table ({string.Join(", ", member.Targets.Select(t => t.EntitySet))}), " +
                    "so the ID does not say which one. Name its entity set: SetLookup(lookup, relatedEntitySet, id), " +
                    "or use Set(lookup, new DataverseReference(...)).",
                    nameof(lookup));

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

    /// <summary>
    /// Binds a lookup named at run time to the record an earlier operation of the same batch changeset creates, as
    /// <see cref="SetLookup{TProperty}(Expression{Func{T, TProperty}}, Models.BatchReference)"/> does for a mapped property:
    /// writes <c>"{lookupField}@odata.bind": "$n"</c>. No entity set is needed: the reference names the record.
    /// </summary>
    /// <param name="lookupField">The navigation property of the lookup, exactly as the table names it (e.g.,
    /// "new_EmployeeId"), without the <c>@odata.bind</c> suffix.</param>
    /// <param name="reference">The reference <see cref="BatchBuilder.Add(DataverseRequest, out Models.BatchReference)"/> or an
    /// <c>AddCreate</c> returned for the operation that creates the record.</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// The request exists only for a batch, with the same rules as the typed overload: build it with
    /// <see cref="ToCreateRequest"/>, <see cref="ToUpdateRequest"/> or <see cref="ToUpsertRequest"/> and add it to the
    /// changeset of the operation the reference came from; <see cref="BatchBuilder.Add(DataverseRequest)"/> throws when that
    /// operation is not in the current changeset, and <see cref="CreateAsync"/>, <see cref="UpdateAsync"/> and
    /// <see cref="UpsertAsync"/> throw <see cref="InvalidOperationException"/>. For a record type the caller owns, mapping the
    /// lookup with <see cref="DataverseLookupAttribute"/> and using the typed overload is the better route. The name is written as
    /// given, so a lookup that is also mapped must be named exactly as its mapped navigation property for an explicit call
    /// to replace the mapped value, and to win over <c>SetFrom</c>.
    /// </remarks>
    /// <example>
    /// <code>
    /// await client.Batch()
    ///     .Add(client.Entity&lt;Contact&gt;().Set(c =&gt; c.LastName, "Rivera").ToCreateRequest(), out var person)
    ///     .Add(client.Entity&lt;Determination&gt;().SetLookup("new_EmployeeId", person).ToCreateRequest())
    ///     .ExecuteAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="lookupField"/> is null, empty or whitespace, or contains '@'
    /// (pass the navigation property without the "@odata.bind" suffix); or <paramref name="reference"/> is not one a batch returned.</exception>
    public EntityWriteBuilder<T> SetLookup(string lookupField, Models.BatchReference reference)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(lookupField);
        if (lookupField.Contains('@', StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"'{lookupField}' is not a navigation property name: pass it without '@odata.bind' (the suffix is added).",
                nameof(lookupField));
        }

        BatchReferenceBinds.ThrowIfNotABatchReference(reference);

        // Set marks the name explicit, so SetFrom never overwrites it, whichever call comes first.
        return Set($"{lookupField}@odata.bind", reference.Token);
    }

    private EntityWriteBuilder<T> SetLookupToReference<TProperty>(Expression<Func<T, TProperty>> lookup, string? relatedEntitySet, Models.BatchReference reference)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        BatchReferenceBinds.ThrowIfNotABatchReference(reference);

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
    /// <exception cref="ArgumentException"><paramref name="alternateKeyValue"/> is null, an empty string or
    /// <see cref="Guid.Empty"/>, which names no record (whitespace is a value, and so are 0 and false); or it cannot be a
    /// key value. Clear a lookup with <c>Set("{lookupField}@odata.bind", null)</c>.</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKey(string lookupField, string relatedEntitySet,
        string alternateKeyName, object alternateKeyValue)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        if (string.IsNullOrWhiteSpace(alternateKeyName))
            throw new ArgumentNullException(nameof(alternateKeyName));
        AlternateKeyFormatter.ThrowIfNoKeyValue(alternateKeyName, alternateKeyValue, nameof(alternateKeyValue));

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
    /// <exception cref="ArgumentException"><paramref name="keyValue"/> is null, an empty string or <see cref="Guid.Empty"/>,
    /// which names no record (whitespace is a value, and so are 0 and false). Clear a lookup with
    /// <c>Set("{lookupField}@odata.bind", null)</c>.</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKey<TRelated, TKey>(string lookupField, string relatedEntitySet,
        Expression<Func<TRelated, TKey>> keyExpression, TKey keyValue)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        ArgumentNullException.ThrowIfNull(keyExpression);

        var keyName = EntityRequest.GetJsonPropertyName(keyExpression);
        AlternateKeyFormatter.ThrowIfNoKeyValue(keyName, keyValue, nameof(keyValue));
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
    /// <exception cref="ArgumentException"><paramref name="alternateKeys"/> is empty, or a value in it is null, an empty
    /// string or <see cref="Guid.Empty"/>, which names no record (whitespace is a value, and so are 0 and false).</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKeys(string lookupField, string relatedEntitySet,
        Dictionary<string, object> alternateKeys)
    {
        if (string.IsNullOrWhiteSpace(lookupField))
            throw new ArgumentNullException(nameof(lookupField));
        if (string.IsNullOrWhiteSpace(relatedEntitySet))
            throw new ArgumentNullException(nameof(relatedEntitySet));
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));
        ThrowIfAKeyHasNoValue(alternateKeys);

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
    /// <exception cref="ArgumentException">The property is not mapped with <see cref="DataverseLookupAttribute"/>, it
    /// is a polymorphic lookup and <typeparamref name="TRelated"/> is not one of its targets, or <paramref name="keyValue"/>
    /// is null, an empty string or <see cref="Guid.Empty"/>, which names no record (whitespace is a value, and so are 0
    /// and false). Clear a lookup with <c>Set(x =&gt; x.Lookup, null)</c>.</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKey<TProperty, TRelated, TKey>(Expression<Func<T, TProperty>> lookup,
        Expression<Func<TRelated, TKey>> keyExpression, TKey keyValue)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(keyExpression);

        // Before ResolveLookup, which drops a polymorphic lookup's earlier value: a call that throws changes nothing.
        var keyName = EntityRequest.GetJsonPropertyName(keyExpression);
        AlternateKeyFormatter.ThrowIfNoKeyValue(keyName, keyValue, nameof(keyValue));

        var (navigation, relatedEntitySet) = ResolveLookup(lookup, typeof(TRelated));
        return SetLookupByAlternateKey(navigation, relatedEntitySet, keyName, keyValue!);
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
    /// <paramref name="alternateKeys"/> is empty, or a value in it is null, an empty string or <see cref="Guid.Empty"/>,
    /// which names no record (whitespace is a value, and so are 0 and false).</exception>
    public EntityWriteBuilder<T> SetLookupByAlternateKeys<TProperty>(Expression<Func<T, TProperty>> lookup,
        Dictionary<string, object> alternateKeys)
    {
        ArgumentNullException.ThrowIfNull(lookup);

        // Before ResolveLookup, which drops a polymorphic lookup's earlier value: a call that throws changes nothing.
        if (alternateKeys is null or { Count: 0 })
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));
        ThrowIfAKeyHasNoValue(alternateKeys);

        var (navigation, relatedEntitySet) = ResolveLookup(lookup, related: null);
        return SetLookupByAlternateKeys(navigation, relatedEntitySet, alternateKeys);
    }

    private static void ThrowIfAKeyHasNoValue(Dictionary<string, object> alternateKeys)
    {
        foreach (var (key, value) in alternateKeys)
            AlternateKeyFormatter.ThrowIfNoKeyValue(key, value, nameof(alternateKeys));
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
    /// A property that is <see langword="null"/>, and a lookup that is null or <see cref="Guid.Empty"/>, is left out,
    /// so a partial model never clears a column it did not mean to; for a model that holds the whole record, see
    /// <see cref="SetFrom(T, NullValues, string[])"/>.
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
        return CopyFrom(entity, excludeReadOnly, exclude: null, NullValues.Omit);
    }

    /// <summary>
    /// Sets properties from an entity instance, excluding specific properties by name. Properties marked
    /// with [DataverseReadOnly] are also excluded (see <see cref="SetFrom(T)"/>).
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="exclude">Property names (logical names) to exclude</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    public EntityWriteBuilder<T> SetFrom(T entity, params string[] exclude)
        => SetFrom(entity, NullValues.Omit, exclude);

    /// <summary>
    /// Sets properties from an entity instance, with control over a property that is <see langword="null"/>:
    /// <see cref="NullValues.Omit"/> leaves it out, as <see cref="SetFrom(T)"/> does; <see cref="NullValues.Send"/> writes it as
    /// null. Properties marked with [DataverseReadOnly] are excluded as <see cref="SetFrom(T)"/> excludes them, and
    /// <paramref name="exclude"/> names properties (logical names) to leave out entirely, as <see cref="SetFrom(T, string[])"/>.
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="nulls">What to do with a null property</param>
    /// <param name="exclude">Property names (logical names) to exclude; none by default</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <remarks>
    /// With <see cref="NullValues.Send"/>, for a write whose model holds the whole record: a null column (a null reference,
    /// a null <see cref="Nullable{T}"/>, a null multi-select collection) is written as <c>"column": null</c>; a null or
    /// <see cref="Guid.Empty"/> <see cref="DataverseLookupAttribute"/> property, including a non-nullable <c>Guid</c> never
    /// filled in, is written as a null bind, as <c>Set(x => x.Lookup, null)</c> does; a polymorphic lookup
    /// (<see cref="DataverseReference"/>) that is null is cleared with one null bind on its first navigation property.
    /// Everything else is as <c>SetFrom</c> writes it: a non-nullable value type at a default Dataverse cannot store
    /// (<c>Guid.Empty</c> column, default date) is still left out, navigation properties and <c>[JsonIgnore]</c>,
    /// <c>[JsonExtensionData]</c>, computed, annotation and <c>_x_value</c> properties are never written, a property with
    /// its own <c>[JsonIgnore(Condition = WhenWritingNull)]</c> or <c>WhenWritingDefault</c> is left out as the model says,
    /// and values given with <c>Set</c>, <c>SetLookup</c> and the like win whether they come before or after.
    /// The nulls are sent by every operation. Dataverse accepts a null on a create and on an update, including one for a
    /// column that is only business required, and stores a null for a column with a default value (checked 2026-12-10),
    /// so a null that was not meant is not stopped by it. A model that maps a nullable primary key without
    /// [DataverseReadOnly] sends
    /// <c>"id": null</c>: keep the key a non-nullable <c>Guid</c>, or mark it read-only. A model that maps ten of a
    /// table's columns clears only those ten, and a model read with <c>Select</c> clears every column it did not select:
    /// use it only for a model that holds the whole record. A null for a column named in <c>UsingAlternateKey</c> is left
    /// out of the body (the key is in the URL), whichever call comes first: an upsert that sends it answers 404 and still
    /// creates the record (checked 2026-12-10). A batch takes the request:
    /// <c>batch.Add(builder.SetFrom(entity, NullValues.Send).ToUpsertRequest())</c>.
    /// </remarks>
    /// <example>
    /// <code>
    /// await client.Entity&lt;Contact&gt;()
    ///     .UsingAlternateKey(x =&gt; x.ExternalId, contact.ExternalId)
    ///     .SetFrom(contact, NullValues.Send)
    ///     .UpsertAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nulls"/> is not a <see cref="NullValues"/> value.</exception>
    public EntityWriteBuilder<T> SetFrom(T entity, NullValues nulls, params string[] exclude)
    {
        ArgumentNullException.ThrowIfNull(exclude);
        ValidateNullValues(nulls);

        // A lookup is written as a bind, so its logical or read name excludes its bind names too.
        var excluded = new HashSet<string>(exclude, StringComparer.OrdinalIgnoreCase);
        foreach (var member in EntityTypeMetadata.For(typeof(T)).Members)
        {
            if (excluded.Contains(member.LogicalName) || excluded.Contains(member.Name))
                excluded.UnionWith(member.WriteNames);
        }

        return CopyFrom(entity, excludeReadOnly: true, excluded, nulls);
    }

    /// <summary>
    /// Sets properties from an entity instance, excluding specific properties by expression. Properties
    /// marked with [DataverseReadOnly] are also excluded (see <see cref="SetFrom(T)"/>).
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="exclude">Expressions pointing to properties to exclude</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    public EntityWriteBuilder<T> SetFromExcept(T entity, params Expression<Func<T, object?>>[] exclude)
        => SetFromExcept(entity, NullValues.Omit, exclude);

    /// <summary>
    /// <see cref="SetFromExcept(T, Expression{Func{T, object}}[])"/> with control over null properties: see
    /// <see cref="SetFrom(T, NullValues, string[])"/>. The properties named by <paramref name="exclude"/> are left out
    /// entirely, with no null written for them.
    /// </summary>
    /// <param name="entity">The entity instance to copy properties from</param>
    /// <param name="nulls">What to do with a null property</param>
    /// <param name="exclude">Expressions pointing to properties to exclude</param>
    /// <returns>Current EntityWriteBuilder instance for chaining</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="nulls"/> is not a <see cref="NullValues"/> value.</exception>
    public EntityWriteBuilder<T> SetFromExcept(T entity, NullValues nulls, params Expression<Func<T, object?>>[] exclude)
    {
        ArgumentNullException.ThrowIfNull(entity);
        ArgumentNullException.ThrowIfNull(exclude);
        ValidateNullValues(nulls);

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

        return CopyFrom(entity, excludeReadOnly: true, excludedNames, nulls);
    }

    private static void ValidateNullValues(NullValues nulls)
    {
        if (!Enum.IsDefined(nulls))
            throw new ArgumentOutOfRangeException(nameof(nulls), nulls, "Not a NullValues value.");
    }

    private EntityWriteBuilder<T> CopyFrom(T entity, bool excludeReadOnly, HashSet<string>? exclude, NullValues nulls)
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

                // A polymorphic lookup is one column under several bind names: the later write replaces the earlier one.
                if (prop.Key.EndsWith("@odata.bind", StringComparison.Ordinal))
                    RemoveSiblingBinds(prop.Key);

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

        if (nulls == NullValues.Send)
            CopyNulls(entity, exclude);

        // Decided when the operation is known (see BuildPayload).
        foreach (var found in unwritable)
        {
            _unwritable.RemoveAll(u => ReferenceEquals(u.Member, found.Member));
            _unwritable.Add(found);
        }

        return this;
    }

    // Writes the properties of the entity that serialization left out because they are null, for NullValues.Send: a null
    // column as "column": null, a null or empty lookup as a null bind. What serialization does not write for another
    // reason (a navigation property, [JsonIgnore], a computed or annotation property, an unset default) is not a null, and
    // stays out. Names go through _setFromProperties, so read-only filtering removes a null as it removes a value.
    private void CopyNulls(T entity, HashSet<string>? exclude)
    {
        foreach (var member in EntityTypeMetadata.For(typeof(T)).Members)
        {
            // Navigation, [JsonIgnore], computed, annotation, _x_value and no public getter: never written.
            if (!member.IsWritable)
                continue;

            // Excluded, or set explicitly: an explicit value wins, whichever call came first.
            var names = member.WriteNames;
            if (names.Any(n => exclude?.Contains(n) == true || _explicitProperties.Contains(n)))
                continue;

            // The model's own condition for the property is honoured, as it is for a value.
            if (member.Property.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: not JsonIgnoreCondition.Never })
                continue;

            var value = member.Property.GetValue(entity);
            var cleared = member.Kind switch
            {
                EntityMemberKind.Lookup => value is null || (value is Guid id && id == Guid.Empty),
                EntityMemberKind.PolymorphicLookup => value is null || (value is DataverseReference reference && reference.Id == Guid.Empty),

                // A non-nullable value type is never null: its default stays omitted, as SetFrom leaves it out.
                _ => value is null
            };

            // A reference that is set but cannot be bound is not cleared: it is still deferred, and thrown unless it is
            // read-only for the operation.
            if (!cleared)
                continue;

            // The first navigation property of a polymorphic lookup, as Set(x => x.Lookup, null) uses.
            var name = member.WriteName;
            RemoveSiblingBinds(name);
            _payload[name] = null;
            _unwritable.RemoveAll(u => ReferenceEquals(u.Member, member));
            _setFromProperties.Add(name);
        }
    }

    // A polymorphic lookup is one column under several bind names: writing one drops the others. A copy made by SetFrom
    // keeps the ones set explicitly (the explicit value wins); an explicit write replaces them all.
    private void RemoveSiblingBinds(string written, bool explicitWrite = false)
    {
        foreach (var member in EntityTypeMetadata.For(typeof(T)).Members)
        {
            if (member.Kind != EntityMemberKind.PolymorphicLookup || !member.WriteNames.Contains(written, StringComparer.Ordinal))
                continue;

            foreach (var other in member.WriteNames)
            {
                if (other != written && (explicitWrite || !_explicitProperties.Contains(other)))
                {
                    _payload.Remove(other);
                    _setFromProperties.Remove(other);
                }
            }
        }
    }

    // Records a name written explicitly. A polymorphic lookup is one column under several names: setting one replaces
    // the others SetFrom copied, which Dataverse would otherwise receive as two values for the column, and none of them
    // is copied by a later SetFrom.
    private void MarkExplicit(string name)
    {
        _explicitProperties.Add(name);
        _setFromProperties.Remove(name);
        _unwritable.RemoveAll(u => u.Member.WriteNames.Contains(name, StringComparer.Ordinal));

        RemoveSiblingBinds(name, explicitWrite: true);

        foreach (var member in EntityTypeMetadata.For(typeof(T)).Members)
        {
            if (member.Kind == EntityMemberKind.PolymorphicLookup && member.WriteNames.Contains(name, StringComparer.Ordinal))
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

        // A null that SetFrom(entity, NullValues.Send) wrote for a column the request is addressed by is dropped: the key
        // is in the URL, and the model may not hold it (UsingAlternateKey takes the value from anywhere). An explicit null
        // is not in _setFromProperties and stays.
        if (_request.HasAlternateKey)
        {
            foreach (var name in _setFromProperties)
            {
                if (_request.IsAlternateKeyColumn(name) && payload.TryGetPropertyValue(name, out var written) && written is null)
                    payload.Remove(name);
            }
        }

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

    // ────────── Related records (deep insert) ──────────

    /// <summary>
    /// Creates related records together with this one, in one request (a deep insert), for a collection-valued navigation
    /// property of the model, such as <c>x =&gt; x.Documents</c>. The name of the relationship is the one the property is
    /// mapped to. Each related record is written by its own builder: what that builder would send for a create (typed
    /// columns, lookups by ID, alternate key or batch reference, <c>[DataverseReadOnly]</c> rules, explicit nulls).
    /// </summary>
    /// <typeparam name="TRelated">The related entity type.</typeparam>
    /// <param name="navigation">The collection-valued navigation property to create the records under.</param>
    /// <param name="related">The builders of the records to create. They are read when this method is called, and consumed.</param>
    /// <remarks>
    /// <para>
    /// For <see cref="CreateAsync"/> and <see cref="ToCreateRequest"/> only: Dataverse creates related records only with a
    /// create, so <see cref="UpdateAsync"/>, <see cref="UpsertAsync"/> and their requests throw when records were added.
    /// Records for one navigation property add up over calls, and a related record that has related records of its own
    /// creates them too. An empty collection adds nothing.
    /// </para>
    /// <para>
    /// A related record is created, so its builder must name no ID, alternate key or batch reference, and sets none of
    /// <see cref="WithETag"/>, <see cref="WithPrefer"/>, <see cref="ReturnRepresentation(bool)"/> and
    /// <see cref="ReturnMinimal"/>, which apply to a request the related record does not have.
    /// </para>
    /// </remarks>
    /// <example>
    /// <code>
    /// EntityWriteBuilder&lt;Document&gt; DocumentWrite(DocumentInfo d) =&gt;
    ///     client.Entity&lt;Document&gt;().Set(x =&gt; x.Name, d.Name);
    ///
    /// batch.Add(client.Entity&lt;Case&gt;()
    ///     .Set(x =&gt; x.Title, title)
    ///     .SetLookupByAlternateKey(x =&gt; x.Customer, (Account a) =&gt; a.ExternalId, employerId)
    ///     .WithRelated(x =&gt; x.Documents, documents.Select(DocumentWrite))
    ///     .ToCreateRequest(), out var created);
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>; a
    /// related record is addressed by an ID, alternate key or batch reference, sets an option for its own request, is
    /// <see langword="null"/>, or is given twice; or the record already writes the navigation property, as a column or
    /// with a lookup.</exception>
    /// <exception cref="InvalidOperationException">This builder or a related record's was already executed.</exception>
    public EntityWriteBuilder<T> WithRelated<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation, IEnumerable<EntityWriteBuilder<TRelated>> related)
        => WithRelated(NavigationPropertyReader.Read<T>(navigation).Name, related);

    /// <summary>
    /// Creates related records together with this one, for a navigation property named by a string, for a model that does
    /// not map the collection. See <see cref="WithRelated{TRelated}(Expression{Func{T, IEnumerable{TRelated}?}}, IEnumerable{EntityWriteBuilder{TRelated}})"/>.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type.</typeparam>
    /// <param name="navigationProperty">The name of the collection-valued navigation property, with its case.</param>
    /// <param name="related">The builders of the records to create.</param>
    /// <exception cref="ArgumentException"><paramref name="navigationProperty"/> is blank or not a name; otherwise as for the
    /// overload that takes the property of the model.</exception>
    /// <exception cref="InvalidOperationException">This builder or a related record's was already executed.</exception>
    public EntityWriteBuilder<T> WithRelated<TRelated>(string navigationProperty, IEnumerable<EntityWriteBuilder<TRelated>> related)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(navigationProperty);
        ArgumentNullException.ThrowIfNull(related);
        if (navigationProperty.Contains('@', StringComparison.Ordinal))
            throw new ArgumentException(
                $"'{navigationProperty}' is not a navigation property name: pass the name alone, such as 'case_documents'. " +
                "A lookup is bound with SetLookup.", nameof(navigationProperty));

        _request.ThrowIfAlreadyExecuted();
        var children = related.ToList();
        if (children.Count == 0)
            return this;

        // Everything is checked before anything is taken, so a call that throws leaves this builder and the related
        // records' builders as they were, and can be corrected and made again.
        if (_payload.ContainsKey(navigationProperty + "@odata.bind"))
            throw new ArgumentException(
                $"The navigation property '{navigationProperty}' is given related records to create, but the record already links " +
                "it to an existing one with a lookup. Dataverse rejects both together.", nameof(navigationProperty));
        if (!_related.ContainsKey(navigationProperty) && _payload.ContainsKey(navigationProperty))
            throw new ArgumentException(
                $"The navigation property '{navigationProperty}' is given related records to create, but the record already writes " +
                "a value under that name with Set(). Give the records with WithRelated() alone.", nameof(navigationProperty));

        var payloads = new List<JsonObject>(children.Count);
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (var i = 0; i < children.Count; i++)
        {
            var child = children[i] ?? throw new ArgumentException(
                $"The related record at position {i} is null.", nameof(related));
            if (ReferenceEquals(child, this))
                throw new ArgumentException("A record cannot be created as related to itself.", nameof(related));
            if (!seen.Add(child))
                throw new ArgumentException(
                    $"The same builder is given twice (it is at position {i} and before): it would create the record twice.", nameof(related));

            child.ThrowIfNotACreatedRelatedRecord();
            payloads.Add(child.BuildPayload(DataverseOperation.Create));
        }

        if (!_related.TryGetValue(navigationProperty, out var array))
        {
            array = [];
            _related[navigationProperty] = array;
            _payload[navigationProperty] = array;
        }

        foreach (var payload in payloads)
            array.Add(payload);

        foreach (var child in children)
            child._request.MarkExecuted();

        return this;
    }

    // A related record created by a deep insert is a create of a new record: its builder names no record, and holds no
    // option that belongs to a request of its own, which the record does not have.
    private void ThrowIfNotACreatedRelatedRecord()
    {
        _request.ThrowIfAlreadyExecuted();
        if (_request.EntityId.HasValue || _request.HasAlternateKey || _request.Reference is not null)
            throw new ArgumentException(
                "A related record is created together with the record it belongs to, so its builder cannot be addressed by an ID, " +
                "alternate key or batch reference. Leave the key out, or write that record on its own.");

        if (_etag is not null || _request.Prefer.Count > 0 || _representationSelect.Count > 0)
            throw new ArgumentException(
                "A related record's builder sets WithETag, WithPrefer, ReturnRepresentation or ReturnMinimal, which apply to a request " +
                "the related record does not have: it is created inside its parent's. Set them on the record it is created with.");
    }

    // Set() on a navigation property that has related records, or on the bind of one, would replace what WithRelated added
    // or send both, which Dataverse rejects.
    private void ThrowIfRelatedRecordsAreWrittenUnder(string name)
    {
        if (_related.Count == 0)
            return;

        var navigation = name.EndsWith("@odata.bind", StringComparison.Ordinal) ? name[..^"@odata.bind".Length] : name;
        if (_related.ContainsKey(navigation))
            throw new InvalidOperationException(
                $"'{name}' is written, but WithRelated() already gives the navigation property '{navigation}' related records to create. " +
                "Dataverse rejects a navigation property that both links an existing record and creates new ones.");
    }

    // Related records are created only with a create: that is what the Web API documents, and what the issue asked for.
    private void ThrowIfRelatedRecordsAreAdded(string operation)
    {
        if (_related.Count > 0)
            throw new InvalidOperationException(
                $"WithRelated() adds records to create with this one, and Dataverse creates related records only with a create, " +
                $"so {operation} cannot send them. Use CreateAsync() or ToCreateRequest(), or leave the related records out.");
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
        ThrowIfRelatedRecordsAreAdded("an update");
        var url = BuildUrl(requireKey: true);

        // A PATCH without If-Match is an upsert, so an update always sends one: the ETag (WithETag rejects a blank
        // one), or * to require only that the record exists.
        return CreateRequest(HttpMethod.Patch, url, BuildPayload(DataverseOperation.Create, DataverseOperation.Update),
            ifMatch: _etag ?? "*", ifNoneMatch: null);
    }

    private DataverseRequest BuildUpsertRequest(UpsertConflictResolution conflictResolution)
    {
        ThrowIfRelatedRecordsAreAdded("an upsert");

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
