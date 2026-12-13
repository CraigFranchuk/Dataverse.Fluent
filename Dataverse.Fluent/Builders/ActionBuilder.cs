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

    // Records passed as parameters, written when the request is built: the table's primary key column may have to be
    // read from the environment first (see RecordParameters).
    private readonly Dictionary<string, DataverseReference> _records = new(StringComparer.Ordinal);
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
        // member name by both, whatever converter it has, and a record as the record.
        if (value is not null && value is not DataverseReference && json?.CustomConverter is { } converter
            && !OperationParameters.IsEnumParameter(value))
        {
            // Serialized as the property's type: a converter for DateTime? does not handle a boxed DateTime.
            _records.Remove(parameterName);
            _parameters[parameterName] = JsonSerializer.SerializeToNode(value, json.PropertyType, OperationParameters.OptionsWith(converter));
            return this;
        }

        return WithParameter(parameterName, value);
    }

    /// <summary>
    /// Sets a parameter value by name (fallback for non-strongly-typed scenarios).
    /// </summary>
    /// <param name="parameterName">The parameter name (logical name)</param>
    /// <param name="value">The value to set. A record is passed as a <see cref="DataverseReference"/>, such as
    /// <c>DataverseReference.To&lt;Account&gt;(id)</c> or <c>new DataverseReference("campaign", id)</c>.</param>
    /// <exception cref="ArgumentException"><paramref name="value"/> is a <see cref="DataverseReference"/> read without
    /// its table.</exception>
    public ActionBuilder<TRequest, TResponse> WithParameter(string parameterName, object? value)
    {
        if (string.IsNullOrWhiteSpace(parameterName))
            throw new ArgumentNullException(nameof(parameterName));

        if (value is DataverseReference record)
        {
            _records[parameterName] = RecordParameters.ThrowIfNoTable(parameterName, record);
            _parameters[parameterName] = null;   // keeps its place; written when the request is built
            return this;
        }

        _records.Remove(parameterName);
        _parameters[parameterName] = ToParameterNode(value, JsonDefaults.PayloadSerialization);
        return this;
    }

    /// <summary>
    /// Sets all parameters from a request instance.
    /// </summary>
    /// <param name="request">The request instance to copy parameters from</param>
    /// <exception cref="ArgumentException">A property of <paramref name="request"/> holds a
    /// <see cref="DataverseReference"/> read without its table.</exception>
    public ActionBuilder<TRequest, TResponse> WithRequest(TRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var properties = JsonDefaults.IgnoreNull.GetTypeInfo(request.GetType()).Properties;
        var records = new Dictionary<string, DataverseReference>(StringComparer.Ordinal);
        foreach (var property in properties)
        {
            if (property.Get is { } get && get(request) is DataverseReference record)
                records[property.Name] = RecordParameters.ThrowIfNoTable(property.Name, record);
        }

        var serialized = JsonSerializer.SerializeToNode(request, JsonDefaults.IgnoreNull);
        if (serialized is JsonObject obj)
        {
            foreach (var prop in obj)
            {
                if (records.TryGetValue(prop.Key, out var record))
                {
                    _records[prop.Key] = record;
                    _parameters[prop.Key] = null;
                    continue;
                }

                _records.Remove(prop.Key);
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
        var request = await BuildDirectRequestAsync(typeof(TResult), ct).ConfigureAwait(false);
        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
        return await OperationResponse.ReadAsync<TResult>(response, _actionName, ct).ConfigureAwait(false);
    }

    // Sends the action and leaves the response unread.
    internal async Task ExecuteWithoutResponseAsync(CancellationToken ct)
    {
        var request = await BuildDirectRequestAsync(responseType: null, ct).ConfigureAwait(false);
        using var response = await _client.SendAsync(request, ct).ConfigureAwait(false);
    }

    // The request for a send of the action on its own. A parameter bound to a batch reference ($1) is refused: Dataverse
    // resolves it only inside the changeset of the operation it refers to (checked 2026-12-10, CloseIncident), so a
    // request sent alone would carry the text. A request that is refused leaves the builder usable.
    private async Task<DataverseRequest> BuildDirectRequestAsync(Type? responseType, CancellationToken ct)
    {
        _guard.ThrowIfUsed();
        var records = await RecordParameters.WriteAllAsync(_client, _records, ct).ConfigureAwait(false);
        var request = BuildRequest(responseType, records);
        BatchReferenceBinds.ThrowIfSentDirectly(request.Payload, "ToRequestAsync");
        _guard.Use();
        return request;
    }

    /// <summary>
    /// Builds the request <see cref="ExecuteAsync"/> would send, without sending it, so the action can be
    /// queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A record parameter is written with its table's primary key column, which is read from the environment's
    /// metadata the first time the table is used; that is why this method is asynchronous.
    /// </para>
    /// <para>
    /// A record in a parameter can be bound to a record an earlier operation of the same changeset creates, with a
    /// <see cref="Models.BatchReference"/> written as <c>"x@odata.bind": "$1"</c> (checked 2026-12-10, CloseIncident). Add the
    /// request to that changeset: <see cref="BatchBuilder.Add(DataverseRequest, out Models.BatchReference)"/> checks the
    /// reference, and <see cref="ExecuteAsync"/> refuses to send it alone.
    /// </para>
    /// </remarks>
    /// <param name="ct">Optional cancellation token</param>
    /// <exception cref="InvalidOperationException">A record parameter names a table the environment does not have.</exception>
    public async Task<DataverseRequest> ToRequestAsync(CancellationToken ct = default)
    {
        _guard.ThrowIfUsed();
        var records = await RecordParameters.WriteAllAsync(_client, _records, ct).ConfigureAwait(false);
        _guard.Use();
        return BuildRequest(typeof(TResponse), records);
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
    private DataverseRequest BuildRequest(Type? responseType, Dictionary<string, JsonObject> records)
    {
        var payload = _parameters.DeepClone().AsObject();
        foreach (var (name, record) in records)
            payload[name] = record;

        var request = new DataverseRequest(HttpMethod.Post, BuildActionUrl()) { Payload = payload };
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
