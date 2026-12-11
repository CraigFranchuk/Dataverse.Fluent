using System.Net;
using System.Text.Json;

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
    /// <see cref="BatchOperationResult.Body"/> are its response, and <see cref="BatchOperationResult.Error"/> its
    /// exception.
    /// </summary>
    Failed = 1,

    /// <summary>
    /// The operation was rolled back because another operation in the same changeset failed. Dataverse applies a
    /// changeset atomically and returns only the failing operation's response, so this operation has no response of its
    /// own: it is reported with <see cref="HttpStatusCode.FailedDependency"/> (424) and an empty body. It has no
    /// <see cref="BatchOperationResult.Error"/>.
    /// </summary>
    RolledBack = 2,

    /// <summary>
    /// The operation has no response: the batch stopped at an earlier failure (without continue-on-error), or the
    /// response could not be parsed. It is reported with <see cref="HttpStatusCode.FailedDependency"/> (424). After an
    /// earlier failure it did not run; after an unreadable response its effect is unknown. It has no
    /// <see cref="BatchOperationResult.Error"/>.
    /// </summary>
    NotExecuted = 3,

    /// <summary>
    /// The operation's changeset failed, and the response does not say which of its operations caused the failure.
    /// No operation of the changeset was applied. <see cref="BatchOperationResult.StatusCode"/> and
    /// <see cref="BatchOperationResult.Body"/> are the changeset's error, the same on each of its operations.
    /// In a parsed response, <see cref="BatchOperationResult.Error"/> is the changeset's exception, one instance shared by
    /// its operations.
    /// Dataverse names the failing operation, which is then <see cref="Failed"/> with the others
    /// <see cref="RolledBack"/>; this outcome is for a response that does not, such as one from a test double.
    /// </summary>
    ChangesetFailed = 4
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
    /// What happened to the operation. <see cref="BatchOperationOutcome.Failed"/> and
    /// <see cref="BatchOperationOutcome.ChangesetFailed"/> carry an error response that says why, read as
    /// <see cref="Error"/>; a rolled-back or not-executed operation is a consequence of another operation's failure.
    /// </summary>
    public BatchOperationOutcome Outcome { get; }

    /// <summary>
    /// Whether this individual operation succeeded: <see cref="Outcome"/> is <see cref="BatchOperationOutcome.Succeeded"/>.
    /// </summary>
    public bool IsSuccess => Outcome == BatchOperationOutcome.Succeeded;

    /// <summary>
    /// The error Dataverse returned for this operation, as the <see cref="DataverseException"/> a direct request throws:
    /// for <see cref="BatchOperationOutcome.Failed"/>, the operation's own; for
    /// <see cref="BatchOperationOutcome.ChangesetFailed"/>, its changeset's, the same instance on each operation of that
    /// changeset in a parsed response (see the remarks for a result built by hand). <see langword="null"/> when the
    /// operation succeeded (a 304 Not Modified included), was rolled back or was not executed. A rolled-back or
    /// not-executed operation is a consequence of another operation's error, so <see langword="null"/> does not mean it
    /// was applied: check <see cref="IsSuccess"/> for that.
    /// </summary>
    /// <remarks>
    /// The same instance on every read: the one <see cref="BatchResult.ThrowIfAnyFailed"/> puts in
    /// <see cref="AggregateException.InnerExceptions"/>, and the one <see cref="GetEntity{T}"/>,
    /// <see cref="GetEntities{T}"/> and <see cref="Builders.BatchBuilder.ExecuteOrThrowAsync"/> throw. Its
    /// <see cref="DataverseException.ActivityId"/> is the operation's own request ID (<c>REQ_ID</c>); it is
    /// <see langword="null"/> when the operation's response has no <c>REQ_ID</c>, as for a result built with the public
    /// constructor. A result built with the public constructor has an <see cref="Error"/> of its own, even with
    /// <see cref="BatchOperationOutcome.ChangesetFailed"/>: results built by hand do not share one, so
    /// <see cref="BatchResult.ThrowIfAnyFailed"/> counts each as its own error. Each throw of the instance, such as a
    /// second call to <see cref="GetEntity{T}"/>, replaces its stack trace.
    /// </remarks>
    public DataverseException? Error => Outcome is BatchOperationOutcome.Failed or BatchOperationOutcome.ChangesetFailed
        ? LazyInitializer.EnsureInitialized(ref _error, () => DataverseException.FromBatchOperation(this))
        : null;

    private DataverseException? _error;

    /// <summary>
    /// Deserializes the operation's response body (a retrieved record, a written one returned with
    /// <c>Prefer: return=representation</c>, or the response of an action) using the library's naming rules.
    /// Returns <c>default</c> when the operation returned no body, or an empty object (<c>{}</c>), which Dataverse
    /// returns for an action without a result: the rule a direct action read applies, so a response without a record is
    /// never read as a blank one whose empty ID the next step would send.
    /// </summary>
    /// <typeparam name="T">The POCO type to deserialize into.</typeparam>
    /// <exception cref="DataverseException">Dataverse rejected the operation, such as a retrieve of a record that does
    /// not exist (404): its <see cref="Error"/>, the error a direct request throws. Check <see cref="IsSuccess"/> first
    /// for a record that may be missing.</exception>
    /// <exception cref="InvalidOperationException">The operation has no response: it was rolled back or not
    /// executed.</exception>
    public T? GetEntity<T>()
    {
        ThrowIfNotSucceeded();
        return string.IsNullOrWhiteSpace(Body) || Builders.OperationResponse.IsEmptyObject(Body)
            ? default
            : JsonSerializer.Deserialize<T>(Body, Builders.JsonDefaults.CaseInsensitive);
    }

    /// <summary>
    /// Deserializes the rows of a collection response (a query from
    /// <see cref="Builders.QueryBuilder{T}.ToRequest"/> or <see cref="Builders.FetchBuilder{T}.ToRequest"/>, or any GET
    /// of a collection) with the naming rules and converters of a direct read.
    /// </summary>
    /// <remarks>
    /// The rows are those of the one response: a batched query does not follow the link to a next page. The whole
    /// response, with <c>@odata.count</c> and <c>@odata.nextLink</c> when it has them, is <see cref="Body"/>.
    /// </remarks>
    /// <typeparam name="T">The POCO type of a row.</typeparam>
    /// <exception cref="DataverseException">Dataverse rejected the operation: its <see cref="Error"/>, the error a direct
    /// request throws.</exception>
    /// <exception cref="InvalidOperationException">The operation has no response (it was rolled back or not
    /// executed), or its response is not a collection: read a single record with <see cref="GetEntity{T}"/>.</exception>
    public List<T> GetEntities<T>()
    {
        ThrowIfNotSucceeded();

        // Parsed first to tell a collection from a single record, which would otherwise read as no rows. The rows are
        // then read from the parsed body's own bytes.
        using var document = string.IsNullOrWhiteSpace(Body) ? null : JsonDocument.Parse(Body);
        if (document is null
            || document.RootElement.ValueKind != JsonValueKind.Object
            || !document.RootElement.TryGetProperty("value", out var value)
            || value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"The response of the operation with Content-ID {ContentId} ({(int)StatusCode} {StatusCode}) is not a collection: " +
                "it has no \"value\" array. Read a single record with GetEntity<T>().");
        }

        var rows = value.Deserialize<List<T>>(Builders.JsonDefaults.CaseInsensitive) ?? [];
        rows.RemoveAll(row => row is null);
        return rows;
    }

    // A failed operation's body is an error, which would otherwise be read as a record with nothing set.
    private void ThrowIfNotSucceeded()
    {
        if (IsSuccess)
            return;
        if (Error is { } error)
            throw error;
        throw new InvalidOperationException(
            $"The operation with Content-ID {ContentId} has no response to read: its outcome is {Outcome}. " +
            "Check IsSuccess, or call BatchResult.ThrowIfAnyFailed(), before reading a result.");
    }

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
    /// <paramref name="statusCode"/>: <see cref="BatchOperationOutcome.Succeeded"/> for 2xx and for 304 Not Modified,
    /// the answer to a conditional GET whose record has not changed; otherwise
    /// <see cref="BatchOperationOutcome.Failed"/>. A result built here with
    /// <see cref="BatchOperationOutcome.ChangesetFailed"/> has an <see cref="Error"/> of its own, not shared with the other
    /// operations of its changeset.</param>
    public BatchOperationResult(int contentId, HttpStatusCode statusCode, string body, Guid? entityId = null, string? location = null, BatchOperationOutcome? outcome = null)
    {
        ContentId = contentId;
        StatusCode = statusCode;
        Body = body ?? string.Empty;
        EntityId = entityId;
        Location = location;
        Outcome = outcome
            ?? ((int)statusCode is (>= 200 and < 300) or 304 ? BatchOperationOutcome.Succeeded : BatchOperationOutcome.Failed);
    }

    // A copy of this response under another Content-ID, with its RequestId and Headers.
    private BatchOperationResult(BatchOperationResult source, int contentId, BatchOperationOutcome outcome, Guid? entityId, string? location)
        : this(contentId, source.StatusCode, source.Body, entityId, location, outcome)
    {
        RequestId = source.RequestId;
        Headers = source.Headers;
    }

    // The response under the Content-ID the batch layout gives it: a part with none (a top-level GET), or one matched by
    // position.
    internal BatchOperationResult WithContentId(int contentId)
        => contentId == ContentId ? this : new(this, contentId, Outcome, EntityId, Location);

    // An operation of a changeset whose error part names none of its operations: that part's response, outcome
    // ChangesetFailed, and its one Error instance, shared by every operation of the changeset.
    internal BatchOperationResult AsChangesetFailure(int contentId)
        => new(this, contentId, BatchOperationOutcome.ChangesetFailed, entityId: null, location: null) { _error = Error };
}

