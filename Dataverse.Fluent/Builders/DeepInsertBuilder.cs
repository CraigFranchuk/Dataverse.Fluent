using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for deep insert operations (creating parent entity with nested child entities).
/// Leverages Dataverse Web API deep insert capabilities to create related entities in a single request.
/// </summary>
/// <typeparam name="T">The POCO type for the parent entity.</typeparam>
/// <remarks>
/// <para>
/// The related records are those given with <c>WithRelated</c> and those the records' navigation properties hold, such
/// as <c>parent.Contacts</c> or a contact's <c>Tasks</c>, at any depth. Records for one collection-valued navigation
/// property add up, from the record and from any number of <c>WithRelated</c> calls. A single-valued one takes one
/// record. Properties marked <see cref="DataverseReadOnlyAttribute"/> for Create are left out of every record.
/// </para>
/// <para>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="ExecuteAsync"/>) mark the builder as consumed; subsequent calls will throw
/// <see cref="InvalidOperationException"/>.
/// </para>
/// </remarks>
public sealed class DeepInsertBuilder<T>
{
    private readonly IDataverseTransport _client;
    private readonly string _entitySet;
    private readonly T _parentEntity;
    private readonly JsonObject _payload;
    private readonly HashSet<string> _prefer = new(StringComparer.OrdinalIgnoreCase);
    private SingleUseGuard _guard;

    internal DeepInsertBuilder(IDataverseTransport client, T parentEntity, string? entitySet = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _parentEntity = parentEntity ?? throw new ArgumentNullException(nameof(parentEntity));

        _entitySet = entitySet ?? ODataPropertyNameCache.GetEntitySetName<T>();

        // The parent as for a create, with the related records its navigation properties hold.
        _payload = DeepInsertPayload.Serialize(_parentEntity, typeof(T));
    }

    /// <summary>
    /// Adds a collection of related entities for a 1:N relationship. They are added to any records already given for
    /// it, by an earlier call or by the parent's navigation property. Related records they hold are created too.
    /// </summary>
    /// <exception cref="ArgumentException">The relationship was given a single record, or the parent binds it to an
    /// existing record with a lookup; or a related record holds the parent.</exception>
    public DeepInsertBuilder<T> WithRelated<TRelated>(IEnumerable<TRelated> relatedEntities, string relationshipName)
        where TRelated : class
    {
        ArgumentNullException.ThrowIfNull(relatedEntities);
        if (string.IsNullOrWhiteSpace(relationshipName))
            throw new ArgumentException("Relationship name cannot be null or whitespace.", nameof(relationshipName));

        DeepInsertPayload.AddRelated(_payload, _parentEntity!, relationshipName, relatedEntities);
        return this;
    }

    /// <summary>
    /// Adds a single related entity for a single-valued navigation property. Related records it holds are created too.
    /// </summary>
    /// <remarks>
    /// A <c>List&lt;T&gt;</c> or <c>T[]</c> binds to this overload (an exact type match beats the conversion to
    /// <c>IEnumerable&lt;T&gt;</c>), and is added as a collection.
    /// </remarks>
    /// <exception cref="ArgumentException">The relationship was already given a record or a collection, or the parent
    /// binds it to an existing record with a lookup; or the related record holds the parent.</exception>
    public DeepInsertBuilder<T> WithRelated<TRelated>(TRelated relatedEntity, string relationshipName)
        where TRelated : class
    {
        ArgumentNullException.ThrowIfNull(relatedEntity);
        if (string.IsNullOrWhiteSpace(relationshipName))
            throw new ArgumentException("Relationship name cannot be null or whitespace.", nameof(relationshipName));

        DeepInsertPayload.AddRelated(_payload, _parentEntity!, relationshipName, relatedEntity);
        return this;
    }

    /// <summary>
    /// Adds related entities for a collection-valued navigation property of the model, such as
    /// <c>x =&gt; x.Contacts</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>.</exception>
    public DeepInsertBuilder<T> WithRelated<TRelated>(Expression<Func<T, IEnumerable<TRelated>?>> navigation, IEnumerable<TRelated> relatedEntities)
        where TRelated : class
        => WithRelated(relatedEntities, NavigationPropertyReader.Read<T>(navigation).Name);

    /// <summary>
    /// Adds a related entity for a single-valued navigation property of the model, such as
    /// <c>x =&gt; x.PrimaryContact</c>. The name of the relationship is the one the property is mapped to.
    /// </summary>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="T"/>.</exception>
    public DeepInsertBuilder<T> WithRelated<TRelated>(Expression<Func<T, TRelated?>> navigation, TRelated relatedEntity)
        where TRelated : class
        => WithRelated(relatedEntity, NavigationPropertyReader.Read<T>(navigation).Name);

    /// <summary>
    /// Requests the full entity representation in the response.
    /// </summary>
    public DeepInsertBuilder<T> ReturnRepresentation(bool returnIt = true)
    {
        if (returnIt)
        {
            _prefer.Add("return=representation");
        }
        else
        {
            _prefer.Remove("return=representation");
        }
        return this;
    }

    /// <summary>
    /// Adds a custom Prefer header. An <c>odata.include-annotations</c> value is merged with the annotations the library
    /// requests.
    /// </summary>
    /// <exception cref="ArgumentException"><paramref name="preferValue"/> is blank, or sets <c>return</c>: use
    /// <see cref="ReturnRepresentation(bool)"/>.</exception>
    public DeepInsertBuilder<T> WithPrefer(string preferValue)
    {
        PreferHeader.Validate(preferValue, "ReturnRepresentation()");
        _prefer.Add(preferValue);
        return this;
    }

    /// <summary>
    /// Executes the deep insert operation.
    /// </summary>
    /// <returns>
    /// The new parent record's ID (from the <c>OData-EntityId</c> header) and, when
    /// <see cref="ReturnRepresentation(bool)"/> was requested, the created parent. Dataverse omits the header
    /// when a representation is returned, so read the key from the entity in that case.
    /// </returns>
    public async Task<Models.DataverseCreateResult<T>> ExecuteAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();

        var request = new DataverseRequest(HttpMethod.Post, _entitySet) { Payload = _payload.DeepClone().AsObject() };
        if (BuildPreferHeaders() is { } headers)
        {
            foreach (var header in headers)
                request.Headers[header.Key] = header.Value;
        }

        _guard.Use();
        using var response = await RequestSender.SendAsync(_client, request, ct).ConfigureAwait(false);
        var entity = await response.ReadEntityAsync<T>(ct).ConfigureAwait(false);
        return new Models.DataverseCreateResult<T>(response.EntityId, entity, response.EntityUrl);
    }

    private Dictionary<string, string>? BuildPreferHeaders()
    {
        if (_prefer.Count == 0)
            return null;

        // A returned representation is read into T, whose polymorphic lookups need the table annotation.
        var prefer = new List<string>(_prefer);
        if (_prefer.Contains("return=representation") && ODataPaging.IncludeAnnotationsPreference(typeof(T), formattedValues: false) is { } annotations)
            prefer.Add(annotations);

        return new Dictionary<string, string>
        {
            ["Prefer"] = PreferHeader.Join(prefer)
        };
    }
}
