using System.Diagnostics;
using System.Text.Json.Nodes;
using Dataverse.Fluent.IntegrationTests.Models;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests;

// Records created with CreateMultiple are deleted by the fixture when the run ends (see RecordTrackingTransport).
// UpsertMultiple does not report which records it created, so the upsert test deletes its records itself.
[Collection("Dataverse Integration Tests")]
public class BulkOperationTests : IClassFixture<DataverseTestFixture>
{
    private const string PerformanceSwitch = "DATAVERSE_RUN_PERFORMANCE_TESTS";

    private readonly DataverseTestFixture _fixture;

    public BulkOperationTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task CreateMultiple_CreatesEveryRecord_AndReturnsTheIdsInOrder()
    {
        var ct = TestContext.Current.CancellationToken;
        var accounts = NewAccounts("Bulk Create", 5);

        var result = await _fixture.Client.Bulk<Account>().ChunkSize(2).CreateAsync(accounts, ct);

        result.ThrowIfAnyFailed();
        Assert.Equal(3, result.Chunks.Count);
        Assert.Equal(5, result.Ids.Count);
        for (var i = 0; i < accounts.Count; i++)
        {
            var created = await _fixture.Client.Entity<Account>(result.Ids[i]).Select(a => a.Name).RetrieveAsync(ct);
            Assert.Equal(accounts[i].Name, created!.Name);
        }
    }

    [Fact]
    public async Task UpdateMultiple_UpdatesEveryRecord()
    {
        var ct = TestContext.Current.CancellationToken;
        var originals = NewAccounts("Bulk Update", 3);
        originals.ForEach(a => a.PhoneNumber = "555-0100");
        var created = await _fixture.Client.Bulk<Account>().CreateAsync(originals, ct);
        created.ThrowIfAnyFailed();

        // Account.Name defaults to "" rather than null, so it is always sent; set it deliberately. PhoneNumber is null
        // here, so it is left out of the payload and must keep its value.
        var updates = created.Ids
            .Select((id, i) => new Account { AccountId = id, Name = $"{originals[i].Name} Updated", Revenue = 1000m * (i + 1) })
            .ToList();
        var result = await _fixture.Client.Bulk<Account>().UpdateAsync(updates, a => a.AccountId, ct);

        result.ThrowIfAnyFailed();
        for (var i = 0; i < updates.Count; i++)
        {
            var account = await _fixture.Client.Entity<Account>(updates[i].AccountId)
                .Select(a => new { a.Name, a.Revenue, a.PhoneNumber })
                .RetrieveAsync(ct);
            Assert.Equal(updates[i].Name, account!.Name);
            Assert.Equal(1000m * (i + 1), account.Revenue);
            Assert.Equal("555-0100", account.PhoneNumber);
        }
    }

    [Fact]
    public async Task UpsertMultiple_ByPrimaryKey_UpdatesExistingRecords_AndCreatesNewOnes()
    {
        var ct = TestContext.Current.CancellationToken;
        var created = await _fixture.Client.Bulk<Account>().CreateAsync(NewAccounts("Bulk Upsert Existing", 1), ct);
        created.ThrowIfAnyFailed();
        var existingId = created.Ids[0];
        var newId = Guid.NewGuid();
        var newName = $"Test Account Bulk Upsert New {Guid.NewGuid()}";

        try
        {
            var result = await _fixture.Client.Bulk<Account>().UpsertAsync(
            [
                new Account { AccountId = existingId, Name = "Test Account Bulk Upsert Updated" },
                new Account { AccountId = newId, Name = newName }
            ], a => a.AccountId, ct);

            result.ThrowIfAnyFailed();
            var existing = await _fixture.Client.Entity<Account>(existingId).Select(a => a.Name).RetrieveAsync(ct);
            var inserted = await _fixture.Client.Entity<Account>(newId).Select(a => a.Name).RetrieveAsync(ct);
            Assert.Equal("Test Account Bulk Upsert Updated", existing!.Name);
            Assert.Equal(newName, inserted!.Name);
        }
        finally
        {
            await DeleteIfExistsAsync(newId);
        }
    }

