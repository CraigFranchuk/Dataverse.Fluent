using System.Linq.Expressions;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Entry point for single-entity operations in Dataverse, returned by <see cref="IDataverseClient.Entity{T}"/>.
/// Targets the record (<see cref="WithId"/>, <see cref="UsingAlternateKey(string, object)"/>) and deletes it;
/// the first read or write method moves the chain to a typed stage:
/// <list type="bullet">
/// <item>Read methods (<c>Select</c>, <c>SelectAll</c>, <c>Expand</c>, <c>IncludeFormattedValues</c>) return an
/// <see cref="EntityReadBuilder{T}"/>, which ends in <c>RetrieveAsync</c> or <c>RetrieveWithMetadataAsync</c>.</item>
/// <item>Write methods (<c>Set</c>, <c>SetLookup*</c>, <c>SetFrom*</c>, <c>WithETag</c>, <c>ReturnRepresentation</c>,
/// <c>ReturnMinimal</c>) return an <see cref="EntityWriteBuilder{T}"/>, which ends in <c>CreateAsync</c>,
/// <c>UpdateAsync</c> or <c>UpsertAsync</c>.</item>
/// </list>
/// Each stage only exposes the options that apply to it, so chains such as <c>Select(...).CreateAsync()</c> do not compile.
/// </summary>
/// <typeparam name="T">The POCO type for the entity. Use [JsonPropertyName("logicalname")] attributes for mapping.</typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="RetrieveAsync"/>, <see cref="DeleteAsync(CancellationToken)"/>,
/// <see cref="EntityWriteBuilder{T}.CreateAsync"/>) mark the operation as consumed; subsequent calls on any stage
/// throw <see cref="InvalidOperationException"/>. Repeated read (or write) calls on the same
/// <see cref="EntityBuilder{T}"/> configure the same read (or write) stage.
/// </remarks>
public sealed class EntityBuilder<T>
{
    private readonly EntityRequest _request;
    private EntityReadBuilder<T>? _read;
    private EntityWriteBuilder<T>? _write;

    internal EntityBuilder(IDataverseTransport client, Guid? id = null, string? entitySet = null)
    {
        _request = new EntityRequest(client, typeof(T), entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>(),
            id is { } given ? RecordId.ThrowIfEmpty(given, nameof(id)) : null);
    }

    private EntityReadBuilder<T> Read => _read ??= new EntityReadBuilder<T>(_request);

    private EntityWriteBuilder<T> Write => _write ??= new EntityWriteBuilder<T>(_request);

    // ────────── Target ──────────

    /// <summary>
    /// Specifies the entity ID (for Retrieve/Update/Upsert/Delete).
    /// </summary>
    public EntityBuilder<T> WithId(Guid id)
    {
        _request.EntityId = RecordId.ThrowIfEmpty(id, nameof(id));
        return this;
    }

    /// <summary>
    /// Addresses the record an earlier operation of the same batch changeset creates, in place of an ID or alternate
    /// key: the request's URL is the reference (<c>$1</c>), which Dataverse resolves to the new record. For an update
    /// or delete that must follow a create atomically, such as moving a new record to its final state.
    /// </summary>
    /// <param name="reference">The reference <see cref="BatchBuilder.Add(DataverseRequest, out Models.BatchReference)"/>
    /// or an <c>AddCreate</c> returned for the operation that creates the record.</param>
    /// <remarks>
    /// The request exists only for a batch: build it with <c>ToUpdateRequest()</c>, <c>ToUpsertRequest()</c> or
    /// <c>ToDeleteRequest()</c> and add it to the changeset of the operation the reference came from.
    /// <see cref="BatchBuilder.Add(DataverseRequest)"/> throws when that operation is not in the current changeset,
    /// and a terminal that sends the request on its own, or reads the record, throws
    /// <see cref="InvalidOperationException"/>. The record may be created by a POST or by an upsert (checked 2026-12-10).
    /// </remarks>
    /// <example>
    /// <code>
    /// await client.Batch()
    ///     .Add(client.Entity&lt;Task&gt;().Set(t =&gt; t.Subject, "Handoff").ToCreateRequest(), out var task)
    ///     .Add(client.Entity&lt;Task&gt;().WithReference(task).Set(t =&gt; t.StateCode, 1).ToUpdateRequest())
    ///     .ExecuteAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="reference"/> is not one a batch returned.</exception>
    public EntityBuilder<T> WithReference(Models.BatchReference reference)
    {
        _request.SetReference(reference);
        return this;
    }

