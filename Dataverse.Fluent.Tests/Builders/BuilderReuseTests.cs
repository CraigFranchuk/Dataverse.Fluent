using System.Net;
using System.Text;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests that every builder is single-use: once a terminal method runs, any further terminal call
/// throws <see cref="InvalidOperationException"/> without sending a request.
/// </summary>
public class BuilderReuseTests
{
    // Answers every request with a body each terminal method can read.
    private sealed class StubHandler : HttpMessageHandler
    {
        public int Calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref Calls);
            var path = request.RequestUri!.AbsolutePath;
            var (body, mediaType) = path.EndsWith("/$count") ? ("0", "text/plain")
                : path.EndsWith("/$batch") ? ("--batchresponse_1--", "multipart/mixed")
                : ("{\"value\":[],\"@odata.count\":0}", "application/json");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType)
            });
        }
    }

    private static async Task Drain<T>(IAsyncEnumerable<T> source)
    {
        await foreach (var _ in source) { }
    }

    public static TheoryData<string> Terminals =>
    [
        "Query.GetListAsync", "Query.GetPagedAsync", "Query.GetAllAsync", "Query.StreamAsync",
        "Query.FirstOrDefaultAsync", "Query.SingleOrDefaultAsync", "Fetch.FirstOrDefaultAsync", "Fetch.SingleOrDefaultAsync",
        "Query.CountAsync", "Query.GetListWithCountAsync",
        "Entity.RetrieveAsync", "Entity.RetrieveWithMetadataAsync", "Entity.RetrieveOrDefaultAsync",
        "Entity.RetrieveWithMetadataOrDefaultAsync", "Entity.CreateAsync",
        "Entity.UpdateAsync", "Entity.UpsertAsync", "Entity.DeleteAsync",
        "Aggregate.GetListAsync", "Batch.ExecuteAsync", "DeepInsert.ExecuteAsync",
        "Annotation.CreateAsync", "Annotation.UpdateAsync", "Annotation.DeleteAsync",
        "Annotation.RetrieveAsync", "Annotation.DownloadFileAsync",
        "Fetch.ExecuteAsync", "Fetch.StreamAsync", "Function.ExecuteAsync", "Action.ExecuteAsync",
        "Associate.AssociateAsync", "Associate.DisassociateAsync", "Delta.ExecuteAsync", "Delta.StreamAsync",
        "Bulk.CreateAsync", "Bulk.UpdateAsync", "Bulk.UpsertAsync", "Bulk.UpsertByAlternateKeyAsync",
    ];

    // Returns a call to the named terminal method on ONE builder instance, so calling it twice reuses it.
    private static Func<Task> Terminal(DataverseClient client, string name)
    {
        var id = Guid.NewGuid();
        switch (name)
        {
            case "Query.GetListAsync": { var b = client.Query<TestAccount>(); return () => b.GetListAsync(); }
            case "Query.GetPagedAsync": { var b = client.Query<TestAccount>(); return () => b.GetPagedAsync(); }
            case "Query.FirstOrDefaultAsync": { var b = client.Query<TestAccount>(); return () => b.FirstOrDefaultAsync(); }
            case "Query.SingleOrDefaultAsync": { var b = client.Query<TestAccount>(); return () => b.SingleOrDefaultAsync(); }
            case "Fetch.FirstOrDefaultAsync": { var b = client.FetchBuilder<TestAccount>(); return () => b.FirstOrDefaultAsync(); }
            case "Fetch.SingleOrDefaultAsync": { var b = client.FetchBuilder<TestAccount>(); return () => b.SingleOrDefaultAsync(); }
            case "Query.GetAllAsync": { var b = client.Query<TestAccount>(); return () => b.GetAllAsync(); }
            case "Query.StreamAsync": { var b = client.Query<TestAccount>(); return () => Drain(b.StreamAsync()); }
            case "Query.CountAsync": { var b = client.Query<TestAccount>(); return () => b.CountAsync(); }
            case "Query.GetListWithCountAsync": { var b = client.Query<TestAccount>(); return () => b.GetListWithCountAsync(); }
            case "Entity.RetrieveAsync": { var b = client.Entity<TestAccount>(id); return () => b.RetrieveAsync(); }
            case "Entity.RetrieveWithMetadataAsync": { var b = client.Entity<TestAccount>(id); return () => b.RetrieveWithMetadataAsync(); }
            case "Entity.RetrieveOrDefaultAsync": { var b = client.Entity<TestAccount>(id); return () => b.RetrieveOrDefaultAsync(); }
            case "Entity.RetrieveWithMetadataOrDefaultAsync": { var b = client.Entity<TestAccount>(id); return () => b.RetrieveWithMetadataOrDefaultAsync(); }
            case "Entity.CreateAsync": { var b = client.Entity<TestAccount>().Set("name", "x"); return () => b.CreateAsync(); }
            case "Entity.UpdateAsync": { var b = client.Entity<TestAccount>(id).Set("name", "x"); return () => b.UpdateAsync(); }
            case "Entity.UpsertAsync": { var b = client.Entity<TestAccount>(id).Set("name", "x"); return () => b.UpsertAsync(); }
            case "Entity.DeleteAsync": { var b = client.Entity<TestAccount>(id); return () => b.DeleteAsync(); }
            case "Aggregate.GetListAsync": { var b = client.Aggregate<TestAccount>().Count("n"); return () => b.GetListAsync<TestAccount>(); }
            case "Batch.ExecuteAsync": { var b = client.Batch().AddCreate(new TestAccount { Name = "x" }); return () => b.ExecuteAsync(); }
            case "DeepInsert.ExecuteAsync": { var b = client.DeepInsert(new TestAccount { Name = "x" }); return () => b.ExecuteAsync(); }
            case "Annotation.CreateAsync": { var b = client.Annotation().Regarding<TestAccount>(id).WithSubject("x"); return () => b.CreateAsync(); }
            case "Annotation.UpdateAsync": { var b = client.Annotation(id).WithSubject("x"); return () => b.UpdateAsync(); }
            case "Annotation.DeleteAsync": { var b = client.Annotation(id); return () => b.DeleteAsync(); }
            case "Annotation.RetrieveAsync": { var b = client.Annotation(id); return () => b.RetrieveAsync(); }
            case "Annotation.DownloadFileAsync": { var b = client.Annotation(id); return () => b.DownloadFileAsync(); }
            case "Fetch.ExecuteAsync": { var b = client.FetchBuilder<TestAccount>(); return () => b.ExecuteAsync(); }
            case "Fetch.StreamAsync": { var b = client.FetchBuilder<TestAccount>(); return () => Drain(b.StreamAsync()); }
            case "Function.ExecuteAsync": { var b = client.Function<object>("WhoAmI"); return () => b.ExecuteAsync(); }
            case "Action.ExecuteAsync": { var b = client.Action<object, object>("DoSomething"); return () => b.ExecuteAsync(); }
            case "Associate.AssociateAsync": { var b = client.Associate().From<TestAccount>(id).Via("nav").To<TestContact>(id); return () => b.AssociateAsync(); }
            case "Associate.DisassociateAsync": { var b = client.Associate().From<TestAccount>(id).Via("nav").To<TestContact>(id); return () => b.DisassociateAsync(); }
            case "Delta.ExecuteAsync": { var b = client.Delta<TestAccount>(); return () => b.ExecuteAsync(); }
            case "Delta.StreamAsync": { var b = client.Delta<TestAccount>(); return () => Drain(b.StreamAsync()); }
            case "Bulk.CreateAsync": { var b = client.Bulk<TestAccount>(); return () => b.CreateAsync([Account()]); }
            case "Bulk.UpdateAsync": { var b = client.Bulk<TestAccount>(); return () => b.UpdateAsync([Account()], a => a.AccountId); }
            case "Bulk.UpsertAsync": { var b = client.Bulk<TestAccount>(); return () => b.UpsertAsync([Account()], a => a.AccountId); }
            case "Bulk.UpsertByAlternateKeyAsync": { var b = client.Bulk<TestAccount>(); return () => b.UpsertByAlternateKeyAsync([Account()], a => a.AccountNumber); }
            default: throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    private static TestAccount Account() => new() { AccountId = Guid.NewGuid(), Name = "x", AccountNumber = "A-" + Guid.NewGuid() };

    private enum EntityFilters { Entity = 1 }

    [Theory]
    [MemberData(nameof(Terminals))]
    public async Task SecondTerminalCall_Throws_AndSendsNoRequest(string terminal)
    {
        var handler = new StubHandler();
        var call = Terminal(new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler)), terminal);

        await call();
        var callsAfterFirst = handler.Calls;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(call);
        Assert.Contains("already been executed", ex.Message);
        Assert.Equal(callsAfterFirst, handler.Calls);
    }

    // ────────── To*Request and *Async share the builder: either one consumes it (#143) ──────────

    public static TheoryData<string, string> EntityRequestPairs => new()
    {
        { "ToCreateRequest", "CreateAsync" }, { "CreateAsync", "ToCreateRequest" }, { "ToCreateRequest", "ToCreateRequest" },
        { "ToUpdateRequest", "UpdateAsync" }, { "UpdateAsync", "ToUpdateRequest" }, { "ToUpdateRequest", "ToUpdateRequest" },
        { "ToUpsertRequest", "UpsertAsync" }, { "UpsertAsync", "ToUpsertRequest" }, { "ToUpsertRequest", "ToUpsertRequest" },
        { "ToDeleteRequest", "DeleteAsync" }, { "DeleteAsync", "ToDeleteRequest" }, { "ToDeleteRequest", "ToDeleteRequest" },
        { "ToUpdateRequest", "ToUpsertRequest" }, { "ToCreateRequest", "DeleteAsync" }, { "RetrieveAsync", "ToUpdateRequest" },
    };

    // The named call on the stages of ONE entity builder, so calls share its single-use state.
    private static Func<Task> EntityCall(EntityBuilder<TestAccount> entity, EntityWriteBuilder<TestAccount> write, string name) => name switch
    {
        "ToCreateRequest" => () => Task.FromResult(write.ToCreateRequest()),
        "ToUpdateRequest" => () => Task.FromResult(write.ToUpdateRequest()),
        "ToUpsertRequest" => () => Task.FromResult(write.ToUpsertRequest()),
        "ToDeleteRequest" => () => Task.FromResult(entity.ToDeleteRequest()),
        "CreateAsync" => () => write.CreateAsync(),
        "UpdateAsync" => () => write.UpdateAsync(),
        "UpsertAsync" => () => write.UpsertAsync(),
        "DeleteAsync" => () => entity.DeleteAsync(),
        "RetrieveAsync" => () => entity.RetrieveAsync(),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null)
    };

    [Theory]
    [MemberData(nameof(EntityRequestPairs))]
    public async Task ARequestBuiltOrSent_ConsumesTheBuilder_ForEveryOtherTerminal(string first, string second)
    {
        var handler = new StubHandler();
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));
        // A create takes no ID; every other first call needs one. The second call is refused before it validates.
        var entity = first.Contains("Create") ? client.Entity<TestAccount>() : client.Entity<TestAccount>(Guid.NewGuid());
        var write = entity.Set("name", "x");

        await EntityCall(entity, write, first)();
        var callsAfterFirst = handler.Calls;

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(EntityCall(entity, write, second));
        Assert.Contains("already been executed", ex.Message);
        Assert.Equal(callsAfterFirst, handler.Calls);
    }

    // ────────── A call that fails validation sends nothing, so it does not consume the builder (#137, #155) ──────────

    public static TheoryData<string> ValidatedTerminals =>
    [
        "Entity.CreateAsync", "Entity.UpdateAsync", "Entity.UpsertAsync", "Entity.DeleteAsync", "Entity.RetrieveAsync",
        "Entity.RetrieveOrDefaultAsync", "Entity.RetrieveWithMetadataOrDefaultAsync", "Entity.ToCreateRequest", "Entity.ToUpdateRequest", "Entity.ToUpsertRequest", "Entity.ToDeleteRequest",
        "Associate.AssociateAsync", "Associate.AssociateAsync (target key)", "Associate.DisassociateAsync",
        "Annotation.CreateAsync", "Annotation.UpdateAsync", "Annotation.DeleteAsync", "Annotation.RetrieveAsync",
        "Annotation.DownloadFileAsync",
        "Bulk.CreateAsync", "Bulk.UpdateAsync", "Bulk.UpsertAsync", "Bulk.UpsertByAlternateKeyAsync", "Function.ExecuteAsync",
        // These already validated first; listed so that a change to their order is caught.
        "Query.GetListAsync", "Query.GetPagedAsync", "Query.GetListWithCountAsync", "Query.GetAllAsync", "Query.StreamAsync",
        "Aggregate.GetListAsync", "Delta.StreamAsync",
    ];

    // A call on ONE builder that fails validation, what corrects it, and the call that then succeeds.
    private static (Func<Task> Fail, Action Correct, Func<Task> Succeed) Corrected(DataverseClient client, string name)
    {
        var id = Guid.NewGuid();
        switch (name)
        {
            case "Entity.CreateAsync":
            {
                // An ID cannot be taken back, so the correction is to update the record instead.
                var b = client.Entity<TestAccount>(id).Set("name", "x");
                return (() => b.CreateAsync(), () => { }, () => b.UpdateAsync());
            }
            case "Entity.UpdateAsync": { var b = client.Entity<TestAccount>().Set("name", "x"); return (() => b.UpdateAsync(), () => b.WithId(id), () => b.UpdateAsync()); }
            case "Entity.UpsertAsync":
            {
                var b = client.Entity<TestAccount>().Set("name", "x");
                return (() => b.UpsertAsync(), () => b.UsingAlternateKey("accountnumber", "A-1"), () => b.UpsertAsync());
            }
            case "Entity.DeleteAsync": { var b = client.Entity<TestAccount>(); return (() => b.DeleteAsync(), () => b.WithId(id), () => b.DeleteAsync()); }
            case "Entity.RetrieveAsync": { var b = client.Entity<TestAccount>(); return (() => b.RetrieveAsync(), () => b.WithId(id), () => b.RetrieveAsync()); }
            case "Entity.RetrieveOrDefaultAsync": { var b = client.Entity<TestAccount>(); return (() => b.RetrieveOrDefaultAsync(), () => b.WithId(id), () => b.RetrieveOrDefaultAsync()); }
            case "Entity.RetrieveWithMetadataOrDefaultAsync": { var b = client.Entity<TestAccount>(); return (() => b.RetrieveWithMetadataOrDefaultAsync(), () => b.WithId(id), () => b.RetrieveWithMetadataOrDefaultAsync()); }
            case "Entity.ToCreateRequest":
            {
                var b = client.Entity<TestAccount>(id).Set("name", "x");
                return (() => Task.FromResult(b.ToCreateRequest()), () => { }, () => Task.FromResult(b.ToUpdateRequest()));
            }
            case "Entity.ToUpdateRequest":
            {
                var b = client.Entity<TestAccount>().Set("name", "x");
                return (() => Task.FromResult(b.ToUpdateRequest()), () => b.WithId(id), () => Task.FromResult(b.ToUpdateRequest()));
            }
            case "Entity.ToUpsertRequest":
            {
                var b = client.Entity<TestAccount>().Set("name", "x");
                return (() => Task.FromResult(b.ToUpsertRequest()), () => b.WithId(id), () => Task.FromResult(b.ToUpsertRequest()));
            }
            case "Entity.ToDeleteRequest":
            {
                var b = client.Entity<TestAccount>();
                return (() => Task.FromResult(b.ToDeleteRequest()), () => b.WithId(id), () => Task.FromResult(b.ToDeleteRequest()));
            }
            case "Associate.AssociateAsync":
            {
                var b = client.Associate().From<TestAccount>(id).Via("nav");
                return (() => b.AssociateAsync(), () => b.To<TestContact>(id), () => b.AssociateAsync());
            }
            case "Associate.AssociateAsync (target key)":
            {
                // A target key with '#' cannot be written in @odata.id (#136); giving the target by ID instead works.
                var b = client.Associate().From<TestAccount>(id).Via("nav").To<TestContact>("emailaddress1", "a#b");
                return (() => b.AssociateAsync(), () => b.To<TestContact>(id), () => b.AssociateAsync());
            }
            case "Associate.DisassociateAsync":
            {
                var b = client.Associate().From<TestAccount>(id).To<TestContact>(id);
                return (() => b.DisassociateAsync(), () => b.Via("nav"), () => b.DisassociateAsync());
            }
            case "Annotation.CreateAsync":
            {
                var b = client.Annotation().WithSubject("x");
                return (() => b.CreateAsync(), () => b.Regarding<TestAccount>(id), () => b.CreateAsync());
            }
            case "Annotation.UpdateAsync": { var b = client.Annotation().WithSubject("x"); return (() => b.UpdateAsync(), () => b.WithId(id), () => b.UpdateAsync()); }
            case "Annotation.DeleteAsync": { var b = client.Annotation(); return (() => b.DeleteAsync(), () => b.WithId(id), () => b.DeleteAsync()); }
            case "Annotation.RetrieveAsync": { var b = client.Annotation(); return (() => b.RetrieveAsync(), () => b.WithId(id), () => b.RetrieveAsync()); }
            case "Annotation.DownloadFileAsync": { var b = client.Annotation(); return (() => b.DownloadFileAsync(), () => b.WithId(id), () => b.DownloadFileAsync()); }
            case "Bulk.CreateAsync":
            {
                // The records are corrected, not the builder: the same builder is called again with them.
                var b = client.Bulk<TestAccount>();
                var records = new List<TestAccount> { null! };
                return (() => b.CreateAsync(records), () => records[0] = Account(), () => b.CreateAsync(records));
            }
            case "Bulk.UpdateAsync":
            {
                var b = client.Bulk<TestAccount>();
                var records = new List<TestAccount> { Account() };
                records.Add(records[0]);
                return (() => b.UpdateAsync(records, a => a.AccountId), () => records[1] = Account(), () => b.UpdateAsync(records, a => a.AccountId));
            }
            case "Bulk.UpsertAsync":
            {
                var b = client.Bulk<TestAccount>();
                var records = new List<TestAccount> { new() { Name = "x" } };
                return (() => b.UpsertAsync(records, a => a.AccountId), () => records[0] = Account(), () => b.UpsertAsync(records, a => a.AccountId));
            }
            case "Bulk.UpsertByAlternateKeyAsync":
            {
                var b = client.Bulk<TestAccount>();
                var records = new List<TestAccount> { new() { Name = "x" } };
                return (() => b.UpsertByAlternateKeyAsync(records, a => a.AccountNumber), () => records[0] = Account(),
                    () => b.UpsertByAlternateKeyAsync(records, a => a.AccountNumber));
            }
            case "Function.ExecuteAsync":
            {
                // An enum value with no member cannot be sent by name (EnumMemberNames).
                var b = client.Function<object>("RetrieveAllEntities").WithParameter("EntityFilters", (EntityFilters)999);
                return (() => b.ExecuteAsync(), () => b.WithParameter("EntityFilters", EntityFilters.Entity), () => b.ExecuteAsync());
            }
            case "Query.GetListAsync":
            {
                // Top and PageSize cannot be taken back, so the correction is to page instead.
                var b = client.Query<TestAccount>().Top(5).PageSize(10);
                return (() => b.GetListAsync(), () => { }, () => b.GetAllAsync());
            }
            case "Query.GetPagedAsync":
            {
                var b = client.Query<TestAccount>().Top(5).PageSize(10);
                return (() => b.GetPagedAsync(), () => { }, () => Drain(b.StreamAsync()));
            }
            case "Query.GetListWithCountAsync":
            {
                var b = client.Query<TestAccount>().Top(5).PageSize(10);
                return (() => b.GetListWithCountAsync(), () => { }, () => b.GetAllAsync());
            }
            case "Query.GetAllAsync": { var b = client.Query<TestAccount>(); return (() => b.GetAllAsync(0), () => { }, () => b.GetAllAsync(10)); }
            case "Query.StreamAsync": { var b = client.Query<TestAccount>(); return (() => Drain(b.StreamAsync(0)), () => { }, () => Drain(b.StreamAsync(10))); }
            case "Aggregate.GetListAsync":
            {
                var b = client.Aggregate<TestAccount>();
                return (() => b.GetListAsync<object>(), () => b.Count("n"), () => b.GetListAsync<object>());
            }
            case "Delta.StreamAsync": { var b = client.Delta<TestAccount>(); return (() => Drain(b.StreamAsync(0)), () => { }, () => Drain(b.StreamAsync(10))); }
            default: throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    [Theory]
    [MemberData(nameof(ValidatedTerminals))]
    public async Task TerminalCallThatFailsValidation_SendsNothing_AndLeavesTheBuilderUsable(string terminal)
    {
        var handler = new StubHandler();
        var (fail, correct, succeed) = Corrected(
            new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler)), terminal);

        var ex = await Assert.ThrowsAnyAsync<Exception>(fail);
        Assert.DoesNotContain("already been executed", ex.Message);
        Assert.Equal(0, handler.Calls);

        correct();
        await succeed();

        // Then it is consumed as usual.
        var again = await Assert.ThrowsAsync<InvalidOperationException>(succeed);
        Assert.Contains("already been executed", again.Message);
    }

    [Fact]
    public void FailedBuild_LeavesThePayloadForTheNextOperation()
    {
        // The properties SetFrom copied that are read-only for one operation are left out of that request only: a
        // failed update does not take them out of the create-only upsert that follows.
        var client = new DataverseClient(new NoTransport());
        var write = client.Entity<UpdateReadOnlyAccount>().SetFrom(new UpdateReadOnlyAccount { Name = "x", AccountNumber = "A-1" });

        Assert.Throws<InvalidOperationException>(() => write.ToUpdateRequest());
        var request = write.WithId(Guid.NewGuid()).ToUpsertRequest(UpsertConflictResolution.PreventUpdate);

        Assert.Equal("A-1", (string?)request.Payload!["accountnumber"]);
    }

    [Fact]
    public async Task UsedBuilder_ReportsThatItWasUsed_BeforeValidating()
    {
        // After a successful update, a create on the same builder is refused for having been used, not for its ID.
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(new StubHandler()));
        var write = client.Entity<TestAccount>(Guid.NewGuid()).Set("name", "x");
        await write.UpdateAsync(TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => write.CreateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("already been executed", ex.Message);
    }

    [EntitySet("testaccounts")]
    private sealed class UpdateReadOnlyAccount
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [System.Text.Json.Serialization.JsonPropertyName("accountnumber")]
        public string? AccountNumber { get; set; }
    }

    private sealed class NoTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public async Task DifferentTerminalOnTheSameBuilder_Throws()
    {
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(new StubHandler()));

        var entity = client.Entity<TestAccount>(Guid.NewGuid());
        await entity.RetrieveAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => entity.DeleteAsync(TestContext.Current.CancellationToken));

        var query = client.Query<TestAccount>();
        await query.GetListAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<InvalidOperationException>(() => query.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConcurrentTerminalCalls_ExactlyOneRuns()
    {
        var handler = new StubHandler();
        var query = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler))
            .Query<TestAccount>();
        using var start = new ManualResetEventSlim();

        var tasks = Enumerable.Range(0, 16)
            .Select(_ => Task.Run(async () =>
            {
                start.Wait();
                try { await query.GetListAsync(); return true; }
                catch (InvalidOperationException) { return false; }
            }))
            .ToArray();
        start.Set();
        var outcomes = await Task.WhenAll(tasks);

        Assert.Equal(1, outcomes.Count(ran => ran));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task GetNextPageAsync_DoesNotConsumeTheBuilder()
    {
        // Paging follows nextLinks on the builder that produced the first page, repeatedly.
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));
        const string next = "https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=x";
        foreach (var _ in Enumerable.Range(0, 3))
            handler.AddJsonResponse(_ => true, new Dictionary<string, object> { ["value"] = Array.Empty<object>(), ["@odata.nextLink"] = next });

        var query = client.Query<TestAccount>().PageSize(10);
        var page = await query.GetPagedAsync(TestContext.Current.CancellationToken);
        page = await query.GetNextPageAsync(page, TestContext.Current.CancellationToken);
        page = await query.GetNextPageAsync(page, TestContext.Current.CancellationToken);

        Assert.Equal(3, handler.Requests.Count);
        Assert.Equal(next, page.NextLink);
    }
}
