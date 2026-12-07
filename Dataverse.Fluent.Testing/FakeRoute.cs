using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Testing;

/// <summary>
/// A route of a <see cref="FakeDataverseTransport"/>: which requests it answers, and how. Created by
/// <see cref="FakeDataverseTransport.On(HttpMethod, string)"/> and its shortcuts.
/// </summary>
/// <remarks>
/// <para>
/// Each <c>Respond…</c> or <c>Throw…</c> call queues one response. The first matching request gets the first, the
/// next request the second, and the last one repeats for every request after that. A route without a response fails
/// the request that matches it, so a test cannot pass by accident.
/// </para>
/// <para>
/// The methods return the route, so the responses chain:
/// <c>fake.OnGet("accounts").RespondWithEntities(page1, nextLink).RespondWithEntities(page2)</c>.
/// </para>
/// </remarks>
public sealed class FakeRoute
{
    private readonly FakeDataverseTransport _transport;
    private readonly Regex? _path;
    private readonly bool _answersBatch;
    private readonly List<Func<FakeRequest, bool>> _conditions = [];
    private readonly List<Func<FakeRequest, DataverseResponse>> _responses = [];
    private readonly List<FakeRequest> _requests = [];
    private int _next;

    // The conditions added with When; a predicate route's own predicate is not one of them.
    private int _whenConditions;

    internal FakeRoute(FakeDataverseTransport transport, HttpMethod? method, string? pathPattern, Func<FakeRequest, bool>? predicate)
    {
        _transport = transport;
        Method = method;
        PathPattern = pathPattern;
        _path = pathPattern is null ? null : ToRegex(pathPattern);
        _answersBatch = pathPattern is not null && pathPattern.TrimStart('/').Equals("$batch", StringComparison.Ordinal);
        if (predicate != null)
            _conditions.Add(predicate);
    }

    /// <summary>The HTTP method the route answers, or <see langword="null"/> for any.</summary>
    public HttpMethod? Method { get; }

    /// <summary>The path pattern the route answers, or <see langword="null"/> for a route matched by a predicate only.</summary>
    public string? PathPattern { get; }

    /// <summary>The requests this route answered, in order.</summary>
    public IReadOnlyList<FakeRequest> Requests
    {
        get
        {
            lock (_transport.Sync)
                return [.. _requests];
        }
    }

    /// <summary>
    /// Narrows the route to requests that also satisfy <paramref name="condition"/>, for example a query option:
    /// <c>.When(r =&gt; r.GetQueryOption("$filter")?.Contains("statecode") == true)</c>.
    /// </summary>
    public FakeRoute When(Func<FakeRequest, bool> condition)
    {
        ArgumentNullException.ThrowIfNull(condition);
        lock (_transport.Sync)
        {
            _conditions.Add(condition);
            _whenConditions++;
        }
        return this;
    }

    /// <summary>Queues a response built from the request.</summary>
    /// <param name="responder">Builds the response. It may also throw, for example a <see cref="DataverseException"/>.
    /// A response whose status is not a success is thrown as a <see cref="DataverseException"/>, as the HTTP transport
    /// does.</param>
    public FakeRoute Respond(Func<FakeRequest, DataverseResponse> responder)
    {
        ArgumentNullException.ThrowIfNull(responder);
        lock (_transport.Sync)
            _responses.Add(responder);
        return this;
    }

    /// <summary>Queues a response with a JSON body.</summary>
    /// <param name="body">The body; <see langword="null"/> responds without one.</param>
    /// <param name="statusCode">The status code. Default: 200 OK. A status that is not a success, such as 404 with an
    /// OData error body, is thrown as a <see cref="DataverseException"/> read from the body, as the HTTP transport
    /// does; <see cref="RespondWithError"/> builds the usual error body for you.</param>
    public FakeRoute RespondWithJson(JsonNode? body, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        // Serialized once: the response is created fresh for every request, and the caller may change the node later.
        var text = body?.ToJsonString();
        return Respond(_ => DataverseResponse.FromJson(text is null ? null : JsonNode.Parse(text), statusCode));
    }

