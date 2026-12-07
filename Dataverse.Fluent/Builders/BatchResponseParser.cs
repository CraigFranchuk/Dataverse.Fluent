using System.Net;
using System.Text;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Builders;

/// <summary>
/// Reads the multipart body of a <c>$batch</c> response into the results of its parts.
/// </summary>
/// <remarks>
/// The body is read as the UTF-8 it arrived as, by position: a part is not copied to be split, and the only text
/// created is what a <see cref="BatchOperationResult"/> keeps, which is its body and its headers (#333).
/// </remarks>
internal static class BatchResponseParser
{
    private const byte LineFeed = (byte)'\n';

    // The response as Dataverse structures it: one item for each top-level part, in the order of the request. An item
    // holds the response parts of one changeset (a nested multipart body), or the single part of a standalone GET.
    //
    // Checked on 2026-12-02 (#159) with raw $batch requests:
    // - The response has one top-level item for each changeset and each GET up to and including the first failure
    //   (every one with continue-on-error), in request order.
    // - A changeset that succeeded holds one part for each operation, each with the operation's Content-ID.
    // - A changeset that failed is still a nested multipart body. It holds ONE part, the failing operation's error,
    //   with that operation's Content-ID, wherever the operation is in the changeset.
    // - The part of a top-level GET never has a Content-ID, even when the request part had one.
    public static List<List<BatchOperationResult>> Parse(ReadOnlySpan<byte> response, string? boundary)
    {
        var items = new List<List<BatchOperationResult>>();
        if (string.IsNullOrEmpty(boundary) || Trim(response).IsEmpty)
            return items;

        var names = new HeaderNames();
        var delimiter = Delimiter(boundary);
        var position = 0;
        while (NextPart(response, delimiter, ref position, out var headers, out var content))
        {
            if (!TryReadBoundary(headers, out var nestedBoundary))
            {
                items.Add([ReadOperation(headers, content, names)]);
                continue;
            }

            var changeSet = new List<BatchOperationResult>();
            var nestedDelimiter = Delimiter(nestedBoundary);
            var nestedPosition = 0;
            while (NextPart(content, nestedDelimiter, ref nestedPosition, out var nestedHeaders, out var nestedContent))
                changeSet.Add(ReadOperation(nestedHeaders, nestedContent, names));

            items.Add(changeSet);
        }

        return items;
    }

    /// <summary>
    /// The boundary a multipart body names in its first line (<c>--boundary</c>), for a response whose Content-Type
    /// does not give it. Returns <see langword="null"/> when the body does not start with a delimiter.
    /// </summary>
    public static string? BoundaryOfFirstLine(ReadOnlySpan<byte> body)
    {
        var span = TrimStart(body);
        var lineEnd = span.IndexOfAny((byte)'\r', LineFeed);
        return lineEnd > 2 && span.StartsWith("--"u8) ? Encoding.UTF8.GetString(span[2..lineEnd]) : null;
    }

    /// <summary>The same for a body held as text, which is how a failed batch arrives.</summary>
    public static string? BoundaryOfFirstLine(string body)
    {
        var span = body.AsSpan().TrimStart();
        var lineEnd = span.IndexOfAny('\r', '\n');
        return lineEnd > 2 && span.StartsWith("--") ? span[2..lineEnd].ToString() : null;
    }

    private static byte[] Delimiter(string boundary) => Encoding.UTF8.GetBytes("--" + boundary);

