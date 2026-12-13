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
/// <para>
/// <see cref="From{TSource}(Guid)"/> and the other typed <c>From</c> overloads return an
/// <see cref="AssociationBuilder{TSource}"/>, whose <see cref="AssociationBuilder{TSource}.Via(Expression{Func{TSource, object}})"/>
/// takes the relationship from the source's model.
/// </para>
/// <para>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="AssociateAsync"/>, <see cref="DisassociateAsync"/>) mark the builder as consumed
/// when they send the request; subsequent calls will throw <see cref="InvalidOperationException"/>. A call that fails
/// validation sends nothing and leaves the builder usable.
/// </para>
/// </remarks>
public class AssociationBuilder
{
    // Shared by the stages of one operation: the builder From<TSource> returns works on the same request.
    private protected readonly AssociationState _state;

    internal AssociationBuilder(IDataverseTransport client)
        : this(new AssociationState(client ?? throw new ArgumentNullException(nameof(client))))
    {
    }

    private protected AssociationBuilder(AssociationState state)
    {
        _state = state;
    }

    // ───────────────────────── Source entity ─────────────────────────

    /// <summary>
    /// Specifies the source entity by type and primary key ID.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type (used to infer entity set name).</typeparam>
    /// <param name="id">The primary key ID of the source entity.</param>
    public AssociationBuilder<TSource> From<TSource>(Guid id)
    {
        _state.SourceEntitySet = InferEntitySet<TSource>();
        _state.SourceType = typeof(TSource);
        _state.SourceKeySegment = RecordId.ThrowIfEmpty(id, nameof(id)).ToString();
        return new AssociationBuilder<TSource>(_state);
    }

    /// <summary>
    /// Specifies the source entity by explicit entity set name and primary key ID.
    /// </summary>
    /// <param name="entitySet">The entity set name (e.g., "accounts").</param>
    /// <param name="id">The primary key ID of the source entity.</param>
    public AssociationBuilder From(string entitySet, Guid id)
    {
        _state.SourceEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _state.SourceType = null;
        _state.SourceKeySegment = RecordId.ThrowIfEmpty(id, nameof(id)).ToString();
        return this;
    }

    /// <summary>
    /// Specifies the source entity by type and a single alternate key.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type.</typeparam>
    /// <param name="keyName">The alternate key attribute name.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder<TSource> From<TSource>(string keyName, object keyValue)
    {
        _state.SourceEntitySet = InferEntitySet<TSource>();
        _state.SourceType = typeof(TSource);
        _state.SourceKeySegment = FormatAlternateKey(keyName, keyValue);
        return new AssociationBuilder<TSource>(_state);
    }

    /// <summary>
    /// Specifies the source entity by type and a strongly-typed alternate key expression.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type.</typeparam>
    /// <typeparam name="TKey">The alternate key property type.</typeparam>
    /// <param name="keyExpression">Expression pointing to the alternate key property.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder<TSource> From<TSource, TKey>(Expression<Func<TSource, TKey>> keyExpression, TKey keyValue)
    {
        ArgumentNullException.ThrowIfNull(keyExpression);

        _state.SourceEntitySet = InferEntitySet<TSource>();
        _state.SourceType = typeof(TSource);
        var keyName = GetJsonPropertyName(keyExpression);
        _state.SourceKeySegment = FormatAlternateKey(keyName, keyValue!);
        return new AssociationBuilder<TSource>(_state);
    }

    /// <summary>
    /// Specifies the source entity by type and composite alternate keys.
    /// </summary>
    /// <typeparam name="TSource">The source entity POCO type.</typeparam>
    /// <param name="alternateKeys">Dictionary of alternate key names and values.</param>
    public AssociationBuilder<TSource> From<TSource>(Dictionary<string, object> alternateKeys)
    {
        if (alternateKeys == null || alternateKeys.Count == 0)
            throw new ArgumentException("At least one alternate key must be specified.", nameof(alternateKeys));

        _state.SourceEntitySet = InferEntitySet<TSource>();
        _state.SourceType = typeof(TSource);
        _state.SourceKeySegment = FormatCompositeKey(alternateKeys);
        return new AssociationBuilder<TSource>(_state);
    }

    /// <summary>
    /// Specifies the source entity by explicit entity set name and a single alternate key.
    /// </summary>
    /// <param name="entitySet">The entity set name.</param>
    /// <param name="keyName">The alternate key attribute name.</param>
    /// <param name="keyValue">The alternate key value.</param>
    public AssociationBuilder From(string entitySet, string keyName, object keyValue)
    {
        _state.SourceEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _state.SourceType = null;
        _state.SourceKeySegment = FormatAlternateKey(keyName, keyValue);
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

        _state.SourceEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _state.SourceType = null;
        _state.SourceKeySegment = FormatCompositeKey(alternateKeys);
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

        _state.NavigationProperty = navigationProperty;
        _state.IsSingleValued = false;
        return this;
    }

