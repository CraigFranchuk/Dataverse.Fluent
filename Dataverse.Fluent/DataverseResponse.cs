using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent;

/// <summary>
/// A successful response from the Dataverse Web API: the status, headers and body. A transport returns
/// one only for a successful request; failures are thrown as <see cref="Models.DataverseException"/>.
/// </summary>
/// <remarks>
/// The caller owns the response and must dispose it. The body can be read more than once, so a transport decorator
/// can inspect it before returning the response. A test fake creates one with
/// <see cref="FromJson"/> or <see cref="Empty"/>.
/// </remarks>
public sealed class DataverseResponse : IDisposable
{
    /// <summary>
    /// Wraps an HTTP response. The <see cref="DataverseResponse"/> takes ownership of it.
    /// </summary>
    public DataverseResponse(HttpResponseMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        Message = message;
    }

    /// <summary>
    /// Creates a response with a JSON body, for transports that are not HTTP (such as test fakes).
    /// </summary>
    /// <param name="body">The body; <see langword="null"/> creates a response without one.</param>
    /// <param name="statusCode">The status code. Default: 200 OK.</param>
    public static DataverseResponse FromJson(JsonNode? body, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        var message = new HttpResponseMessage(statusCode);
        if (body != null)
            message.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");

        return new DataverseResponse(message);
    }

    /// <summary>
    /// Creates a response whose body is one record in the shape Dataverse returns it, for transports that are not
    /// HTTP (such as test fakes). The builders read it back into <typeparamref name="T"/>.
    /// </summary>
    /// <typeparam name="T">The record's type: a mapped POCO, or any type a builder reads (an action's response).</typeparam>
    /// <param name="entity">The record. Columns are written under the names a read expects: mapped names, lookups as
    /// <c>_x_value</c>, and a <see cref="DataverseReference"/> with its <c>lookuplogicalname</c> annotation.</param>
    /// <param name="statusCode">The status code. Default: 200 OK. A create or upsert that returns the record uses 201
    /// Created.</param>
    /// <example>
    /// <code>
    /// return DataverseResponse.FromEntity(new Account { AccountId = id, Name = "Contoso" });
    /// </code>
    /// </example>
    public static DataverseResponse FromEntity<T>(T entity, HttpStatusCode statusCode = HttpStatusCode.OK)
    {
        ArgumentNullException.ThrowIfNull(entity);
        return FromJson(SerializeRecord(entity), statusCode);
    }

    /// <summary>
    /// Creates a response whose body is a collection of records (<c>{ "value": [...] }</c>) in the shape Dataverse
    /// returns it, for transports that are not HTTP (such as test fakes). See <see cref="FromEntity{T}"/>.
    /// </summary>
    /// <typeparam name="T">The records' type.</typeparam>
    /// <param name="entities">The records of this page.</param>
    /// <param name="nextLink">The <c>@odata.nextLink</c> of a page that is not the last, or <see langword="null"/>.
    /// It may be absolute or relative to the transport's base URL.</param>
    /// <param name="totalCount">The <c>@odata.count</c>, for a query that requested it, or <see langword="null"/>.</param>
    public static DataverseResponse FromEntities<T>(IEnumerable<T> entities, string? nextLink = null, long? totalCount = null)
    {
        ArgumentNullException.ThrowIfNull(entities);

        var body = new JsonObject();
        if (totalCount is { } count)
            body["@odata.count"] = count;
        body["value"] = new JsonArray([.. entities.Select(e => (JsonNode?)SerializeRecord(e))]);
        if (nextLink != null)
            body["@odata.nextLink"] = nextLink;

        return FromJson(body);
    }

    private static JsonNode? SerializeRecord<T>(T entity)
        => entity is null ? null : JsonSerializer.SerializeToNode(entity, entity.GetType(), JsonDefaults.Response);

    /// <summary>
    /// Creates a response without a body, for transports that are not HTTP (such as test fakes).
    /// </summary>
    /// <param name="statusCode">The status code. Default: 204 No Content.</param>
    /// <param name="entityUrl">Optional value of the <c>OData-EntityId</c> header, as returned by a create.</param>
    public static DataverseResponse Empty(HttpStatusCode statusCode = HttpStatusCode.NoContent, string? entityUrl = null)
    {
        var message = new HttpResponseMessage(statusCode);
        if (entityUrl != null)
            message.Headers.TryAddWithoutValidation(ODataEntityId.HeaderName, entityUrl);

        return new DataverseResponse(message);
    }

    /// <summary>The underlying HTTP response.</summary>
    public HttpResponseMessage Message { get; }

    /// <summary>The HTTP status code.</summary>
    public HttpStatusCode StatusCode => Message.StatusCode;

    /// <summary>
    /// Whether the response has a body. A 204 No Content response, or one with a zero content length, has none.
    /// </summary>
    // Responses are buffered by HttpClient, so ContentLength is known even for chunked responses.
    public bool HasBody => Message.StatusCode != HttpStatusCode.NoContent && Message.Content.Headers.ContentLength != 0;

