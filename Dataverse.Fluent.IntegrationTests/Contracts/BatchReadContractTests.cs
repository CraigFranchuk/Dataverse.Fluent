using System.Net;
using System.Text.Json.Serialization;
using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Reads built by the typed builders and sent in one $batch (#370), checked 2026-12-10.
// - A retrieve, an OData query and a FetchXML query (plain and aggregate) answer inside a batch as they do directly.
// - A FetchXML query without top, page or count answers with one response, and says whether rows are left with
//   @Microsoft.Dynamics.CRM.morerecords when the annotation is requested in the part's own Prefer header. That the
//   response stops at 5,000 rows is not shown by it: that needs a table with more rows than that.
// - A retrieve of a record that does not exist is a 404 part; with continue-on-error the reads after it still run.
// Writes nothing: every operation is a GET.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class BatchReadContractTests : IClassFixture<DataverseTestFixture>
{
    private static readonly Guid Missing = Guid.Parse("00000000-0000-0000-0000-00000000dead");
    private readonly DataverseTestFixture _fixture;

    public BatchReadContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task ReadsFromTheBuilders_AnswerInABatch_AsTheyDoDirectly()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var existing = Assert.Single(await client.Query<Account>().Select(a => a.AccountId).Top(1).GetListAsync(ct));

        var result = await client.Batch()
            .Add(client.Entity<Account>(existing.AccountId).Select(a => new { a.AccountId, a.Name }).ToRetrieveRequest(), out var account)
            .Add(client.Query<Account>().Select(a => a.AccountId).Where(a => a.AccountId == existing.AccountId).ToRequest(), out var query)
            .Add(client.FetchBuilder<Account>("account").AddAttribute(a => a.AccountId)
                .AddFilter(a => a.AccountId == existing.AccountId).ToRequest(), out var fetch)
            .Add(client.FetchBuilder<Account>("account").Count(a => a.AccountId)
                .AddFilter(a => a.AccountId == existing.AccountId).ToRequest<CountRow>(), out var count)
            .ExecuteAsync(ct);

        result.ThrowIfAnyFailed();
        Assert.Equal(existing.AccountId, result[account].GetEntity<Account>()!.AccountId);
        Assert.Equal(existing.AccountId, Assert.Single(result[query].GetEntities<Account>()).AccountId);
        Assert.Equal(existing.AccountId, Assert.Single(result[fetch].GetEntities<Account>()).AccountId);
        Assert.Equal(1, Assert.Single(result[count].GetEntities<CountRow>()).Count);
    }

    [Fact]
    public async Task AFetchQueryWithoutALimit_AnswersWithOneResponse_ThatSaysWhetherRowsAreLeft()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;

        var result = await client.Batch()
            .Add(client.FetchBuilder<Account>("account").AddAttribute(a => a.AccountId).ToRequest(), out var fetch)
            .ExecuteAsync(ct);

        result.ThrowIfAnyFailed();
        Assert.InRange(result[fetch].GetEntities<Account>().Count, 0, 5000);
        Assert.Contains("@Microsoft.Dynamics.CRM.morerecords", result[fetch].Body);
    }

    [Fact]
    public async Task ARetrieveOfAMissingRecord_IsA404Part_AndWithContinueOnErrorTheNextReadRuns()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;

        var result = await client.Batch()
            .ContinueOnError()
            .Add(client.Entity<Account>(Missing).Select(a => a.Name).ToRetrieveRequest(), out var account)
            .Add(client.Query<Account>().Select(a => a.AccountId).Top(1).ToRequest(), out var query)
            .ExecuteAsync(ct);

        Assert.Equal(HttpStatusCode.NotFound, result[account].StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, Assert.Throws<Dataverse.Fluent.Models.DataverseException>(() => result[account].GetEntity<Account>()).StatusCode);
        Assert.True(result[query].IsSuccess);
        Assert.NotNull(result[query].GetEntities<Account>());
    }

    private sealed class CountRow
    {
        [JsonPropertyName("count")]
        public int Count { get; set; }
    }
}
