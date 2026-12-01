using System.Reflection;
using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests;

// A multi-select choice column mapped as a list of its values (issue #33), through the client. Needs
// Dataverse:IncidentMultiSelectColumn; see Contracts/MultiSelectContractTests for what Dataverse does underneath.
// Records are deleted by the fixture when the run ends.
[Collection("Dataverse Integration Tests")]
public class MultiSelectTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public MultiSelectTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [DataverseEntity("incident", "incidents")]
    public class MultiSelectCase
    {
        public Guid? IncidentId { get; set; }

        public string? Title { get; set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public DataverseReference? CustomerId { get; set; }

        // Named by ColumnResolver: the column is the one the environment has.
        public List<int>? Values { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        public string? Name { get; set; }
    }

    // Maps MultiSelectCase.Values to the configured column, and answers for nothing else.
    private sealed class ColumnResolver(string column) : IDataverseNameResolver
    {
        public string? ResolvePropertyName(MemberInfo member)
            => member.DeclaringType == typeof(MultiSelectCase) && member.Name == nameof(MultiSelectCase.Values) ? column : null;

        public string? ResolveEntitySetName(Type type) => null;
    }

    private static readonly object Registration = new();
    private static bool _registered;

    private string RequireColumn()
    {
        var column = _fixture.Configuration.IncidentMultiSelectColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column), "Set Dataverse:IncidentMultiSelectColumn to a multi-select choice column on Incident.");
        lock (Registration)
        {
            if (!_registered)
            {
                DataverseTypeMapping.RegisterResolver(new ColumnResolver(column!));
                _registered = true;
            }
        }

        return column!;
    }

    private async Task<(int A, int B)> TwoOptionsAsync(string column)
    {
        var metadata = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"EntityDefinitions(LogicalName='incident')/Attributes(LogicalName='{column}')/Microsoft.Dynamics.CRM.MultiSelectPicklistAttributeMetadata" +
            "?$select=LogicalName&$expand=OptionSet($select=Options),GlobalOptionSet($select=Options)",
            ct: TestContext.Current.CancellationToken);
        var options = (metadata["OptionSet"] ?? metadata["GlobalOptionSet"])!["Options"]!.AsArray().Select(o => (int)o!["Value"]!).ToList();
        return (options[0], options[1]);
    }

    private async Task<Guid> CreateCaseAsync(List<int>? values)
    {
        var ct = TestContext.Current.CancellationToken;
        var account = await _fixture.Client.Entity<Account>().SetFrom(new Account { Name = $"Multi-select {Guid.NewGuid():N}" }).CreateAsync(ct);
        var created = await _fixture.Client.Entity<MultiSelectCase>().SetFrom(new MultiSelectCase
        {
            Title = $"Multi-select {Guid.NewGuid():N}",
            CustomerId = new DataverseReference("account", account.Id!.Value),
            Values = values
        }).CreateAsync(ct);
        return created.Id!.Value;
    }

    private Task<MultiSelectCase?> RetrieveAsync(Guid id)
        => _fixture.Client.Entity<MultiSelectCase>(id).Select(c => c.Values).RetrieveAsync(TestContext.Current.CancellationToken);

    [Fact]
    public async Task Values_AreWrittenAndRead_AndAnEmptyListClearsThem()
    {
        var column = RequireColumn();
        var (a, b) = await TwoOptionsAsync(column);
        var ct = TestContext.Current.CancellationToken;

        var id = await CreateCaseAsync([b, a]);
        var created = await RetrieveAsync(id);
        await _fixture.Client.Entity<MultiSelectCase>(id).Set(c => c.Values, [a]).UpdateAsync(ct);
        var updated = await RetrieveAsync(id);
        await _fixture.Client.Entity<MultiSelectCase>(id).SetFrom(new MultiSelectCase { Values = [] }).UpdateAsync(ct);
        var cleared = await RetrieveAsync(id);

        Assert.Equal([a, b], created!.Values);
        Assert.Equal([a], updated!.Values);
        Assert.Null(cleared!.Values);
    }

    [Fact]
    public async Task Contains_FindsTheRecord_OnceDataverseHasIndexedIt()
    {
        var column = RequireColumn();
        var (a, b) = await TwoOptionsAsync(column);
        var ct = TestContext.Current.CancellationToken;
        var id = await CreateCaseAsync([a]);

        // Dataverse indexes the values for search after the write, within seconds (see MultiSelectContractTests).
        List<MultiSelectCase> withA = [];
        for (var attempt = 0; attempt < 12 && withA.Count == 0; attempt++)
        {
            if (attempt > 0)
                await Task.Delay(TimeSpan.FromSeconds(5), ct);
            withA = await _fixture.Client.Query<MultiSelectCase>()
                .Where(c => c.IncidentId == id && c.Values!.Contains(a))
                .GetListAsync(ct);
        }

        var withB = await _fixture.Client.Query<MultiSelectCase>().Where(c => c.IncidentId == id && c.Values!.Contains(b)).GetListAsync(ct);
        var withoutB = await _fixture.Client.Query<MultiSelectCase>().Where(c => c.IncidentId == id && !c.Values!.Contains(b)).GetListAsync(ct);
        var byFetch = await _fixture.Client.FetchBuilder<MultiSelectCase>()
            .AddAttributes(c => new { c.IncidentId, c.Values })
            .AddFilter(c => c.IncidentId == id)
            .AddFilter(c => c.Values!.Contains(a))
            .ExecuteAsync(ct);

        Assert.Equal([a], Assert.Single(withA).Values);
        Assert.Empty(withB);
        Assert.Single(withoutB);
        Assert.Equal([a], Assert.Single(byFetch).Values);
    }
}
