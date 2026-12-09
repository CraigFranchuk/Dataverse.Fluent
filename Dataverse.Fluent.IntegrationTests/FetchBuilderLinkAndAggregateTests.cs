using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests;

// FetchBuilder links (#355) and aggregates (#366) against Dataverse: the FetchXML the builder writes is accepted, and
// the rows are read back. Each test seeds its own accounts and contacts under a unique name and filters to them.
// Records created here are deleted by the fixture when the run ends.
[Collection("Dataverse Integration Tests")]
public class FetchBuilderLinkAndAggregateTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public FetchBuilderLinkAndAggregateTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DataverseEntity("account", "accounts")]
    private sealed class FetchAccount
    {
        [JsonPropertyName("accountid")] public Guid AccountId { get; set; }
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("revenue")] public decimal? Revenue { get; set; }
        [JsonPropertyName("numberofemployees")] public int? NumberOfEmployees { get; set; }
        [DataverseReadOnly][JsonPropertyName("createdon")] public DateTimeOffset? CreatedOn { get; set; }
        [DataverseLookup("primarycontactid", "contacts")] public Guid? PrimaryContact { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class FetchContact
    {
        [JsonPropertyName("contactid")] public Guid ContactId { get; set; }
        [JsonPropertyName("lastname")] public string? LastName { get; set; }
        [JsonPropertyName("jobtitle")] public string? JobTitle { get; set; }
    }

    private sealed class Totals
    {
        [JsonPropertyName("count")] public int? Count { get; set; }
        [JsonPropertyName("countcolumn")] public int? WithEmployees { get; set; }
        [JsonPropertyName("sizes")] public int? Sizes { get; set; }
        [JsonPropertyName("sum")] public decimal? Sum { get; set; }
        [JsonPropertyName("average")] public decimal? Average { get; set; }
        [JsonPropertyName("min")] public decimal? Min { get; set; }
        [JsonPropertyName("max")] public decimal? Max { get; set; }
    }

    private sealed class Group
    {
        [JsonPropertyName("employees")] public int? Employees { get; set; }
        [JsonPropertyName("part")] public System.Text.Json.JsonElement DatePart { get; set; }
        [JsonPropertyName("job")] public string? Job { get; set; }
        [JsonPropertyName("count")] public int? Count { get; set; }
        [JsonPropertyName("sum")] public decimal? Sum { get; set; }
    }

    private sealed class AccountWithContact
    {
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("pc.lastname")] public string? ContactLastName { get; set; }
    }

    // Three accounts: 100 and 200 (one employee each) whose primary contact is the buyer, and 300 (two employees)
    // whose primary contact is the seller.
    private async Task<string> SeedAsync()
    {
        var prefix = $"Fetch {Guid.NewGuid():N} ";
        var buyer = await ContactAsync(prefix + "A", "Buyer");
        var seller = await ContactAsync(prefix + "B", "Seller");

        (decimal Revenue, int Employees, Guid Contact)[] rows = [(100m, 1, buyer), (200m, 1, buyer), (300m, 2, seller)];
        foreach (var (revenue, employees, contact) in rows)
        {
            await _fixture.Client.Entity<FetchAccount>()
                .Set(a => a.Name, prefix + revenue)
                .Set(a => a.Revenue, revenue)
                .Set(a => a.NumberOfEmployees, employees)
                .Set(a => a.PrimaryContact, contact)
                .CreateAsync(Ct);
        }

        return prefix;
    }

    private async Task<Guid> ContactAsync(string lastName, string jobTitle)
        => (await _fixture.Client.Entity<FetchContact>()
            .Set(c => c.LastName, lastName)
            .Set(c => c.JobTitle, jobTitle)
            .CreateAsync(Ct)).Id!.Value;

    private FetchBuilder<FetchAccount> Accounts(string prefix)
        => _fixture.Client.FetchBuilder<FetchAccount>().AddFilter(a => a.Name!.StartsWith(prefix));

    // ────────── Links (#355) ──────────

    [Fact]
    public async Task AddLink_WithAFilter_ReturnsOnlyTheRowsWhoseLinkedRecordMatches()
    {
        var prefix = await SeedAsync();
        var buyer = prefix + "A";

        var accounts = await Accounts(prefix)
            .AddAttribute(a => a.Name)
            .AddLink(a => a.PrimaryContact, (FetchContact c) => c.ContactId, link => link.AddFilter(c => c.LastName == buyer))
            .ExecuteAsync(Ct);

        Assert.Equal([prefix + "100", prefix + "200"], accounts.Select(a => a.Name).Order());
    }

    [Fact]
    public async Task AddLink_WithAnAliasAndAnAttribute_ReadsTheLinkedColumnAsAliasDotAttribute()
    {
        var prefix = await SeedAsync();

        var rows = await Accounts(prefix)
            .AddAttribute(a => a.Name)
            .AddLink(a => a.PrimaryContact, (FetchContact c) => c.ContactId, link => link
                .LinkType(FetchLinkType.Outer)
                .Alias("pc")
                .AddAttribute(c => c.LastName))
            .ExecuteAsync<AccountWithContact>(Ct);

        Assert.Equal(
            [(prefix + "100", prefix + "A"), (prefix + "200", prefix + "A"), (prefix + "300", prefix + "B")],
            rows.OrderBy(r => r.Name).Select(r => (r.Name!, r.ContactLastName!)));
    }

    [Fact]
    public async Task AddLink_FromTheKeyToAChildsLookup_AndNested()
    {
        var prefix = await SeedAsync();
        var buyer = prefix + "A";

        // The buyer, through the accounts that name it as primary contact, and back to the contact again.
        var contacts = await _fixture.Client.FetchBuilder<FetchContact>()
            .AddAttribute(c => c.LastName)
            .Distinct()
            .AddLink(c => c.ContactId, (FetchAccount a) => a.PrimaryContact, link => link
                .AddFilter(a => a.Name!.StartsWith(prefix))
                .AddLink(a => a.PrimaryContact, (FetchContact c) => c.ContactId, nested => nested.AddFilter(c => c.LastName == buyer)))
            .ExecuteAsync(Ct);

        Assert.Equal(buyer, Assert.Single(contacts).LastName);
    }

    // ────────── Aggregates (#366) ──────────

    [Fact]
    public async Task Count_ThroughALinkFilter_CountsTheMatchingRows()
    {
        var prefix = await SeedAsync();
        var buyer = prefix + "A";

        var row = Assert.Single(await Accounts(prefix)
            .Count(a => a.AccountId)
            .AddLink(a => a.PrimaryContact, (FetchContact c) => c.ContactId, link => link.AddFilter(c => c.LastName == buyer))
            .ExecuteAsync<Totals>(Ct));

        Assert.Equal(2, row.Count);
    }

    [Fact]
    public async Task EachAggregate_IsComputedOverTheFilteredRows()
    {
        var prefix = await SeedAsync();

        var row = Assert.Single(await Accounts(prefix)
            .Count(a => a.AccountId)
            .CountColumn(a => a.NumberOfEmployees)
            .CountColumn(a => a.NumberOfEmployees, "sizes", distinct: true)
            .Sum(a => a.Revenue)
            .Average(a => a.Revenue)
            .Min(a => a.Revenue)
            .Max(a => a.Revenue)
            .ExecuteAsync<Totals>(Ct));

        Assert.Equal(3, row.Count);
        Assert.Equal(3, row.WithEmployees);
        Assert.Equal(2, row.Sizes);
        Assert.Equal(600m, row.Sum);
        Assert.Equal(200m, row.Average);
        Assert.Equal(100m, row.Min);
        Assert.Equal(300m, row.Max);
    }

    [Fact]
    public async Task GroupBy_OrderedByAnAlias_ReturnsARowPerGroupInThatOrder()
    {
        var prefix = await SeedAsync();

        var rows = new List<Group>();
        await foreach (var row in Accounts(prefix)
            .GroupBy(a => a.NumberOfEmployees, "employees")
            .Count(a => a.AccountId)
            .Sum(a => a.Revenue)
            .AddOrder("count", descending: true)
            .StreamAsync<Group>(Ct))
        {
            rows.Add(row);
        }

        Assert.Equal([(1, 2, 300m), (2, 1, 300m)], rows.Select(r => (r.Employees ?? 0, r.Count ?? 0, r.Sum ?? 0)));
    }

    // Every part comes back as a number, except a fiscal period, which is text such as "2026-04".
    [Theory]
    [InlineData(FetchDateGrouping.Day, System.Text.Json.JsonValueKind.Number)]
    [InlineData(FetchDateGrouping.Week, System.Text.Json.JsonValueKind.Number)]
    [InlineData(FetchDateGrouping.Month, System.Text.Json.JsonValueKind.Number)]
    [InlineData(FetchDateGrouping.Quarter, System.Text.Json.JsonValueKind.Number)]
    [InlineData(FetchDateGrouping.Year, System.Text.Json.JsonValueKind.Number)]
    [InlineData(FetchDateGrouping.FiscalPeriod, System.Text.Json.JsonValueKind.String)]
    [InlineData(FetchDateGrouping.FiscalYear, System.Text.Json.JsonValueKind.Number)]
    public async Task GroupBy_ADatePart_IsAccepted_AndCoversEveryRow(FetchDateGrouping grouping, System.Text.Json.JsonValueKind kind)
    {
        var prefix = await SeedAsync();

        var rows = await Accounts(prefix)
            .GroupBy(a => a.CreatedOn, grouping, "part")
            .Count(a => a.AccountId)
            .ExecuteAsync<Group>(Ct);

        // The accounts were created seconds apart: one group, or two when the run crosses a boundary of the part.
        Assert.InRange(rows.Count, 1, 2);
        Assert.Equal(3, rows.Sum(r => r.Count));
        TestContext.Current.TestOutputHelper?.WriteLine($"{grouping}: {string.Join(", ", rows.Select(r => r.DatePart.GetRawText()))}");
        Assert.All(rows, r => Assert.Equal(kind, r.DatePart.ValueKind));
    }

    [Fact]
    public async Task AGroupAndAnAggregate_InsideALink_ComeBackUnderTheirAliases()
    {
        var prefix = await SeedAsync();

        var rows = await Accounts(prefix)
            .Count(a => a.AccountId)
            .Sum(a => a.Revenue)
            .AddLink(a => a.PrimaryContact, (FetchContact c) => c.ContactId, link => link.GroupBy(c => c.JobTitle, "job"))
            .AddOrder("job")
            .ExecuteAsync<Group>(Ct);

        Assert.Equal([("Buyer", 2, 300m), ("Seller", 1, 300m)], rows.Select(r => (r.Job!, r.Count ?? 0, r.Sum ?? 0)));
    }

    [Fact]
    public async Task Distinct_WithAnAggregate_IsAccepted()
    {
        var prefix = await SeedAsync();

        var row = Assert.Single(await Accounts(prefix).Count(a => a.AccountId).Distinct().ExecuteAsync<Totals>(Ct));

        Assert.Equal(3, row.Count);
    }

    // The builder refuses these before sending (FetchBuilder.ValidateAggregates). This sends each as raw FetchXML, to
    // confirm that Dataverse refuses it too, so the builder turns away nothing that would have worked.
    [Theory]
    [InlineData("a plain attribute", "<attribute name='name' /><attribute name='accountid' aggregate='count' alias='n' />")]
    [InlineData("no alias", "<attribute name='accountid' aggregate='count' />")]
    [InlineData("the same alias twice", "<attribute name='accountid' aggregate='count' alias='n' /><attribute name='revenue' aggregate='sum' alias='n' />")]
    [InlineData("an order by attribute", "<attribute name='accountid' aggregate='count' alias='n' /><order attribute='name' />")]
    public async Task WhatTheBuilderRefuses_DataverseRefusesToo(string what, string attributes)
    {
        const string fetchAttributes = "";
        // No record is needed: the query is refused, or it would match nothing.
        var prefix = $"Fetch {Guid.NewGuid():N} ";
        var fetchXml =
            $"<fetch aggregate='true'{fetchAttributes}><entity name='account'>{attributes}" +
            $"<filter><condition attribute='name' operator='like' value='{prefix}%' /></filter></entity></fetch>";

        var ex = await Record.ExceptionAsync(() => _fixture.Client.Fetch<Totals>(fetchXml, new FetchXmlOptions { EntitySet = "accounts" }).ExecuteAsync(Ct));

        Assert.True(ex is DataverseException, $"Dataverse accepted an aggregate with {what}: {ex?.Message ?? "no error"}");
    }
}