/// <summary>
/// A handle to an operation queued in a batch. It finds the operation's result
/// (<see cref="BatchResult.this[BatchReference]"/>), and for a write queued in a changeset, the
/// <see cref="ContentId"/> references the record it creates from later operations of that changeset (for example, to
/// set a lookup on a child record to its not-yet-created parent). That reference is resolved server-side via the
/// OData <c>$&lt;content-id&gt;</c> syntax.
/// </summary>
/// <remarks>
/// As a reference to a created record it is only valid within the same changeset and only for operations added before
/// the referencing operation. As a handle to a result it is valid for the batch it came from.
/// </remarks>
[System.Text.Json.Serialization.JsonConverter(typeof(BatchReferenceJsonConverter))]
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

// Writes a reference as its token ("$1"), so a property of a request model that names a record an earlier operation of
// the changeset creates can be a BatchReference: [JsonPropertyName("incidentid@odata.bind")] on one writes the bind.
internal sealed class BatchReferenceJsonConverter : System.Text.Json.Serialization.JsonConverter<BatchReference>
{
    public override BatchReference Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var token = reader.GetString();
        return token is { Length: > 1 } && token[0] == '$'
            && int.TryParse(token.AsSpan(1), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var contentId)
            && contentId > 0
            ? new BatchReference(contentId)
            : throw new JsonException($"'{token}' is not a batch reference such as $1.");
    }

    public override void Write(Utf8JsonWriter writer, BatchReference value, JsonSerializerOptions options)
    {
        ThrowIfNotAReference(value);
        writer.WriteStringValue(value.Token);
    }

    private static void ThrowIfNotAReference(BatchReference value)
    {
        if (value.ContentId <= 0)
            throw new JsonException("The reference is not one a batch returned. Use the reference from BatchBuilder.Add(request, out reference) or AddCreate(entity, out reference).");
    }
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
    /// The result of the operation <paramref name="reference"/> was returned for, by
    /// <see cref="Builders.BatchBuilder.Add(DataverseRequest, out BatchReference)"/> or an <c>AddCreate</c> of the
    /// batch this result came from.
    /// </summary>
    /// <param name="reference">The reference to the queued operation.</param>
    /// <exception cref="KeyNotFoundException">The batch has no operation with the reference's Content-ID.</exception>
    public BatchOperationResult this[BatchReference reference]
    {
        get
        {
            // Results are in batch order and Content-IDs count from 1, so the result is normally at that position.
            var index = reference.ContentId - 1;
            if (index >= 0 && index < Results.Count && Results[index].ContentId == reference.ContentId)
                return Results[index];

            return Results.FirstOrDefault(r => r.ContentId == reference.ContentId)
                ?? throw new KeyNotFoundException(
                    $"The batch result has no operation with Content-ID {reference.ContentId}. Use a reference returned by the batch that produced this result.");
        }
    }

    /// <summary>
    /// Whether all operations in the batch succeeded.
    /// </summary>
    public bool AllSucceeded => Results.All(r => r.IsSuccess);

    /// <summary>
    /// The operation results that did not succeed, whatever their <see cref="BatchOperationResult.Outcome"/>: those
    /// Dataverse rejected, those in a changeset that failed, and those rolled back or not executed as a consequence.
    /// </summary>
    /// <remarks>
    /// Only the rejected operations and the failed changesets carry an <see cref="BatchOperationResult.Error"/>; one
    /// that was rolled back or not executed has none. <see cref="ThrowIfAnyFailed"/> throws the errors, and
    /// <see cref="BatchOperationException.FailedOperations"/> lists these operations.
    /// </remarks>
    public IEnumerable<BatchOperationResult> Failures => Results.Where(r => !r.IsSuccess);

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
    /// <see cref="AggregateException.InnerExceptions"/> hold the <see cref="BatchOperationResult.Error"/> of each operation
    /// Dataverse rejected, and one for each changeset that failed without naming an operation. Operations that were
    /// rolled back or not executed as a consequence have no error and are in
    /// <see cref="BatchOperationException.FailedOperations"/> only. To read one operation's error, read its
    /// <see cref="BatchOperationResult.Error"/>. For a batch that must succeed as a whole,
    /// <see cref="Builders.BatchBuilder.ExecuteOrThrowAsync"/> throws the first of them instead.
    /// </remarks>
    /// <exception cref="BatchOperationException">An operation did not succeed.</exception>
    public void ThrowIfAnyFailed()
    {
        if (!AllSucceeded)
            throw new BatchOperationException(this);
    }
}

