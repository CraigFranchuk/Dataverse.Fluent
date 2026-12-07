using System.Net;

namespace Dataverse.Fluent.Tests;

public class AggregateBuilderTests
{
    private DataverseClient CreateTestClient(TestHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
        return new DataverseClient(
            "https://test.crm.dynamics.com/api/data/v9.2",
            () => Task.FromResult("test-token"),
            httpClient
        );
    }

    private sealed class RevenueByState
    {
        [System.Text.Json.Serialization.JsonPropertyName("statecode")]
        public int StateCode { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("totalrevenue")]
        public decimal TotalRevenue { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("accountcount")]
        public int AccountCount { get; set; }
    }

    [EntitySet("testaccounts")]
    private sealed class LookupAccount
    {
        [System.Text.Json.Serialization.JsonPropertyName("statecode")]
        public int StateCode { get; set; }

        [DataverseLookup("ownerid", "systemusers")]
        public Guid? OwnerId { get; set; }

        // A lookup mapped by its read name, without [DataverseLookup].
        [System.Text.Json.Serialization.JsonPropertyName("_parentaccountid_value")]
        public Guid? ParentAccountId { get; set; }
    }

    [Fact]
    public void GroupByOrAggregateOverALookup_ThrowsNotSupported()
    {
        // Dataverse rejects a lookup in $apply under every name ("_ownerid_value" is not an attribute there, and
        // "ownerid" is a navigation property), so the builder explains instead of sending a request that fails.
        var client = CreateTestClient(new TestHttpMessageHandler());

        var groupBy = Assert.Throws<NotSupportedException>(() => client.Aggregate<LookupAccount>().GroupBy(a => a.OwnerId));
        Assert.Throws<NotSupportedException>(() => client.Aggregate<LookupAccount>().GroupBy(a => new { a.StateCode, a.ParentAccountId }));
        Assert.Throws<NotSupportedException>(() => client.Aggregate<LookupAccount>().CountDistinct(a => a.OwnerId, "owners"));

        Assert.Contains("FetchXML aggregate", groupBy.Message);
        // Since #124 the builder groups by a related column's path, so the message points at it.
        Assert.Contains("GroupBy(a => a.PrimaryContact!.FullName)", groupBy.Message);
        Assert.Equal("groupby((statecode),aggregate($count as total))",
            client.Aggregate<LookupAccount>().GroupBy(a => a.StateCode).Count("total").BuildApply());
    }

    [Fact]
    public void Sum_WithGroupBy_BuildsAggregateAndGroupbyTransform()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var builder = client.Aggregate<TestAccount>()
            .GroupBy(a => a.StateCode)
            .Sum(a => a.Revenue, "totalrevenue");

        var apply = builder.BuildApply();