    /// <summary>
    /// Uses an alternate key for Retrieve/Update/Upsert/Delete operations. Call once per key attribute for a composite key.
    /// </summary>
    public EntityBuilder<T> UsingAlternateKey(string keyName, object keyValue)
    {
        _request.AddAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Uses an alternate key for Retrieve/Update/Upsert/Delete operations using a strongly-typed expression.
    /// </summary>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., x => x.AccountNumber)</param>
    /// <param name="keyValue">The alternate key value</param>
    /// <returns>Current EntityBuilder instance for chaining</returns>
    public EntityBuilder<T> UsingAlternateKey<TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty keyValue)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        _request.AddAlternateKey(EntityRequest.GetJsonPropertyName(propertyExpression), keyValue!);
        return this;
    }

    /// <summary>
    /// Adds a custom Prefer header value (e.g., "odata.continue-on-error"). An <c>odata.include-annotations</c> value
    /// is merged with the annotations the library requests.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="preferValue"/> is blank, or sets <c>return</c>: use
    /// <c>ReturnRepresentation()</c> or <c>ReturnMinimal()</c>.</exception>
    public EntityBuilder<T> WithPrefer(string preferValue)
    {
        PreferHeader.Validate(preferValue, "ReturnRepresentation() or ReturnMinimal()");
        _request.Prefer.Add(preferValue);
        return this;
    }

    // ────────── Related records ──────────

    /// <summary>
    /// Queries a collection-valued navigation property of the record, such as <c>x =&gt; x.Contacts</c>:
    /// <c>GET accounts(id)/contact_customer_accounts</c>. The name of the relationship is the one the property is mapped to.
    /// The record is addressed by <see cref="WithId"/> or <see cref="UsingAlternateKey(string, object)"/>, formatted as for
    /// <see cref="RetrieveAsync"/>.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type: the rows of the collection.</typeparam>
    /// <param name="navigation">The collection-valued navigation property to read.</param>
    /// <returns>
    /// An ordinary <see cref="QueryBuilder{T}"/> over the records related to this one: <c>Select</c>, <c>Where</c>,
    /// <c>OrderBy</c>, <c>Top</c>, paging, <c>CountAsync</c> and <c>ToRequest</c> for a batch. This builder is consumed.
    /// </returns>
    /// <example>
    /// <code>
    /// var grants = await client.Entity&lt;Account&gt;()
    ///     .UsingAlternateKey(a =&gt; a.ExternalId, employerId)
    ///     .Related(a =&gt; a.Grants)
    ///     .Select(g =&gt; new { g.GrantId, g.Title })
    ///     .GetAllAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>.</exception>
    /// <exception cref="InvalidOperationException">Neither an ID nor an alternate key was specified, the record is
    /// addressed by a batch reference, an option of a read or write was set on this builder, or it was already executed.</exception>
    public QueryBuilder<TRelated> Related<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation)
        => Related<TRelated>(NavigationPropertyReader.Read<T>(navigation).Name);

    /// <summary>
    /// Queries a collection-valued navigation property of the record by its name, for a model that does not map the
    /// collection. See <see cref="Related{TRelated}(Expression{Func{T, IEnumerable{TRelated}?}})"/>.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type: the rows of the collection.</typeparam>
    /// <param name="navigationProperty">The name of the navigation property (<c>contact_customer_accounts</c>), with its
    /// case. A single-valued navigation property is read with <c>Select</c> and <c>Expand</c>, not as a collection.</param>
    /// <example>
    /// <code>
    /// var count = await client.Entity&lt;Grant&gt;(grantId)
    ///     .Related&lt;Document&gt;("grant_documents")
    ///     .CountAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException"><paramref name="navigationProperty"/> is blank, or holds a character that does
    /// not belong in a name (a path, a key or a query).</exception>
    /// <exception cref="InvalidOperationException">Neither an ID nor an alternate key was specified, the record is
    /// addressed by a batch reference, an option of a read or write was set on this builder, or it was already executed.</exception>
    public QueryBuilder<TRelated> Related<TRelated>(string navigationProperty)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(navigationProperty);
        if (navigationProperty.Any(c => char.IsWhiteSpace(c) || "/?#&()'\"".Contains(c, StringComparison.Ordinal)))
            throw new ArgumentException(
                $"'{navigationProperty}' is not a navigation property name: pass the name alone, such as 'contact_customer_accounts'. " +
                "The record and its key are set with WithId() and UsingAlternateKey().", nameof(navigationProperty));

        // Checked first, so a call that fails sends nothing and leaves the builder usable (see SingleUseGuard).
        _request.ThrowIfAlreadyExecuted();
        _request.ThrowIfAddressedByReference(
            "A query of the records related to a record is not part of a changeset: query them after the batch, by the ID in the create's result.");
        if (_read is not null || _write is not null || _request.Prefer.Count > 0)
            throw new InvalidOperationException(
                "Related() reads the records related to the record by its ID or alternate key, and the options already set on this " +
                "builder (Select, Expand, Set, WithPrefer and the like) do not apply to them. Call Related() on the builder before any of them, " +
                "and set the options on the query it returns.");

        var path = _request.BuildPath(requireKey: true) + "/" + navigationProperty;
        _request.MarkExecuted();
        return new QueryBuilder<TRelated>(_request.Client, path);
    }

    // ────────── Read stage ──────────

    /// <inheritdoc cref="EntityReadBuilder{T}.Select(string[])"/>
    public EntityReadBuilder<T> Select(params string[] properties) => Read.Select(properties);

    /// <inheritdoc cref="EntityReadBuilder{T}.Select{TProjection}(Expression{Func{T, TProjection}})"/>
    public EntityReadBuilder<T> Select<TProjection>(Expression<Func<T, TProjection>> selector) => Read.Select(selector);

    /// <inheritdoc cref="EntityReadBuilder{T}.SelectAll"/>
    public EntityReadBuilder<T> SelectAll() => Read.SelectAll();

    /// <inheritdoc cref="EntityReadBuilder{T}.Expand(string)"/>
    public EntityReadBuilder<T> Expand(string expand) => Read.Expand(expand);

    /// <inheritdoc cref="EntityReadBuilder{T}.Expand{TRelated}(string, Action{CollectionExpandBuilder{TRelated}}?)"/>
    public EntityReadBuilder<T> Expand<TRelated>(string navigationProperty, Action<CollectionExpandBuilder<TRelated>>? configure = null)
        => Read.Expand(navigationProperty, configure);

    /// <inheritdoc cref="EntityReadBuilder{T}.IncludeFormattedValues(bool)"/>
    public EntityReadBuilder<T> IncludeFormattedValues(bool include = true) => Read.IncludeFormattedValues(include);

    /// <summary>
    /// Adds an $expand clause for a single-valued navigation property of the model, such as
    /// <c>x =&gt; x.PrimaryContact</c>. The name of the relationship is the one the property is mapped to. Dataverse takes
    /// only $select, $filter and a nested $expand on it.
    /// </summary>
    public EntityReadBuilder<T> Expand<TRelated>(Expression<Func<T, TRelated?>> navigation, Action<ExpandBuilder<TRelated>>? configure = null)
        => Read.Expand(navigation, configure);

    /// <summary>
    /// Adds an $expand clause for a collection-valued navigation property of the model, such as
    /// <c>x =&gt; x.Contacts</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    // When a configure lambda compiles for both overloads, this one is meant: see NavigationPropertyReader.ReadSingle.
    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public EntityReadBuilder<T> Expand<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation, Action<CollectionExpandBuilder<TRelated>>? configure = null)
        => Read.Expand(navigation, configure);

    /// <inheritdoc cref="EntityReadBuilder{T}.RetrieveAsync(CancellationToken)"/>
    public Task<T?> RetrieveAsync(CancellationToken ct = default) => Read.RetrieveAsync(ct);

    /// <inheritdoc cref="EntityReadBuilder{T}.RetrieveWithMetadataAsync(CancellationToken)"/>
    public Task<Models.DataverseEntityResult<T>> RetrieveWithMetadataAsync(CancellationToken ct = default)
        => Read.RetrieveWithMetadataAsync(ct);

    /// <inheritdoc cref="EntityReadBuilder{T}.RetrieveOrDefaultAsync(CancellationToken)"/>
    public Task<T?> RetrieveOrDefaultAsync(CancellationToken ct = default) => Read.RetrieveOrDefaultAsync(ct);

    /// <inheritdoc cref="EntityReadBuilder{T}.RetrieveWithMetadataOrDefaultAsync(CancellationToken)"/>
    public Task<Models.DataverseEntityResult<T>?> RetrieveWithMetadataOrDefaultAsync(CancellationToken ct = default)
        => Read.RetrieveWithMetadataOrDefaultAsync(ct);

    /// <inheritdoc cref="EntityReadBuilder{T}.ToRetrieveRequest"/>
    public DataverseRequest ToRetrieveRequest() => Read.ToRetrieveRequest();

    // ────────── Write stage ──────────

    /// <inheritdoc cref="EntityWriteBuilder{T}.WithETag(string)"/>
    public EntityWriteBuilder<T> WithETag(string etag) => Write.WithETag(etag);

    /// <inheritdoc cref="EntityWriteBuilder{T}.Set(string, object?)"/>
    public EntityWriteBuilder<T> Set(string logicalName, object? value) => Write.Set(logicalName, value);

    /// <inheritdoc cref="EntityWriteBuilder{T}.Set{TProperty}(Expression{Func{T, TProperty}}, TProperty)"/>
    public EntityWriteBuilder<T> Set<TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty? value)
        => Write.Set(propertyExpression, value);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookup(string, string, Guid)"/>
    public EntityWriteBuilder<T> SetLookup(string lookupField, string relatedEntitySet, Guid relatedEntityId)
        => Write.SetLookup(lookupField, relatedEntitySet, relatedEntityId);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookup{TProperty}(Expression{Func{T, TProperty}}, string, Guid)"/>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, string relatedEntitySet, Guid relatedEntityId)
        => Write.SetLookup(lookup, relatedEntitySet, relatedEntityId);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookup{TProperty}(Expression{Func{T, TProperty}}, Guid)"/>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, Guid relatedEntityId)
        => Write.SetLookup(lookup, relatedEntityId);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookup{TProperty}(Expression{Func{T, TProperty}}, Models.BatchReference)"/>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, Models.BatchReference reference)
        => Write.SetLookup(lookup, reference);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookup{TProperty}(Expression{Func{T, TProperty}}, string, Models.BatchReference)"/>
    public EntityWriteBuilder<T> SetLookup<TProperty>(Expression<Func<T, TProperty>> lookup, string relatedEntitySet, Models.BatchReference reference)
        => Write.SetLookup(lookup, relatedEntitySet, reference);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookup(string, Models.BatchReference)"/>
    public EntityWriteBuilder<T> SetLookup(string lookupField, Models.BatchReference reference)
        => Write.SetLookup(lookupField, reference);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookupByAlternateKey(string, string, string, object)"/>
    public EntityWriteBuilder<T> SetLookupByAlternateKey(string lookupField, string relatedEntitySet,
        string alternateKeyName, object alternateKeyValue)
        => Write.SetLookupByAlternateKey(lookupField, relatedEntitySet, alternateKeyName, alternateKeyValue);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookupByAlternateKey{TRelated, TKey}(string, string, Expression{Func{TRelated, TKey}}, TKey)"/>
    public EntityWriteBuilder<T> SetLookupByAlternateKey<TRelated, TKey>(string lookupField, string relatedEntitySet,
        Expression<Func<TRelated, TKey>> keyExpression, TKey keyValue)
        => Write.SetLookupByAlternateKey(lookupField, relatedEntitySet, keyExpression, keyValue);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookupByAlternateKeys(string, string, Dictionary{string, object})"/>
    public EntityWriteBuilder<T> SetLookupByAlternateKeys(string lookupField, string relatedEntitySet,
        Dictionary<string, object> alternateKeys)
        => Write.SetLookupByAlternateKeys(lookupField, relatedEntitySet, alternateKeys);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookupByAlternateKey{TProperty, TRelated, TKey}(Expression{Func{T, TProperty}}, Expression{Func{TRelated, TKey}}, TKey)"/>
    public EntityWriteBuilder<T> SetLookupByAlternateKey<TProperty, TRelated, TKey>(Expression<Func<T, TProperty>> lookup,
        Expression<Func<TRelated, TKey>> keyExpression, TKey keyValue)
        => Write.SetLookupByAlternateKey(lookup, keyExpression, keyValue);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetLookupByAlternateKeys{TProperty}(Expression{Func{T, TProperty}}, Dictionary{string, object})"/>
    public EntityWriteBuilder<T> SetLookupByAlternateKeys<TProperty>(Expression<Func<T, TProperty>> lookup,
        Dictionary<string, object> alternateKeys)
        => Write.SetLookupByAlternateKeys(lookup, alternateKeys);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetFrom(T)"/>
    public EntityWriteBuilder<T> SetFrom(T entity) => Write.SetFrom(entity);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetFrom(T, bool)"/>
    public EntityWriteBuilder<T> SetFrom(T entity, bool excludeReadOnly) => Write.SetFrom(entity, excludeReadOnly);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetFrom(T, string[])"/>
    public EntityWriteBuilder<T> SetFrom(T entity, params string[] exclude) => Write.SetFrom(entity, exclude);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetFrom(T, NullValues, string[])"/>
    public EntityWriteBuilder<T> SetFrom(T entity, NullValues nulls, params string[] exclude) => Write.SetFrom(entity, nulls, exclude);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetFromExcept(T, Expression{Func{T, object}}[])"/>
    public EntityWriteBuilder<T> SetFromExcept(T entity, params Expression<Func<T, object?>>[] exclude)
        => Write.SetFromExcept(entity, exclude);

    /// <inheritdoc cref="EntityWriteBuilder{T}.SetFromExcept(T, NullValues, Expression{Func{T, object}}[])"/>
    public EntityWriteBuilder<T> SetFromExcept(T entity, NullValues nulls, params Expression<Func<T, object?>>[] exclude)
        => Write.SetFromExcept(entity, nulls, exclude);

    /// <inheritdoc cref="EntityWriteBuilder{T}.WithRelated{TRelated}(Expression{Func{T, IEnumerable{TRelated}?}}, IEnumerable{EntityWriteBuilder{TRelated}})"/>
    public EntityWriteBuilder<T> WithRelated<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation, IEnumerable<EntityWriteBuilder<TRelated>> related)
        => Write.WithRelated(navigation, related);

    /// <inheritdoc cref="EntityWriteBuilder{T}.WithRelated{TRelated}(string, IEnumerable{EntityWriteBuilder{TRelated}})"/>
    public EntityWriteBuilder<T> WithRelated<TRelated>(string navigationProperty, IEnumerable<EntityWriteBuilder<TRelated>> related)
        => Write.WithRelated(navigationProperty, related);

    /// <inheritdoc cref="EntityWriteBuilder{T}.ReturnRepresentation(bool)"/>
    public EntityWriteBuilder<T> ReturnRepresentation(bool returnIt = true) => Write.ReturnRepresentation(returnIt);

    /// <inheritdoc cref="EntityWriteBuilder{T}.ReturnRepresentation{TProjection}(Expression{Func{T, TProjection}})"/>
    public EntityWriteBuilder<T> ReturnRepresentation<TProjection>(Expression<Func<T, TProjection>> selector)
        => Write.ReturnRepresentation(selector);

    /// <inheritdoc cref="EntityWriteBuilder{T}.ReturnMinimal"/>
    public EntityWriteBuilder<T> ReturnMinimal() => Write.ReturnMinimal();

    // ────────── Delete ──────────

    /// <summary>
    /// Deletes the entity identified by <see cref="WithId"/> or <see cref="UsingAlternateKey(string, object)"/>,
    /// whatever its version.
    /// </summary>
    /// <remarks>
    /// A record that is already gone is a success: when Dataverse answers 404 "does not exist", the call completes
    /// without an exception. A delete is also sent again after a transient failure (a 5xx, a timeout), as a read is.
    /// A 404 for any other reason, such as an entity set that does not exist, throws
    /// <see cref="Models.DataverseException"/>.
    /// </remarks>
    public Task DeleteAsync(CancellationToken ct = default) => SendDeleteAsync(null, ct);

    /// <summary>
    /// Deletes the entity identified by <see cref="WithId"/> or <see cref="UsingAlternateKey(string, object)"/> only if
    /// it has not changed since <paramref name="etag"/> was read: the ETag is sent as <c>If-Match</c>, and Dataverse
    /// answers 412 Precondition Failed, deleting nothing, when the record has changed.
    /// </summary>
    /// <remarks>A record that is already gone is a success, as for <see cref="DeleteAsync(CancellationToken)"/>.</remarks>
    /// <param name="etag">The ETag from a previous retrieve: <c>RetrieveWithMetadataAsync().ETag</c>, or a property
    /// mapped to <c>@odata.etag</c>.</param>
    /// <param name="ct">Cancellation token</param>
    /// <exception cref="ArgumentException"><paramref name="etag"/> is null, empty or whitespace. A delete without the
    /// condition would remove a record changed since it was read.</exception>
    public Task DeleteAsync(string etag, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        return SendDeleteAsync(etag, ct);
    }

    /// <summary>
    /// Builds the request <see cref="DeleteAsync(CancellationToken)"/> would send, without sending it, so it can be
    /// queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    public DataverseRequest ToDeleteRequest() => BuildDeleteRequestOnce(null);

    /// <summary>
    /// Builds the request <see cref="DeleteAsync(string, CancellationToken)"/> would send, without sending it, so it
    /// can be queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <param name="etag">The ETag the record must still have.</param>
    /// <exception cref="ArgumentException"><paramref name="etag"/> is null, empty or whitespace.</exception>
    public DataverseRequest ToDeleteRequest(string etag)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(etag);
        return BuildDeleteRequestOnce(etag);
    }

    private async Task SendDeleteAsync(string? etag, CancellationToken ct)
    {
        _request.ThrowIfAlreadyExecuted();
        _request.ThrowIfAddressedByReference("Build the request with ToDeleteRequest() and add it to that changeset.");
        var request = BuildDeleteRequestOnce(etag);
        await RequestSender.DeleteRecordAsync(_request.Client, request, ct).ConfigureAwait(false);
    }

    private DataverseRequest BuildDeleteRequestOnce(string? etag)
    {
        _request.ThrowIfAlreadyExecuted();

        // The Prefer values given with WithPrefer, and If-Match when the delete is conditional on an ETag.
        var request = new DataverseRequest(HttpMethod.Delete, _request.BuildPath(requireKey: true));
        if (_request.BuildHeaders(ifMatch: etag) is { } headers)
        {
            foreach (var header in headers)
                request.Headers[header.Key] = header.Value;
        }

        _request.MarkExecuted();
        return request;
    }
}
