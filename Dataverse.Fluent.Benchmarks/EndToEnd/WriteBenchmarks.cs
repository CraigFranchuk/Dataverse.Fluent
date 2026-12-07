using BenchmarkDotNet.Attributes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>
/// Creates and updates of one record, from the builder calls to the response.
/// </summary>
/// <remarks>
/// BenchmarkDotNet runs each benchmark in a process of its own, and the setup serializes no record. So
/// <see cref="SetFourColumnsAndCreate"/> and <see cref="SetConverterColumnAndCreate"/> measure a process that only ever
/// writes with <c>Set</c>: the case #327 fixed, where each call rebuilt the record type's JSON metadata.
/// </remarks>
[MemoryDiagnoser]
public class WriteBenchmarks
{
    private readonly Account _account = SampleData.NewAccount(7);
    private readonly DateTime _dueDate = new(2026, 12, 31, 0, 0, 0, DateTimeKind.Utc);
    private byte[] _record = [];
    private DataverseClient _creates = null!;
    private DataverseClient _updates = null!;

    [GlobalSetup]
    public void Setup()
    {
        _record = SampleData.Record(expand: false);
        _creates = FakeHandler.CreateClient(FakeHandler.Created);
        _updates = FakeHandler.CreateClient(() => FakeHandler.Json(_record));
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _creates.Dispose();
        _updates.Dispose();
    }

    [Benchmark(Description = "Create: Set x4")]
    public Task<DataverseCreateResult<Account>> SetFourColumnsAndCreate()
        => _creates.Entity<Account>()
            .Set(x => x.Name, "Test Account")
            .Set(x => x.Revenue, 100000m)
            .Set(x => x.NumberOfEmployees, 50)
            .Set(x => x.AccountNumber, "ACC-001")
            .CreateAsync();

    [Benchmark(Description = "Create: Set on a [JsonConverter] property")]
    public Task<DataverseCreateResult<Invoice>> SetConverterColumnAndCreate()
        => _creates.Entity<Invoice>()
            .Set(x => x.DueDate, _dueDate)
            .CreateAsync();

    [Benchmark(Description = "Create: SetFrom")]
    public Task<DataverseCreateResult<Account>> SetFromAndCreate()
        => _creates.Entity<Account>().SetFrom(_account).CreateAsync();

    [Benchmark(Description = "Update, returning the record")]
    public Task<Account?> UpdateReturningRecord()
        => _updates.Entity<Account>(SampleData.Id(7))
            .Set(x => x.Name, "New name")
            .ReturnRepresentation()
            .UpdateAsync();
}
