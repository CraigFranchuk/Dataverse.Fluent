using BenchmarkDotNet.Attributes;
using Dataverse.Fluent.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>Retrieves of one record and a page of changes, from the builder calls to the deserialized result.</summary>
[MemoryDiagnoser]
public class ReadBenchmarks
{
    private const int DeltaRows = 2000;

    private byte[] _body = [];
    private DataverseClient _client = null!;
    private ServiceProvider? _provider;
    private IServiceScope? _scope;
    private IDataverseClient _injected = null!;

    [GlobalSetup(Targets = [nameof(RetrieveOne), nameof(RetrieveOneThroughDependencyInjection)])]
    public void SetupRecord() => Setup(SampleData.Record(expand: false));

    [GlobalSetup(Target = nameof(RetrieveOneWithExpand))]
    public void SetupExpandedRecord() => Setup(SampleData.Record(expand: true));

    [GlobalSetup(Target = nameof(DeltaPage))]
    public async Task SetupDelta()
    {
        Setup(SampleData.Delta(DeltaRows));

        // The benchmark must read what it is given: a page that no longer parses would be measured as a fast one.
        var changes = await DeltaPage().ConfigureAwait(false);
        if (changes.Value.Count != DeltaRows * 19 / 20 || changes.Deleted.Count != DeltaRows / 20)
            throw new InvalidOperationException("The sample delta page was not read as expected.");
    }

    private void Setup(byte[] body)
    {
        _body = body;
        _client = FakeHandler.CreateClient(() => FakeHandler.Json(_body));

        // The client as AddDataverseClient builds it: the resilience and authentication handlers are in the pipeline.
        var services = new ServiceCollection();
        services.AddDataverseClient(FakeHandler.BaseUrl, () => Task.FromResult("bench-token"))
            .ConfigurePrimaryHttpMessageHandler(() => new FakeHandler(() => FakeHandler.Json(_body)));
        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        _injected = _scope.ServiceProvider.GetRequiredService<IDataverseClient>();
    }

    [GlobalCleanup]
    public void Cleanup()
    {
        _client.Dispose();
        _scope?.Dispose();
        _provider?.Dispose();
    }

    [Benchmark(Description = "Retrieve one record")]
    public Task<Account?> RetrieveOne()
        => _client.Entity<Account>(SampleData.Id(7)).Select(x => new { x.Name, x.Revenue }).RetrieveAsync();

    [Benchmark(Description = "Retrieve one record, through AddDataverseClient")]
    public Task<Account?> RetrieveOneThroughDependencyInjection()
        => _injected.Entity<Account>(SampleData.Id(7)).Select(x => new { x.Name, x.Revenue }).RetrieveAsync();

    [Benchmark(Description = "Retrieve one record, with an expand")]
    public Task<Account?> RetrieveOneWithExpand()
        => _client.Entity<Account>(SampleData.Id(7))
            .Select(x => new { x.Name, x.Revenue })
            .Expand(x => x.Contacts, contacts => contacts.Select(c => c.FullName))
            .RetrieveAsync();

    [Benchmark(Description = "Delta page, 2000 rows")]
    public Task<DeltaResults<Account>> DeltaPage()
        => _client.Delta<Account>().Select(x => new { x.Name, x.Revenue }).ExecuteAsync();
}
