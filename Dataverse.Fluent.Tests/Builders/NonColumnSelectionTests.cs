using System.Linq.Expressions;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A lambda that selects, sorts, groups or aggregates by a property that is not a column throws (#104). Navigation,
/// computed, <c>[JsonIgnore]</c> and <c>[JsonExtensionData]</c> properties used to be sent as columns
/// (<c>$select=name,account_parent_account</c>), although <c>SelectAll()</c> leaves them out.
/// </summary>
public class NonColumnSelectionTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    [DataverseEntity("account", "accounts")]
    private sealed class NcAccount
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        // A lookup mapped by its read name, without [DataverseLookup].
        [JsonPropertyName("_parentaccountid_value")]
        public Guid? ParentAccountValue { get; set; }

        // Get-only, but mapped explicitly, so it is a column.
        [DataverseColumn("accountnumber")]
        public string? Number => null;

        [JsonPropertyName("account_parent_account")]
        public List<NcAccount>? Children { get; set; }

        [JsonPropertyName("parentaccountid")]
        public NcAccount? Parent { get; set; }

        public string Display => Name + "!";

        [JsonIgnore]
        public string? Hidden { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; }

        [JsonPropertyName("createdon@OData.Community.Display.V1.FormattedValue")]
        public string? CreatedOnFormatted { get; set; }

        [JsonPropertyName("_parentaccountid_value@Microsoft.Dynamics.CRM.lookuplogicalname")]
        public string? ParentAccountTable { get; set; }

        [JsonPropertyName("@odata.etag")]
        public string? ETag { get; set; }
    }

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create()
    {
        var handler = new TestHttpMessageHandler();
        handler.AddJsonResponse(_ => true, new { value = Array.Empty<object>() });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    // Every builder method that names columns with a lambda.
    private static readonly Dictionary<string, Action<DataverseClient, Expression<Func<NcAccount, object?>>>> Sites = new()
    {
        ["Query.Select"] = (c, s) => c.Query<NcAccount>().Select(s),
        ["Query.OrderBy"] = (c, s) => c.Query<NcAccount>().OrderBy(s),
        ["Entity.Select"] = (c, s) => c.Entity<NcAccount>(Guid.NewGuid()).Select(s),
        ["Entity.ReturnRepresentation"] = (c, s) => c.Entity<NcAccount>().ReturnRepresentation(s),
        ["Expand.Select"] = (c, s) => c.Query<NcAccount>().Expand(a => a.Children, e => e.Select(s)),
        ["Expand.OrderBy"] = (c, s) => c.Query<NcAccount>().Expand(a => a.Children, e => e.OrderBy(s)),
        ["Aggregate.GroupBy"] = (c, s) => c.Aggregate<NcAccount>().GroupBy(s),
        ["Aggregate.Sum"] = (c, s) => c.Aggregate<NcAccount>().Sum(s, "total"),
        ["Fetch.AddAttribute"] = (c, s) => c.FetchBuilder<NcAccount>().AddAttribute(s),
        ["Fetch.AddAttributes"] = (c, s) => c.FetchBuilder<NcAccount>().AddAttributes(s),
        ["Fetch.AddOrder"] = (c, s) => c.FetchBuilder<NcAccount>().AddOrder(s),
    };

    private static readonly Dictionary<string, (Expression<Func<NcAccount, object?>> Selector, string Why)> NotColumns = new()
    {
        ["collection navigation"] = (a => a.Children, "is a navigation property"),
        ["single navigation"] = (a => a.Parent, "is a navigation property"),
        ["computed"] = (a => a.Display, "computed rather than a column"),
        ["JsonIgnore"] = (a => a.Hidden, "is not a column"),
        ["JsonExtensionData"] = (a => a.Extra, "is not a column"),
        ["formatted value"] = (a => a.CreatedOnFormatted, "reads the annotation"),
        ["lookup annotation"] = (a => a.ParentAccountTable, "reads the annotation"),
        ["record annotation"] = (a => a.ETag, "reads the annotation"),
    };

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (var site in Sites.Keys)
            foreach (var member in NotColumns.Keys)
                data.Add(site, member);
        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void ALambdaNamingAPropertyThatIsNotAColumn_Throws(string site, string member)
    {
        var (client, handler) = Create();
        var (selector, why) = NotColumns[member];

        var ex = Assert.Throws<ArgumentException>(() => Sites[site](client, selector));

        Assert.Contains(why, ex.Message);
        Assert.Contains("NcAccount.", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void ANavigationProperty_PointsAtExpand()
    {
        var (client, _) = Create();

        var ex = Assert.Throws<ArgumentException>(() => client.Query<NcAccount>().Select(a => new { a.Name, a.Children }));

        Assert.Contains("NcAccount.Children is a navigation property", ex.Message);
        Assert.Contains("Expand(x => x.Children)", ex.Message);
    }

    [Theory]
    [InlineData(nameof(NcAccount.CreatedOnFormatted),
        "NcAccount.CreatedOnFormatted reads the annotation 'createdon@OData.Community.Display.V1.FormattedValue', not a column. Select NcAccount.CreatedOn and call IncludeFormattedValues() to fill it.")]
    [InlineData(nameof(NcAccount.ParentAccountTable),
        "NcAccount.ParentAccountTable reads the annotation '_parentaccountid_value@Microsoft.Dynamics.CRM.lookuplogicalname', not a column. Select NcAccount.ParentAccountValue; Dataverse returns the annotation with it.")]
    [InlineData(nameof(NcAccount.ETag),
        "NcAccount.ETag reads the annotation '@odata.etag', not a column. Dataverse returns it with the record.")]
    public void AnAnnotationProperty_SaysWhatToSelectInstead(string property, string expected)
    {
        var (client, _) = Create();
        Expression<Func<NcAccount, object?>> selector = property switch
        {
            nameof(NcAccount.CreatedOnFormatted) => a => a.CreatedOnFormatted,
            nameof(NcAccount.ParentAccountTable) => a => a.ParentAccountTable,
            _ => a => a.ETag,
        };

        var ex = Assert.Throws<ArgumentException>(() => client.Query<NcAccount>().Select(selector));

        Assert.StartsWith(expected, ex.Message);
    }

    [Fact]
    public async Task ColumnsAndLookups_AreStillSelectedAndSorted()
    {
        var (client, handler) = Create();

        await client.Query<NcAccount>()
            .Select(a => new { a.Name, a.PrimaryContactId, a.ParentAccountValue, a.Number })
            .OrderBy(a => a.Number)
            .GetListAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name,_primarycontactid_value,_parentaccountid_value,accountnumber", request.QueryOption("$select"));
        Assert.Equal("accountnumber asc", request.QueryOption("$orderby"));
    }

    [Fact]
    public void FetchXml_StillTakesLookupsByTheirLogicalName()
    {
        var (client, _) = Create();

        var fetchXml = client.FetchBuilder<NcAccount>()
            .AddAttributes(a => new { a.PrimaryContactId, a.ParentAccountValue })
            .AddOrder(a => a.PrimaryContactId)
            .BuildFetchXml();

        Assert.Contains("<attribute name=\"primarycontactid\" />", fetchXml);
        Assert.Contains("<attribute name=\"parentaccountid\" />", fetchXml);
        Assert.Contains("<order attribute=\"primarycontactid\" />", fetchXml);
    }
}
