using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Sends a builder's request, inside a <c>$batch</c> when Dataverse would reject it as a direct request. In a batch
/// the request's URL travels in the body, which is not subject to the limits IIS applies to a request line. The caller
/// gets the same response as from a direct request (the operation's status, headers and body), or the same
/// <see cref="DataverseException"/>.
/// </summary>
/// <remarks>
/// <para>
/// A request is batched when, as confirmed against Dataverse on 2026-11-18:
/// <list type="bullet">
/// <item>Its full URL is longer than <see cref="MaxDirectUrlLength"/>. A direct GET failed above 29,725 characters
/// (400, then 414), well below the documented 32,768; inside <c>$batch</c> a URL of up to 64,000 characters worked.
/// For example, a filter with about 700 IDs in an <c>In</c> list, or a FetchXML query with about 500.</item>
/// <item>Its path holds an alternate key containing <c>&amp;</c>, <c>?</c> or <c>+</c>, which IIS rejects in a path
/// with an HTML error page. Every other ASCII punctuation character in a key works in a direct request (checked
/// 2026-12-02, #84): <c>" &lt; &gt; ^ ` { | }</c>, which .NET percent-encodes, and <c>: * [ ] ~ ! $ ; = , @</c>, which
/// it does not. <c>/</c> and <c>\</c> fail by any route and are rejected by <see cref="AlternateKeyFormatter"/>.</item>
/// <item>Its path holds an alternate key containing <c>%</c> followed by two hex digits, such as <c>a%20b</c>. Encoded
/// as <c>%2520</c>, it decodes to a further escape, which IIS rejects as double escaping with an HTML 404 (checked
/// 2026-12-02, #136). A <c>%</c> followed by anything else, as in <c>50%</c> or <c>a%zz</c>, works directly.</item>
/// </list>
/// </para>
/// <para>
/// A URL longer than <see cref="MaxBatchedUrlLength"/> cannot be sent at all: Dataverse fails to parse it even inside a
/// batch ("Invalid URI: The Uri string is too long"). On 2026-12-02 (#85) a URL of 65,219 characters worked inside
/// <c>$batch</c> and one of 65,220 failed. A percent-encoded URL can be somewhat longer (65,398 worked; 70,000 failed),
/// so the limit is set by the worst case, a URL with nothing encoded.
/// </para>
/// <para>
/// The link to a query's next page is longer than the query's own URL: an OData next link repeats the query and adds
/// a <c>$skiptoken</c>, and a FetchXML page after the first adds a <c>paging-cookie</c>. Both hold the first and last
/// values of the page's ordering columns, encoded several times over. Measured on 2026-12-02 (#85): ordered by the
/// primary key, 320 characters longer for OData and 279 for FetchXML; ordered by a 155-character name, about 3,500. So
/// a request the library builds is held <see cref="NextPageAllowance"/> below the limit, and only a next page may use
/// it: a query that is too long then fails before its first row is returned, not after.
/// </para>
/// </remarks>
internal static class RequestSender
{
    /// <summary>The longest full URL sent directly. Leaves a margin below the 29,725 measured, for longer host names.</summary>
    internal const int MaxDirectUrlLength = 28_000;

    /// <summary>The longest full URL sent at all, inside <c>$batch</c>. Leaves a margin below the 65,219 measured.</summary>
    internal const int MaxBatchedUrlLength = 65_000;

    /// <summary>
    /// How far below <see cref="MaxBatchedUrlLength"/> a request's own URL is held, so that the link to its next page,
    /// which is longer, can still be sent.
    /// </summary>
    internal const int NextPageAllowance = 1_000;

    /// <summary>Sends <paramref name="request"/>, through <c>$batch</c> when a direct request would be rejected.</summary>
    /// <exception cref="InvalidOperationException">The URL is too long to send even inside <c>$batch</c>.</exception>
    public static Task<DataverseResponse> SendAsync(IDataverseTransport transport, DataverseRequest request, CancellationToken ct)
        => SendAsync(transport, request, nextPage: false, ct);