    [Fact]
    public async Task AFailedChunk_IsRolledBack_AndEarlierChunksStayWritten()
    {
        // On a standard table each chunk is one transaction.
        var ct = TestContext.Current.CancellationToken;
        var run = Guid.NewGuid().ToString("N")[..8];
        var accounts = Enumerable.Range(0, 4)
            .Select(i => new AccountWithContact { Name = $"Test Account Bulk Rollback {run} {i}" })
            .ToList();
        // A lookup to a contact that does not exist fails in any environment (column lengths and ranges can be
        // customized, so an over-long value is not reliably invalid).
        accounts[3].PrimaryContactId = Guid.NewGuid();

        var result = await _fixture.Client.Bulk<AccountWithContact>().ChunkSize(2).CreateAsync(accounts, ct);

        Assert.Equal([BulkChunkStatus.Succeeded, BulkChunkStatus.Failed], result.Chunks.Select(c => c.Status));
        Assert.IsType<DataverseException>(result.Chunks[1].Error);
        Assert.Equal(2, result.Ids.Count);
        // The valid record in the failed chunk was rolled back with it.
        Assert.Empty(await _fixture.Client.Query<Account>().Where(a => a.Name == accounts[2].Name).GetListAsync(ct));
        Assert.Throws<BulkOperationException>(result.ThrowIfAnyFailed);
    }

    [Fact]
    public async Task CreateMultiple_InParallel_WithBusinessLogicBypassed()
    {
        var ct = TestContext.Current.CancellationToken;

        var result = await _fixture.Client
            .WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync)
            .Bulk<Account>()
            .ChunkSize(3)
            .MaxDegreeOfParallelism(3)
            .CreateAsync(NewAccounts("Bulk Parallel", 9), ct);

