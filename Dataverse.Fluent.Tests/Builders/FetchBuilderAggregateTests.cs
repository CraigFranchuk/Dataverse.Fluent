using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>Tests the aggregate queries of <see cref="FetchBuilder{T}"/> (#366).</summary>
public class FetchBuilderAggregateTests
{
    private readonly TestHttpMessageHandler _handler = new();
    private readonly DataverseClient _client;

    public FetchBuilderAggregateTests()
    {
        _client = new DataverseClient("https://test.api.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(_handler));
    }

    private FetchBuilder<Message> Fetch() => _client.FetchBuilder<Message>();

    [Fact]
    public async Task Count_WithAFilterAndALink_BuildsTheAggregate_AndReturnsTheCount()
    {
        _handler.AddJsonResponse(_ => true, new { value = new[] { new { count = 7 } } });

        var builder = Fetch()
            .Count(m => m.MessageId)
            .AddFilter(m => m.IsArchived == false)
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link
                .AddFilter(a => a.PortalEmployerId == "E-1001"));
        var fetchXml = builder.BuildFetchXml();
        var rows = await builder.ExecuteAsync<CountRow>(TestContext.Current.CancellationToken);

        Assert.Equal(
            "<fetch aggregate=\"true\"><entity name=\"new_message\">" +
            "<attribute name=\"new_messageid\" aggregate=\"count\" alias=\"count\" />" +
            "<filter type=\"and\"><condition attribute=\"new_isarchived\" operator=\"eq\" value=\"0\" /></filter>" +
            "<link-entity name=\"account\" from=\"accountid\" to=\"new_employerlookup\" link-type=\"inner\">" +
            "<filter type=\"and\"><condition attribute=\"new_portalemployerid\" operator=\"eq\" value=\"E-1001\" /></filter>" +
            "</link-entity></entity></fetch>",
            fetchXml);
        Assert.Equal(7, Assert.Single(rows).Count);

        // The row type has no table: the query goes to the entity set of the table it reads.
        Assert.Contains("/new_messages?fetchXml=", Assert.Single(_handler.Requests).DecodedUrl);
    }

    [Fact]
    public void EachFunction_WritesItsAggregate()
    {
        var fetchXml = Fetch()
            .Count(m => m.MessageId, "rows")
            .CountColumn(m => m.Subject, "subjects")
            .CountColumn(m => m.Subject, "different", distinct: true)
            .Sum(m => m.Size, "total")
            .Average(m => m.Size, "mean")
            .Min(m => m.Size, "smallest")
            .Max(m => m.Size, "largest")
            .BuildFetchXml();

        Assert.Contains("<fetch aggregate=\"true\">", fetchXml);
        Assert.Contains("<attribute name=\"new_messageid\" aggregate=\"count\" alias=\"rows\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_subject\" aggregate=\"countcolumn\" alias=\"subjects\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_subject\" aggregate=\"countcolumn\" distinct=\"true\" alias=\"different\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"sum\" alias=\"total\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"avg\" alias=\"mean\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"min\" alias=\"smallest\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"max\" alias=\"largest\" />", fetchXml);
    }

    [Fact]
    public void WithoutAnAlias_AnAggregateIsNamedAfterItsMethod()
    {
        var fetchXml = Fetch()
            .Count(m => m.MessageId)
            .CountColumn(m => m.Subject, distinct: true)
            .Sum(m => m.Size)
            .Average(m => m.Size)
            .Min(m => m.Size)
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link.Max(a => a.Revenue))
            .AddOrder("count")
            .BuildFetchXml();

        Assert.Contains("<attribute name=\"new_messageid\" aggregate=\"count\" alias=\"count\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_subject\" aggregate=\"countcolumn\" distinct=\"true\" alias=\"countcolumn\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"sum\" alias=\"sum\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"avg\" alias=\"average\" />", fetchXml);
        Assert.Contains("<attribute name=\"new_size\" aggregate=\"min\" alias=\"min\" />", fetchXml);
        Assert.Contains("<attribute name=\"revenue\" aggregate=\"max\" alias=\"max\" />", fetchXml);
    }

    [Fact]
    public void TheSameFunctionTwice_WithoutAliases_SaysToNameThem()
    {
        var builder = Fetch().Sum(m => m.Size).Sum(m => m.MessageId);

        var ex = Assert.Throws<InvalidOperationException>(builder.BuildFetchXml);

        Assert.Contains("alias 'sum' is used more than once", ex.Message);
    }

    [Fact]
    public void GroupBy_AColumn_ALookup_AndOrderByAlias()
    {
        var fetchXml = Fetch()
            .GroupBy(m => m.Employer, "employer")
            .Count(m => m.MessageId, "count")
            .AddOrder("count", descending: true)
            .AddOrder("employer")
            .Top(10)
            .BuildFetchXml();

        Assert.Equal(
            "<fetch top=\"10\" aggregate=\"true\"><entity name=\"new_message\">" +
            "<attribute name=\"new_employerlookup\" groupby=\"true\" alias=\"employer\" />" +
            "<attribute name=\"new_messageid\" aggregate=\"count\" alias=\"count\" />" +
            "<order alias=\"count\" descending=\"true\" /><order alias=\"employer\" /></entity></fetch>",
            fetchXml);
    }

    [Theory]
    [InlineData(FetchDateGrouping.Day, "day")]
    [InlineData(FetchDateGrouping.Week, "week")]
    [InlineData(FetchDateGrouping.Month, "month")]
    [InlineData(FetchDateGrouping.Quarter, "quarter")]
    [InlineData(FetchDateGrouping.Year, "year")]
    [InlineData(FetchDateGrouping.FiscalPeriod, "fiscal-period")]
    [InlineData(FetchDateGrouping.FiscalYear, "fiscal-year")]
    public void GroupBy_ADatePart_WritesTheDateGrouping(FetchDateGrouping grouping, string expected)
    {
        var fetchXml = Fetch().GroupBy(m => m.SentOn, grouping, "sent").Count(m => m.MessageId, "count").BuildFetchXml();

        Assert.Contains($"<attribute name=\"new_senton\" groupby=\"true\" dategrouping=\"{expected}\" alias=\"sent\" />", fetchXml);
    }

    [Fact]
    public void AnAggregateAndAGroup_InsideALink_MakeTheQueryAnAggregate()
    {
        var fetchXml = Fetch()
            .Count(m => m.MessageId, "count")
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link
                .GroupBy(a => a.Name, "employer")
                .GroupBy(a => a.CreatedOn, FetchDateGrouping.Year, "since")
                .Max(a => a.Revenue, "revenue")
                .CountColumn(a => a.PortalEmployerId, "ids", distinct: true)
                .Sum(a => a.Revenue, "sum").Average(a => a.Revenue, "avg").Min(a => a.Revenue, "min").Count(a => a.AccountId, "accounts"))
            .AddOrder("employer")
            .BuildFetchXml();

        Assert.StartsWith("<fetch aggregate=\"true\">", fetchXml);
        Assert.Contains(
            "<link-entity name=\"account\" from=\"accountid\" to=\"new_employerlookup\" link-type=\"inner\">" +
            "<attribute name=\"name\" groupby=\"true\" alias=\"employer\" />" +
            "<attribute name=\"createdon\" groupby=\"true\" dategrouping=\"year\" alias=\"since\" />" +
            "<attribute name=\"revenue\" aggregate=\"max\" alias=\"revenue\" />" +
            "<attribute name=\"new_portalemployerid\" aggregate=\"countcolumn\" distinct=\"true\" alias=\"ids\" />",
            fetchXml);

        // The order by an alias of the link is written inside the link, where Dataverse looks for it.
        Assert.EndsWith("<order alias=\"employer\" /></link-entity></entity></fetch>", fetchXml);
    }

    [Fact]
    public void Distinct_WithAnAggregate_IsWritten()
    {
        // Dataverse accepts distinct on an aggregate fetch (checked 2026-12-09).
        var fetchXml = Fetch().Count(m => m.MessageId).Distinct().BuildFetchXml();

        Assert.StartsWith("<fetch distinct=\"true\" aggregate=\"true\">", fetchXml);
    }

    [Fact]
    public void AnAggregateOnlyInANestedLink_IsFoundToo()
    {
        var fetchXml = _client.FetchBuilder<Employer>()
            .AddLink(a => a.AccountId, (Message m) => m.Employer, link => link
                .AddLink(m => m.Employer, (Employer a) => a.AccountId, nested => nested.Count(a => a.AccountId, "count")))
            .BuildFetchXml();

        Assert.StartsWith("<fetch aggregate=\"true\">", fetchXml);
    }

    public static TheoryData<string, Func<FetchBuilder<Message>, FetchBuilder<Message>>, string> Rejected() => new()
    {
        { "attribute", b => b.Count(m => m.MessageId, "count").AddAttribute(m => m.Subject), "cannot also read plain attributes" },
        { "attributes", b => b.AddAttributes(m => new { m.Subject, m.Size }).Sum(m => m.Size, "total"), "cannot also read plain attributes" },
        { "all attributes", b => b.AddAllAttributes().GroupBy(m => m.Subject, "subject"), "cannot also read plain attributes" },
        { "link attribute", b => b.Count(m => m.MessageId, "count").AddLink(m => m.Employer, (Employer a) => a.AccountId, l => l.Alias("e").AddAttribute(a => a.Name)), "cannot also read plain attributes" },
        { "order by attribute", b => b.Count(m => m.MessageId, "count").AddOrder(m => m.Subject), "ordered by alias, not by attribute ('new_subject')" },
        { "same alias", b => b.Count(m => m.MessageId, "n").Sum(m => m.Size, "n"), "alias 'n' is used more than once" },
        { "same alias in a link", b => b.Count(m => m.MessageId, "n").AddLink(m => m.Employer, (Employer a) => a.AccountId, l => l.GroupBy(a => a.Name, "n")), "alias 'n' is used more than once" },
        { "order by an unknown alias", b => b.Count(m => m.MessageId, "count").AddOrder("total"), "'total', which is not the alias of an aggregate or a group (count)" },
        { "order by alias without an aggregate", b => b.AddAttribute(m => m.Subject).AddOrder("subject"), "has no aggregate or group" },
    };

    [Theory]
    [MemberData(nameof(Rejected))]
    public void ACombinationDataverseRefuses_ThrowsWhenTheFetchXmlIsBuilt(string name, Func<FetchBuilder<Message>, FetchBuilder<Message>> build, string expected)
    {
        var builder = build(Fetch());

        var ex = Assert.Throws<InvalidOperationException>(builder.BuildFetchXml);

        Assert.Contains(expected, ex.Message);
        Assert.NotNull(name);
    }

    [Fact]
    public void AnAlias_MustBeGiven_AndBeAName()
    {
        Assert.Throws<ArgumentException>(() => Fetch().Count(m => m.MessageId, " "));
        Assert.Throws<ArgumentException>(() => Fetch().Sum(m => m.Size, ""));
        Assert.Throws<ArgumentNullException>(() => Fetch().GroupBy(m => m.Subject, null!));
        Assert.Throws<ArgumentException>(() => Fetch().GroupBy(m => m.Subject, "a.b"));
        Assert.Throws<ArgumentException>(() => Fetch().AddOrder("a b"));
        Assert.Throws<ArgumentException>(() => Fetch().AddOrder("count").AddOrder("count", descending: true));
        Assert.Throws<ArgumentNullException>(() => Fetch().Count<Guid>(null!, "count"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Fetch().GroupBy(m => m.SentOn, (FetchDateGrouping)99, "sent"));
    }

    [Fact]
    public async Task AnAggregate_ReadAsTheTablesOwnType_Throws()
    {
        var ct = TestContext.Current.CancellationToken;

        var execute = await Assert.ThrowsAsync<InvalidOperationException>(() => Fetch().Count(m => m.MessageId, "count").ExecuteAsync(ct));
        var stream = Assert.Throws<InvalidOperationException>(() => Fetch().Count(m => m.MessageId, "count").StreamAsync(ct));

        Assert.Contains("ExecuteAsync<TResult>()", execute.Message);
        Assert.Contains("StreamAsync<TResult>()", stream.Message);
        Assert.Empty(_handler.Requests);
    }

    [Fact]
    public async Task StreamAsync_OfAResultType_ReadsGroups_AndHonoursTheEntitySetOption()
    {
        _handler.AddJsonResponse(_ => true, new { value = new object[] { new { subject = "A", count = 2 }, new { subject = "B", count = 1 } } });

        var rows = new List<CountRow>();
        await foreach (var row in _client.FetchBuilder<Message>("new_archive", new FetchXmlOptions { EntitySet = "new_archives" })
            .GroupBy(m => m.Subject, "subject").Count(m => m.MessageId, "count")
            .StreamAsync<CountRow>(TestContext.Current.CancellationToken))
        {
            rows.Add(row);
        }

        Assert.Equal(["A", "B"], rows.Select(r => r.Subject));
        Assert.Equal([2, 1], rows.Select(r => r.Count));
        Assert.Contains("/new_archives?fetchXml=", Assert.Single(_handler.Requests).DecodedUrl);
    }

    [DataverseEntity("new_message", "new_messages")]
    public sealed class Message
    {
        [JsonPropertyName("new_messageid")]
        public Guid MessageId { get; set; }

        [JsonPropertyName("new_subject")]
        public string? Subject { get; set; }

        [JsonPropertyName("new_isarchived")]
        public bool? IsArchived { get; set; }

        [JsonPropertyName("new_size")]
        public int? Size { get; set; }

        [JsonPropertyName("new_senton")]
        public DateTimeOffset? SentOn { get; set; }

        [DataverseLookup("new_employerlookup", "accounts")]
        public Guid? Employer { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public sealed class Employer
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("revenue")]
        public decimal? Revenue { get; set; }

        [JsonPropertyName("createdon")]
        public DateTimeOffset? CreatedOn { get; set; }

        [JsonPropertyName("new_portalemployerid")]
        public string? PortalEmployerId { get; set; }
    }

    private sealed class CountRow
    {
        [JsonPropertyName("subject")]
        public string? Subject { get; set; }

        [JsonPropertyName("count")]
        public int Count { get; set; }
    }
}
