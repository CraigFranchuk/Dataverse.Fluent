using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests;

// WhereAny and AddFilterAny against Dataverse (#116). Read-only: the records matching any of a run-time list of name
// prefixes, together with another condition, are counted member by member with an aggregate, and each path must return
// exactly that many, all matching.
[Collection("Dataverse Integration Tests")]
public class WhereAnyTests : IClassFixture<DataverseTestFixture>
{
    // Name prefixes with active accounts in the reference environment; the tests skip when none match.
    private static readonly string[] Prefixes = ["Ab", "Ac", "Ad"];

    private readonly DataverseTestFixture _fixture;

    public WhereAnyTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class CountRow
    {
        [JsonPropertyName("n")]
        public int? Count { get; set; }
    }

    private static List<Expression<Func<Account, bool>>> StartsWithAny()
        => [.. Prefixes.Select(p => (Expression<Func<Account, bool>>)(a => a.Name.StartsWith(p)))];

    private static bool Matches(Account a) => a.StateCode == 0 && Prefixes.Any(p => a.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase));

    // The active accounts named with each prefix, counted one prefix at a time.
    private async Task<int> ExpectedAsync()
    {
        var total = 0;
        foreach (var prefix in Prefixes)
        {
            var row = Assert.Single(await _fixture.Client.Aggregate<Account>()
                .Where(a => a.StateCode == 0 && a.Name.StartsWith(prefix))
                .Count("n")
                .GetListAsync<CountRow>(Ct));
            total += row.Count ?? 0;
        }

        Assert.SkipWhen(total == 0, $"No active account starts with {string.Join(", ", Prefixes)}.");
        return total;
    }

    [Fact]
    public async Task Query_WhereAny_ReturnsExactlyTheRecordsMatchingAnyMember()
    {
        var expected = await ExpectedAsync();

        var rows = await _fixture.Client.Query<Account>()
            .Select(a => new { a.AccountId, a.Name, a.StateCode })
            .Where(a => a.StateCode == 0)
            .WhereAny(StartsWithAny())
            .GetAllAsync(ct: Ct);

        Assert.Equal(expected, rows.Count);
        Assert.All(rows, a => Assert.True(Matches(a), $"{a.Name} ({a.StateCode}) does not match."));
        Assert.Equal(rows.Count, rows.Select(a => a.AccountId).Distinct().Count());
    }

    [Fact]
    public async Task Fetch_AddFilterAny_ReturnsExactlyTheRecordsMatchingAnyMember()
    {
        var expected = await ExpectedAsync();

        var rows = await _fixture.Client.FetchBuilder<Account>("account")
            .AddAttributes(a => new { a.AccountId, a.Name, a.StateCode })
            .AddFilter(a => a.StateCode == 0)
            .AddFilterAny(StartsWithAny())
            .ExecuteAsync(Ct);

        Assert.Equal(expected, rows.Count);
        Assert.All(rows, a => Assert.True(Matches(a), $"{a.Name} ({a.StateCode}) does not match."));
    }

    [Fact]
    public async Task Aggregate_WhereAny_CountsExactlyTheRecordsMatchingAnyMember()
    {
        var expected = await ExpectedAsync();

        var row = Assert.Single(await _fixture.Client.Aggregate<Account>()
            .Where(a => a.StateCode == 0)
            .WhereAny(StartsWithAny())
            .Count("n")
            .GetListAsync<CountRow>(Ct));

        Assert.Equal(expected, row.Count);
    }
}
