using System.Net;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Testing;

/// <summary>
/// An <see cref="IDataverseTransport"/> for unit tests. It answers requests from routes the test sets up, records every
/// request, and answers <c>$batch</c> requests operation by operation, so code under test runs the real fluent builders
/// without a Dataverse environment.
/// </summary>
/// <remarks>
/// <para>
/// A route matches a method and a path (<see cref="FakeRequest.Path"/>: relative to the base URL, decoded, without the
/// query), where <c>*</c> matches any text within one path segment and <c>**</c> any text at all. When several routes match, the one added last answers, so a test can
/// override a route set up for every test. A request that no route matches throws <see cref="InvalidOperationException"/>
/// naming the request and the routes, so a test cannot pass on a request it did not expect. A response whose status is
/// not a success is thrown as a <see cref="DataverseException"/>, as the HTTP transport throws it.
/// </para>
/// <para>
/// A <c>$batch</c> request is split into its operations. Each is recorded (see <see cref="Operations"/>) and answered by
/// the routes like a request of its own, and the answers are returned as the multipart response Dataverse sends: a
/// changeset with a failed operation reports that failure, and without <c>ContinueOnError</c> the batch stops at the first
/// failure. Every operation needs a route, including those a failure stops before they run, so the batch throws for
/// one that has none whatever the outcome. Add a route for <c>POST $batch</c> to answer the batch request yourself instead; no other route answers it,
/// so a wildcard or predicate route set up for other requests does not.
/// </para>
/// <para>
/// The first time a record of a table is passed to an action or function, the library reads the table's primary key
/// column, <c>GET EntityDefinitions(LogicalName='task')?$select=PrimaryIdAttribute</c>, and keeps it for the base URL.
/// A route that matches the read answers it and records it like any request, so a test can give a table whose key is
/// not <c>&lt;logicalname&gt;id</c> (a task's is <c>activityid</c>) or one the environment does not have (404). Without
/// such a route the fake answers <c>&lt;logicalname&gt;id</c> and does not record the read. Each fake created without a
/// base URL has one of its own, so a key read through one fake is never reused by another.
/// </para>
/// <para>The fake is thread-safe, so parallel bulk operations can use it.</para>
/// </remarks>
/// <example>
/// <code>
/// var fake = new FakeDataverseTransport();
/// fake.OnGet("accounts").RespondWithEntities([new Account { Name = "Contoso" }]);
/// fake.OnPost("contacts").RespondWithCreated(contactId);
///
/// var service = new MyService(fake.CreateClient());
/// await service.OnboardAsync();
///
/// var create = fake.Operations.Single(r => r.Method == HttpMethod.Post);
/// Assert.Equal("Smith", (string?)create.Payload!["lastname"]);
/// </code>
/// </example>
public sealed class FakeDataverseTransport : IDataverseTransport
{
    // How the HTTP transport writes a payload (the client's JsonDefaults.PayloadSerialization), so Body is the text it
    // sends: characters such as ' & and non-ASCII letters unescaped. A payload holds JSON values already serialized, so
    // only the encoder and indentation matter. RecordedBodyParityTests keeps the two in step.
    internal static readonly JsonSerializerOptions PayloadText = new()
    {
        WriteIndented = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly List<FakeRoute> _routes = [];
    private readonly List<FakeRequest> _requests = [];
    private readonly List<FakeRequest> _operations = [];

    /// <summary>Creates a fake transport.</summary>
    /// <param name="baseUrl">
    /// The Web API URL the builders see, e.g. for the <c>OData-EntityId</c> of a create. Default: a URL of this fake's
    /// own, <c>https://&lt;guid&gt;.fake.crm.dynamics.com/api/data/v9.2</c>; build expected URLs from
    /// <see cref="BaseUrl"/>. The library keeps what it reads about an environment (a table's primary key column) for
    /// the base URL, so fakes that are given the same one share it.
    /// </param>
    public FakeDataverseTransport(string? baseUrl = null)
    {
        if (baseUrl is not null)
            ArgumentException.ThrowIfNullOrWhiteSpace(baseUrl);

        BaseUrl = baseUrl?.TrimEnd('/') ?? $"https://{Guid.NewGuid():N}.fake.crm.dynamics.com/api/data/v9.2";
    }

    internal object Sync { get; } = new();

    /// <inheritdoc />
    public string BaseUrl { get; }

    /// <summary>
    /// Every request sent through the transport, in order: one per call, so a <c>$batch</c> is one request (see
    /// <see cref="FakeRequest.BatchOperations"/>).
    /// </summary>
    public IReadOnlyList<FakeRequest> Requests
    {
        get
        {
            lock (Sync)
                return [.. _requests];
        }
    }

    /// <summary>
    /// Every operation, in order: each request sent on its own, and each operation inside a <c>$batch</c> in place of
    /// the batch. Use it to assert on what was written regardless of whether it was batched.
    /// </summary>
    public IReadOnlyList<FakeRequest> Operations
    {
        get
        {
            lock (Sync)
                return [.. _operations];
        }
    }

    /// <summary>Creates a client whose builders send through this transport.</summary>
    public DataverseClient CreateClient() => new(this);

    /// <summary>Adds a route for requests with <paramref name="method"/> and a path matching <paramref name="pathPattern"/>.</summary>
    /// <param name="method">The HTTP method.</param>
    /// <param name="pathPattern">The path relative to the base URL, without the query; <c>*</c> matches any text
    /// within one path segment, <c>**</c> any text including <c>/</c>, and the rest is compared with its case, as Dataverse compares it. For example
    /// <c>accounts</c>, <c>accounts(*)</c>, <c>accounts(*)/**</c> or <c>WhoAmI</c>. Only <c>$batch</c> itself matches
    /// a batch request.</param>
    /// <exception cref="ArgumentException"><paramref name="pathPattern"/> could never match a request: it is blank, is
    /// a URL, ends in <c>/</c>, or holds a query (a <c>?</c> outside parentheses).</exception>
    public FakeRoute On(HttpMethod method, string pathPattern)
    {
        ArgumentNullException.ThrowIfNull(method);
        return Add(new FakeRoute(this, method, pathPattern, predicate: null));
    }

    /// <summary>Adds a route for the requests that satisfy <paramref name="predicate"/>.</summary>
    public FakeRoute On(Func<FakeRequest, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return Add(new FakeRoute(this, method: null, pathPattern: null, predicate));
    }

    /// <summary>Adds a route for GET requests: queries, retrieves, functions, FetchXML. See <see cref="On(HttpMethod, string)"/>.</summary>
    public FakeRoute OnGet(string pathPattern) => On(HttpMethod.Get, pathPattern);

    /// <summary>Adds a route for POST requests: creates, actions, bulk operations. See <see cref="On(HttpMethod, string)"/>.</summary>
    public FakeRoute OnPost(string pathPattern) => On(HttpMethod.Post, pathPattern);

    /// <summary>Adds a route for PATCH requests: updates and upserts. See <see cref="On(HttpMethod, string)"/>.</summary>
    public FakeRoute OnPatch(string pathPattern) => On(HttpMethod.Patch, pathPattern);

    /// <summary>Adds a route for DELETE requests. See <see cref="On(HttpMethod, string)"/>.</summary>
    public FakeRoute OnDelete(string pathPattern) => On(HttpMethod.Delete, pathPattern);

    /// <inheritdoc />
    public async Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        // Like the HTTP transport, a cancelled request is never sent.
        ct.ThrowIfCancellationRequested();

        var body = request.Content is null ? request.Payload?.ToJsonString(PayloadText) : await request.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        var recorded = new FakeRequest(
            request.Method,
            request.Url,
            BaseUrl,
            new Dictionary<string, string>(request.Headers, StringComparer.OrdinalIgnoreCase),
            request.Payload?.DeepClone().AsObject(),
            body);

        FakeRoute? route;
        lock (Sync)
        {
            route = Find(recorded);

            // The library's read of a table's primary key column (#196), which no route answers: the usual key, unrecorded.
            if (route is null && PrimaryKeyRead(recorded) is { } table)
                return DataverseResponse.FromJson(new JsonObject { ["PrimaryIdAttribute"] = table + "id" });

            _requests.Add(recorded);
        }

        if (recorded.IsBatch && request.Content != null)
        {
            // The operations are recorded either way; they are answered one by one unless the test routes the batch.
            var groups = ParseBatch(recorded, request.Content.Headers.ContentType);
            return route is null ? SendBatch(recorded, groups) : Answer(recorded, route);
        }

        lock (Sync)
            _operations.Add(recorded);

        return Answer(recorded, route);
    }