    /// <summary>
    /// The URL of the record a create or upsert addressed, from the <c>OData-EntityId</c> (or
    /// <c>Location</c>) header, or <see langword="null"/> when the response has neither.
    /// </summary>
    public string? EntityUrl => ODataEntityId.GetEntityUrl(Message);

    /// <summary>
    /// The record ID parsed from <see cref="EntityUrl"/>, or <see langword="null"/> when it is absent or
    /// carries no GUID.
    /// </summary>
    public Guid? EntityId => ODataEntityId.TryParse(EntityUrl);

    /// <summary>
    /// Returns the first value of a response or content header, or <see langword="null"/> when it is absent.
    /// </summary>
    public string? GetHeader(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);

        if (Message.Headers.TryGetValues(name, out var values) || Message.Content.Headers.TryGetValues(name, out values))
            return values.FirstOrDefault();

        return null;
    }

    /// <summary>
    /// Reads the body as a JSON object. Returns an empty object when the response has no body or the body
    /// is not a JSON object.
    /// </summary>
    public async Task<JsonObject> ReadJsonObjectAsync(CancellationToken ct = default)
    {
        if (!HasBody)
            return [];

        var stream = await OpenBodyAsync(ct).ConfigureAwait(false);
        var node = await JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
        return node as JsonObject ?? [];
    }

    /// <summary>
    /// Parses the body as JSON, whatever it is. Returns <see langword="null"/> when the response has no body or the
    /// body is the JSON <c>null</c>.
    /// </summary>
    internal async Task<JsonNode?> ReadJsonNodeAsync(CancellationToken ct = default)
    {
        if (!HasBody)
            return null;

        var stream = await OpenBodyAsync(ct).ConfigureAwait(false);
        return await JsonNode.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Parses the body into a <see cref="JsonDocument"/>, which the caller disposes. Returns <see langword="null"/> when
    /// the response has no body.
    /// </summary>
    /// <remarks>
    /// Its elements are read with <see cref="JsonSerializer.Deserialize{TValue}(JsonElement, JsonSerializerOptions?)"/>
    /// straight from the body's bytes. A <see cref="JsonNode"/> is serialized again first: a page read that way was
    /// parsed three times (#328).
    /// </remarks>
    internal async Task<JsonDocument?> ReadJsonDocumentAsync(CancellationToken ct = default)
    {
        if (!HasBody)
            return null;

        var stream = await OpenBodyAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);
    }

    /// <summary>
    /// Deserializes the body to <typeparamref name="TResult"/>, directly from the content stream, using the
    /// library's naming rules. Returns <c>default</c> when the response has no body.
    /// </summary>
    public async Task<TResult?> ReadAsync<TResult>(CancellationToken ct = default)
    {
        if (!HasBody)
            return default;

        var stream = await OpenBodyAsync(ct).ConfigureAwait(false);
        return await JsonSerializer.DeserializeAsync<TResult>(stream, JsonDefaults.CaseInsensitive, ct).ConfigureAwait(false);
    }

    // A buffered body is read through one shared stream. It is rewound rather than disposed, so the body can be read
    // more than once: by a transport decorator that inspects the response, and then by the builder. Disposing the
    // response releases it.
    private async Task<Stream> OpenBodyAsync(CancellationToken ct)
    {
        var stream = await Message.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        if (stream.CanSeek)
            stream.Position = 0;
        return stream;
    }

    /// <summary>
    /// Deserializes a single-record body to <typeparamref name="TResult"/>. Returns <c>default</c> when the
    /// response has no body or the body is an empty JSON object (<c>{}</c>), which Dataverse returns for
    /// actions without a result.
    /// </summary>
    internal async Task<TResult?> ReadEntityAsync<TResult>(CancellationToken ct = default)
    {
        using var document = await ReadJsonDocumentAsync(ct).ConfigureAwait(false);
        return document is null ? default : DataverseClient.DeserializeEntity<TResult>(document.RootElement);
    }

    /// <summary>
    /// Reads the body as text. Returns an empty string when the response has no body.
    /// </summary>
    public Task<string> ReadStringAsync(CancellationToken ct = default)
        => Message.Content.ReadAsStringAsync(ct);

    /// <summary>
    /// Reads the body as UTF-8, without a byte order mark. Empty when the response has no body.
    /// </summary>
    /// <remarks>
    /// A body in UTF-8, which is every body Dataverse sends, is returned as it arrived, and is not made a string first.
    /// One that names another character set, or starts with a UTF-16 byte order mark, is converted.
    /// </remarks>
    internal async Task<ReadOnlyMemory<byte>> ReadUtf8Async(CancellationToken ct = default)
    {
        var charset = Message.Content.Headers.ContentType?.CharSet?.Trim('"');
        if (charset is null || charset.Equals("utf-8", StringComparison.OrdinalIgnoreCase))
        {
            var bytes = await Message.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
            if (bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble))
                return bytes.AsMemory(Encoding.UTF8.Preamble.Length);

            var isUtf16 = charset is null && bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..];
            if (!isUtf16)
                return bytes;
        }

        return Encoding.UTF8.GetBytes(await Message.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
    }

    /// <summary>Disposes the underlying HTTP response.</summary>
    public void Dispose() => Message.Dispose();
}
