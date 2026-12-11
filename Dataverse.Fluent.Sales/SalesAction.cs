using System.Text.Json;
using Dataverse.Fluent;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Sales;

/// <summary>
/// A Sales action that returns nothing, built by a <see cref="SalesClient"/> method and not yet sent.
/// <see cref="ExecuteAsync"/> sends it; <see cref="ToRequestAsync"/> builds its request, to queue in a batch.
/// </summary>
/// <remarks>
/// <para>
/// An action is used once, as the action builder it wraps: after <see cref="ExecuteAsync"/>, including one that
/// failed, or <see cref="ToRequestAsync"/>, a second call throws <see cref="InvalidOperationException"/>. Call the
/// <see cref="SalesClient"/> method again for another request, and for a retry:
/// <c>() =&gt; sales.CloseIncident(caseId).ExecuteAsync(ct)</c>.
/// </para>
/// <para>
/// Needs live check (#384): a Sales action in a batch has not been run against a live environment. That an action
/// joins the changeset of a write before it, and that the write is rolled back when the action fails, are not yet
/// confirmed.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // Sent on its own
/// await sales.CloseIncident(caseId, "Fixed by restart").ExecuteAsync();
///
/// // Queued after the update that must precede it, in one changeset
/// var result = await client.Batch()
///     .Add(caseUpdate.ToUpdateRequest())
///     .Add(await sales.CloseIncident(caseId, "Fixed by restart").ToRequestAsync())
///     .ExecuteAsync();
/// result.ThrowIfAnyFailed();
/// </code>
/// </example>
public sealed class SalesAction
{
    private readonly Func<CancellationToken, Task> _execute;
    private readonly Func<CancellationToken, Task<DataverseRequest>> _toRequest;

    private SalesAction(Func<CancellationToken, Task> execute, Func<CancellationToken, Task<DataverseRequest>> toRequest)
    {
        _execute = execute;
        _toRequest = toRequest;
    }

    internal static SalesAction From<TRequest>(ActionBuilder<TRequest> builder) where TRequest : class
        => new(builder.ExecuteAsync, builder.ToRequestAsync);

    /// <summary>
    /// Sends the action. Any response body is ignored.
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    /// <exception cref="InvalidOperationException">The action was already sent or built, or a record parameter names
    /// a table the environment does not have.</exception>
    public Task ExecuteAsync(CancellationToken ct = default) => _execute(ct);

    /// <summary>
    /// Builds the request <see cref="ExecuteAsync"/> would send, without sending it, so the action can be queued in a
    /// batch with <see cref="BatchBuilder.Add(DataverseRequest)"/>.
    /// </summary>
    /// <remarks>
    /// A record parameter (a <see cref="DataverseReference"/>, such as the target of CalculatePrice) is written with
    /// its table's primary key column, which is read from the environment's metadata the first time the table is
    /// used; that is why this method is asynchronous. An action without one sends nothing.
    /// </remarks>
    /// <param name="ct">Optional cancellation token.</param>
    /// <exception cref="InvalidOperationException">The action was already sent or built, or a record parameter names
    /// a table the environment does not have.</exception>
    public Task<DataverseRequest> ToRequestAsync(CancellationToken ct = default) => _toRequest(ct);
}

