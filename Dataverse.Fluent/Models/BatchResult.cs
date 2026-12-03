using System.Net;

namespace Dataverse.Fluent.Models;

/// <summary>
/// What happened to one operation of a batch.
/// </summary>
public enum BatchOperationOutcome
{
    /// <summary>Dataverse applied the operation (a 2xx status).</summary>
    Succeeded = 0,

    /// <summary>
    /// Dataverse rejected the operation. <see cref="BatchOperationResult.StatusCode"/> and
    /// <see cref="BatchOperationResult.Body"/> are its response.
    /// </summary>
    Failed = 1,

    /// <summary>
    /// The operation was rolled back because another operation in the same changeset failed. Dataverse applies a
    /// changeset atomically and returns only the failing operation's response, so this operation has no response of its
    /// own: it is reported with <see cref="HttpStatusCode.FailedDependency"/> (424) and an empty body.
    /// </summary>
    RolledBack = 2,

    /// <summary>
    /// The operation has no response: the batch stopped at an earlier failure (without continue-on-error), or the
    /// response could not be parsed. It is reported with <see cref="HttpStatusCode.FailedDependency"/> (424). After an
    /// earlier failure it did not run; after an unreadable response its effect is unknown.
    /// </summary>
    NotExecuted = 3
}

/// <summary>
/// Represents the result of a single operation within a batch request.
/// </summary>
public class BatchOperationResult
{
    /// <summary>
    /// The Content-ID that correlates this result to the original request (1-based).
    /// </summary>
    public int ContentId { get; }

    /// <summary>
    /// The HTTP status code of the individual operation.
    /// </summary>
    public HttpStatusCode StatusCode { get; }

    /// <summary>
    /// The raw response body of the individual operation.
    /// </summary>
    public string Body { get; }

    /// <summary>
    /// The entity ID returned by Dataverse for a create operation, parsed from the
    /// <c>OData-EntityId</c> (or <c>Location</c>) response header. <see langword="null"/> when the
    /// operation did not create a record or no ID could be determined.
    /// </summary>
    public Guid? EntityId { get; }

    /// <summary>
    /// The raw value of the operation's <c>OData-EntityId</c> or <c>Location</c> response header,
    /// if present. Useful when the ID cannot be parsed as a <see cref="Guid"/>.
    /// </summary>
    public string? Location { get; }

    /// <summary>
    /// What happened to the operation. Only <see cref="BatchOperationOutcome.Failed"/> is a response from Dataverse
    /// that says why; a rolled-back or not-executed operation is a consequence of another operation's failure.
    /// </summary>
    public BatchOperationOutcome Outcome { get; }

    /// <summary>
    /// Whether this individual operation succeeded: <see cref="Outcome"/> is <see cref="BatchOperationOutcome.Succeeded"/>.
    /// </summary>
    public bool IsSuccess => Outcome == BatchOperationOutcome.Succeeded;

    /// <summary>
    /// Deserializes the operation's response body (a retrieved record, or a written one returned with
    /// <c>Prefer: return=representation</c>) using the library's naming rules.
    /// Returns <c>default</c> when the operation returned no body.
    /// </summary>
    /// <typeparam name="T">The POCO type to deserialize into.</typeparam>
    public T? GetEntity<T>()
        => string.IsNullOrWhiteSpace(Body)
            ? default
            : System.Text.Json.JsonSerializer.Deserialize<T>(Body, Builders.JsonDefaults.CaseInsensitive);

    /// <summary>
    /// The ID Dataverse gave this operation (its <c>REQ_ID</c> header in the batch response), reported as
    /// <see cref="DataverseException.ActivityId"/> when the operation failed.
    /// </summary>
    internal string? RequestId { get; init; }

    /// <summary>
    /// The headers of the operation's response, in order, as Dataverse wrote them in the batch response. Used to give a
    /// request the client sent inside <c>$batch</c> on its own the same response as a direct request.
    /// </summary>
    internal IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>
    /// Initializes a new <see cref="BatchOperationResult"/>.
    /// </summary>
    /// <param name="contentId">The Content-ID of the operation.</param>
    /// <param name="statusCode">The HTTP status code of the operation.</param>
    /// <param name="body">The response body.</param>
    /// <param name="entityId">The ID of the record a create or upsert addressed.</param>
    /// <param name="location">The raw <c>OData-EntityId</c> or <c>Location</c> header.</param>
    /// <param name="outcome">What happened to the operation. When <see langword="null"/>, it follows from
    /// <paramref name="statusCode"/>: <see cref="BatchOperationOutcome.Succeeded"/> for 2xx, otherwise
    /// <see cref="BatchOperationOutcome.Failed"/>.</param>
    public BatchOperationResult(int contentId, HttpStatusCode statusCode, string body, Guid? entityId = null, string? location = null, BatchOperationOutcome? outcome = null)
    {
        ContentId = contentId;
        StatusCode = statusCode;
        Body = body ?? string.Empty;
        EntityId = entityId;
        Location = location;
        Outcome = outcome
            ?? ((int)statusCode is >= 200 and < 300 ? BatchOperationOutcome.Succeeded : BatchOperationOutcome.Failed);
    }
}

/// <summary>
/// A handle to a write operation queued in a batch changeset. Use the <see cref="ContentId"/> to
/// reference a record that is created earlier in the same changeset (for example, to set a lookup
/// on a child record to its not-yet-created parent). The reference is resolved server-side via the
/// OData <c>$&lt;content-id&gt;</c> syntax.
/// </summary>
/// <remarks>
/// A reference is only valid within the same changeset and only for operations added before the
/// referencing operation.
/// </remarks>
public readonly struct BatchReference
{
    /// <summary>
    /// The Content-ID assigned to the referenced operation (1-based).
    /// </summary>
    public int ContentId { get; }

    internal BatchReference(int contentId) => ContentId = contentId;

    /// <summary>
    /// The OData reference token for this operation's Content-ID, e.g. <c>$1</c>.
    /// </summary>
    public string Token => $"${ContentId}";

    /// <summary>
    /// Returns the OData reference token (e.g. <c>$1</c>).
    /// </summary>
    public override string ToString() => Token;
}

