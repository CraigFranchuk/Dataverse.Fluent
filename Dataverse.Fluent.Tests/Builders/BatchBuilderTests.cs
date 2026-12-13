using System.Net;
using System.Text;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

public class BatchBuilderTests
{
    private DataverseClient CreateTestClient(TestHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
        return new DataverseClient(
            "https://test.crm.dynamics.com/api/data/v9.2",
            () => Task.FromResult("test-token"),
            httpClient
        );
    }

    [Fact]
    public void Constructor_WithNullClient_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new BatchBuilder(null!));
    }

    [Fact]
    public async Task Constructor_WithCustomBatchId_UsesProvidedId()
    {
        var batchId = Guid.NewGuid();

        var request = await CaptureBatchRequestAsync(b => b.AddCreate(new TestAccount { Name = "x" }), batchId);

        Assert.Equal($"multipart/mixed; boundary=\"batch_{batchId:N}\"", request.Header("Content-Type"));
        Assert.StartsWith($"--batch_{batchId:N}\r\n", request.Body);
    }

    [Fact]
    public async Task AddCreate_WithEntity_EmitsPostWithPayload()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddCreate(new TestAccount { Name = "Test Account", Revenue = 100000m }));

        Assert.Contains($"POST {BaseUrl}/testaccounts HTTP/1.1\r\n", body);
        Assert.Contains("\"name\":\"Test Account\"", body);
        Assert.Contains("\"revenue\":100000", body);
    }

    [Fact]
    public async Task AddCreate_WithCustomEntitySet_UsesProvidedName()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddCreate(new TestAccount { Name = "Test Account" }, "custom_accounts"));

        Assert.Contains($"POST {BaseUrl}/custom_accounts HTTP/1.1\r\n", body);
    }

    [Fact]
    public async Task AddUpdate_WithEntityAndId_EmitsPatchToRecord()
    {
        var accountId = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddUpdate(accountId, new TestAccount { Name = "Updated Account" }));

        Assert.Contains($"PATCH {BaseUrl}/testaccounts({accountId}) HTTP/1.1\r\n", body);
        Assert.Contains("\"name\":\"Updated Account\"", body);
    }

    [Fact]
    public async Task AddUpdate_WithCustomEntitySet_UsesProvidedName()
    {
        var accountId = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddUpdate(accountId, new TestAccount { Name = "x" }, "custom_accounts"));

        Assert.Contains($"PATCH {BaseUrl}/custom_accounts({accountId}) HTTP/1.1\r\n", body);
    }

    [Fact]
    public async Task AddDeepInsert_WithParentAndChildren_EmitsNestedArray()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddDeepInsert(
            new TestAccount { Name = "Parent Account" }, "contact_customer_accounts", new { name = "Child 1" }, new { name = "Child 2" }));

        Assert.Contains($"POST {BaseUrl}/testaccounts HTTP/1.1\r\n", body);
        Assert.Contains("\"contact_customer_accounts\":[{\"name\":\"Child 1\"},{\"name\":\"Child 2\"}]", body);
    }

    [Fact]
    public async Task AddAssociate_EmitsRefPostWithODataId()
    {
        var accountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddAssociate("accounts", accountId, "contact_customer_accounts", "contacts", contactId));

        Assert.Contains($"POST {BaseUrl}/accounts({accountId})/contact_customer_accounts/$ref HTTP/1.1\r\n", body);
        Assert.Contains($"{{\"@odata.id\":\"{BaseUrl}/contacts({contactId})\"}}", body);
    }

    [Fact]
    public async Task ContinueOnError_WithFalseValue_TurnsItOff()
    {
        var request = await CaptureBatchRequestAsync(b => b.AddCreate(new TestAccount { Name = "x" }).ContinueOnError().ContinueOnError(false));

        Assert.Null(request.Header("Prefer"));
    }

    [Fact]
    public async Task ContinueOnError_WithDefaultValue_EnablesIt()
    {
        var request = await CaptureBatchRequestAsync(b => b.AddCreate(new TestAccount { Name = "x" }).ContinueOnError());

        Assert.Equal("odata.continue-on-error", request.Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteAsync_WithSingleCreate_SendsBatchRequest()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req => req.Method == HttpMethod.Post &&
                   req.RequestUri!.ToString().Contains("/$batch") &&
                   req.Content is MultipartContent,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 201 Created\r\n\r\n{}", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account", Revenue = 100000m };
        batch.AddCreate(account);

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
        Assert.True(response.AllSucceeded);
    }

    [Fact]
    public async Task ExecuteAsync_WithMultipleOperations_EmitsOneChangesetWithSequentialContentIds()
    {
        var accountId = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b
            .AddCreate(new TestAccount { Name = "Account 1" })
            .AddCreate(new TestAccount { Name = "Account 2" })
            .AddUpdate(accountId, new TestAccount { Name = "Updated" }));

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "Content-Type: multipart/mixed; boundary=\"?changeset_"));
        Assert.Equal(2, System.Text.RegularExpressions.Regex.Matches(body, $"POST {BaseUrl}/testaccounts HTTP/1.1").Count);
        Assert.Contains($"PATCH {BaseUrl}/testaccounts({accountId}) HTTP/1.1", body);
        Assert.True(
            body.IndexOf("Content-ID: 1\r\n") < body.IndexOf("Content-ID: 2\r\n")
            && body.IndexOf("Content-ID: 2\r\n") < body.IndexOf("Content-ID: 3\r\n"),
            "Content-IDs 1-3 should be emitted in order");
    }

    [Fact]
    public async Task ExecuteAsync_WithContinueOnError_AddsPreferHeader()
    {
        var request = await CaptureBatchRequestAsync(b => b.AddCreate(new TestAccount { Name = "Test Account" }).ContinueOnError(true));

        Assert.Equal("odata.continue-on-error", request.Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteAsync_WithoutContinueOnError_DoesNotAddPreferHeader()
    {
        var request = await CaptureBatchRequestAsync(b => b.AddCreate(new TestAccount { Name = "Test Account" }));

        Assert.Null(request.Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteAsync_UsesMultipartMixedContentType()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req => req.Content is MultipartContent multipart &&
                   multipart.Headers.ContentType!.MediaType == "multipart/mixed",
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_IncludesBatchBoundary()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req =>
            {
                if (req.Content is MultipartContent multipart)
                {
                    var boundary = multipart.Headers.ContentType!.Parameters
                        .FirstOrDefault(p => p.Name == "boundary")?.Value;
                    return boundary != null && boundary.StartsWith("\"batch_") && boundary.EndsWith("\"");
                }
                return false;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_IncludesChangesetBoundary()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req =>
            {
                if (req.Content is MultipartContent batchContent)
                {
                    // The changeset should be the first (and only) part of the batch
                    var changesetPart = batchContent.FirstOrDefault();
                    if (changesetPart is MultipartContent changesetContent)
                    {
                        var boundary = changesetContent.Headers.ContentType!.Parameters
                            .FirstOrDefault(p => p.Name == "boundary")?.Value;
                        return boundary != null && boundary.StartsWith("\"changeset_") && boundary.EndsWith("\"");
                    }
                }
                return false;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_WithAuthenticationToken_IncludesAuthorizationHeader()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req => req.Headers.Authorization != null &&
                   req.Headers.Authorization.Scheme == "Bearer" &&
                   req.Headers.Authorization.Parameter == "test-token",
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_SendsRequestToBatchEndpoint()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req => req.RequestUri!.ToString() == "https://test.crm.dynamics.com/api/data/v9.2/$batch",
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyBatch_SendsNoRequest()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var response = await client.Batch().ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Empty(handler.Requests);
        Assert.Empty(response.Results);
        Assert.True(response.AllSucceeded);
    }

    [Fact]
    public async Task AddCreate_WithNullProperties_OmitsThem()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddCreate(new TestAccount { Name = "Test Account", AccountNumber = null }));

        Assert.Contains("\"name\":\"Test Account\"", body);
        Assert.DoesNotContain("accountnumber", body);
    }

    [Fact]
    public async Task AddUpdate_WithPartialEntity_SendsOnlyItsProperties()
    {
        var accountId = Guid.NewGuid();

        // Anonymous types cannot have [EntitySet], so the entity set name must be provided explicitly
        var body = await CaptureBatchBodyAsync(b => b.AddUpdate(accountId, new { name = "Updated Name Only" }, "accounts"));

        Assert.Contains($"PATCH {BaseUrl}/accounts({accountId}) HTTP/1.1\r\n", body);
        Assert.Contains("\r\n\r\n{\"name\":\"Updated Name Only\"}", body);
    }

    [Fact]
    public async Task AddDeepInsert_WithNoChildren_CreatesSimpleInsert()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddDeepInsert(new TestAccount { Name = "Parent Account" }, "contact_customer_accounts"));

        Assert.Contains($"POST {BaseUrl}/testaccounts HTTP/1.1\r\n", body);
        Assert.DoesNotContain("contact_customer_accounts", body);
    }

    [Fact]
    public async Task AddDeepInsert_WithChildArray_CombinesIntoSingleRequest()
    {
        var children = new[]
        {
            new { name = "Child 1" },
            new { name = "Child 2" },
            new { name = "Child 3" }
        };

        var body = await CaptureBatchBodyAsync(b => b.AddDeepInsert(new TestAccount { Name = "Parent Account" }, "contact_customer_accounts", children));

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, " HTTP/1.1\r\n"));
        Assert.Contains("\"contact_customer_accounts\":[{\"name\":\"Child 1\"},{\"name\":\"Child 2\"},{\"name\":\"Child 3\"}]", body);
    }

    [Fact]
    public async Task ExecuteAsync_WithHttpRequestException_PropagatesError()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"error\":{\"code\":\"0x80040217\",\"message\":\"Test error\"}}", Encoding.UTF8, "application/json")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        await Assert.ThrowsAsync<DataverseException>(() => batch.ExecuteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsBatchResultWithParsedOperations()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var expectedContent = "--batch_response\r\nContent-Type: application/http\r\n\r\nHTTP/1.1 201 Created\r\nContent-Type: application/json\r\n\r\n{\"accountid\":\"00000000-0000-0000-0000-000000000001\"}\r\n--batch_response--";
        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(expectedContent, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        var account = new TestAccount { Name = "Test Account" };
        batch.AddCreate(account);

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Single(result.Results);
        Assert.True(result.AllSucceeded);
        Assert.Equal(HttpStatusCode.Created, result.Results[0].StatusCode);
    }

    [Fact]
    public void Client_Batch_CreatesNewBatchBuilder()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var batch1 = client.Batch();
        var batch2 = client.Batch();

        Assert.NotNull(batch1);
        Assert.NotNull(batch2);
        Assert.NotSame(batch1, batch2);
    }

    // ───────────────────────── Multi-changeset, GET-in-batch, and delete ─────────────────────────

    [Fact]
    public async Task AddDelete_Generic_EmitsDeleteToRecord()
    {
        var id = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddDelete<TestAccount>(id));

        Assert.Contains($"DELETE {BaseUrl}/testaccounts({id}) HTTP/1.1\r\n", body);
        Assert.DoesNotContain("Content-Type: application/json", body);
    }

    [Fact]
    public async Task AddDelete_WithExplicitEntitySet_UsesProvidedName()
    {
        var id = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddDelete("accounts", id));

        Assert.Contains($"DELETE {BaseUrl}/accounts({id}) HTTP/1.1\r\n", body);
    }

    [Fact]
    public void AddGet_WithNullOrWhitespace_Throws()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var batch = client.Batch();

        Assert.ThrowsAny<ArgumentException>(() => batch.AddGet(" "));
    }

    [Fact]
    public async Task ExecuteAsync_WithMultipleChangesets_EmitsSeparateChangesetParts()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req =>
            {
                if (req.Content is not MultipartContent batchContent)
                    return false;

                // Two writes split across two changesets => two nested multipart parts.
                var changesetParts = batchContent.OfType<MultipartContent>().ToList();
                return changesetParts.Count == 2 &&
                       changesetParts.All(c =>
                           (c.Headers.ContentType!.Parameters.FirstOrDefault(p => p.Name == "boundary")?.Value ?? "")
                               .StartsWith("\"changeset_"));
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "Account 1" })
             .NewChangeset()
             .AddCreate(new TestAccount { Name = "Account 2" });

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_WithStandaloneGet_EmitsTopLevelHttpPart()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req =>
            {
                if (req.Content is not MultipartContent batchContent)
                    return false;

                // A standalone GET is emitted as a direct application/http part at the batch top level
                // (not wrapped in a nested multipart changeset).
                var hasTopLevelHttpPart = batchContent.Any(p =>
                    p is not MultipartContent &&
                    p.Headers.ContentType?.MediaType == "application/http");
                var hasNoChangeset = !batchContent.OfType<MultipartContent>().Any();
                return hasTopLevelHttpPart && hasNoChangeset;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddRetrieve<TestAccount>(Guid.NewGuid(), "name");

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_MixedWritesAndGet_EmitsChangesetAndTopLevelGet()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req =>
            {
                if (req.Content is not MultipartContent batchContent)
                    return false;

                var changesetCount = batchContent.OfType<MultipartContent>().Count();
                var topLevelGetCount = batchContent.Count(p =>
                    p is not MultipartContent &&
                    p.Headers.ContentType?.MediaType == "application/http");

                // One changeset (the two writes) + one standalone GET at the top level.
                return changesetCount == 1 && topLevelGetCount == 1;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "Account 1" })
             .AddUpdate(Guid.NewGuid(), new TestAccount { Name = "Account 2" })
             .AddRetrieve<TestAccount>(Guid.NewGuid());

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_GetPart_DoesNotDeclareJsonContentType()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        string capturedBody = string.Empty;
        handler.AddResponse(
            req =>
            {
                capturedBody = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
                return true;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddGet("accounts?$select=name&$top=2");

        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Contains("GET", capturedBody);
        Assert.Contains("accounts?$select=name&$top=2", capturedBody);
        // The GET part must not declare a request body content type.
        Assert.DoesNotContain("Content-Type: application/json", capturedBody);
    }

    [Fact]
    public async Task ExecuteAsync_NewChangesetWithNoWrites_DoesNotEmitEmptyChangeset()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req =>
            {
                if (req.Content is not MultipartContent batchContent)
                    return false;

                // Only one changeset should be emitted even though NewChangeset() was called twice.
                return batchContent.OfType<MultipartContent>().Count() == 1;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.NewChangeset()
             .AddCreate(new TestAccount { Name = "Account 1" })
             .NewChangeset(); // trailing empty changeset must be ignored

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
    }

    [Fact]
    public async Task ExecuteAsync_OnlyEmptyChangesets_ReturnsEmptySuccessResult()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var batch = client.Batch();
        batch.NewChangeset().NewChangeset();

        var response = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(response);
        Assert.True(response.AllSucceeded);
        Assert.Empty(response.Results);
    }

    [Fact]
    public async Task ExecuteAsync_MixedResponse_CorrelatesAllOperations()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        // Outer batch response containing a changeset (one create -> 201) and a top-level GET (-> 200).
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n" +
            "\r\n" +
            "--changesetresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 1\r\n" +
            "\r\n" +
            "HTTP/1.1 201 Created\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n" +
            "{\"accountid\":\"00000000-0000-0000-0000-000000000001\"}\r\n" +
            "--changesetresponse_1--\r\n" +
            "--batchresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 2\r\n" +
            "\r\n" +
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n" +
            "{\"name\":\"Existing\"}\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "New" })
             .AddRetrieve<TestAccount>(Guid.NewGuid());

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, result.Results.Count);
        Assert.True(result.AllSucceeded);
        Assert.Equal(HttpStatusCode.Created, result.Results[0].StatusCode);
        Assert.Equal(HttpStatusCode.OK, result.Results[1].StatusCode);
    }

    // ───────────────────────── CRLF line endings, created IDs, and error aggregation ─────────────────────────

    [Fact]
    public async Task ExecuteAsync_BatchPart_UsesCrlfLineEndings()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        string? capturedPart = null;
        handler.AddResponse(
            req =>
            {
                if (req.Content is MultipartContent batchContent &&
                    batchContent.FirstOrDefault() is MultipartContent changesetContent &&
                    changesetContent.FirstOrDefault() is { } part)
                {
                    capturedPart = part.ReadAsStringAsync().GetAwaiter().GetResult();
                }
                return true;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response--", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "Test Account" });

        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(capturedPart);
        // Every line break in the part must be CRLF, never a bare LF.
        Assert.Contains("\r\n", capturedPart);
        Assert.DoesNotContain(capturedPart!.Replace("\r\n", string.Empty), "\n");
    }

    [Fact]
    public async Task ExecuteAsync_CreateOperation_ParsesEntityIdFromODataHeader()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var newId = Guid.NewGuid();
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n" +
            "\r\n" +
            "--changesetresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 1\r\n" +
            "\r\n" +
            "HTTP/1.1 204 No Content\r\n" +
            $"OData-EntityId: https://test.crm.dynamics.com/api/data/v9.2/accounts({newId})\r\n" +
            "\r\n" +
            "--changesetresponse_1--\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "New" });

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Single(result.Results);
        Assert.Equal(newId, result.Results[0].EntityId);
        Assert.Contains(newId.ToString(), result.Results[0].Location);
    }

    [Fact]
    public async Task ExecuteAsync_CreateOperation_ParsesEntityIdFromLocationHeader()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var newId = Guid.NewGuid();
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n" +
            "\r\n" +
            "--changesetresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 1\r\n" +
            "\r\n" +
            "HTTP/1.1 201 Created\r\n" +
            $"Location: https://test.crm.dynamics.com/api/data/v9.2/accounts({newId})\r\n" +
            "\r\n" +
            "--changesetresponse_1--\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "New" });

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Single(result.Results);
        Assert.Equal(newId, result.Results[0].EntityId);
    }

    [Fact]
    public async Task ExecuteAsync_RetrieveOperation_HasNoEntityId()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 1\r\n" +
            "\r\n" +
            "HTTP/1.1 200 OK\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n" +
            "{\"name\":\"Existing\"}\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddGet("accounts?$top=1");

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Single(result.Results);
        Assert.Null(result.Results[0].EntityId);
    }

    // #390: Failures lists every operation that did not succeed, whatever its outcome, in batch order. Only the rejected
    // one carries an Error; the operations rolled back or not executed because of it have none.
    [Fact]
    public void Failures_ListsEveryOperationThatDidNotSucceed_AndOnlyTheRejectedOneHasAnError()
    {
        var rejected = new BatchOperationResult(2, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x1\",\"message\":\"bad\"}}");
        var rolledBack = new BatchOperationResult(3, HttpStatusCode.FailedDependency, "", outcome: BatchOperationOutcome.RolledBack);
        var notExecuted = new BatchOperationResult(4, HttpStatusCode.FailedDependency, "", outcome: BatchOperationOutcome.NotExecuted);
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.OK, "{}"),
            rejected,
            rolledBack,
            notExecuted,
            new BatchOperationResult(5, HttpStatusCode.NotModified, "")
        ]);

        Assert.False(result.AllSucceeded);
        Assert.Equal([2, 3, 4], result.Failures.Select(r => r.ContentId));
        Assert.Same(rejected, result.Failures.First());
        Assert.NotNull(rejected.Error);
        Assert.Null(rolledBack.Error);
        Assert.Null(notExecuted.Error);
    }

    [Fact]
    public void Failures_IsEmpty_WhenEveryOperationSucceeded()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.OK, "{}"),
            new BatchOperationResult(2, HttpStatusCode.Created, "{}")
        ]);

        Assert.True(result.AllSucceeded);
        Assert.Empty(result.Failures);
    }

    [Fact]
    public void ThrowIfAnyFailed_WithNoFailures_DoesNotThrow()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.OK, "{}"),
            new BatchOperationResult(2, HttpStatusCode.Created, "{}")
        ]);

        result.ThrowIfAnyFailed();
    }

    [Fact]
    public void ThrowIfAnyFailed_WithSingleFailure_ThrowsBatchOperationExceptionWithThatError()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.OK, "{}"),
            new BatchOperationResult(2, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x1\",\"message\":\"bad\"}}")
        ]);

        // The same exception type whatever the number of failures (#158).
        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);

        var error = Assert.IsType<DataverseException>(Assert.Single(ex.InnerExceptions));
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("0x1", error.ErrorCode);
        Assert.Equal(2, Assert.Single(ex.FailedOperations).ContentId);
        Assert.Equal("1 of 2 batch operation(s) did not succeed. Content-ID 2 failed with 400 BadRequest: bad (ErrorCode: 0x1).", ex.Message);
    }

    [Fact]
    public void ThrowIfAnyFailed_WithMultipleFailures_ThrowsAggregatedException()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x1\",\"message\":\"bad one\"}}"),
            new BatchOperationResult(2, HttpStatusCode.OK, "{}"),
            new BatchOperationResult(3, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x2\",\"message\":\"missing\"}}")
        ]);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);

        Assert.Equal(2, ex.FailedOperations.Count);
        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.All(ex.InnerExceptions, e => Assert.IsType<DataverseException>(e));
        Assert.Contains("Content-ID 1", ex.Message);
        Assert.Contains("Content-ID 3", ex.Message);
        Assert.Equal(1, ex.FailedOperations[0].ContentId);
        Assert.Equal(3, ex.FailedOperations[1].ContentId);
    }

    [Fact]
    public void ThrowIfAnyFailed_ListsTheRejectedOperationFirst_AheadOfItsConsequences()
    {
        // A changeset of two whose second operation Dataverse rejected, then an operation the batch never reached.
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.FailedDependency, "", outcome: BatchOperationOutcome.RolledBack),
            new BatchOperationResult(2, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x1\",\"message\":\"the real cause\"}}"),
            new BatchOperationResult(3, HttpStatusCode.FailedDependency, "No response", outcome: BatchOperationOutcome.NotExecuted)
        ]);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);

        // Only the operation Dataverse rejected is an error; the others are its consequences.
        var error = Assert.IsType<DataverseException>(Assert.Single(ex.InnerExceptions));
        Assert.Equal("0x1", error.ErrorCode);
        Assert.Equal([2, 1, 3], ex.FailedOperations.Select(f => f.ContentId));
        Assert.Equal(
            "3 of 3 batch operation(s) did not succeed. Content-ID 2 failed with 400 BadRequest: the real cause (ErrorCode: 0x1). " +
            "1 operation(s) in the same changeset were rolled back. 1 operation(s) have no response: the batch stopped at the failure.",
            ex.Message);
    }

    [Fact]
    public void ThrowIfAnyFailed_WhenNoOperationHasAResponse_HasNoInnerExceptions()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.FailedDependency, "No response", outcome: BatchOperationOutcome.NotExecuted)
        ]);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);

        Assert.Empty(ex.InnerExceptions);
        Assert.Equal("1 of 1 batch operation(s) did not succeed. 1 operation(s) have no response: the batch response could not be read.", ex.Message);
    }

    [Fact]
    public void ThrowIfAnyFailed_ChangesetFailedResultsBuiltByHand_AreOneErrorEach()
    {
        // A result built with the public constructor has an Error of its own, so equal ChangesetFailed results next to
        // each other are not one changeset's error (#374). The parsed case is in BatchResponseParsingTests.
        const string first = "{\"error\":{\"code\":\"0x1\",\"message\":\"first\"}}";
        const string second = "{\"error\":{\"code\":\"0x2\",\"message\":\"second\"}}";
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.BadRequest, first, outcome: BatchOperationOutcome.ChangesetFailed),
            new BatchOperationResult(2, HttpStatusCode.BadRequest, first, outcome: BatchOperationOutcome.ChangesetFailed),
            new BatchOperationResult(3, HttpStatusCode.BadRequest, second, outcome: BatchOperationOutcome.ChangesetFailed),
            new BatchOperationResult(4, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x3\",\"message\":\"missing\"}}")
        ]);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);

        Assert.Equal(["0x1", "0x1", "0x2", "0x3"], ex.InnerExceptions.Cast<DataverseException>().Select(e => e.ErrorCode));
        Assert.Equal([1, 2, 3, 4], ex.FailedOperations.Select(f => f.ContentId));
        for (var i = 0; i < 4; i++)
            Assert.Same(result.Results[i].Error, ex.InnerExceptions[i]);
        Assert.Equal(
            "4 of 4 batch operation(s) did not succeed. " +
            "The changeset of Content-ID 1 failed with 400 BadRequest, and the response does not say which operation caused it: first (ErrorCode: 0x1). " +
            "The changeset of Content-ID 2 failed with 400 BadRequest, and the response does not say which operation caused it: first (ErrorCode: 0x1). " +
            "The changeset of Content-ID 3 failed with 400 BadRequest, and the response does not say which operation caused it: second (ErrorCode: 0x2). " +
            "Content-ID 4 failed with 404 NotFound: missing (ErrorCode: 0x3).",
            ex.Message);
    }

    // ───────────────────────── BatchOperationResult.Error (#374) ─────────────────────────

    [Fact]
    public void Error_OfAFailedOperation_IsItsDataverseException()
    {
        const string body = "{\"error\":{\"code\":\"0x80040217\",\"message\":\"missing\"}}";
        var failed = new BatchOperationResult(1, HttpStatusCode.NotFound, body);

        var error = Assert.IsType<DataverseException>(failed.Error);

        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal("0x80040217", error.ErrorCode);
        Assert.Equal("missing (ErrorCode: 0x80040217)", error.Message);
        Assert.Equal(body, error.RawResponse);
        Assert.Null(error.ActivityId);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, null)]
    [InlineData(HttpStatusCode.NoContent, null)]
    [InlineData(HttpStatusCode.NotModified, null)]
    [InlineData(HttpStatusCode.FailedDependency, BatchOperationOutcome.RolledBack)]
    [InlineData(HttpStatusCode.FailedDependency, BatchOperationOutcome.NotExecuted)]
    public void Error_IsNull_WhenTheOperationHasNoErrorOfItsOwn(HttpStatusCode status, BatchOperationOutcome? outcome)
    {
        var result = new BatchOperationResult(1, status, "", outcome: outcome);

        Assert.Null(result.Error);
    }

    [Fact]
    public void Error_OfAChangesetFailedResult_IsTheChangesetsError()
    {
        var result = new BatchOperationResult(
            1, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x1\",\"message\":\"first\"}}", outcome: BatchOperationOutcome.ChangesetFailed);

        var error = Assert.IsType<DataverseException>(result.Error);

        Assert.Equal("0x1", error.ErrorCode);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Null(error.ActivityId);
    }

    [Fact]
    public void Error_IsTheSameInstanceOnEveryRead_AndTheOneThrowIfAnyFailedLists()
    {
        var result = new BatchResult(
        [
            new BatchOperationResult(1, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x1\",\"message\":\"bad one\"}}"),
            new BatchOperationResult(2, HttpStatusCode.OK, "{}"),
            new BatchOperationResult(3, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x2\",\"message\":\"missing\"}}")
        ]);

        Assert.Same(result.Results[0].Error, result.Results[0].Error);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);

        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.Same(result.Results[0].Error, ex.InnerExceptions[0]);
        Assert.Same(result.Results[2].Error, ex.InnerExceptions[1]);
    }

    [Fact]
    public void GetEntity_AndGetEntities_OfAFailedOperation_ThrowItsError()
    {
        var failed = new BatchOperationResult(1, HttpStatusCode.NotFound, "{\"error\":{\"code\":\"0x80040217\",\"message\":\"missing\"}}");

        Assert.Same(failed.Error, Assert.Throws<DataverseException>(() => failed.GetEntity<TestAccount>()));
        Assert.Same(failed.Error, Assert.Throws<DataverseException>(() => failed.GetEntities<TestAccount>()));
    }

    // ───────────────────────── ExecuteOrThrowAsync (#385) ─────────────────────────

    private static HttpResponseMessage CreatedChangesetResponse() => new(HttpStatusCode.OK)
    {
        Content = new StringContent(
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n\r\n" +
            "--changesetresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 1\r\n\r\n" +
            "HTTP/1.1 201 Created\r\n\r\n\r\n" +
            "--changesetresponse_1--\r\n" +
            "--batchresponse_1--",
            Encoding.UTF8, "multipart/mixed")
    };

    [Fact]
    public async Task ExecuteOrThrowAsync_WithContinueOnError_IsRefusedBeforeSending()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var batch = client.Batch().AddCreate(new TestAccount { Name = "A" }).ContinueOnError();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => batch.ExecuteOrThrowAsync(TestContext.Current.CancellationToken));

        Assert.Contains("ContinueOnError()", ex.Message);
        Assert.Contains("ExecuteAsync()", ex.Message);
        Assert.Empty(handler.Requests);

        // Nothing was sent, so the builder was not consumed.
        handler.AddResponse(_ => true, CreatedChangesetResponse());
        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.True(result.AllSucceeded);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_WithContinueOnErrorTurnedOff_SendsTheBatch()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, CreatedChangesetResponse());

        var result = await client.Batch()
            .AddCreate(new TestAccount { Name = "A" })
            .ContinueOnError()
            .ContinueOnError(false)
            .ExecuteOrThrowAsync(TestContext.Current.CancellationToken);

        Assert.True(result.AllSucceeded);
        Assert.Null(Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_AConditionalGetBesideOtherOperations_IsRefusedBeforeSending()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var get = new DataverseRequest(HttpMethod.Get, $"testaccounts({Guid.NewGuid()})");
        get.Headers["If-None-Match"] = "W/\"1\"";
        var batch = client.Batch().AddCreate(new TestAccount { Name = "A" }).Add(get);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => batch.ExecuteOrThrowAsync(TestContext.Current.CancellationToken));

        // Points at the call that reads each result, not at ContinueOnError(), which ExecuteOrThrowAsync refuses.
        Assert.Contains("ContinueOnError().ExecuteAsync()", ex.Message);
        Assert.Empty(handler.Requests);

        // The builder was not consumed: the call the message names sends it.
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "--batchresponse_1\r\n" +
                "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n\r\n" +
                "--changesetresponse_1\r\n" +
                "Content-Type: application/http\r\n" +
                "Content-ID: 1\r\n\r\n" +
                "HTTP/1.1 201 Created\r\n\r\n\r\n" +
                "--changesetresponse_1--\r\n" +
                "--batchresponse_1\r\n" +
                "Content-Type: application/http\r\n\r\n" +
                "HTTP/1.1 304 Not Modified\r\n\r\n\r\n" +
                "--batchresponse_1--",
                Encoding.UTF8, "multipart/mixed")
        });
        var result = await batch.ContinueOnError().ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Single(handler.Requests);
        Assert.Equal([HttpStatusCode.Created, HttpStatusCode.NotModified], result.Results.Select(r => r.StatusCode));
        Assert.True(result.AllSucceeded);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_AfterExecute_IsRefused()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, CreatedChangesetResponse());
        handler.AddResponse(_ => true, CreatedChangesetResponse());

        var executed = client.Batch().AddCreate(new TestAccount { Name = "A" });
        await executed.ExecuteAsync(TestContext.Current.CancellationToken);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => executed.ExecuteOrThrowAsync(TestContext.Current.CancellationToken));
        Assert.Contains("already been executed", ex.Message);

        // The guard comes first, also when ContinueOnError would be refused.
        executed.ContinueOnError();
        ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => executed.ExecuteOrThrowAsync(TestContext.Current.CancellationToken));
        Assert.Contains("already been executed", ex.Message);

        var thrown = client.Batch().AddCreate(new TestAccount { Name = "B" });
        await thrown.ExecuteOrThrowAsync(TestContext.Current.CancellationToken);
        ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => thrown.ExecuteAsync(TestContext.Current.CancellationToken));
        Assert.Contains("already been executed", ex.Message);

        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_WithEmptyBatch_ReturnsAnEmptyResultWithoutSending()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var result = await client.Batch().ExecuteOrThrowAsync(TestContext.Current.CancellationToken);

        Assert.Empty(result.Results);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_TheBatchRequestItselfFails_ThrowsTheTransportsDataverseException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.BadRequest)
        {
            Content = new StringContent(
                "{\"error\":{\"code\":\"0x80060888\",\"message\":\"The current batch message contains too many parts\"}}",
                Encoding.UTF8, "application/json")
        });

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Batch()
            .AddCreate(new TestAccount { Name = "A" })
            .ExecuteOrThrowAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80060888", ex.ErrorCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, BatchOperationOutcome.Succeeded)]
    [InlineData(HttpStatusCode.NoContent, BatchOperationOutcome.Succeeded)]
    [InlineData(HttpStatusCode.NotFound, BatchOperationOutcome.Failed)]
    [InlineData(HttpStatusCode.FailedDependency, BatchOperationOutcome.Failed)] // a 424 Dataverse itself returned
    public void AResultBuiltWithoutAnOutcome_TakesItFromTheStatus(HttpStatusCode status, BatchOperationOutcome expected)
    {
        var result = new BatchOperationResult(1, status, "");

        Assert.Equal(expected, result.Outcome);
        Assert.Equal(expected == BatchOperationOutcome.Succeeded, result.IsSuccess);
    }

    // ───────────────────────── Transactional changeset failure correlation (#3) ─────────────────────────

    [Fact]
    public async Task ExecuteAsync_ChangesetFailure_MarksSiblingsAsRolledBack()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        // A transactional changeset with three writes fails on the second operation. Dataverse
        // returns a single error part tagged with the failing Content-ID; the other operations are
        // rolled back and not echoed individually.
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 2\r\n" +
            "\r\n" +
            "HTTP/1.1 400 Bad Request\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n" +
            "{\"error\":{\"code\":\"0x80040265\",\"message\":\"validation failed\"}}\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "First" })
             .AddCreate(new TestAccount { Name = "Second" })
             .AddCreate(new TestAccount { Name = "Third" });

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        // One result per queued operation, in order.
        Assert.Equal(3, result.Results.Count);

        // The failing operation carries the actual error.
        Assert.Equal(2, result.Results[1].ContentId);
        Assert.Equal(HttpStatusCode.BadRequest, result.Results[1].StatusCode);
        Assert.Equal(BatchOperationOutcome.Failed, result.Results[1].Outcome);

        // The siblings are reported as rolled back (HTTP 424 Failed Dependency).
        Assert.Equal(HttpStatusCode.FailedDependency, result.Results[0].StatusCode);
        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        Assert.Equal(HttpStatusCode.FailedDependency, result.Results[2].StatusCode);
        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[2].Outcome);

        Assert.False(result.AllSucceeded);
    }

    [Fact]
    public async Task ThrowIfAnyFailed_ReportsTheFailedPartsReqIdAsActivityId()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        // As Dataverse sends it (probed 2026-11-18): each part carries its own REQ_ID header.
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 2\r\n" +
            "\r\n" +
            "HTTP/1.1 400 Bad Request\r\n" +
            "REQ_ID: 7d1a2f8e-0000-4000-8000-000000000002\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n" +
            "{\"error\":{\"code\":\"0x80040265\",\"message\":\"validation failed\"}}\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(req => true, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
        });

        var result = await client.Batch()
            .AddCreate(new TestAccount { Name = "First" })
            .AddCreate(new TestAccount { Name = "Second" })
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);
        // The rolled-back sibling is not an error of its own.
        var failed = Assert.IsType<DataverseException>(Assert.Single(ex.InnerExceptions));
        Assert.Equal("7d1a2f8e-0000-4000-8000-000000000002", failed.ActivityId);
        Assert.Equal("0x80040265", failed.ErrorCode);
    }

    [Fact]
    public async Task ExecuteAsync_ErrorStatusWithMultipartBody_ReturnsFailedResults()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        // Without continue-on-error, Dataverse returns the batch itself with an error status, but the
        // body is still a multipart response carrying the failed operation inside its changeset.
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n" +
            "\r\n" +
            "--changesetresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-Transfer-Encoding: binary\r\n" +
            "Content-ID: 1\r\n" +
            "\r\n" +
            "HTTP/1.1 500 Internal Server Error\r\n" +
            "Content-Type: application/json; odata.metadata=minimal\r\n" +
            "OData-Version: 4.0\r\n" +
            "\r\n" +
            "{\"error\":{\"code\":\"0x80040216\",\"message\":\"An unexpected error occurred.\"}}\r\n" +
            "--changesetresponse_1--\r\n" +
            "--batchresponse_1--\r\n";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var result = await client.Batch()
            .AddUpdate(Guid.NewGuid(), new TestAccount { Name = "Missing" })
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var operation = Assert.Single(result.Results);
        Assert.False(operation.IsSuccess);
        Assert.Equal(HttpStatusCode.InternalServerError, operation.StatusCode);
        Assert.Contains("0x80040216", operation.Body);
    }

    [Fact]
    public async Task ExecuteAsync_ChangesetFailure_DoesNotAffectSeparateChangeset()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        // First changeset (Content-IDs 1,2) fails on op 1; second changeset (Content-ID 3) succeeds.
        var responseBody =
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_1\r\n" +
            "\r\n" +
            "--changesetresponse_1\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 1\r\n" +
            "\r\n" +
            "HTTP/1.1 400 Bad Request\r\n" +
            "Content-Type: application/json\r\n" +
            "\r\n" +
            "{\"error\":{\"code\":\"0x1\",\"message\":\"bad\"}}\r\n" +
            "--changesetresponse_1--\r\n" +
            "--batchresponse_1\r\n" +
            "Content-Type: multipart/mixed; boundary=changesetresponse_2\r\n" +
            "\r\n" +
            "--changesetresponse_2\r\n" +
            "Content-Type: application/http\r\n" +
            "Content-ID: 3\r\n" +
            "\r\n" +
            "HTTP/1.1 204 No Content\r\n" +
            "\r\n" +
            "--changesetresponse_2--\r\n" +
            "--batchresponse_1--";

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseBody, Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "A1" })
             .AddCreate(new TestAccount { Name = "A2" })
             .NewChangeset()
             .AddCreate(new TestAccount { Name = "B1" });

        var result = await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, result.Results.Count);

        // First changeset: op 1 failed, op 2 rolled back.
        Assert.Equal(HttpStatusCode.BadRequest, result.Results[0].StatusCode);
        Assert.Equal(BatchOperationOutcome.Failed, result.Results[0].Outcome);
        Assert.Equal(HttpStatusCode.FailedDependency, result.Results[1].StatusCode);
        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[1].Outcome);

        // Second, independent changeset succeeded.
        Assert.Equal(3, result.Results[2].ContentId);
        Assert.Equal(HttpStatusCode.NoContent, result.Results[2].StatusCode);
        Assert.Equal(BatchOperationOutcome.Succeeded, result.Results[2].Outcome);
    }

    // ───────────────────────── Intra-changeset content-id references (#7) ─────────────────────────

    [Fact]
    public void AddCreate_WithReferenceOut_ReturnsSequentialContentIds()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "Parent" }, out var parentRef)
             .AddCreate(new TestAccount { Name = "Child" }, out var childRef);

        Assert.Equal(1, parentRef.ContentId);
        Assert.Equal("$1", parentRef.Token);
        Assert.Equal(2, childRef.ContentId);
        Assert.Equal("$2", childRef.Token);
    }

    [Fact]
    public async Task ExecuteAsync_WithLookupBinding_EmitsODataBindToContentId()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        string? childPart = null;
        handler.AddResponse(
            req =>
            {
                if (req.Content is MultipartContent batchContent &&
                    batchContent.FirstOrDefault() is MultipartContent changesetContent)
                {
                    var parts = changesetContent.ToList();
                    if (parts.Count > 1)
                    {
                        childPart = parts[1].ReadAsStringAsync().GetAwaiter().GetResult();
                    }
                }
                return true;
            },
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batch_response--", Encoding.UTF8, "multipart/mixed")
            }
        );

        var batch = client.Batch();
        batch.AddCreate(new TestAccount { Name = "Parent" }, out var parentRef)
             .AddCreate(
                 new TestAccount { Name = "Child" },
                 new Dictionary<string, BatchReference> { ["parentaccountid"] = parentRef });

        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(childPart);
        // The child create must bind its lookup to the parent's Content-ID reference.
        Assert.Contains("\"parentaccountid@odata.bind\":\"$1\"", childPart);
    }

    private static async Task<string> CaptureBatchBodyAsync(Action<BatchBuilder> configure)
        => (await CaptureBatchRequestAsync(configure)).Body!;

    private static async Task<CapturedRequest> CaptureBatchRequestAsync(Action<BatchBuilder> configure, Guid? batchId = null)
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));

        handler.AddResponse(
            _ => true,
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed") });

        var batch = client.Batch(batchId);
        configure(batch);
        await batch.ExecuteAsync();
        return Assert.Single(handler.Requests);
    }

    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    [Fact]
    public async Task AddUpdate_SendsIfMatchStar_SoTheUpdateNeverCreates()
    {
        // A PATCH without If-Match is an upsert in Dataverse.
        var body = await CaptureBatchBodyAsync(b => b.AddUpdate(Guid.NewGuid(), new TestAccount { Name = "x" }));

        Assert.Contains("PATCH ", body);
        Assert.Contains("If-Match: *\r\n", body);
    }

    [Fact]
    public async Task AddUpsert_SendsPatchWithoutIfMatch()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddUpsert(Guid.NewGuid(), new TestAccount { Name = "x" }));

        Assert.Contains("PATCH ", body);
        Assert.DoesNotContain("If-Match", body);
    }

    [EntitySet("testaccounts")]
    private class ReadOnlyRulesAccount
    {
        [DataverseReadOnly] // Create only
        [DataverseColumn("accountid")]
        public Guid AccountId { get; set; }

        [DataverseColumn("name")]
        public string? Name { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [DataverseColumn("accountnumber")]
        public string? AccountNumber { get; set; }
    }

    [Theory]
    [InlineData("update")]
    [InlineData("upsert")]
    public async Task AddUpdateAndUpsert_ExcludePropertiesReadOnlyForEitherOperation(string operation)
    {
        // A create-only marker (e.g. on the primary key) must not send its default value over an existing record.
        var entity = new ReadOnlyRulesAccount { Name = "x", AccountNumber = "A-1" };

        var body = await CaptureBatchBodyAsync(b => _ = operation == "update"
            ? b.AddUpdate(Guid.NewGuid(), entity)
            : b.AddUpsert(Guid.NewGuid(), entity));

        Assert.Contains("{\"name\":\"x\"}", body);
        Assert.DoesNotContain("accountid", body);
        Assert.DoesNotContain("accountnumber", body);
    }

    [Fact]
    public async Task AddCreate_ExcludesOnlyCreateReadOnlyProperties()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddCreate(new ReadOnlyRulesAccount { Name = "x", AccountNumber = "A-1" }));

        Assert.Contains("{\"name\":\"x\",\"accountnumber\":\"A-1\"}", body);
    }

    private class ColumnChild
    {
        [DataverseReadOnly]
        [DataverseColumn("contactid")]
        public Guid ContactId { get; set; }

        [DataverseColumn("firstname")]
        public string? FirstName { get; set; }
    }

    [Fact]
    public async Task AddDeepInsert_SerializesChildrenWithLibraryNamingAndReadOnlyRules()
    {
        var body = await CaptureBatchBodyAsync(b =>
            b.AddDeepInsert(new TestAccount { Name = "Parent" }, "contact_customer_accounts", new ColumnChild { FirstName = "Child" }));

        Assert.Contains("\"contact_customer_accounts\":[{\"firstname\":\"Child\"}]", body);
    }

    [Fact]
    public async Task AddDeepInsert_WithChildList_SendsChildrenAsFlatArray()
    {
        // A List<T> is not an object[], so params wraps it as a single child unless it is flattened.
        var children = new List<ColumnChild> { new() { FirstName = "A" }, new() { FirstName = "B" } };

        var body = await CaptureBatchBodyAsync(b =>
            b.AddDeepInsert(new TestAccount { Name = "Parent" }, "contact_customer_accounts", children));

        Assert.Contains("\"contact_customer_accounts\":[{\"firstname\":\"A\"},{\"firstname\":\"B\"}]", body);
    }

    [Fact]
    public async Task AddRetrieve_ColumnsGivenPositionally_AreSelectedFromTheTypesEntitySet()
    {
        // The first column was read as the entity set: GET name(<id>)?$select=revenue (#160).
        var id = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddRetrieve<TestAccount>(id, "name", "revenue"));

        Assert.Contains($"GET {BaseUrl}/testaccounts({id})?$select=name%2Crevenue HTTP/1.1\r\n", body);
    }

    [Fact]
    public async Task AddRetrieve_WithoutColumns_HasNoSelect()
    {
        var id = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddRetrieve<TestAccount>(id));

        Assert.Contains($"GET {BaseUrl}/testaccounts({id}) HTTP/1.1\r\n", body);
    }

    [Fact]
    public async Task AddRetrieve_WithAnEntitySet_ReadsFromIt()
    {
        var id = Guid.NewGuid();

        var body = await CaptureBatchBodyAsync(b => b.AddRetrieve<TestAccount>("custom_accounts", id, "name"));

        Assert.Contains($"GET {BaseUrl}/custom_accounts({id})?$select=name HTTP/1.1\r\n", body);
    }

    [Fact]
    public void AddRetrieve_ABlankEntitySetOrColumn_IsRejected()
    {
        var batch = CreateTestClient(new TestHttpMessageHandler()).Batch();

        Assert.ThrowsAny<ArgumentException>(() => batch.AddRetrieve<TestAccount>(" ", Guid.NewGuid()));
        Assert.ThrowsAny<ArgumentException>(() => batch.AddRetrieve<TestAccount>(Guid.NewGuid(), "name", " "));
        Assert.ThrowsAny<ArgumentException>(() => batch.AddRetrieve<TestAccount>(Guid.NewGuid(), "name", null!));
        Assert.Throws<ArgumentNullException>(() => batch.AddRetrieve<TestAccount>(Guid.NewGuid(), null!));
    }

    [Fact]
    public async Task AddGet_WritesTheUrlAsGiven_NeitherEncodingNorDoubleEncodingIt()
    {
        // Dataverse reads raw spaces and non-ASCII text in a batch request line (checked live, #161), so the URL
        // is passed through: encoding it would double-encode one the caller had already encoded.
        var body = await CaptureBatchBodyAsync(b => b
            .AddGet("accounts?$filter=name eq 'Café'")
            .AddGet("accounts?$filter=name%20eq%20'Caf%C3%A9'"));

        Assert.Contains($"GET {BaseUrl}/accounts?$filter=name eq 'Café' HTTP/1.1\r\n", body);
        Assert.Contains($"GET {BaseUrl}/accounts?$filter=name%20eq%20'Caf%C3%A9' HTTP/1.1\r\n", body);
    }

    // ────────── Batch body (#166) ──────────

    [Fact]
    public async Task APayloadWithNonAsciiText_DeclaresItsLengthInBytes_AndRoundTrips()
    {
        const string name = "Café 日本 ✓";

        var body = await CaptureBatchBodyAsync(b => b.AddCreate(new TestAccount { Name = name }));

        var part = System.Text.RegularExpressions.Regex.Match(body, @"Content-Length: (\d+)\r\n\r\n(\{.*?\})\r\n--changeset_");
        Assert.True(part.Success, body);
        var json = part.Groups[2].Value;
        Assert.Equal(Encoding.UTF8.GetByteCount(json), int.Parse(part.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(name, System.Text.Json.Nodes.JsonNode.Parse(json)!["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task APayload_IsWrittenAsBefore_WithItsLengthAndItsTextEscaped()
    {
        // The part is written straight to UTF-8 (#329), with the same JSON as before: in a batch, text other than
        // ASCII and HTML-sensitive characters are escaped.
        var body = await CaptureBatchBodyAsync(b => b.AddCreate(new TestAccount { Name = "Café <b>", Revenue = 10.50m }));

        var part = System.Text.RegularExpressions.Regex.Match(body, @"Content-Type: application/json\r\nContent-Length: (\d+)\r\n\r\n(\{.*?\})\r\n--changeset_");
        Assert.True(part.Success, body);
        Assert.Equal("""{"name":"Caf\u00E9 \u003Cb\u003E","revenue":10.50,"numberofemployees":0,"statecode":0}""", part.Groups[2].Value);
        Assert.Equal(part.Groups[2].Value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture), part.Groups[1].Value);
    }

    [Fact]
    public async Task AnOperationWithoutAPayload_DeclaresNoLengthOrContentType()
    {
        var body = await CaptureBatchBodyAsync(b => b.AddDelete("accounts", Guid.NewGuid()).AddGet("WhoAmI"));

        Assert.DoesNotContain("Content-Length:", body);
        Assert.DoesNotContain("Content-Type: application/json", body);
    }

    [Fact]
    public async Task PartsOfDifferentSizes_EachHoldOnlyTheirOwnText()
    {
        // The parts are written one after another in the same buffers (#337): a short part after a long one, and one
        // without a payload after one with, must not carry anything over.
        var longName = new string('x', 5000);

        var body = await CaptureBatchBodyAsync(b => b
            .AddCreate(new TestAccount { Name = longName })
            .AddCreate(new TestAccount { Name = "short" })
            .AddDelete("accounts", Guid.NewGuid())
            .AddCreate(new TestAccount { Name = "last" })
            .AddGet("WhoAmI"));

        var parts = System.Text.RegularExpressions.Regex.Matches(
            body,
            @"\r\n\r\n(?<request>(?:POST|DELETE|GET) [^\r]+ HTTP/1\.1)\r\n(?<rest>.*?)\r\n--(?:changeset|batch)_",
            System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.Equal(5, parts.Count);

        static string? Name(System.Text.RegularExpressions.Match part)
            => System.Text.Json.Nodes.JsonNode.Parse(part.Groups["rest"].Value.Split("\r\n\r\n", 2)[1])!["name"]!.GetValue<string>();

        Assert.Equal(longName, Name(parts[0]));
        Assert.Equal("short", Name(parts[1]));
        Assert.StartsWith("DELETE ", parts[2].Groups["request"].Value);
        Assert.Equal(string.Empty, parts[2].Groups["rest"].Value.Trim());
        Assert.Equal("last", Name(parts[3]));
        Assert.Equal($"GET {BaseUrl}/WhoAmI HTTP/1.1", parts[4].Groups["request"].Value);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Count(body, "xxxxx+"));
    }

    // ────────── Smaller defects (#165) ──────────

    [Fact]
    public void ANullEntity_IsRejected_NotSentAsABlankRecord()
    {
        // null serialized to {}, so AddCreate posted an empty record.
        var batch = CreateTestClient(new TestHttpMessageHandler()).Batch();

        Assert.Throws<ArgumentNullException>(() => batch.AddCreate<TestAccount>(null!));
        Assert.Throws<ArgumentNullException>(() => batch.AddCreate<TestAccount>(null!, out _));
        Assert.Throws<ArgumentNullException>(() => batch.AddUpdate<TestAccount>(Guid.NewGuid(), null!));
        Assert.Throws<ArgumentNullException>(() => batch.AddUpsert<TestAccount>(Guid.NewGuid(), null!));
    }

    [Theory]
    [InlineData(null, "nav", "contacts")]
    [InlineData(" ", "nav", "contacts")]
    [InlineData("accounts", null, "contacts")]
    [InlineData("accounts", "", "contacts")]
    [InlineData("accounts", "nav", null)]
    [InlineData("accounts", "nav", " ")]
    public void AddAssociate_ABlankEntitySetOrNavigationProperty_IsRejected(string? entitySet1, string? navigationProperty, string? entitySet2)
    {
        var batch = CreateTestClient(new TestHttpMessageHandler()).Batch();

        Assert.ThrowsAny<ArgumentException>(() => batch.AddAssociate(entitySet1!, Guid.NewGuid(), navigationProperty!, entitySet2!, Guid.NewGuid()));
    }

    [Fact]
    public async Task ABatchOverTheOperationLimit_IsRejectedBeforeSending_AndTheLimitItselfIsSent()
    {
        // Dataverse answers 400 for the whole batch (checked live, #165), counting operations inside changesets.
        var handler = new TestHttpMessageHandler();
        var over = CreateTestClient(handler).Batch();
        for (var i = 0; i < 600; i++)
            over.AddDelete("accounts", Guid.NewGuid());
        over.NewChangeset();
        for (var i = 0; i < 400; i++)
            over.AddDelete("accounts", Guid.NewGuid());
        over.AddGet("WhoAmI");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => over.ExecuteAsync(TestContext.Current.CancellationToken));

        Assert.Contains("holds 1001 operations", ex.Message);
        Assert.Contains("at most 1000", ex.Message);
        Assert.Empty(handler.Requests);

        var atLimit = CreateTestClient(handler).Batch();
        for (var i = 0; i < 1000; i++)
            atLimit.AddGet("WhoAmI");
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
        await atLimit.ExecuteAsync(TestContext.Current.CancellationToken);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task AnOperationAddedAfterExecute_IsRejected()
    {
        // It was accepted silently, and could never be sent.
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") });
        var batch = CreateTestClient(handler).Batch().AddGet("WhoAmI");
        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Throws<InvalidOperationException>(() => batch.AddGet("WhoAmI"));
        Assert.Throws<InvalidOperationException>(() => batch.AddCreate(new TestAccount()));
        Assert.Throws<InvalidOperationException>(() => batch.AddUpdate(Guid.NewGuid(), new TestAccount()));
        Assert.Throws<InvalidOperationException>(() => batch.AddUpsert(Guid.NewGuid(), new TestAccount()));
        Assert.Throws<InvalidOperationException>(() => batch.AddDelete("accounts", Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => batch.AddDelete<TestAccount>(Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => batch.AddRetrieve<TestAccount>(Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => batch.AddAssociate("accounts", Guid.NewGuid(), "nav", "contacts", Guid.NewGuid()));
        Assert.Throws<InvalidOperationException>(() => batch.AddDeepInsert(new TestAccount(), "nav"));
        Assert.Throws<InvalidOperationException>(() => batch.Add(new DataverseRequest(HttpMethod.Get, "WhoAmI")));
    }

    [Fact]
    public async Task AFunction_IsQueuedFromItsBuilder_AsATopLevelGet()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());
        var function = client.Function<object>("RetrieveTotalRecordCount").WithParameter("EntityNames", new[] { "account" });
        var request = await function.ToRequestAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("RetrieveTotalRecordCount(EntityNames=@p1)?@p1=" + Uri.EscapeDataString("[\"account\"]"), request.Url);
        await Assert.ThrowsAsync<InvalidOperationException>(() => function.ToRequestAsync(TestContext.Current.CancellationToken));

        var body = await CaptureBatchBodyAsync(b => b.Add(request));
        Assert.Contains($"GET {BaseUrl}/{request.Url} HTTP/1.1", body);
        Assert.DoesNotContain("changeset_", body);
    }

    // ────────── Impersonation inside a batch (#86) ──────────

    [Theory]
    [InlineData("CallerObjectId")]
    [InlineData("MSCRMCallerID")]
    [InlineData("mscrmcallerid")]
    public void Add_AnOperationThatImpersonates_IsRejected(string header)
    {
        // Checked live on 2026-12-02: Dataverse ignores impersonation in an operation inside $batch, even a user that
        // does not exist, and applies the batch request's to every operation.
        var batch = CreateTestClient(new TestHttpMessageHandler()).Batch();
        var request = new DataverseRequest(HttpMethod.Post, "testaccounts") { Payload = new() { ["name"] = "x" } };
        request.Headers[header] = Guid.NewGuid().ToString();

        var ex = Assert.Throws<ArgumentException>(() => batch.Add(request));

        Assert.Contains(header, ex.Message);
        Assert.Contains("WithOptions", ex.Message);
    }

    [Fact]
    public async Task Add_AnOperationWithAnotherOptionHeader_KeepsItInItsPart()
    {
        // MSCRM.SolutionUniqueName applies in a part, and is ignored on the batch request.
        var request = new DataverseRequest(HttpMethod.Post, "testaccounts") { Payload = new() { ["name"] = "x" } };
        request.Headers["MSCRM.SolutionUniqueName"] = "Other";

        var body = await CaptureBatchBodyAsync(b => b.Add(request));

        Assert.Contains("MSCRM.SolutionUniqueName: Other", body);
    }
}