    /// <summary>
    /// Queues a response with one record, written in the shape Dataverse returns it (see
    /// <see cref="DataverseResponse.FromEntity{T}"/>): for a retrieve, an action or function result, or a create or
    /// upsert that asked for the record back.
    /// </summary>
    /// <param name="entity">The record.</param>
    /// <param name="statusCode">The status code. Default: 200 OK. Use 201 Created for a create or an upsert that
    /// created the record.</param>
    /// <param name="etag">The record's <c>@odata.etag</c>, read by <c>RetrieveWithMetadataAsync</c>; optional.</param>
    public FakeRoute RespondWithEntity<T>(T entity, HttpStatusCode statusCode = HttpStatusCode.OK, string? etag = null)
    {
        ArgumentNullException.ThrowIfNull(entity);

        var json = ToJson(DataverseResponse.FromEntity(entity));
        if (etag != null)
            json["@odata.etag"] = etag;

        return RespondWithJson(json, statusCode);
    }

    /// <summary>
    /// Queues a response with a page of records (<c>{ "value": [...] }</c>), for a query, FetchXML or a delta query.
    /// A page that is not the last says so the way its kind of query reads it: <paramref name="nextLink"/> for a query
    /// or a delta query, <paramref name="moreRecords"/> for FetchXML. The last page of a delta query carries
    /// <paramref name="deltaLink"/>.
    /// </summary>
    /// <param name="entities">The records.</param>
    /// <param name="nextLink">The <c>@odata.nextLink</c> of a page of a query or delta query that is not the last. The
    /// request that follows it has the same path, so queue the next page on the same route. Give the link a
    /// <c>$skiptoken</c>, as in <c>$"{fake.BaseUrl}/accounts?$skiptoken=2"</c>: the page's
    /// <c>ContinuationToken</c> is taken from it.</param>
    /// <param name="totalCount">The <c>@odata.count</c>, for a query that asked for it.</param>
    /// <param name="deltaLink">The <c>@odata.deltaLink</c> of the last page of a delta query, read as
    /// <c>DeltaResults.DeltaLink</c>: the whole URL, holding a <c>$deltatoken</c>, such as
    /// <c>$"{fake.BaseUrl}/accounts?$deltatoken=1"</c>.</param>
    /// <param name="moreRecords">Whether a FetchXML query has another page: the response carries
    /// <c>@Microsoft.Dynamics.CRM.morerecords</c> and a paging cookie of its own, so the query asks for the next page,
    /// which the same route answers. Assert on the page with the request's <c>fetchXml</c> query option.</param>
    /// <exception cref="ArgumentException">More than one of <paramref name="nextLink"/>, <paramref name="deltaLink"/>
    /// and <paramref name="moreRecords"/> is given: a page has one of them at most.</exception>
    public FakeRoute RespondWithEntities<T>(
        IEnumerable<T> entities, string? nextLink = null, long? totalCount = null, string? deltaLink = null, bool moreRecords = false)
    {
        ArgumentNullException.ThrowIfNull(entities);
        if ((nextLink is null ? 0 : 1) + (deltaLink is null ? 0 : 1) + (moreRecords ? 1 : 0) > 1)
            throw new ArgumentException(
                "A page has one of nextLink (a query or delta query with more pages), deltaLink (the last page of a delta " +
                "query) and moreRecords (a FetchXML query with more pages) at most.", nameof(moreRecords));

        var json = ToJson(DataverseResponse.FromEntities(entities, nextLink, totalCount));
        if (deltaLink != null)
            json["@odata.deltaLink"] = deltaLink;
        if (!moreRecords)
            return RespondWithJson(json);

        // Each page gets a cookie of its own: the library stops a query that is handed one it has already used.
        var text = json.ToJsonString();
        return Respond(request =>
        {
            var page = JsonNode.Parse(text)!.AsObject();
            page["@Microsoft.Dynamics.CRM.morerecords"] = true;
            page["@Microsoft.Dynamics.CRM.fetchxmlpagingcookie"] = PagingCookie(request);
            return DataverseResponse.FromJson(page);
        });
    }

    // The annotation Dataverse sends with a FetchXML page that is not the last: a cookie element whose pagingcookie
    // attribute is URL-encoded twice and names the next page.
    private static string PagingCookie(FakeRequest request)
    {
        var page = 1;
        try
        {
            if (request.GetQueryOption("fetchXml") is { } fetchXml
                && int.TryParse((string?)XElement.Parse(fetchXml).Attribute("page"), out var requested))
                page = requested;
        }
        catch (System.Xml.XmlException)
        {
            // Not a FetchXML query: the first page.
        }

        var cookie = $"<cookie page=\"{page}\"><fake id=\"{Guid.NewGuid()}\" /></cookie>";
        return new XElement("cookie",
            new XAttribute("pagenumber", page + 1),
            new XAttribute("pagingcookie", Uri.EscapeDataString(Uri.EscapeDataString(cookie))),
            new XAttribute("istracking", "False")).ToString(SaveOptions.DisableFormatting);
    }