/// <summary>
/// Represents the parsed result of a Dataverse batch request,
/// containing individual operation results with structured error information.
/// </summary>
public class BatchResult
{
    /// <summary>
    /// The individual operation results, in the same order as the batch requests.
    /// </summary>
    public IReadOnlyList<BatchOperationResult> Results { get; }

    /// <summary>
    /// Whether all operations in the batch succeeded.
    /// </summary>
    public bool AllSucceeded => Results.All(r => r.IsSuccess);

    /// <summary>
    /// Whether any operation in the batch failed.
    /// </summary>
    public bool HasErrors => Results.Any(r => !r.IsSuccess);

    /// <summary>
    /// The operation results that did not succeed: failed, rolled back or not executed.
    /// </summary>
    public IEnumerable<BatchOperationResult> Errors => Results.Where(r => !r.IsSuccess);

    /// <summary>
    /// Initializes a new <see cref="BatchResult"/>.
    /// </summary>
    public BatchResult(IReadOnlyList<BatchOperationResult> results)
    {
        Results = results ?? throw new ArgumentNullException(nameof(results));
    }

    /// <summary>
    /// Throws a <see cref="BatchOperationException"/> when any operation in the batch did not succeed.
    /// </summary>
    /// <remarks>
    /// The exception is the same whatever the number of failures and wherever they are in the batch. Its
    /// <see cref="AggregateException.InnerExceptions"/> hold one <see cref="DataverseException"/> for each operation
    /// Dataverse rejected; operations that were rolled back or not executed as a consequence are in
    /// <see cref="BatchOperationException.FailedOperations"/> only.
    /// </remarks>
    /// <exception cref="BatchOperationException">An operation failed, was rolled back or was not executed.</exception>
    public void ThrowIfAnyFailed()
    {
        if (!AllSucceeded)
            throw new BatchOperationException(this);
    }
}

/// <summary>
/// Thrown by <see cref="BatchResult.ThrowIfAnyFailed"/> when a batch did not apply every operation.
/// </summary>
/// <remarks>
/// <see cref="AggregateException.InnerExceptions"/> hold one <see cref="DataverseException"/> for each operation
/// Dataverse rejected (<see cref="BatchOperationOutcome.Failed"/>), in batch order, so the first is the first cause.
/// They are empty when no operation has a response of its own, which happens only when the batch response could not
/// be parsed. <see cref="FailedOperations"/> also lists the operations that were rolled back or not executed.
/// </remarks>
public class BatchOperationException : AggregateException
{
    private readonly string _message;

    /// <summary>
    /// The operations that did not succeed: first those Dataverse rejected, then those rolled back or not executed
    /// as a consequence, each group in batch order. Correlate each with its request by
    /// <see cref="BatchOperationResult.ContentId"/>.
    /// </summary>
    public IReadOnlyList<BatchOperationResult> FailedOperations { get; }

    internal BatchOperationException(BatchResult result)
        : this(result, [.. result.Results.Where(r => r.Outcome == BatchOperationOutcome.Failed)])
    {
    }

    private BatchOperationException(BatchResult result, List<BatchOperationResult> rejected)
        : this(result, rejected, rejected.ConvertAll(DataverseException.FromBatchOperation))
    {
    }

    private BatchOperationException(BatchResult result, List<BatchOperationResult> rejected, List<DataverseException> errors)
        : base(string.Empty, errors)
    {
        FailedOperations =
        [
            .. rejected,
            .. result.Results.Where(r => r.Outcome is BatchOperationOutcome.RolledBack or BatchOperationOutcome.NotExecuted)
        ];
        _message = BuildMessage(result, rejected, errors);
    }

    /// <summary>
    /// Names each operation Dataverse rejected with its error, and counts the operations rolled back or not executed.
    /// </summary>
    // AggregateException appends every inner message to its own; this message already holds them.
    public override string Message => _message;

    private static string BuildMessage(BatchResult result, List<BatchOperationResult> rejected, List<DataverseException> errors)
    {
        var rolledBack = result.Results.Count(r => r.Outcome == BatchOperationOutcome.RolledBack);
        var notExecuted = result.Results.Count(r => r.Outcome == BatchOperationOutcome.NotExecuted);

        var message = new System.Text.StringBuilder();
        message.Append(System.Globalization.CultureInfo.InvariantCulture,
            $"{rejected.Count + rolledBack + notExecuted} of {result.Results.Count} batch operation(s) did not succeed.");

        for (var i = 0; i < rejected.Count; i++)
        {
            message.Append(System.Globalization.CultureInfo.InvariantCulture,
                $" Content-ID {rejected[i].ContentId} failed with {(int)rejected[i].StatusCode} {rejected[i].StatusCode}: {errors[i].Message}");
            if (!errors[i].Message.EndsWith('.'))
                message.Append('.');
        }

        if (rolledBack > 0)
            message.Append(System.Globalization.CultureInfo.InvariantCulture, $" {rolledBack} operation(s) in the same changeset were rolled back.");
        if (notExecuted > 0)
        {
            message.Append(System.Globalization.CultureInfo.InvariantCulture, $" {notExecuted} operation(s) have no response");
            message.Append(rejected.Count > 0 ? ": the batch stopped at the failure." : ": the batch response could not be read.");
        }

        return message.ToString();
    }
}
