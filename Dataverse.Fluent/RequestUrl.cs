namespace Dataverse.Fluent;

/// <summary>
/// Resolves a request URL against a transport's base URL, the one way every part of the client does it: the HTTP
/// transport for the URL it sends, <see cref="Builders.RequestSender"/> for the length it measures, and a
/// <c>$batch</c> part for the URL it writes.
/// </summary>
/// <remarks>
/// A request URL takes one of three forms (see <see cref="DataverseRequest.Url"/>):
/// <list type="bullet">
/// <item>Relative to the base URL: <c>accounts?$top=1</c>.</item>
/// <item>Rooted, already holding the API path: <c>/api/data/v9.2/accounts?$top=1</c>.</item>
/// <item>Absolute, such as an <c>@odata.nextLink</c>: <c>https://org.crm.dynamics.com/api/data/v9.2/accounts?...</c>.
/// Its host is ignored, so the bearer token never goes to another server.</item>
/// </list>
/// All three resolve to the same relative URL, <c>accounts?$top=1</c>, which is sent as <c>{BaseUrl}/{relative}</c>.
/// The URL is taken apart as text, not with <see cref="Uri"/>, which cannot parse one longer than 65,519 characters.
/// </remarks>
internal static class RequestUrl
{
    /// <summary>Returns <paramref name="url"/> relative to <paramref name="baseUrl"/>, without a leading slash.</summary>
    /// <param name="baseUrl">The transport's base URL, e.g. <c>https://org.crm.dynamics.com/api/data/v9.2</c>.</param>
    /// <param name="url">The request URL, in any of the three forms.</param>
    /// <param name="otherHost">The host of an absolute <paramref name="url"/> when it is not the base URL's, which the
    /// caller may want to log; otherwise <see langword="null"/>.</param>
    internal static string ToRelative(string baseUrl, string url, out string? otherHost)
    {
        otherHost = null;
        if (string.IsNullOrWhiteSpace(url))
            return string.Empty;

        var (baseHost, basePath) = Split(baseUrl);
        var basePathTrimmed = (basePath ?? string.Empty).TrimEnd('/');

        var (host, path) = Split(url);
        if (host is null)
            return StripBasePath(url, basePathTrimmed).TrimStart('/');

        if (!string.Equals(host, baseHost, StringComparison.OrdinalIgnoreCase))
            otherHost = host;

        return StripBasePath(path!, basePathTrimmed).TrimStart('/');
    }

    /// <inheritdoc cref="ToRelative(string, string, out string?)"/>
    internal static string ToRelative(string baseUrl, string url) => ToRelative(baseUrl, url, out _);

    // For an http(s) URL, its host (without user information or port) and its path and query (without a fragment);
    // for anything else, (null, null). Only http(s) URLs are absolute here: on Unix "/api/..." would parse as file://.
    private static (string? Host, string? PathAndQuery) Split(string url)
    {
        int authorityStart;
        if (url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            authorityStart = "https://".Length;
        else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            authorityStart = "http://".Length;
        else
            return (null, null);

        var authorityEnd = url.IndexOfAny(['/', '?', '#'], authorityStart);
        if (authorityEnd < 0)
            authorityEnd = url.Length;

        var fragment = url.IndexOf('#', authorityEnd);
        var pathAndQuery = url[authorityEnd..(fragment < 0 ? url.Length : fragment)];

        return (HostOf(url[authorityStart..authorityEnd]), pathAndQuery);
    }

    private static string HostOf(string authority)
    {
        var host = authority[(authority.LastIndexOf('@') + 1)..];
        if (host.StartsWith('['))
        {
            var close = host.IndexOf(']', StringComparison.Ordinal);
            return close < 0 ? host : host[..(close + 1)];
        }

        var port = host.IndexOf(':', StringComparison.Ordinal);
        return port < 0 ? host : host[..port];
    }

    // Removes the base URL's path from the start of a path, when it is the whole first segments: /api/data/v9.2 is
    // removed from /api/data/v9.2/accounts and /api/data/v9.2?x, but not from /api/data/v9.20/accounts.
    private static string StripBasePath(string pathAndQuery, string basePath)
    {
        if (basePath.Length > 0 &&
            pathAndQuery.StartsWith(basePath, StringComparison.OrdinalIgnoreCase) &&
            (pathAndQuery.Length == basePath.Length || pathAndQuery[basePath.Length] is '/' or '?'))
        {
            return pathAndQuery[basePath.Length..];
        }

        return pathAndQuery;
    }
}