    // The table whose primary key column the library reads for a record parameter (#196):
    // EntityDefinitions(LogicalName='account')?$select=PrimaryIdAttribute.
    private static string? PrimaryKeyRead(FakeRequest request)
    {
        const string Prefix = "EntityDefinitions(LogicalName='", Suffix = "')";
        return request.Method == HttpMethod.Get
               && request.Path.StartsWith(Prefix, StringComparison.Ordinal)
               && request.Path.EndsWith(Suffix, StringComparison.Ordinal)
               && request.Query.Count == 1
               && request.GetQueryOption("$select") == "PrimaryIdAttribute"
            ? request.Path[Prefix.Length..^Suffix.Length]
            : null;
    }

    private FakeRoute Add(FakeRoute route)
    {
        lock (Sync)
            _routes.Add(route);
        return route;
    }

    // The route added last wins. Called under the lock.
    private FakeRoute? Find(FakeRequest request)
    {
        for (var i = _routes.Count - 1; i >= 0; i--)
        {
            if (_routes[i].Matches(request))
                return _routes[i];
        }
        return null;
    }

    private DataverseResponse Answer(FakeRequest request, FakeRoute? route)
    {
        Func<FakeRequest, DataverseResponse>? responder;
        lock (Sync)
        {
            if (route is null)
                throw new InvalidOperationException(DescribeUnmatched(request));
            responder = route.Take(request);
        }

        if (responder is null)
        {
            throw new InvalidOperationException(
                $"The route {route} matched {request} but has no response. Add one with RespondWith…, RespondWithError or Throw.");
        }

        var response = responder(request);
        if (response.Message.IsSuccessStatusCode)
            return response;

        // A transport returns only successes, and the HTTP transport throws any other status as a DataverseException
        // (304 Not Modified included), so a route that answers with one fails the request the same way. Inside a
        // $batch, Execute turns the exception back into the operation's failed part.
        using (response)
            throw DataverseException.CreateAsync(response.Message).GetAwaiter().GetResult();
    }

