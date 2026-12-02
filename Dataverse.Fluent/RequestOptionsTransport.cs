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
    /// <paramref name="headers"/>, whichever header named it, so a request never carries both. <c>Prefer</c> is a list
    /// of preferences, so the two values are joined, an overriding preference replacing one with the same name.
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

            combined[name] = name.Equals(PreferHeader, StringComparison.OrdinalIgnoreCase) && combined.TryGetValue(name, out var existing)
                ? CombinePreferences(existing, value)
                : value;
        }

        return combined;
    }

    private const string PreferHeader = "Prefer";

    // Joins two Prefer values. Almost every builder sends Prefer (a page size, annotations, return=representation), so
    // replacing the whole header would drop a preference set with WithOptions on some requests and not on others.
    private static string CombinePreferences(string preferences, string overrides)
    {
        var existing = SplitPreferences(preferences);
        var overriding = SplitPreferences(overrides);

        // Annotations add up: a builder asks only for those it reads, which must not take away the ones the options
        // asked for on every request.
        var annotations = existing.Find(IsIncludeAnnotations);
        var overridingAnnotations = overriding.FindIndex(IsIncludeAnnotations);
        if (annotations != null && overridingAnnotations >= 0)
            overriding[overridingAnnotations] = UniteAnnotations(annotations, overriding[overridingAnnotations]);

        var names = overriding.Select(PreferenceName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return string.Join(",", existing.Where(p => !names.Contains(PreferenceName(p))).Concat(overriding));
    }

    private const string IncludeAnnotations = "odata.include-annotations";

    private static bool IsIncludeAnnotations(string preference)
        => PreferenceName(preference).Equals(IncludeAnnotations, StringComparison.OrdinalIgnoreCase);

    // odata.include-annotations="a,b" and ="b,c" become ="a,b,c"; "*" (every annotation) covers any list.
    private static string UniteAnnotations(string first, string second)
    {
        var all = AnnotationsOf(first).Concat(AnnotationsOf(second)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return $"{IncludeAnnotations}=\"{(all.Contains("*") ? "*" : string.Join(",", all))}\"";

        static IEnumerable<string> AnnotationsOf(string preference)
            => preference[(preference.IndexOf('=', StringComparison.Ordinal) + 1)..].Trim().Trim('"')
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    // "return=representation" is named "return"; "odata.continue-on-error" has no value and is its own name.
    private static string PreferenceName(string preference)
    {
        var equals = preference.IndexOf('=', StringComparison.Ordinal);
        return (equals < 0 ? preference : preference[..equals]).Trim();
    }

    // Splits a Prefer value at its commas, except those inside a quoted value such as
    // odata.include-annotations="OData.Community.Display.V1.FormattedValue,Microsoft.Dynamics.CRM.lookuplogicalname".
    private static List<string> SplitPreferences(string value)
    {
        var preferences = new List<string>();
        var start = 0;
        var quoted = false;

        for (var i = 0; i <= value.Length; i++)
        {
            if (i < value.Length && value[i] == '"')
                quoted = !quoted;

            if (i == value.Length || (value[i] == ',' && !quoted))
            {
                var preference = value[start..i].Trim();
                if (preference.Length > 0)
                    preferences.Add(preference);
                start = i + 1;
            }
        }

        return preferences;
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