    // Moves to the next part of a multipart body: the text between two delimiters (or the last delimiter and the end),
    // split into its MIME headers and its content. The text before the first delimiter, the closing delimiter and
    // empty parts are passed over. position starts at 0, and is where the search for the next delimiter begins.
    private static bool NextPart(
        ReadOnlySpan<byte> body, ReadOnlySpan<byte> delimiter, ref int position,
        out ReadOnlySpan<byte> headers, out ReadOnlySpan<byte> content)
    {
        while (true)
        {
            var opening = body[position..].IndexOf(delimiter);
            if (opening < 0)
            {
                headers = default;
                content = default;
                return false;
            }

            var start = position + opening + delimiter.Length;
            var closing = body[start..].IndexOf(delimiter);
            var end = closing < 0 ? body.Length : start + closing;
            position = end;

            var part = body[start..end];
            var text = part.TrimStart("\r\n"u8);
            if (Trim(text).IsEmpty || text.StartsWith("--"u8))
                continue;

            SplitAtBlankLine(part, out headers, out content);
            return true;
        }
    }

    // Splits at the first blank line: CRLF line endings are looked for first, then LF. Without a blank line all of it
    // is the first half.
    private static void SplitAtBlankLine(ReadOnlySpan<byte> text, out ReadOnlySpan<byte> before, out ReadOnlySpan<byte> after)
    {
        var blank = text.IndexOf("\r\n\r\n"u8);
        var length = 4;
        if (blank < 0)
        {
            blank = text.IndexOf("\n\n"u8);
            length = 2;
        }

        if (blank < 0)
        {
            before = text;
            after = default;
            return;
        }

        before = text[..blank];
        after = text[(blank + length)..];
    }

    // One application/http part: its MIME headers, and the HTTP response that is its content.
    private static BatchOperationResult ReadOperation(ReadOnlySpan<byte> partHeaders, ReadOnlySpan<byte> content, HeaderNames names)
    {
        var contentId = ReadContentId(partHeaders);

        var statusLine = FindStatusLine(content, out var statusCode);
        if (statusLine < 0)
            return Unreadable(contentId);

        // The inner headers run from the status line to the first blank line (they include OData-EntityId and Location
        // for a create), and the body is what follows it.
        SplitAtBlankLine(content[statusLine..], out var innerHeaders, out var body);

        var headers = new List<KeyValuePair<string, string>>();
        string? entityUrl = null;
        string? location = null;
        string? requestId = null;
        var requestIdRead = false;

        var isStatusLine = true;
        foreach (var range in innerHeaders.Split(LineFeed))
        {
            if (isStatusLine)
            {
                isStatusLine = false;
                continue;
            }

            var line = innerHeaders[range];
            var colon = line.IndexOf((byte)':');
            if (colon <= 0)
                continue;

            var value = Text(line[(colon + 1)..]);
            headers.Add(new(names.Get(line[..colon]), value));

            // These three are recognized only when the colon follows the name directly; the first of each counts.
            var name = TrimStart(line[..colon]);
            if (entityUrl is null && Ascii.EqualsIgnoreCase(name, "OData-EntityId"u8))
            {
                entityUrl = value;
            }
            else if (location is null && Ascii.EqualsIgnoreCase(name, "Location"u8))
            {
                location = value;
            }
            else if (!requestIdRead && Ascii.EqualsIgnoreCase(name, "REQ_ID"u8))
            {
                requestIdRead = true;
                requestId = value.Length > 0 ? value : null;
            }
        }

        // Dataverse returns the URL of a created record in OData-EntityId, which is preferred, and in Location.
        entityUrl ??= location;

        return new BatchOperationResult(contentId, statusCode, Text(body), ODataEntityId.TryParse(entityUrl), entityUrl)
        {
            RequestId = requestId,
            Headers = headers
        };
    }

    // The start of the first "HTTP/1.1 <three digits> " in the part, or -1: the status line of the part's response.
    private static int FindStatusLine(ReadOnlySpan<byte> content, out HttpStatusCode statusCode)
    {
        var version = "HTTP/1.1"u8;
        var from = 0;
        while (true)
        {
            var found = content[from..].IndexOf(version);
            if (found < 0)
            {
                statusCode = default;
                return -1;
            }

            var start = from + found;
            var digits = start + version.Length;
            while (digits < content.Length && IsWhiteSpace(content[digits]))
                digits++;

            if (digits > start + version.Length
                && digits + 3 < content.Length
                && char.IsAsciiDigit((char)content[digits])
                && char.IsAsciiDigit((char)content[digits + 1])
                && char.IsAsciiDigit((char)content[digits + 2])
                && IsWhiteSpace(content[digits + 3]))
            {
                statusCode = (HttpStatusCode)((content[digits] - '0') * 100 + (content[digits + 1] - '0') * 10 + (content[digits + 2] - '0'));
                return start;
            }

            from = start + 1;
        }
    }