        result.ThrowIfAnyFailed();
        Assert.Equal(9, result.Ids.Distinct().Count());
    }

    // The requests UpsertByAlternateKeyAsync sends, written out: the key column is set in the environment's
    // configuration, so no POCO can name it. BulkBuilderTests pins that the builder sends this shape (#163).
    [Theory]
    [Trait("Requires", "AccountAlternateKey")]
    [InlineData("plain")]
    [InlineData("a b&c")]
    [InlineData("o'b")]
    [InlineData("a#b?c+d")]
    [InlineData("a%20b")]
    [InlineData("é日本")]
    public async Task UpsertMultiple_ByAlternateKeyInOdataId_CreatesThenUpdatesOneRecord_WithTheExactKey(string text)
    {
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = $"k{Guid.NewGuid().ToString("N")[..6]}{text}";
        var reference = $"accounts({column}={EncodedKeyValue(key)})";

        try
        {
            await UpsertMultipleAsync(ct, new JsonObject { ["name"] = "AK bulk first", ["@odata.id"] = reference });
            await UpsertMultipleAsync(ct, new JsonObject { ["name"] = "AK bulk second", ["@odata.id"] = reference });

            var found = await FindByKeyPrefixAsync(column, key[..7], ct);
            var record = Assert.Single(found);
            Assert.Equal(key, (string?)record![column]);
            Assert.Equal("AK bulk second", (string?)record["name"]);
        }
        finally
        {
            await DeleteByKeyPrefixAsync(column, key[..7]);
        }
    }

    [Fact]
    [Trait("Requires", "AccountAlternateKey")]
    public async Task UpsertMultiple_WithTheKeyAlsoSentAsAColumn_FailsToCreateTheRecord()
    {
        // Why UpsertByAlternateKeyAsync leaves the key column out of each target (#163).
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = $"k{Guid.NewGuid().ToString("N")[..6]}both";

        try
        {
            var ex = await Assert.ThrowsAsync<DataverseException>(() => UpsertMultipleAsync(ct,
                new JsonObject { ["name"] = "AK bulk both", [column] = key, ["@odata.id"] = $"accounts({column}='{key}')" }));

            Assert.Equal("0x80040216", ex.ErrorCode);
            Assert.Empty(await FindByKeyPrefixAsync(column, key[..7], ct));
        }
        finally
        {
            await DeleteByKeyPrefixAsync(column, key[..7]);
        }
    }

    [Fact]
    [Trait("Requires", "AccountAlternateKey")]
    public async Task UpsertMultiple_KeysDifferingOnlyInCase_AreTheSameRecord()
    {
        // Why the builder compares alternate keys case-insensitively when it refuses duplicates (#163).
        var column = RequireAlternateKeyColumn();
        var ct = TestContext.Current.CancellationToken;
        var key = $"k{Guid.NewGuid().ToString("N")[..6]}case";

        try
        {
            await UpsertMultipleAsync(ct, new JsonObject { ["name"] = "AK bulk lower", ["@odata.id"] = $"accounts({column}='{key}')" });
            await UpsertMultipleAsync(ct, new JsonObject { ["name"] = "AK bulk upper", ["@odata.id"] = $"accounts({column}='{key.ToUpperInvariant()}')" });

            var record = Assert.Single(await FindByKeyPrefixAsync(column, key[..7], ct));
            Assert.Equal("AK bulk upper", (string?)record!["name"]);
            Assert.Equal(key, (string?)record[column]);

            // In one request, a record to create twice fails the whole request.
            var other = $"k{Guid.NewGuid().ToString("N")[..6]}case";
            await Assert.ThrowsAsync<DataverseException>(() => UpsertMultipleAsync(ct,
                new JsonObject { ["name"] = "AK bulk a", ["@odata.id"] = $"accounts({column}='{other}')" },
                new JsonObject { ["name"] = "AK bulk b", ["@odata.id"] = $"accounts({column}='{other.ToUpperInvariant()}')" }));
            Assert.Empty(await FindByKeyPrefixAsync(column, other[..7], ct));
        }
        finally
        {
            await DeleteByKeyPrefixAsync(column, key[..7]);
        }
    }

    [Fact]
    public async Task UpdateMultiple_WithTheSameIdTwice_SucceedsAndMergesTheRecords_TheFirstWinning()
    {
        // Why the builder refuses duplicate keys: Dataverse reports nothing, and the second record's name is lost (#163).
        var ct = TestContext.Current.CancellationToken;
        var created = await _fixture.Client.Bulk<Account>().CreateAsync(NewAccounts("Bulk Duplicate", 1), ct);
        created.ThrowIfAnyFailed();
        var id = created.Ids[0].ToString();

        await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "accounts/Microsoft.Dynamics.CRM.UpdateMultiple",
            new JsonObject
            {
                ["Targets"] = new JsonArray(
                    new JsonObject { ["@odata.type"] = "Microsoft.Dynamics.CRM.account", ["accountid"] = id, ["name"] = "Test Account Dup A", ["telephone1"] = "111" },
                    new JsonObject { ["@odata.type"] = "Microsoft.Dynamics.CRM.account", ["accountid"] = id, ["name"] = "Test Account Dup B", ["fax"] = "222" })
            }, ct: ct);

        var account = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, $"accounts({id})?$select=name,telephone1,fax", ct: ct);
        Assert.Equal("Test Account Dup A", (string?)account["name"]);
        Assert.Equal("111", (string?)account["telephone1"]);
        Assert.Equal("222", (string?)account["fax"]);
    }

    /// <summary>
    /// Compares the time to create the same number of records with <c>$batch</c> and with <c>CreateMultiple</c>.
    /// Creates 1,500 records, so it runs only when <c>DATAVERSE_RUN_PERFORMANCE_TESTS=true</c>; the timings are written
    /// to the test output.
    /// </summary>
    [Fact]
    [Trait("Category", "Performance")]
    public async Task Performance_CreateMultiple_ComparedWithBatch()
    {
        Assert.SkipUnless(
            string.Equals(Environment.GetEnvironmentVariable(PerformanceSwitch), "true", StringComparison.OrdinalIgnoreCase),
            $"Set {PerformanceSwitch}=true to compare bulk operations with $batch.");

        const int Records = 500;
        const int PerRequest = 100;
        var ct = TestContext.Current.CancellationToken;
        var output = TestContext.Current.TestOutputHelper;

        var batchTime = Stopwatch.StartNew();
        foreach (var chunk in NewAccounts("Perf Batch", Records).Chunk(PerRequest))
        {
            var batch = _fixture.Client.Batch();
            foreach (var account in chunk)
                batch.AddCreate(account);
            (await batch.ExecuteAsync(ct)).ThrowIfAnyFailed();
        }
        batchTime.Stop();

        var bulkTime = Stopwatch.StartNew();
        (await _fixture.Client.Bulk<Account>().ChunkSize(PerRequest).CreateAsync(NewAccounts("Perf Bulk", Records), ct)).ThrowIfAnyFailed();
        bulkTime.Stop();

        var parallelTime = Stopwatch.StartNew();
        (await _fixture.Client.Bulk<Account>().ChunkSize(PerRequest).MaxDegreeOfParallelism(4)
            .CreateAsync(NewAccounts("Perf Bulk Parallel", Records), ct)).ThrowIfAnyFailed();
        parallelTime.Stop();

        output?.WriteLine($"{Records} accounts, {PerRequest} per request:");
        output?.WriteLine($"  $batch (sequential):         {batchTime.Elapsed.TotalSeconds,6:F1} s  {Records / batchTime.Elapsed.TotalSeconds,7:F0} records/s");
        output?.WriteLine($"  CreateMultiple (sequential): {bulkTime.Elapsed.TotalSeconds,6:F1} s  {Records / bulkTime.Elapsed.TotalSeconds,7:F0} records/s");
        output?.WriteLine($"  CreateMultiple (4 parallel): {parallelTime.Elapsed.TotalSeconds,6:F1} s  {Records / parallelTime.Elapsed.TotalSeconds,7:F0} records/s");
    }

    [DataverseEntity("account", "accounts")]
    private sealed class AccountWithContact
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }
    }

    private static List<Account> NewAccounts(string label, int count)
    {
        var run = Guid.NewGuid().ToString("N")[..8];
        return [.. Enumerable.Range(0, count).Select(i => new Account { Name = $"Test Account {label} {run} {i}" })];
    }

    private string RequireAlternateKeyColumn()
    {
        var column = _fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");
        return column!;
    }

    // As the builder writes a text key into @odata.id: quotes doubled, then percent-encoded as in a URL path.
    private static string EncodedKeyValue(string key)
        => "'" + key.Replace("'", "''").Replace("%", "%25").Replace(" ", "%20").Replace("#", "%23")
            .Replace("&", "%26").Replace("+", "%2B").Replace("?", "%3F") + "'";

    private Task UpsertMultipleAsync(CancellationToken ct, params JsonObject[] targets)
    {
        var array = new JsonArray();
        foreach (var target in targets)
        {
            target.Insert(0, "@odata.type", "Microsoft.Dynamics.CRM.account");
            array.Add(target);
        }
        return _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "accounts/Microsoft.Dynamics.CRM.UpsertMultiple",
            new JsonObject { ["Targets"] = array }, ct: ct);
    }

    // The prefix is the test's own random tag, which holds no character that needs escaping in a filter.
    private async Task<JsonArray> FindByKeyPrefixAsync(string column, string prefix, CancellationToken ct)
    {
        var found = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"accounts?$select=accountid,name,{column}&$filter=startswith({column},'{prefix}')", ct: ct);
        return found["value"]!.AsArray();
    }

    private async Task DeleteByKeyPrefixAsync(string column, string prefix)
    {
        foreach (var record in await FindByKeyPrefixAsync(column, prefix, CancellationToken.None))
            await DeleteIfExistsAsync(Guid.Parse((string)record!["accountid"]!));
    }

    private async Task DeleteIfExistsAsync(Guid id)
    {
        try
        {
            await _fixture.Client.Entity<Account>(id).DeleteAsync();
        }
        catch (DataverseException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
        }
    }
}