/// <summary>
/// A Sales action that returns a response, built by a <see cref="SalesClient"/> method and not yet sent.
/// <see cref="ExecuteAsync"/> sends it and reads the response; <see cref="ToRequestAsync"/> builds its request, to
/// queue in a batch.
/// </summary>
/// <typeparam name="TResponse">The type the action's response is read as.</typeparam>
/// <remarks>
/// <para>
/// An action is used once, as the action builder it wraps: after <see cref="ExecuteAsync"/>, including one that
/// failed, or <see cref="ToRequestAsync"/>, a second call throws <see cref="InvalidOperationException"/>. Call the
/// <see cref="SalesClient"/> method again for another request, and for a retry:
/// <c>() =&gt; sales.ConvertQuoteToSalesOrder(quoteId).ExecuteAsync(ct)</c>.
/// </para>
/// <para>
/// In a batch the response is read from the operation's result with
/// <see cref="BatchOperationResult.GetEntity{T}"/>, which returns <see langword="null"/> for an operation without a
/// body, where <see cref="ExecuteAsync"/> never does.
/// </para>
/// <para>
/// Needs live check (#384): a Sales action in a batch has not been run against a live environment. That a batched
/// action answers with its response body, and that Dataverse honours the header a batched conversion sends for the
/// table of the record's customer and owner, are not yet confirmed.
/// </para>
/// </remarks>
/// <example>
/// <code>
/// // Sent on its own
/// SalesOrder order = await sales.ConvertQuoteToSalesOrder(quoteId).ExecuteAsync();
///
/// // Queued in a batch, and read from its result
/// var result = await client.Batch()
///     .Add(await sales.QualifyLead(leadId).ToRequestAsync(), out var qualify)
///     .Add(await sales.ConvertQuoteToSalesOrder(quoteId).ToRequestAsync(), out var convert)
///     .ExecuteAsync();
/// result.ThrowIfAnyFailed();
/// QualifyLeadResponse? qualified = result[qualify].GetEntity&lt;QualifyLeadResponse&gt;();
/// SalesOrder? converted = result[convert].GetEntity&lt;SalesOrder&gt;();
/// </code>
/// </example>
public sealed class SalesAction<TResponse> where TResponse : class
{
    private readonly Func<CancellationToken, Task<TResponse?>> _execute;
    private readonly Func<CancellationToken, Task<DataverseRequest>> _toRequest;
    private readonly Func<TResponse?, TResponse> _read;

    private SalesAction(
        Func<CancellationToken, Task<TResponse?>> execute,
        Func<CancellationToken, Task<DataverseRequest>> toRequest,
        Func<TResponse?, TResponse> read)
    {
        _execute = execute;
        _toRequest = toRequest;
        _read = read;
    }

    // read: what a response without a record (no body, or {}) becomes, or the exception it throws.
    internal static SalesAction<TResponse> From<TRequest>(ActionBuilder<TRequest, TResponse> builder, Func<TResponse?, TResponse> read)
        where TRequest : class
        => new(builder.ExecuteAsync, builder.ToRequestAsync, read);

    /// <summary>
    /// Sends the action and returns its response.
    /// </summary>
    /// <param name="ct">Optional cancellation token.</param>
    /// <returns>The response, never <see langword="null"/>.</returns>
    /// <exception cref="JsonException">The response cannot be read as <typeparamref name="TResponse"/>: a conversion
    /// returned no record, or a record created by QualifyLead has no type or no primary key.</exception>
    /// <exception cref="InvalidOperationException">The action was already sent or built, or a record parameter names
    /// a table the environment does not have.</exception>
    public async Task<TResponse> ExecuteAsync(CancellationToken ct = default)
        => _read(await _execute(ct).ConfigureAwait(false));

    /// <summary>
    /// Builds the request <see cref="ExecuteAsync"/> would send, with the same headers, without sending it, so the
    /// action can be queued in a batch with <see cref="BatchBuilder.Add(DataverseRequest, out BatchReference)"/>.
    /// Read the response from the batch result with <see cref="BatchOperationResult.GetEntity{T}"/>.
    /// </summary>
    /// <remarks>
    /// A record parameter (a <see cref="DataverseReference"/>, such as a QualifyLead customer) is written with its
    /// table's primary key column, which is read from the environment's metadata the first time the table is used;
    /// that is why this method is asynchronous. An action without one sends nothing.
    /// </remarks>
    /// <param name="ct">Optional cancellation token.</param>
    /// <exception cref="InvalidOperationException">The action was already sent or built, or a record parameter names
    /// a table the environment does not have.</exception>
    public Task<DataverseRequest> ToRequestAsync(CancellationToken ct = default) => _toRequest(ct);
}