    /// <summary>
    /// Queues the response to a create (or upsert) without the record: 204 No Content with the record's URL in the
    /// <c>OData-EntityId</c> header, which is where <c>CreateAsync</c> reads the new ID from.
    /// </summary>
    /// <param name="id">The new record's ID. When omitted each request gets a new ID.</param>
    /// <remarks>A request that asked for the record back (<c>ReturnRepresentation()</c>, sent as
    /// <c>Prefer: return=representation</c>) throws <see cref="InvalidOperationException"/>: Dataverse answers it with
    /// the record, so answer it with <see cref="RespondWithEntity{T}"/> and 201 Created.</remarks>
    public FakeRoute RespondWithCreated(Guid? id = null)
        => Respond(request =>
        {
            if (request.GetHeader("Prefer")?.Contains("return=representation", StringComparison.OrdinalIgnoreCase) == true)
                throw new InvalidOperationException(
                    $"{request} asked for the record back (Prefer: return=representation), which Dataverse answers with 201 " +
                    "and the record, not with RespondWithCreated's 204. Answer it with RespondWithEntity(record, HttpStatusCode.Created).");

            var recordId = id ?? Guid.NewGuid();
            // A create is POST accounts; an upsert is PATCH accounts(<key>), whose key is replaced by the ID.
            var path = request.Path;
            var keyStart = path.IndexOf('(', StringComparison.Ordinal);
            var entitySet = keyStart < 0 ? path : path[..keyStart];
            return DataverseResponse.Empty(entityUrl: $"{_transport.BaseUrl}/{entitySet}({recordId})");
        });

    /// <summary>
    /// Queues the response to a <c>CreateMultiple</c> (<c>client.Bulk&lt;T&gt;().CreateAsync</c>): one new ID per record in
    /// the request's <c>Targets</c>.
    /// </summary>
    public FakeRoute RespondWithBulkCreated()
        => Respond(request =>
        {
            var count = request.Payload?["Targets"] is JsonArray targets ? targets.Count : 0;
            var ids = new JsonArray([.. Enumerable.Range(0, count).Select(_ => (JsonNode?)Guid.NewGuid().ToString())]);
            return DataverseResponse.FromJson(new JsonObject { ["Ids"] = ids });
        });

    /// <summary>Queues a 204 No Content response, as Dataverse returns for an update, a delete or an association.</summary>
    public FakeRoute RespondWithNoContent()
        => Respond(_ => DataverseResponse.Empty());

    /// <summary>
    /// Queues a Dataverse error: the request throws <see cref="DataverseException"/> with this status, error code and
    /// message, as the HTTP transport does. Inside a <c>$batch</c> the operation fails instead.
    /// </summary>
    /// <param name="statusCode">The status code, e.g. 404 Not Found or 412 Precondition Failed.</param>
    /// <param name="errorCode">The Dataverse error code, e.g. <c>0x80040217</c>; optional.</param>
    /// <param name="message">The error message; optional.</param>
    public FakeRoute RespondWithError(HttpStatusCode statusCode, string? errorCode = null, string? message = null)
        => Respond(_ => throw CreateError(statusCode, errorCode, message));

    /// <summary>
    /// Queues an exception thrown in place of a response, for a failure that never reached Dataverse:
    /// <see cref="HttpRequestException"/> for a network error, <see cref="TimeoutException"/>, and so on.
    /// </summary>
    public FakeRoute Throw(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return Respond(_ => throw exception);
    }

    /// <summary>
    /// Returns <c>METHOD pattern</c>, followed by <c>(when …)</c> for a route narrowed with <see cref="When"/>; a route
    /// matched by a predicate is <c>* (predicate)</c>.
    /// </summary>
    public override string ToString()
        => $"{Method?.Method ?? "*"} {PathPattern ?? "(predicate)"}{(_whenConditions > 0 ? " (when …)" : string.Empty)}";

    internal bool Matches(FakeRequest request)
        => MatchesMethodAndPath(request) && _conditions.TrueForAll(c => c(request));

