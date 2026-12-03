using System.Linq.Expressions;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Dataverse.Fluent.Builders.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Implementation of fluent builder for executing Dataverse actions.
/// Supports both bound and unbound actions with strongly-typed parameters.
/// </summary>
/// <typeparam name="TRequest">The request POCO type containing action parameters.</typeparam>
/// <typeparam name="TResponse">
/// The type the response is read as. A class is read from the response object; a collection or a single value is read
/// from its <c>value</c> property, where Dataverse puts one. <c>JsonObject</c>, <c>JsonElement</c> or <c>object</c>
/// give the response as raw JSON.
/// </typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance should be used for a single operation and not shared across threads.
/// Terminal methods (e.g., <see cref="ExecuteAsync"/>) mark the builder as consumed; subsequent calls will throw
/// <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class ActionBuilder<TRequest, TResponse> where TRequest : class
{
    private readonly IDataverseTransport _client;
    private readonly string _actionName;
    private readonly string? _entitySet;
    private readonly Guid? _entityId;
    private readonly JsonObject _parameters = new();
    private SingleUseGuard _guard;

    internal ActionBuilder(IDataverseTransport client, string actionName, string? entitySet = null, Guid? entityId = null)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _actionName = actionName ?? throw new ArgumentNullException(nameof(actionName));
        _entitySet = entitySet;
        _entityId = entityId;
    }

    /// <summary>
    /// Sets a parameter value using a strongly-typed expression.
    /// </summary>
    /// <typeparam name="TProperty">The property type</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., p => p.Target)</param>
    /// <param name="value">The value to set</param>
    public ActionBuilder<TRequest, TResponse> WithParameter<TProperty>(
        Expression<Func<TRequest, TProperty>> propertyExpression,
        TProperty value)
    {
        ArgumentNullException.ThrowIfNull(propertyExpression);

        var property = MemberPathExtractor.GetProperty(propertyExpression);
        var json = FindJsonProperty(property);
        var parameterName = json?.Name ?? ODataPropertyNameCache.GetODataPropertyName(property);

        // A [JsonConverter] on the property writes the value, as it does in WithRequest (#164). An enum is written by
        // member name by both, whatever converter it has.
        if (value is not null && json?.CustomConverter is { } converter && !OperationParameters.IsEnumParameter(value))
        {
            OperationParameters.ThrowIfReference(parameterName, value);

            // Serialized as the property's type: a converter for DateTime? does not handle a boxed DateTime.
            _parameters[parameterName] = JsonSerializer.SerializeToNode(value, json.PropertyType, OperationParameters.OptionsWith(converter));
            return this;
        }

        return WithParameter(parameterName, value);
    }

    /// <summary>
    /// Sets a parameter value by name (fallback for non-strongly-typed scenarios).
    /// </summary>
    /// <param name="parameterName">The parameter name (logical name)</param>
    /// <param name="value">The value to set. A record is passed as
    /// <see cref="ActionRecord.Reference(string, Guid)"/>, or as
    /// <c>new Dictionary&lt;string, object&gt; { ["@odata.id"] = "accounts(id)" }</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a <see cref="DataverseReference"/>, which
    /// does not hold the entity set or primary key column Dataverse needs.</exception>
    public ActionBuilder<TRequest, TResponse> WithParameter(string parameterName, object? value)
    {
        if (string.IsNullOrWhiteSpace(parameterName))
            throw new ArgumentNullException(nameof(parameterName));
        OperationParameters.ThrowIfReference(parameterName, value);

        _parameters[parameterName] = ToParameterNode(value, JsonDefaults.PayloadSerialization);
        return this;
    }

    /// <summary>
    /// Sets all parameters from a request instance.
    /// </summary>
    /// <param name="request">The request instance to copy parameters from</param>
    /// <exception cref="ArgumentException">A property of <paramref name="request"/> holds a
    /// <see cref="DataverseReference"/>.</exception>
    public ActionBuilder<TRequest, TResponse> WithRequest(TRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var properties = JsonDefaults.IgnoreNull.GetTypeInfo(request.GetType()).Properties;
        foreach (var property in properties)
        {
            if (property.Get is { } get)
                OperationParameters.ThrowIfReference(property.Name, get(request));
        }

        var serialized = JsonSerializer.SerializeToNode(request, JsonDefaults.IgnoreNull);
        if (serialized is JsonObject obj)
        {
            foreach (var prop in obj)
            {
                _parameters[prop.Key] = prop.Value?.DeepClone();
            }

            // Each property is a parameter: an enum one is written by member name, as WithParameter writes it.
            foreach (var property in properties)
            {
                if (property.Get is { } get && obj.ContainsKey(property.Name) && OperationParameters.IsEnumParameter(get(request)))
                    _parameters[property.Name] = ToParameterNode(get(request), JsonDefaults.IgnoreNull);
            }
        }

        return this;
    }

    /// <summary>
    /// Executes the action and returns the response.
    /// </summary>
    /// <param name="ct">Optional cancellation token</param>
    /// <returns>The response, or <c>default</c> when it has no body or is an empty object.</returns>
    /// <exception cref="JsonException">The response cannot be read as <typeparamref name="TResponse"/>.</exception>
    public Task<TResponse?> ExecuteAsync(CancellationToken ct = default) => ExecuteAsync<TResponse>(ct);

    // Reads the response as a type chosen by the caller: the builder without a request class picks it at the call.
    internal async Task<TResult?> ExecuteAsync<TResult>(CancellationToken ct)
    {
        _guard.Use();
        using var response = await _client.SendAsync(BuildRequest(typeof(TResult)), ct).ConfigureAwait(false);
        return await OperationResponse.ReadAsync<TResult>(response, _actionName, ct).ConfigureAwait(false);
    }

    // Sends the action and leaves the response unread.
    internal async Task ExecuteWithoutResponseAsync(CancellationToken ct)
    {
        _guard.Use();
        using var response = await _client.SendAsync(BuildRequest(responseType: null), ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Builds the request <see cref="ExecuteAsync"/> would send, without sending it, so the action can be
    /// queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    public DataverseRequest ToRequest()
    {
        _guard.Use();
        return BuildRequest(typeof(TResponse));
    }

    // Dataverse reads an enum parameter (EntityFilters, AccessRights, ...) only by member name: "ReadAccess", or
    // "ReadAccess, WriteAccess" for flags. The number is rejected ("Cannot read the value '1' as a quote", checked
    // 2026-11-18). An enum nested inside an object parameter is a choice column and stays a number.
    private static JsonNode? ToParameterNode(object? value, JsonSerializerOptions options) => value switch
    {
        null => null,
        Enum e => JsonValue.Create(EnumMemberNames.Format(e)),
        System.Collections.IEnumerable items when OperationParameters.IsEnumParameter(value)
            => OperationParameters.EnumMemberNamesArray(items),
        _ => JsonSerializer.SerializeToNode(value, value.GetType(), options),
    };

    // A response read as a record with a polymorphic lookup needs the lookup's table, which Dataverse sends only when
    // asked (see OperationResponse.PreferenceFor).
    private DataverseRequest BuildRequest(Type? responseType)
    {
        var request = new DataverseRequest(HttpMethod.Post, BuildActionUrl()) { Payload = _parameters.DeepClone().AsObject() };
        if (responseType is not null && OperationResponse.PreferenceFor(responseType) is { } prefer)
            request.Headers["Prefer"] = prefer;
        return request;
    }

    private string BuildActionUrl()
    {
        if (_entitySet != null && _entityId.HasValue)
        {
            return $"{_entitySet}({_entityId.Value})/Microsoft.Dynamics.CRM.{_actionName}";
        }

        return _actionName;
    }

    // The property as the serializer sees it: its name is the parameter's, so WithParameter(x => x.P, v) and
    // WithRequest(new TRequest { P = v }) produce the same payload.
    private static JsonPropertyInfo? FindJsonProperty(PropertyInfo property)
    {
        foreach (var candidate in JsonDefaults.PayloadSerialization.GetTypeInfo(typeof(TRequest)).Properties)
        {
            if (candidate.AttributeProvider is MemberInfo member
                && member.Name == property.Name
                && member.DeclaringType == property.DeclaringType)
            {
                return candidate;
            }
        }

        return null;
    }
}
