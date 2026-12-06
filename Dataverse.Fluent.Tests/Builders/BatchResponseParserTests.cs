using System.Net;
using System.Text;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// The text a <c>$batch</c> response is read into: bodies, header names and values, and the status of each part. The
/// response is parsed as UTF-8 bytes (#333), and these read as they did when it was parsed as a string.
/// <see cref="BatchResponseParsingTests"/> covers how the parts are matched to the operations.
/// </summary>
public class BatchResponseParserTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private const string Boundary = "batchresponse_1";
    private static readonly Guid Id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private static List<List<BatchOperationResult>> Parse(string response, string? boundary = Boundary)
        => BatchResponseParser.Parse(Encoding.UTF8.GetBytes(response), boundary);

    private static BatchOperationResult ParseOne(string part)
        => Assert.Single(Assert.Single(Parse($"--{Boundary}\r\n{part}\r\n--{Boundary}--\r\n")));

    [Fact]
    public void ABodyWithTextOutsideAscii_IsReadAsItWasSent()
    {
        const string Json = """{"name":"Café 東京 🙂","description":"naïve"}""";

        var result = ParseOne($"Content-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\nContent-Type: application/json\r\n\r\n{Json}");

        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        Assert.Equal(Json, result.Body);
    }

    [Fact]
    public void BlankLinesAroundABody_AreNotPartOfIt()
    {
        var result = ParseOne("Content-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\nOData-Version: 4.0\r\n\r\n\r\n \r\n{\"a\":1}\r\n\r\n\t\r\n");

        Assert.Equal("{\"a\":1}", result.Body);
    }

    [Fact]
    public void ABlankLineInsideABody_IsKept()
    {
        var result = ParseOne("Content-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\n\r\n{\"a\":1,\r\n\r\n\"b\":2}");

        Assert.Equal("{\"a\":1,\r\n\r\n\"b\":2}", result.Body);
    }

    [Fact]
    public void HeaderNames_AreMatchedWhateverTheirCase_AndValuesAreTrimmed()
    {
        var url = $"{BaseUrl}/testaccounts({Id1})";

        var result = ParseOne(
            "content-type: application/http\r\ncontent-id:   7  \r\n\r\n"
            + $"HTTP/1.1 204 No Content\r\nodata-entityid:   {url}  \r\nreq_id:\t abc-123 \r\nOData-Version: 4.0\r\n\r\n");

        Assert.Equal(7, result.ContentId);
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        Assert.Equal(url, result.Location);
        Assert.Equal(Id1, result.EntityId);
        Assert.Equal("abc-123", result.RequestId);
        Assert.Equal(
            [new("odata-entityid", url), new("req_id", "abc-123"), new("OData-Version", "4.0")],
            result.Headers);
        Assert.Equal(string.Empty, result.Body);
    }

    [Fact]
    public void ODataEntityId_IsPreferredToLocation_WhicheverComesFirst()
    {
        var entityUrl = $"{BaseUrl}/testaccounts({Id1})";

        var result = ParseOne(
            "Content-Type: application/http\r\n\r\n"
            + $"HTTP/1.1 204 No Content\r\nLocation: {BaseUrl}/other\r\nOData-EntityId: {entityUrl}\r\n\r\n");

        Assert.Equal(entityUrl, result.Location);
        Assert.Equal(Id1, result.EntityId);
    }

    [Fact]
    public void ALocationAlone_IsTheRecordUrl()
    {
        var url = $"{BaseUrl}/testaccounts({Id1})";

        var result = ParseOne($"Content-Type: application/http\r\n\r\nHTTP/1.1 201 Created\r\nLocation: {url}\r\n\r\n");

        Assert.Equal(url, result.Location);
        Assert.Equal(Id1, result.EntityId);
    }

    [Fact]
    public void AHeaderWithoutAValue_IsKeptEmpty_AndAnEmptyRequestIdIsNone()
    {
        var result = ParseOne("Content-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\nREQ_ID:\r\nnot a header\r\n: no name\r\nX-Colons: a:b:c\r\n\r\n{}");

        Assert.Null(result.RequestId);
        Assert.Equal([new("REQ_ID", ""), new("X-Colons", "a:b:c")], result.Headers);
    }

    [Fact]
    public void HeadersWithoutABlankLineAfterThem_AreStillRead()
    {
        var result = Assert.Single(Assert.Single(Parse($"--{Boundary}\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 204 No Content\r\nREQ_ID: r1\r\n--{Boundary}--")));

        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        Assert.Equal("r1", result.RequestId);
        Assert.Equal(string.Empty, result.Body);
    }

    [Theory]
    [InlineData("HTTP/1.1 200 OK", HttpStatusCode.OK)]
    [InlineData("HTTP/1.1   404\tNot Found", HttpStatusCode.NotFound)]
    [InlineData("note: HTTP/1.1 is used\r\nHTTP/1.1 412 Precondition Failed", HttpStatusCode.PreconditionFailed)]
    public void TheStatus_IsThatOfTheFirstStatusLine(string start, HttpStatusCode expected)
    {
        var result = ParseOne($"Content-Type: application/http\r\n\r\n{start}\r\n\r\n{{}}");

        Assert.Equal(expected, result.StatusCode);
        Assert.Equal("{}", result.Body);
    }

    [Theory]
    [InlineData("HTTP/1.1 20 OK")]
    [InlineData("HTTP/1.1 2000 OK")]
    [InlineData("HTTP/1.1200 OK")]
    [InlineData("HTTP/2 200 OK")]
    [InlineData("just text")]
    public void APartWithoutAStatusLine_IsUnreadable(string start)
    {
        var result = ParseOne($"Content-Type: application/http\r\nContent-ID: 3\r\n\r\n{start}");

        Assert.Equal(3, result.ContentId);
        Assert.Equal(BatchOperationOutcome.NotExecuted, result.Outcome);
        Assert.Equal(HttpStatusCode.FailedDependency, result.StatusCode);
    }

    [Fact]
    public void AChangeset_IsOneItem_WithAPartForEachOperation()
    {
        var response =
            $"preamble\r\n--{Boundary}\r\nContent-Type: multipart/mixed; boundary=\"changesetresponse_2\"\r\n\r\n"
            + "--changesetresponse_2\r\nContent-Type: application/http\r\nContent-ID: 1\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n\r\n"
            + "--changesetresponse_2\r\nContent-Type: application/http\r\nContent-ID: 2\r\n\r\nHTTP/1.1 204 No Content\r\n\r\n\r\n"
            + "--changesetresponse_2--\r\n"
            + $"--{Boundary}\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\n\r\n{{\"x\":1}}\r\n"
            + $"--{Boundary}--\r\n";

        var items = Parse(response);

        Assert.Equal(2, items.Count);
        Assert.Equal([1, 2], items[0].Select(r => r.ContentId));
        Assert.All(items[0], r => Assert.Equal(HttpStatusCode.NoContent, r.StatusCode));
        Assert.Equal("{\"x\":1}", Assert.Single(items[1]).Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n ")]
    [InlineData("no delimiter here")]
    public void AResponseWithoutParts_HasNoItems(string response)
        => Assert.Empty(Parse(response));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void AResponseWithoutABoundary_HasNoItems(string? boundary)
        => Assert.Empty(Parse($"--{Boundary}\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\n\r\n--{Boundary}--", boundary));

    [Theory]
    [InlineData("--batchresponse_1\r\nrest", "batchresponse_1")]
    [InlineData("\r\n  --batchresponse_1\nrest", "batchresponse_1")]
    [InlineData("--\r\n", null)]
    [InlineData("{\"error\":{}}", null)]
    [InlineData("--batchresponse_1", null)]
    public void TheBoundaryOfTheFirstLine_IsTheSameFromBytesAndFromText(string body, string? expected)
    {
        Assert.Equal(expected, BatchResponseParser.BoundaryOfFirstLine(Encoding.UTF8.GetBytes(body)));
        Assert.Equal(expected, BatchResponseParser.BoundaryOfFirstLine(body));
    }

    // The body of a response as the batch builder reads it, whatever it was encoded as.
    private static async Task<string> ReadUtf8Async(HttpContent content)
    {
        using var response = new DataverseResponse(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        var first = await response.ReadUtf8Async(TestContext.Current.CancellationToken);

        // The body can be read more than once.
        var second = await response.ReadUtf8Async(TestContext.Current.CancellationToken);
        Assert.True(first.Span.SequenceEqual(second.Span));
        return Encoding.UTF8.GetString(first.Span);
    }

    [Fact]
    public async Task ReadUtf8_GivesAUtf8BodyAsItIs()
    {
        var content = new ByteArrayContent(Encoding.UTF8.GetBytes("--b\r\nCafé 東京"));
        content.Headers.TryAddWithoutValidation("Content-Type", "multipart/mixed; boundary=b");

        Assert.Equal("--b\r\nCafé 東京", await ReadUtf8Async(content));
    }

    [Fact]
    public async Task ReadUtf8_LeavesOutAByteOrderMark()
    {
        var content = new ByteArrayContent([.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("--b\r\nCafé")]);

        Assert.Equal("--b\r\nCafé", await ReadUtf8Async(content));
    }

    [Fact]
    public async Task ReadUtf8_ConvertsABodyInAnotherCharacterSet()
    {
        Assert.Equal("--b\r\nCafé 東京", await ReadUtf8Async(new StringContent("--b\r\nCafé 東京", Encoding.Unicode, "multipart/mixed")));
        Assert.Equal("--b\r\nCafé", await ReadUtf8Async(new StringContent("--b\r\nCafé", Encoding.Latin1, "multipart/mixed")));
    }

    [Fact]
    public async Task ReadUtf8_ConvertsAUtf16BodyThatOnlyItsByteOrderMarkNames()
    {
        var content = new ByteArrayContent([.. Encoding.Unicode.Preamble, .. Encoding.Unicode.GetBytes("--b\r\nCafé")]);

        Assert.Equal("--b\r\nCafé", await ReadUtf8Async(content));
    }

    [Fact]
    public async Task ReadUtf8_OfAResponseWithoutABody_IsEmpty()
    {
        using var response = DataverseResponse.Empty();

        Assert.True((await response.ReadUtf8Async(TestContext.Current.CancellationToken)).IsEmpty);
    }

    [Fact]
    public async Task ABatchResponseInUtf16_IsRead()
    {
        // Dataverse answers in UTF-8; this is a proxy or a fake that does not.
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        var body = $"--{Boundary}\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 200 OK\r\n\r\n{{\"name\":\"Café 東京\"}}\r\n--{Boundary}--";
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.Unicode, "multipart/mixed") });

        var result = await client.Batch().AddRetrieve<TestAccount>(Id1, "name").ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("{\"name\":\"Café 東京\"}", Assert.Single(result.Results).Body);
    }
}