    // Whether a route with a path pattern and When conditions matches the request's method and path but a condition
    // rejects it, so the unmatched-request message can say which part did not match.
    internal bool IsRejectedByACondition(FakeRequest request)
        => _path != null && _whenConditions > 0 && MatchesMethodAndPath(request) && !_conditions.TrueForAll(c => c(request));

    private bool MatchesMethodAndPath(FakeRequest request)
    {
        if (Method != null && Method != request.Method)
            return false;

        // A $batch request is answered operation by operation unless a route names it: a wildcard or predicate route
        // set up for other requests (OnPost("*"), On(r => r.Method == HttpMethod.Post)) must not answer it whole.
        if (request.IsBatch && !_answersBatch)
            return false;

        return _path == null || _path.IsMatch(request.Path);
    }

    // Called under the transport's lock: records the request and picks its response.
    internal Func<FakeRequest, DataverseResponse>? Take(FakeRequest request)
    {
        _requests.Add(request);
        if (_responses.Count == 0)
            return null;

        var responder = _responses[Math.Min(_next, _responses.Count - 1)];
        _next++;
        return responder;
    }

    internal static DataverseException CreateError(HttpStatusCode statusCode, string? errorCode, string? message)
    {
        var error = new JsonObject();
        if (errorCode != null)
            error["code"] = errorCode;
        error["message"] = message ?? $"The fake transport returned {(int)statusCode} ({statusCode}).";

        using var response = new HttpResponseMessage(statusCode)
        {
            Content = new StringContent(new JsonObject { ["error"] = error }.ToJsonString(), Encoding.UTF8, "application/json")
        };
        // A request ID, as Dataverse sends, so code that logs DataverseException.ActivityId has one.
        response.Headers.TryAddWithoutValidation("x-ms-service-request-id", Guid.NewGuid().ToString());

        // The response is in memory, so creating the exception completes synchronously.
        return DataverseException.CreateAsync(response).GetAwaiter().GetResult();
    }

    private static JsonObject ToJson(DataverseResponse response)
    {
        using (response)
            return (JsonObject)JsonNode.Parse(response.Message.Content.ReadAsStringAsync().GetAwaiter().GetResult())!;
    }

    // "*" matches any text within one path segment and "**" any text at all; everything else is literal and compared
    // with its case, as Dataverse compares it. Checked on 2026-12-03 (#205): Accounts, WhoAmI as whoami, a bound
    // function's Microsoft.Dynamics.CRM namespace or name, a parameter name, a navigation property and an
    // EntityDefinitions key in another case are each a 404 or 400 (0x80060888), so a route that ignored case would let
    // a test pass on a request that fails against Dataverse.
    private static Regex ToRegex(string pathPattern)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pathPattern);
        ThrowIfNeverMatches(pathPattern);
        var escaped = Regex.Escape(pathPattern.TrimStart('/'))
            .Replace("\\*\\*", ".*", StringComparison.Ordinal)
            .Replace("\\*", "[^/]*", StringComparison.Ordinal);
        return new Regex($"^{escaped}$", RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1));
    }

    // A pattern is matched against FakeRequest.Path, which is relative, decoded, without the query and never ends in
    // '/'. A pathPattern that holds one of those can never match, so it is refused rather than left to fail as unmatched.
    private static void ThrowIfNeverMatches(string pathPattern)
    {
        if (pathPattern.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || pathPattern.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException(
                $"The path pathPattern '{pathPattern}' is a URL; a route matches the path relative to the base URL, such as 'accounts'.",
                nameof(pathPattern));

        if (pathPattern.Length > 1 && pathPattern.EndsWith('/'))
            throw new ArgumentException(
                $"The path pathPattern '{pathPattern}' ends in '/', which no request path does. Leave it out, or use '**' for what follows.",
                nameof(pathPattern));

        // A '?' inside parentheses is part of a key or parameter value; outside them it starts a query.
        var depth = 0;
        foreach (var c in pathPattern)
        {
            if (c == '(')
                depth++;
            else if (c == ')' && depth > 0)
                depth--;
            else if (c == '?' && depth == 0)
                throw new ArgumentException(
                    $"The path pathPattern '{pathPattern}' holds a query; a route matches the path only. Match a query option with " +
                    "When(r => r.GetQueryOption(\"$top\") == \"1\").",
                    nameof(pathPattern));
        }
    }
}
