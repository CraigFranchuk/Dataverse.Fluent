using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent;

/// <summary>
/// A transport decorator that adds the headers of a <see cref="DataverseRequestOptions"/> to every request. Created by
/// <see cref="DataverseClientExtensions.WithOptions(IDataverseClient, DataverseRequestOptions)"/>.
/// </summary>
/// <remarks>
/// Headers on a <c>$batch</c> request do not apply to the operations inside it, so <see cref="SendAsync"/> also writes
/// <see cref="Headers"/> into each part of a batch (see <see cref="BatchContent"/>). It does so for any batch that
/// reaches it, so the headers apply when another transport wraps this one, and when this one wraps another.
/// </remarks>
internal sealed class RequestOptionsTransport : IDataverseTransport, ITransportLogging
{
    private readonly IDataverseTransport _inner;

    private RequestOptionsTransport(IDataverseTransport inner, IReadOnlyDictionary<string, string> headers)
    {
        _inner = inner;
        Headers = headers;
    }

    /// <summary>The headers added to each request. A header the request sets itself takes precedence.</summary>
    internal IReadOnlyDictionary<string, string> Headers { get; }

    /// <inheritdoc />
    public string BaseUrl => _inner.BaseUrl;

    Microsoft.Extensions.Logging.ILogger ITransportLogging.Logger => TransportLogger.For(_inner);

    /// <summary>
    /// Wraps <paramref name="inner"/>. When it is already a <see cref="RequestOptionsTransport"/> the two are merged
    /// into one decorator, the new headers replacing existing ones with the same name.
    /// </summary>
    internal static RequestOptionsTransport Wrap(IDataverseTransport inner, IReadOnlyDictionary<string, string> headers)
        => inner is RequestOptionsTransport scoped
            ? new RequestOptionsTransport(scoped._inner, Combine(scoped.Headers, headers))
            : new RequestOptionsTransport(inner, headers);

    /// <summary>
    /// Returns <paramref name="headers"/> with <paramref name="overrides"/> written over them: a header in both takes
    /// the overriding value.
    /// </summary>
    /// <remarks>
    /// The two impersonation headers are alternatives: an overriding impersonation replaces the one in
    /// <paramref name="headers"/>, whichever header named it, so a request never carries both.
    /// </remarks>
    internal static Dictionary<string, string> Combine(
        IReadOnlyDictionary<string, string> headers, IEnumerable<KeyValuePair<string, string>>? overrides)
    {
        var combined = new Dictionary<string, string>(headers, StringComparer.OrdinalIgnoreCase);
        if (overrides is null)
            return combined;

        foreach (var (name, value) in overrides)
        {
            if (IsImpersonation(name))
            {
                combined.Remove(DataverseRequestOptions.CallerObjectIdHeader);
                combined.Remove(DataverseRequestOptions.CallerSystemUserIdHeader);
            }

            combined[name] = value;
        }

        return combined;
    }

    private static bool IsImpersonation(string name)
        => name.Equals(DataverseRequestOptions.CallerObjectIdHeader, StringComparison.OrdinalIgnoreCase)
           || name.Equals(DataverseRequestOptions.CallerSystemUserIdHeader, StringComparison.OrdinalIgnoreCase);

    /// <inheritdoc />
    public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        // A copy, so the caller's request (which may be reused, or queued in a batch) is not modified.
        // Copies every member of DataverseRequest.
        var scoped = new DataverseRequest(request.Method, request.Url)
        {
            Payload = request.Payload,
            // The headers of a $batch request do not reach its operations, so they are written into each part too.
            Content = request.Content is BatchContent batch ? batch.WithScopedHeaders(Headers) : request.Content
        };

        foreach (var (name, value) in Combine(Headers, request.Headers))
            scoped.Headers[name] = value;

        return _inner.SendAsync(scoped, ct);
    }
}