    private static bool IsWhiteSpace(byte value) => value is (byte)' ' or (>= (byte)'\t' and <= (byte)'\r');

    // The boundary of a part that is itself multipart (a changeset's responses), from its Content-Type header.
    private static bool TryReadBoundary(
        ReadOnlySpan<byte> headers,
        [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? boundary)
    {
        var parameter = "boundary="u8;
        boundary = null;
        foreach (var range in headers.Split(LineFeed))
        {
            var line = Trim(headers[range]);
            if (!StartsWithIgnoreCase(line, "Content-Type:"u8))
                continue;

            for (var i = 0; i + parameter.Length <= line.Length; i++)
            {
                if (!Ascii.EqualsIgnoreCase(line.Slice(i, parameter.Length), parameter))
                    continue;

                boundary = Text(line[(i + parameter.Length)..]).Trim('"');
                return boundary.Length > 0;
            }
        }

        return false;
    }

    // The Content-ID of a part, or 0 when it has none that is a number.
    private static int ReadContentId(ReadOnlySpan<byte> headers)
    {
        var header = "Content-ID:"u8;
        foreach (var range in headers.Split(LineFeed))
        {
            var line = Trim(headers[range]);
            if (StartsWithIgnoreCase(line, header)
                && int.TryParse(Trim(line[header.Length..]), System.Globalization.NumberStyles.Integer,
                    System.Globalization.CultureInfo.InvariantCulture, out var id))
            {
                return id;
            }
        }

        return 0;
    }

    // Without the ASCII white space around it, which is what surrounds a line, a header name and a body.
    private static ReadOnlySpan<byte> Trim(ReadOnlySpan<byte> utf8) => utf8[Ascii.Trim(utf8)];

    private static ReadOnlySpan<byte> TrimStart(ReadOnlySpan<byte> utf8) => utf8[Ascii.TrimStart(utf8)];

    private static bool StartsWithIgnoreCase(ReadOnlySpan<byte> text, ReadOnlySpan<byte> prefix)
        => text.Length >= prefix.Length && Ascii.EqualsIgnoreCase(text[..prefix.Length], prefix);

    // The text of a header value or a body, without the white space around it.
    private static string Text(ReadOnlySpan<byte> utf8)
    {
        utf8 = Trim(utf8);

        // Trim again as text: it is the same string unless the text starts or ends with white space outside ASCII.
        return utf8.IsEmpty ? string.Empty : Encoding.UTF8.GetString(utf8).Trim();
    }

    // The result for a response part that is not an HTTP response. It keeps the part's place, so the parts after it
    // stay matched to their own operations, and it is never a success.
    private static BatchOperationResult Unreadable(int contentId)
        => new(
            contentId,
            HttpStatusCode.FailedDependency,
            "The response part for this operation could not be parsed, so whether the operation was applied is unknown.",
            outcome: BatchOperationOutcome.NotExecuted);

    // The header names of one response. Every part repeats the same few, so each is made a string once.
    private sealed class HeaderNames
    {
        private const int Limit = 16;
        private readonly List<string> _names = new(8);

        public string Get(ReadOnlySpan<byte> utf8)
        {
            utf8 = Trim(utf8);
            foreach (var known in _names)
            {
                if (Ascii.Equals(utf8, known))
                    return known;
            }

            var name = Encoding.UTF8.GetString(utf8).Trim();
            if (_names.Count < Limit && Ascii.IsValid(utf8))
                _names.Add(name);

            return name;
        }
    }
}