/// <summary>
/// Thrown by <see cref="BatchResult.ThrowIfAnyFailed"/> when a batch did not apply every operation, and by
/// <see cref="Builders.BatchBuilder.ExecuteOrThrowAsync"/> when the response of a failed batch carries no error, or more
/// than one.
/// </summary>
/// <remarks>
/// <see cref="AggregateException.InnerExceptions"/> hold, in batch order, the <see cref="BatchOperationResult.Error"/> of
/// each operation that was rejected (<see cref="BatchOperationOutcome.Failed"/>), and one for each changeset that failed
/// without naming an operation (<see cref="BatchOperationOutcome.ChangesetFailed"/>), the Error its operations share,
/// however many it holds. A <see cref="BatchOperationOutcome.ChangesetFailed"/> result built with the public constructor
/// has an Error of its own, so it is one error by itself. The first is the first cause. They are empty when no operation has a response of its own,
/// which happens only when the batch response could not be parsed. <see cref="FailedOperations"/> also lists the
/// operations that were rolled back or not executed. To read the error of one operation, read its
/// <see cref="BatchOperationResult.Error"/> rather than pairing these lists.
/// </remarks>
public class BatchOperationException : AggregateException
{
    private readonly string _message;

    /// <summary>
    /// The operations that did not succeed: first those that carry an error (rejected, or in a changeset that failed
    /// without naming an operation), then those rolled back or not executed as a consequence, each group in batch
    /// order. Correlate each with its request by <see cref="BatchOperationResult.ContentId"/>.
    /// </summary>
    public IReadOnlyList<BatchOperationResult> FailedOperations { get; }

