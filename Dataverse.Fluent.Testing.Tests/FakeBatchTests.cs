using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Sales;
using Dataverse.Fluent.Sales.Entities;

namespace Dataverse.Fluent.Testing.Tests;

public class FakeBatchTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ContactId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task EachOperation_IsAnsweredByItsRoute()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated(AccountId);
        fake.OnPatch("contacts(*)").RespondWithNoContent();
        fake.OnGet("accounts(*)").RespondWithEntity(new Account { AccountId = AccountId, Name = "Contoso" });

        var result = await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddUpdate(ContactId, new Contact { LastName = "Smith" })
            .AddRetrieve<Account>(AccountId)
            .ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        Assert.Equal(3, result.Results.Count);
        Assert.Equal(AccountId, result.Results[0].EntityId);
        Assert.Equal(HttpStatusCode.NoContent, result.Results[1].StatusCode);
        Assert.Equal("Contoso", result.Results[2].GetEntity<Account>()!.Name);
    }

    [Fact]
    public async Task TheBatch_IsOneRequest_AndItsOperationsAreRecorded()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();
        fake.OnPost("contacts").RespondWithCreated();

        await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" }, out var account)
            .AddCreate(new Contact { LastName = "Smith" }, new Dictionary<string, BatchReference> { ["parentcustomerid_account"] = account })
            .ExecuteAsync(Ct);

        var batch = Assert.Single(fake.Requests);
        Assert.True(batch.IsBatch);
        Assert.Equal(2, batch.BatchOperations.Count);
        Assert.Equal(batch.BatchOperations, fake.Operations);

        var contact = fake.Operations[1];
        Assert.Equal(HttpMethod.Post, contact.Method);
        Assert.Equal("contacts", contact.Path);
        Assert.Equal(2, contact.ContentId);
        Assert.Same(batch, contact.Batch);
        Assert.Equal("Smith", (string?)contact.Payload!["lastname"]);
        Assert.Equal("$1", (string?)contact.Payload["parentcustomerid_account@odata.bind"]);
    }

    [Fact]
    public async Task RequestOptions_AreVisibleOnEachOperation()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();

        await fake.CreateClient()
            .WithOptions(o => o.BypassPowerAutomateFlows = true)
            .Batch()
            .AddCreate(new Account { Name = "A" })
            .AddCreate(new Account { Name = "B" })
            .ExecuteAsync(Ct);

        Assert.All(fake.Operations, op => Assert.Equal("true", op.GetHeader("MSCRM.SuppressCallbackRegistrationExpanderJob")));
    }

    [Fact]
    public async Task AFailedOperation_FailsItsChangeset_AndRollsBackTheOthers()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();
        fake.OnPost("contacts").RespondWithError(HttpStatusCode.BadRequest, "0x80040237", "Duplicate contact");

        var result = await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddCreate(new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.False(result.AllSucceeded);
        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        Assert.Equal(HttpStatusCode.BadRequest, result.Results[1].StatusCode);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);
        var error = Assert.IsType<DataverseException>(Assert.Single(ex.InnerExceptions));
        Assert.Equal("0x80040237", error.ErrorCode);
        Assert.NotNull(error.ActivityId);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_ThrowsTheRejectedOperationsDataverseException()
    {
        // The fake answers a batch stopped at a failure with the failing status and a multipart body (#208).
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();
        fake.OnPost("contacts").RespondWithError(HttpStatusCode.BadRequest, "0x80040237", "Duplicate contact");

        var ex = await Assert.ThrowsAsync<DataverseException>(() => fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddCreate(new Contact { LastName = "Smith" })
            .ExecuteOrThrowAsync(Ct));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80040237", ex.ErrorCode);
        Assert.NotNull(ex.ActivityId);
        Assert.Contains("Duplicate contact", ex.Message);
    }

    [Fact]
    public async Task ExecuteOrThrowAsync_WhenEveryOperationSucceeds_ReturnsTheResult()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated(AccountId);

        var result = await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" }, out var account)
            .ExecuteOrThrowAsync(Ct);

        Assert.Equal(AccountId, result[account].EntityId);
    }

    [Fact]
    public async Task OperationsAfterAFailureInTheSameChangeset_AreNotRun()
    {
        var fake = new FakeDataverseTransport();
        var accounts = fake.OnPost("accounts").RespondWithError(HttpStatusCode.Forbidden);
        var contacts = fake.OnPost("contacts").RespondWithCreated();

        await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddCreate(new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.Single(accounts.Requests);
        Assert.Empty(contacts.Requests);
        // Both were sent, so both are recorded as operations.
        Assert.Equal(2, fake.Operations.Count);
    }

    [Fact]
    public async Task WithoutContinueOnError_TheBatchStopsAtTheFirstFailedChangeset()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithError(HttpStatusCode.BadRequest, "0x1", "First fails");
        var contacts = fake.OnPost("contacts").RespondWithCreated();

        var result = await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .NewChangeset()
            .AddCreate(new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, result.Results[0].StatusCode);
        Assert.False(result.Results[1].IsSuccess);
        Assert.Contains("No response was returned", result.Results[1].Body, StringComparison.Ordinal);
        Assert.Empty(contacts.Requests);
    }

    [Fact]
    public async Task WithContinueOnError_LaterChangesetsRun()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithError(HttpStatusCode.BadRequest, "0x1", "First fails");
        fake.OnPost("contacts").RespondWithCreated(ContactId);

        var result = await fake.CreateClient().Batch()
            .ContinueOnError()
            .AddCreate(new Account { Name = "Contoso" })
            .NewChangeset()
            .AddCreate(new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.Equal(HttpStatusCode.BadRequest, result.Results[0].StatusCode);
        Assert.True(result.Results[1].IsSuccess);
        Assert.Equal(ContactId, result.Results[1].EntityId);
        Assert.Equal("odata.continue-on-error", Assert.Single(fake.Requests).GetHeader("Prefer"));
    }

    [Fact]
    public async Task AFailedStandaloneRetrieve_IsReported()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithError(HttpStatusCode.NotFound, "0x80040217", "Not found");

        var result = await fake.CreateClient().Batch().AddRetrieve<Account>(AccountId).ExecuteAsync(Ct);

        var operation = Assert.Single(result.Results);
        Assert.Equal(HttpStatusCode.NotFound, operation.StatusCode);
        Assert.Contains("0x80040217", operation.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ANonSuccessResponse_FailsTheOperation_WithItsBody()
    {
        // #200: the same route that throws outside a batch fails the operation inside one.
        var fake = new FakeDataverseTransport();
        var error = new JsonObject { ["error"] = new JsonObject { ["code"] = "0x80040217", ["message"] = "Not found" } };
        fake.OnGet("accounts(*)").RespondWithJson(error, HttpStatusCode.NotFound);

        var result = await fake.CreateClient().Batch().AddRetrieve<Account>(AccountId).ExecuteAsync(Ct);

        var operation = Assert.Single(result.Results);
        Assert.Equal(BatchOperationOutcome.Failed, operation.Outcome);
        Assert.Equal(HttpStatusCode.NotFound, operation.StatusCode);
        Assert.Contains("0x80040217", operation.Body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnOperationUrlWithRawSpaces_IsReadWhole()
    {
        // #202: the request line was split at every space, so the URL ended at the first one. BatchContent writes the
        // URL as given, and Dataverse reads raw spaces in it (#161).
        var fake = new FakeDataverseTransport();
        var accounts = fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());
        var byKey = fake.OnGet("accounts(*)").RespondWithEntity(new Account { Name = "Contoso Ltd" });

        var result = await fake.CreateClient().Batch()
            .AddGet("accounts?$filter=name eq 'Contoso HTTP/1.1'&$top=1")
            .AddGet("accounts(name='Contoso Ltd')")
            .ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        var query = Assert.Single(accounts.Requests);
        Assert.Equal("name eq 'Contoso HTTP/1.1'", query.Query["$filter"]);
        Assert.Equal("1", query.Query["$top"]);
        Assert.Equal("accounts(name='Contoso Ltd')", Assert.Single(byKey.Requests).Path);
    }

    [Fact]
    public async Task AnUnmatchedOperation_ThrowsNamingIt()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddDelete<Contact>(ContactId)
            .ExecuteAsync(Ct));

        Assert.Contains($"DELETE contacts({ContactId}) (operation 2 of a $batch)", ex.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnUnmatchedOperationAfterAFailure_StillThrows(bool sameChangeset)
    {
        // #206: operations a failure stopped before they ran were never looked up, so an unrouted one passed.
        var fake = new FakeDataverseTransport();
        var accounts = fake.OnPost("accounts").RespondWithError(HttpStatusCode.BadRequest);
        var batch = fake.CreateClient().Batch().AddCreate(new Account { Name = "A" });
        if (!sameChangeset)
            batch.NewChangeset();
        batch.AddDelete<Contact>(ContactId);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => batch.ExecuteAsync(Ct));

        Assert.Contains($"DELETE contacts({ContactId}) (operation 2 of a $batch)", ex.Message, StringComparison.Ordinal);
        // Nothing ran: the test learns of the missing route before any response is used.
        Assert.Empty(accounts.Requests);
    }

    [Fact]
    public async Task OperationsAfterAFailure_DoNotUseTheirRoutesResponses()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithError(HttpStatusCode.BadRequest);
        var contacts = fake.OnDelete("contacts(*)").RespondWithNoContent();

        var result = await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "A" })
            .NewChangeset()
            .AddDelete<Contact>(ContactId)
            .ExecuteAsync(Ct);

        Assert.Equal(BatchOperationOutcome.NotExecuted, result.Results[1].Outcome);
        Assert.Empty(contacts.Requests);
    }

    [Fact]
    public async Task ARouteForTheBatch_AnswersItInstead()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("$batch").RespondWithError(HttpStatusCode.ServiceUnavailable, message: "Down for maintenance");

        var ex = await Assert.ThrowsAsync<DataverseException>(
            () => fake.CreateClient().Batch().AddCreate(new Account { Name = "Contoso" }).ExecuteAsync(Ct));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        // The operations are still recorded, though no route answered them.
        Assert.Equal("accounts", Assert.Single(fake.Operations).Path);
    }

    [Fact]
    public async Task ACatchAllRoute_AnswersTheOperations_NotTheBatch()
    {
        // #204: OnPost("*") answered the batch whole, and every operation was reported as not executed.
        var fake = new FakeDataverseTransport();
        var wildcard = fake.OnPost("*").RespondWithCreated(AccountId);
        var predicate = fake.On(r => r.Method == HttpMethod.Patch).RespondWithNoContent();

        var result = await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddUpdate(ContactId, new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        Assert.Equal(AccountId, result.Results[0].EntityId);
        Assert.Equal("accounts", Assert.Single(wildcard.Requests).Path);
        Assert.Equal($"contacts({ContactId})", Assert.Single(predicate.Requests).Path);
    }

    [Fact]
    public async Task ADeepInsertAndAnAssociation_InABatch_AreParsed()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated(AccountId);
        fake.OnPost("accounts(*)/contact_customer_accounts/$ref").RespondWithNoContent();

        var result = await fake.CreateClient().Batch()
            .AddDeepInsert(new Account { Name = "Parent" }, "contact_customer_accounts", new Contact { LastName = "Child" })
            .AddAssociate("accounts", AccountId, "contact_customer_accounts", "contacts", ContactId)
            .ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        var deepInsert = fake.Operations[0];
        Assert.Equal("Child", (string?)deepInsert.Payload!["contact_customer_accounts"]![0]!["lastname"]);
        Assert.Contains($"contacts({ContactId})", (string?)fake.Operations[1].Payload!["@odata.id"], StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnEmptyBatch_SendsNothing()
    {
        var fake = new FakeDataverseTransport();

        var result = await fake.CreateClient().Batch().ExecuteAsync(Ct);

        Assert.Empty(result.Results);
        Assert.Empty(fake.Requests);
    }

    [Fact]
    public async Task ARawBatch_WithoutABoundary_Throws()
    {
        var fake = new FakeDataverseTransport();
        var request = new DataverseRequest(HttpMethod.Post, "$batch") { Content = new StringContent("not multipart", Encoding.UTF8) };
        request.Content.Headers.ContentType = null;

        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.SendAsync(request, Ct));
    }

    // ────────── The response as Dataverse writes it (#208) ──────────

    [Fact]
    public async Task ATopLevelPart_HasNoContentId_AsInDataverse()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated(AccountId);
        fake.OnGet("accounts(*)").RespondWithEntity(new Account { Name = "Contoso" });
        var capture = new Capture(fake);

        var result = await new DataverseClient(capture).Batch()
            .AddCreate(new Account { Name = "Contoso" })
            .AddRetrieve<Account>(AccountId)
            .ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        Assert.Equal([1, 2], result.Results.Select(r => r.ContentId));
        Assert.Equal("Contoso", result.Results[1].GetEntity<Account>()!.Name);
        // The changeset's part keeps its Content-ID; the GET's part, matched by position, has none.
        Assert.Contains("Content-ID: 1", capture.Body, StringComparison.Ordinal);
        Assert.DoesNotContain("Content-ID: 2", capture.Body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ABatchStoppedAtAFailure_HasTheFailingOperationsStatus(HttpStatusCode status)
    {
        // Checked live on 2026-12-03: Dataverse answers it with the operation's status, not always 400.
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithEntity(new Account { Name = "Contoso" });
        fake.OnPatch("contacts(*)").RespondWithError(status);
        var capture = new Capture(fake);

        var result = await new DataverseClient(capture).Batch()
            .AddRetrieve<Account>(AccountId)
            .AddUpdate(ContactId, new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.Equal(status, capture.Error!.StatusCode);
        Assert.Equal(status, result.Results[1].StatusCode);
        Assert.True(result.Results[0].IsSuccess);
    }

    [Fact]
    public async Task ABatchWithContinueOnError_Is200_WhateverFails()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").RespondWithError(HttpStatusCode.NotFound);
        var capture = new Capture(fake);

        var result = await new DataverseClient(capture).Batch().ContinueOnError().AddRetrieve<Account>(AccountId).ExecuteAsync(Ct);

        Assert.Null(capture.Error);
        Assert.Equal(HttpStatusCode.NotFound, Assert.Single(result.Results).StatusCode);
    }

    [Fact]
    public async Task AConditionalGetAnswered304_IsTheWholeBatchsAnswer_WithoutContinueOnError()
    {
        // As Dataverse does (#165): the batch is a 304 with no body, which the builder reads as the GET's result.
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").Respond(_ => DataverseResponse.Empty(HttpStatusCode.NotModified));
        var capture = new Capture(fake);
        var get = new DataverseRequest(HttpMethod.Get, $"accounts({AccountId})");
        get.Headers["If-None-Match"] = "W/\"1\"";

        var result = await new DataverseClient(capture).Batch().Add(get).ExecuteAsync(Ct);

        Assert.Equal(HttpStatusCode.NotModified, capture.Error!.StatusCode);
        Assert.Equal(string.Empty, capture.Error.RawResponse);
        var operation = Assert.Single(result.Results);
        Assert.Equal(HttpStatusCode.NotModified, operation.StatusCode);
        Assert.True(operation.IsSuccess);
    }

    [Fact]
    public async Task AConditionalGetAnswered304_WithContinueOnError_IsItsPart_AndTheBatchGoesOn()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts(*)").Respond(_ => DataverseResponse.Empty(HttpStatusCode.NotModified));
        var contacts = fake.OnPost("contacts").RespondWithCreated(ContactId);
        var get = new DataverseRequest(HttpMethod.Get, $"accounts({AccountId})");
        get.Headers["If-None-Match"] = "W/\"1\"";

        var result = await fake.CreateClient().Batch()
            .ContinueOnError()
            .Add(get)
            .AddCreate(new Contact { LastName = "Smith" })
            .ExecuteAsync(Ct);

        Assert.True(result.AllSucceeded);
        Assert.Equal(HttpStatusCode.NotModified, result.Results[0].StatusCode);
        Assert.Equal(ContactId, result.Results[1].EntityId);
        Assert.Single(contacts.Requests);
    }

    // ────────── A Sales action in a batch (#384) ──────────

    [Fact]
    public async Task ASalesAction_JoinsTheChangesetOfTheUpdateBeforeIt()
    {
        var caseId = AccountId;
        var fake = new FakeDataverseTransport();
        fake.OnPatch("incidents(*)").RespondWithNoContent();
        fake.OnPost("CloseIncident").RespondWithNoContent();
        var client = fake.CreateClient();
        var sales = new SalesClient(client);

        var result = await client.Batch()
            .Add(client.Entity<Incident>(caseId).Set(i => i.Title, "Printer offline").ToUpdateRequest())
            .Add(await sales.CloseIncident(caseId, "Fixed by restart").ToRequestAsync(Ct))
            .ExecuteAsync(Ct);

        result.ThrowIfAnyFailed();

        // Building the action sent nothing: the one request is the batch, with the update before the action.
        var batch = Assert.Single(fake.Requests);
        Assert.True(batch.IsBatch);
        Assert.Equal(
            [(HttpMethod.Patch, $"incidents({caseId})"), (HttpMethod.Post, "CloseIncident")],
            batch.BatchOperations.Select(o => (o.Method, o.Path)));
        Assert.Equal([1, 2], batch.BatchOperations.Select(o => o.ContentId));

        // Both are parts of the one changeset the batch has.
        var changeset = Assert.Single(Regex.Matches(batch.Body!, "--(changeset_[0-9a-f]+)--"));
        var parts = batch.Body!.Split("--" + changeset.Groups[1].Value);
        Assert.Contains($"PATCH {fake.BaseUrl}/incidents({caseId})", parts[1]);
        Assert.Contains($"POST {fake.BaseUrl}/CloseIncident", parts[2]);

        var close = batch.BatchOperations[1].Payload!;
        Assert.Equal("Fixed by restart", (string?)close["IncidentResolution"]!["subject"]);
        Assert.Equal($"/incidents({caseId})", (string?)close["IncidentResolution"]!["incidentid@odata.bind"]);
        Assert.Equal(5, (int?)close["Status"]);
    }

    // The fake's changeset behaviour: an error set up for a Sales action fails its changeset, as for any operation.
    // Dataverse does the same (checked 2026-12-10:
    // ActionInBatchContractTests.AnUnboundActionThatFails_RollsBackTheUpdateBeforeItInTheChangeset).
    [Fact]
    public async Task ASalesActionThatFails_RollsBackTheUpdateBeforeIt()
    {
        var caseId = AccountId;
        var fake = new FakeDataverseTransport();
        fake.OnPatch("incidents(*)").RespondWithNoContent();
        fake.OnPost("CloseIncident").RespondWithError(HttpStatusCode.BadRequest, "0x80040216", "The case is already resolved");
        var client = fake.CreateClient();

        var result = await client.Batch()
            .Add(client.Entity<Incident>(caseId).Set(i => i.Title, "Printer offline").ToUpdateRequest())
            .Add(await new SalesClient(client).CloseIncident(caseId).ToRequestAsync(Ct))
            .ExecuteAsync(Ct);

        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        Assert.Equal(BatchOperationOutcome.Failed, result.Results[1].Outcome);
    }

    // The case #385 reports: an update and a Sales action made into one changeset, whose failure is thrown.
    [Fact]
    public async Task ASalesActionThatFails_InABatchSentWithExecuteOrThrowAsync_ThrowsItsDataverseException()
    {
        var caseId = AccountId;
        var fake = new FakeDataverseTransport();
        fake.OnPatch("incidents(*)").RespondWithNoContent();
        fake.OnPost("CloseIncident").RespondWithError(HttpStatusCode.BadRequest, "0x80040216", "The case is already resolved");
        var client = fake.CreateClient();

        var batch = client.Batch()
            .Add(client.Entity<Incident>(caseId).Set(i => i.Title, "Printer offline").ToUpdateRequest())
            .Add(await new SalesClient(client).CloseIncident(caseId).ToRequestAsync(Ct));

        var ex = await Assert.ThrowsAsync<DataverseException>(() => batch.ExecuteOrThrowAsync(Ct));

        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80040216", ex.ErrorCode);
        Assert.Contains("The case is already resolved", ex.Message);
        Assert.Single(fake.Requests);
    }

    // ────────── One operation's error (#374) ──────────

    // The case #374 reports: an update that must succeed, and an action in a later changeset whose failure is tolerable.
    [Fact]
    public async Task ATolerableFailureInALaterChangeset_IsReadFromItsError()
    {
        var caseId = AccountId;
        var fake = new FakeDataverseTransport();
        fake.OnPatch("incidents(*)").RespondWithNoContent();
        fake.OnPost("CloseIncident").RespondWithError(HttpStatusCode.BadRequest, "0x80040216", "The case is already resolved");
        var client = fake.CreateClient();

        var result = await client.Batch()
            .Add(client.Entity<Incident>(caseId).Set(i => i.Title, "Printer offline").ToUpdateRequest(), out var update)
            .NewChangeset()
            .Add(await new SalesClient(client).CloseIncident(caseId).ToRequestAsync(Ct), out var close)
            .ExecuteAsync(Ct);

        Assert.True(result[update].IsSuccess);
        Assert.Null(result[update].Error);

        Assert.Equal(BatchOperationOutcome.Failed, result[close].Outcome);
        var error = Assert.IsType<DataverseException>(result[close].Error);
        Assert.Equal(HttpStatusCode.BadRequest, error.StatusCode);
        Assert.Equal("0x80040216", error.ErrorCode);
        Assert.Equal("The case is already resolved (ErrorCode: 0x80040216)", error.Message);
        Assert.NotNull(error.ActivityId);

        Assert.Same(result[close].Error, Assert.Single(Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed).InnerExceptions));
    }

    [Fact]
    public async Task WithContinueOnError_EachChangesetsErrorIsItsOwn()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPatch("accounts(*)").RespondWithError(HttpStatusCode.PreconditionFailed, "0x80060882", "The version has changed");
        fake.OnPost("contacts").RespondWithCreated(ContactId);
        fake.OnPost("incidents").RespondWithError(HttpStatusCode.BadRequest, "0x80040237", "Duplicate case");
        var client = fake.CreateClient();

        var result = await client.Batch()
            .ContinueOnError()
            .Add(client.Entity<Account>(AccountId).Set(a => a.Name, "Contoso").ToUpdateRequest(), out var account)
            .NewChangeset()
            .AddCreate(new Contact { LastName = "Smith" }, out var contact)
            .NewChangeset()
            .AddCreate(new Incident { Title = "Printer" }, out var incident)
            .ExecuteAsync(Ct);

        var accountError = Assert.IsType<DataverseException>(result[account].Error);
        Assert.Equal(HttpStatusCode.PreconditionFailed, accountError.StatusCode);
        Assert.Equal("0x80060882", accountError.ErrorCode);

        Assert.Null(result[contact].Error);
        Assert.True(result[contact].IsSuccess);
        Assert.Equal(ContactId, result[contact].EntityId);

        var incidentError = Assert.IsType<DataverseException>(result[incident].Error);
        Assert.Equal("0x80040237", incidentError.ErrorCode);

        Assert.NotNull(accountError.ActivityId);
        Assert.NotNull(incidentError.ActivityId);
        Assert.NotEqual(accountError.ActivityId, incidentError.ActivityId);

        var ex = Assert.Throws<BatchOperationException>(result.ThrowIfAnyFailed);
        Assert.Equal(2, ex.InnerExceptions.Count);
        Assert.Same(accountError, ex.InnerExceptions[0]);
        Assert.Same(incidentError, ex.InnerExceptions[1]);
    }

    // Records the $batch response as the client receives it: its body, or the exception the transport threw.
    private sealed class Capture(IDataverseTransport inner) : IDataverseTransport
    {
        public string Body { get; private set; } = string.Empty;
        public DataverseException? Error { get; private set; }
        public string BaseUrl => inner.BaseUrl;

        public async Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            try
            {
                var response = await inner.SendAsync(request, ct);
                Body = await response.ReadStringAsync(ct);
                return response;
            }
            catch (DataverseException ex)
            {
                Error = ex;
                Body = ex.RawResponse;
                throw;
            }
        }
    }
}
