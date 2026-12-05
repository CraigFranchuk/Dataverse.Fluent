using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent;

/// <summary>
/// The fluent layer of the client: entry points for queries, CRUD, batches, actions, functions and FetchXML.
/// Requests are sent through <see cref="Transport"/>.
/// </summary>
/// <remarks>
/// <para>
/// Higher-level libraries (e.g., Dynamics 365 Sales) compose this interface. To unit test code that uses
/// the fluent API, fake <see cref="IDataverseTransport"/> and wrap it with
/// <see cref="DataverseClient(IDataverseTransport)"/>; the builders then run unchanged against the fake.
/// </para>
/// <para>
/// Every entry point is a member of this interface, so an implementation that wraps another client sees every builder
/// that is created through it.
/// </para>
/// </remarks>
public interface IDataverseClient
{
    /// <summary>
    /// The transport the builders send requests through. Use it to call the Web API directly
    /// (<c>client.Transport.ExecuteRequestAsync(...)</c>) when no builder covers a request.
    /// </summary>
    IDataverseTransport Transport { get; }

    /// <summary>
    /// How this client maps POCO types to Dataverse: <c>client.Mappings.For&lt;Account&gt;()</c> describes the table,
    /// entity set and columns the client reads and writes for the type. Nothing is read from the environment.
    /// </summary>
    /// <remarks>
    /// Every client in the process maps a type the same way, by its attributes and the resolvers registered with
    /// <see cref="DataverseTypeMapping"/>, and the default implementation returns those mappings. A later version
    /// gives each client its own resolvers; code that reads mappings from the client does not change then.
    /// </remarks>
    DataverseMappings Mappings => DataverseTypeMapping.Mappings;

    /// <summary>
    /// Creates a fluent query builder for RetrieveMultiple operations.
    /// </summary>
    QueryBuilder<T> Query<T>(string? entitySet = null);

    /// <summary>
    /// Creates a fluent builder for server-side aggregations using the OData <c>$apply</c> query option
    /// (groupby, sum, average, min, max, countdistinct, count).
    /// </summary>
    AggregateBuilder<T> Aggregate<T>(string? entitySet = null);

    /// <summary>
    /// Creates a fluent entity builder for single-entity CRUD operations.
    /// </summary>
    EntityBuilder<T> Entity<T>(Guid? id = null, string? entitySet = null);

    /// <summary>
    /// Creates a fluent batch builder for multi-operation requests.
    /// </summary>
    BatchBuilder Batch(Guid? batchId = null);

    /// <summary>
    /// Creates a fluent annotation (note/attachment) builder.
    /// </summary>
    AnnotationBuilder Annotation(Guid? annotationId = null);

    /// <summary>
    /// Creates a fluent builder for delta (change tracking) queries.
    /// </summary>
    DeltaBuilder<T> Delta<T>(string? entitySet = null);

    /// <summary>
    /// Creates a fluent builder for executing an unbound action.
    /// </summary>
    ActionBuilder<TRequest, TResponse> Action<TRequest, TResponse>(string actionName)
        where TRequest : class;

    /// <summary>
    /// Creates a fluent builder for executing an unbound function.
    /// </summary>
    FunctionBuilder<TResponse> Function<TResponse>(string functionName);

    /// <summary>
    /// Creates a fluent builder for executing bound actions and functions on a specific entity.
    /// </summary>
    EntityFluentBuilder<T> ForEntity<T>(Guid entityId, string? entitySet = null);

    /// <summary>
    /// Creates a fluent FetchXML builder for constructing strongly-typed FetchXML queries.
    /// </summary>
    FetchBuilder<T> FetchBuilder<T>(string? entityLogicalName = null, FetchXmlOptions? options = null);

    /// <summary>
    /// Executes a raw FetchXML query and returns strongly-typed results.
    /// </summary>
    FetchQueryExecutor<T> Fetch<T>(string fetchXml, FetchXmlOptions? options = null);

    /// <summary>
    /// Creates a fluent builder for deep insert operations.
    /// </summary>
    DeepInsertBuilder<T> DeepInsert<T>(T parentEntity, string? entitySet = null);

    /// <summary>
    /// Creates a fluent builder for associating or disassociating entities via navigation properties.
    /// </summary>
    AssociationBuilder Associate();

    /// <summary>
    /// Creates a fluent builder for executing an unbound action that returns nothing.
    /// </summary>
    /// <typeparam name="TRequest">The request POCO type containing action parameters.</typeparam>
    /// <param name="actionName">The logical name of the action.</param>
    /// <example>
    /// <code>
    /// await client.Action&lt;WinOpportunityRequest&gt;("WinOpportunity").WithRequest(request).ExecuteAsync();
    /// </code>
    /// </example>
    ActionBuilder<TRequest> Action<TRequest>(string actionName)
        where TRequest : class;

