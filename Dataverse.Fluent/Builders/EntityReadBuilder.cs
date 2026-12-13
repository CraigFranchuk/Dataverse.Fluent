using System.Linq.Expressions;
using System.Text.Json;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for retrieving a single entity. Returned by the read methods of <see cref="EntityBuilder{T}"/>
/// (<see cref="EntityBuilder{T}.Select(string[])"/>, <see cref="EntityBuilder{T}.Expand(string)"/>,
/// <see cref="EntityBuilder{T}.IncludeFormattedValues(bool)"/>); it offers only retrieve options and terminals,
/// so a write cannot be chained onto a read.
/// </summary>
/// <typeparam name="T">The POCO type for the entity. Use [JsonPropertyName("logicalname")] attributes for mapping.</typeparam>
/// <remarks>
/// This type is not thread-safe. The terminal methods mark the operation as consumed; subsequent calls throw
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class EntityReadBuilder<T>
{
    private readonly EntityRequest _request;

    private readonly List<string> _selectProperties = [];
    private readonly List<string> _expandClauses = [];

    // Requests formatted (display) values via the Prefer header
    private bool _includeFormattedValues;

    internal EntityReadBuilder(EntityRequest request)
    {
        _request = request;
    }

    /// <summary>
    /// Specifies the ID of the entity to retrieve.
    /// </summary>
    public EntityReadBuilder<T> WithId(Guid id)
    {
        _request.EntityId = RecordId.ThrowIfEmpty(id, nameof(id));
        return this;
    }

    /// <summary>
    /// Retrieves the entity by an alternate key. Call once per key attribute for a composite key.
    /// </summary>
    public EntityReadBuilder<T> UsingAlternateKey(string keyName, object keyValue)
    {
        _request.AddAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Retrieves the entity by an alternate key using a strongly-typed expression.
    /// </summary>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., x => x.AccountNumber)</param>
    /// <param name="keyValue">The alternate key value</param>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    public EntityReadBuilder<T> UsingAlternateKey<TProperty>(Expression<Func<T, TProperty>> propertyExpression, TProperty keyValue)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        _request.AddAlternateKey(EntityRequest.GetJsonPropertyName(propertyExpression), keyValue!);
        return this;
    }

    /// <summary>
    /// Adds a custom Prefer header value. An <c>odata.include-annotations</c> value is merged with the annotations the
    /// library requests.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="preferValue"/> is blank, or sets <c>return</c>, which
    /// applies to writes.</exception>
    public EntityReadBuilder<T> WithPrefer(string preferValue)
    {
        PreferHeader.Validate(preferValue, "ReturnRepresentation() or ReturnMinimal() on a write");
        _request.Prefer.Add(preferValue);
        return this;
    }

    /// <summary>
    /// Adds properties to retrieve in the response. Repeated calls add to the properties already selected, as they do on a
    /// query; a property selected twice is sent once. Without any <c>Select</c>, every column is returned.
    /// </summary>
    /// <param name="properties">Property names (logical names) to select. If empty, nothing is added.</param>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Select specific properties by logical name
    /// var account = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .Select("name", "revenue", "industrycode")
    ///     .RetrieveAsync();
    /// </code>
    /// </example>
    public EntityReadBuilder<T> Select(params string[] properties)
    {
        if (properties?.Length > 0)
        {
            ODataQueryOptions.AddSelect(_selectProperties, properties);
        }
        return this;
    }

    /// <summary>
    /// Adds properties to retrieve using a strongly-typed expression. Repeated calls add to the properties already
    /// selected; a property selected twice is sent once.
    /// </summary>
    /// <typeparam name="TProjection">The projection type (typically anonymous type)</typeparam>
    /// <param name="selector">Lambda expression selecting properties (e.g., x => new { x.Name, x.Revenue })</param>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Select properties using lambda expression
    /// var account = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .Select(a => new { a.Name, a.Revenue, a.IndustryCode })
    ///     .RetrieveAsync();
    ///
    /// // Single property
    /// var account = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .Select(a => a.Name)
    ///     .RetrieveAsync();
    /// </code>
    /// </example>
    public EntityReadBuilder<T> Select<TProjection>(Expression<Func<T, TProjection>> selector)
    {
        ArgumentNullException.ThrowIfNull(selector);

        ODataQueryOptions.AddSelect(_selectProperties, EntityRequest.ExtractPropertyNames(selector));

        return this;
    }

    /// <summary>
    /// Selects all properties defined on the generic type T with [JsonPropertyName] attributes.
    /// This is a network optimization to explicitly request only the properties your POCO has,
    /// avoiding retrieval of all 100+ Dataverse system columns. Like <c>Select</c>, it adds to the properties already
    /// selected.
    /// </summary>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Select all properties from Account POCO (not all Dataverse columns)
    /// var account = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .SelectAll()
    ///     .RetrieveAsync();
    /// </code>
    /// </example>
    public EntityReadBuilder<T> SelectAll()
    {
        ODataQueryOptions.AddSelect(_selectProperties, ODataPropertyNameCache.GetSelectAllProperties<T>());

        return this;
    }

    /// <summary>
    /// Adds a raw $expand clause to the retrieve URL.
    /// </summary>
    /// <param name="expand">Raw OData expand string (e.g., "contact_customer_accounts($select=firstname,lastname)").</param>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    /// <exception cref="ArgumentException">A navigation property in <paramref name="expand"/> is already expanded.</exception>
    public EntityReadBuilder<T> Expand(string expand)
    {
        if (!string.IsNullOrWhiteSpace(expand))
        {
            ODataQueryOptions.AddExpand(_expandClauses, expand);
        }
        return this;
    }

    /// <summary>
    /// Adds an $expand clause for a navigation property with nested query options configured via a fluent builder.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
    /// <param name="navigationProperty">The navigation property name (e.g., "contact_customer_accounts").</param>
    /// <param name="configure">Optional action to configure $select, $filter, $orderby, $top and a nested $expand. A name
    /// does not say whether the property is single-valued, so every option is offered: use only $select, $filter and
    /// $expand for a single-valued one, which Dataverse refuses $orderby and $top on.</param>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    /// <example>
    /// <code>
    /// // Expand contacts with nested select
    /// var account = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .Expand&lt;Contact&gt;("contact_customer_accounts", e => e
    ///         .Select(c => new { c.FirstName, c.LastName })
    ///         .Top(5))
    ///     .RetrieveAsync();
    /// </code>
    /// </example>
    /// <exception cref="ArgumentException">The navigation property is already expanded: expand each one once, with all of
    /// its options in that call.</exception>
    public EntityReadBuilder<T> Expand<TRelated>(string navigationProperty, Action<CollectionExpandBuilder<TRelated>>? configure = null)
    {
        if (string.IsNullOrWhiteSpace(navigationProperty))
            throw new ArgumentException("Navigation property cannot be null or whitespace.", nameof(navigationProperty));

        var builder = new CollectionExpandBuilder<TRelated>(navigationProperty);
        configure?.Invoke(builder);
        ODataQueryOptions.AddExpand(_expandClauses, builder.Build());
        return this;
    }

    /// <summary>
    /// Adds an $expand clause for a single-valued navigation property of the model, such as
    /// <c>x =&gt; x.PrimaryContact</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
    /// <param name="navigation">The navigation property to expand.</param>
    /// <param name="configure">Optional action to configure $select, $filter and a nested $expand: Dataverse refuses
    /// $orderby and $top on a single-valued navigation property.</param>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>, or is
    /// already expanded.</exception>
    public EntityReadBuilder<T> Expand<TRelated>(Expression<Func<T, TRelated?>> navigation, Action<ExpandBuilder<TRelated>>? configure = null)
    {
        var builder = new ExpandBuilder<TRelated>(NavigationPropertyReader.ReadSingle<T>(navigation));
        configure?.Invoke(builder);
        ODataQueryOptions.AddExpand(_expandClauses, builder.Build());
        return this;
    }

    /// <summary>
    /// Adds an $expand clause for a collection-valued navigation property of the model, such as
    /// <c>x =&gt; x.Contacts</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    /// <typeparam name="TRelated">The related entity type being expanded.</typeparam>
    /// <param name="navigation">The navigation property to expand.</param>
    /// <param name="configure">Optional action to configure nested $select, $filter, $orderby, $top on the expansion.</param>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>.</exception>
    // When a configure lambda compiles for both overloads, this one is meant: see NavigationPropertyReader.ReadSingle.
    [System.Runtime.CompilerServices.OverloadResolutionPriority(1)]
    public EntityReadBuilder<T> Expand<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation, Action<CollectionExpandBuilder<TRelated>>? configure = null)
        => Expand(NavigationPropertyReader.Read<T>(navigation).Name, configure);

    /// <summary>
    /// Requests formatted (display) values for the retrieved entity, surfaced via
    /// <see cref="Models.DataverseEntityResult{T}.FormattedValues"/> when using
    /// <see cref="RetrieveWithMetadataAsync"/>.
    /// </summary>
    /// <param name="include">Whether to request formatted values. Defaults to <c>true</c>.</param>
    /// <returns>Current EntityReadBuilder instance for chaining</returns>
    public EntityReadBuilder<T> IncludeFormattedValues(bool include = true)
    {
        _includeFormattedValues = include;
        return this;
    }

    /// <summary>
    /// Retrieves a single entity.
    /// </summary>
    /// <exception cref="InvalidOperationException">Thrown when neither an ID nor an alternate key was specified.</exception>
    public async Task<T?> RetrieveAsync(CancellationToken ct = default)
    {
        // Built first: a retrieve with no ID or alternate key throws without consuming the builder.
        _request.ThrowIfAlreadyExecuted();
        var url = BuildUrl();
        _request.MarkExecuted();

        // Deserialized straight from the response stream (no intermediate JSON DOM), unless an expand needs checking.
        if (_expandClauses.Count == 0)
            return await RequestSender.ExecuteAsync<T>(_request.Client, HttpMethod.Get, url, BuildHeaders(), ct).ConfigureAwait(false);

        using var document = await ReadRecordAsync(url, ct).ConfigureAwait(false);
        return DataverseClient.DeserializeEntity<T>(document?.RootElement ?? default);
    }

    /// <summary>
    /// Retrieves a single entity together with its OData metadata (ETag and, when requested via
    /// <see cref="IncludeFormattedValues(bool)"/>, formatted values).
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>
    /// An envelope exposing the deserialized entity, the <c>@odata.etag</c> value for optimistic
    /// concurrency, and any formatted values, without requiring the POCO to model OData annotations.
    /// </returns>
    /// <example>
    /// <code>
    /// // Capture the ETag for optimistic concurrency without leaking annotations into the POCO
    /// var result = await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .RetrieveWithMetadataAsync();
    ///
    /// await client.Entity&lt;Account&gt;()
    ///     .WithId(accountId)
    ///     .WithETag(result.ETag!)
    ///     .Set(x => x.Revenue, 5000000)
    ///     .UpdateAsync();
    /// </code>
    /// </example>
    public async Task<Models.DataverseEntityResult<T>> RetrieveWithMetadataAsync(CancellationToken ct = default)
    {
        // Built first: a retrieve with no ID or alternate key throws without consuming the builder.
        _request.ThrowIfAlreadyExecuted();
        var url = BuildUrl();
        _request.MarkExecuted();

        using var document = await ReadRecordAsync(url, ct).ConfigureAwait(false);
        return DataverseClient.DeserializeEntityResult<T>(document?.RootElement ?? default);
    }

    /// <summary>
    /// Retrieves a single entity, or returns <see langword="null"/> when no record has the ID or alternate key.
    /// </summary>
    /// <remarks>
    /// <see langword="null"/> only for the 404 that says the record does not exist
    /// (<see cref="Models.DataverseException.IsRecordNotFound"/>: <c>0x80040217</c> for an ID, <c>0x80060891</c> for an alternate
    /// key), the rule <c>DeleteAsync</c> uses. Any other failure throws as it does from <see cref="RetrieveAsync"/>: a
    /// 403, a 429 or a 5xx, and a 404 for a table that does not exist (<c>0x80060888</c>), which is a mistake in the
    /// request. A record that exists but has no body is read as <see langword="null"/> too, as it is from
    /// <see cref="RetrieveAsync"/>.
    /// </remarks>
    /// <example>
    /// <code>
    /// var incident = await client.Entity&lt;Incident&gt;()
    ///     .UsingAlternateKey(x => x.ExternalId, externalId)
    ///     .Select(x => new { x.IncidentId, x.StateCode })
    ///     .RetrieveOrDefaultAsync();
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">Thrown when neither an ID nor an alternate key was specified.</exception>
    public async Task<T?> RetrieveOrDefaultAsync(CancellationToken ct = default)
    {
        try
        {
            return await RetrieveAsync(ct).ConfigureAwait(false);
        }
        catch (Models.DataverseException ex) when (ex.IsRecordNotFound)
        {
            return default;
        }
    }

    /// <summary>
    /// Retrieves a single entity together with its OData metadata, or returns <see langword="null"/> when no record has
    /// the ID or alternate key. See <see cref="RetrieveOrDefaultAsync"/> for which failures count as "no record".
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>The envelope of <see cref="RetrieveWithMetadataAsync"/>, or <see langword="null"/> when the record does not exist.</returns>
    /// <exception cref="InvalidOperationException">Thrown when neither an ID nor an alternate key was specified.</exception>
    public async Task<Models.DataverseEntityResult<T>?> RetrieveWithMetadataOrDefaultAsync(CancellationToken ct = default)
    {
        try
        {
            return await RetrieveWithMetadataAsync(ct).ConfigureAwait(false);
        }
        catch (Models.DataverseException ex) when (ex.IsRecordNotFound)
        {
            return null;
        }
    }

    /// <summary>
    /// Builds the request <see cref="RetrieveAsync"/> would send, without sending it, so the retrieve can be queued in
    /// a batch with <see cref="BatchBuilder.Add(DataverseRequest, out Models.BatchReference)"/> and its record read
    /// with <see cref="Models.BatchOperationResult.GetEntity{T}"/>. The builder is consumed.
    /// </summary>
    /// <remarks>
    /// The request carries what a direct retrieve does: the ID or alternate key, <c>$select</c>, <c>$expand</c>, and
    /// the <c>Prefer</c> header for formatted values and for the table of a polymorphic lookup. A record that does not
    /// exist is a failed operation (404), as it is an exception from <see cref="RetrieveAsync"/>: without
    /// <see cref="BatchBuilder.ContinueOnError"/> the batch stops there.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Neither an ID nor an alternate key was specified, or the builder
    /// was already executed.</exception>
    public DataverseRequest ToRetrieveRequest()
    {
        // Built first: a retrieve with no ID or alternate key throws without consuming the builder.
        _request.ThrowIfAlreadyExecuted();
        var request = new DataverseRequest(HttpMethod.Get, BuildUrl());
        if (BuildHeaders() is { } headers)
        {
            foreach (var header in headers)
                request.Headers[header.Key] = header.Value;
        }

        _request.MarkExecuted();
        return request;
    }

    // Parses the record, warning when Dataverse cut an expanded collection short (see ExpandedCollections). The caller
    // disposes the document; null when the response has no body.
    private async Task<JsonDocument?> ReadRecordAsync(string url, CancellationToken ct)
    {
        var document = await RequestSender.ExecuteJsonDocumentAsync(_request.Client, url, BuildHeaders(), nextPage: false, ct).ConfigureAwait(false);
        try
        {
            if (_expandClauses.Count > 0 && document is not null)
                ExpandedCollections.WarnIfCutShortInRecord(_request.Client.Logger, url, document.RootElement);
            return document;
        }
        catch
        {
            // The caller never gets the document, so it is released here (a logger that throws).
            document?.Dispose();
            throw;
        }
    }

    // A read is a GET, which sits outside any changeset, so it can never address a batch reference.
    private string BuildUrl()
    {
        _request.ThrowIfAddressedByReference(
            "A retrieve is not part of a changeset: read the record after the batch, by the ID in the create's result, or ask the write for ReturnRepresentation().");
        return BuildRecordUrl();
    }

    private string BuildRecordUrl() => EntityRequest.AppendQueryOptions(_request.BuildPath(requireKey: true), _selectProperties, _expandClauses);

    private Dictionary<string, string>? BuildHeaders() => _request.BuildHeaders(_includeFormattedValues, readsRecord: true);
}
