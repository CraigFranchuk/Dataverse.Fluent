using System.Net;
using System.Text.Json.Nodes;
using Dataverse.Fluent.IntegrationTests.Models;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse resolves a Content-ID reference ($n) for, beyond the PATCH $1 after a POST that
// BatchTests.Batch_AContentIdReferenceInAUrl_AddressesTheRecordCreatedEarlierInTheChangeset checks (#368).
// Checked 2026-12-10. Dataverse resolves:
// - A builder's update and delete at $n, after a builder's create.
// - A POST to a collection of the new record, $n/contact_customer_accounts.
// - A reference to a record created by an upsert (PATCH), not a POST.
// - An association at $n: POST $n/contact_customer_accounts/$ref, with the URL of an existing record or with
//   another reference ("@odata.id": "$2") in the body.
// - A bound action called at $n: POST $n/Microsoft.Dynamics.CRM.AddToQueue on a queue created just before.
// It does not resolve a reference in the body of an unbound action, as a record parameter's @odata.id: the action
// answers 404 "Resource not found for the segment '$1'" (0x80060888) and the changeset is rolled back.
// Each test deletes the records it creates; the fixture's own cleanup is the fallback.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class BatchReferenceContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public BatchReferenceContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static string Name(string label) => $"Reference contract {label} {Guid.NewGuid():N}";

    private static string Describe(BatchResult result)
        => string.Join(" | ", result.Results.Select(e => $"{e.ContentId}: {e.Outcome} {(int)e.StatusCode} {e.Body}"));

    // Deletes the records in the order given, so a child goes before its parent. A record that was never created (no
    // ID) is skipped, and one already gone is not an error. Not cancelled with the test: cleanup runs to the end.
    private async Task DeleteAsync(params (string EntitySet, Guid? Id)[] records)
    {
        foreach (var (entitySet, id) in records)
        {
            if (id is { } existing)
                await _fixture.Client.Batch().ContinueOnError().AddDelete(entitySet, existing).ExecuteAsync(CancellationToken.None);
        }
    }

    // The contacts whose parent is the account: created through its collection, they are not seen by the fixture.
    private async Task DeleteAccountWithContactsAsync(Guid? accountId)
    {
        if (accountId is not { } id)
            return;

        var contacts = await _fixture.Client.Transport.ExecuteRequestAsync(
            HttpMethod.Get, $"contacts?$select=contactid&$filter=_parentcustomerid_value eq {id}", ct: CancellationToken.None);
        await DeleteAsync([.. contacts["value"]!.AsArray().Select(c => ("contacts", (Guid?)Guid.Parse((string)c!["contactid"]!)))]);
        await DeleteAsync(("accounts", id));
    }

    [Fact]
    public async Task AnUpdateFromTheBuilder_AtAReference_WritesToTheRecordCreatedBefore()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? id = null;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<Account>().Set(a => a.Name, Name("update")).ToCreateRequest(), out var account)
                .Add(client.Entity<Account>().WithReference(account).Set(a => a.PhoneNumber, "555-0168").ToUpdateRequest())
                .ExecuteAsync(ct);
            id = result.Results[0].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            var read = await client.Entity<Account>(Assert.NotNull(id)).Select(a => a.PhoneNumber).RetrieveAsync(ct);
            Assert.Equal("555-0168", read!.PhoneNumber);
        }
        finally
        {
            await DeleteAsync(("accounts", id));
        }
    }

    [Fact]
    public async Task ADeleteFromTheBuilder_AtAReference_RemovesTheRecordCreatedBefore()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? id = null;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<Account>().Set(a => a.Name, Name("delete")).ToCreateRequest(), out var account)
                .Add(client.Entity<Account>().WithReference(account).ToDeleteRequest())
                .ExecuteAsync(ct);
            id = result.Results[0].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            var gone = await client.Batch().AddGet($"accounts({Assert.NotNull(id)})?$select=name").ExecuteAsync(ct);
            Assert.Equal(HttpStatusCode.NotFound, Assert.Single(gone.Results).StatusCode);
        }
        finally
        {
            await DeleteAsync(("accounts", id));
        }
    }

    [Fact]
    public async Task APostToACollectionOfAReference_CreatesARelatedRecord()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var lastName = Name("child")[..40];
        Guid? id = null;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<Account>().Set(a => a.Name, Name("parent")).ToCreateRequest(), out var account)
                .Add(new DataverseRequest(HttpMethod.Post, $"{account}/contact_customer_accounts")
                {
                    Payload = new JsonObject { ["lastname"] = lastName }
                })
                .ExecuteAsync(ct);
            id = result.Results[0].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            var children = await client.Transport.ExecuteRequestAsync(
                HttpMethod.Get, $"accounts({Assert.NotNull(id)})/contact_customer_accounts?$select=lastname", ct: ct);
            Assert.Equal(lastName, (string?)Assert.Single(children["value"]!.AsArray())!["lastname"]);
        }
        finally
        {
            await DeleteAccountWithContactsAsync(id);
        }
    }

    [Fact]
    public async Task AReferenceToARecordCreatedByAnUpsert_IsResolved()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var id = Guid.NewGuid();

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<Account>(id).Set(a => a.Name, Name("upsert")).ToUpsertRequest(UpsertConflictResolution.PreventUpdate), out var account)
                .Add(client.Entity<Account>().WithReference(account).Set(a => a.PhoneNumber, "555-0169").ToUpdateRequest())
                .ExecuteAsync(ct);

            Assert.True(result.AllSucceeded, Describe(result));
            var read = await client.Entity<Account>(id).Select(a => a.PhoneNumber).RetrieveAsync(ct);
            Assert.Equal("555-0169", read!.PhoneNumber);
        }
        finally
        {
            await DeleteAsync(("accounts", id));
        }
    }

    [Fact]
    public async Task AnAssociation_AtAReference_LinksAnExistingRecord()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null;
        var contactId = (await client.Entity<Contact>().Set(c => c.LastName, Name("linked")[..40]).CreateAsync(ct)).Id;

        try
        {
            // POST $1/contact_customer_accounts/$ref with the existing contact's URL.
            var result = await client.Batch()
                .Add(client.Entity<Account>().Set(a => a.Name, Name("associate")).ToCreateRequest(), out var account)
                .Add(new DataverseRequest(HttpMethod.Post, $"{account}/contact_customer_accounts/$ref")
                {
                    Payload = new JsonObject { ["@odata.id"] = $"{client.Transport.BaseUrl}/contacts({contactId})" }
                })
                .ExecuteAsync(ct);
            accountId = result.Results[0].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            var linked = await client.Transport.ExecuteRequestAsync(
                HttpMethod.Get, $"contacts({contactId})?$select=_parentcustomerid_value", ct: ct);
            Assert.Equal(accountId, Guid.Parse((string)linked["_parentcustomerid_value"]!));
        }
        finally
        {
            await DeleteAsync(("contacts", contactId), ("accounts", accountId));
        }
    }

    [Fact]
    public async Task AnAssociation_BetweenTwoReferences_LinksTheTwoNewRecords()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null, contactId = null;

        try
        {
            // POST $1/contact_customer_accounts/$ref with "@odata.id": "$2": a reference in the URL and in the body.
            var result = await client.Batch()
                .Add(client.Entity<Account>().Set(a => a.Name, Name("both")).ToCreateRequest(), out var account)
                .Add(client.Entity<Contact>().Set(c => c.LastName, Name("both")[..40]).ToCreateRequest(), out var contact)
                .Add(new DataverseRequest(HttpMethod.Post, $"{account}/contact_customer_accounts/$ref")
                {
                    Payload = new JsonObject { ["@odata.id"] = contact.Token }
                })
                .ExecuteAsync(ct);
            accountId = result.Results[0].EntityId;
            contactId = result.Results[1].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            var linked = await client.Transport.ExecuteRequestAsync(
                HttpMethod.Get, $"contacts({Assert.NotNull(contactId)})?$select=_parentcustomerid_value", ct: ct);
            Assert.Equal(accountId, Guid.Parse((string)linked["_parentcustomerid_value"]!));
        }
        finally
        {
            await DeleteAsync(("contacts", contactId), ("accounts", accountId));
        }
    }

    [Fact]
    public async Task ABoundAction_CalledAtAReference_RunsOnTheRecordCreatedBefore()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? queueId = null;
        var taskId = (await client.Transport.ExecuteRequestAsync(HttpMethod.Post, "tasks",
            new JsonObject { ["subject"] = Name("queued") }, new Dictionary<string, string> { ["Prefer"] = "return=representation" }, ct))
            ["activityid"]!.GetValue<Guid>();

        try
        {
            // POST $1/Microsoft.Dynamics.CRM.AddToQueue: the queue the action is bound to is created just before it.
            var result = await client.Batch()
                .Add(new DataverseRequest(HttpMethod.Post, "queues") { Payload = new JsonObject { ["name"] = Name("queue") } }, out var queue)
                .Add(new DataverseRequest(HttpMethod.Post, $"{queue}/Microsoft.Dynamics.CRM.AddToQueue")
                {
                    Payload = new JsonObject
                    {
                        ["Target"] = new JsonObject { ["@odata.type"] = "Microsoft.Dynamics.CRM.task", ["activityid"] = taskId }
                    }
                })
                .ExecuteAsync(ct);
            queueId = result.Results[0].EntityId;

            Assert.True(result.AllSucceeded, Describe(result));
            var itemId = JsonNode.Parse(result.Results[1].Body)!["QueueItemId"]!.GetValue<Guid>();
            var item = await client.Transport.ExecuteRequestAsync(HttpMethod.Get, $"queueitems({itemId})?$select=_queueid_value", ct: ct);
            Assert.Equal(queueId, Guid.Parse((string)item["_queueid_value"]!));
        }
        finally
        {
            // The task first: deleting it removes its queue item, and a queue holding an item cannot be deleted.
            await DeleteAsync(("tasks", taskId), ("queues", queueId));
        }
    }

    [Fact]
    public async Task AnUnboundActionsRecordParameter_CannotBeAReference()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? id = null;

        try
        {
            var result = await client.Batch()
                .Add(client.Entity<Account>().Set(a => a.Name, Name("action")).ToCreateRequest(), out var account)
                .Add(new DataverseRequest(HttpMethod.Post, "GenerateSharedLink")
                {
                    Payload = new JsonObject
                    {
                        ["Target"] = new JsonObject { ["@odata.id"] = account.Token },
                        ["SharedRights"] = "ReadAccess"
                    }
                })
                .ExecuteAsync(ct);
            id = result.Results[0].EntityId;

            // The reference is read as a URL segment and not found, and the create is rolled back with the changeset.
            Assert.Equal(HttpStatusCode.NotFound, result.Results[1].StatusCode);
            Assert.Contains("0x80060888", result.Results[1].Body);
            Assert.Contains("'$1'", result.Results[1].Body);
            Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        }
        finally
        {
            await DeleteAsync(("accounts", id));
        }
    }
}
