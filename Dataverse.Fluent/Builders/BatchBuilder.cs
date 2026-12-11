using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for batch operations in Dataverse.
/// </summary>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// <see cref="ExecuteAsync"/> and <see cref="ExecuteOrThrowAsync"/> mark the builder as consumed: a second call, and
/// any operation added afterwards, throws <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class BatchBuilder
{
    /// <summary>
    /// The most operations Dataverse accepts in one batch, counting those inside changesets.
    /// </summary>
    // Checked on 2026-12-02 (#165): 1,000 GETs succeed; 1,001 GETs, 1,001 writes in one changeset, and two changesets
    // of 501 are each a 400 for the whole batch, 0x80060888 "The current batch message contains too many parts".
    internal const int MaxOperations = 1000;

    private readonly IDataverseTransport _client;
    private readonly Guid _batchId;

    // An ordered list of batch items. Each item is either a transactional changeset
    // (one or more write operations) or a standalone GET operation. Standalone GETs
    // cannot live inside a changeset per the Dataverse/OData batch specification.
    private readonly List<BatchItem> _items = [];

    // The changeset currently accepting write operations. Created lazily on the first
    // write and closed when NewChangeset() is called or a standalone GET is added.
    private ChangeSet? _currentChangeSet;

    private bool _continueOnError;
    private SingleUseGuard _guard;

    // Content-IDs are assigned at add-time (1-based, monotonically increasing across the whole
    // batch) so that references to records created earlier in the same changeset ($contentId) are
    // deterministic and known to the caller as soon as an operation is queued.
    private int _nextContentId = 1;

    internal BatchBuilder(IDataverseTransport client, Guid? batchId = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _batchId = batchId ?? Guid.NewGuid();
    }

    /// <summary>
    /// Adds a create operation to the current changeset.
    /// </summary>
    /// <param name="entity">The entity to create.</param>
    /// <param name="entitySet">Optional entity set name (inferred from <typeparamref name="T"/> if not provided).</param>
    public BatchBuilder AddCreate<T>(T entity, string? entitySet = null) where T : class
    {
        AddCreateCore(entity, entitySet, null);
        return this;
    }

    /// <summary>
    /// Adds a create operation and returns a <see cref="BatchReference"/> handle to it via
    /// <paramref name="reference"/>, so subsequent operations in the same changeset can link to the
    /// not-yet-created record (e.g., a child record's lookup pointing at this parent).
    /// </summary>
    /// <param name="entity">The entity to create.</param>
    /// <param name="reference">Receives a reference to the queued create operation.</param>
    /// <param name="entitySet">Optional entity set name (inferred from <typeparamref name="T"/> if not provided).</param>
    public BatchBuilder AddCreate<T>(T entity, out BatchReference reference, string? entitySet = null) where T : class
    {
        reference = AddCreateCore(entity, entitySet, null);
        return this;
    }

    /// <summary>
    /// Adds a create operation whose lookup navigation properties are bound to records created
    /// earlier in the same changeset. Each entry maps a single-valued navigation property logical
    /// name (e.g., <c>"primarycontactid"</c>) to a <see cref="BatchReference"/> returned by a prior
    /// <c>AddCreate</c>. The binding is emitted as <c>"{navigation}@odata.bind": "$contentId"</c>.
    /// </summary>
    /// <param name="entity">The entity to create.</param>
    /// <param name="lookupBindings">Navigation property to prior-operation reference mappings.</param>
    /// <param name="entitySet">Optional entity set name (inferred from <typeparamref name="T"/> if not provided).</param>
    public BatchBuilder AddCreate<T>(T entity, IReadOnlyDictionary<string, BatchReference> lookupBindings, string? entitySet = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(lookupBindings);
        AddCreateCore(entity, entitySet, lookupBindings);
        return this;
    }

    /// <summary>
    /// Adds a create operation with intra-changeset lookup bindings and returns a
    /// <see cref="BatchReference"/> to this operation via <paramref name="reference"/>.
    /// </summary>
    /// <param name="entity">The entity to create.</param>
    /// <param name="lookupBindings">Navigation property to prior-operation reference mappings.</param>
    /// <param name="reference">Receives a reference to the queued create operation.</param>
    /// <param name="entitySet">Optional entity set name (inferred from <typeparamref name="T"/> if not provided).</param>
    public BatchBuilder AddCreate<T>(T entity, IReadOnlyDictionary<string, BatchReference> lookupBindings, out BatchReference reference, string? entitySet = null) where T : class
    {
        ArgumentNullException.ThrowIfNull(lookupBindings);
        reference = AddCreateCore(entity, entitySet, lookupBindings);
        return this;
    }

    private BatchReference AddCreateCore<T>(T entity, string? entitySet, IReadOnlyDictionary<string, BatchReference>? lookupBindings) where T : class
    {
        // A null entity serializes to {}, which would create a blank record.
        ArgumentNullException.ThrowIfNull(entity);
        var payload = SerializeEntity(entity, DataverseOperation.Create);

        if (lookupBindings is { Count: > 0 })
        {
            var obj = payload.AsObject();
            foreach (var (navigationProperty, reference) in lookupBindings)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(navigationProperty, nameof(lookupBindings));

                // Dataverse resolves $n references only within the same changeset.
                if (_currentChangeSet?.Requests.Any(r => r.ContentId == reference.ContentId) != true)
                    throw new ArgumentException(
                        $"The reference {reference.Token} bound to '{navigationProperty}' is not an operation in the current changeset. " +
                        "Content-ID references are resolved only within the same changeset; do not call NewChangeset() between the operations.",
                        nameof(lookupBindings));

                obj[$"{navigationProperty}@odata.bind"] = reference.Token;
            }
        }

        var request = CreateRequest(HttpMethod.Post, entitySet ?? InferEntitySet<T>(), payload);
        GetOrCreateChangeSet().Requests.Add(request);
        return new BatchReference(request.ContentId);
    }

    /// <summary>
    /// Adds an update operation. The update never creates a record: it is sent with
    /// <c>If-Match: *</c>, so it fails (404) when the record does not exist. Use
    /// <see cref="AddUpsert{T}(Guid, T, string?)"/> to create-or-update.
    /// </summary>
    public BatchBuilder AddUpdate<T>(Guid id, T entity, string? entitySet = null) where T : class
    {
        RecordId.ThrowIfEmpty(id, nameof(id));
        ArgumentNullException.ThrowIfNull(entity);
        var payload = SerializeEntity(entity, DataverseOperation.Create, DataverseOperation.Update);
        GetOrCreateChangeSet().Requests.Add(CreateRequest(HttpMethod.Patch, $"{entitySet ?? InferEntitySet<T>()}({id})", payload, UpdateOnlyHeaders));
        return this;
    }

    /// <summary>
    /// Adds an upsert operation: updates the record when it exists, otherwise creates it with the given ID.
    /// </summary>
    public BatchBuilder AddUpsert<T>(Guid id, T entity, string? entitySet = null) where T : class
    {
        RecordId.ThrowIfEmpty(id, nameof(id));
        ArgumentNullException.ThrowIfNull(entity);
        var payload = SerializeEntity(entity, DataverseOperation.Create, DataverseOperation.Update);
        GetOrCreateChangeSet().Requests.Add(CreateRequest(HttpMethod.Patch, $"{entitySet ?? InferEntitySet<T>()}({id})", payload));
        return this;
    }

    // A Dataverse PATCH without If-Match is an upsert; If-Match: * restricts it to existing records.
    private static readonly IReadOnlyDictionary<string, string> UpdateOnlyHeaders =
        new Dictionary<string, string> { ["If-Match"] = "*" };

    /// <summary>
    /// Adds a delete operation to the current changeset.
    /// </summary>
    /// <remarks>
    /// A record that is already gone fails the operation (404), and with it its changeset, where <c>DeleteAsync</c>
    /// completes.
    /// </remarks>
    /// <param name="id">The ID of the record to delete.</param>
    /// <param name="entitySet">Optional entity set name (inferred from <typeparamref name="T"/> if not provided).</param>
    public BatchBuilder AddDelete<T>(Guid id, string? entitySet = null)
    {
        RecordId.ThrowIfEmpty(id, nameof(id));
        GetOrCreateChangeSet().Requests.Add(CreateRequest(HttpMethod.Delete, $"{entitySet ?? InferEntitySet<T>()}({id})", null));
        return this;
    }

    /// <summary>
    /// Adds a delete operation to the current changeset, using an explicit entity set name.
    /// </summary>
    /// <remarks>
    /// A record that is already gone fails the operation (404), and with it its changeset, where <c>DeleteAsync</c>
    /// completes.
    /// </remarks>
    /// <param name="entitySet">The entity set name (e.g., "accounts").</param>
    /// <param name="id">The ID of the record to delete.</param>
    public BatchBuilder AddDelete(string entitySet, Guid id)
    {
        RecordId.ThrowIfEmpty(id, nameof(id));
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySet);
        GetOrCreateChangeSet().Requests.Add(CreateRequest(HttpMethod.Delete, $"{entitySet}({id})", null));
        return this;
    }

    /// <summary>
    /// Adds a deep insert to the current changeset: creates <paramref name="parent"/> together with related
    /// records in a single operation.
    /// </summary>
    /// <param name="parent">The parent entity to create.</param>
    /// <param name="navigationProperty">The collection-valued navigation property that holds the children.</param>
    /// <param name="children">The related entities to create. A collection passed as one argument is expanded.</param>
    /// <remarks>
    /// As in <see cref="DataverseClient.DeepInsert{T}(T, string?)"/>, the related records the parent's and the children's
    /// navigation properties hold are created too, at any depth, and <paramref name="children"/> add to those the parent
    /// holds under <paramref name="navigationProperty"/>.
    /// </remarks>
    /// <exception cref="ArgumentException">The parent binds <paramref name="navigationProperty"/> to an existing record
    /// with a lookup, or holds a single record under it; or a record holds itself or the parent.</exception>
    public BatchBuilder AddDeepInsert<T>(T parent, string navigationProperty, params object[] children) where T : class
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentException.ThrowIfNullOrWhiteSpace(navigationProperty);
        ArgumentNullException.ThrowIfNull(children);

        var payload = DeepInsertPayload.Serialize(parent, typeof(T));

        // A List<T> is not an object[], so params passes it as a single child: expand it into its elements. Each child is
        // serialized by its runtime type. No children creates no related records, so the navigation property is omitted.
        var all = children.SelectMany(child => child is System.Collections.IEnumerable items and not string
            ? items.Cast<object?>()
            : [child]).Where(child => child is not null).ToList();
        DeepInsertPayload.AddRelated(payload, parent, navigationProperty, all);

        GetOrCreateChangeSet().Requests.Add(CreateRequest(HttpMethod.Post, InferEntitySet<T>(), payload));
        return this;
    }

    /// <summary>
    /// Adds an association between two existing records through a collection-valued navigation property
    /// (N:N or 1:N) to the current changeset.
    /// </summary>
    /// <param name="entitySet1">The entity set of the source record.</param>
    /// <param name="id1">The ID of the source record.</param>
    /// <param name="navigationProperty">The navigation property on the source record.</param>
    /// <param name="entitySet2">The entity set of the record to associate.</param>
    /// <param name="id2">The ID of the record to associate.</param>
    /// <exception cref="ArgumentException">An entity set or the navigation property is <see langword="null"/> or blank.</exception>
    public BatchBuilder AddAssociate(string entitySet1, Guid id1, string navigationProperty, string entitySet2, Guid id2)
    {
        RecordId.ThrowIfEmpty(id1, nameof(id1));
        RecordId.ThrowIfEmpty(id2, nameof(id2));
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySet1);
        ArgumentException.ThrowIfNullOrWhiteSpace(navigationProperty);
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySet2);

        var payload = new JsonObject { ["@odata.id"] = $"{_client.BaseUrl}/{entitySet2}({id2})" };
        GetOrCreateChangeSet().Requests.Add(CreateRequest(HttpMethod.Post, $"{entitySet1}({id1})/{navigationProperty}/$ref", payload));
        return this;
    }

    /// <summary>
    /// Adds a request produced by a fluent builder, such as
    /// <see cref="EntityWriteBuilder{T}.ToUpsertRequest(UpsertConflictResolution)"/>,
    /// <see cref="EntityBuilder{T}.ToDeleteRequest()"/>, <see cref="ActionBuilder{TRequest, TResponse}.ToRequestAsync"/> or
    /// <see cref="FunctionBuilder{TResponse}.ToRequestAsync"/>, or a read:
    /// <see cref="EntityReadBuilder{T}.ToRetrieveRequest"/>, <see cref="QueryBuilder{T}.ToRequest"/> or
    /// <see cref="FetchBuilder{T}.ToRequest"/>. This gives batched operations everything the builders
    /// support: alternate keys, ETags, lookups, actions and functions, and typed filters, selects, expands and links.
    /// </summary>
    /// <param name="request">The request. A GET is added at the top level of the batch (closing the current
    /// changeset); any other method is added to the current changeset.</param>
    /// <remarks>
    /// A write can address the record an earlier operation of the current changeset creates: build it with
    /// <see cref="EntityBuilder{T}.WithReference(BatchReference)"/>, or give a raw request a URL that starts with the
    /// reference, such as <c>$"{reference}/contact_customer_accounts"</c> to create a related record.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The request has an absolute URL, a raw <see cref="DataverseRequest.Content"/> body, or an impersonation header
    /// (<c>CallerObjectId</c> or <c>MSCRMCallerID</c>), which Dataverse ignores in an operation inside a batch; its
    /// URL addresses a batch reference (<c>$1</c>) that is not an operation in the current changeset, or it is a GET
    /// that does; or it binds a lookup to a batch reference (<c>SetLookup(x =&gt; x.Lookup, reference)</c>) that is
    /// not an operation in the current changeset.
    /// </exception>
    /// <exception cref="InvalidOperationException">The URL is longer than Dataverse accepts inside a batch.</exception>
    public BatchBuilder Add(DataverseRequest request)
    {
        AddCore(request);
        return this;
    }

    /// <summary>
    /// Adds a request produced by a fluent builder and returns a <see cref="BatchReference"/> to it (see
    /// <see cref="Add(DataverseRequest)"/>). The reference finds the operation's result,
    /// <see cref="BatchResult.this[BatchReference]"/>, and lets later operations in the same changeset bind to the
    /// record a write creates.
    /// </summary>
    /// <example>
    /// <code>
    /// var result = await client.Batch()
    ///     .Add(client.Entity&lt;Account&gt;().UsingAlternateKey(a =&gt; a.AccountNumber, "A-1001")
    ///         .Select(a =&gt; new { a.AccountId, a.StateCode }).ToRetrieveRequest(), out var account)
    ///     .Add(client.Query&lt;Contact&gt;().Where(c =&gt; c.LastName == "Smith").Top(10).ToRequest(), out var contacts)
    ///     .ExecuteAsync();
    ///
    /// Account? a = result[account].GetEntity&lt;Account&gt;();
    /// List&lt;Contact&gt; c = result[contacts].GetEntities&lt;Contact&gt;();
    /// </code>
    /// </example>
    /// <param name="request">The request.</param>
    /// <param name="reference">Receives a reference to the queued operation.</param>
    public BatchBuilder Add(DataverseRequest request, out BatchReference reference)
    {
        reference = AddCore(request);
        return this;
    }

    private BatchReference AddCore(DataverseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Content != null)
            throw new ArgumentException("A batch operation must have a JSON Payload; a raw Content body cannot be batched.", nameof(request));
        if (Uri.TryCreate(request.Url, UriKind.Absolute, out var absolute)
            && (absolute.Scheme == Uri.UriSchemeHttps || absolute.Scheme == Uri.UriSchemeHttp))
            throw new ArgumentException("A batch operation needs a URL relative to the base URL (e.g., \"accounts(...)\").", nameof(request));

        // Checked 2026-12-02 (#86): Dataverse ignores an impersonation header in an operation inside $batch, even one
        // naming no user, and applies the one on the $batch request to every operation. One set here would be dropped.
        if (request.Headers.Keys.FirstOrDefault(DataverseRequestOptions.IsImpersonation) is { } impersonation)
            throw new ArgumentException(
                $"A batch operation cannot set {impersonation}: Dataverse ignores impersonation inside a batch and applies the " +
                "batch's own to every operation. Build the batch from a client that impersonates the user, " +
                "client.WithOptions(o => o.CallerObjectId = ...).Batch(), or send this operation on its own.", nameof(request));

        // A URL that starts with $n addresses the record an earlier operation creates. Dataverse resolves it only
        // within that operation's changeset, as it does a lookup bound to $n (see AddCreateCore).
        if (ReferencedContentId(request.Url) is { } referenced)
        {
            if (request.Method == HttpMethod.Get)
                throw new ArgumentException(
                    $"A GET cannot address the batch reference ${referenced}: a GET is not part of a changeset, and a Content-ID " +
                    "reference is resolved only within the changeset of the operation it refers to.", nameof(request));

            if (_currentChangeSet?.Requests.Any(r => r.ContentId == referenced) != true)
                throw new ArgumentException(
                    $"The request addresses the batch reference ${referenced}, which is not an operation in the current changeset. " +
                    "Content-ID references are resolved only within the same changeset; add the request after the operation " +
                    "it refers to, and do not call NewChangeset() or add a GET between them.", nameof(request));
        }

        // A lookup bound to $n points at the record an earlier operation creates. Dataverse resolves it only within
        // that operation's changeset, which is the check AddCreate makes for its lookup bindings.
        if (BatchReferenceBinds.Find(request.Payload) is var (navigationProperty, contentId)
            && (request.Method == HttpMethod.Get || _currentChangeSet?.Requests.Any(r => r.ContentId == contentId) != true))
        {
            throw new ArgumentException(
                $"The reference ${contentId} bound to '{navigationProperty}' is not an operation in the current changeset. " +
                "Content-ID references are resolved only within the same changeset; add the request after the operation " +
                "it refers to, and do not call NewChangeset() or add a GET between them.", nameof(request));
        }

        var headers = request.Headers.Count > 0
            ? new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase)
            : null;
        var batchRequest = CreateRequest(request.Method, request.Url, request.Payload?.DeepClone(), headers);

        if (request.Method == HttpMethod.Get)
            AddStandalone(batchRequest);
        else
            GetOrCreateChangeSet().Requests.Add(batchRequest);

        return new BatchReference(batchRequest.ContentId);
    }

    // The Content-ID a URL addresses when it starts with a reference: "$1", "$1/contact_customer_accounts", "$1?...".
    // Null for any other URL, "$batch" and "$metadata" included.
    private static int? ReferencedContentId(string url)
    {
        if (url.Length < 2 || url[0] != '$')
            return null;

        var end = 1;
        while (end < url.Length && char.IsAsciiDigit(url[end]))
            end++;

        return end > 1 && (end == url.Length || url[end] is '/' or '?')
               && int.TryParse(url.AsSpan(1, end - 1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var contentId)
            ? contentId
            : null;
    }

    /// <summary>
    /// Closes the current changeset so that subsequent write operations are grouped into a new,
    /// independent transaction. Operations within a single changeset succeed or fail together;
    /// separate changesets are applied independently in order.
    /// </summary>
    /// <remarks>
    /// Calling this with no preceding writes, or multiple times in a row, is a no-op (no empty
    /// changeset is emitted). The next write operation begins a fresh changeset.
    /// </remarks>
    public BatchBuilder NewChangeset()
    {
        _currentChangeSet = null;
        return this;
    }

    /// <summary>
    /// Adds a standalone retrieve (GET) operation for a single entity by ID. Retrieve operations
    /// are emitted at the top level of the batch (outside any changeset), as required by Dataverse.
    /// Adding a retrieve closes the current changeset.
    /// </summary>
    /// <typeparam name="T">The POCO type, whose entity set the record is read from.</typeparam>
    /// <param name="id">The primary key ID of the entity to retrieve.</param>
    /// <param name="select">The logical names of the columns to return via $select, e.g.
    /// <c>AddRetrieve&lt;Account&gt;(id, "name", "revenue")</c>. With none, every column is returned.</param>
    /// <exception cref="ArgumentException">A column name is <see langword="null"/> or blank.</exception>
    public BatchBuilder AddRetrieve<T>(Guid id, params string[] select)
        => AddRetrieveCore<T>(InferEntitySet<T>(), id, select);

    /// <summary>
    /// Adds a standalone retrieve (GET) operation for a single entity by ID, read from an explicit entity set. See
    /// <see cref="AddRetrieve{T}(Guid, string[])"/>.
    /// </summary>
    /// <typeparam name="T">The POCO type the record is read into.</typeparam>
    /// <param name="entitySet">The entity set name (e.g., "accounts").</param>
    /// <param name="id">The primary key ID of the entity to retrieve.</param>
    /// <param name="select">The logical names of the columns to return via $select. With none, every column is
    /// returned.</param>
    /// <exception cref="ArgumentException">The entity set or a column name is <see langword="null"/> or blank.</exception>
    public BatchBuilder AddRetrieve<T>(string entitySet, Guid id, params string[] select)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(entitySet);
        return AddRetrieveCore<T>(entitySet, id, select);
    }

    private BatchBuilder AddRetrieveCore<T>(string entitySet, Guid id, string[] select)
    {
        RecordId.ThrowIfEmpty(id, nameof(id));
        ArgumentNullException.ThrowIfNull(select);
        foreach (var column in select)
            ArgumentException.ThrowIfNullOrWhiteSpace(column, nameof(select));

        var url = $"{entitySet}({id})";
        if (select.Length > 0)
        {
            url += "?$select=" + Uri.EscapeDataString(string.Join(",", select));
        }

        // A polymorphic lookup on T needs the table annotation, which each batch part must request itself.
        var headers = ODataPaging.IncludeAnnotationsPreference(typeof(T), formattedValues: false) is { } annotations
            ? new Dictionary<string, string> { ["Prefer"] = annotations }
            : null;
        AddStandalone(CreateRequest(HttpMethod.Get, url, null, headers));
        return this;
    }

    /// <summary>
    /// Adds a standalone GET operation using a raw relative URL (e.g., "accounts?$top=5&amp;$select=name").
    /// GET operations are emitted at the top level of the batch (outside any changeset).
    /// Adding a GET closes the current changeset.
    /// </summary>
    /// <param name="relativeUrl">The relative request URL, without the API base.</param>
    public BatchBuilder AddGet(string relativeUrl)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(relativeUrl);
        AddStandalone(CreateRequest(HttpMethod.Get, relativeUrl, null));
        return this;
    }

    /// <summary>
    /// Continues with the remaining operations when one fails (<c>Prefer: odata.continue-on-error</c>).
    /// Without it, Dataverse stops at the first failure. A changeset is still applied atomically.
    /// <see cref="ExecuteOrThrowAsync"/> refuses it: read each result from <see cref="ExecuteAsync"/>.
    /// </summary>
    public BatchBuilder ContinueOnError(bool value = true)
    {
        _continueOnError = value;
        return this;
    }

    private ChangeSet GetOrCreateChangeSet()
    {
        if (_currentChangeSet is null)
        {
            _currentChangeSet = new ChangeSet($"changeset_{Guid.NewGuid():N}");
            _items.Add(_currentChangeSet);
        }
        return _currentChangeSet;
    }

    // Creates a request with the next Content-ID assigned. Centralizing assignment keeps the
    // counter and the BatchReference returned to callers in sync. Every operation is queued through here, so this is
    // also where one added after ExecuteAsync is refused: it could never be sent.
    private BatchRequest CreateRequest(HttpMethod method, string relativeUrl, JsonNode? payload, IReadOnlyDictionary<string, string>? headers = null)
    {
        _guard.ThrowIfUsed();

        // A URL travels in the batch's body, so it can be longer than a direct request's, up to the length Dataverse
        // fails to parse (see RequestSender.MaxBatchedUrlLength): a long In() list or FetchXML query in a read.
        var fullLength = _client.BaseUrl.TrimEnd('/').Length + 1 + RequestUrl.ToRelative(_client.BaseUrl, relativeUrl).Length;
        if (fullLength > RequestSender.MaxBatchedUrlLength)
            throw new InvalidOperationException(string.Format(System.Globalization.CultureInfo.InvariantCulture,
                "The URL of a batch operation is {0:N0} characters, more than Dataverse accepts inside $batch (about {1:N0}). " +
                "Split a long In() list or FetchXML condition into several queries and combine the results.",
                fullLength, RequestSender.MaxBatchedUrlLength));

        return new(method, relativeUrl, payload, _nextContentId++, headers);
    }

    private void AddStandalone(BatchRequest request)
    {
        // A standalone GET cannot be part of a changeset; close the current one.
        _currentChangeSet = null;
        _items.Add(new StandaloneItem(request));
    }

    /// <summary>
    /// Executes the batch operation and returns a structured <see cref="BatchResult"/>.
    /// Individual operation results are parsed from the multipart response,
    /// providing consistent error handling with other builders.
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>A <see cref="BatchResult"/> containing per-operation results. Call
    /// <see cref="BatchResult.ThrowIfAnyFailed"/> to throw a <see cref="BatchOperationException"/>
    /// if any individual operation did not succeed, or send a batch that must succeed as a whole with
    /// <see cref="ExecuteOrThrowAsync"/>, which throws the rejected operation's <see cref="DataverseException"/>.</returns>
    /// <exception cref="DataverseException">Thrown when the overall batch HTTP request fails (non-2xx).</exception>
    /// <exception cref="InvalidOperationException">The batch holds more than 1,000 operations, which Dataverse
    /// rejects as a whole; it holds a conditional GET (<c>If-None-Match</c>) beside other operations without
    /// <see cref="ContinueOnError"/>; or the builder was already executed.</exception>
    public async Task<BatchResult> ExecuteAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        var operations = CountOperations();
        if (operations > MaxOperations)
            throw new InvalidOperationException(
                $"The batch holds {operations} operations, and Dataverse accepts at most {MaxOperations} in one batch, counting " +
                "those inside changesets. Send several batches, or use Bulk<T>() to write many records of one table.");

        // Checked on 2026-12-02 (#165): without continue-on-error Dataverse stops a batch at a GET that answers
        // 304 Not Modified, as it does at a failure, and answers the whole batch with 304. A 304 has no body, so the
        // results of the operations before it, changesets already applied included, would be lost. With
        // continue-on-error the batch is a 200 whose part for that GET is the 304.
        var hasConditionalGet = HasConditionalGet();
        if (hasConditionalGet && operations > 1 && !_continueOnError)
            throw new InvalidOperationException(
                "A batch with a conditional GET (If-None-Match) beside other operations needs ContinueOnError(): when the " +
                "record is unchanged, Dataverse otherwise stops there and answers the whole batch with 304 Not Modified and " +
                "no body, so the results of the other operations are lost.");

        _guard.Use();

        // If there are no operations, return a successful empty result
        if (_items.Count == 0 || _items.All(i => i is ChangeSet { Requests.Count: 0 }))
        {
            return new BatchResult([]);
        }

        // The body keeps the operations it is written from, so a WithOptions transport the request passes through
        // can write its headers into every part (see BatchContent).
        using var batchContent = new BatchContent($"batch_{_batchId:N}", _client.BaseUrl, _items);

        // Records the structural layout of the batch so the response can be reconciled afterward:
        // each changeset's set of Content-IDs (operations that succeed or fail together) and the
        // Content-ID of each top-level standalone GET.
        var layout = new List<BatchGroup>();

        foreach (var item in _items)
        {
            switch (item)
            {
                // An empty changeset (e.g., NewChangeset() called without subsequent writes) is not sent.
                case ChangeSet { Requests.Count: > 0 } changeSet:
                    layout.Add(new BatchGroup([.. changeSet.Requests.Select(r => r.ContentId)], IsChangeSet: true));
                    break;

                case StandaloneItem standalone:
                    layout.Add(new BatchGroup([standalone.Request.ContentId], IsChangeSet: false));
                    break;
            }
        }

        var batchRequest = new DataverseRequest(HttpMethod.Post, "$batch") { Content = batchContent };

        if (_continueOnError)
        {
            batchRequest.Headers["Prefer"] = "odata.continue-on-error";
        }

        // The response is read as UTF-8 and parsed as it is: as a string it is twice the size (#333).
        ReadOnlyMemory<byte> responseBody;
        string? boundary;
        try
        {
            using var response = await _client.SendAsync(batchRequest, ct).ConfigureAwait(false);

            responseBody = await response.ReadUtf8Async(ct).ConfigureAwait(false);
            boundary = response.Message.Content.Headers.ContentType?.Parameters
                .FirstOrDefault(p => p.Name == "boundary")?.Value?.Trim('"')
                ?? BatchResponseParser.BoundaryOfFirstLine(responseBody.Span);
        }
        catch (DataverseException ex) when (BatchResponseParser.BoundaryOfFirstLine(ex.RawResponse) is { } errorBoundary)
        {
            // When an operation fails without continue-on-error, Dataverse returns the whole batch with a
            // non-success status but still sends the multipart body, which carries each operation's error.
            // Only an error body that is not multipart (a failure of the batch itself) is rethrown.
            responseBody = Encoding.UTF8.GetBytes(ex.RawResponse);
            boundary = errorBoundary;
        }
        catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.NotModified && hasConditionalGet && operations == 1)
        {
            // The batch's only operation is a conditional GET of an unchanged record, so the 304 is its answer.
            return new BatchResult([new BatchOperationResult(layout[0].ContentIds[0], HttpStatusCode.NotModified, string.Empty)]);
        }

        var parsed = BatchResponseParser.Parse(responseBody.Span, boundary);
        var results = ReconcileResults(layout, parsed);
        return new BatchResult(results);
    }

    /// <summary>
    /// Sends the batch and, when Dataverse rejected an operation, throws that operation's
    /// <see cref="DataverseException"/>. Use it for a batch that must succeed as a whole, such as a sequence of single
    /// requests made into one changeset, so callers keep catching <see cref="DataverseException"/>.
    /// </summary>
    /// <remarks>
    /// Without <see cref="ContinueOnError"/>, Dataverse stops a batch at its first failure, so a failed batch has one
    /// error: the operation it rejected, or a changeset that failed without naming one. The exception is the one
    /// <see cref="BatchResult.ThrowIfAnyFailed"/> puts first in its <see cref="AggregateException.InnerExceptions"/>, with
    /// that operation's <see cref="DataverseException.StatusCode"/>, <see cref="DataverseException.ErrorCode"/> and
    /// <see cref="DataverseException.ActivityId"/> (the operation's own request ID). Operations rolled back or not executed
    /// because of it are not errors of their own. Changesets and GETs before the failure stay applied, as the requests
    /// before a failed one in a sequence do; their results are not returned. To read every operation's result, call
    /// <see cref="ExecuteAsync"/>.
    /// <para>
    /// The error is the one Dataverse gives the operation inside the batch, which is not always what the request does on
    /// its own: a delete of a record that is already gone fails inside a batch (404, and its changeset is rolled back),
    /// where <c>DeleteAsync</c> completes.
    /// </para>
    /// </remarks>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>The <see cref="BatchResult"/>, every operation of which succeeded (a conditional GET answered
    /// 304 Not Modified counts as a success).</returns>
    /// <exception cref="DataverseException">Dataverse rejected an operation; or the batch request itself failed, as
    /// <see cref="ExecuteAsync"/> throws it.</exception>
    /// <exception cref="BatchOperationException">An operation did not succeed, and the response carries no single error
    /// to throw: it could not be read, or it holds more than one error, which Dataverse does not send without
    /// continue-on-error.</exception>
    /// <exception cref="InvalidOperationException"><see cref="ContinueOnError"/> is on, or the batch holds a conditional
    /// GET (<c>If-None-Match</c>) beside other operations, which needs it: such a batch can have several failures, so call
    /// <see cref="ExecuteAsync"/> and read each result. Nothing is sent and the builder can still be executed. Also thrown
    /// for every reason <see cref="ExecuteAsync"/> gives.</exception>
    public async Task<BatchResult> ExecuteOrThrowAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        if (_continueOnError)
            throw new InvalidOperationException(
                "ExecuteOrThrowAsync() throws the one error of a batch that stops at its first failure, and ContinueOnError() " +
                "is on, so several operations can fail and later ones still run. Call ExecuteAsync() and read each result, " +
                "or call ThrowIfAnyFailed() on it to throw every error.");

        if (HasConditionalGet() && CountOperations() > 1)
            throw new InvalidOperationException(
                "ExecuteOrThrowAsync() cannot send a conditional GET (If-None-Match) beside other operations: that needs " +
                "ContinueOnError(), with which several operations can fail. Call ContinueOnError().ExecuteAsync() and read " +
                "each result.");

        var result = await ExecuteAsync(ct).ConfigureAwait(false);
        if (result.AllSucceeded)
            return result;

        // One error: the rejected operation's DataverseException, built from its part of the response (not always what
        // the request does on its own: a batched delete of a missing record fails, where DeleteAsync completes). None
        // (an unreadable response) or several (a response Dataverse does not send without continue-on-error): the
        // aggregate, so no error is dropped.
        var failure = new BatchOperationException(result);
        throw failure.InnerExceptions.Count == 1 ? failure.InnerExceptions[0] : failure;
    }

    // Every operation, counting those inside changesets: the number Dataverse limits a batch to.
    private int CountOperations() => _items.Sum(item => item is ChangeSet changeSet ? changeSet.Requests.Count : 1);

    // Whether a top-level GET carries If-None-Match, which Dataverse answers 304 when the record is unchanged.
    private bool HasConditionalGet() => _items.Any(item => item is StandaloneItem { Request.Headers: { } headers }
        && headers.Keys.Any(name => name.Equals("If-None-Match", StringComparison.OrdinalIgnoreCase)));

    private static JsonNode SerializeEntity<T>(T entity, params DataverseOperation[] operations) where T : class
        => EntityPayload.Serialize(entity, operations);

    private static string InferEntitySet<T>()
    {
        return ODataPropertyNameCache.GetEntitySetName<T>();
    }

    // Reconciles the response with the structural layout of the batch: the response's top-level items are matched to
    // the batch's changesets and GETs in order, so a part that is missing or unreadable inside one item cannot move
    // another operation's response onto it (#159). Every queued operation gets exactly one result, in batch order.
    //
    // A transactional changeset is atomic: on success Dataverse returns one response part per operation; on failure
    // it returns a SINGLE error part tagged with the failing Content-ID, and every other operation in that changeset
    // is rolled back.
    private static List<BatchOperationResult> ReconcileResults(
        IReadOnlyList<BatchGroup> layout,
        List<List<BatchOperationResult>> items)
    {
        var reconciled = new List<BatchOperationResult>();

        for (var g = 0; g < layout.Count; g++)
        {
            var group = layout[g];
            var parts = g < items.Count ? items[g] : [];

            if (!group.IsChangeSet)
            {
                // A GET's part has no Content-ID of its own; its position identifies it.
                reconciled.Add(parts.Count > 0 ? WithContentId(parts[0], group.ContentIds[0]) : NotExecuted(group.ContentIds[0]));
            }
            else if (parts.Find(p => p.Outcome == BatchOperationOutcome.Failed) is { } error)
            {
                ReconcileFailedChangeSet(group, error, reconciled);
            }
            else
            {
                ReconcileChangeSet(group, parts, reconciled);
            }
        }

        return reconciled;
    }

    private static void ReconcileFailedChangeSet(BatchGroup group, BatchOperationResult error, List<BatchOperationResult> reconciled)
    {
        var culpritKnown = group.ContentIds.Contains(error.ContentId);

        foreach (var opId in group.ContentIds)
        {
            if (culpritKnown && opId == error.ContentId)
            {
                reconciled.Add(error);
            }
            else if (culpritKnown)
            {
                // Sibling operation that never took effect due to the changeset rollback.
                reconciled.Add(new BatchOperationResult(
                    opId,
                    HttpStatusCode.FailedDependency,
                    string.Empty,
                    entityId: null,
                    location: null,
                    outcome: BatchOperationOutcome.RolledBack));
            }
            else
            {
                // The error names no operation of this changeset, which Dataverse does not do (see
                // BatchResponseParser). Nothing says which operation failed, so none is singled out: every operation
                // reports the changeset's error.
                reconciled.Add(new BatchOperationResult(
                    opId,
                    error.StatusCode,
                    error.Body,
                    entityId: null,
                    location: null,
                    outcome: BatchOperationOutcome.ChangesetFailed) { RequestId = error.RequestId, Headers = error.Headers });
            }
        }
    }

    // A changeset without an error part: one response part per operation. Parts that carry this changeset's
    // Content-IDs are matched by ID, in any order; otherwise (the headers are missing) they are matched in order.
    // An operation without a part is reported as not executed.
    private static void ReconcileChangeSet(BatchGroup group, List<BatchOperationResult> parts, List<BatchOperationResult> reconciled)
    {
        var byId = parts.Count > 0
                   && parts.All(p => group.ContentIds.Contains(p.ContentId))
                   && parts.Select(p => p.ContentId).Distinct().Count() == parts.Count
            ? parts.ToDictionary(p => p.ContentId)
            : null;

        for (var i = 0; i < group.ContentIds.Count; i++)
        {
            var opId = group.ContentIds[i];
            if (byId != null)
                reconciled.Add(byId.TryGetValue(opId, out var part) ? part : NotExecuted(opId));
            else
                reconciled.Add(i < parts.Count ? WithContentId(parts[i], opId) : NotExecuted(opId));
        }
    }

    // The result for an operation that has no response part: the batch stopped at an earlier failure
    // (without continue-on-error), or the response could not be parsed. It is reported as a failure so
    // that a missing result never counts as a success.
    private static BatchOperationResult NotExecuted(int contentId)
        => new(
            contentId,
            HttpStatusCode.FailedDependency,
            "No response was returned for this operation: the batch stopped at an earlier failure, or the response could not be parsed.",
            outcome: BatchOperationOutcome.NotExecuted);

    // Returns the result under the Content-ID the batch's layout gives its operation, for a part that has none (0)
    // or is matched by position.
    private static BatchOperationResult WithContentId(BatchOperationResult result, int contentId)
    {
        if (result.ContentId == contentId)
            return result;

        return new BatchOperationResult(
            contentId,
            result.StatusCode,
            result.Body,
            result.EntityId,
            result.Location,
            result.Outcome) { RequestId = result.RequestId, Headers = result.Headers };
    }

    internal sealed record BatchRequest(HttpMethod Method, string RelativeUrl, JsonNode? Payload, int ContentId, IReadOnlyDictionary<string, string>? Headers = null);

    // A batch is an ordered sequence of items: either a transactional changeset
    // (a group of write operations) or a single standalone GET operation.
    internal abstract record BatchItem;

    // A transactional changeset containing one or more write operations that
    // succeed or fail together. Each changeset has its own multipart boundary.
    internal sealed record ChangeSet(string Boundary) : BatchItem
    {
        public List<BatchRequest> Requests { get; } = [];
    }

    // A single GET operation emitted at the top level of the batch (outside any changeset).
    internal sealed record StandaloneItem(BatchRequest Request) : BatchItem;

    // Captures the structural layout of an emitted batch: the Content-IDs in a group and whether
    // the group is a transactional changeset (members roll back together) or a standalone GET.
    private sealed record BatchGroup(IReadOnlyList<int> ContentIds, bool IsChangeSet);
}