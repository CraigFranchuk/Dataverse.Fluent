using System.Net;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Models;

public class DataverseExceptionTests
{
    // #379: whether Dataverse said a record does not exist, by the codes DeleteAsync relies on.
    private static DataverseException Error(HttpStatusCode status, string? code)
        => DataverseException.FromErrorContent(
            code is null ? "{\"error\":{\"message\":\"m\"}}" : $"{{\"error\":{{\"code\":\"{code}\",\"message\":\"m\"}}}}", status);

    [Theory]
    [InlineData("0x80040217")]
    [InlineData("0x80060891")]
    [InlineData("0X80060891")]
    public void IsRecordNotFound_IsTrue_ForA404WithADoesNotExistCode(string code)
        => Assert.True(Error(HttpStatusCode.NotFound, code).IsRecordNotFound);

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "0x80060888")] // an entity set that does not exist
    [InlineData(HttpStatusCode.NotFound, "0x80040200")]
    [InlineData(HttpStatusCode.NotFound, null)]
    [InlineData(HttpStatusCode.BadRequest, "0x80040217")]
    [InlineData(HttpStatusCode.Forbidden, "0x80060891")]
    [InlineData(HttpStatusCode.InternalServerError, "0x80040217")]
    public void IsRecordNotFound_IsFalse_ForAnyOtherError(HttpStatusCode status, string? code)
        => Assert.False(Error(status, code).IsRecordNotFound);

    [Fact]
    public void TheErrorCodeConstants_AreTheCodesDataverseSends()
    {
        Assert.Equal("0x80040217", DataverseErrorCodes.RecordDoesNotExist);
        Assert.Equal("0x80060891", DataverseErrorCodes.KeyMatchesNoRecord);
    }

    [Fact]
    public void IsRecordNotFound_ReadsOnTheErrorsOfABatch()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.OK, "{}"),
            new BatchOperationResult(2, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x80040217\",\"message\":\"missing\"}}"),
            new BatchOperationResult(3, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x80060888\",\"message\":\"bad set\"}}")
        ]);

        Assert.Equal([true, false], result.Failures.Select(r => r.Error!.IsRecordNotFound));
    }

    [Fact]
    public async Task CreateAsync_WithHttpResponseMessage_ParsesErrorDetails()
    {
        var errorJson = @"{
            ""error"": {
                ""code"": ""0x80040200"",
                ""message"": ""The record you are trying to access does not exist."",
                ""innererror"": {
                    ""message"": ""Detailed error information"",
                    ""stacktrace"": ""at System.Something...""
                }
            }
        }";

        var response = new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent(errorJson),
            Headers = { { "x-ms-activity-id", "12345-abcde-67890" } }
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, exception.StatusCode);
        Assert.Equal("0x80040200", exception.ErrorCode);
        Assert.Contains("record you are trying to access does not exist", exception.Message);
        Assert.Equal("12345-abcde-67890", exception.ActivityId);
        Assert.NotNull(exception.InnerError);
        Assert.Equal(errorJson, exception.RawResponse);
    }

    [Fact]
    public async Task CreateAsync_WithNonJsonResponse_FallsBackToRawMessage()
    {
        var response = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("Plain text error message")
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Null(exception.ErrorCode);
        Assert.Contains("InternalServerError", exception.Message);
        Assert.Equal("Plain text error message", exception.RawResponse);
    }

    [Fact]
    public async Task CreateAsync_WithEmptyResponse_HandlesGracefully()
    {
        var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("")
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, exception.StatusCode);
        Assert.Empty(exception.RawResponse);
        Assert.NotNull(exception.Message);
    }

    [Fact]
    public async Task CreateAsync_WithNullResponse_ThrowsArgumentNullException()
    {
        await Assert.ThrowsAsync<ArgumentNullException>(() => DataverseException.CreateAsync(null!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void FromErrorContent_PreservesErrorDetails()
    {
        var errorContent = @"{""error"":{""code"":""0x123"",""message"":""Test error""}}";

        var exception = DataverseException.FromErrorContent(errorContent, HttpStatusCode.BadRequest);

        Assert.Equal("0x123", exception.ErrorCode);
        Assert.Contains("Test error", exception.Message);
    }

    [Fact]
    public async Task Message_WithErrorCode_IncludesErrorCodeInMessage()
    {
        var errorJson = @"{""error"":{""code"":""0x80040200"",""message"":""Test message""}}";
        var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(errorJson)
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Contains("0x80040200", exception.Message);
        Assert.Contains("Test message", exception.Message);
    }

    [Fact]
    public async Task Message_WithoutErrorCode_ReturnsBasicMessage()
    {
        var errorJson = @"{""error"":{""message"":""Test message without code""}}";
        var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(errorJson)
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.DoesNotContain("ErrorCode:", exception.Message);
        Assert.Contains("Test message without code", exception.Message);
    }

    [Fact]
    public void FromErrorContent_CreatesExceptionFromJsonString()
    {
        var errorContent = @"{""error"":{""code"":""0x999"",""message"":""Factory method test""}}";

        var exception = DataverseException.FromErrorContent(errorContent, HttpStatusCode.Forbidden);

        Assert.Equal(HttpStatusCode.Forbidden, exception.StatusCode);
        Assert.Equal("0x999", exception.ErrorCode);
        Assert.Contains("Factory method test", exception.Message);
    }

    [Fact]
    public void FromErrorContent_WithNullContent_HandlesGracefully()
    {
        // The parameter is not nullable; a caller without nullable checks can still pass null.
        var exception = DataverseException.FromErrorContent(null!);

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Empty(exception.RawResponse);
    }

    [Fact]
    public async Task ActivityId_FromResponseHeaders_ExtractedCorrectly()
    {
        var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(@"{""error"":{""message"":""Test""}}"),
            Headers = { { "x-ms-activity-id", "test-activity-123" } }
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal("test-activity-123", exception.ActivityId);
    }

    [Fact]
    public async Task ActivityId_WhenHeaderMissing_ReturnsNull()
    {
        var response = new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(@"{""error"":{""message"":""Test""}}")
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Null(exception.ActivityId);
    }

    [Fact]
    public async Task InnerError_WithNestedDetails_PreservesStructure()
    {
        var errorJson = @"{
            ""error"": {
                ""code"": ""0x80040200"",
                ""message"": ""Parent error"",
                ""innererror"": {
                    ""message"": ""Child error"",
                    ""type"": ""System.InvalidOperationException"",
                    ""stacktrace"": ""at MyMethod()""
                }
            }
        }";

        var response = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent(errorJson)
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.NotNull(exception.InnerError);
        Assert.Equal("Child error", exception.InnerError["message"]?.GetValue<string>());
        Assert.Equal("System.InvalidOperationException", exception.InnerError["type"]?.GetValue<string>());
    }

    [Fact]
    public async Task CreateAsync_WithMalformedJson_HandlesParseFailureGracefully()
    {
        var response = new HttpResponseMessage(HttpStatusCode.InternalServerError)
        {
            Content = new StringContent("{this is not valid json")
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, exception.StatusCode);
        Assert.Contains("InternalServerError", exception.Message);
        Assert.Null(exception.ErrorCode);
    }

    // ────────── Error bodies in other shapes ──────────

    [Fact]
    public void FromErrorContent_WithNumericCode_KeepsTheCodeAndMessage()
    {
        var exception = DataverseException.FromErrorContent("{\"error\":{\"code\":-2147220891,\"message\":\"Record is locked\"}}", HttpStatusCode.BadRequest);

        Assert.Equal("-2147220891", exception.ErrorCode);
        Assert.Contains("Record is locked", exception.Message);
    }

    [Theory]
    [InlineData("{\"error\":\"Something broke\"}", "Something broke")]                   // error is a string
    [InlineData("{\"Message\":\"An error has occurred.\"}", "An error has occurred.")]   // no error object (gateway/ASP.NET shape)
    [InlineData("[\"unexpected\"]", "unexpected")]                                       // not an object at all
    public void FromErrorContent_WithoutAnErrorObject_IncludesTheBodyInTheMessage(string body, string expected)
    {
        var exception = DataverseException.FromErrorContent(body, HttpStatusCode.BadGateway);

        Assert.Contains(expected, exception.Message);
        Assert.Contains("BadGateway", exception.Message);
        Assert.Null(exception.ErrorCode);
        Assert.Equal(body, exception.RawResponse);
    }

    [Fact]
    public void FromErrorContent_WithNullMessage_KeepsTheDefaultMessage()
    {
        var exception = DataverseException.FromErrorContent("{\"error\":{\"code\":\"0x1\",\"message\":null}}");

        Assert.Equal("0x1", exception.ErrorCode);
        Assert.StartsWith("Dataverse API request failed.", exception.Message);
    }

    // ────────── As Dataverse actually responds (probed 2026-11-18; live tests in ErrorModelTests) ──────────

    [Fact]
    public async Task ActivityId_ComesFromTheServiceRequestIdHeader_ThatDataverseSends()
    {
        // Dataverse sends x-ms-service-request-id and REQ_ID, not x-ms-activity-id.
        using var response = new HttpResponseMessage(HttpStatusCode.NotFound)
        {
            Content = new StringContent("{\"error\":{\"code\":\"0x80040217\",\"message\":\"Does Not Exist\"}}"),
            Headers = { { "x-ms-service-request-id", "e4739bcc-2531-464f-9040-c9ae1eaec418" }, { "REQ_ID", "e4739bcc-2531-464f-9040-c9ae1eaec418" } }
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal("e4739bcc-2531-464f-9040-c9ae1eaec418", exception.ActivityId);
    }

    [Fact]
    public async Task ActivityId_FallsBackToReqId()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent(""), Headers = { { "REQ_ID", "abc" } } };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal("abc", exception.ActivityId);
    }

    [Fact]
    public async Task AnHtmlErrorPage_GivesAShortMessage_AndKeepsThePage()
    {
        // IIS rejects some URLs before they reach Dataverse, with a page like this one.
        const string html = "<!DOCTYPE html>\n<html>\n<head>\n<title>Runtime Error</title>\n</head><body>...</body></html>";
        using var response = new HttpResponseMessage(HttpStatusCode.BadRequest) { Content = new StringContent(html) };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.StartsWith("Dataverse API failed with status 400 (BadRequest): Runtime Error. The response was an HTML page", exception.Message);
        Assert.DoesNotContain("<", exception.Message);
        Assert.Equal(html, exception.RawResponse);
        Assert.Null(exception.ErrorCode);
    }

    [Fact]
    public async Task A401WithAnEmptyBody_UsesTheReasonHeader()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.Unauthorized)
        {
            Content = new StringContent(""),
            Headers = { { "401_Error_Reason", "Authorization header value format is incorrect (Expected Format:Bearer access_token)." } }
        };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal("Dataverse API failed with status 401 (Unauthorized): Authorization header value format is incorrect (Expected Format:Bearer access_token).", exception.Message);
    }

    [Fact]
    public async Task AnEmptyBody_WithoutAReason_StatesTheStatus()
    {
        using var response = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { Content = new StringContent("") };

        var exception = await DataverseException.CreateAsync(response, TestContext.Current.CancellationToken);

        Assert.Equal("Dataverse API failed with status 503 (ServiceUnavailable).", exception.Message);
    }
}