    /// <summary>
    /// Specifies a single-valued navigation property for the relationship.
    /// Use this for single-valued lookups (e.g., setting or clearing a lookup field). An associate sets the lookup to the
    /// record given with <c>To</c>; a disassociate clears it, whichever record it holds, so it takes no <c>To</c>.
    /// </summary>
    /// <param name="navigationProperty">The schema name of the single-valued navigation property.</param>
    public AssociationBuilder ViaSingleValued(string navigationProperty)
    {
        if (string.IsNullOrWhiteSpace(navigationProperty))
            throw new ArgumentException("Navigation property cannot be null or whitespace.", nameof(navigationProperty));

        _state.NavigationProperty = navigationProperty;
        _state.IsSingleValued = true;
        return this;
    }

    // ───────────────────────── Target entity ─────────────────────────

    /// <summary>
    /// Specifies the target entity by type and primary key ID.
    /// </summary>
    /// <typeparam name="TTarget">The target entity POCO type (used to infer entity set name).</typeparam>
    /// <param name="id">The primary key ID of the target entity.</param>
    public AssociationBuilder To<TTarget>(Guid id)
    {
        _state.TargetEntitySet = InferEntitySet<TTarget>();
        RecordId.ThrowIfEmpty(id, nameof(id));
        _state.TargetKey = _ => id.ToString();
        return this;
    }

