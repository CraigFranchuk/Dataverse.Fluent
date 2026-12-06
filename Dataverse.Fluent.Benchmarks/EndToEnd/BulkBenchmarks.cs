using BenchmarkDotNet.Attributes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>
/// A bulk create of 10,000 records in ten requests of 1000.
/// </summary>
/// <remarks>
/// The Allocated column is the total over the call. What the call holds while its first request is on its way, which
/// is what #329 reduced, is a different figure: run the project with <c>bulk-heap</c> to print it (see
/// <see cref="BulkHeldHeap"/>).
/// </remarks>
[MemoryDiagnoser]
public class BulkBenchmarks
{
    private const int Count = 10_000;
    private const int ChunkSize = 1000;

    private List<Account> _accounts = [];
    private byte[] _ids = [];
    private DataverseClient _client = null!;

    [GlobalSetup]
    public async Task Setup()
    {
        _accounts = SampleData.NewAccounts(Count);
        _ids = SampleData.BulkIds(ChunkSize);
        _client = FakeHandler.CreateClient(() => FakeHandler.Json(_ids));

        var result = await Create().ConfigureAwait(false);
        if (!result.AllSucceeded || result.Ids.Count != Count)
            throw new InvalidOperationException("The bulk create did not return an ID for each record.");
    }

    [GlobalCleanup]
    public void Cleanup() => _client.Dispose();

    [Benchmark(Description = "Bulk create of 10,000 records")]
    public Task<BulkResult> Create()
        => _client.Bulk<Account>().ChunkSize(ChunkSize).MaxDegreeOfParallelism(1).CreateAsync(_accounts);
}

/// <summary>
/// Measures the heap a bulk create holds while its first request is on its way: the records still to send, in
/// whatever form the builder keeps them. BenchmarkDotNet reports what was allocated, not what is held, so this is a
/// measurement of its own.
/// </summary>
internal static class BulkHeldHeap
{
    private const int Count = 50_000;
    private const int ChunkSize = 1000;

    public static async Task<double> MeasureMegabytesAsync()
    {
        var accounts = SampleData.NewAccounts(Count);
        var ids = SampleData.BulkIds(ChunkSize);
        long during = 0;
        var first = true;

        using var client = FakeHandler.CreateClient(() =>
        {
            if (first)
            {
                first = false;
                during = Settle();
            }

            return FakeHandler.Json(ids);
        });

        var before = Settle();
        await client.Bulk<Account>().ChunkSize(ChunkSize).MaxDegreeOfParallelism(1).CreateAsync(accounts).ConfigureAwait(false);
        GC.KeepAlive(accounts);

        return (during - before) / 1024.0 / 1024.0;
    }

    private static long Settle()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        return GC.GetTotalMemory(forceFullCollection: true);
    }
}