    internal BatchOperationException(BatchResult result)
        : this(result, FindCauses(result))
    {
    }

    private BatchOperationException(BatchResult result, List<Cause> causes)
        : base(string.Empty, causes.Select(c => c.Error))
    {
        FailedOperations =
        [
            .. causes.SelectMany(c => c.Operations),
            .. result.Results.Where(r => r.Outcome is BatchOperationOutcome.RolledBack or BatchOperationOutcome.NotExecuted)
        ];
        _message = BuildMessage(result, causes);
    }

    /// <summary>
    /// Names each operation or changeset that failed with its error, and counts the operations rolled back or not
    /// executed.
    /// </summary>
    // AggregateException appends every inner message to its own; this message already holds them.
    public override string Message => _message;

    // One error of the response, and the operations that report it: the operation that was rejected, or every
    // operation of a changeset that failed without naming one (they share its Error).
    private sealed record Cause(List<BatchOperationResult> Operations, DataverseException Error);

    private static List<Cause> FindCauses(BatchResult result)
    {
        var causes = new List<Cause>();

        foreach (var operation in result.Results)
        {
            if (operation.Error is not { } error)
                continue;

            // The operations of a changeset that failed without naming one share one Error: one cause.
            if (operation.Outcome == BatchOperationOutcome.ChangesetFailed && causes.Count > 0 && ReferenceEquals(causes[^1].Error, error))
                causes[^1].Operations.Add(operation);
            else
                causes.Add(new Cause([operation], error));
        }

        return causes;
    }

    private static string BuildMessage(BatchResult result, List<Cause> causes)
    {
        var invariant = System.Globalization.CultureInfo.InvariantCulture;
        var rolledBack = result.Results.Count(r => r.Outcome == BatchOperationOutcome.RolledBack);
        var notExecuted = result.Results.Count(r => r.Outcome == BatchOperationOutcome.NotExecuted);

        var message = new System.Text.StringBuilder();
        message.Append(invariant, $"{result.Results.Count(r => !r.IsSuccess)} of {result.Results.Count} batch operation(s) did not succeed.");

        foreach (var (operations, error) in causes)
        {
            var first = operations[0];
            if (first.Outcome == BatchOperationOutcome.Failed)
            {
                message.Append(invariant, $" Content-ID {first.ContentId} failed with {(int)first.StatusCode} {first.StatusCode}: {error.Message}");
            }
            else
            {
                message.Append(invariant,
                    $" The changeset of Content-ID {string.Join(", ", operations.Select(o => o.ContentId))} failed with " +
                    $"{(int)first.StatusCode} {first.StatusCode}, and the response does not say which operation caused it: {error.Message}");
            }

            if (!error.Message.EndsWith('.'))
                message.Append('.');
        }

        if (rolledBack > 0)
            message.Append(invariant, $" {rolledBack} operation(s) in the same changeset were rolled back.");
        if (notExecuted > 0)
        {
            message.Append(invariant, $" {notExecuted} operation(s) have no response");
            message.Append(causes.Count > 0 ? ": the batch stopped at the failure." : ": the batch response could not be read.");
        }

        return message.ToString();
    }
}
