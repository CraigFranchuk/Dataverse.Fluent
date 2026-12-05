using System.Buffers.Text;
using System.Text;

namespace Dataverse.Fluent.Models;

/// <summary>
/// The continuation token of a page: the <c>$skiptoken</c> of its <c>@odata.nextLink</c>, as base64url text.
/// </summary>
/// <remarks>
/// A next link is the query's own URL with a <c>$skiptoken</c> added, and Dataverse returns the same page for the query
/// built again with that <c>$skiptoken</c> (checked 2026-12-05, PagingContractTests). So the token holds the position
/// alone: not the environment's URL, and not the query, which whoever holds the token could otherwise rewrite. It is
/// base64url so that it travels in a query string as it is; the <c>$skiptoken</c> of a standard table is XML.
/// </remarks>
internal static class ContinuationToken
{
    private const string Option = "$skiptoken=";
    private const string EscapedOption = "%24skiptoken=";

    /// <summary>The token for a next link, or <see langword="null"/> when there is no link or it has no <c>$skiptoken</c>.</summary>
    internal static string? FromNextLink(string? nextLink)
    {
        if (nextLink is null)
            return null;

        var query = nextLink.IndexOf('?', StringComparison.Ordinal);
        while (query >= 0 && query < nextLink.Length - 1)
        {
            var start = query + 1;
            var end = nextLink.IndexOf('&', start);
            var option = end < 0 ? nextLink.AsSpan(start) : nextLink.AsSpan(start, end - start);
            var name = option.StartsWith(Option, StringComparison.Ordinal) ? Option.Length
                : option.StartsWith(EscapedOption, StringComparison.OrdinalIgnoreCase) ? EscapedOption.Length
                : -1;
            if (name >= 0)
            {
                var skipToken = Uri.UnescapeDataString(option[name..].ToString());
                return skipToken.Length == 0 ? null : Base64Url.EncodeToString(Encoding.UTF8.GetBytes(skipToken));
            }

            query = end;
        }

        return null;
    }

    /// <summary>The <c>$skiptoken</c> value a token holds, not escaped.</summary>
    /// <exception cref="ArgumentException">The text is not a continuation token.</exception>
    internal static string ToSkipToken(string continuationToken, string paramName)
    {
        if (continuationToken.Length > 0 && Base64Url.IsValid(continuationToken))
        {
            var skipToken = Encoding.UTF8.GetString(Base64Url.DecodeFromChars(continuationToken));
            if (skipToken.Length > 0)
                return skipToken;
        }

        throw new ArgumentException(
            "The value is not a continuation token. Pass the ContinuationToken of the page before, unchanged, or null for the first page.",
            paramName);
    }
}