    /// <summary>Sends <paramref name="request"/>, through <c>$batch</c> when a direct request would be rejected.</summary>
    /// <param name="transport">The transport to send it with.</param>
    /// <param name="request">The request.</param>
    /// <param name="nextPage">
    /// Whether the request fetches a page after a query's first (its URL is a next link, or holds a paging cookie), so
    /// its URL may use the <see cref="NextPageAllowance"/>.
    /// </param>
    /// <param name="ct">Cancellation token.</param>
    /// <exception cref="InvalidOperationException">The URL is too long to send even inside <c>$batch</c>.</exception>
    public static Task<DataverseResponse> SendAsync(IDataverseTransport transport, DataverseRequest request, bool nextPage, CancellationToken ct)
        => NeedsBatch(transport, request, nextPage) ? SendInBatchAsync(transport, request, ct) : transport.SendAsync(request, ct);

    /// <summary>Sends a request and returns its body as a <see cref="JsonObject"/> (empty when there is no body).</summary>
    public static async Task<JsonObject> ExecuteJsonAsync(IDataverseTransport transport, HttpMethod method, string url,
        JsonObject? payload, IDictionary<string, string>? headers, CancellationToken ct)
    {
        using var response = await SendAsync(transport, CreateRequest(method, url, payload, headers), nextPage: false, ct).ConfigureAwait(false);
        return await response.ReadJsonObjectAsync(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// The error code of a 404 for a record that does not exist ("account With Id = ... Does Not Exist"). Checked on
    /// 2026-12-02 for a retrieve and for a DELETE inside a batch (<c>ErrorModelTests</c>). For a direct DELETE it
    /// needs a live check: the status was confirmed, the code is asserted by a test in <c>WriteResponseTests</c> that
    /// has not been run since it was written (#349).
    /// </summary>
    internal const string RecordDoesNotExistCode = "0x80040217";

    /// <summary>
    /// The error code of a 404 for an alternate key that matches no record ("A record with the specified key values
    /// does not exist in account entity"). Checked 2026-12-06 for a direct DELETE by alternate key
    /// (<c>DeleteContractTests</c>).
    /// </summary>
    internal const string KeyMatchesNoRecordCode = "0x80060891";

    /// <summary>
    /// Sends the DELETE of one record. A record that is already gone is a success: the caller asked for it to be gone,
    /// and a delete that is sent again after a failure finds it so (#349).
    /// </summary>
    /// <remarks>
    /// Only a 404 that says the record does not exist counts: <see cref="RecordDoesNotExistCode"/> for a record
    /// addressed by its ID, <see cref="KeyMatchesNoRecordCode"/> for one addressed by an alternate key. A 404 for
    /// anything else, such as an entity set that does not exist (<c>0x80060888</c>, checked 2026-12-06), is still
    /// thrown: it is a mistake in the request, not a record already deleted.
    /// </remarks>
    public static async Task DeleteRecordAsync(IDataverseTransport transport, DataverseRequest request, CancellationToken ct)
    {
        try
        {
            using var response = await SendAsync(transport, request, ct).ConfigureAwait(false);
        }
        catch (DataverseException ex) when (IsRecordDoesNotExist(ex))
        {
            // Only the path, as the transport logs it: a delete has no query string.
            var query = request.Url.IndexOf('?', StringComparison.Ordinal);
            transport.Logger.LogInformation(
                "Dataverse delete: {Url} does not exist, so there was nothing to delete",
                query >= 0 ? request.Url[..query] : request.Url);
        }
    }

    private static bool IsRecordDoesNotExist(DataverseException ex)
        => ex.StatusCode == System.Net.HttpStatusCode.NotFound
           && (string.Equals(ex.ErrorCode, RecordDoesNotExistCode, StringComparison.OrdinalIgnoreCase)
               || string.Equals(ex.ErrorCode, KeyMatchesNoRecordCode, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Sends a GET and parses its body into a <see cref="JsonDocument"/>, which the caller disposes, or returns
    /// <see langword="null"/> when there is no body. With <c>nextPage</c>, it fetches a page after a query's first (see
    /// <see cref="SendAsync(IDataverseTransport, DataverseRequest, bool, CancellationToken)"/>).
    /// </summary>
    public static async Task<JsonDocument?> ExecuteJsonDocumentAsync(IDataverseTransport transport, string url,
        IDictionary<string, string>? headers, bool nextPage, CancellationToken ct)
    {
        using var response = await SendAsync(transport, CreateRequest(HttpMethod.Get, url, null, headers), nextPage, ct).ConfigureAwait(false);
        return await response.ReadJsonDocumentAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Sends a request and deserializes its body to <typeparamref name="TResult"/>.</summary>
    public static Task<TResult?> ExecuteAsync<TResult>(IDataverseTransport transport, HttpMethod method, string url,
        IDictionary<string, string>? headers, CancellationToken ct)
        => ExecuteAsync<TResult>(transport, method, url, headers, nextPage: false, ct);

    /// <summary>
    /// Sends a request and deserializes its body to <typeparamref name="TResult"/>. With <c>nextPage</c>, it fetches a
    /// page after a query's first (see <see cref="SendAsync(IDataverseTransport, DataverseRequest, bool, CancellationToken)"/>).
    /// </summary>
    public static async Task<TResult?> ExecuteAsync<TResult>(IDataverseTransport transport, HttpMethod method, string url,
        IDictionary<string, string>? headers, bool nextPage, CancellationToken ct)
    {
        using var response = await SendAsync(transport, CreateRequest(method, url, null, headers), nextPage, ct).ConfigureAwait(false);
        return await response.ReadAsync<TResult>(ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Whether the request must be sent inside <c>$batch</c>: its full URL is too long for a direct request, or its path
    /// holds an encoded <c>&amp;</c>, <c>?</c> or <c>+</c>, or an encoded <c>%</c> followed by two hex digits, which only
    /// a percent-encoded alternate-key value puts there.
    /// </summary>
    /// <param name="transport">The transport it is sent with, whose base URL is part of its length.</param>
    /// <param name="request">The request.</param>
    /// <param name="nextPage">Whether the request fetches a page after a query's first, so it may be longer.</param>
    /// <exception cref="InvalidOperationException">The URL is too long to send even inside <c>$batch</c>.</exception>
    internal static bool NeedsBatch(IDataverseTransport transport, DataverseRequest request, bool nextPage = false)
    {
        // A raw body (a $batch itself, a file) cannot be nested in a batch.
        if (request.Content != null)
            return false;

        // Measured as it is sent: the transport sends every form of URL, an absolute one on another host included, as
        // {BaseUrl}/{relative}.
        var relative = RequestUrl.ToRelative(transport.BaseUrl, request.Url);
        var fullLength = transport.BaseUrl.TrimEnd('/').Length + 1 + relative.Length;
        if (nextPage && fullLength > MaxBatchedUrlLength)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                "The request for the next page is {0:N0} characters, more than Dataverse accepts even inside $batch (about " +
                "{1:N0}). Dataverse makes it longer than the query by adding the first and last values of the columns the " +
                "query is ordered by, so ordering by a long text column can push it over. Order by shorter columns, or split " +
                "a long In() list or FetchXML condition into several queries and combine the results.",
                fullLength, MaxBatchedUrlLength));
        }

        if (!nextPage && fullLength > MaxBatchedUrlLength - NextPageAllowance)
        {
            throw new InvalidOperationException(string.Format(CultureInfo.InvariantCulture,
                "The request URL is {0:N0} characters, more than can be sent even inside $batch (about {1:N0}, which " +
                "leaves room for the longer request for a next page). Split a long In() list or FetchXML condition into " +
                "several queries and combine the results.",
                fullLength, MaxBatchedUrlLength - NextPageAllowance));
        }

        if (fullLength > MaxDirectUrlLength)
            return true;

        var query = relative.IndexOf('?', StringComparison.Ordinal);
        var path = query >= 0 ? relative[..query] : relative;
        return path.Contains("%26", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%3F", StringComparison.OrdinalIgnoreCase)
            || path.Contains("%2B", StringComparison.OrdinalIgnoreCase)
            || HoldsDoubleEscape(path);
    }

    // An encoded % followed by two hex digits: a key holding text such as "a%20b", which IIS rejects as double escaping.
    private static bool HoldsDoubleEscape(string path)
    {
        for (var i = path.IndexOf("%25", StringComparison.Ordinal); i >= 0; i = path.IndexOf("%25", i + 3, StringComparison.Ordinal))
        {
            if (i + 4 < path.Length && char.IsAsciiHexDigit(path[i + 3]) && char.IsAsciiHexDigit(path[i + 4]))
                return true;
        }

        return false;
    }

    private static async Task<DataverseResponse> SendInBatchAsync(IDataverseTransport transport, DataverseRequest request, CancellationToken ct)
    {
        var relative = new DataverseRequest(request.Method, RequestUrl.ToRelative(transport.BaseUrl, request.Url)) { Payload = request.Payload };
        foreach (var (name, value) in request.Headers)
            relative.Headers[name] = value;

        using var activity = DataverseTelemetry.Source.StartActivity("Dataverse Request Sent In Batch");
        activity?.SetTag("dataverse.batched.method", request.Method.ToString());
        activity?.SetTag("dataverse.batched.url_length", transport.BaseUrl.TrimEnd('/').Length + 1 + relative.Url.Length);

        var result = await new BatchBuilder(transport).Add(relative).ExecuteAsync(ct).ConfigureAwait(false);
        if (result.Results.Count != 1)
            throw new InvalidOperationException($"Dataverse returned {result.Results.Count} results for a batch of one request ({request.Method} {relative.Url[..Math.Min(200, relative.Url.Length)]}).");

        var operation = result.Results[0];
        if (!operation.IsSuccess)
            throw operation.Error ?? DataverseException.FromBatchOperation(operation);

        return new DataverseResponse(ToResponseMessage(operation));
    }

    // The operation's response as a direct request would have received it: its status, body and headers.
    private static HttpResponseMessage ToResponseMessage(BatchOperationResult operation)
    {
        var message = new HttpResponseMessage(operation.StatusCode);
        if (!string.IsNullOrEmpty(operation.Body))
            message.Content = new StringContent(operation.Body, Encoding.UTF8, "application/json");

        foreach (var (name, value) in operation.Headers)
        {
            // The body is held as text, so its length is recomputed; a part's own framing headers do not apply.
            if (name.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Transfer-Encoding", StringComparison.OrdinalIgnoreCase))
                continue;

            if (message.Headers.TryAddWithoutValidation(name, value))
                continue;

            // A content header, such as the text/plain of a $count. It replaces the default set above.
            message.Content.Headers.Remove(name);
            message.Content.Headers.TryAddWithoutValidation(name, value);
        }

        // A result built without headers (by a caller of the public constructor) still reports the record it addressed.
        if (operation.Location != null && ODataEntityId.GetEntityUrl(message) is null)
            message.Headers.TryAddWithoutValidation(ODataEntityId.HeaderName, operation.Location);

        return message;
    }

    private static DataverseRequest CreateRequest(HttpMethod method, string url, JsonObject? payload, IDictionary<string, string>? headers)
    {
        var request = new DataverseRequest(method, url) { Payload = payload };
        if (headers != null)
        {
            foreach (var (name, value) in headers)
                request.Headers[name] = value;
        }
        return request;
    }
}
