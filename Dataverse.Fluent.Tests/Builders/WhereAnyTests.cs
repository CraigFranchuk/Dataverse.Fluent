using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// <c>WhereAny</c> and <c>AddFilterAny</c> join a run-time list of predicates with <c>or</c>, as one group combined with
/// <c>and</c> against the rest of the filter (#116).
/// </summary>
public class WhereAnyTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    [DataverseEntity("account", "accounts")]
    private sealed class AnyAccount
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("statecode")]
        public int? StateCode { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<AnyContact>? Contacts { get; set; }

        [JsonPropertyName("primarycontactid")]
        public AnyContact? PrimaryContact { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class AnyContact
    {
        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create()
    {
        var handler = new TestHttpMessageHandler();
        handler.AddJsonResponse(_ => true, new { value = Array.Empty<object>() });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static List<Expression<Func<AnyAccount, bool>>> StartsWith(params string[] prefixes)
        => [.. prefixes.Select(p => (Expression<Func<AnyAccount, bool>>)(a => a.Name!.StartsWith(p)))];

    private static async Task<string?> FilterOf(Func<QueryBuilder<AnyAccount>, QueryBuilder<AnyAccount>> configure)
    {
        var (client, handler) = Create();
        await configure(client.Query<AnyAccount>()).GetListAsync(Ct);
        return Assert.Single(handler.Requests).QueryOption("$filter");
    }

    // ────────── OData ──────────

    [Fact]
    public async Task Query_ARunTimeList_IsJoinedWithOr_AndCombinedWithAndAgainstWhere()
    {
        var filter = await FilterOf(q => q.Where(a => a.StateCode == 0).WhereAny(StartsWith("Con", "Fab", "Nor")));

        Assert.Equal(
            "(statecode eq 0) and (startswith(name, 'Con') or startswith(name, 'Fab') or startswith(name, 'Nor'))",
            filter);
    }

    [Fact]
    public async Task Query_OnePredicate_IsTheSameAsWhere()
    {
        Assert.Equal(await FilterOf(q => q.Where(a => a.Name!.StartsWith("Con"))), await FilterOf(q => q.WhereAny(StartsWith("Con"))));
    }

    [Fact]
    public async Task Query_AnInlineList_MatchesABuiltList()
    {
        Assert.Equal(
            await FilterOf(q => q.WhereAny(StartsWith("A", "B"))),
            await FilterOf(q => q.WhereAny([a => a.Name!.StartsWith("A"), a => a.Name!.StartsWith("B")])));
    }

    [Fact]
    public async Task Query_TwoGroups_AreEachParenthesisedAndCombinedWithAnd()
    {
        var filter = await FilterOf(q => q
            .WhereAny([a => a.StateCode == 0, a => a.StateCode == 1])
            .WhereAny(StartsWith("A", "B")));

        Assert.Equal("(statecode eq 0 or statecode eq 1) and (startswith(name, 'A') or startswith(name, 'B'))", filter);
    }

    [Fact]
    public async Task Query_AMemberThatIsAlwaysTrue_MakesTheGroupAddNoFilter()
    {
        var everything = true;

        var filter = await FilterOf(q => q.Where(a => a.StateCode == 0).WhereAny([a => everything, a => a.Name == "A"]));

        Assert.Equal("statecode eq 0", filter);
    }

    [Fact]
    public async Task Query_AMemberThatIsAlwaysFalse_DropsOut()
    {
        var never = false;

        var filter = await FilterOf(q => q.WhereAny([a => never, a => a.Name == "A"]));

        Assert.Equal("name eq 'A'", filter);
    }

    [Fact]
    public void Query_EveryMemberAlwaysFalse_Throws()
    {
        var (client, _) = Create();
        var never = false;

        Assert.Throws<NotSupportedException>(() => client.Query<AnyAccount>().WhereAny([a => never, a => never]));
    }

    [Fact]
    public void Query_AnEmptyList_Throws()
    {
        var (client, _) = Create();

        var ex = Assert.Throws<ArgumentException>(() => client.Query<AnyAccount>().WhereAny(StartsWith()));

        Assert.Contains("At least one predicate", ex.Message);
    }

    [Fact]
    public void Query_ANullListOrMember_Throws()
    {
        var (client, _) = Create();

        Assert.Throws<ArgumentNullException>(() => client.Query<AnyAccount>().WhereAny((IEnumerable<Expression<Func<AnyAccount, bool>>>)null!));
        Assert.Throws<ArgumentNullException>(() => client.Query<AnyAccount>().WhereAny([a => a.Name == "A", null!]));
    }

    [Fact]
    public async Task Query_ANegatedQueryFunctionInAMember_IsSentAsItsOpposite()
    {
        // Dataverse refuses not() around a query function, inside a group as anywhere else.
        string[] names = ["A", "B"];

        var filter = await FilterOf(q => q.WhereAny([a => !names.Contains(a.Name), a => a.StateCode == 1]));

        Assert.Equal("Microsoft.Dynamics.CRM.NotIn(PropertyName='name',PropertyValues=[\"A\",\"B\"]) or statecode eq 1", filter);
    }

    // ────────── Expand and aggregate ──────────

    [Fact]
    public async Task Expand_WhereAny_IsWrittenIntoTheNestedFilter()
    {
        var (client, handler) = Create();

        await client.Query<AnyAccount>()
            .Expand(a => a.Contacts, e => e.WhereAny([c => c.FullName == "A", c => c.FullName == "B"]))
            .Expand(a => a.PrimaryContact, e => e.WhereAny([c => c.FullName == "C", c => c.FullName == "D"]))
            .GetListAsync(Ct);

        Assert.Equal(
            "contact_customer_accounts($filter=fullname eq 'A' or fullname eq 'B'),primarycontactid($filter=fullname eq 'C' or fullname eq 'D')",
            Assert.Single(handler.Requests).QueryOption("$expand"));
    }

    [Fact]
    public void Aggregate_WhereAny_IsWrittenIntoTheFilterTransform()
    {
        var (client, _) = Create();

        var apply = client.Aggregate<AnyAccount>().Where(a => a.StateCode == 0).WhereAny(StartsWith("A", "B")).Count("n").BuildApply();

        Assert.Equal("filter((statecode eq 0) and (startswith(name, 'A') or startswith(name, 'B')))/aggregate($count as n)", apply);
    }

    // ────────── FetchXML ──────────

    [Fact]
    public void Fetch_AddFilterAny_IsAnOrFilterInsideTheAndFilter()
    {
        var (client, _) = Create();

        var fetchXml = client.FetchBuilder<AnyAccount>()
            .AddFilter(a => a.StateCode == 0)
            .AddFilterAny(StartsWith("A", "B"))
            .BuildFetchXml();

        Assert.Equal(
            "<fetch><entity name=\"account\"><filter type=\"and\">" +
            "<condition attribute=\"statecode\" operator=\"eq\" value=\"0\" />" +
            "<filter type=\"or\"><condition attribute=\"name\" operator=\"like\" value=\"A%\" />" +
            "<condition attribute=\"name\" operator=\"like\" value=\"B%\" /></filter>" +
            "</filter></entity></fetch>",
            fetchXml);
    }

    [Fact]
    public void Fetch_AddFilterAny_AnEmptyList_Throws()
    {
        var (client, _) = Create();

        Assert.Throws<ArgumentException>(() => client.FetchBuilder<AnyAccount>().AddFilterAny(StartsWith()));
    }
}
