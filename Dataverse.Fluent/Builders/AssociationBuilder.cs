using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for associating and disassociating entities via Dataverse Web API $ref operations.
/// Supports both collection-valued (N:N, 1:N) and single-valued navigation properties,
/// with primary key and alternate key addressing for both source and target entities.
/// </summary>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="AssociateAsync"/>, <see cref="DisassociateAsync"/>) mark the builder as consumed
/// when they send the request; subsequent calls will throw <see cref="InvalidOperationException"/>. A call that fails
/// validation sends nothing and leaves the builder usable.
/// </remarks>
public sealed class AssociationBuilder
{
    private readonly IDataverseTransport _client;
    private string? _sourceEntitySet;
    private string? _sourceKeySegment;
    private string? _navigationProperty;
    private string? _targetEntitySet;
    // The target's key predicate, formatted where it is written: in the JSON body of an associate, in the URL path of a
    // disassociate.
    private Func<KeyPlacement, string>? _targetKey;
    private bool _isSingleValued;
    private SingleUseGuard _guard;

    internal AssociationBuilder(IDataverseTransport client)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
    }

    // ───────────────────────── Source entity ─────────────────────────

    /// <summary>
    /// Specifies the source entity by type and primary key ID.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type (used to infer entity set name).</typeparam>
    /// <param name="id">The primary key ID of the source entity.</param>
    public AssociationBuilder From<TSource>(Guid id)
    {
        _sourceEntitySet = InferEntitySet<TSource>();
        _sourceKeySegment = id.ToString();
        return this;
    }

    /// <summary>
    /// Specifies the source entity by explicit entity set name and primary key ID.
    /// </summary>
    /// <param name="entitySet">The entity set name (e.g., "accounts").</param>
    /// <param name="id">The primary key ID of the source entity.</param>
    public AssociationBuilder From(string entitySet, Guid id)
    {
        _sourceEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _sourceKeySegment = id.ToString();
        return this;
    }

    /// <summary>
    /// Specifies the source entity by type and a single alternate key.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type.</typeparam>
    /// <param name="keyName">The alternate key attribute name.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder From<TSource>(string keyName, object keyValue)
    {
        _sourceEntitySet = InferEntitySet<TSource>();
        _sourceKeySegment = FormatAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Specifies the source entity by type and a strongly-typed alternate key expression.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type.</typeparam>
    /// <typeparam name="TKey">The alternate key property type.</typeparam>
    /// <param name="keyExpression">Expression pointing to the alternate key property.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder From<TSource, TKey>(Expression<Func<TSource, TKey>> keyExpression, TKey keyValue)
    {
        ArgumentNullException.ThrowIfNull(keyExpression);

        _sourceEntitySet = InferEntitySet<TSource>();
        var keyName = GetJsonPropertyName(keyExpression);
        _sourceKeySegment = FormatAlternateKey(keyName, keyValue!);
        return this;
    }

    /// <summary>
    /// Specifies the source entity by type and composite alternate keys.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type.</typeparam>
    /// <param name="alternateKeys">Dictionary of alternate key names and values.</param>
    public AssociationBuilder From<TSource>(Dictionary<string, object> alternateKeys)
    {
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));

        _sourceEntitySet = InferEntitySet<TSource>();
        _sourceKeySegment = FormatCompositeKey(alternateKeys);
        return this;
    }

    /// <summary>
    /// Specifies the source entity by explicit entity set name and a single alternate key.
    /// </summary>
    /// <param name="entitySet">The entity set name.</param>
    /// <param name="keyName">The alternate key attribute name.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder From(string entitySet, string keyName, object keyValue)
    {
        _sourceEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _sourceKeySegment = FormatAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Specifies the source entity by explicit entity set name and composite alternate keys.
    /// </summary>
    /// <param name="entitySet">The entity set name.</param>
    /// <param name="alternateKeys">Dictionary of alternate key names and values.</param>
    public AssociationBuilder From(string entitySet, Dictionary<string, object> alternateKeys)
    {
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));

        _sourceEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _sourceKeySegment = FormatCompositeKey(alternateKeys);
        return this;
    }

    // ───────────────────────── Navigation property ─────────────────────────

    /// <summary>
    /// Specifies the collection-valued navigation property for the relationship (N:N or 1:N).
    /// </summary>
    /// <param name="navigationProperty">The schema name of the navigation property.</param>
    public AssociationBuilder Via(string navigationProperty)
    {
        if (string.IsNullOrWhiteSpace(navigationProperty))
            throw new ArgumentException("Navigation property cannot be null or whitespace.", nameof(navigationProperty));

        _navigationProperty = navigationProperty;
        _isSingleValued = false;
        return this;
    }

    /// <summary>
    /// Specifies a single-valued navigation property for the relationship.
    /// Use this for single-valued lookups (e.g., setting or clearing a lookup field).
    /// </summary>
    /// <param name="navigationProperty">The schema name of the single-valued navigation property.</param>
    public AssociationBuilder ViaSingleValued(string navigationProperty)
    {
        if (string.IsNullOrWhiteSpace(navigationProperty))
            throw new ArgumentException("Navigation property cannot be null or whitespace.", nameof(navigationProperty));

        _navigationProperty = navigationProperty;
        _isSingleValued = true;
        return this;
    }

    /// <summary>
    /// Specifies the relationship by a navigation property of the source model, such as <c>a =&gt; a.Contacts</c>.
    /// The name of the relationship is the one the property is mapped to. A property that holds a single record is
    /// treated as single-valued, as with <see cref="ViaSingleValued(string)"/>.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type that declares the navigation property.</typeparam>
    /// <param name="navigation">The navigation property.</param>
    /// <exception cref="ArgumentException">The property is not a navigation property of <typeparamref name="TSource"/>.</exception>
    public AssociationBuilder Via<TSource>(Expression<Func<TSource, object?>> navigation)
    {
        var (name, isCollection) = NavigationPropertyReader.Read<TSource>(navigation);
        return isCollection ? Via(name) : ViaSingleValued(name);
    }

    // ───────────────────────── Target entity ─────────────────────────

    /// <summary>
    /// Specifies the target entity by type and primary key ID.
    /// </summary>
    /// <typeparam name="TTarget">The target entity POCO type (used to infer entity set name).</typeparam>
    /// <param name="id">The primary key ID of the target entity.</param>
    public AssociationBuilder To<TTarget>(Guid id)
    {
        _targetEntitySet = InferEntitySet<TTarget>();
        _targetKey = _ => id.ToString();
        return this;
    }

    /// <summary>
    /// Specifies the target entity by explicit entity set name and primary key ID.
    /// </summary>
    /// <param name="entitySet">The entity set name (e.g., "contacts").</param>
    /// <param name="id">The primary key ID of the target entity.</param>
    public AssociationBuilder To(string entitySet, Guid id)
    {
        _targetEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _targetKey = _ => id.ToString();
        return this;
    }

    /// <summary>
    /// Specifies the target entity by type and a single alternate key.
    /// </summary>
    /// <typeparam name="TTarget">The target entity POCO type.</typeparam>
    /// <param name="keyName">The alternate key attribute name.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder To<TTarget>(string keyName, object keyValue)
    {
        _targetEntitySet = InferEntitySet<TTarget>();
        _targetKey = TargetAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Specifies the target entity by type and a strongly-typed alternate key expression.
    /// </summary>
    /// <typeparam name="TTarget">The target entity POCO type.</typeparam>
    /// <typeparam name="TKey">The alternate key property type.</typeparam>
    /// <param name="keyExpression">Expression pointing to the alternate key property.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder To<TTarget, TKey>(Expression<Func<TTarget, TKey>> keyExpression, TKey keyValue)
    {
        ArgumentNullException.ThrowIfNull(keyExpression);

        _targetEntitySet = InferEntitySet<TTarget>();
        var keyName = GetJsonPropertyName(keyExpression);
        _targetKey = TargetAlternateKey(keyName, keyValue!);
        return this;
    }

    /// <summary>
    /// Specifies the target entity by type and composite alternate keys.
    /// </summary>
    /// <typeparam name="TTarget">The target entity POCO type.</typeparam>
    /// <param name="alternateKeys">Dictionary of alternate key names and values.</param>
    public AssociationBuilder To<TTarget>(Dictionary<string, object> alternateKeys)
    {
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));

        _targetEntitySet = InferEntitySet<TTarget>();
        _targetKey = TargetCompositeKey(alternateKeys);
        return this;
    }

    /// <summary>
    /// Specifies the target entity by explicit entity set name and a single alternate key.
    /// </summary>
    /// <param name="entitySet">The entity set name.</param>
    /// <param name="keyName">The alternate key attribute name.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder To(string entitySet, string keyName, object keyValue)
    {
        _targetEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _targetKey = TargetAlternateKey(keyName, keyValue);
        return this;
    }

    /// <summary>
    /// Specifies the target entity by explicit entity set name and composite alternate keys.
    /// </summary>
    /// <param name="entitySet">The entity set name.</param>
    /// <param name="alternateKeys">Dictionary of alternate key names and values.</param>
    public AssociationBuilder To(string entitySet, Dictionary<string, object> alternateKeys)
    {
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));

        _targetEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _targetKey = TargetCompositeKey(alternateKeys);
        return this;
    }

    // ───────────────────────── Execute ─────────────────────────

    /// <summary>
    /// Executes the associate operation.
    /// POST {sourceEntitySet}({sourceKey})/{navigationProperty}/$ref
    /// with body {"@odata.id": "{baseUrl}/{targetEntitySet}({targetKey})"}
    /// </summary>
    /// <remarks>
    /// <para>
    /// POST is sent for a single-valued navigation property as well as a collection-valued one: Dataverse sets the lookup
    /// with either POST or PUT (checked 2026-12-02).
    /// </para>
    /// <para>
    /// A target given by alternate key is written into the JSON body, which Dataverse does not URL-decode, so its value
    /// is sent as is (checked 2026-12-02). Dataverse cannot find a target by a key containing <c>/</c>, <c>\</c>,
    /// <c>#</c> or <c>?</c> there, encoded or not.
    /// </para>
    /// </remarks>
    /// <exception cref="ArgumentException">The target's alternate key value contains <c>/</c>, <c>\</c>, <c>#</c> or
    /// <c>?</c>. Give the target by its ID instead.</exception>
    public async Task AssociateAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        ValidateState();

        var url = BuildRefUrl();
        var payload = new JsonObject
        {
            ["@odata.id"] = $"{_client.BaseUrl}/{_targetEntitySet}({_targetKey!(KeyPlacement.JsonBody)})"
        };

        _guard.Use();
        await RequestSender.ExecuteJsonAsync(_client, HttpMethod.Post, url, payload, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the disassociate operation for a collection-valued navigation property.
    /// DELETE {sourceEntitySet}({sourceKey})/{navigationProperty}({targetKey})/$ref
    /// </summary>
    public async Task DisassociateAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        ValidateState();

        string url;
        if (_isSingleValued)
        {
            // Single-valued: DELETE {source}/{navProp}/$ref
            url = $"{_sourceEntitySet}({_sourceKeySegment})/{_navigationProperty}/$ref";
        }
        else
        {
            // Collection-valued: DELETE {source}/{navProp}({targetKey})/$ref
            url = $"{_sourceEntitySet}({_sourceKeySegment})/{_navigationProperty}({_targetKey!(KeyPlacement.UrlPath)})/$ref";
        }

        _guard.Use();
        await RequestSender.ExecuteJsonAsync(_client, HttpMethod.Delete, url, null, null, ct).ConfigureAwait(false);
    }

    // ───────────────────────── Private helpers ─────────────────────────

    private string BuildRefUrl()
    {
        return $"{_sourceEntitySet}({_sourceKeySegment})/{_navigationProperty}/$ref";
    }

    private void ValidateState()
    {
        if (string.IsNullOrWhiteSpace(_sourceEntitySet) || string.IsNullOrWhiteSpace(_sourceKeySegment))
            throw new InvalidOperationException("Source entity must be specified. Call From() before executing.");
        if (string.IsNullOrWhiteSpace(_navigationProperty))
            throw new InvalidOperationException("Navigation property must be specified. Call Via() or ViaSingleValued() before executing.");
        if (string.IsNullOrWhiteSpace(_targetEntitySet) || _targetKey is null)
            throw new InvalidOperationException("Target entity must be specified. Call To() before executing.");
    }

    private static string InferEntitySet<T>()
    {
        return ODataPropertyNameCache.GetEntitySetName<T>();
    }

    private static string ValidateEntitySet(string entitySet, string paramName)
    {
        if (string.IsNullOrWhiteSpace(entitySet))
            throw new ArgumentException("Entity set name cannot be null or whitespace.", paramName);
        return entitySet;
    }

    private static string FormatAlternateKey(string keyName, object keyValue)
    {
        if (string.IsNullOrWhiteSpace(keyName))
            throw new ArgumentException("Key name cannot be null or whitespace.", nameof(keyName));

        return AlternateKeyFormatter.FormatKeyValue(keyName, keyValue);
    }

    private static string FormatCompositeKey(Dictionary<string, object> alternateKeys)
    {
        return AlternateKeyFormatter.FormatCompositeKey(alternateKeys);
    }

    // The target's key is checked now, as the source's is, and formatted when the request is built. A value Dataverse
    // cannot read in a JSON body (# or ?) is rejected by the associate.
    private static Func<KeyPlacement, string> TargetAlternateKey(string keyName, object keyValue)
    {
        FormatAlternateKey(keyName, keyValue);
        return placement => AlternateKeyFormatter.FormatKeyValue(keyName, keyValue, placement);
    }

    private static Func<KeyPlacement, string> TargetCompositeKey(Dictionary<string, object> alternateKeys)
    {
        // A copy, so a dictionary changed after To() does not change the request.
        var keys = alternateKeys.ToArray();
        AlternateKeyFormatter.FormatCompositeKey(keys);
        return placement => AlternateKeyFormatter.FormatCompositeKey(keys, placement);
    }

    // The name payloads use for the property, as everywhere else a property is named by a selector.
    private static string GetJsonPropertyName<TSource, TProperty>(Expression<Func<TSource, TProperty>> propertyExpression)
        => MemberPathExtractor.GetPropertyName(propertyExpression);
}