        Assert.Equal("groupby((statecode),aggregate(revenue with sum as totalrevenue))", apply);
    }

    [Fact]
    public void Aggregate_WithoutGroupBy_BuildsAggregateTransformOnly()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var apply = client.Aggregate<TestAccount>()
            .Average(a => a.Revenue, "avgrevenue")
            .BuildApply();

        Assert.Equal("aggregate(revenue with average as avgrevenue)", apply);
    }

    [Fact]
    public void MultipleAggregates_AreCommaSeparated()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<TestAccount>()
            .Sum(a => a.Revenue, "totalrevenue")
            .Max(a => a.NumberOfEmployees, "maxemployees")
            .Min(a => a.NumberOfEmployees, "minemployees")
            .CountDistinct(a => a.Name, "distinctnames")
            .BuildApply();

        Assert.Equal(
            "aggregate(revenue with sum as totalrevenue,numberofemployees with max as maxemployees,numberofemployees with min as minemployees,name with countdistinct as distinctnames)",
            apply);
    }

    [Fact]
    public void Count_BuildsDollarCountAggregate()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<TestAccount>()
            .GroupBy(a => a.StateCode)
            .Count("accountcount")
            .BuildApply();

        Assert.Equal("groupby((statecode),aggregate($count as accountcount))", apply);
    }

    [Fact]
    public void GroupBy_WithProjection_AddsMultipleProperties()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<TestAccount>()
            .GroupBy(a => new { a.StateCode, a.AccountNumber })
            .Sum(a => a.Revenue, "totalrevenue")
            .BuildApply();

        Assert.Equal("groupby((statecode,accountnumber),aggregate(revenue with sum as totalrevenue))", apply);
    }

    [Fact]
    public void GroupByOnly_WithoutAggregate_BuildsGroupbyTransform()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<TestAccount>()
            .GroupBy(a => a.StateCode)
            .BuildApply();

        Assert.Equal("groupby((statecode))", apply);
    }

    [Fact]
    public void Where_Lambda_AddsLeadingFilterTransform()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<TestAccount>()
            .Where(a => a.Revenue > 1000000)
            .GroupBy(a => a.StateCode)
            .Sum(a => a.Revenue, "totalrevenue")
            .BuildApply();

        Assert.Equal("filter(revenue gt 1000000)/groupby((statecode),aggregate(revenue with sum as totalrevenue))", apply);
    }

    [Fact]
    public void Where_RawString_AddsLeadingFilterTransform()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<TestAccount>()
            .Where("statecode eq 0")
            .Sum(a => a.Revenue, "totalrevenue")
            .BuildApply();

        Assert.Equal("filter(statecode eq 0)/aggregate(revenue with sum as totalrevenue)", apply);
    }

    [Fact]
    public void BuildApply_WithNoAggregateOrGroupBy_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var builder = client.Aggregate<TestAccount>();

        Assert.Throws<InvalidOperationException>(() => builder.BuildApply());
    }

    [Fact]
    public void Sum_WithNullOrWhitespaceAlias_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().Sum(a => a.Revenue, ""));
        Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().Sum(a => a.Revenue, "   "));
    }

    [Fact]
    public void GroupBy_WithNullSelector_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        Assert.Throws<ArgumentNullException>(() =>
            client.Aggregate<TestAccount>().GroupBy<object>(null!));
    }

    [Fact]
    public async Task GetListAsync_SendsEscapedApplyQueryAndDeserializesResults()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddJsonResponse(
            req =>
            {
                var url = Uri.UnescapeDataString(req.RequestUri!.ToString());
                return url.Contains("/testaccounts?$apply=") &&
                       url.Contains("groupby((statecode),aggregate(revenue with sum as totalrevenue,$count as accountcount))");
            },
            new
            {
                value = new[]
                {
                    new { statecode = 0, totalrevenue = 1500000m, accountcount = 3 },
                    new { statecode = 1, totalrevenue = 250000m, accountcount = 1 }
                }
            });

        var results = await client.Aggregate<TestAccount>()
            .GroupBy(a => a.StateCode)
            .Sum(a => a.Revenue, "totalrevenue")
            .Count("accountcount")
            .GetListAsync<RevenueByState>(TestContext.Current.CancellationToken);

        Assert.Equal(2, results.Count);
        Assert.Equal(0, results[0].StateCode);
        Assert.Equal(1500000m, results[0].TotalRevenue);
        Assert.Equal(3, results[0].AccountCount);
    }

    // ────────── Aliases (#108) ──────────

    [Theory]
    [InlineData("total revenue")]
    [InlineData("n,name with max as x")]
    [InlineData("1total")]
    [InlineData("total-revenue")]
    [InlineData("$count")]
    [InlineData("total)")]
    public void AnAliasThatIsNotAnIdentifier_Throws(string alias)
    {
        // An alias is written into $apply as it is, so "n,name with max as x" used to add a third aggregate.
        var client = CreateTestClient(new TestHttpMessageHandler());

        var sum = Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().Sum(a => a.Revenue, alias));
        Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().Count(alias));

        Assert.Contains("is not a valid aggregate alias", sum.Message);
    }

    [Fact]
    public void AnAliasLongerThan128Characters_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().Count(new string('a', 129)));
        Assert.Equal($"aggregate($count as {new string('a', 128)})", client.Aggregate<TestAccount>().Count(new string('a', 128)).BuildApply());
    }

    [Theory]
    [InlineData("total")]
    [InlineData("_total")]
    [InlineData("total_revenue_2")]
    [InlineData("Umsätze")]
    public void AnIdentifierAlias_IsAccepted(string alias)
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        Assert.Equal($"aggregate(revenue with sum as {alias})", client.Aggregate<TestAccount>().Sum(a => a.Revenue, alias).BuildApply());
    }

    [Fact]
    public void AnAliasUsedTwice_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var ex = Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().Sum(a => a.Revenue, "total").Count("total"));

        Assert.Contains("'total' is already used", ex.Message);
    }

    [Fact]
    public void AnAliasThatIsAlsoAGroupedColumn_Throws_InEitherOrder()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var groupedFirst = client.Aggregate<TestAccount>().GroupBy(a => a.StateCode).Count("statecode");
        var aliasFirst = client.Aggregate<TestAccount>().Count("statecode").GroupBy(a => a.StateCode);

        Assert.Contains("also a grouped column", Assert.Throws<InvalidOperationException>(groupedFirst.BuildApply).Message);
        Assert.Throws<InvalidOperationException>(aliasFirst.BuildApply);
    }

    // ────────── Pages and null results (#108) ──────────

    [Fact]
    public async Task GetListAsync_FollowsTheNextLinks_AndReturnsEveryRow()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new Dictionary<string, object>
        {
            ["value"] = new[] { new { statecode = 0, accountcount = 3 } },
            ["@odata.nextLink"] = "https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$apply=x&$skiptoken=2"
        });
        handler.AddJsonResponse(_ => true, new { value = new[] { new { statecode = 1, accountcount = 1 } } });

        var rows = await client.Aggregate<TestAccount>().GroupBy(a => a.StateCode).Count("accountcount")
            .GetListAsync<RevenueByState>(TestContext.Current.CancellationToken);

        Assert.Equal([0, 1], rows.Select(r => r.StateCode));
        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("2", handler.Requests[1].QueryOption("$skiptoken"));
    }

    [Fact]
    public async Task GetListAsync_ARepeatedNextLink_Throws_InsteadOfLoopingForever()
    {
        const string loop = "https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=same";
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        for (var i = 0; i < 3; i++)
            handler.AddJsonResponse(_ => true, new Dictionary<string, object> { ["value"] = Array.Empty<object>(), ["@odata.nextLink"] = loop });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Aggregate<TestAccount>().Count("n").GetListAsync<RevenueByState>(TestContext.Current.CancellationToken));

        Assert.Equal(2, handler.Requests.Count);
    }

    private sealed class NullableTotal
    {
        [System.Text.Json.Serialization.JsonPropertyName("total")]
        public decimal? Total { get; set; }
    }

    [Fact]
    public async Task GetListAsync_ANullIntoANonNullableProperty_SaysToMakeItNullable()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { value = new[] { new { totalrevenue = (decimal?)null } } });

        var ex = await Assert.ThrowsAsync<System.Text.Json.JsonException>(() =>
            client.Aggregate<TestAccount>().Sum(a => a.Revenue, "totalrevenue").GetListAsync<RevenueByState>(TestContext.Current.CancellationToken));

        Assert.Contains("could not be read into RevenueByState", ex.Message);
        Assert.Contains("nullable type", ex.Message);
        Assert.Equal("$.value[0].totalrevenue", ex.Path);
    }

    [Fact]
    public async Task GetListAsync_ANullIntoANullableProperty_IsRead()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { value = new[] { new { total = (decimal?)null } } });

        var rows = await client.Aggregate<TestAccount>().Sum(a => a.Revenue, "total").GetListAsync<NullableTotal>(TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(rows).Total);
    }

    // ────────── A column of a related record (#124) ──────────

    [EntitySet("testaccounts")]
    private sealed class RelatedAccount
    {
        [System.Text.Json.Serialization.JsonPropertyName("statecode")]
        public int StateCode { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("revenue")]
        public decimal? Revenue { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("transactioncurrencyid")]
        public RelatedCurrency? Currency { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("contact_customer_accounts")]
        public List<RelatedContact>? Contacts { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("primarycontactid")]
        public RelatedContact? PrimaryContact { get; set; }
    }

    [DataverseEntity("transactioncurrency", "transactioncurrencies")]
    private sealed class RelatedCurrency
    {
        [System.Text.Json.Serialization.JsonPropertyName("currencyname")]
        public string? CurrencyName { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("exchangerate")]
        public decimal? ExchangeRate { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class RelatedContact
    {
        [System.Text.Json.Serialization.JsonPropertyName("fullname")]
        public string? FullName { get; set; }

        [DataverseLookup("parentcustomerid", "accounts")]
        public Guid? ParentCustomerId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("owninguser")]
        public RelatedUser? Owner { get; set; }
    }

    [DataverseEntity("systemuser", "systemusers")]
    private sealed class RelatedUser
    {
        [System.Text.Json.Serialization.JsonPropertyName("fullname")]
        public string? FullName { get; set; }
    }

    [Fact]
    public void GroupBy_AColumnOfARelatedRecord_IsSentAsItsPath()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<RelatedAccount>().GroupBy(a => a.Currency!.CurrencyName).Count("n").BuildApply();

        Assert.Equal("groupby((transactioncurrencyid/currencyname),aggregate($count as n))", apply);
    }

    [Fact]
    public void GroupBy_ColumnsAndRelatedColumns_Mix_AndEachIsSentOnce()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var apply = client.Aggregate<RelatedAccount>()
            .GroupBy(a => new { a.StateCode, a.Currency!.CurrencyName, Rate = a.Currency.ExchangeRate!.Value })
            .GroupBy(a => a.Currency!.CurrencyName)
            .Sum(a => a.Revenue, "total")
            .BuildApply();

        Assert.Equal("groupby((statecode,transactioncurrencyid/currencyname,transactioncurrencyid/exchangerate),aggregate(revenue with sum as total))", apply);
    }

    [Fact]
    public void GroupBy_ACollection_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var ex = Assert.Throws<ArgumentException>(() => client.Aggregate<RelatedAccount>().GroupBy(a => a.Contacts!.Count));

        Assert.Contains("holds a collection", ex.Message);
    }

    [Fact]
    public void GroupBy_MoreThanOneRelatedRecordAway_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var ex = Assert.Throws<ArgumentException>(() => client.Aggregate<RelatedAccount>().GroupBy(a => a.PrimaryContact!.Owner!.FullName));

        Assert.Contains("more than one related record", ex.Message);
    }

    [Fact]
    public void GroupBy_ALookupOfTheRelatedRecord_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var ex = Assert.Throws<ArgumentException>(() => client.Aggregate<RelatedAccount>().GroupBy(a => a.PrimaryContact!.ParentCustomerId));

        Assert.Contains("RelatedContact.ParentCustomerId is a lookup", ex.Message);
    }

    [Fact]
    public void GroupBy_TheRelatedRecordItself_IsNotAColumn()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        Assert.Throws<ArgumentException>(() => client.Aggregate<RelatedAccount>().GroupBy(a => a.PrimaryContact));
    }

    [Fact]
    public void GroupBy_AMemberOfAColumn_IsStillRejected()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        Assert.Throws<ArgumentException>(() => client.Aggregate<TestAccount>().GroupBy(a => a.Name.Length));
    }

    // ────────── Formatted values (#123) ──────────

    private sealed class FormattedState
    {
        [System.Text.Json.Serialization.JsonPropertyName("statecode")]
        public int? StateCode { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("statecode@OData.Community.Display.V1.FormattedValue")]
        public string? StateLabel { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("n@OData.Community.Display.V1.FormattedValue")]
        public string? CountText { get; set; }
    }

    [Fact]
    public async Task IncludeFormattedValues_RequestsThem_OnEveryPage_AndTheyAreRead()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new Dictionary<string, object>
        {
            ["value"] = new[] { new Dictionary<string, object> { ["statecode"] = 0, ["statecode@OData.Community.Display.V1.FormattedValue"] = "Active", ["n@OData.Community.Display.V1.FormattedValue"] = "7,552" } },
            ["@odata.nextLink"] = "https://test.crm.dynamics.com/api/data/v9.2/testaccounts?$skiptoken=2"
        });
        handler.AddJsonResponse(_ => true, new { value = new[] { new Dictionary<string, object> { ["statecode"] = 1, ["statecode@OData.Community.Display.V1.FormattedValue"] = "Inactive" } } });

        var rows = await client.Aggregate<TestAccount>().GroupBy(a => a.StateCode).Count("n").IncludeFormattedValues()
            .GetListAsync<FormattedState>(TestContext.Current.CancellationToken);

        Assert.Equal(["Active", "Inactive"], rows.Select(r => r.StateLabel));
        Assert.Equal("7,552", rows[0].CountText);
        Assert.All(handler.Requests, r => Assert.Equal("odata.include-annotations=\"OData.Community.Display.V1.FormattedValue\"", r.Header("Prefer")));
    }

    [Fact]
    public async Task WithoutIncludeFormattedValues_NoPreferIsSent()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { value = Array.Empty<object>() });

        await client.Aggregate<TestAccount>().Count("n").IncludeFormattedValues(false).GetListAsync<FormattedState>(TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task GetListAsync_CalledTwice_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddJsonResponse(
            req => req.RequestUri!.ToString().Contains("$apply="),
            new { value = Array.Empty<object>() });

        var builder = client.Aggregate<TestAccount>()
            .Sum(a => a.Revenue, "totalrevenue");

        await builder.GetListAsync<RevenueByState>(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => builder.GetListAsync<RevenueByState>(TestContext.Current.CancellationToken));
    }
}
