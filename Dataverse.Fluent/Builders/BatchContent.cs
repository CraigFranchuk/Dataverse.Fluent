using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// The multipart body of a <c>$batch</c> request, which also keeps the operations it was written from.
/// </summary>
/// <remarks>
/// <para>
/// Dataverse reads most request option headers only from the operation they are written in, so the headers of
/// <see cref="IDataverseClient.WithOptions(DataverseRequestOptions)"/> are written into every part as well as on the
/// <c>$batch</c> request. Checked on 2026-12-02 (#86): <c>MSCRM.SuppressDuplicateDetection</c> and
/// <c>MSCRM.SolutionUniqueName</c> apply in a part and are ignored on the <c>$batch</c> request, and the bypass and
/// flow headers are read in a part. Impersonation is the exception: <c>CallerObjectId</c> and <c>MSCRMCallerID</c> are
/// ignored in a part, and on the <c>$batch</c> request apply to every operation. Writing them into the parts too is
/// harmless, and keeps one rule for every header.
/// </para>
/// <para>
/// <see cref="RequestOptionsTransport"/> writes the headers into the parts when the request reaches it, with
/// <see cref="WithScopedHeaders"/>, wherever it sits among the transports the request passes through. A transport that
/// wraps another therefore only has to pass a request's <see cref="DataverseRequest.Content"/> on unchanged.
/// </para>
/// </remarks>
internal sealed class BatchContent : MultipartContent
{
    private readonly string _boundary;
    private readonly string _baseUrl;
    private readonly IReadOnlyList<BatchBuilder.BatchItem> _items;

    // Headers written into every part, under the operation's own. Null when no WithOptions transport has seen the batch.
    private readonly IReadOnlyDictionary<string, string>? _scopedHeaders;

    internal BatchContent(string boundary, string baseUrl, IReadOnlyList<BatchBuilder.BatchItem> items, IReadOnlyDictionary<string, string>? scopedHeaders = null)
        : base("mixed", boundary)
    {
        _boundary = boundary;
        _baseUrl = baseUrl.TrimEnd('/');
        _items = items;
        _scopedHeaders = scopedHeaders;

        foreach (var item in items)
        {
            switch (item)
            {
                // An empty changeset (NewChangeset() without a write after it) is not written.
                case BatchBuilder.ChangeSet { Requests.Count: > 0 } changeSet:
                    // Each changeset is a nested multipart body whose parts succeed or fail together.
                    var changesetContent = new MultipartContent("mixed", changeSet.Boundary);
                    foreach (var request in changeSet.Requests)
                        changesetContent.Add(CreatePart(request));
                    Add(changesetContent);
                    break;

                // Standalone GETs are written directly at the top level of the batch.
                case BatchBuilder.StandaloneItem standalone:
                    Add(CreatePart(standalone.Request));
                    break;
            }
        }
    }

    /// <summary>
    /// Whether every operation is a GET, so the batch changes nothing and can be sent again after a failure that
    /// leaves it unknown whether Dataverse processed it (see <see cref="DataverseResiliencePipeline.ShouldRetry"/>).
    /// </summary>
    internal bool IsReadOnly => _items.All(item => item switch
    {
        BatchBuilder.StandaloneItem standalone => standalone.Request.Method == HttpMethod.Get,
        BatchBuilder.ChangeSet changeSet => changeSet.Requests.Count == 0,
        _ => false
    });

    /// <summary>
    /// Returns the same batch with <paramref name="headers"/> written into every part. A header an operation sets
    /// itself takes precedence, and so does one already added by an earlier call: the request reaches the transport
    /// of the newest <c>WithOptions</c> call first.
    /// </summary>
    internal BatchContent WithScopedHeaders(IReadOnlyDictionary<string, string> headers)
        => new(_boundary, _baseUrl, _items, RequestOptionsTransport.Combine(headers, _scopedHeaders));

    private ByteArrayContent CreatePart(BatchBuilder.BatchRequest request)
    {
        // The multipart/HTTP grammar requires CRLF line endings. StringBuilder.AppendLine emits
        // Environment.NewLine ("\n" on Linux/containers), which produces malformed batch parts,
        // so line breaks are written explicitly as "\r\n".
        const string Crlf = "\r\n";
        var sb = new StringBuilder();

        // HTTP request line. The URL is resolved as the transport resolves a direct request's, so a rooted URL that
        // already holds the API path (/api/data/v9.2/accounts) does not get it twice.
        //
        // The URL is written as it was given, not percent-encoded. Checked on 2026-12-02 (#161): Dataverse reads a
        // request line holding raw spaces and raw non-ASCII text (UTF-8) exactly as it reads the encoded form
        // (%20, + and %C3%A9 all found the same record), so a URL that works as a direct request works here. Encoding
        // it here would instead double-encode a URL the caller had already encoded. A raw '#' starts a fragment, as
        // it does in a direct request.
        sb.Append(CultureInfo.InvariantCulture, $"{request.Method} {_baseUrl}/{RequestUrl.ToRelative(_baseUrl, request.RelativeUrl)} HTTP/1.1").Append(Crlf);

        foreach (var (name, value) in PartHeaders(request))
            sb.Append(CultureInfo.InvariantCulture, $"{name}: {value}").Append(Crlf);

        // GET requests (e.g., standalone retrieves) have no request body and must not declare a
        // JSON content type. Write operations within a changeset send a JSON payload, written straight to UTF-8
        // rather than to a string that is encoded again (#329).
        byte[]? json = null;
        if (request.Payload != null)
        {
            json = JsonSerializer.SerializeToUtf8Bytes(request.Payload);
            sb.Append("Content-Type: application/json").Append(Crlf);
            sb.Append(CultureInfo.InvariantCulture, $"Content-Length: {json.Length}").Append(Crlf);
        }

        sb.Append(Crlf); // Empty line between the headers and the body

        // The request line and headers in UTF-8, as the URL may hold raw non-ASCII text, then the body.
        var head = sb.ToString();
        var part = new byte[Encoding.UTF8.GetByteCount(head) + (json?.Length ?? 0)];
        var written = Encoding.UTF8.GetBytes(head, part);
        json?.CopyTo(part, written);

        // A ByteArrayContent, so the batch can be sent again after a 401 or by a retry (see
        // DataverseAuthenticationHandler.IsReplayable).
        var partContent = new ByteArrayContent(part);
        partContent.Headers.ContentType = new MediaTypeHeaderValue("application/http");
        partContent.Headers.Add("Content-Transfer-Encoding", "binary");

        // Content-ID is a header of the MIME part, not of the HTTP request inside it: that is where the
        // OData batch format defines it and where Dataverse resolves $<content-id> references from.
        partContent.Headers.Add("Content-ID", request.ContentId.ToString(CultureInfo.InvariantCulture));

        return partContent;
    }

    // The headers of one part: the scoped headers from WithOptions, then the operation's own, which take precedence.
    private IEnumerable<KeyValuePair<string, string>> PartHeaders(BatchBuilder.BatchRequest request)
    {
        if (_scopedHeaders == null)
            return request.Headers ?? Enumerable.Empty<KeyValuePair<string, string>>();

        return RequestOptionsTransport.Combine(_scopedHeaders, request.Headers);
    }
}
