using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests;

// Queries whose URL is too long for a direct GET. A 2026-11-18 probe found a direct GET fails above 29,725 characters
// (400, then 414, with an HTML error page): about 700 IDs in an OData In list, or 500 in FetchXML. Inside $batch the
// same GET works up to about 65,000 characters (65,219 measured on 2026-12-02), so the library sends long queries there.
// Records created here are deleted by the fixture when the run ends.
[Collection("Dataverse Integration Tests")]
public class LongUrlTests : IClassFixture<DataverseTestFixture>, IAsyncLifetime
{
    private const int RealRecords = 5;

    private readonly DataverseTestFixture _fixture;
    private readonly List<Guid> _real = [];

    public LongUrlTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    public async ValueTask InitializeAsync()
    {
        for (var i = 0; i < RealRecords; i++)
        {
            var created = await _fixture.Client.Entity<Account>().Set(a => a.Name, $"Long URL {Guid.NewGuid():N}").CreateAsync();
            _real.Add(created.Id!.Value);
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // The real IDs, hidden among random ones so the URL is long.
    private List<Guid> Ids(int total)
    {
        var ids = Enumerable.Range(0, total - RealRecords).Select(_ => Guid.NewGuid()).ToList();
        ids.InsertRange(ids.Count / 2, _real);
        return ids;
    }

    [Theory]
    [InlineData(1000)]
    [InlineData(1300)]
    public async Task OData_InWithManyIds_ReturnsExactlyTheMatchingRecords(int total)
    {
        var ids = Ids(total);

        var rows = await _fixture.Client.Query<Account>()
            .Where(a => ids.Contains(a.AccountId))
            .Select(a => a.AccountId)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(_real.Order(), rows.Select(r => r.AccountId).Order());
    }

    [Fact]
    public async Task OData_LongQuery_PagesThroughEveryRecord()
    {
        // The next links repeat the whole filter, so they are batched too.
        var ids = Ids(1000);

        var rows = await _fixture.Client.Query<Account>()
            .Where(a => ids.Contains(a.AccountId))
            .Select(a => a.AccountId)
            .GetAllAsync(pageSize: 2, TestContext.Current.CancellationToken);

        Assert.Equal(_real.Order(), rows.Select(r => r.AccountId).Order());
    }

    [Fact]
    public async Task OData_LongFilter_CountsTheMatchingRecords()
    {
        var ids = Ids(1000);

        var count = await _fixture.Client.Query<Account>().Where(a => ids.Contains(a.AccountId)).CountAsync(TestContext.Current.CancellationToken);

        Assert.Equal(RealRecords, count);
    }

    [Fact]
    public async Task FetchXml_InWithManyIds_PagesThroughEveryRecord()
    {
        var ids = Ids(800);
        var found = new List<Guid>();

        // Two rows per page, so the paging cookie is followed across pages.
        await foreach (var row in _fixture.Client.FetchBuilder<Account>("account", new Dataverse.Fluent.Builders.FetchXmlOptions { MaxPageSize = 2 })
                           .AddAttribute(a => a.AccountId)
                           .AddFilter(a => ids.Contains(a.AccountId))
                           .StreamAsync(TestContext.Current.CancellationToken))
        {
            found.Add(row.AccountId);
        }

        Assert.Equal(_real.Order(), found.Order());
    }

    [Fact]
    public async Task AQueryTooLongEvenForBatch_FailsBeforeSending()
    {
        var ids = Ids(2500);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => _fixture.Client.Query<Account>()
            .Where(a => ids.Contains(a.AccountId))
            .GetListAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Split", ex.Message);
    }

    [Fact]
    public async Task OData_QueryJustUnderTheLimit_FollowsANextLinkOverIt()
    {
        // The library holds a query's own URL to 64,000 characters and lets a next link run to 65,000. A next link
        // ordered by the primary key is 320 characters longer than its query (measured 2026-12-02, #85), so this one is
        // over 64,000, and used to throw after the first page.
        var log = new RequestLog(_fixture.Client.Transport);
        var perId = await UrlLengthAsync(11) - await UrlLengthAsync(10);
        var ids = Ids(10 + (63_900 - await UrlLengthAsync(10)) / perId);

        var rows = await new DataverseClient(log).Query<Account>()
            .Where(a => ids.Contains(a.AccountId))
            .Select(a => a.AccountId)
            .GetAllAsync(pageSize: 2, TestContext.Current.CancellationToken);

        Assert.Equal(_real.Order(), rows.Select(r => r.AccountId).Order());
        Assert.InRange(log.SentUrls[0].Length, 63_000, 64_000);
        Assert.InRange(log.SentUrls[1].Length, 64_001, 65_000);
    }

    [Fact]
    public async Task FetchXml_QueryJustUnderTheLimit_FetchesTheNextPagesWithTheirCookie()
    {
        // A FetchXML page after the first adds the paging cookie: 279 characters when ordered by the primary key.
        var log = new RequestLog(_fixture.Client.Transport);
        var ids = Ids(800);
        var options = new Dataverse.Fluent.Builders.FetchXmlOptions { MaxPageSize = 2 };
        var first = await FetchUrlLengthAsync(ids, options);
        var perId = (first - await FetchUrlLengthAsync(ids[..700], options)) / 100;
        ids = Ids(800 + (63_900 - first) / perId);
        var found = new List<Guid>();

        await foreach (var row in new DataverseClient(log).FetchBuilder<Account>("account", options)
                           .AddAttribute(a => a.AccountId)
                           .AddFilter(a => ids.Contains(a.AccountId))
                           .StreamAsync(TestContext.Current.CancellationToken))
        {
            found.Add(row.AccountId);
        }

        Assert.Equal(_real.Order(), found.Order());
        Assert.InRange(log.SentUrls[0].Length, 63_000, 64_000);
        Assert.InRange(log.SentUrls[1].Length, 64_001, 65_000);
    }

    [Fact]
    public async Task ABatchedUrlAtTheLibrarysLimit_IsAccepted()
    {
        // The longest URL the library sends, 65,000 characters, with nothing percent-encoded, which is the worst case:
        // on 2026-12-02 one of 65,219 worked inside $batch and one of 65,220 failed ("The Uri string is too long").
        var baseUrl = _fixture.Client.Transport!.BaseUrl.TrimEnd('/');
        const string prefix = "accounts?$select=accountid&$filter=name%20ne%20%27";
        var url = prefix + new string('A', 65_000 - baseUrl.Length - 1 - prefix.Length - "%27".Length) + "%27";

        var result = await _fixture.Client.Batch().AddGet(url).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(65_000, baseUrl.Length + 1 + url.Length);
        Assert.True(Assert.Single(result.Results).IsSuccess);
    }

    // The full length of the URL of an OData query on this many IDs.
    private async Task<int> UrlLengthAsync(int total)
    {
        var log = new RequestLog(_fixture.Client.Transport);
        var ids = Ids(total);
        await new DataverseClient(log).Query<Account>().Where(a => ids.Contains(a.AccountId)).Select(a => a.AccountId)
            .PageSize(2).GetPagedAsync(TestContext.Current.CancellationToken);
        return log.SentUrls[0].Length;
    }

    // The full length of the URL of a FetchXML query's first page on these IDs.
    private async Task<int> FetchUrlLengthAsync(List<Guid> ids, Dataverse.Fluent.Builders.FetchXmlOptions options)
    {
        var log = new RequestLog(_fixture.Client.Transport);
        await using var rows = new DataverseClient(log).FetchBuilder<Account>("account", options)
            .AddAttribute(a => a.AccountId)
            .AddFilter(a => ids.Contains(a.AccountId))
            .StreamAsync(TestContext.Current.CancellationToken)
            .GetAsyncEnumerator(TestContext.Current.CancellationToken);
        await rows.MoveNextAsync();
        return log.SentUrls[0].Length;
    }

    [Fact]
    public async Task AQueryUnderTheLimit_IsSentDirectly()
    {
        var log = new RequestLog(_fixture.Client.Transport);
        var ids = Ids(300);

        var rows = await new DataverseClient(log).Query<Account>()
            .Where(a => ids.Contains(a.AccountId))
            .Select(a => a.AccountId)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(RealRecords, rows.Count);
        Assert.DoesNotContain("$batch", log.Urls);
    }

    private sealed class RequestLog(IDataverseTransport inner) : IDataverseTransport
    {
        // The URLs the transport was given ($batch for a batch).
        public List<string> Urls { get; } = [];

        // The full URL of each request as Dataverse receives it: a direct one's, or a batched GET's from the batch body.
        public List<string> SentUrls { get; } = [];

        public string BaseUrl => inner.BaseUrl;

        public async Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Urls.Add(request.Url);
            if (request.Content is null)
            {
                SentUrls.Add(inner.BaseUrl.TrimEnd('/') + "/" + request.Url);
            }
            else
            {
                var body = await request.Content.ReadAsStringAsync(ct);
                for (var at = body.IndexOf("GET ", StringComparison.Ordinal); at >= 0; at = body.IndexOf("GET ", at + 1, StringComparison.Ordinal))
                    SentUrls.Add(body[(at + "GET ".Length)..body.IndexOf(" HTTP/1.1", at, StringComparison.Ordinal)]);
            }

            return await inner.SendAsync(request, ct);
        }
    }
}