    /// <summary>
    /// Creates a fluent builder for executing an unbound action whose parameters are given by name, without a
    /// request class.
    /// </summary>
    /// <param name="actionName">The logical name of the action.</param>
    /// <example>
    /// <code>
    /// await client.Action("new_Recalculate").WithParameter("Mode", 2).ExecuteAsync();
    /// var score = await client.Action("new_Score").WithParameter("Mode", 2).ExecuteAsync&lt;ScoreResult&gt;();
    /// </code>
    /// </example>
    ActionBuilder Action(string actionName);

    /// <summary>
    /// Creates a builder that writes many records of one table with the bulk operation messages
    /// (<c>CreateMultiple</c>, <c>UpdateMultiple</c>, <c>UpsertMultiple</c>), in chunks and optionally in parallel.
    /// Options set with <see cref="WithOptions(DataverseRequestOptions)"/>, such as bypassing custom business logic,
    /// apply to every chunk.
    /// </summary>
    /// <typeparam name="T">The POCO type of the table.</typeparam>
    /// <param name="entitySet">The entity set name; inferred from <typeparamref name="T"/> when omitted.</param>
    /// <param name="entityLogicalName">The table's logical name, sent as each record's <c>@odata.type</c>; resolved from
    /// <see cref="DataverseEntityAttribute"/> or a name resolver, or the lowercase type name, when omitted.</param>
    /// <example>
    /// <code>
    /// var result = await client.Bulk&lt;Account&gt;().ChunkSize(500).CreateAsync(accounts);
    /// result.ThrowIfAnyFailed();
    /// </code>
    /// </example>
    BulkBuilder<T> Bulk<T>(string? entitySet = null, string? entityLogicalName = null)
        where T : class;

    /// <summary>
    /// Returns a client that sends exactly the headers of <paramref name="options"/> with every request, for example to
    /// bypass custom business logic during a data load or to impersonate another user. To add to the options this
    /// client already sends, or to turn one off, use <see cref="WithOptions(Action{DataverseRequestOptions})"/>.
    /// </summary>
    /// <param name="options">The options. They are read once: changing them afterwards does not affect the returned client.</param>
    /// <returns>
    /// A client over the same transport, or this client when that changes nothing. It is cheap to create, needs no
    /// disposal, and must not be used after this client is disposed.
    /// </returns>
    /// <remarks>
    /// <para>
    /// The headers apply to every request the returned client sends, including each operation of a batch: they are sent
    /// on the <c>$batch</c> request and in each operation, since Dataverse reads impersonation from the one and the
    /// other options from the other. A header that a request sets itself takes precedence, except that <c>Prefer</c>
    /// values are joined, preference by preference.
    /// </para>
    /// <para>
    /// On a client returned by <c>WithOptions</c>, the options replace the ones it sends: an option left unset in
    /// <paramref name="options"/> is not sent, impersonation included. Options set on a client behind a transport of your
    /// own cannot be seen, so they cannot be replaced; the new headers are sent over them.
    /// </para>
    /// <para>
    /// The default implementation returns a <see cref="DataverseClient"/> over <see cref="Transport"/>, wrapped to add
    /// the headers. An implementation that wraps another client, to record or restrict what it does, overrides this
    /// method to return itself around the result, so that its behaviour applies to the returned client too.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The options are invalid, for example a header that cannot be sent.</exception>
    /// <exception cref="InvalidOperationException">The client has no <see cref="Transport"/>, as a mock of this
    /// interface does not.</exception>
    IDataverseClient WithOptions(DataverseRequestOptions options)
        => DataverseClient.WithOptions(this, options);

    /// <summary>
    /// Returns a client whose options are this client's, changed by <paramref name="configure"/>, and sends their
    /// headers with every request. See <see cref="WithOptions(DataverseRequestOptions)"/>, which this calls.
    /// </summary>
    /// <param name="configure">Changes the options. It receives a copy of the options this client sends, so it can add to
    /// them, change them, or turn them off (<c>o.CallerObjectId = null</c> stops impersonating); on a client without
    /// options the copy is empty.</param>
    /// <returns>A client over the same transport, or this client when that changes nothing.</returns>
    /// <exception cref="ArgumentException">The options are invalid, for example a header that cannot be sent.</exception>
    /// <example>
    /// <code>
    /// var loader = client.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync);
    /// await loader.Batch().AddCreate(account).AddCreate(contact).ExecuteAsync();
    ///
    /// // The same bypass, acting as another user; then without the bypass.
    /// var loaderAsUser = loader.WithOptions(o => o.CallerObjectId = userObjectId);
    /// var asUser = loaderAsUser.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.None);
    /// </code>
    /// </example>
    IDataverseClient WithOptions(Action<DataverseRequestOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        var options = RequestOptionsTransport.CurrentOptions(Transport);
        configure(options);
        return WithOptions(options);
    }
}
