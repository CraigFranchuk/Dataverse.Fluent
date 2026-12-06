using BenchmarkDotNet.Attributes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>A <c>$batch</c> of 1000 requests: building the multipart body, and reading the multipart response.</summary>
[MemoryDiagnoser]
public class BatchBenchmarks
{
    private const int Count = 1000;

    private List<Account> _accounts = [];
    private byte[] _response = [];
    private string _boundary = "";
    private DataverseClient _client = null!;
    private IDataverseClient _withOptions = null!;

    [GlobalSetup(Targets = [nameof(Creates), nameof(CreatesWithOptions)])]
    public Task SetupCreates() => SetupAsync(SampleData.BatchCreateResponse(Count), Creates);

    [GlobalSetup(Target = nameof(Retrieves))]
    public Task SetupRetrieves() => SetupAsync(SampleData.BatchRetrieveResponse(Count), Retrieves);

    private async Task SetupAsync((byte[] Body, string Boundary) response, Func<Task<BatchResult>> benchmark)
    {
        (_response, _boundary) = response;
        _accounts = SampleData.NewAccounts(Count);
        _client = FakeHandler.CreateClient(() => FakeHandler.Multipart(_response, _boundary));
        _withOptions = _client.WithOptions(new DataverseRequestOptions { BypassPowerAutomateFlows = true });

        // The benchmark must read what it is given: a response that no longer parses would be measured as a fast one.
        var result = await benchmark().ConfigureAwait(false);
        if (result.Results.Count != Count || !result.AllSucceeded)
            throw new InvalidOperationException("The sample batch response was not read as expected.");
    }

    [GlobalCleanup]
    public void Cleanup() => _client.Dispose();

    [Benchmark(Description = "Batch of 1000 creates")]
    public Task<BatchResult> Creates() => CreateAll(_client);

    /// <summary>The same batch through <c>WithOptions</c>, which adds its headers to every part.</summary>
    [Benchmark(Description = "Batch of 1000 creates, through WithOptions")]
    public Task<BatchResult> CreatesWithOptions() => CreateAll(_withOptions);

    /// <summary>A response of about 1 MB: 1000 parts, each with a record.</summary>
    [Benchmark(Description = "Batch of 1000 retrieves")]
    public Task<BatchResult> Retrieves()
    {
        var batch = _client.Batch();
        for (var i = 0; i < Count; i++)
            batch.AddRetrieve<Account>(SampleData.Id(i), "name", "revenue");
        return batch.ExecuteAsync();
    }

    private Task<BatchResult> CreateAll(IDataverseClient client)
    {
        var batch = client.Batch();
        foreach (var account in _accounts)
            batch.AddCreate(account);
        return batch.ExecuteAsync();
    }
}
