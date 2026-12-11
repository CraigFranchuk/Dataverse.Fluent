using System.Net;
using System.Text;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests that a <c>$batch</c> response is parsed and correlated with the queued operations, including
/// responses that omit Content-IDs, reorder parts, use LF line endings, or omit operations entirely.
/// </summary>
public class BatchResponseParsingTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid Id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");
    private static readonly Guid Id2 = Guid.Parse("00000000-0000-0000-0000-000000000002");

    private static BatchBuilder CreateBatch(
        Action<BatchBuilder> configure, string responseBody, HttpStatusCode status, string contentType)
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        var content = new StringContent(responseBody, Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse(contentType);
        handler.AddResponse(_ => true, new HttpResponseMessage(status) { Content = content });

        var batch = client.Batch();
        configure(batch);
        return batch;
    }

    private static Task<BatchResult> ExecuteAsync(
        Action<BatchBuilder> configure, string responseBody,
        HttpStatusCode status = HttpStatusCode.OK, string contentType = "multipart/mixed")
        => CreateBatch(configure, responseBody, status, contentType).ExecuteAsync();

    private static Task<BatchResult> ExecuteOrThrowAsync(
        Action<BatchBuilder> configure, string responseBody,
        HttpStatusCode status = HttpStatusCode.OK, string contentType = "multipart/mixed")
        => CreateBatch(configure, responseBody, status, contentType).ExecuteOrThrowAsync();

    // One application/http response part. The inner headers end with CRLF each.
    private static string Part(string statusLine, int? contentId = null, string innerHeaders = "", string body = "")
        => "Content-Type: application/http\r\n"
           + (contentId is { } id ? $"Content-ID: {id}\r\n" : "")
           + "\r\n"
           + $"HTTP/1.1 {statusLine}\r\n"
           + innerHeaders
           + "\r\n"
           + body + "\r\n";

    private static string Created(Guid id, int? contentId = null)
        => Part("201 Created", contentId, $"OData-EntityId: {BaseUrl}/testaccounts({id})\r\n");

    private static string Changeset(string boundary, params string[] parts)
        => $"Content-Type: multipart/mixed; boundary={boundary}\r\n\r\n"
           + string.Concat(parts.Select(p => $"--{boundary}\r\n{p}"))
           + $"--{boundary}--\r\n";

    private static string Batch(params string[] items)
        => string.Concat(items.Select(i => $"--batchresponse_1\r\n{i}")) + "--batchresponse_1--";

    private const string ErrorBody = "{\"error\":{\"code\":\"0x80040265\",\"message\":\"validation failed\"}}";

    [Fact]
    public async Task ANotModifiedResponse_ToAConditionalGet_IsASuccess()
    {
        // 304 is the answer If-None-Match asks for; it made ThrowIfAnyFailed throw (#165).
        var request = new DataverseRequest(HttpMethod.Get, $"testaccounts({Id1})");
        request.Headers["If-None-Match"] = "W/\"1\"";

        var result = await ExecuteAsync(b => b.Add(request), Batch(Part("304 Not Modified")));

        var operation = Assert.Single(result.Results);
        Assert.Equal(HttpStatusCode.NotModified, operation.StatusCode);
        Assert.Equal(BatchOperationOutcome.Succeeded, operation.Outcome);
        Assert.True(result.AllSucceeded);
        result.ThrowIfAnyFailed();
    }

    [Fact]
    public async Task ABatchOfOneConditionalGet_AnsweredWith304AsAWhole_IsThatOperationsResult()
    {
        // Without continue-on-error Dataverse answers the whole batch with 304 and no body (checked live, #165).
        var request = new DataverseRequest(HttpMethod.Get, $"testaccounts({Id1})");
        request.Headers["if-none-match"] = "W/\"1\"";

        var result = await ExecuteAsync(b => b.Add(request), string.Empty, HttpStatusCode.NotModified);

        var operation = Assert.Single(result.Results);
        Assert.Equal(1, operation.ContentId);
        Assert.Equal(HttpStatusCode.NotModified, operation.StatusCode);
        Assert.True(result.AllSucceeded);
    }

    [Fact]
    public async Task AConditionalGet_BesideOtherOperations_NeedsContinueOnError()
    {
        // Dataverse would stop at the 304 and return no body, losing the other operations' results.
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        var request = new DataverseRequest(HttpMethod.Get, $"testaccounts({Id1})");
        request.Headers["If-None-Match"] = "W/\"1\"";
        var batch = client.Batch().AddCreate(new TestAccount { Name = "A" }).Add(request);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(TestContext.Current.CancellationToken));

        Assert.Contains("ContinueOnError()", ex.Message);
        Assert.Empty(handler.Requests);

        // The builder is still usable, and a create-only upsert (If-None-Match: * on a write) is not a conditional GET.
        var content = new StringContent(Batch(Changeset("cs", Created(Id1, 1)), Part("304 Not Modified")), Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/mixed");
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        var result = await batch.ContinueOnError().ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.NotModified], result.Results.Select(r => r.StatusCode));
        Assert.True(result.AllSucceeded);

        var write = new DataverseRequest(HttpMethod.Patch, $"testaccounts({Id2})") { Payload = [] };
        write.Headers["If-None-Match"] = "*";
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
        await client.Batch().AddGet("WhoAmI").Add(write).ExecuteAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task MissingContentIds_InMultipleChangesets_AreAssignedInOperationOrder()
    {
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddCreate(new TestAccount { Name = "B" })
                  .NewChangeset()
                  .AddUpdate(Guid.NewGuid(), new TestAccount { Name = "C" }),
            Batch(
                Changeset("changesetresponse_1", Created(Id1), Created(Id2)),
                Changeset("changesetresponse_2", Part("204 No Content"))));

        Assert.Equal([1, 2, 3], result.Results.Select(r => r.ContentId));
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.Created, HttpStatusCode.NoContent], result.Results.Select(r => r.StatusCode));
        Assert.Equal([Id1, Id2, null], result.Results.Select(r => r.EntityId));
    }

    [Fact]
    public async Task AChangesetErrorThatNamesNoOperation_IsReportedForEveryOperation_AndLaterOperationsStayAligned()
    {
        // Dataverse tags the error with the failing operation's Content-ID (see the live-shape tests below). Without
        // one nothing says which operation failed, so none is singled out (#159). The failed changeset returns ONE
        // part for two operations, and the next changeset still gets its own response.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddCreate(new TestAccount { Name = "B" })
                  .NewChangeset()
                  .AddUpdate(Guid.NewGuid(), new TestAccount { Name = "C" })
                  .ContinueOnError(),
            Batch(
                Part("400 Bad Request", body: ErrorBody),
                Changeset("changesetresponse_2", Part("204 No Content"))));

        Assert.Equal([1, 2, 3], result.Results.Select(r => r.ContentId));
        Assert.Equal(
            [BatchOperationOutcome.ChangesetFailed, BatchOperationOutcome.ChangesetFailed, BatchOperationOutcome.Succeeded],
            result.Results.Select(r => r.Outcome));
        Assert.All(result.Results.Take(2), r =>
        {
            Assert.Equal(HttpStatusCode.BadRequest, r.StatusCode);
            Assert.Equal(ErrorBody, r.Body);
        });
        Assert.Equal(HttpStatusCode.NoContent, result.Results[2].StatusCode);

        // The changeset's operations share one Error (#374); the operation that succeeded has none.
        Assert.Same(result.Results[0].Error, result.Results[1].Error);
        Assert.Equal("0x80040265", result.Results[0].Error?.ErrorCode);
        Assert.Null(result.Results[2].Error);

        // One error for the changeset, not one for each of its operations.
        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);
        Assert.Same(result.Results[0].Error, Assert.Single(ex.InnerExceptions));
        Assert.Equal("0x80040265", Assert.IsType<DataverseException>(Assert.Single(ex.InnerExceptions)).ErrorCode);
        Assert.Equal([1, 2], ex.FailedOperations.Select(f => f.ContentId));
        Assert.Equal(
            "2 of 3 batch operation(s) did not succeed. The changeset of Content-ID 1, 2 failed with 400 BadRequest, and the " +
            "response does not say which operation caused it: validation failed (ErrorCode: 0x80040265).",
            ex.Message);
    }

    [Fact]
    public async Task TwoChangesetsThatFailWithTheSameErrorAndNameNoOperation_AreTwoErrors()
    {
        // Each changeset's operations share their own Error, so two adjacent changesets whose errors have the same
        // status and body, and no request ID, stay two errors (#374). Whether Dataverse sends this: needs live check.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddCreate(new TestAccount { Name = "B" })
                  .NewChangeset()
                  .AddCreate(new TestAccount { Name = "C" })
                  .AddCreate(new TestAccount { Name = "D" })
                  .ContinueOnError(),
            Batch(
                Part("400 Bad Request", body: ErrorBody),
                Part("400 Bad Request", body: ErrorBody)));

        var r = result.Results;
        Assert.All(r, op => Assert.Equal(BatchOperationOutcome.ChangesetFailed, op.Outcome));
        Assert.Same(r[0].Error, r[1].Error);
        Assert.Same(r[2].Error, r[3].Error);
        Assert.NotSame(r[1].Error, r[2].Error);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);
        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.Same(r[0].Error, ex.InnerExceptions[0]);
        Assert.Same(r[2].Error, ex.InnerExceptions[1]);
        Assert.Equal([1, 2, 3, 4], ex.FailedOperations.Select(f => f.ContentId));
        Assert.Equal(
            "4 of 4 batch operation(s) did not succeed. " +
            "The changeset of Content-ID 1, 2 failed with 400 BadRequest, and the response does not say which operation caused it: validation failed (ErrorCode: 0x80040265). " +
            "The changeset of Content-ID 3, 4 failed with 400 BadRequest, and the response does not say which operation caused it: validation failed (ErrorCode: 0x80040265).",
            ex.Message);
    }

    [Fact]
    public async Task AChangesetErrorThatNamesAnOperationOutsideTheChangeset_IsReportedForEveryOperation()
    {
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" }).AddCreate(new TestAccount { Name = "B" }),
            Batch(Changeset("changesetresponse_1", Part("400 Bad Request", contentId: 9, body: ErrorBody))),
            status: HttpStatusCode.BadRequest);

        Assert.Equal([1, 2], result.Results.Select(r => r.ContentId));
        Assert.All(result.Results, r => Assert.Equal(BatchOperationOutcome.ChangesetFailed, r.Outcome));
    }

    // ────────── Responses in the shape Dataverse sends them (checked 2026-12-02, #159) ──────────

    [Fact]
    public async Task LiveShape_AChangesetFailingAtItsSecondOperation_BlamesThatOperation()
    {
        // The failed changeset is still a nested multipart body, holding one part with the failing Content-ID.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "ok" }).AddUpdate(Guid.NewGuid(), new TestAccount { Name = "missing" }),
            Batch(Changeset("changesetresponse_1", Part("404 Not Found", contentId: 2, body: ErrorBody))),
            status: HttpStatusCode.NotFound);

        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        Assert.Equal(BatchOperationOutcome.Failed, result.Results[1].Outcome);
        Assert.Equal(HttpStatusCode.NotFound, result.Results[1].StatusCode);
    }

    [Fact]
    public async Task LiveShape_ContinueOnError_AFailedChangesetThenAGetWithoutAContentId()
    {
        // The part of a top-level GET never has a Content-ID, so its position identifies it.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddUpdate(Guid.NewGuid(), new TestAccount { Name = "missing" })
                  .AddCreate(new TestAccount { Name = "C" })
                  .AddGet("WhoAmI")
                  .ContinueOnError(),
            Batch(
                Changeset("changesetresponse_1", Part("404 Not Found", contentId: 2, body: ErrorBody)),
                Part("200 OK", body: "{\"UserId\":\"x\"}")));

        Assert.Equal([1, 2, 3, 4], result.Results.Select(r => r.ContentId));
        Assert.Equal(
            [BatchOperationOutcome.RolledBack, BatchOperationOutcome.Failed, BatchOperationOutcome.RolledBack, BatchOperationOutcome.Succeeded],
            result.Results.Select(r => r.Outcome));
        Assert.Equal("{\"UserId\":\"x\"}", result.Results[3].Body);
    }

    // ────────── Parts that are missing or cannot be read ──────────

    [Fact]
    public async Task AnUnreadablePart_KeepsItsPlace_SoLaterResponsesStayWithTheirOperations()
    {
        // Dropping the part would give the second operation the third one's response (#159).
        var result = await ExecuteAsync(
            b => b.AddGet("a").AddGet("b").AddGet("c").ContinueOnError(),
            Batch(
                Part("200 OK", body: "{\"name\":\"A\"}"),
                "Content-Type: application/http\r\n\r\nnot an http response\r\n",
                Part("200 OK", body: "{\"name\":\"C\"}")));

        Assert.Equal([1, 2, 3], result.Results.Select(r => r.ContentId));
        Assert.Equal("{\"name\":\"A\"}", result.Results[0].Body);
        Assert.Equal(BatchOperationOutcome.NotExecuted, result.Results[1].Outcome);
        Assert.Contains("could not be parsed", result.Results[1].Body);
        Assert.Equal("{\"name\":\"C\"}", result.Results[2].Body);
    }

    [Fact]
    public async Task AnUnreadablePartInAChangeset_DoesNotMoveTheOtherParts()
    {
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddCreate(new TestAccount { Name = "B" })
                  .AddRetrieve<TestAccount>(Guid.NewGuid()),
            Batch(
                Changeset("changesetresponse_1",
                    "Content-Type: application/http\r\nContent-ID: 1\r\n\r\ngarbage\r\n",
                    Created(Id2, contentId: 2)),
                Part("200 OK", body: "{\"name\":\"Existing\"}")));

        Assert.Equal(BatchOperationOutcome.NotExecuted, result.Results[0].Outcome);
        Assert.Equal(Id2, result.Results[1].EntityId);
        Assert.Equal("{\"name\":\"Existing\"}", result.Results[2].Body);
    }

    [Fact]
    public async Task AChangesetMissingOnePart_MatchesTheOthersByContentId()
    {
        // In order, the second operation would be given the third one's response.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddCreate(new TestAccount { Name = "B" })
                  .AddCreate(new TestAccount { Name = "C" }),
            Batch(Changeset("changesetresponse_1", Created(Id1, contentId: 1), Created(Id2, contentId: 3))));

        Assert.Equal([Id1, null, Id2], result.Results.Select(r => r.EntityId));
        Assert.Equal(BatchOperationOutcome.NotExecuted, result.Results[1].Outcome);
    }

    [Fact]
    public async Task AChangesetWithFewerPartsThanOperations_DoesNotTakeTheNextItemsResponse()
    {
        // The changeset's item holds one part; the GET's response is the next top-level item, not the changeset's.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddCreate(new TestAccount { Name = "B" })
                  .AddRetrieve<TestAccount>(Guid.NewGuid()),
            Batch(
                Changeset("changesetresponse_1", Created(Id1)),
                Part("200 OK", body: "{\"name\":\"Existing\"}")));

        Assert.Equal(Id1, result.Results[0].EntityId);
        Assert.Equal(BatchOperationOutcome.NotExecuted, result.Results[1].Outcome);
        Assert.Equal(HttpStatusCode.OK, result.Results[2].StatusCode);
        Assert.Equal("{\"name\":\"Existing\"}", result.Results[2].Body);
    }

    [Fact]
    public async Task OutOfOrderParts_InAChangeset_AreCorrelatedByContentId()
    {
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .AddUpdate(Guid.NewGuid(), new TestAccount { Name = "B" }),
            Batch(Changeset("changesetresponse_1",
                Part("204 No Content", contentId: 2),
                Created(Id1, contentId: 1))));

        Assert.Equal(1, result.Results[0].ContentId);
        Assert.Equal(HttpStatusCode.Created, result.Results[0].StatusCode);
        Assert.Equal(Id1, result.Results[0].EntityId);
        Assert.Equal(2, result.Results[1].ContentId);
        Assert.Equal(HttpStatusCode.NoContent, result.Results[1].StatusCode);
    }

    [Fact]
    public async Task LfOnlyLineEndings_AreParsed()
    {
        var body = Batch(
                Changeset("changesetresponse_1", Created(Id1, contentId: 1)),
                Part("200 OK", contentId: 2, "Content-Type: application/json\r\n", "{\"name\":\"Existing\"}"))
            .Replace("\r\n", "\n");

        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" }).AddRetrieve<TestAccount>(Guid.NewGuid()),
            body);

        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.OK], result.Results.Select(r => r.StatusCode));
        Assert.Equal(Id1, result.Results[0].EntityId);
        Assert.Equal("{\"name\":\"Existing\"}", result.Results[1].Body);
    }

    [Fact]
    public async Task BoundaryFromTheContentTypeHeader_IsUsed()
    {
        // A preamble before the first delimiter defeats boundary sniffing, so the header value must be used.
        var body = "preamble\r\n" + Batch(Changeset("changesetresponse_1", Created(Id1, contentId: 1)));

        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" }),
            body,
            contentType: "multipart/mixed; boundary=batchresponse_1");

        Assert.Equal(Id1, Assert.Single(result.Results).EntityId);
    }

    [Fact]
    public async Task StandaloneGet_WithNoBody_HasEmptyBody()
    {
        var result = await ExecuteAsync(
            b => b.AddRetrieve<TestAccount>(Guid.NewGuid()),
            Batch(Part("404 Not Found", contentId: 1)));

        var only = Assert.Single(result.Results);
        Assert.Equal(HttpStatusCode.NotFound, only.StatusCode);
        Assert.Equal(string.Empty, only.Body);
    }

    // ────────── Operations without a response part ──────────

    [Fact]
    public async Task OperationsAfterTheBatchStopped_AreReportedAsNotExecuted()
    {
        // Without continue-on-error Dataverse stops at the first failure: later operations get no part.
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .NewChangeset()
                  .AddCreate(new TestAccount { Name = "B" })
                  .AddRetrieve<TestAccount>(Guid.NewGuid()),
            Batch(Changeset("changesetresponse_1", Part("400 Bad Request", contentId: 1, body: ErrorBody))),
            status: HttpStatusCode.BadRequest);

        Assert.Equal([1, 2, 3], result.Results.Select(r => r.ContentId));
        Assert.Equal(HttpStatusCode.BadRequest, result.Results[0].StatusCode);
        Assert.Equal(BatchOperationOutcome.Failed, result.Results[0].Outcome);
        Assert.NotNull(result.Results[0].Error);
        Assert.All(result.Results.Skip(1), r =>
        {
            Assert.Equal(HttpStatusCode.FailedDependency, r.StatusCode);
            Assert.Equal(BatchOperationOutcome.NotExecuted, r.Outcome); // never executed, rather than rolled back
            Assert.Contains("No response", r.Body);
            Assert.Null(r.Error); // a consequence, not an error of its own
        });
        Assert.False(result.AllSucceeded);
    }

    [Fact]
    public async Task UnparseableResponse_ReportsEveryOperationAsFailed_NotSucceeded()
    {
        var result = await ExecuteAsync(
            b => b.AddCreate(new TestAccount { Name = "A" }).AddRetrieve<TestAccount>(Guid.NewGuid()),
            "--batchresponse_1\r\nnot an http response\r\n--batchresponse_1--");

        Assert.Equal(2, result.Results.Count);
        Assert.False(result.AllSucceeded);
        Assert.All(result.Results, r => Assert.Equal(BatchOperationOutcome.NotExecuted, r.Outcome));
        Assert.All(result.Results, r => Assert.Null(r.Error));
        Assert.Empty(Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed).InnerExceptions);
    }

    // ────────── ExecuteOrThrowAsync (#385) ──────────

    private const string RequestId = "7d1a2f8e-0000-4000-8000-000000000002";

    // A changeset of two creates whose second Dataverse rejected, in the shape it sends without continue-on-error.
    private static readonly string RejectedSecondCreate = Batch(Changeset("changesetresponse_1",
        Part("400 Bad Request", contentId: 2,
            innerHeaders: $"REQ_ID: {RequestId}\r\nContent-Type: application/json\r\n", body: ErrorBody)));

    private static void AddTwoCreates(BatchBuilder b)
        => b.AddCreate(new TestAccount { Name = "A" }).AddCreate(new TestAccount { Name = "B" });

    // ────────── BatchOperationResult.Error (#374) ──────────

    [Fact]
    public async Task Error_OfARejectedOperation_CarriesItsRequestId()
    {
        var result = await ExecuteAsync(AddTwoCreates, RejectedSecondCreate, HttpStatusCode.BadRequest);

        var error = Assert.IsType<DataverseException>(result.Results[1].Error);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("0x80040265", error.ErrorCode);
        Assert.Equal("validation failed (ErrorCode: 0x80040265)", error.Message);
        Assert.Equal(RequestId, error.ActivityId);
        Assert.Equal(ErrorBody, error.RawResponse);

        // The rolled-back operation is a consequence of that error, not an error of its own.
        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        Assert.Null(result.Results[0].Error);

        Assert.Same(result.Results[1].Error, Assert.Single(Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed).InnerExceptions));
    }

    [Fact]
    public async Task AChangesetErrorThatNamesNoOperation_SharesItsRequestId()
    {
        var result = await ExecuteAsync(
            AddTwoCreates,
            Batch(Changeset("changesetresponse_1", Part("400 Bad Request", contentId: 9,
                innerHeaders: $"REQ_ID: {RequestId}\r\nContent-Type: application/json\r\n", body: ErrorBody))),
            HttpStatusCode.BadRequest);

        var error = Assert.IsType<DataverseException>(result.Results[0].Error);
        Assert.Same(error, result.Results[1].Error);
        Assert.Equal(RequestId, error.ActivityId);
        Assert.Equal(ErrorBody, error.RawResponse);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_ARejectedOperationInAChangeset_ThrowsItsDataverseException()
    {
        var ex = await Assert.ThrowsAsync<DataverseException>(
            () => ExecuteOrThrowAsync(AddTwoCreates, RejectedSecondCreate, HttpStatusCode.BadRequest));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80040265", ex.ErrorCode);
        Assert.Equal(RequestId, ex.ActivityId);
        Assert.Equal("validation failed (ErrorCode: 0x80040265)", ex.Message);
        Assert.Equal(ErrorBody, ex.RawResponse);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_ThrowsTheErrorThrowIfAnyFailedListsFirst()
    {
        var result = await ExecuteAsync(AddTwoCreates, RejectedSecondCreate, HttpStatusCode.BadRequest);
        var listed = Assert.IsType<DataverseException>(
            Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed).InnerExceptions[0]);
        Assert.Same(result.Results[1].Error, listed);

        // Two batches are sent, so the exceptions are two instances with the same values: the rejected operation's Error.
        var thrown = await Assert.ThrowsAsync<DataverseException>(
            () => ExecuteOrThrowAsync(AddTwoCreates, RejectedSecondCreate, HttpStatusCode.BadRequest));

        Assert.Equal(listed.StatusCode, thrown.StatusCode);
        Assert.Equal(listed.ErrorCode, thrown.ErrorCode);
        Assert.Equal(listed.ActivityId, thrown.ActivityId);
        Assert.Equal(listed.Message, thrown.Message);
        Assert.Equal(listed.RawResponse, thrown.RawResponse);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_ABatchStoppedAtAFailure_ThrowsTheFailureNotItsConsequences()
    {
        // The operations after the failure are NotExecuted: consequences, not errors of their own.
        var ex = await Assert.ThrowsAsync<DataverseException>(() => ExecuteOrThrowAsync(
            b => b.AddCreate(new TestAccount { Name = "A" })
                  .NewChangeset()
                  .AddCreate(new TestAccount { Name = "B" })
                  .AddRetrieve<TestAccount>(Guid.NewGuid()),
            Batch(Changeset("changesetresponse_1", Part("400 Bad Request", contentId: 1, body: ErrorBody))),
            HttpStatusCode.BadRequest));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80040265", ex.ErrorCode);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_AFailedTopLevelGet_ThrowsItsDataverseException()
    {
        var ex = await Assert.ThrowsAsync<DataverseException>(() => ExecuteOrThrowAsync(
            b => b.AddRetrieve<TestAccount>(Id1),
            Batch(Part("404 Not Found", innerHeaders: $"REQ_ID: {RequestId}\r\nContent-Type: application/json\r\n",
                body: "{\"error\":{\"code\":\"0x80040217\",\"message\":\"missing\"}}")),
            HttpStatusCode.NotFound));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80040217", ex.ErrorCode);
        Assert.Equal(RequestId, ex.ActivityId);
        Assert.Equal("missing (ErrorCode: 0x80040217)", ex.Message);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_AChangesetErrorThatNamesNoOperation_ThrowsTheChangesetsOneError()
    {
        // Both operations are ChangesetFailed, and they are one error, not two.
        var ex = await Assert.ThrowsAsync<DataverseException>(() => ExecuteOrThrowAsync(
            AddTwoCreates,
            Batch(Changeset("changesetresponse_1", Part("400 Bad Request", contentId: 9,
                innerHeaders: $"REQ_ID: {RequestId}\r\nContent-Type: application/json\r\n", body: ErrorBody))),
            HttpStatusCode.BadRequest));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80040265", ex.ErrorCode);
        Assert.Equal(RequestId, ex.ActivityId);
        Assert.Equal("validation failed (ErrorCode: 0x80040265)", ex.Message);
        Assert.Equal(ErrorBody, ex.RawResponse);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_SeveralErrorsInTheResponse_ThrowsBatchOperationException()
    {
        // Dataverse does not send two errors without continue-on-error; a custom transport can. None is dropped.
        var ex = await Assert.ThrowsAsync<BatchOperationException>(() => ExecuteOrThrowAsync(
            b => b.AddRetrieve<TestAccount>(Id1).AddRetrieve<TestAccount>(Id2),
            Batch(
                Part("404 Not Found", body: "{\"error\":{\"code\":\"0x1\",\"message\":\"one\"}}"),
                Part("404 Not Found", body: "{\"error\":{\"code\":\"0x2\",\"message\":\"two\"}}"))));

        Assert.Equal(["0x1", "0x2"], ex.InnerExceptions.Select(e => Assert.IsType<DataverseException>(e).ErrorCode));
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_UnparseableResponse_ThrowsBatchOperationExceptionWithNoInnerExceptions()
    {
        var ex = await Assert.ThrowsAsync<BatchOperationException>(() => ExecuteOrThrowAsync(
            b => b.AddCreate(new TestAccount { Name = "A" }).AddRetrieve<TestAccount>(Guid.NewGuid()),
            "--batchresponse_1\r\nnot an http response\r\n--batchresponse_1--"));

        Assert.Empty(ex.InnerExceptions);
        Assert.EndsWith("the batch response could not be read.", ex.Message);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_WhenAllSucceed_ReturnsTheResult()
    {
        BatchReference first = default;

        var result = await ExecuteOrThrowAsync(
            b => b.AddCreate(new TestAccount { Name = "A" }, out first).AddCreate(new TestAccount { Name = "B" }),
            Batch(Changeset("cs", Created(Id1, 1), Created(Id2, 2))));

        Assert.Equal(Id1, result[first].EntityId);
        Assert.True(result.AllSucceeded);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.NotModified)]
    public async Task ExecuteOrThrowAsync_ALoneConditionalGetAnswered304_ReturnsTheResult(HttpStatusCode batchStatus)
    {
        // A 304 part, or the whole batch answered 304 with no body, as Dataverse answers a lone conditional GET (#165).
        var request = new DataverseRequest(HttpMethod.Get, $"testaccounts({Id1})");
        request.Headers["If-None-Match"] = "W/\"1\"";
        var body = batchStatus == HttpStatusCode.OK ? Batch(Part("304 Not Modified")) : string.Empty;

        var result = await ExecuteOrThrowAsync(b => b.Add(request), body, batchStatus);

        Assert.Equal(HttpStatusCode.NotModified, Assert.Single(result.Results).StatusCode);
    }

    // ────────── Lookup bindings to earlier operations ──────────

    [Fact]
    public async Task AddCreate_WithLookupBindingsAndReference_BindsAndReturnsItsOwnReference()
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("--batchresponse_1--") });

        var batch = client.Batch()
            .AddCreate(new TestAccount { Name = "Parent" }, out var parent)
            .AddCreate(new TestContact { FirstName = "Child" },
                new Dictionary<string, BatchReference> { ["parentcustomerid_account"] = parent },
                out var child);
        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(1, parent.ContentId);
        Assert.Equal(2, child.ContentId);
        Assert.Contains("\"parentcustomerid_account@odata.bind\":\"$1\"", Assert.Single(handler.Requests).Body);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    public void AddCreate_WithBlankNavigationPropertyInBindings_Throws(string navigationProperty)
    {
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(new TestHttpMessageHandler()));
        var batch = client.Batch().AddCreate(new TestAccount { Name = "Parent" }, out var parent);

        Assert.ThrowsAny<ArgumentException>(() => batch.AddCreate(
            new TestContact(), new Dictionary<string, BatchReference> { [navigationProperty] = parent }));
    }

    [Fact]
    public void AddCreate_BindingToAnOperationInAnEarlierChangeset_Throws()
    {
        // Dataverse resolves $n references only within the same changeset.
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(new TestHttpMessageHandler()));
        var batch = client.Batch()
            .AddCreate(new TestAccount { Name = "Parent" }, out var parent)
            .NewChangeset();

        var ex = Assert.Throws<ArgumentException>(() => batch.AddCreate(
            new TestContact(), new Dictionary<string, BatchReference> { ["parentcustomerid_account"] = parent }));
        Assert.Contains("changeset", ex.Message);
    }
}