    /// <summary>
    /// Specifies the target entity by explicit entity set name and primary key ID.
    /// </summary>
    /// <param name="entitySet">The entity set name (e.g., "contacts").</param>
    /// <param name="id">The primary key ID of the target entity.</param>
    public AssociationBuilder To(string entitySet, Guid id)
    {
        _state.TargetEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        RecordId.ThrowIfEmpty(id, nameof(id));
        _state.TargetKey = _ => id.ToString();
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
        _state.TargetEntitySet = InferEntitySet<TTarget>();
        _state.TargetKey = TargetAlternateKey(keyName, keyValue);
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

        _state.TargetEntitySet = InferEntitySet<TTarget>();
        var keyName = GetJsonPropertyName(keyExpression);
        _state.TargetKey = TargetAlternateKey(keyName, keyValue!);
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

        _state.TargetEntitySet = InferEntitySet<TTarget>();
        _state.TargetKey = TargetCompositeKey(alternateKeys);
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
        _state.TargetEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _state.TargetKey = TargetAlternateKey(keyName, keyValue);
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

        _state.TargetEntitySet = ValidateEntitySet(entitySet, nameof(entitySet));
        _state.TargetKey = TargetCompositeKey(alternateKeys);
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
        _state.Guard.ThrowIfUsed();
        ValidateState();

        var url = BuildRefUrl();
        var payload = new JsonObject
        {
            ["@odata.id"] = $"{_state.Client.BaseUrl}/{_state.TargetEntitySet}({_state.TargetKey!(KeyPlacement.JsonBody)})"
        };

        _state.Guard.Use();
        await RequestSender.ExecuteJsonAsync(_state.Client, HttpMethod.Post, url, payload, null, ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Executes the disassociate operation.
    /// For a collection-valued navigation property: DELETE {sourceEntitySet}({sourceKey})/{navigationProperty}({targetKey})/$ref.
    /// For a single-valued one (<see cref="ViaSingleValued"/>): DELETE {sourceEntitySet}({sourceKey})/{navigationProperty}/$ref,
    /// which clears the lookup whichever record it holds.
    /// </summary>
    /// <exception cref="InvalidOperationException">The source, the relationship, or for a collection-valued one the
    /// target, was not given; or a target was given for a single-valued one, where it would not be checked.</exception>
    public async Task DisassociateAsync(CancellationToken ct = default)
    {
        _state.Guard.ThrowIfUsed();
        ValidateState(requireTarget: !_state.IsSingleValued);
        if (_state.IsSingleValued && _state.TargetKey is not null)
        {
            throw new InvalidOperationException(
                $"A single-valued disassociate clears '{_state.NavigationProperty}' whichever record it holds, so it takes no " +
                "target: the record given with To() would not be checked. Remove To(...).");
        }

        string url;
        if (_state.IsSingleValued)
        {
            // Single-valued: DELETE {source}/{navProp}/$ref
            url = $"{_state.SourceEntitySet}({_state.SourceKeySegment})/{_state.NavigationProperty}/$ref";
        }
        else
        {
            // Collection-valued: DELETE {source}/{navProp}({targetKey})/$ref
            url = $"{_state.SourceEntitySet}({_state.SourceKeySegment})/{_state.NavigationProperty}({_state.TargetKey!(KeyPlacement.UrlPath)})/$ref";
        }

        _state.Guard.Use();
        await RequestSender.ExecuteJsonAsync(_state.Client, HttpMethod.Delete, url, null, null, ct).ConfigureAwait(false);
    }

    // ───────────────────────── Private helpers ─────────────────────────

    private string BuildRefUrl()
    {
        return $"{_state.SourceEntitySet}({_state.SourceKeySegment})/{_state.NavigationProperty}/$ref";
    }

    private void ValidateState(bool requireTarget = true)
    {
        if (string.IsNullOrWhiteSpace(_state.SourceEntitySet) || string.IsNullOrWhiteSpace(_state.SourceKeySegment))
            throw new InvalidOperationException("Source entity must be specified. Call From() before executing.");
        if (string.IsNullOrWhiteSpace(_state.NavigationProperty))
            throw new InvalidOperationException("Navigation property must be specified. Call Via() or ViaSingleValued() before executing.");
        if (requireTarget && (string.IsNullOrWhiteSpace(_state.TargetEntitySet) || _state.TargetKey is null))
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

/// <summary>
/// The <see cref="AssociationBuilder"/> stage after a typed <c>From&lt;TSource&gt;</c>: the relationship can be named by a
/// navigation property of <typeparamref name="TSource"/>, whose type is then known rather than repeated.
/// </summary>
/// <typeparam name="TSource">The source record's model.</typeparam>
public sealed class AssociationBuilder<TSource> : AssociationBuilder
{
    internal AssociationBuilder(AssociationState state)
        : base(state)
    {
    }

    /// <summary>
    /// Specifies the relationship by a navigation property of the source's model, such as <c>a =&gt; a.Contacts</c>.
    /// The name of the relationship is the one the property is mapped to. A property that holds a single record is
    /// treated as single-valued, as with <see cref="AssociationBuilder.ViaSingleValued(string)"/>. So is a lookup
    /// mapped with <see cref="DataverseLookupAttribute"/>, such as <c>c =&gt; c.ParentAccountId</c>: the relationship
    /// is the attribute's navigation property.
    /// </summary>
    /// <param name="navigation">The navigation property, or a <see cref="DataverseLookupAttribute"/> property.</param>
    /// <exception cref="ArgumentException">The property is not a navigation property or a lookup of
    /// <typeparamref name="TSource"/>, or it is a polymorphic lookup (<see cref="DataverseReference"/>) whose targets
    /// have different navigation properties, so the property does not name one relationship.</exception>
    /// <exception cref="InvalidOperationException">The source was given again, as another type or by entity set name,
    /// after this stage was returned.</exception>
    public AssociationBuilder<TSource> Via(Expression<Func<TSource, object?>> navigation)
    {
        if (_state.SourceType != typeof(TSource))
        {
            throw new InvalidOperationException(
                $"The source is no longer a {typeof(TSource).Name}: From was called again after From<{typeof(TSource).Name}>. " +
                "Name the relationship of the current source.");
        }

        if (LookupNavigation(navigation) is { } lookup)
        {
            ViaSingleValued(lookup);
            return this;
        }

        var (name, isCollection) = NavigationPropertyReader.Read<TSource>(navigation);
        if (isCollection)
            Via(name);
        else
            ViaSingleValued(name);
        return this;
    }

    // The navigation property of a [DataverseLookup] property, or null when the property is not a lookup.
    private static string? LookupNavigation(Expression<Func<TSource, object?>> navigation)
    {
        ArgumentNullException.ThrowIfNull(navigation);

        var property = MemberPathExtractor.GetProperty(navigation);
        var member = EntityTypeMetadata.For(typeof(TSource)).Find(property);

        switch (member?.Kind)
        {
            case EntityMemberKind.Lookup:
                return member.Lookup!.NavigationProperty;

            case EntityMemberKind.PolymorphicLookup:
                var navigations = member.Targets.Select(t => t.NavigationProperty).Distinct(StringComparer.Ordinal).ToList();
                if (navigations.Count == 1)
                    return navigations[0];

                throw new ArgumentException(
                    $"{typeof(TSource).Name}.{property.Name} has a navigation property per table " +
                    $"({string.Join(", ", navigations)}), so it does not name one relationship. " +
                    "Name the one to use with ViaSingleValued.",
                    nameof(navigation));

            default:
                return null;
        }
    }
}

/// <summary>The state of one association operation, shared by the stages of <see cref="AssociationBuilder"/>.</summary>
internal sealed class AssociationState(IDataverseTransport client)
{
    public IDataverseTransport Client { get; } = client;
    public string? SourceEntitySet { get; set; }

    // The model the source was given as, by a typed From; null when it was given by entity set name.
    public Type? SourceType { get; set; }
    public string? SourceKeySegment { get; set; }
    public string? NavigationProperty { get; set; }
    public string? TargetEntitySet { get; set; }

    // The target's key predicate, formatted where it is written: in the JSON body of an associate, in the URL path of a
    // disassociate.
    public Func<KeyPlacement, string>? TargetKey { get; set; }
    public bool IsSingleValued { get; set; }

    // A mutable struct, so a field.
    public SingleUseGuard Guard;
}
