using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

// Alternate keys in URLs and binds. Each rule here was established against a live environment on 2026-11-18; the
// live tests are in Dataverse.Fluent.IntegrationTests/AlternateKeyTests.cs:
// - In a URL path, IIS rejects an encoded &, ? or + (HTML error page), but the same request works inside $batch.
// - In a URL path, / and \ fail in any form.
// - In a JSON body (@odata.bind), Dataverse does not URL-decode the key, and / \ # ? fail in any form.
public class RequestSenderTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    [Fact]
    public async Task Retrieve_ByAKeyWithAnAmpersand_IsSentInsideBatch()
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("200 OK", "", """{"name":"Special"}""") };

        var account = await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "O'Brien & Co")
            .RetrieveAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("$batch", request.Url);
        Assert.Contains("GET https://test.crm.dynamics.com/api/data/v9.2/testaccounts(accountnumber='O''Brien%20%26%20Co') HTTP/1.1", transport.Bodies[0]);
        Assert.Equal("Special", account!.Name);
    }

    [Theory]
    [InlineData("a+b", "a%2Bb")]
    [InlineData("a?b", "a%3Fb")]
    public async Task Update_ByAKeyWithAPlusOrQuestionMark_IsSentInsideBatch(string key, string encoded)
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("204 No Content") };

        await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, key)
            .Set(x => x.Name, "x")
            .UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("$batch", Assert.Single(transport.Requests).Url);
        Assert.Contains($"PATCH {BaseUrl}/testaccounts(accountnumber='{encoded}') HTTP/1.1", transport.Bodies[0]);
        Assert.Contains("If-Match: *", transport.Bodies[0]);
    }

    [Fact]
    public async Task Upsert_InsideBatch_ReportsCreationAndTheEntityUrl()
    {
        var url = $"{BaseUrl}/testaccounts(accountnumber='a%26b')";
        var transport = new FakeTransport { Respond = _ => BatchResponse("201 Created", $"OData-EntityId: {url}\r\n") };

        var result = await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .Set(x => x.Name, "x")
            .UpsertAsync(ct: TestContext.Current.CancellationToken);

        Assert.True(result.Created);
        Assert.Equal(url, result.EntityUrl);
        Assert.Null(result.Id);
    }

    // ────────── The response of a request sent inside $batch (#83) ──────────

    [Fact]
    public async Task ARequestSentInsideBatch_GetsTheOperationsHeaders()
    {
        var transport = new FakeTransport
        {
            Respond = _ => BatchResponse("200 OK",
                "ETag: W/\"123\"\r\nPreference-Applied: odata.include-annotations=\"*\"\r\nREQ_ID: 5a9c\r\nOData-Version: 4.0\r\nContent-Length: 17\r\n",
                """{"name":"Special"}""")
        };

        using var response = await RequestSender.SendAsync(transport,
            new DataverseRequest(HttpMethod.Get, "testaccounts(accountnumber='a%26b')"), TestContext.Current.CancellationToken);

        Assert.Equal("W/\"123\"", response.GetHeader("ETag"));
        Assert.Equal("odata.include-annotations=\"*\"", response.GetHeader("Preference-Applied"));
        Assert.Equal("5a9c", response.GetHeader("REQ_ID"));
        Assert.Equal("4.0", response.GetHeader("OData-Version"));
        Assert.Equal("application/json; odata.metadata=minimal", response.GetHeader("Content-Type"));
        // The length is the body's, not the part's own header (which no longer matches once the body is text).
        Assert.Equal(18, response.Message.Content.Headers.ContentLength);
        Assert.Equal("Special", (await response.ReadJsonObjectAsync(TestContext.Current.CancellationToken))["name"]!.GetValue<string>());
    }

    [Fact]
    public async Task ARequestSentInsideBatch_KeepsTheOperationsContentType()
    {
        // A $count answers text/plain; the batched response used to claim application/json.
        var part = "Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n"
                   + "HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\n\r\n42\r\n";
        var transport = new FakeTransport
        {
            Respond = _ => new DataverseResponse(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($"--batchresponse_1\r\n{part}--batchresponse_1--\r\n", Encoding.UTF8, "multipart/mixed")
            })
        };

        using var response = await RequestSender.SendAsync(transport,
            new DataverseRequest(HttpMethod.Get, "testaccounts/$count?x=" + new string('x', 30_000)), TestContext.Current.CancellationToken);

        Assert.Equal("text/plain", response.GetHeader("Content-Type"));
        Assert.Equal("42", await response.ReadStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ACreateSentInsideBatch_ReportsTheEntityIdFromTheLocationHeaderToo()
    {
        var id = Guid.NewGuid();
        var transport = new FakeTransport { Respond = _ => BatchResponse("204 No Content", $"Location: {BaseUrl}/testaccounts({id})\r\n") };

        var result = await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .Set(x => x.Name, "x")
            .UpsertAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(id, result.Id);
    }

    // ────────── Coverage (#87) ──────────

    [Fact]
    public async Task AnUpdateOverTheDirectLimit_IsSentInsideBatch_InAChangesetWithItsBody()
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("204 No Content") };
        var key = new string('k', RequestSender.MaxDirectUrlLength);

        await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, key)
            .Set(x => x.Name, "Renamed")
            .UpdateAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(transport.Bodies)!;
        Assert.Equal("$batch", transport.Requests[0].Url);
        Assert.Contains("Content-Type: multipart/mixed; boundary=\"changeset_", body);
        Assert.Contains($"PATCH {BaseUrl}/testaccounts(accountnumber='{key}') HTTP/1.1", body);
        Assert.Contains("If-Match: *", body);
        Assert.Contains("""{"name":"Renamed"}""", body);
    }

    [Fact]
    public async Task ADeleteOverTheDirectLimit_IsSentInsideBatch()
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("204 No Content") };
        var key = new string('k', RequestSender.MaxDirectUrlLength);

        await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, key)
            .DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Contains($"DELETE {BaseUrl}/testaccounts(accountnumber='{key}') HTTP/1.1", Assert.Single(transport.Bodies)!);
    }

    [Fact]
    public async Task AWriteOverTheBatchedLimit_FailsBeforeAnythingIsSent()
    {
        var transport = new FakeTransport();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, new string('k', RequestSender.MaxBatchedUrlLength))
            .Set(x => x.Name, "x")
            .UpsertAsync(ct: TestContext.Current.CancellationToken));

        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task AFailureOfTheBatchItself_IsRethrownAsIs()
    {
        // A $batch that fails as a whole (401, 403, 429) answers with an ordinary error, not a multipart body.
        var failure = DataverseException.FromErrorContent(
            """{"error":{"code":"0x80072321","message":"Combined execution time of incoming requests exceeded limit."}}""",
            HttpStatusCode.TooManyRequests);
        var transport = new FakeTransport { Respond = _ => throw failure };

        var ex = await Assert.ThrowsAsync<DataverseException>(() => new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .RetrieveAsync(TestContext.Current.CancellationToken));

        Assert.Same(failure, ex);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    public async Task AFailureOfTheBatchItself_OverHttp_MatchesTheSameFailureOfADirectRequest(HttpStatusCode status)
    {
        // The same answer to a direct retrieve (key "ab") and to one sent inside $batch (key "a&b").
        var direct = await FailOverHttpAsync(status, "ab");
        var batched = await FailOverHttpAsync(status, "a&b");

        Assert.Equal(status, batched.Exception.StatusCode);
        Assert.Equal(direct.Exception.StatusCode, batched.Exception.StatusCode);
        Assert.Equal(direct.Exception.ErrorCode, batched.Exception.ErrorCode);
        Assert.Equal(direct.Exception.Message, batched.Exception.Message);
        Assert.Equal(direct.Exception.ActivityId, batched.Exception.ActivityId);
        Assert.EndsWith("/$batch", batched.Url.AbsolutePath);
        Assert.DoesNotContain("$batch", direct.Url.AbsolutePath);
    }

    private static async Task<(DataverseException Exception, Uri Url)> FailOverHttpAsync(HttpStatusCode status, string key)
    {
        var handler = new TestHttpMessageHandler();
        var response = new HttpResponseMessage(status)
        {
            Content = new StringContent("""{"error":{"code":"0x80040220","message":"Principal user is missing a privilege."}}""", Encoding.UTF8, "application/json")
        };
        response.Headers.Add("x-ms-service-request-id", "req-1");
        handler.AddResponse(_ => true, response);
        using var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, key)
            .RetrieveAsync(TestContext.Current.CancellationToken));

        return (ex, Assert.Single(handler.Requests).Uri);
    }

    [Fact]
    public async Task AFailureInsideBatch_ThrowsTheSameExceptionAsADirectRequest()
    {
        var transport = new FakeTransport
        {
            Respond = _ => BatchResponse("404 Not Found", "", """{"error":{"code":"0x80060891","message":"A record with the specified key values does not exist in account entity"}}""")
        };

        // A retrieve: a delete of a record that does not exist is a success (#349, IdempotentDeleteTests).
        var ex = await Assert.ThrowsAsync<DataverseException>(() => new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .RetrieveAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80060891", ex.ErrorCode);
    }

    [Fact]
    public async Task AnUnreadableResponseInsideBatch_ThrowsAFailedDependencyDataverseException()
    {
        // The part cannot be read, so the operation is NotExecuted, which has no Error: the sender still throws a
        // DataverseException (424 with the unreadable part's text), not null.
        var transport = new FakeTransport
        {
            Respond = _ => new DataverseResponse(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("--batchresponse_1\r\nnot an http response\r\n--batchresponse_1--", Encoding.UTF8, "multipart/mixed")
            })
        };

        var ex = await Assert.ThrowsAsync<DataverseException>(() => new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .RetrieveAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.FailedDependency, ex.StatusCode);
        Assert.Equal(
            "The response part for this operation could not be parsed, so whether the operation was applied is unknown.",
            ex.RawResponse);
        Assert.Null(ex.ActivityId);
    }

    [Theory]
    [InlineData("a b", "a%20b")]
    [InlineData("o'b", "o''b")]
    [InlineData("a#b", "a%23b")]
    [InlineData("50%", "50%25")]
    [InlineData("a%zz", "a%25zz")]
    [InlineData("a%2", "a%252")]
    // Checked live on 2026-12-02 (#84): the rest of ASCII punctuation works directly.
    [InlineData("a:b*c", "a:b*c")]
    [InlineData("a<b>\"c|", "a<b>\"c|")]
    [InlineData("a{b}[c]", "a{b}[c]")]
    [InlineData("a^b`c~", "a^b`c~")]
    [InlineData("a!b$c;=,@", "a!b$c;=,@")]
    public async Task Retrieve_ByAKeyIisAccepts_IsSentDirectly(string key, string encoded)
    {
        var transport = new FakeTransport { Respond = _ => DataverseResponse.FromJson(new JsonObject { ["name"] = "x" }) };

        await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, key)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"testaccounts(accountnumber='{encoded}')", Assert.Single(transport.Requests).Url);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    public void AKeyDataverseCannotAddress_IsRejectedWhenSet(string key)
    {
        var builder = new DataverseClient(new FakeTransport()).Entity<TestAccount>();

        var ex = Assert.Throws<ArgumentException>(() => builder.UsingAlternateKey(x => x.AccountNumber, key));

        Assert.Contains("cannot be addressed", ex.Message);
    }

    // IIS rejects a direct request whose key decodes to a further escape, such as 'a%20b' sent as 'a%2520b' (checked
    // live on 2026-12-02, #136); inside $batch it works.
    [Theory]
    [InlineData("a%20b", "a%2520b")]
    [InlineData("a%41b", "a%2541b")]
    [InlineData("a%%2fb", "a%25%252fb")]
    public async Task Retrieve_ByAKeyHoldingAPercentEscape_IsSentInsideBatch(string key, string encoded)
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("200 OK", body: "{\"name\":\"x\"}") };

        await new DataverseClient(transport).Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, key)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Equal("$batch", Assert.Single(transport.Requests).Url);
        Assert.Contains($"GET {BaseUrl}/testaccounts(accountnumber='{encoded}') HTTP/1.1", transport.Bodies[0]);
    }

    [Fact]
    public async Task Disassociate_ByATargetKeyHoldingAPercentEscape_IsSentInsideBatch()
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("204 No Content") };
        var parent = Guid.NewGuid();

        await new DataverseClient(transport).Associate().From<TestAccount>(parent).Via("account_parent_account")
            .To<TestAccount>("accountnumber", "a%20b").DisassociateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("$batch", Assert.Single(transport.Requests).Url);
        Assert.Contains($"DELETE {BaseUrl}/testaccounts({parent})/account_parent_account(accountnumber='a%2520b')/$ref HTTP/1.1", transport.Bodies[0]);
    }

    [Theory]
    [InlineData("testaccounts(k='a%2520b')", true)]
    [InlineData("testaccounts(k='a%25aF')", true)]
    [InlineData("testaccounts(k='50%25')", false)]
    [InlineData("testaccounts(k='a%25')/$ref", false)]
    [InlineData("testaccounts(k='a%25g0')", false)]
    [InlineData("testaccounts(k='a%250')", false)]
    [InlineData("testaccounts?$filter=name eq 'a%2520b'", false)]
    public void NeedsBatch_ForAnEncodedPercent_BatchesOnlyADoubleEscape(string url, bool expected)
    {
        Assert.Equal(expected, RequestSender.NeedsBatch(new FakeTransport(), new DataverseRequest(HttpMethod.Get, url)));
    }

    [Fact]
    public void NeedsBatch_LooksOnlyAtThePath_ForKeys()
    {
        var transport = new FakeTransport();

        // An encoded & in a query string (e.g. a filter value) is fine; only the path is checked.
        Assert.False(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, "testaccounts?$filter=name eq 'a%26b'")));
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, "testaccounts(accountnumber='a%26b')?$select=name")));
        // An absolute URL (a next link) is judged on its path too, whatever its host: the transport sends it to the base URL.
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, $"{BaseUrl}/testaccounts(accountnumber='a%26b')")));
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, "https://other.crm.dynamics.com/api/data/v9.2/x(k='a%26b')")));
        // So is a rooted URL that already holds the API path.
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, "/api/data/v9.2/testaccounts(accountnumber='a%26b')")));
    }

    // ────────── Rooted and cross-host URLs (#79) ──────────

    [Theory]
    [InlineData("/api/data/v9.2/testaccounts?$skiptoken=")]                                  // rooted, holding the API path
    [InlineData("https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=")]    // absolute, same host
    [InlineData("https://other.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=")]   // absolute, another host
    [InlineData("testaccounts?$skiptoken=")]                                                // relative
    public async Task ALongUrl_InAnyForm_IsBatchedUnderTheBaseUrlOnce(string prefix)
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("200 OK", "", """{"value":[]}""") };
        var url = prefix + new string('s', 30_000);

        using var response = await RequestSender.SendAsync(transport, new DataverseRequest(HttpMethod.Get, url), TestContext.Current.CancellationToken);

        Assert.Equal("$batch", Assert.Single(transport.Requests).Url);
        Assert.Contains($"GET {BaseUrl}/testaccounts?$skiptoken=sss", transport.Bodies[0]);
        Assert.DoesNotContain("v9.2/api/data", transport.Bodies[0]);
        Assert.DoesNotContain("other.crm", transport.Bodies[0]);
    }

    [Fact]
    public void AUrlOnAnotherHost_TooLongEvenForBatch_FailsBeforeSending()
    {
        // It used to skip the length check, and Dataverse would have rejected it.
        var url = "https://other.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=" + new string('s', RequestSender.MaxBatchedUrlLength);

        Assert.Throws<InvalidOperationException>(() => RequestSender.NeedsBatch(new FakeTransport(), new DataverseRequest(HttpMethod.Get, url)));
    }

    [Fact]
    public void ALongUrl_IsMeasuredAsSent_NotAsWritten()
    {
        // The rooted form is longer as written, by the API path, but is sent as {BaseUrl}/testaccounts?...: the same
        // length as the relative form, so the two are batched at the same point.
        var transport = new FakeTransport();
        var tail = "testaccounts?$filter=" + new string('x', RequestSender.MaxDirectUrlLength - BaseUrl.Length - 1 - "testaccounts?$filter=".Length);

        Assert.False(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, tail)));
        Assert.False(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, "/api/data/v9.2/" + tail)));
        Assert.False(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, "https://other.example.com/api/data/v9.2/" + tail)));
    }

    [Theory]
    [InlineData("/api/data/v9.2/testaccounts?$top=1")]
    [InlineData("testaccounts?$top=1")]
    public async Task ABatchOperation_WithARootedUrl_HoldsTheApiPathOnce(string url)
    {
        var transport = new FakeTransport { Respond = _ => BatchResponse("200 OK", "", """{"value":[]}""") };

        await new DataverseClient(transport).Batch()
            .AddGet(url)
            .Add(new DataverseRequest(HttpMethod.Delete, url.Replace("?$top=1", $"({Guid.Empty})", StringComparison.Ordinal)))
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Contains($"GET {BaseUrl}/testaccounts?$top=1 HTTP/1.1", transport.Bodies[0]);
        Assert.Contains($"DELETE {BaseUrl}/testaccounts({Guid.Empty}) HTTP/1.1", transport.Bodies[0]);
    }

    [Fact]
    public async Task ABatch_OverABaseUrlEndingInASlash_WritesOneSlash()
    {
        var transport = new FakeTransport(BaseUrl + "/") { Respond = _ => BatchResponse("200 OK", "", """{"value":[]}""") };

        await new DataverseClient(transport).Batch().AddGet("testaccounts").ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Contains($"GET {BaseUrl}/testaccounts HTTP/1.1", transport.Bodies[0]);
    }

    [Fact]
    public void NeedsBatch_ForAUrlLongerThanADirectRequestAllows()
    {
        // A direct GET failed above 29,725 characters of full URL; the library batches above 28,000.
        var transport = new FakeTransport();
        string Url(int fullLength) => "testaccounts?$filter=" + new string('x', fullLength - BaseUrl.Length - 1 - "testaccounts?$filter=".Length);

        Assert.False(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(RequestSender.MaxDirectUrlLength))));
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(RequestSender.MaxDirectUrlLength + 1))));
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(FirstPageLimit))));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(FirstPageLimit + 1))));
        Assert.Contains("Split", ex.Message);
        Assert.Contains("64,000", ex.Message);
    }

    // ────────── The link to a next page (#85) ──────────

    // The longest URL of a request the library builds: below the batched limit by the room a next page needs.
    private const int FirstPageLimit = RequestSender.MaxBatchedUrlLength - RequestSender.NextPageAllowance;

    [Fact]
    public void NeedsBatch_ForANextPage_AllowsTheWholeBatchedLimit()
    {
        // A next link is longer than its query by the paging cookie: 320 characters when ordered by the primary key,
        // measured live on 2026-12-02.
        var transport = new FakeTransport();
        string Url(int fullLength) => "testaccounts?$skiptoken=" + new string('s', fullLength - BaseUrl.Length - 1 - "testaccounts?$skiptoken=".Length);

        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(FirstPageLimit + 1)), nextPage: true));
        Assert.True(RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(RequestSender.MaxBatchedUrlLength)), nextPage: true));

        var ex = Assert.Throws<InvalidOperationException>(() =>
            RequestSender.NeedsBatch(transport, new DataverseRequest(HttpMethod.Get, Url(RequestSender.MaxBatchedUrlLength + 1)), nextPage: true));
        Assert.Contains("next page", ex.Message);
        Assert.Contains("ordered by", ex.Message);
        Assert.Contains("65,000", ex.Message);
    }

    [Fact]
    public async Task AQueryAtTheLimit_FollowsANextLinkLongerThanItself()
    {
        // The query's own URL is as long as allowed; Dataverse's next link adds a paging cookie on top.
        var filterLength = FirstPageLimit - QueryUrlLength(client => client.Query<TestAccount>().Where("name ne ''"));
        var filter = $"name ne '{new string('a', filterLength)}'";
        var nextLink = $"{BaseUrl}/testaccounts?$filter=x&$skiptoken=" + new string('s', FirstPageLimit + 500 - BaseUrl.Length - "/testaccounts?$filter=x&$skiptoken=".Length);
        var page = 0;
        var transport = new FakeTransport
        {
            Respond = _ => BatchResponse("200 OK", "", ++page == 1
                ? $$"""{"value":[{"name":"A"}],"@odata.nextLink":"{{nextLink}}"}"""
                : """{"value":[{"name":"B"}]}""")
        };

        var rows = await new DataverseClient(transport).Query<TestAccount>().Where(filter).GetAllAsync(pageSize: 1, TestContext.Current.CancellationToken);

        Assert.Equal(["A", "B"], rows.Select(r => r.Name));
        Assert.Equal(FirstPageLimit, BatchedUrl(transport.Bodies[0]).Length);
        Assert.Equal(FirstPageLimit + 500, BatchedUrl(transport.Bodies[1]).Length);
    }

    [Fact]
    public async Task AQueryOverTheLimit_FailsBeforeItsFirstPage()
    {
        // It used to be held to the same limit as its next links, so it could return a page and then fail.
        var filterLength = FirstPageLimit + 1 - QueryUrlLength(client => client.Query<TestAccount>().Where("name ne ''"));
        var transport = new FakeTransport();

        await Assert.ThrowsAsync<InvalidOperationException>(() => new DataverseClient(transport).Query<TestAccount>()
            .Where($"name ne '{new string('a', filterLength)}'")
            .GetAllAsync(pageSize: 1, TestContext.Current.CancellationToken));

        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task ANextLinkOverTheLimit_FailsWithAMessageAboutTheNextPage()
    {
        var nextLink = $"{BaseUrl}/testaccounts?$skiptoken=" + new string('s', RequestSender.MaxBatchedUrlLength);
        var transport = new FakeTransport { Respond = _ => DataverseResponse.FromJson(JsonNode.Parse($$"""{"value":[{"name":"A"}],"@odata.nextLink":"{{nextLink}}"}""")!.AsObject()) };
        var rows = new List<string?>();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await foreach (var row in new DataverseClient(transport).Query<TestAccount>().StreamAsync(pageSize: 1, TestContext.Current.CancellationToken))
                rows.Add(row.Name);
        });

        Assert.Equal(["A"], rows);
        Assert.Contains("next page", ex.Message);
    }

    [Fact]
    public async Task AFetchXmlQueryAtTheLimit_FetchesItsNextPage_WhoseCookieMakesItLonger()
    {
        // The second page adds the paging cookie: 279 characters when ordered by the primary key, measured live.
        const string rawCookie = "<cookie page=\"1\"><accountid last=\"{F1C14365-1FEE-F111-84E9-001DD80BCF93}\" first=\"{FA26DD63-1FEE-F111-84E7-001DD8015B3A}\" /></cookie>";
        var annotation = $"<cookie pagenumber=\"2\" pagingcookie=\"{Uri.EscapeDataString(Uri.EscapeDataString(rawCookie))}\" istracking=\"False\" />";
        static string Fetch(int padding) => $"<fetch><entity name='account'><attribute name='name' /><filter><condition attribute='name' operator='ne' value='{new string('a', padding)}' /></filter></entity></fetch>";
        var padding = FirstPageLimit - QueryUrlLength(client => client.Fetch<TestAccount>(Fetch(0), new FetchXmlOptions { MaxPageSize = 1 }));
        var page = 0;
        var transport = new FakeTransport
        {
            Respond = _ => BatchResponse("200 OK", "", ++page == 1
                ? new JsonObject
                {
                    ["value"] = new JsonArray(new JsonObject { ["name"] = "A" }),
                    ["@Microsoft.Dynamics.CRM.morerecords"] = true,
                    ["@Microsoft.Dynamics.CRM.fetchxmlpagingcookie"] = annotation,
                }.ToJsonString()
                : """{"value":[{"name":"B"}]}""")
        };

        var rows = await new DataverseClient(transport).Fetch<TestAccount>(Fetch(padding), new FetchXmlOptions { MaxPageSize = 1 })
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["A", "B"], rows.Select(r => r.Name));
        Assert.Equal(FirstPageLimit, BatchedUrl(transport.Bodies[0]).Length);
        Assert.InRange(BatchedUrl(transport.Bodies[1]).Length, FirstPageLimit + 1, RequestSender.MaxBatchedUrlLength);
    }

    // The full length of the URL a query sends: sent directly, as a short query is.
    private static int QueryUrlLength(Func<DataverseClient, object> query)
    {
        var transport = new FakeTransport { Respond = _ => DataverseResponse.FromJson(new JsonObject { ["value"] = new JsonArray() }) };
        var built = query(new DataverseClient(transport));
        switch (built)
        {
            case QueryBuilder<TestAccount> odata:
                odata.GetListAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                break;
            case FetchQueryExecutor<TestAccount> fetch:
                fetch.ExecuteAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                break;
            default:
                throw new ArgumentException($"Unexpected query {built.GetType()}.", nameof(query));
        }

        return BaseUrl.Length + 1 + Assert.Single(transport.Requests).Url.Length;
    }

    // The URL of the one operation in a $batch body.
    private static string BatchedUrl(string? body)
    {
        var start = body!.IndexOf("GET ", StringComparison.Ordinal) + "GET ".Length;
        return body[start..body.IndexOf(" HTTP/1.1", start, StringComparison.Ordinal)];
    }

    [Fact]
    public async Task ALongQuery_IsSentInsideBatch_AndItsNextLinkToo()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => Guid.NewGuid()).ToList();
        var page = 0;
        var transport = new FakeTransport
        {
            // Two pages; the first next link repeats the whole (long) filter, as Dataverse's do.
            Respond = request => BatchResponse("200 OK", "", ++page == 1
                ? $$"""{"value":[{"name":"A"}],"@odata.nextLink":"{{BaseUrl}}/testaccounts?$filter=x&$skiptoken={{new string('s', 30_000)}}"}"""
                : """{"value":[{"name":"B"}]}""")
        };

        var rows = await new DataverseClient(transport).Query<TestAccount>()
            .Where(a => ids.Contains(a.AccountId))
            .GetAllAsync(pageSize: 1, TestContext.Current.CancellationToken);

        Assert.Equal(["A", "B"], rows.Select(r => r.Name));
        Assert.All(transport.Requests, r => Assert.Equal("$batch", r.Url));
        Assert.Contains("Prefer: odata.maxpagesize=1", transport.Bodies[0]);
        Assert.Contains("GET https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$filter=x&$skiptoken=", transport.Bodies[1]);
    }

    [Fact]
    public async Task SetLookupByAlternateKey_WritesTheKeyUnencoded()
    {
        // A bind is in the JSON body, which Dataverse does not URL-decode: "%20" there would be looked up literally.
        var transport = new FakeTransport { Respond = _ => DataverseResponse.Empty(entityUrl: $"{BaseUrl}/testcontacts({Guid.NewGuid()})") };

        await new DataverseClient(transport).Entity<TestContact>()
            .SetLookupByAlternateKey("parentcustomerid_account", "accounts", "accountnumber", "O'Brien & Co 50%")
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/accounts(accountnumber='O''Brien & Co 50%')",
            (string?)Assert.Single(transport.Requests).Payload!["parentcustomerid_account@odata.bind"]);
    }

    [Theory]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a#b")]
    [InlineData("a?b")]
    public void SetLookupByAlternateKey_WithAKeyDataverseCannotBind_IsRejected(string key)
    {
        var builder = new DataverseClient(new FakeTransport()).Entity<TestContact>();

        var ex = Assert.Throws<ArgumentException>(() => builder.SetLookupByAlternateKey("parentcustomerid_account", "accounts", "accountnumber", key));

        Assert.Contains("cannot be used to bind or link", ex.Message);
    }

    // A $batch response with one top-level part. A single write goes in a changeset; the parser reads both shapes.
    private static DataverseResponse BatchResponse(string statusLine, string innerHeaders = "", string body = "")
    {
        var part = "Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n"
                   + $"HTTP/1.1 {statusLine}\r\n"
                   + (body.Length > 0 ? "Content-Type: application/json; odata.metadata=minimal\r\n" : "")
                   + innerHeaders + "\r\n" + body + "\r\n";
        var text = $"--batchresponse_1\r\n{part}--batchresponse_1--\r\n";

        // The batch itself answers 200; the part carries the operation's own status, which is what the sender reads.
        return new DataverseResponse(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(text, Encoding.UTF8, "multipart/mixed")
        });
    }

    private sealed class FakeTransport(string baseUrl = BaseUrl) : IDataverseTransport
    {
        public string BaseUrl => baseUrl;
        public List<DataverseRequest> Requests { get; } = [];
        public List<string?> Bodies { get; } = [];
        public Func<DataverseRequest, DataverseResponse> Respond { get; init; } = _ => DataverseResponse.Empty();

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            Bodies.Add(request.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult());
            return Task.FromResult(Respond(request));
        }
    }
}
