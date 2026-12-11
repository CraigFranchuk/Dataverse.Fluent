using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests reads built by the typed builders and queued in a batch, and their results read typed (#370).
/// </summary>
public class BatchTypedReadTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid Id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly TestHttpMessageHandler _handler = new();
    private readonly DataverseClient _client;

    public BatchTypedReadTests()
    {
        _client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(_handler));
    }

    // ────────── ToRetrieveRequest ──────────

    [Fact]
    public void ToRetrieveRequest_ById_WithSelectAndExpand_BuildsTheRetrieve()
    {
        var request = _client.Entity<TestAccount>(Id1)
            .Select(a => new { a.Name, a.Revenue })
            .Expand("primarycontactid($select=fullname)")
            .ToRetrieveRequest();

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"testaccounts({Id1})?$select=name%2Crevenue&$expand=primarycontactid%28%24select%3Dfullname%29", request.Url);
        Assert.Empty(request.Headers);
        Assert.Null(request.Payload);
    }

    [Fact]
    public void ToRetrieveRequest_ByAlternateKey_AddressesTheKey()
    {
        var request = _client.Entity<TestAccount>()
            .UsingAlternateKey(a => a.AccountNumber, "A-1001")
            .Select(a => a.AccountId)
            .ToRetrieveRequest();

        Assert.Equal("testaccounts(accountnumber='A-1001')?$select=accountid", request.Url);
    }

    [Fact]
    public void ToRetrieveRequest_WithoutSelect_IsOnTheEntityBuilder()
    {
        var request = _client.Entity<TestAccount>(Id1).ToRetrieveRequest();

        Assert.Equal($"testaccounts({Id1})", request.Url);
    }

    [Fact]
    public void ToRetrieveRequest_RequestsFormattedValues_AndThePolymorphicLookupAnnotation()
    {
        var request = _client.Entity<Incident>(Id1).IncludeFormattedValues().ToRetrieveRequest();

        Assert.Equal(
            "odata.include-annotations=\"OData.Community.Display.V1.FormattedValue,Microsoft.Dynamics.CRM.lookuplogicalname\"",
            request.Headers["Prefer"]);
    }

    [Fact]
    public void ToRetrieveRequest_WithoutAKey_Throws_AndLeavesTheBuilderUsable()
    {
        var builder = _client.Entity<TestAccount>().Select(a => a.Name);

        Assert.Throws<InvalidOperationException>(() => builder.ToRetrieveRequest());

        Assert.Equal($"testaccounts({Id1})?$select=name", builder.WithId(Id1).ToRetrieveRequest().Url);
    }

    [Fact]
    public async Task ToRetrieveRequest_ConsumesTheBuilder()
    {
        var builder = _client.Entity<TestAccount>(Id1).Select(a => a.Name);
        builder.ToRetrieveRequest();

        Assert.Throws<InvalidOperationException>(() => builder.ToRetrieveRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => builder.RetrieveAsync(TestContext.Current.CancellationToken));
        Assert.Empty(_handler.Requests);
    }

    // ────────── QueryBuilder.ToRequest ──────────

    [Fact]
    public void Query_ToRequest_BuildsTheUrlGetListAsyncSends()
    {
        var request = _client.Query<TestContact>()
            .Select(c => c.ContactId)
            .Where(c => c.LastName == "Smith")
            .OrderBy(c => c.FirstName)
            .Top(10)
            .Count()
            .ToRequest();

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "testcontacts?$select=contactid&$filter=lastname%20eq%20%27Smith%27&$orderby=firstname%20asc&$count=true&$top=10",
            request.Url);
        Assert.Empty(request.Headers);
    }

    [Fact]
    public void Query_ToRequest_SendsThePageSizeAndAnnotations()
    {
        var request = _client.Query<Incident>().PageSize(50).IncludeFormattedValues().ToRequest();

        Assert.Equal("incidents", request.Url);
        Assert.Equal(
            "odata.include-annotations=\"OData.Community.Display.V1.FormattedValue,Microsoft.Dynamics.CRM.lookuplogicalname\",odata.maxpagesize=50",
            request.Headers["Prefer"]);
    }

    [Fact]
    public void Query_ToRequest_WithATopOfSeveralPages_Throws()
    {
        var builder = _client.Query<TestContact>().Top(5001);

        var ex = Assert.Throws<InvalidOperationException>(() => builder.ToRequest());

        Assert.Contains("more than one request", ex.Message);
        Assert.Equal("testcontacts?$top=5000", builder.Top(5000).ToRequest().Url);
    }

    [Fact]
    public void Query_ToRequest_WithTopAndPageSize_Throws()
        => Assert.Throws<InvalidOperationException>(() => _client.Query<TestContact>().Top(5).PageSize(5).ToRequest());

    [Fact]
    public async Task Query_ToRequest_ConsumesTheBuilder()
    {
        var builder = _client.Query<TestContact>().Top(1);
        builder.ToRequest();

        Assert.Throws<InvalidOperationException>(() => builder.ToRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => builder.GetListAsync(TestContext.Current.CancellationToken));
        Assert.Empty(_handler.Requests);
    }

    // ────────── FetchBuilder.ToRequest ──────────

    [Fact]
    public void Fetch_ToRequest_BuildsTheQueryAsWritten_WithoutPaging()
    {
        var request = _client.FetchBuilder<TestContact>("contact")
            .AddAttribute(c => c.ContactId)
            .AddFilter(c => c.LastName == "Smith")
            .Top(5)
            .ToRequest();

        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal(
            "testcontacts?fetchXml=" + Uri.EscapeDataString(
                "<fetch top=\"5\"><entity name=\"contact\"><attribute name=\"contactid\" />" +
                "<filter type=\"and\"><condition attribute=\"lastname\" operator=\"eq\" value=\"Smith\" /></filter></entity></fetch>"),
            request.Url);
        Assert.Equal(
            "odata.include-annotations=\"Microsoft.Dynamics.CRM.fetchxmlpagingcookie,Microsoft.Dynamics.CRM.morerecords\"",
            request.Headers["Prefer"]);
    }

    [Fact]
    public void Fetch_ToRequest_AppliesTheOptions()
    {
        var options = new FetchXmlOptions { NoLock = true, IncludeFormattedValues = true, EntitySet = "othercontacts" };

        var request = _client.FetchBuilder<TestContact>("contact", options).AddAttribute(c => c.ContactId).ToRequest();

        Assert.StartsWith("othercontacts?fetchXml=" + Uri.EscapeDataString("<fetch no-lock=\"true\">"), request.Url);
        Assert.Contains("OData.Community.Display.V1.FormattedValue", request.Headers["Prefer"]);
    }

    [Fact]
    public void Fetch_ToRequest_OfAnAggregate_NeedsTheResultType()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => _client.FetchBuilder<TestContact>("contact").Count(c => c.ContactId).ToRequest());
        Assert.Contains("ToRequest<TResult>()", ex.Message);

        // The row type has no table mapping: the query goes to the entity set of the table it reads.
        var request = _client.FetchBuilder<TestContact>("contact").Count(c => c.ContactId).ToRequest<CountRow>();

        Assert.Equal(
            "testcontacts?fetchXml=" + Uri.EscapeDataString(
                "<fetch aggregate=\"true\"><entity name=\"contact\"><attribute name=\"contactid\" aggregate=\"count\" alias=\"count\" /></entity></fetch>"),
            request.Url);
    }

    [Fact]
    public void Fetch_ToRequest_ConsumesTheBuilder()
    {
        var builder = _client.FetchBuilder<TestContact>("contact").AddAttribute(c => c.ContactId);
        builder.ToRequest();

        Assert.Throws<InvalidOperationException>(() => builder.ToRequest());
        Assert.Throws<InvalidOperationException>(() => builder.ToRequest<CountRow>());
    }

    // ────────── In a batch ──────────

    [Fact]
    public async Task ReadsFromTheBuilders_AreSentAsGets_AndReadTypedByReference()
    {
        Respond(Batch(
            Part("200 OK", body: $"{{\"accountid\":\"{Id1}\",\"name\":\"Contoso\",\"statecode\":1}}"),
            Part("200 OK", body: "{\"value\":[{\"lastname\":\"Smith\"},{\"lastname\":\"Jones\"}]}"),
            Part("200 OK", body: "{\"value\":[{\"count\":7}]}")));

        var result = await _client.Batch()
            .Add(_client.Entity<TestAccount>().UsingAlternateKey(a => a.AccountNumber, "A-1001")
                .Select(a => new { a.AccountId, a.StateCode }).ToRetrieveRequest(), out var account)
            .Add(_client.Query<TestContact>().Select(c => c.LastName).Where(c => c.StateCode == 0).ToRequest(), out var contacts)
            .Add(_client.FetchBuilder<TestContact>("contact").Count(c => c.ContactId).ToRequest<CountRow>(), out var count)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(_handler.Requests).Body!;
        Assert.Contains($"GET {BaseUrl}/testaccounts(accountnumber='A-1001')?$select=accountid%2Cstatecode HTTP/1.1\r\n", body);
        Assert.Contains($"GET {BaseUrl}/testcontacts?$select=lastname&$filter=statecode%20eq%200 HTTP/1.1\r\n", body);
        Assert.Contains($"GET {BaseUrl}/testcontacts?fetchXml=%3Cfetch%20aggregate%3D%22true%22%3E", body);
        Assert.Contains("Prefer: odata.include-annotations=\"Microsoft.Dynamics.CRM.fetchxmlpagingcookie,Microsoft.Dynamics.CRM.morerecords\"\r\n", body);
        Assert.DoesNotContain("changeset_", body);

        var read = result[account].GetEntity<TestAccount>()!;
        Assert.Equal(Id1, read.AccountId);
        Assert.Equal(1, read.StateCode);
        Assert.Equal(["Smith", "Jones"], result[contacts].GetEntities<TestContact>().Select(c => c.LastName));
        Assert.Equal(7, Assert.Single(result[count].GetEntities<CountRow>()).Count);
    }

    [Fact]
    public async Task ARetrieveOfAMissingRecord_IsAFailedOperation_ThatGetEntityThrows()
    {
        const string notFound = "{\"error\":{\"code\":\"0x80060891\",\"message\":\"A record with the specified key values does not exist in account entity\"}}";
        Respond(Batch(
            Part("404 Not Found", body: notFound),
            Part("200 OK", body: "{\"value\":[]}")));

        var result = await _client.Batch()
            .Add(_client.Entity<TestAccount>().UsingAlternateKey(a => a.AccountNumber, "missing").ToRetrieveRequest(), out var account)
            .Add(_client.Query<TestContact>().Top(1).ToRequest(), out var contacts)
            .ContinueOnError()
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.False(result[account].IsSuccess);
        Assert.Equal(HttpStatusCode.NotFound, result[account].StatusCode);
        var ex = Assert.Throws<DataverseException>(() => result[account].GetEntity<TestAccount>());
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80060891", ex.ErrorCode);
        Assert.Empty(result[contacts].GetEntities<TestContact>());
    }

    // ────────── Reading results ──────────

    [Fact]
    public void GetEntities_SkipsNullRows_AndReadsAnEmptyCollection()
    {
        var rows = new BatchOperationResult(1, HttpStatusCode.OK, "{\"@odata.count\":2,\"value\":[{\"name\":\"A\"},null,{\"name\":\"B\"}]}")
            .GetEntities<TestAccount>();

        Assert.Equal(["A", "B"], rows.Select(r => r.Name));
        Assert.Empty(new BatchOperationResult(1, HttpStatusCode.OK, "{\"value\":[]}").GetEntities<TestAccount>());
    }

    [Theory]
    [InlineData("{\"accountid\":\"00000000-0000-0000-0000-000000000001\",\"name\":\"Contoso\"}")]
    [InlineData("{\"value\":\"text\"}")]
    [InlineData("[]")]
    [InlineData("")]
    public void GetEntities_OfAResponseThatIsNotACollection_Throws(string body)
    {
        var result = new BatchOperationResult(3, HttpStatusCode.OK, body);

        var ex = Assert.Throws<InvalidOperationException>(() => result.GetEntities<TestAccount>());

        Assert.Contains("Content-ID 3", ex.Message);
        Assert.Contains("GetEntity<T>()", ex.Message);
    }

    [Fact]
    public void GetEntity_AndGetEntities_OfAFailedOperation_ThrowItsError()
    {
        var failed = new BatchOperationResult(1, HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"0x80060888\",\"message\":\"bad query\"}}");

        Assert.Equal("0x80060888", Assert.Throws<DataverseException>(() => failed.GetEntity<TestAccount>()).ErrorCode);
        Assert.Equal("0x80060888", Assert.Throws<DataverseException>(() => failed.GetEntities<TestAccount>()).ErrorCode);
    }

    [Theory]
    [InlineData(BatchOperationOutcome.NotExecuted)]
    [InlineData(BatchOperationOutcome.RolledBack)]
    public void GetEntity_AndGetEntities_OfAnOperationWithoutAResponse_Throw(BatchOperationOutcome outcome)
    {
        var result = new BatchOperationResult(2, HttpStatusCode.FailedDependency, "", outcome: outcome);

        Assert.Contains(outcome.ToString(), Assert.Throws<InvalidOperationException>(() => result.GetEntity<TestAccount>()).Message);
        Assert.Throws<InvalidOperationException>(() => result.GetEntities<TestAccount>());
    }

    // #387: Dataverse answers an action without a result with {}, which a direct read takes as no response. A blank record
    // read from it would carry an empty ID into the next step (#181).
    [Theory]
    [InlineData("{}")]
    [InlineData("  { }  ")]
    [InlineData("{\n}")]
    public void GetEntity_OfAnEmptyObject_IsNull_ForARecordAndForRawJson(string body)
    {
        var result = new BatchOperationResult(1, HttpStatusCode.OK, body);

        Assert.Null(result.GetEntity<TestAccount>());
        Assert.Null(result.GetEntity<System.Text.Json.Nodes.JsonObject>());
    }

    [Fact]
    public void GetEntity_OfAnEmptyObject_MatchesWhatADirectActionReadGives()
    {
        var body = System.Text.Json.Nodes.JsonNode.Parse("{}");

        Assert.Null(OperationResponse.Read<TestAccount>(body, "Action"));
        Assert.Null(new BatchOperationResult(1, HttpStatusCode.OK, "{}").GetEntity<TestAccount>());
    }

    [Theory]
    [InlineData("{\"name\":\"Contoso\"}", "Contoso")]
    [InlineData("{\"@odata.context\":\"x\"}", "")]
    public void GetEntity_OfAnObjectWithAProperty_IsStillRead(string body, string? name)
    {
        var read = new BatchOperationResult(1, HttpStatusCode.OK, body).GetEntity<TestAccount>();

        Assert.NotNull(read);
        Assert.Equal(name, read.Name);
    }

    [Fact]
    public void GetEntity_OfABodyThatIsNotJson_StillThrowsJsonException()
        => Assert.ThrowsAny<System.Text.Json.JsonException>(() => new BatchOperationResult(1, HttpStatusCode.OK, "{").GetEntity<TestAccount>());

    [Fact]
    public void GetEntity_OfANotModifiedResponse_IsNull()
        => Assert.Null(new BatchOperationResult(1, HttpStatusCode.NotModified, "").GetEntity<TestAccount>());

    [Fact]
    public async Task TheIndexer_FindsEachResult_ForReadsAndWrites()
    {
        Respond(Batch(
            Changeset("changesetresponse_1", Part("204 No Content", 1, $"OData-EntityId: {BaseUrl}/testaccounts({Id1})\r\n")),
            Part("200 OK", body: "{\"value\":[]}")));

        var result = await _client.Batch()
            .AddCreate(new TestAccount { Name = "x" }, out var created)
            .Add(_client.Query<TestContact>().Top(1).ToRequest(), out var contacts)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Same(result.Results[0], result[created]);
        Assert.Equal(Id1, result[created].EntityId);
        Assert.Same(result.Results[1], result[contacts]);
    }

    [Fact]
    public void TheIndexer_ForAReferenceTheBatchDoesNotHold_Throws()
    {
        _client.Batch().AddGet("a").AddGet("b").Add(new DataverseRequest(HttpMethod.Get, "c"), out var third);
        var result = new BatchResult([new BatchOperationResult(1, HttpStatusCode.OK, "{}")]);

        Assert.Throws<KeyNotFoundException>(() => result[third]);
        Assert.Throws<KeyNotFoundException>(() => result[default]);
    }

    [Fact]
    public void TheIndexer_FindsAResultByContentId_WhateverItsPosition()
    {
        _client.Batch().AddGet("a").Add(new DataverseRequest(HttpMethod.Get, "b"), out var second);
        var result = new BatchResult([new BatchOperationResult(2, HttpStatusCode.OK, "{}"), new BatchOperationResult(1, HttpStatusCode.OK, "{}")]);

        Assert.Same(result.Results[0], result[second]);
    }

    // ────────── Long URLs ──────────

    [Fact]
    public void AUrlLongerThanDataverseAcceptsInABatch_ThrowsWhenAdded()
    {
        // The full URL counts: the base URL, a slash and the relative URL.
        var longest = new string('a', 65_000 - BaseUrl.Length - 1);
        var batch = _client.Batch();

        batch.Add(new DataverseRequest(HttpMethod.Get, longest));
        var ex = Assert.Throws<InvalidOperationException>(() => batch.Add(new DataverseRequest(HttpMethod.Get, longest + "a")));

        Assert.Contains("65,001 characters", ex.Message);
        Assert.Throws<InvalidOperationException>(() => _client.Batch().AddGet(longest + "a"));
    }

    [Fact]
    public async Task AFetchQueryTooLongForADirectRequest_IsSentInTheBatchAsItIs()
    {
        Respond(Batch(Part("200 OK", body: "{\"value\":[]}")));
        var ids = Enumerable.Range(0, 800).Select(_ => Guid.NewGuid()).ToList();
        var request = _client.FetchBuilder<TestContact>("contact")
            .AddAttribute(c => c.ContactId)
            .AddFilter(c => ids.Contains(c.ContactId))
            .ToRequest();
        Assert.True(BaseUrl.Length + 1 + request.Url.Length > 28_000);

        var result = await _client.Batch().Add(request, out var contacts).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Contains($"GET {BaseUrl}/{request.Url} HTTP/1.1\r\n", Assert.Single(_handler.Requests).Body);
        Assert.Empty(result[contacts].GetEntities<TestContact>());
    }

    // ────────── Helpers ──────────

    private void Respond(string responseBody)
    {
        var content = new StringContent(responseBody, Encoding.UTF8);
        content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/mixed; boundary=batchresponse_1");
        _handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
    }

    // One application/http response part. The inner headers end with CRLF each.
    private static string Part(string statusLine, int? contentId = null, string innerHeaders = "", string body = "")
        => "Content-Type: application/http\r\n"
           + (contentId is { } id ? $"Content-ID: {id}\r\n" : "")
           + "\r\n"
           + $"HTTP/1.1 {statusLine}\r\n"
           + innerHeaders
           + "\r\n"
           + body + "\r\n";

    private static string Changeset(string boundary, params string[] parts)
        => $"Content-Type: multipart/mixed; boundary={boundary}\r\n\r\n"
           + string.Concat(parts.Select(p => $"--{boundary}\r\n{p}"))
           + $"--{boundary}--\r\n";

    private static string Batch(params string[] items)
        => string.Concat(items.Select(i => $"--batchresponse_1\r\n{i}")) + "--batchresponse_1--";

    private sealed class CountRow
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    private sealed class Incident
    {
        [DataverseColumn("incidentid")]
        public Guid IncidentId { get; set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public DataverseReference? CustomerId { get; set; }
    }
}
