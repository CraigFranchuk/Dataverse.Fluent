using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

public class BulkBuilderTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    // ────────── CreateMultiple ──────────

    [Fact]
    public async Task Create_PostsCreateMultiple_WithTypedTargets()
    {
        var transport = new FakeTransport();
        var contactId = Guid.NewGuid();

        var result = await new DataverseClient(transport).Bulk<BulkAccount>().CreateAsync(
        [
            new BulkAccount { Name = "One", Revenue = 10m, PrimaryContactId = contactId },
            new BulkAccount { Name = "Two" }
        ], TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("accounts/Microsoft.Dynamics.CRM.CreateMultiple", request.Url);

        var targets = Targets(request);
        Assert.Equal(2, targets.Count);
        Assert.Equal("Microsoft.Dynamics.CRM.account", (string?)targets[0]["@odata.type"]);
        Assert.Equal("@odata.type", targets[0].First().Key);
        Assert.Equal("One", (string?)targets[0]["name"]);
        Assert.Equal(10m, (decimal?)targets[0]["revenue"]);
        Assert.Equal($"/contacts({contactId})", (string?)targets[0]["primarycontactid@odata.bind"]);
        // Null properties are left out; read-only ones are never written.
        Assert.False(targets[1].ContainsKey("revenue"));
        Assert.False(targets[0].ContainsKey("accountid"));
        Assert.False(targets[0].ContainsKey("createdon"));

        Assert.True(result.AllSucceeded);
        Assert.Equal(transport.CreatedIds, result.Ids);
    }

    [Fact]
    public async Task Create_SplitsTheRecordsIntoChunks_AndReturnsIdsInInputOrder()
    {
        var transport = new FakeTransport();

        var result = await new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(2)
            .CreateAsync(Accounts(5), TestContext.Current.CancellationToken);

        Assert.Equal([2, 2, 1], transport.Requests.Select(r => Targets(r).Count));
        Assert.Equal(["Account 0", "Account 1"], Targets(transport.Requests[0]).Select(t => (string?)t["name"]));
        Assert.Equal(["Account 4"], Targets(transport.Requests[2]).Select(t => (string?)t["name"]));

        Assert.Equal([0, 2, 4], result.Chunks.Select(c => c.StartIndex));
        Assert.Equal([2, 2, 1], result.Chunks.Select(c => c.Count));
        Assert.Equal(5, result.SucceededCount);
        Assert.Equal(transport.CreatedIds, result.Ids);
        Assert.Equal(transport.CreatedIds.Take(2), result.Chunks[0].Ids);
    }

    [Fact]
    public async Task NoRecords_SendsNothing()
    {
        var transport = new FakeTransport();

        var result = await new DataverseClient(transport).Bulk<BulkAccount>().CreateAsync([], TestContext.Current.CancellationToken);

        Assert.Empty(transport.Requests);
        Assert.Empty(result.Chunks);
        Assert.True(result.AllSucceeded);
        result.ThrowIfAnyFailed();
    }

    [Fact]
    public async Task ExplicitNames_OverrideTheMappedOnes()
    {
        var transport = new FakeTransport();

        await new DataverseClient(transport).Bulk<BulkAccount>("new_records", "new_record")
            .CreateAsync([new BulkAccount { Name = "x" }], TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("new_records/Microsoft.Dynamics.CRM.CreateMultiple", request.Url);
        Assert.Equal("Microsoft.Dynamics.CRM.new_record", (string?)Targets(request)[0]["@odata.type"]);
    }

    // ────────── UpdateMultiple ──────────

    [Fact]
    public async Task Update_PostsUpdateMultiple_WithThePrimaryKeyInEachTarget()
    {
        var transport = new FakeTransport();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var result = await new DataverseClient(transport).Bulk<BulkAccount>().UpdateAsync(
        [
            new BulkAccount { AccountId = first, Revenue = 5m },
            new BulkAccount { AccountId = second, Name = "Renamed" }
        ], a => a.AccountId, TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("accounts/Microsoft.Dynamics.CRM.UpdateMultiple", request.Url);
        var targets = Targets(request);
        // The key is written although it is read-only for create, and only the set columns are sent.
        Assert.Equal(first, (Guid?)targets[0]["accountid"]);
        Assert.Equal(5m, (decimal?)targets[0]["revenue"]);
        Assert.False(targets[0].ContainsKey("name"));
        Assert.Equal(second, (Guid?)targets[1]["accountid"]);
        Assert.Equal("Microsoft.Dynamics.CRM.account", (string?)targets[1]["@odata.type"]);

        Assert.True(result.AllSucceeded);
        Assert.Empty(result.Ids);
    }

    [Fact]
    public async Task Update_LeavesOutCreateOnlyColumns_AsSetFromDoes()
    {
        // A create-only column such as statecode must not overwrite an existing record.
        var transport = new FakeTransport();

        await new DataverseClient(transport).Bulk<BulkAccount>().UpdateAsync(
            [new BulkAccount { AccountId = Guid.NewGuid(), Name = "x", StateCode = 1 }],
            a => a.AccountId, TestContext.Current.CancellationToken);

        var target = Targets(Assert.Single(transport.Requests))[0];
        Assert.False(target.ContainsKey("statecode"));
        Assert.False(target.ContainsKey("createdon"));
        Assert.Equal("x", (string?)target["name"]);
    }

    [Fact]
    public async Task Update_AcceptsANullablePrimaryKeyProperty()
    {
        var transport = new FakeTransport();
        var id = Guid.NewGuid();

        await new DataverseClient(transport).Bulk<NullableKeyRecord>()
            .UpdateAsync([new NullableKeyRecord { Id = id, Name = "x" }], r => r.Id, TestContext.Current.CancellationToken);

        Assert.Equal(id, (Guid?)Targets(Assert.Single(transport.Requests))[0]["new_recordid"]);
    }

    [Fact]
    public async Task Update_ARecordWithoutAKey_IsRejectedBeforeAnythingIsSent()
    {
        var transport = new FakeTransport();
        var builder = new DataverseClient(transport).Bulk<BulkAccount>();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => builder.UpdateAsync(
            [new BulkAccount { AccountId = Guid.NewGuid() }, new BulkAccount { Name = "no id" }],
            a => a.AccountId, TestContext.Current.CancellationToken));

        Assert.Contains("index 1", ex.Message);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Update_DuplicateKeys_AreRejected()
    {
        // UpdateMultiple silently applies only the first record with a given key.
        var transport = new FakeTransport();
        var id = Guid.NewGuid();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(1)
            .UpdateAsync([new BulkAccount { AccountId = id }, new BulkAccount { AccountId = Guid.NewGuid() }, new BulkAccount { AccountId = id }],
                a => a.AccountId, TestContext.Current.CancellationToken));

        Assert.Contains("index 0 and 2", ex.Message);
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Update_AKeySelectorThatIsNotAProperty_IsRejected()
    {
        var builder = new DataverseClient(new FakeTransport()).Bulk<BulkAccount>();

        await Assert.ThrowsAsync<ArgumentException>(() =>
            builder.UpdateAsync([new BulkAccount()], a => Guid.NewGuid(), TestContext.Current.CancellationToken));
    }

    // ────────── UpsertMultiple ──────────

    [Fact]
    public async Task Upsert_ByPrimaryKey_SendsTheKey_AndSkipsCreateOnlyColumns()
    {
        var transport = new FakeTransport();
        var id = Guid.NewGuid();

        await new DataverseClient(transport).Bulk<BulkAccount>()
            .UpsertAsync([new BulkAccount { AccountId = id, Name = "x", StateCode = 0 }], a => a.AccountId, TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("accounts/Microsoft.Dynamics.CRM.UpsertMultiple", request.Url);
        var target = Targets(request)[0];
        Assert.Equal(id, (Guid?)target["accountid"]);
        // statecode is read-only for create, so an upsert, which may update, must not send its default.
        Assert.False(target.ContainsKey("statecode"));
    }

    [Fact]
    public async Task Upsert_ByAlternateKey_SendsTheKeyAsOdataId()
    {
        var transport = new FakeTransport();

        await new DataverseClient(transport).Bulk<BulkAccount>().UpsertByAlternateKeyAsync(
        [
            new BulkAccount { AccountNumber = "ACC-001", Name = "One" },
            new BulkAccount { AccountNumber = "O'Brien & Co", Name = "Two" }
        ], a => a.AccountNumber, TestContext.Current.CancellationToken);

        var targets = Targets(Assert.Single(transport.Requests));
        Assert.Equal("accounts(accountnumber='ACC-001')", (string?)targets[0]["@odata.id"]);
        Assert.Equal("accounts(accountnumber='O''Brien%20%26%20Co')", (string?)targets[1]["@odata.id"]);
        Assert.Equal("Two", (string?)targets[1]["name"]);
        Assert.False(targets[0].ContainsKey("accountid"));
    }

    [Fact]
    public async Task Upsert_ByAlternateKey_SendsTheKeyInOdataIdOnly_NotAsAColumn()
    {
        // Dataverse fails the request when a record to create carries its key in both places (checked live, #163).
        var transport = new FakeTransport();

        await new DataverseClient(transport).Bulk<BulkAccount>().UpsertByAlternateKeyAsync(
            [new BulkAccount { AccountNumber = "ACC-001", Name = "One", Revenue = 5m }],
            a => new { a.AccountNumber, a.Revenue }, TestContext.Current.CancellationToken);

        var target = Assert.Single(Targets(Assert.Single(transport.Requests)));
        Assert.Equal("accounts(accountnumber='ACC-001',revenue=5)", (string?)target["@odata.id"]);
        Assert.Equal(["@odata.type", "name", "@odata.id"], target.Select(p => p.Key));
    }

    [Fact]
    public async Task Upsert_ByCompositeAlternateKey_FormatsEveryColumn()
    {
        var transport = new FakeTransport();

        await new DataverseClient(transport).Bulk<BulkAccount>().UpsertByAlternateKeyAsync(
            [new BulkAccount { AccountNumber = "ACC-1", Revenue = 7m, Name = "x" }],
            a => new { a.AccountNumber, a.Revenue }, TestContext.Current.CancellationToken);

        Assert.Equal("accounts(accountnumber='ACC-1',revenue=7)", (string?)Targets(Assert.Single(transport.Requests))[0]["@odata.id"]);
    }

    [Fact]
    public async Task Upsert_ByAlternateKey_KeysDifferingOnlyInCase_AreDuplicates()
    {
        // Dataverse compares key values case-insensitively, so it would reject the request.
        var transport = new FakeTransport();

        await Assert.ThrowsAsync<ArgumentException>(() => new DataverseClient(transport).Bulk<BulkAccount>().UpsertByAlternateKeyAsync(
            [new BulkAccount { AccountNumber = "acc-1" }, new BulkAccount { AccountNumber = "ACC-1" }],
            a => a.AccountNumber, TestContext.Current.CancellationToken));

        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task Upsert_ByAlternateKey_ANullKey_IsRejected()
    {
        var builder = new DataverseClient(new FakeTransport()).Bulk<BulkAccount>();

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => builder.UpsertByAlternateKeyAsync(
            [new BulkAccount { Name = "no key" }], a => a.AccountNumber, TestContext.Current.CancellationToken));

        Assert.Contains("accountnumber", ex.Message);
    }

    // ────────── Failures ──────────

    [Fact]
    public async Task AFailedChunk_StopsTheRemainingChunks_ByDefault()
    {
        var transport = new FakeTransport { FailOnRequest = 2 };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(2)
            .CreateAsync(Accounts(7), TestContext.Current.CancellationToken);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(
            [BulkChunkStatus.Succeeded, BulkChunkStatus.Failed, BulkChunkStatus.NotSent, BulkChunkStatus.NotSent],
            result.Chunks.Select(c => c.Status));
        Assert.False(result.AllSucceeded);
        Assert.Equal(2, result.SucceededCount);
        Assert.Equal(2, result.Ids.Count);
        var failure = Assert.Single(result.Failures);
        Assert.Equal(2, failure.StartIndex);
        Assert.IsType<DataverseException>(failure.Error);
        Assert.Empty(failure.Ids);
    }

    [Fact]
    public async Task ContinueOnError_SendsEveryChunk()
    {
        var transport = new FakeTransport { FailOnRequest = 2 };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(2)
            .ContinueOnError()
            .CreateAsync(Accounts(7), TestContext.Current.CancellationToken);

        Assert.Equal(4, transport.Requests.Count);
        Assert.Equal(
            [BulkChunkStatus.Succeeded, BulkChunkStatus.Failed, BulkChunkStatus.Succeeded, BulkChunkStatus.Succeeded],
            result.Chunks.Select(c => c.Status));
        Assert.Equal(5, result.SucceededCount);
    }

    [Fact]
    public async Task ThrowIfAnyFailed_ReportsTheFailedAndUnsentRecords()
    {
        var transport = new FakeTransport { FailOnRequest = 1 };
        var result = await new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(3)
            .CreateAsync(Accounts(7), TestContext.Current.CancellationToken);

        var ex = Assert.Throws<BulkOperationException>(result.ThrowIfAnyFailed);

        Assert.Same(result, ex.Result);
        Assert.IsType<DataverseException>(Assert.Single(ex.InnerExceptions));
        Assert.StartsWith("7 of 7 records were not written: 1 chunk(s) failed and 2 chunk(s) were not sent.", ex.Message);
        Assert.Contains("records 0 to 2", ex.Message);
    }

    // ────────── Parallelism ──────────

    [Fact]
    public async Task MaxDegreeOfParallelism_SendsChunksConcurrently_UpToTheLimit()
    {
        var transport = new FakeTransport { Delay = TimeSpan.FromMilliseconds(30) };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(1)
            .MaxDegreeOfParallelism(3)
            .CreateAsync(Accounts(9), TestContext.Current.CancellationToken);

        Assert.True(result.AllSucceeded);
        Assert.Equal(9, transport.Requests.Count);
        Assert.Equal(3, transport.MaxConcurrency);
        // Results stay in input order whatever order the chunks complete in.
        Assert.Equal(Enumerable.Range(0, 9), result.Chunks.Select(c => c.StartIndex));
        Assert.Equal(9, result.Ids.Distinct().Count());
    }

    [Fact]
    public async Task AFailure_WithChunksInParallel_StopsNewChunks_AndReportsEveryChunk()
    {
        // The chunk in flight beside the failing one completes; which later chunks were already sent depends on
        // timing, so the test holds what must be true whatever the order.
        var transport = new FakeTransport { FailOnRequest = 1, Delay = TimeSpan.FromMilliseconds(30) };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>().ChunkSize(1).MaxDegreeOfParallelism(2)
            .CreateAsync(Accounts(8), TestContext.Current.CancellationToken);

        Assert.Equal(8, result.Chunks.Count);
        Assert.Equal(Enumerable.Range(0, 8), result.Chunks.Select(c => c.StartIndex));
        Assert.Single(result.Failures);
        var sent = transport.Requests.Count;
        Assert.InRange(sent, 2, 7);
        Assert.Equal(sent - 1, result.Chunks.Count(c => c.Status == BulkChunkStatus.Succeeded));
        Assert.Equal(8 - sent, result.Chunks.Count(c => c.Status == BulkChunkStatus.NotSent));
        Assert.Equal(sent - 1, result.Ids.Count);
        Assert.Equal(transport.CreatedIds.Order(), result.Ids.Order());
    }

    [Fact]
    public async Task AFailure_WithChunksInParallel_AndContinueOnError_SendsEveryChunk()
    {
        var transport = new FakeTransport { FailOnRequest = 2, Delay = TimeSpan.FromMilliseconds(10) };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>().ChunkSize(1).MaxDegreeOfParallelism(3).ContinueOnError()
            .CreateAsync(Accounts(8), TestContext.Current.CancellationToken);

        Assert.Equal(8, transport.Requests.Count);
        Assert.Single(result.Failures);
        Assert.Equal(7, result.Chunks.Count(c => c.Status == BulkChunkStatus.Succeeded));
        Assert.DoesNotContain(result.Chunks, c => c.Status == BulkChunkStatus.NotSent);
    }

    [Fact]
    public async Task ByDefault_ChunksAreSentOneAtATime()
    {
        var transport = new FakeTransport { Delay = TimeSpan.FromMilliseconds(5) };

        await new DataverseClient(transport).Bulk<BulkAccount>().ChunkSize(1).CreateAsync(Accounts(4), TestContext.Current.CancellationToken);

        Assert.Equal(1, transport.MaxConcurrency);
    }

    [Fact]
    public async Task Cancellation_Throws_WithTheChunksAlreadyWritten()
    {
        // The second chunk completes although the token is cancelled during it; the third is never sent.
        using var cts = new CancellationTokenSource();
        var transport = new FakeTransport { OnSend = count => { if (count == 2) cts.Cancel(); } };

        var ex = await Assert.ThrowsAsync<BulkOperationCanceledException>(() => new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(1)
            .CreateAsync(Accounts(5), cts.Token));

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal(cts.Token, ex.CancellationToken);
        Assert.Equal(
            [BulkChunkStatus.Succeeded, BulkChunkStatus.Succeeded, BulkChunkStatus.NotSent, BulkChunkStatus.NotSent, BulkChunkStatus.NotSent],
            ex.Result.Chunks.Select(c => c.Status));
        Assert.Equal(transport.CreatedIds, ex.Result.Ids);
        Assert.StartsWith("The bulk operation was canceled after 2 of 5 records were written.", ex.Message);
    }

    [Fact]
    public async Task Cancellation_OfAChunkInFlight_ReportsItAsFailedWithAnUnknownOutcome()
    {
        using var cts = new CancellationTokenSource();
        var transport = new FakeTransport { OnSend = count => { if (count == 2) { cts.Cancel(); cts.Token.ThrowIfCancellationRequested(); } } };

        // ContinueOnError does not keep a cancelled operation going.
        var ex = await Assert.ThrowsAsync<BulkOperationCanceledException>(() => new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(1)
            .ContinueOnError()
            .CreateAsync(Accounts(4), cts.Token));

        Assert.Equal(
            [BulkChunkStatus.Succeeded, BulkChunkStatus.Failed, BulkChunkStatus.NotSent, BulkChunkStatus.NotSent],
            ex.Result.Chunks.Select(c => c.Status));
        Assert.IsAssignableFrom<OperationCanceledException>(ex.Result.Chunks[1].Error);
        Assert.Single(ex.Result.Ids);
        Assert.Contains("1 more were in a request that was in flight", ex.Message);
    }

    [Fact]
    public async Task Cancellation_InParallel_KeepsEveryChunkThatCompleted()
    {
        using var cts = new CancellationTokenSource();
        var transport = new FakeTransport { Delay = TimeSpan.FromMilliseconds(20), OnSend = count => { if (count == 3) cts.Cancel(); } };

        var ex = await Assert.ThrowsAsync<BulkOperationCanceledException>(() => new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(1)
            .MaxDegreeOfParallelism(3)
            .CreateAsync(Accounts(9), cts.Token));

        // Every request that was sent completed, and is in the result with its IDs.
        Assert.Equal(transport.Requests.Count, ex.Result.Chunks.Count(c => c.IsSuccess));
        Assert.Equal(transport.CreatedIds.Order(), ex.Result.Ids.Order());
        Assert.Equal(9, ex.Result.Chunks.Count);
        Assert.DoesNotContain(ex.Result.Chunks, c => c.Status == BulkChunkStatus.Failed);
    }

    [Fact]
    public async Task ATokenCancelledBeforeTheCall_SendsNothing()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var transport = new FakeTransport();

        var ex = await Assert.ThrowsAsync<BulkOperationCanceledException>(() => new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(2)
            .CreateAsync(Accounts(3), cts.Token));

        Assert.Empty(transport.Requests);
        Assert.All(ex.Result.Chunks, c => Assert.Equal(BulkChunkStatus.NotSent, c.Status));
    }

    [Fact]
    public async Task ATransportThatThrowsOperationCanceledWithoutTheToken_IsAFailedChunk_NotACancellation()
    {
        // A timeout surfaces as TaskCanceledException although the caller's token was not cancelled.
        var transport = new FakeTransport { OnSend = count => { if (count == 2) throw new TaskCanceledException("timeout"); } };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>()
            .ChunkSize(1)
            .CreateAsync(Accounts(3), TestContext.Current.CancellationToken);

        Assert.Equal([BulkChunkStatus.Succeeded, BulkChunkStatus.Failed, BulkChunkStatus.NotSent], result.Chunks.Select(c => c.Status));
    }

    // ────────── Composition ──────────

    [Fact]
    public async Task RequestOptions_ApplyToEveryChunk()
    {
        var transport = new FakeTransport();

        await new DataverseClient(transport)
            .WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync)
            .Bulk<BulkAccount>()
            .ChunkSize(2)
            .CreateAsync(Accounts(3), TestContext.Current.CancellationToken);

        Assert.Equal(2, transport.Requests.Count);
        Assert.All(transport.Requests, r => Assert.Equal("CustomSync", r.Headers["MSCRM.BypassBusinessLogicExecution"]));
    }

    [Fact]
    public async Task RequestOptions_ApplyToEveryChunk_SentInParallel()
    {
        // Each chunk is a copy of its request with the headers added, so chunks in flight at once do not share one.
        var transport = new FakeTransport { Delay = TimeSpan.FromMilliseconds(20) };
        var userId = Guid.NewGuid();

        var result = await new DataverseClient(transport)
            .WithOptions(o => { o.BypassBusinessLogic = BusinessLogicBypass.CustomSync; o.CallerObjectId = userId; })
            .Bulk<BulkAccount>()
            .ChunkSize(1)
            .MaxDegreeOfParallelism(4)
            .CreateAsync(Accounts(12), TestContext.Current.CancellationToken);

        Assert.True(transport.MaxConcurrency > 1, $"Expected chunks in flight at once; the most was {transport.MaxConcurrency}.");
        Assert.Equal(12, transport.Requests.Count);
        Assert.Equal(12, result.Ids.Count);
        Assert.All(transport.Requests, r =>
        {
            Assert.Equal("CustomSync", r.Headers["MSCRM.BypassBusinessLogicExecution"]);
            Assert.Equal(userId.ToString(), r.Headers["CallerObjectId"]);
        });
        Assert.Equal(12, transport.Requests.Select(r => r.Headers).Distinct().Count());
    }

    [Fact]
    public async Task OverHttp_TheRequestIsJson_AndTheIdsAreRead()
    {
        var handler = new TestHttpMessageHandler();
        var id = Guid.NewGuid();
        handler.AddJsonResponse(_ => true, new { Ids = new[] { id } });
        using var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));

        var result = await client.Bulk<BulkAccount>().CreateAsync([new BulkAccount { Name = "x" }], TestContext.Current.CancellationToken);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal($"{BaseUrl}/accounts/Microsoft.Dynamics.CRM.CreateMultiple", sent.Uri.AbsoluteUri);
        Assert.Equal("Microsoft.Dynamics.CRM.account", sent.Json.GetProperty("Targets")[0].GetProperty("@odata.type").GetString());
        Assert.Equal([id], result.Ids);
    }

    [Theory]
    [InlineData("Create")]
    [InlineData("Update")]
    [InlineData("Upsert")]
    [InlineData("UpsertByAlternateKey")]
    public async Task OverHttp_EachChunkSendsTheSameJson_AsWhenTheRecordsWereHeldAsTrees(string operation)
    {
        // The records are held as UTF-8 until their chunk is sent (#329). The body is the JSON that was sent before:
        // properties in the same order, numbers with their own text, text escaped by the same encoder.
        var handler = new TestHttpMessageHandler();
        for (var i = 0; i < 2; i++)
            handler.AddJsonResponse(_ => true, new { Ids = new[] { Guid.NewGuid() } });
        using var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));
        var contactId = Guid.Parse("c0000000-0000-0000-0000-000000000001");
        var ids = new[] { Guid.Parse("a0000000-0000-0000-0000-000000000001"), Guid.Parse("a0000000-0000-0000-0000-000000000002") };
        List<BulkAccount> records =
        [
            new() { AccountId = ids[0], Name = "Café <b> \"one\"", AccountNumber = "A-1", Revenue = 10.50m, PrimaryContactId = contactId },
            new() { AccountId = ids[1], Name = "Two", AccountNumber = "A 2", Revenue = 1000m },
        ];
        var builder = client.Bulk<BulkAccount>().ChunkSize(1);
        var ct = TestContext.Current.CancellationToken;

        var result = operation switch
        {
            "Create" => await builder.CreateAsync(records, ct),
            "Update" => await builder.UpdateAsync(records, a => a.AccountId, ct),
            "Upsert" => await builder.UpsertAsync(records, a => a.AccountId, ct),
            _ => await builder.UpsertByAlternateKeyAsync(records, a => a.AccountNumber, ct),
        };

        const string Type = "\"@odata.type\":\"Microsoft.Dynamics.CRM.account\"";
        string[] expected = operation switch
        {
            "Create" =>
            [
                $$"""{"Targets":[{{{Type}},"name":"Café <b> \"one\"","accountnumber":"A-1","revenue":10.50,"primarycontactid@odata.bind":"/contacts({{contactId}})"}]}""",
                $$"""{"Targets":[{{{Type}},"name":"Two","accountnumber":"A 2","revenue":1000}]}""",
            ],
            "UpsertByAlternateKey" =>
            [
                $$"""{"Targets":[{{{Type}},"name":"Café <b> \"one\"","revenue":10.50,"primarycontactid@odata.bind":"/contacts({{contactId}})","@odata.id":"accounts(accountnumber='A-1')"}]}""",
                $$"""{"Targets":[{{{Type}},"name":"Two","revenue":1000,"@odata.id":"accounts(accountnumber='A%202')"}]}""",
            ],
            _ =>
            [
                $$"""{"Targets":[{{{Type}},"name":"Café <b> \"one\"","accountnumber":"A-1","revenue":10.50,"primarycontactid@odata.bind":"/contacts({{contactId}})","accountid":"{{ids[0]}}"}]}""",
                $$"""{"Targets":[{{{Type}},"name":"Two","accountnumber":"A 2","revenue":1000,"accountid":"{{ids[1]}}"}]}""",
            ],
        };
        Assert.True(result.AllSucceeded);
        Assert.Equal(expected, handler.Requests.Select(r => r.Body));
        Assert.All(handler.Requests, r => Assert.Equal("application/json; charset=utf-8", r.Header("Content-Type")));
    }

    // ────────── Serialization and ID count (#162) ──────────

    [Fact]
    public async Task ARecordInALaterChunkThatCannotBeSerialized_SendsNothing_AndLeavesTheBuilderUsable()
    {
        // Serialized per chunk, the third record failed chunk 1 after chunk 0 had been written.
        var transport = new FakeTransport();
        var builder = new DataverseClient(transport).Bulk<ThrowingRecord>().ChunkSize(2);
        var records = Enumerable.Range(0, 4).Select(i => new ThrowingRecord { Name = $"r{i}", Throw = i == 2 }).ToList();

        var ex = Assert.Throws<ArgumentException>(() => { _ = builder.CreateAsync(records, TestContext.Current.CancellationToken); });

        Assert.Contains("index 2", ex.Message);
        Assert.NotNull(ex.InnerException);
        Assert.Empty(transport.Requests);

        records[2].Throw = false;
        var result = await builder.CreateAsync(records, TestContext.Current.CancellationToken);
        Assert.True(result.AllSucceeded);
        Assert.Equal(2, transport.Requests.Count);
    }

    [Fact]
    public void ARecordThatCannotBeSerialized_IsRejectedByEveryOperation()
    {
        var transport = new FakeTransport();
        var records = new List<ThrowingRecord> { new() { Id = Guid.NewGuid(), Name = "a", Throw = true } };
        var ct = TestContext.Current.CancellationToken;

        Assert.Throws<ArgumentException>(() => { _ = Builder().UpdateAsync(records, r => r.Id, ct); });
        Assert.Throws<ArgumentException>(() => { _ = Builder().UpsertAsync(records, r => r.Id, ct); });
        Assert.Throws<ArgumentException>(() => { _ = Builder().UpsertByAlternateKeyAsync(records, r => r.Name, ct); });
        Assert.Empty(transport.Requests);

        Dataverse.Fluent.Builders.BulkBuilder<ThrowingRecord> Builder() => new DataverseClient(transport).Bulk<ThrowingRecord>();
    }

    [Theory]
    [InlineData(1)]
    [InlineData(4)]
    [InlineData(null)]
    public async Task Create_AResponseWithTheWrongNumberOfIds_IsAFailedChunk(int? idsReturned)
    {
        // Three records and one ID was AllSucceeded with Ids.Count 1, which breaks "Ids[i] is record i".
        var transport = new FakeTransport { IdsReturned = idsReturned ?? -1 };

        var result = await new DataverseClient(transport).Bulk<BulkAccount>().ChunkSize(3)
            .CreateAsync(Accounts(6), TestContext.Current.CancellationToken);

        Assert.False(result.AllSucceeded);
        Assert.Empty(result.Ids);
        Assert.Single(transport.Requests); // the failure stops the next chunk, as any other does
        var failure = Assert.Single(result.Failures);
        var error = Assert.IsType<InvalidOperationException>(failure.Error);
        Assert.Contains($"returned {idsReturned ?? 0} ID(s) for the 3 record(s) at index 0 to 2", error.Message);
        Assert.Contains("may have been written", error.Message);
        Assert.Equal(BulkChunkStatus.NotSent, result.Chunks[1].Status);
    }

    // ────────── Builder rules ──────────

    [Fact]
    public async Task TheBuilder_IsSingleUse()
    {
        var builder = new DataverseClient(new FakeTransport()).Bulk<BulkAccount>();
        await builder.CreateAsync([new BulkAccount { Name = "x" }], TestContext.Current.CancellationToken);

        Assert.Throws<InvalidOperationException>(() => { _ = builder.CreateAsync([new BulkAccount { Name = "y" }], TestContext.Current.CancellationToken); });
    }

    [Fact]
    public void InvalidSettings_AreRejected()
    {
        var builder = new DataverseClient(new FakeTransport()).Bulk<BulkAccount>();

        Assert.Throws<ArgumentOutOfRangeException>(() => builder.ChunkSize(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => builder.MaxDegreeOfParallelism(0));
        Assert.Throws<ArgumentException>(() => new DataverseClient(new FakeTransport()).Bulk<BulkAccount>(" "));
    }

    [Fact]
    public async Task NullRecords_AreRejected()
    {
        var builder = new DataverseClient(new FakeTransport()).Bulk<BulkAccount>();

        await Assert.ThrowsAsync<ArgumentNullException>(() => builder.CreateAsync(null!, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<ArgumentException>(() => new DataverseClient(new FakeTransport()).Bulk<BulkAccount>()
            .CreateAsync([new BulkAccount(), null!], TestContext.Current.CancellationToken));
    }

    // ────────── Helpers ──────────

    private static List<BulkAccount> Accounts(int count)
        => [.. Enumerable.Range(0, count).Select(i => new BulkAccount { Name = $"Account {i}" })];

    private static List<JsonObject> Targets(DataverseRequest request)
        => [.. request.Payload!["Targets"]!.AsArray().Select(t => t!.AsObject())];

    [DataverseEntity("account", "accounts")]
    private sealed class BulkAccount
    {
        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("accountnumber")]
        public string? AccountNumber { get; set; }

        [JsonPropertyName("revenue")]
        public decimal? Revenue { get; set; }

        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("statecode")]
        public int? StateCode { get; set; }

        [DataverseReadOnly]
        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; } = DateTime.UtcNow;

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }
    }

    [DataverseEntity("new_record", "new_records")]
    private sealed class NullableKeyRecord
    {
        [JsonPropertyName("new_recordid")]
        public Guid? Id { get; set; }

        [JsonPropertyName("new_name")]
        public string? Name { get; set; }
    }

    [DataverseEntity("new_record", "new_records")]
    private sealed class ThrowingRecord
    {
        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("new_recordid")]
        public Guid? Id { get; set; }

        [JsonPropertyName("new_name")]
        public string? Name { get; set; }

        [JsonIgnore]
        public bool Throw { get; set; }

        [JsonPropertyName("new_code")]
        public string? Code => Throw ? throw new NotSupportedException("no code") : null;
    }

    // Answers CreateMultiple with new IDs, and other messages with 204. Optionally fails the Nth request (1-based),
    // delays each response, and records the highest number of requests in flight at once.
    private sealed class FakeTransport : IDataverseTransport
    {
        private readonly Lock _lock = new();
        private int _inFlight;

        public string BaseUrl => BulkBuilderTests.BaseUrl;
        public List<DataverseRequest> Requests { get; } = [];
        public List<Guid> CreatedIds { get; } = [];
        public int? FailOnRequest { get; init; }
        public TimeSpan Delay { get; init; }
        public Action<int>? OnSend { get; init; }

        // The number of IDs a CreateMultiple response holds instead of one per record; -1 leaves Ids out.
        public int? IdsReturned { get; init; }
        public int MaxConcurrency { get; private set; }

        public async Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            int number;
            lock (_lock)
            {
                Requests.Add(request);
                number = Requests.Count;
                MaxConcurrency = Math.Max(MaxConcurrency, ++_inFlight);
            }

            try
            {
                OnSend?.Invoke(number);
                if (Delay > TimeSpan.Zero)
                    await Task.Delay(Delay, CancellationToken.None);

                if (number == FailOnRequest)
                    throw DataverseException.FromErrorContent(
                        """{"error":{"code":"0x80040237","message":"A record failed validation."}}""", HttpStatusCode.BadRequest);

                if (!request.Url.EndsWith("CreateMultiple", StringComparison.Ordinal))
                    return DataverseResponse.Empty();

                var ids = new JsonArray();
                lock (_lock)
                {
                    // CreatedIds is in the order the requests completed, which matches the input only when the
                    // chunks are sent one at a time.
                    foreach (var _ in request.Payload!["Targets"]!.AsArray())
                    {
                        var id = Guid.NewGuid();
                        CreatedIds.Add(id);
                        ids.Add(id.ToString());
                    }
                }
                if (IdsReturned is { } wanted)
                {
                    if (wanted < 0)
                        return DataverseResponse.FromJson(new JsonObject());
                    while (ids.Count > wanted) ids.RemoveAt(ids.Count - 1);
                    while (ids.Count < wanted) ids.Add(Guid.NewGuid().ToString());
                }
                return DataverseResponse.FromJson(new JsonObject { ["Ids"] = ids });
            }
            finally
            {
                lock (_lock) _inFlight--;
            }
        }
    }
}
