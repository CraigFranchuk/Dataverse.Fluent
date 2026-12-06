using BenchmarkDotNet.Attributes;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>
/// One page of a query, from the builder calls to the deserialized list. With an expand the page is also checked for
/// collections that Dataverse cut short, which is the path #328 changed.
/// </summary>
[MemoryDiagnoser]
public class QueryBenchmarks
{
    private byte[] _page = [];
    private DataverseClient _client = null!;

    /// <summary>The records in the page. 5000 is the most Dataverse returns in one.</summary>
    [Params(100, 5000)]
    public int Rows { get; set; }

    [GlobalSetup(Target = nameof(QueryPage))]
    public Task SetupPage() => SetupAsync(expand: false, QueryPage);

    [GlobalSetup(Target = nameof(QueryPageWithExpand))]
    public Task SetupExpandedPage() => SetupAsync(expand: true, QueryPageWithExpand);

    private async Task SetupAsync(bool expand, Func<Task<List<Account>>> benchmark)
    {
        _page = SampleData.Page(Rows, expand);
        _client = FakeHandler.CreateClient(() => FakeHandler.Json(_page));

        // The benchmark must read what it is given: a page that no longer parses would be measured as a fast one.
        var accounts = await benchmark().ConfigureAwait(false);
        if (accounts.Count != Rows || (accounts[0].Contacts?.Count ?? 0) != (expand ? 2 : 0))
            throw new InvalidOperationException("The sample page was not read as expected.");
    }

    [GlobalCleanup]
    public void Cleanup() => _client.Dispose();

    [Benchmark(Description = "Query page")]
    public Task<List<Account>> QueryPage()
        => _client.Query<Account>().Select(x => new { x.Name, x.Revenue }).Top(Rows).GetListAsync();

    [Benchmark(Description = "Query page, with an expand")]
    public Task<List<Account>> QueryPageWithExpand()
        => _client.Query<Account>()
            .Select(x => new { x.Name, x.Revenue })
            .Expand(x => x.Contacts, contacts => contacts.Select(c => c.FullName))
            .Top(Rows)
            .GetListAsync();
}
