using System.Linq.Expressions;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Fluent builder for an action that returns nothing, with its parameters on a request class. Created by
/// <c>client.Action&lt;TRequest&gt;(name)</c> or <c>client.ForEntity&lt;T&gt;(id).Action&lt;TRequest&gt;(name)</c>.
/// </summary>
/// <typeparam name="TRequest">The request POCO type containing action parameters.</typeparam>
/// <remarks>
/// This type is not thread-safe. Each instance is for a single operation: <see cref="ExecuteAsync"/> and
/// <see cref="ToRequestAsync"/> mark the builder as consumed, and a second call throws <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class ActionBuilder<TRequest> where TRequest : class
{
    private readonly ActionBuilder<TRequest, object> _inner;

    internal ActionBuilder(IDataverseTransport client, string actionName, string? entitySet = null, Guid? entityId = null)
        => _inner = new ActionBuilder<TRequest, object>(client, actionName, entitySet, entityId);

    /// <summary>
    /// Sets a parameter value using a strongly-typed expression.
    /// </summary>
    /// <typeparam name="TProperty">The property type.</typeparam>
    /// <param name="propertyExpression">Expression pointing to the property (e.g., p => p.Target).</param>
    /// <param name="value">The value to set.</param>
    public ActionBuilder<TRequest> WithParameter<TProperty>(Expression<Func<TRequest, TProperty>> propertyExpression, TProperty value)
    {
        _inner.WithParameter(propertyExpression, value);
        return this;
    }

    /// <summary>
    /// Sets a parameter value by name.
    /// </summary>
    /// <param name="parameterName">The parameter name, as the action declares it.</param>
    /// <param name="value">The value to set.</param>
    public ActionBuilder<TRequest> WithParameter(string parameterName, object? value)
    {
        _inner.WithParameter(parameterName, value);
        return this;
    }

    /// <summary>
    /// Sets all parameters from a request instance.
    /// </summary>
    /// <param name="request">The request instance to copy parameters from.</param>
    public ActionBuilder<TRequest> WithRequest(TRequest request)
    {
        _inner.WithRequest(request);
        return this;
    }

    /// <summary>
    /// Executes the action. Any response body is ignored.
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    public Task ExecuteAsync(CancellationToken ct = default) => _inner.ExecuteWithoutResponseAsync(ct);

    /// <summary>
    /// Builds the request <see cref="ExecuteAsync"/> would send, without sending it, so the action can be
    /// queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <remarks>A record parameter's table may first have its primary key column read from the environment.</remarks>
    /// <param name="ct">Optional cancellation token</param>
    /// <exception cref="InvalidOperationException">A record parameter names a table the environment does not have.</exception>
    public Task<DataverseRequest> ToRequestAsync(CancellationToken ct = default) => _inner.ToRequestAsync(ct);
}

/// <summary>
/// Fluent builder for an action whose parameters are given by name, without a request class. Created by
/// <c>client.Action(name)</c> or <c>client.ForEntity&lt;T&gt;(id).Action(name)</c>.
/// </summary>
/// <remarks>
/// This type is not thread-safe. Each instance is for a single operation: the <c>ExecuteAsync</c> methods and
/// <see cref="ToRequestAsync"/> mark the builder as consumed, and a second call throws <see cref="InvalidOperationException"/>.
/// </remarks>
public sealed class ActionBuilder
{
    private readonly ActionBuilder<object, object> _inner;

    internal ActionBuilder(IDataverseTransport client, string actionName, string? entitySet = null, Guid? entityId = null)
        => _inner = new ActionBuilder<object, object>(client, actionName, entitySet, entityId);

    /// <summary>
    /// Sets a parameter value by name.
    /// </summary>
    /// <param name="parameterName">The parameter name, as the action declares it.</param>
    /// <param name="value">The value to set. An enum is written by member name, as Dataverse requires.</param>
    public ActionBuilder WithParameter(string parameterName, object? value)
    {
        _inner.WithParameter(parameterName, value);
        return this;
    }

    /// <summary>
    /// Executes the action. Any response body is ignored.
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    public Task ExecuteAsync(CancellationToken ct = default) => _inner.ExecuteWithoutResponseAsync(ct);

    /// <summary>
    /// Executes the action and returns its response.
    /// </summary>
    /// <typeparam name="TResponse">The type the response is read as, as for
    /// <see cref="ActionBuilder{TRequest, TResponse}"/>.</typeparam>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>The response, or <c>default</c> when it has no body or is an empty object.</returns>
    /// <exception cref="System.Text.Json.JsonException">The response cannot be read as <typeparamref name="TResponse"/>.</exception>
    public Task<TResponse?> ExecuteAsync<TResponse>(CancellationToken ct = default) => _inner.ExecuteAsync<TResponse>(ct);

    /// <summary>
    /// Builds the request the <c>ExecuteAsync</c> methods would send, without sending it, so the action can be
    /// queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>. The builder is consumed.
    /// </summary>
    /// <remarks>A record parameter's table may first have its primary key column read from the environment.</remarks>
    /// <param name="ct">Optional cancellation token</param>
    /// <exception cref="InvalidOperationException">A record parameter names a table the environment does not have.</exception>
    public Task<DataverseRequest> ToRequestAsync(CancellationToken ct = default) => _inner.ToRequestAsync(ct);
}
