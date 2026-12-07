using System.Text.Json.Serialization;
using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests;

// AggregateBuilder against Dataverse: the $apply it builds is accepted, and the rows are read back (#108). Each test seeds
// its own accounts under a unique name and filters to them. Records created here are deleted by the fixture when the run
// ends.
[Collection("Dataverse Integration Tests")]
public class AggregateTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public AggregateTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Totals
    {
        [JsonPropertyName("total")] public decimal? Total { get; set; }
        [JsonPropertyName("average")] public decimal? Average { get; set; }
        [JsonPropertyName("lowest")] public decimal? Lowest { get; set; }
        [JsonPropertyName("highest")] public decimal? Highest { get; set; }
        [JsonPropertyName("sizes")] public int? Sizes { get; set; }
        [JsonPropertyName("n")] public int? Count { get; set; }
    }

    private sealed class BySize
    {
        [JsonPropertyName("numberofemployees")] public int? NumberOfEmployees { get; set; }
        [JsonPropertyName("total")] public decimal? Total { get; set; }
        [JsonPropertyName("n")] public int? Count { get; set; }
    }

    private async Task<string> SeedAsync()
    {
        var prefix = $"Agg {Guid.NewGuid():N} ";
        (decimal Revenue, int Employees)[] rows = [(100m, 1), (200m, 1), (300m, 2)];
        foreach (var (revenue, employees) in rows)
        {
            await _fixture.Client.Entity<Account>()
                .Set(a => a.Name, prefix + revenue)
                .Set(a => a.Revenue, revenue)
                .Set(a => a.NumberOfEmployees, employees)
                .CreateAsync(Ct);
        }

        return prefix;
    }

    [Fact]
    public async Task EachAggregate_IsComputedOverTheFilteredRows()
    {
        var prefix = await SeedAsync();

        var row = Assert.Single(await _fixture.Client.Aggregate<Account>()
            .Where(a => a.Name.StartsWith(prefix))
            .Sum(a => a.Revenue, "total")
            .Average(a => a.Revenue, "average")
            .Min(a => a.Revenue, "lowest")
            .Max(a => a.Revenue, "highest")
            .CountDistinct(a => a.NumberOfEmployees, "sizes")
            .Count("n")
            .GetListAsync<Totals>(Ct));

        Assert.Equal(600m, row.Total);
        Assert.Equal(200m, row.Average);
        Assert.Equal(100m, row.Lowest);
        Assert.Equal(300m, row.Highest);
        Assert.Equal(2, row.Sizes);
        Assert.Equal(3, row.Count);
    }

    [Fact]
    public async Task GroupBy_ReturnsARowPerGroup()
    {
        var prefix = await SeedAsync();

        var rows = await _fixture.Client.Aggregate<Account>()
            .Where(a => a.Name.StartsWith(prefix))
            .GroupBy(a => a.NumberOfEmployees)
            .Sum(a => a.Revenue, "total")
            .Count("n")
            .GetListAsync<BySize>(Ct);

        Assert.Equal(
            [(1, 300m, 2), (2, 300m, 1)],
            rows.OrderBy(r => r.NumberOfEmployees).Select(r => (r.NumberOfEmployees ?? 0, r.Total ?? 0, r.Count ?? 0)));
    }

    private sealed class ByState
    {
        [JsonPropertyName("statecode")] public int? StateCode { get; set; }
        [JsonPropertyName("statecode@OData.Community.Display.V1.FormattedValue")] public string? State { get; set; }
        [JsonPropertyName("n")] public int? Count { get; set; }
    }

    [Fact]
    public async Task IncludeFormattedValues_ReadsTheLabelOfAGroupedChoice()
    {
        // Read-only: groups existing accounts by state.
        var rows = await _fixture.Client.Aggregate<Account>()
            .Where(a => a.Name.StartsWith("A"))
            .GroupBy(a => a.StateCode)
            .Count("n")
            .IncludeFormattedValues()
            .GetListAsync<ByState>(Ct);

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(r.State), $"statecode {r.StateCode} has no label."));
        Assert.Contains(rows, r => r.StateCode == 0 && r.State == "Active");
    }

    [EntitySet("accounts")]
    private sealed class CurrencyAccount
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("statecode")] public int StateCode { get; set; }
        [JsonPropertyName("transactioncurrencyid")] public Currency? Currency { get; set; }
    }

    [DataverseEntity("transactioncurrency", "transactioncurrencies")]
    private sealed class Currency
    {
        [JsonPropertyName("currencyname")] public string? CurrencyName { get; set; }
    }

    private sealed class ByCurrency
    {
        [JsonPropertyName("statecode")] public int? StateCode { get; set; }
        [JsonPropertyName("transactioncurrency_currencyname")] public string? CurrencyName { get; set; }
        [JsonPropertyName("n")] public int? Count { get; set; }
    }

    [Fact]
    public async Task GroupBy_AColumnOfARelatedRecord_CountsTheRecordsThatHaveOne()
    {
        // Read-only: groups existing accounts named A... by state and currency name, through the currency lookup.
        var withCurrency = Assert.Single(await _fixture.Client.Aggregate<Account>()
            .Where("startswith(name,'A') and _transactioncurrencyid_value ne null")
            .Count("n")
            .GetListAsync<ByCurrency>(Ct)).Count;

        var rows = await _fixture.Client.Aggregate<CurrencyAccount>()
            .Where(a => a.Name!.StartsWith("A"))
            .GroupBy(a => new { a.StateCode, a.Currency!.CurrencyName })
            .Count("n")
            .GetListAsync<ByCurrency>(Ct);

        Assert.NotEmpty(rows);
        Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(r.CurrencyName)));
        Assert.Equal(withCurrency, rows.Sum(r => r.Count));
    }

    [Fact]
    public async Task AnAggregateOverNoRows_IsReadIntoNullableProperties()
    {
        // Whatever Dataverse returns for an empty set (see Contracts/AggregateContractTests), a result type with nullable
        // properties reads it.
        var rows = await _fixture.Client.Aggregate<Account>()
            .Where(a => a.Name == $"Agg none {Guid.NewGuid():N}")
            .Sum(a => a.Revenue, "total")
            .Max(a => a.Revenue, "highest")
            .GetListAsync<Totals>(Ct);

        Assert.True(rows.Count <= 1);
        Assert.All(rows, r => Assert.True(r.Total is null or 0m));
    }
}