    private string DescribeUnmatched(FakeRequest request)
    {
        var message = new StringBuilder()
            .Append("No route of the fake transport matches ").Append(request.Method).Append(' ').Append(request.Path)
            .Append(DescribeQuery(request));
        if (request.ContentId is { } contentId)
            message.Append(" (operation ").Append(contentId).Append(" of a $batch)");
        message.Append(". Add one, e.g. ").Append(SuggestRoute(request)).Append('.');

        // A route whose method and path matched is the one the test most likely meant: say that its condition is why.
        for (var i = _routes.Count - 1; i >= 0; i--)
        {
            if (_routes[i].IsRejectedByACondition(request))
                message.AppendLine().Append(_routes[i]).Append(" matched the method and path, but its When condition did not.");
        }

        message.AppendLine().Append("Routes: ");
        message.Append(_routes.Count == 0 ? "none" : string.Join(", ", _routes));
        return message.ToString();
    }

    // The decoded query options, as ?name=value&..., each value cut short so a long filter does not bury the message.
    private static string DescribeQuery(FakeRequest request)
    {
        const int MaxValue = 200;
        if (request.Query.Count == 0)
            return string.Empty;

        return "?" + string.Join("&", request.Query.Select(option => option.Value.Length > MaxValue
            ? $"{option.Key}={option.Value[..MaxValue]}…"
            : $"{option.Key}={option.Value}"));
    }

    private static string SuggestRoute(FakeRequest request)
    {
        var shortcut = request.Method == HttpMethod.Get ? "OnGet"
            : request.Method == HttpMethod.Post ? "OnPost"
            : request.Method == HttpMethod.Patch ? "OnPatch"
            : request.Method == HttpMethod.Delete ? "OnDelete"
            : null;

        return shortcut is null
            ? $"fake.On(new HttpMethod(\"{request.Method.Method}\"), \"{request.Path}\")"
            : $"fake.{shortcut}(\"{request.Path}\")";
    }

    // ────────── $batch ──────────

    private List<BatchFormat.Group> ParseBatch(FakeRequest batch, System.Net.Http.Headers.MediaTypeHeaderValue? contentType)
    {
        var boundary = contentType?.Parameters.FirstOrDefault(p => p.Name == "boundary")?.Value?.Trim('"')
            ?? throw new InvalidOperationException("The $batch request has no multipart boundary.");

        var groups = BatchFormat.ParseRequest(batch, boundary, BaseUrl);
        batch.BatchOperations = [.. groups.SelectMany(g => g.Operations)];
        lock (Sync)
            _operations.AddRange(batch.BatchOperations);
        return groups;
    }

