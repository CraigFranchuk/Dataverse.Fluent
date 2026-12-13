using System.Net;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Testing.Tests;

public class FakeDataverseTransportTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ContactId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ────────── A record that does not exist (#378) ──────────

    [Fact]
    public async Task ARetrieveOrDefault_OfARecordTheFakeAnswersNotFound_IsNull_AndAnyOtherErrorThrows()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithError(HttpStatusCode.NotFound, "0x80040217", "Account With Id = 1 Does Not Exist");
        fake.OnGet("contacts(*)").RespondWithError(HttpStatusCode.Forbidden, "0x80040220");
        var client = fake.CreateClient();

        Assert.Null(await client.Entity<Account>(AccountId).RetrieveOrDefaultAsync(Ct));
        Assert.Null(await client.Entity<Account>(AccountId).RetrieveWithMetadataOrDefaultAsync(Ct));
        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<Contact>(ContactId).RetrieveOrDefaultAsync(Ct));
        Assert.Equal(HttpStatusCode.Forbidden, ex.StatusCode);
    }

    // ────────── Routing ──────────

    [Fact]
    public async Task AQuery_IsAnsweredByItsRoute_AndRecorded()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { AccountId = AccountId, Name = "Contoso", PrimaryContactId = ContactId }]);

        var accounts = await fake.CreateClient().Query<Account>()
            .Where(a => a.Revenue > 1000 && a.Name!.StartsWith("Con"))
            .Select(a => a.Name)
            .GetListAsync(Ct);

        var account = Assert.Single(accounts);
        Assert.Equal("Contoso", account.Name);
        Assert.Equal(ContactId, account.PrimaryContactId);

        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal("accounts", request.Path);
        Assert.Equal("revenue gt 1000 and startswith(name, 'Con')", request.Query["$filter"]);
        Assert.Equal("name", request.Query["$select"]);
        Assert.Same(request, Assert.Single(fake.Operations));
    }

    [Fact]
    public async Task APathPattern_MatchesWithWildcards()
    {
        var fake = new FakeDataverseTransport();
        var route = fake.OnGet("accounts(*)").RespondWithEntity(new Account { AccountId = AccountId, Name = "Contoso" });

        var account = await fake.CreateClient().Entity<Account>(AccountId).RetrieveAsync(Ct);

        Assert.Equal("Contoso", account!.Name);
        Assert.Equal($"accounts({AccountId})", Assert.Single(route.Requests).Path);
    }

    [Theory]
    [InlineData("Accounts?$top=1")]
    [InlineData("whoami")]
    [InlineData("accounts(00000000-0000-0000-0000-000000000001)/PrimaryContactId")]
    public async Task APathPattern_IsComparedWithItsCase_AsDataverseComparesIt(string url)
    {
        // #205: routes ignored case, so a request Dataverse answers with 404 passed against the fake.
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());
        fake.OnGet("WhoAmI").RespondWithEntity(new WhoAmIResponse());
        fake.OnGet("accounts(*)/primarycontactid").RespondWithNoContent();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Get, url, ct: Ct));

        Assert.Contains("No route", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task OnlyAnExactBatchPattern_AnswersABatch()
    {
        var fake = new FakeDataverseTransport();
        var upper = fake.OnPost("$BATCH").RespondWithError(HttpStatusCode.ServiceUnavailable);
        fake.OnPost("accounts").RespondWithCreated();

        var result = await fake.CreateClient().Batch().AddCreate(new Account { Name = "A" }).ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        Assert.Empty(upper.Requests);
    }

    [Fact]
    public async Task AWildcard_MatchesWithinOneSegment()
    {
        // #204: accounts(*) also answered a bound function and a nested key path.
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithEntity(new Account { Name = "Record" });
        fake.OnPatch("accounts(*)").RespondWithNoContent();
        var client = fake.CreateClient();

        var function = await Assert.ThrowsAsync<InvalidOperationException>(() => client.ForEntity<Account>(AccountId)
            .Function<WhoAmIResponse>("RetrievePrincipalAccess").WithParameter("Principal", "x").ExecuteAsync(Ct));
        var nested = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Transport.ExecuteRequestAsync(
            HttpMethod.Patch, $"accounts({AccountId})/contact_customer_accounts({ContactId})", new JsonObject(), ct: Ct));

        Assert.Contains("No route", function.Message, StringComparison.Ordinal);
        Assert.Contains("No route", nested.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADoubleWildcard_MatchesAcrossSegments()
    {
        var fake = new FakeDataverseTransport();
        var route = fake.OnGet("accounts(*)/**").RespondWithEntity(new WhoAmIResponse { UserId = ContactId });

        var result = await fake.CreateClient().ForEntity<Account>(AccountId)
            .Function<WhoAmIResponse>("RetrievePrincipalAccess").WithParameter("Principal", "x").ExecuteAsync(Ct);

        Assert.Equal(ContactId, result!.UserId);
        Assert.Equal($"accounts({AccountId})/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(Principal=@p1)", Assert.Single(route.Requests).Path);
    }

    [Fact]
    public async Task TheRouteAddedLast_Wins()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts*").RespondWithEntities([new Account { Name = "Default" }]);
        fake.OnGet("accounts").RespondWithEntities([new Account { Name = "Override" }]);

        var accounts = await fake.CreateClient().Query<Account>().GetListAsync(Ct);

        Assert.Equal("Override", Assert.Single(accounts).Name);
    }

    [Fact]
    public async Task When_NarrowsARoute()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { Name = "Any" }]);
        fake.OnGet("accounts").When(r => r.GetQueryOption("$filter")?.Contains("accountnumber", StringComparison.Ordinal) == true)
            .RespondWithEntities([new Account { Name = "ByNumber" }]);

        var client = fake.CreateClient();
        var byNumber = await client.Query<Account>().Where(a => a.Number == "A-1").GetListAsync(Ct);
        var any = await client.Query<Account>().GetListAsync(Ct);

        Assert.Equal("ByNumber", Assert.Single(byNumber).Name);
        Assert.Equal("Any", Assert.Single(any).Name);
    }

    [Fact]
    public async Task APredicateRoute_MatchesAnyRequestItAccepts()
    {
        var fake = new FakeDataverseTransport();
        fake.On(r => r.Path.EndsWith("WhoAmI", StringComparison.Ordinal)).RespondWithEntity(new WhoAmIResponse { UserId = ContactId });

        var me = await fake.CreateClient().Function<WhoAmIResponse>("WhoAmI").ExecuteAsync(Ct);

        Assert.Equal(ContactId, me!.UserId);
    }

    [Fact]
    public async Task AnUnmatchedRequest_ThrowsNamingTheRequestAndTheRoutes()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("contacts").RespondWithEntities(Array.Empty<Contact>());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fake.CreateClient().Query<Account>().GetListAsync(Ct));

        Assert.Contains("GET accounts", ex.Message, StringComparison.Ordinal);
        Assert.Contains("fake.OnGet(\"accounts\")", ex.Message, StringComparison.Ordinal);
        Assert.Contains("GET contacts", ex.Message, StringComparison.Ordinal);
        // The request is still recorded.
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task AnUnmatchedRequest_NamesItsQuery_AndARouteWhoseConditionRejectedIt()
    {
        // #207: the message read "matches GET accounts ... Routes: GET accounts", hiding both the filter and the condition.
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").When(r => r.GetQueryOption("$filter") == "name eq 'x'").RespondWithEntities(Array.Empty<Account>());
        fake.OnGet("contacts").RespondWithEntities(Array.Empty<Contact>());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fake.CreateClient().Query<Account>().Where(a => a.Name == "y").Top(1).GetListAsync(Ct));

        Assert.Contains("matches GET accounts?$filter=name eq 'y'&$top=1. Add one, e.g. fake.OnGet(\"accounts\").", ex.Message, StringComparison.Ordinal);
        Assert.Contains("GET accounts (when …) matched the method and path, but its When condition did not.", ex.Message, StringComparison.Ordinal);
        Assert.EndsWith("Routes: GET accounts (when …), GET contacts", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnmatchedRequest_WithALongQuery_IsCutShort()
    {
        var fake = new FakeDataverseTransport();
        var name = new string('x', 1_000);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Get, $"accounts?$filter=name eq '{name}'", ct: Ct));

        Assert.Contains("…", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(name, ex.Message, StringComparison.Ordinal);
        Assert.Contains("Routes: none", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ARoute_DescribesItself()
    {
        var fake = new FakeDataverseTransport();

        Assert.Equal("GET accounts", fake.OnGet("accounts").ToString());
        Assert.Equal("GET accounts (when …)", fake.OnGet("accounts").When(_ => true).ToString());
        Assert.Equal("* (predicate)", fake.On(_ => true).ToString());
        Assert.Equal("* (predicate) (when …)", fake.On(_ => true).When(_ => true).ToString());
    }

    [Fact]
    public async Task ARouteWithoutAResponse_Throws()
    {
        var fake = new FakeDataverseTransport();
        fake.OnDelete("accounts(*)");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => fake.CreateClient().Entity<Account>(AccountId).DeleteAsync(Ct));

        Assert.Contains("has no response", ex.Message, StringComparison.Ordinal);
    }

    // ────────── Recording ──────────

    [Fact]
    public async Task AWrite_IsRecordedWithItsPayloadAndHeaders()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPatch("accounts(*)").RespondWithNoContent();

        await fake.CreateClient()
            .WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync)
            .Entity<Account>(AccountId)
            .Set(a => a.Name, "Fabrikam")
            .UpdateAsync(Ct);

        var request = Assert.Single(fake.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("Fabrikam", (string?)request.Payload!["name"]);
        Assert.Equal("*", request.GetHeader("if-match"));
        Assert.Equal("CustomSync", request.GetHeader("MSCRM.BypassBusinessLogicExecution"));
        Assert.Null(request.GetHeader("X-Not-Sent"));
        Assert.Null(request.ContentId);
        Assert.Null(request.Batch);
        Assert.False(request.IsBatch);
    }

    [Fact]
    public async Task TheRecordedPayload_IsACopy()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();
        var payload = new JsonObject { ["name"] = "Contoso" };

        await fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Post, "accounts", payload, ct: Ct);
        payload["name"] = "Changed";

        Assert.Equal("Contoso", (string?)Assert.Single(fake.Requests).Payload!["name"]);
    }

    [Fact]
    public async Task AnAbsoluteUrl_IsRecordedRelativeToTheBaseUrl()
    {
        var fake = new FakeDataverseTransport("https://org.crm.dynamics.com/api/data/v9.2/");
        fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());

        await fake.CreateClient().Transport.ExecuteRequestAsync(
            HttpMethod.Get, "https://org.crm.dynamics.com/api/data/v9.2/accounts?$skiptoken=%3Ccookie%3E", ct: Ct);

        var request = Assert.Single(fake.Requests);
        Assert.Equal("https://org.crm.dynamics.com/api/data/v9.2", fake.BaseUrl);
        Assert.Equal("accounts", request.Path);
        Assert.Equal("<cookie>", request.Query["$skiptoken"]);
    }

    [Fact]
    public async Task ACancelledRequest_IsNotSent()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fake.CreateClient().Query<Account>().GetListAsync(new CancellationToken(canceled: true)));

        Assert.Empty(fake.Requests);
    }

    // ────────── Responses ──────────

    [Fact]
    public async Task QueuedResponses_AreReturnedInOrder_AndTheLastRepeats()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("WhoAmI")
            .RespondWithEntity(new WhoAmIResponse { UserId = AccountId })
            .RespondWithEntity(new WhoAmIResponse { UserId = ContactId });

        var client = fake.CreateClient();
        var ids = new List<Guid>();
        for (var i = 0; i < 3; i++)
            ids.Add((await client.Function<WhoAmIResponse>("WhoAmI").ExecuteAsync(Ct))!.UserId);

        Assert.Equal([AccountId, ContactId, ContactId], ids);
    }

    [Fact]
    public async Task Pages_AreFollowedThroughTheNextLink()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts")
            .RespondWithEntities([new Account { Name = "One" }], nextLink: $"{fake.BaseUrl}/accounts?$skiptoken=2")
            .RespondWithEntities([new Account { Name = "Two" }]);

        var all = await fake.CreateClient().Query<Account>().GetAllAsync(ct: Ct);

        Assert.Equal(["One", "Two"], all.Select(a => a.Name));
        Assert.Equal("2", fake.Requests[1].Query["$skiptoken"]);
    }

    [Fact]
    public async Task APageWithANextLink_HasAContinuationToken_ThatFetchesTheNextPage()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts")
            .RespondWithEntities([new Account { Name = "One" }], nextLink: $"{fake.BaseUrl}/accounts?$skiptoken=2")
            .RespondWithEntities([new Account { Name = "Two" }]);
        var client = fake.CreateClient();

        var first = await client.Query<Account>().PageSize(1).GetPagedAsync(null, Ct);
        var second = await client.Query<Account>().PageSize(1).GetPagedAsync(first.ContinuationToken, Ct);

        Assert.NotNull(first.ContinuationToken);
        Assert.Equal("Two", Assert.Single(second.Items).Name);
        Assert.Null(second.ContinuationToken);
        Assert.Equal("2", fake.Requests[1].Query["$skiptoken"]);
    }

    [Fact]
    public async Task TheTotalCount_IsReturned()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { Name = "One" }], totalCount: 40);

        var (items, count) = await fake.CreateClient().Query<Account>().GetListWithCountAsync(Ct);

        Assert.Single(items);
        Assert.Equal(40, count);
    }

    [Fact]
    public async Task AnEntity_CarriesItsETag()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithEntity(new Account { Name = "Contoso" }, etag: "W/\"12345\"");

        var result = await fake.CreateClient().Entity<Account>(AccountId).RetrieveWithMetadataAsync(Ct);

        Assert.Equal("Contoso", result.Entity!.Name);
        Assert.Equal("W/\"12345\"", result.ETag);
    }

    [Fact]
    public async Task APolymorphicLookup_IsReadBack()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("contacts(*)").RespondWithEntity(new Contact { LastName = "Smith", ParentCustomerId = DataverseReference.To<Account>(AccountId) });

        var contact = await fake.CreateClient().Entity<Contact>(ContactId).RetrieveAsync(Ct);

        Assert.Equal(new DataverseReference("account", AccountId), contact!.ParentCustomerId);
    }

    [Fact]
    public async Task RespondWithCreated_ReturnsTheId()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated(AccountId);

        var result = await fake.CreateClient().Entity<Account>().SetFrom(new Account { Name = "Contoso" }).CreateAsync(Ct);

        Assert.Equal(AccountId, result.Id);
        Assert.Equal($"{fake.BaseUrl}/accounts({AccountId})", result.EntityUrl);
    }

    [Fact]
    public async Task RespondWithCreated_WithoutAnId_GivesEachRequestANewOne()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();

        var client = fake.CreateClient();
        var first = await client.Entity<Account>().Set(a => a.Name, "A").CreateAsync(Ct);
        var second = await client.Entity<Account>().Set(a => a.Name, "B").CreateAsync(Ct);

        Assert.NotNull(first.Id);
        Assert.NotNull(second.Id);
        Assert.NotEqual(first.Id, second.Id);
    }

    [Fact]
    public async Task RespondWithCreated_ForAnUpsertByAlternateKey_ReturnsTheId()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPatch("accounts(*)").RespondWithCreated(AccountId);

        var result = await fake.CreateClient().Entity<Account>()
            .UsingAlternateKey("accountnumber", "A-1")
            .Set(a => a.Name, "Contoso")
            .UpsertAsync(ct: Ct);

        Assert.Equal(AccountId, result.Id);
        Assert.Equal("accounts(accountnumber='A-1')", Assert.Single(fake.Requests).Path);
    }

    [Fact]
    public async Task RespondWithCreated_ForARequestThatAskedForTheRecord_Throws()
    {
        // #210: it answered 204, so result.Entity was silently null.
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated(AccountId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => fake.CreateClient().Entity<Account>()
            .Set(a => a.Name, "Contoso").ReturnRepresentation().CreateAsync(Ct));

        Assert.Contains("return=representation", ex.Message, StringComparison.Ordinal);
        Assert.Contains("RespondWithEntity(record, HttpStatusCode.Created)", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MoreRecords_GivesEachPageACookieOfItsOwn()
    {
        // The library stops a FetchXML query that is handed a cookie it has already used.
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts")
            .RespondWithEntities([new Account { Name = "One" }], moreRecords: true)
            .RespondWithEntities([new Account { Name = "Two" }], moreRecords: true)
            .RespondWithEntities([new Account { Name = "Three" }]);

        var all = await fake.CreateClient().Fetch<Account>("<fetch><entity name='account' /></fetch>").ExecuteAsync(Ct);

        Assert.Equal(["One", "Two", "Three"], all.Select(a => a.Name));
        var cookies = fake.Requests.Skip(1).Select(r => (string?)System.Xml.Linq.XElement.Parse(r.Query["fetchXml"]).Attribute("paging-cookie"));
        Assert.Equal(2, cookies.Distinct().Count());
    }

    [Theory]
    [InlineData("next", "delta", false)]
    [InlineData("next", null, true)]
    [InlineData(null, "delta", true)]
    public void RespondWithEntities_TakesOnePagingMarkerAtMost(string? nextLink, string? deltaLink, bool moreRecords)
    {
        var route = new FakeDataverseTransport().OnGet("accounts");

        Assert.Throws<ArgumentException>(() => route.RespondWithEntities(Array.Empty<Account>(), nextLink, deltaLink: deltaLink, moreRecords: moreRecords));
    }

    [Theory]
    [InlineData("accounts?$top=1")]
    [InlineData("accounts/")]
    [InlineData("https://fake.crm.dynamics.com/api/data/v9.2/accounts")]
    [InlineData("http://localhost/accounts")]
    public void APatternThatCouldNeverMatch_IsRefused(string pattern)
    {
        // #210: these were accepted and then matched nothing.
        var ex = Assert.Throws<ArgumentException>(() => new FakeDataverseTransport().OnGet(pattern));

        Assert.Equal("pathPattern", ex.ParamName);
    }

    [Fact]
    public async Task AQuestionMarkInsideAKey_IsPartOfThePattern()
    {
        var fake = new FakeDataverseTransport();
        var route = fake.OnGet("accounts(accountnumber='a?b')").RespondWithEntity(new Account { Name = "Contoso" });

        await fake.CreateClient().Entity<Account>().UsingAlternateKey("accountnumber", "a?b").RetrieveAsync(Ct);

        Assert.Single(route.Requests);
    }

    [Fact]
    public async Task ACreateReturningTheRecord_UsesRespondWithEntity()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithEntity(new Account { AccountId = AccountId, Name = "Contoso" }, HttpStatusCode.Created);

        var result = await fake.CreateClient().Entity<Account>().Set(a => a.Name, "Contoso").ReturnRepresentation().CreateAsync(Ct);

        Assert.Equal(AccountId, result.Entity!.AccountId);
    }

    [Fact]
    public async Task RespondWithBulkCreated_ReturnsOneIdPerRecord()
    {
        var fake = new FakeDataverseTransport();
        var route = fake.OnPost("accounts/Microsoft.Dynamics.CRM.CreateMultiple").RespondWithBulkCreated();
        var accounts = Enumerable.Range(0, 250).Select(i => new Account { Name = $"Account {i}" }).ToList();

        var result = await fake.CreateClient().Bulk<Account>().ChunkSize(100).MaxDegreeOfParallelism(4).CreateAsync(accounts, Ct);

        Assert.True(result.AllSucceeded);
        Assert.Equal(250, result.Ids.Count);
        Assert.Equal(250, result.Ids.Distinct().Count());
        Assert.Equal(3, route.Requests.Count);
    }

    [Fact]
    public async Task RespondWithJson_ReturnsTheBody()
    {
        var fake = new FakeDataverseTransport();
        var body = new JsonObject { ["UserId"] = AccountId };
        fake.OnGet("WhoAmI").RespondWithJson(body);
        body["UserId"] = ContactId; // Not seen: the body was captured when the route was set up.

        var me = await fake.CreateClient().Function<WhoAmIResponse>("WhoAmI").ExecuteAsync(Ct);

        Assert.Equal(AccountId, me!.UserId);
    }

    [Fact]
    public async Task Respond_BuildsTheResponseFromTheRequest()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").Respond(r => DataverseResponse.FromEntity(
            new Account { AccountId = AccountId, Name = (string?)r.Payload!["name"] }, HttpStatusCode.Created));

        var result = await fake.CreateClient().Entity<Account>().Set(a => a.Name, "Echo").ReturnRepresentation().CreateAsync(Ct);

        Assert.Equal("Echo", result.Entity!.Name);
    }

    // ────────── Failures ──────────

    [Fact]
    public async Task RespondWithError_ThrowsADataverseException()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithError(HttpStatusCode.NotFound, "0x80040217", "Account does not exist");

        var ex = await Assert.ThrowsAsync<DataverseException>(() => fake.CreateClient().Entity<Account>(AccountId).RetrieveAsync(Ct));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80040217", ex.ErrorCode);
        Assert.Contains("Account does not exist", ex.Message, StringComparison.Ordinal);
        Assert.NotNull(ex.ActivityId);
    }

    [Fact]
    public async Task RespondWithError_WithoutAMessage_DescribesTheStatus()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPatch("accounts(*)").RespondWithError(HttpStatusCode.PreconditionFailed);

        var ex = await Assert.ThrowsAsync<DataverseException>(
            () => fake.CreateClient().Entity<Account>(AccountId).Set(a => a.Name, "X").UpdateAsync(Ct));

        Assert.Equal(HttpStatusCode.PreconditionFailed, ex.StatusCode);
        Assert.Null(ex.ErrorCode);
        Assert.Contains("412", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANonSuccessResponse_IsThrown_AsTheHttpTransportThrowsIt()
    {
        // #200: it was returned as a success, so a retrieve read the error body as a blank record.
        var fake = new FakeDataverseTransport();
        var error = new JsonObject { ["error"] = new JsonObject { ["code"] = "0x80040217", ["message"] = "Account does not exist" } };
        fake.OnGet("accounts(*)").RespondWithJson(error, HttpStatusCode.NotFound);

        var ex = await Assert.ThrowsAsync<DataverseException>(() => fake.CreateClient().Entity<Account>(AccountId).RetrieveAsync(Ct));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80040217", ex.ErrorCode);
        Assert.Contains("Account does not exist", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANonSuccessResponse_FromRespond_IsThrown()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPatch("accounts(*)").Respond(_ => DataverseResponse.Empty(HttpStatusCode.PreconditionFailed));

        var ex = await Assert.ThrowsAsync<DataverseException>(
            () => fake.CreateClient().Entity<Account>(AccountId).Set(a => a.Name, "X").UpdateAsync(Ct));

        Assert.Equal(HttpStatusCode.PreconditionFailed, ex.StatusCode);
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task ANotModifiedResponse_IsThrown_AsTheHttpTransportThrowsIt()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").Respond(_ => DataverseResponse.Empty(HttpStatusCode.NotModified));

        var ex = await Assert.ThrowsAsync<DataverseException>(
            () => fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Get, $"accounts({AccountId})", ct: Ct));

        Assert.Equal(HttpStatusCode.NotModified, ex.StatusCode);
    }

    [Fact]
    public async Task ASuccessOtherThan200_IsStillReturned()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithEntity(new Account { AccountId = AccountId, Name = "Contoso" }, HttpStatusCode.Created);

        var result = await fake.CreateClient().Entity<Account>().Set(a => a.Name, "Contoso").ReturnRepresentation().CreateAsync(Ct);

        Assert.Equal(AccountId, result.Entity!.AccountId);
    }

    [Fact]
    public async Task Throw_SimulatesAFailureThatNeverReachedDataverse()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").Throw(new HttpRequestException("Connection refused"));

        var ex = await Assert.ThrowsAsync<HttpRequestException>(() => fake.CreateClient().Query<Account>().GetListAsync(Ct));

        Assert.Equal("Connection refused", ex.Message);
    }

    [Fact]
    public async Task AFailedBulkChunk_IsReported()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts/Microsoft.Dynamics.CRM.CreateMultiple")
            .RespondWithBulkCreated()
            .RespondWithError(HttpStatusCode.BadRequest, "0x80040237", "Duplicate");

        var accounts = Enumerable.Range(0, 4).Select(i => new Account { Name = $"Account {i}" }).ToList();
        var result = await fake.CreateClient().Bulk<Account>().ChunkSize(2).ContinueOnError().CreateAsync(accounts, Ct);

        Assert.Equal([BulkChunkStatus.Succeeded, BulkChunkStatus.Failed], result.Chunks.Select(c => c.Status));
        Assert.Equal("0x80040237", Assert.IsType<DataverseException>(result.Chunks[1].Error).ErrorCode);
    }

    // ────────── Sales and other layers ──────────

    [Fact]
    public async Task ARecordParameter_NeedsNoRouteForItsTablesKey_AndOnlyTheActionIsRecorded()
    {
        // The library reads a table's primary key column once per environment to send a record parameter (#196).
        var fake = new FakeDataverseTransport();
        fake.OnPost("GenerateSharedLink").RespondWithNoContent();
        var table = $"new_t{Guid.NewGuid():N}";

        await fake.CreateClient().Action("GenerateSharedLink").WithParameter("Target", new DataverseReference(table, AccountId)).ExecuteAsync(Ct);

        var action = Assert.Single(fake.Requests);
        Assert.Equal(AccountId, action.Payload!["Target"]![$"{table}id"]!.GetValue<Guid>());
        Assert.Equal(action, Assert.Single(fake.Operations));
    }

    [Fact]
    public async Task ARouteForThePrimaryKeyRead_AnswersIt_AndRecordsIt()
    {
        // #201: the fake answered taskid before consulting routes; a task's key is activityid.
        var fake = new FakeDataverseTransport();
        var metadata = fake.OnGet("EntityDefinitions(LogicalName='task')")
            .RespondWithJson(new JsonObject { ["PrimaryIdAttribute"] = "activityid" });
        fake.OnPost("SomeAction").RespondWithNoContent();

        await fake.CreateClient().Action("SomeAction").WithParameter("Target", new DataverseReference("task", AccountId)).ExecuteAsync(Ct);

        var read = Assert.Single(metadata.Requests);
        Assert.Equal("PrimaryIdAttribute", read.Query["$select"]);
        Assert.Equal([read, fake.Requests[1]], fake.Requests);
        Assert.Equal([read, fake.Requests[1]], fake.Operations);
        var target = fake.Requests[1].Payload!["Target"]!.AsObject();
        Assert.Equal(AccountId, target["activityid"]!.GetValue<Guid>());
        Assert.False(target.ContainsKey("taskid"));
    }

    [Fact]
    public async Task APrimaryKeyReadAnswered404_FailsAsForATableTheEnvironmentDoesNotHave()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("EntityDefinitions(*)").RespondWithError(HttpStatusCode.NotFound, "0x80060888", "Does not exist");
        var action = fake.OnPost("SomeAction").RespondWithNoContent();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => fake.CreateClient().Action("SomeAction")
            .WithParameter("Target", new DataverseReference("new_missing", AccountId)).ExecuteAsync(Ct));

        Assert.Contains("'Target'", ex.Message, StringComparison.Ordinal);
        Assert.Contains("'new_missing'", ex.Message, StringComparison.Ordinal);
        Assert.Empty(action.Requests);
    }

    [Fact]
    public async Task EachFake_HasItsOwnBaseUrl_SoAKeyReadThroughOneIsNotReusedByAnother()
    {
        var first = new FakeDataverseTransport();
        first.OnGet("EntityDefinitions(*)").RespondWithJson(new JsonObject { ["PrimaryIdAttribute"] = "activityid" });
        first.OnPost("SomeAction").RespondWithNoContent();
        await first.CreateClient().Action("SomeAction").WithParameter("Target", new DataverseReference("task", AccountId)).ExecuteAsync(Ct);

        var second = new FakeDataverseTransport();
        second.OnPost("SomeAction").RespondWithNoContent();
        await second.CreateClient().Action("SomeAction").WithParameter("Target", new DataverseReference("task", AccountId)).ExecuteAsync(Ct);

        Assert.NotEqual(first.BaseUrl, second.BaseUrl);
        Assert.StartsWith("https://", second.BaseUrl, StringComparison.Ordinal);
        Assert.EndsWith(".fake.crm.dynamics.com/api/data/v9.2", second.BaseUrl, StringComparison.Ordinal);
        Assert.True(Assert.Single(second.Requests).Payload!["Target"]!.AsObject().ContainsKey("taskid"));
    }

    [Fact]
    public async Task RawRequests_ThroughTheTransport_AreAnswered()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("WinOpportunity").RespondWithNoContent();

        await fake.CreateClient().Transport.ExecuteRequestAsync(
            HttpMethod.Post, "WinOpportunity", new JsonObject { ["Status"] = 3 }, ct: Ct);

        Assert.Equal(3, (int?)Assert.Single(fake.Requests).Payload!["Status"]);
    }
}