    private DataverseResponse SendBatch(FakeRequest batch, List<BatchFormat.Group> groups)
    {
        var continueOnError = batch.GetHeader("Prefer")?.Contains("odata.continue-on-error", StringComparison.OrdinalIgnoreCase) == true;
        var routes = FindRoutes(groups);
        var writer = new BatchFormat.ResponseWriter();
        BatchFormat.OperationResult? failure = null;

        foreach (var group in groups)
        {
            var results = new List<BatchFormat.OperationResult>();
            foreach (var operation in group.Operations)
            {
                var result = Execute(operation, routes[operation]);
                results.Add(result);
                // A changeset is atomic: its remaining operations are not run.
                if (!result.IsSuccess)
                    break;
            }

            var last = results[^1];

            // Checked on 2026-12-02 (#165): without continue-on-error Dataverse stops a batch at a GET that answers
            // 304 Not Modified and answers the whole batch with 304 and no body; with it, the part is the 304.
            if (last.StatusCode == HttpStatusCode.NotModified && !continueOnError)
            {
                using var notModified = new HttpResponseMessage(HttpStatusCode.NotModified);
                throw DataverseException.CreateAsync(notModified).GetAwaiter().GetResult();
            }

            var groupFailed = !last.IsSuccess && last.StatusCode != HttpStatusCode.NotModified;
            if (group.IsChangeSet)
                // Dataverse reports a failed changeset as its one failure.
                writer.AddChangeSet(groupFailed ? [last] : results);
            else
                // The part of a top-level operation has no Content-ID, even when the request part had one (#159).
                writer.AddPart(results[0] with { ContentId = null });

            if (groupFailed)
            {
                failure ??= last;
                if (!continueOnError)
                    break;
            }
        }

        var responseBody = writer.Finish();

        // Checked on 2026-12-03 (#208): without continue-on-error, Dataverse answers a batch that stopped at a failure
        // with the failing operation's own status (404 for a missing record, 400 for an unknown column, the same for a
        // failed changeset) and the multipart body, which the HTTP transport throws as a DataverseException. With
        // continue-on-error the batch is 200.
        if (failure is not null && !continueOnError)
        {
            using var error = new HttpResponseMessage(failure.StatusCode) { Content = writer.CreateContent(responseBody) };
            throw DataverseException.CreateAsync(error).GetAwaiter().GetResult();
        }

        return new DataverseResponse(new HttpResponseMessage(HttpStatusCode.OK) { Content = writer.CreateContent(responseBody) });
    }

    // The route of every operation, found before any is run: an operation after a failure is not run, but one that no
    // route answers must still fail the test (#206), as it would if it were sent on its own.
    private Dictionary<FakeRequest, FakeRoute> FindRoutes(List<BatchFormat.Group> groups)
    {
        var routes = new Dictionary<FakeRequest, FakeRoute>(ReferenceEqualityComparer.Instance);
        lock (Sync)
        {
            foreach (var operation in groups.SelectMany(g => g.Operations))
                routes[operation] = Find(operation) ?? throw new InvalidOperationException(DescribeUnmatched(operation));
        }
        return routes;
    }

    private BatchFormat.OperationResult Execute(FakeRequest operation, FakeRoute route)
    {
        try
        {
            using var response = Answer(operation, route);
            var text = response.HasBody ? response.ReadStringAsync().GetAwaiter().GetResult() : string.Empty;
            var headers = response.Message.Headers.Select(h => (h.Key, string.Join(", ", h.Value)))
                .Concat(response.HasBody ? response.Message.Content.Headers.Select(h => (h.Key, string.Join(", ", h.Value))) : [])
                .ToList();
            return new BatchFormat.OperationResult(operation.ContentId, response.StatusCode, response.Message.ReasonPhrase, headers, text);
        }
        catch (DataverseException ex)
        {
            // A 304 has no body, so no content type either.
            List<(string, string)> headers = ex.RawResponse.Length > 0 ? [("Content-Type", "application/json; odata.metadata=minimal")] : [];
            if (ex.ActivityId != null)
                headers.Add(("REQ_ID", ex.ActivityId));
            return new BatchFormat.OperationResult(operation.ContentId, ex.StatusCode, null, headers, ex.RawResponse);
        }
    }

    internal static JsonObject? TryParseObject(string? body)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;
        try
        {
            return JsonNode.Parse(body) as JsonObject;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
