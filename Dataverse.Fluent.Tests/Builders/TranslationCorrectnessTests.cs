using System.Net;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Expressions and options that used to be translated into a wrong request without an error. Each test
/// pins either the correct request or an exception.
/// </summary>
public class TranslationCorrectnessTests
{
    [EntitySet("probes")]
    private class Probe
    {
        public Guid ProbeId { get; set; }
        public string Name { get; set; } = string.Empty;
        public decimal Revenue { get; set; }
        public int StateCode { get; set; }
        public DateTime CreatedOn { get; set; }
        public DateOnly? Birth { get; set; }
        public int? Employees { get; set; }
        public uint Rank { get; set; }

        [JsonPropertyName("primarycontactid")]
        public ProbeContact? Primary { get; set; }
    }

    [EntitySet("probecontacts")]
    private class ProbeContact
    {
        public string? FullName { get; set; }
    }

    private class ActionRequest
    {
        public int Status { get; set; }

        [JsonPropertyName("Renamed")]
        public string? Note { get; set; }
    }

    private static (DataverseClient Client, TestHttpMessageHandler Handler) CreateClient(string json = "{\"value\":[]}")
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json")
        });

        var client = new DataverseClient(
            "https://test.crm.dynamics.com/api/data/v9.2",
            () => Task.FromResult("test-token"),
            new HttpClient(handler));

        return (client, handler);
    }

    private static string Filter(System.Linq.Expressions.Expression<Func<Probe, bool>> predicate)
        => new ODataExpressionVisitor().ToODataFilter(predicate);

    // ───────── Partial evaluation ─────────

    [Theory]
    [InlineData(true, "revenue eq 1")]
    [InlineData(false, "revenue eq 2")]
    public void Filter_ConditionalOnCapturedValue_IsEvaluatedBeforeTranslation(bool flag, string expected)
        => Assert.Equal(expected, Filter(x => x.Revenue == (flag ? 1m : 2m)));

    [Fact]
    public void Filter_MethodCallOnCapturedValue_IsEvaluatedClientSide()
    {
        var name = "abc";

        Assert.Equal("name eq 'ABC'", Filter(x => x.Name == name.ToUpper()));
    }

    [Fact]
    public void Filter_DateArithmetic_IsEvaluatedClientSide()
    {
        var filter = Filter(x => x.CreatedOn > new DateTime(2026, 11, 15, 0, 0, 0, DateTimeKind.Utc).AddDays(-7));

        Assert.Equal("createdon gt 2026-11-08T00:00:00Z", filter);
    }

    [Fact]
    public void Filter_StaticMember_IsEvaluatedClientSide()
        => Assert.StartsWith("createdon lt 20", Filter(x => x.CreatedOn < DateTime.UtcNow.AddYears(1)));

    [Fact]
    public void Filter_ContainsOverLocalCollection_TranslatesToTheInFunction()
    {
        var states = new[] { 1, 2 };

        Assert.Equal("Microsoft.Dynamics.CRM.In(PropertyName='statecode',PropertyValues=[\"1\",\"2\"])", Filter(x => states.Contains(x.StateCode)));
    }

    [Fact]
    public void Filter_DataverseFunctionMarker_IsTranslatedNotInvoked()
    {
        var parent = Guid.Parse("11111111-1111-1111-1111-111111111111");

        Assert.Equal(
            "Microsoft.Dynamics.CRM.Under(PropertyName='probeid',PropertyValue='11111111-1111-1111-1111-111111111111')",
            Filter(x => DataverseFunctions.Under(x.ProbeId, parent)));
    }

    // ───────── Short-circuits and failures while evaluating (#57) ─────────

    private sealed class Criteria
    {
        public string? Name { get; set; }
        public int? Minimum { get; set; }
        public string Broken => throw new FormatException("boom");
    }

    // The right side of && and || was evaluated even when the left side had decided the result, so a null guard threw.
    [Fact]
    public void Filter_GuardedValue_IsNotEvaluatedWhenTheGuardFails()
    {
        Criteria? criteria = null;

        Assert.Equal("statecode eq 1", Filter(x => x.StateCode == 1 && (criteria == null || x.Name == criteria.Name)));
        Assert.Equal(string.Empty, Filter(x => criteria == null || x.Name == criteria.Name));
        Assert.Throws<NotSupportedException>(() => Filter(x => criteria != null && x.Name == criteria.Name)); // always false
    }

    [Fact]
    public void Filter_GuardedValue_IsUsedWhenTheGuardHolds()
    {
        var criteria = new Criteria { Name = "a" };

        Assert.Equal("name eq 'a'", Filter(x => criteria == null || x.Name == criteria.Name));
        Assert.Equal("name eq 'a'", Filter(x => criteria != null && x.Name == criteria.Name));
    }

    [Theory]
    [InlineData(true, "statecode eq 1")]
    [InlineData(false, "revenue gt 5")]
    public void Filter_ConditionalOnCapturedValue_SelectsOneCondition(bool flag, string expected)
    {
        Criteria? criteria = flag ? null : new Criteria { Minimum = 5 };

        Assert.Equal(expected, Filter(x => criteria == null ? x.StateCode == 1 : x.Revenue > criteria.Minimum!.Value));
    }

    [Fact]
    public void Filter_NullableWithoutAValue_BehavesAsInCSharp()
    {
        int? none = null;

        Assert.Equal("statecode eq 1", Filter(x => none.HasValue || x.StateCode == 1));
        var value = Assert.Throws<InvalidOperationException>(() => Filter(x => x.StateCode == none!.Value));
        var cast = Assert.Throws<InvalidOperationException>(() => Filter(x => x.StateCode == (int)none!));
        Assert.Contains("Nullable object must have a value", value.Message);
        Assert.Contains("Nullable object must have a value", cast.Message);
    }

    [Fact]
    public void Filter_ValueThatCannotBeComputed_NamesTheExpressionAndKeepsTheCause()
    {
        Criteria? missing = null;
        var criteria = new Criteria();

        var nullReference = Assert.Throws<InvalidOperationException>(() => Filter(x => x.Name == missing!.Name));
        Assert.Contains("missing.Name", nullReference.Message);
        Assert.Contains("Criteria.Name was read from a null reference", nullReference.Message);

        var getter = Assert.Throws<InvalidOperationException>(() => Filter(x => x.Name == criteria.Broken));
        Assert.Contains("criteria.Broken", getter.Message);
        Assert.IsType<FormatException>(getter.InnerException);

        var method = Assert.Throws<InvalidOperationException>(() => Filter(x => x.StateCode == int.Parse(criteria.Name!)));
        Assert.IsType<ArgumentNullException>(method.InnerException);
    }

    // ───────── Unsupported expressions fail instead of producing a wrong filter ─────────

    [Fact]
    public void Filter_ConditionalOnColumn_Throws()
        => Assert.Throws<NotSupportedException>(() => Filter(x => x.Revenue == (x.StateCode > 0 ? 1m : 2m)));

    [Fact]
    public void Filter_Coalesce_Throws()
        => Assert.Throws<NotSupportedException>(() => Filter(x => (x.Employees ?? 0) > 5));

    [Fact]
    public void Filter_MemberOfScalarColumn_Throws()
        => Assert.Throws<NotSupportedException>(() => Filter(x => x.CreatedOn.Year == 2026));

    [Fact]
    public void Filter_NavigationPath_IsStillSupported()
        => Assert.Equal("primarycontactid/fullname eq 'a'", Filter(x => x.Primary!.FullName == "a"));

    // ───────── Literals ─────────

    [Fact]
    public void Filter_DateOnly_IsAnUnquotedIsoDate()
    {
        var day = new DateOnly(2026, 11, 15);

        Assert.Equal("birth eq 2026-11-15", Filter(x => x.Birth == day));
    }

    [Fact]
    public void Filter_UnsignedInteger_IsNotQuoted()
        => Assert.Equal("rank eq 7", Filter(x => x.Rank == 7u));

    [Fact]
    public void Literal_DateTimeOffset_IsConvertedToUtc()
    {
        var value = new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(-7));

        Assert.Equal("2026-11-15T16:00:00Z", ODataLiteral.Format(value));
    }

    [Fact]
    public void Literal_LocalDateTime_IsConvertedToUtc()
    {
        var local = new DateTime(2026, 11, 15, 9, 0, 0, DateTimeKind.Local);

        Assert.Equal(local.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss") + "Z", ODataLiteral.Format(local));
    }

    [Fact]
    public async Task Function_DateParameters_AreConvertedToUtc()
    {
        var (client, handler) = CreateClient("{}");
        var value = new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(-7));

        await client.Function<object>("F").WithParameter("At", value).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("2026-11-15T16:00:00Z", handler.Requests[0].QueryOption("@p1"));
    }

    // ───────── Projections ─────────

    [Fact]
    public void Select_PropertyOfRelatedRecord_Throws()
    {
        var (client, _) = CreateClient();

        Assert.Throws<ArgumentException>(() => client.Query<Probe>().Select(x => x.Primary!.FullName));
    }

    [Fact]
    public void Select_ComputedProjection_Throws()
    {
        var (client, _) = CreateClient();

        Assert.Throws<ArgumentException>(() => client.Query<Probe>().Select(x => new { Upper = x.Name.ToUpper() }));
    }

    [Fact]
    public async Task Select_BoxedAndNullableValueMembers_SelectTheColumn()
    {
        var (client, handler) = CreateClient();

        await client.Query<Probe>()
            .Select<object>(x => x.Revenue)
            .Select(x => x.Employees!.Value)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal("revenue,employees", handler.Requests[0].QueryOption("$select"));
    }

    // ───────── Options that accumulate ─────────

    [Fact]
    public async Task Expand_RepeatedWhere_IsCombinedWithAnd()
    {
        var (client, handler) = CreateClient();

        await client.Query<Probe>()
            .Expand<ProbeContact>("contacts", e => e.Where(c => c.FullName == "a").Where("statecode eq 0"))
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal("contacts($filter=(fullname eq 'a') and (statecode eq 0))", handler.Requests[0].QueryOption("$expand"));
    }

    [Fact]
    public async Task Aggregate_RepeatedWhere_IsCombinedWithAnd()
    {
        var (client, handler) = CreateClient();

        await client.Aggregate<Probe>()
            .Where(x => x.StateCode == 0)
            .Where(x => x.Revenue > 5)
            .Count("total")
            .GetListAsync<object>(TestContext.Current.CancellationToken);

        Assert.Equal(
            "filter((statecode eq 0) and (revenue gt 5))/aggregate($count as total)",
            handler.Requests[0].QueryOption("$apply"));
    }

    // ───────── Retrieve, paging, actions ─────────

    [Fact]
    public async Task Retrieve_WithoutIdOrAlternateKey_ThrowsAndSendsNothing()
    {
        var (client, handler) = CreateClient();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.Entity<Probe>().Select(x => x.Name).RetrieveAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.Entity<Probe>().RetrieveWithMetadataAsync(TestContext.Current.CancellationToken));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task GetAll_WithPageSizeAboveMaximum_Throws()
    {
        var (client, handler) = CreateClient();

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
            () => client.Query<Probe>().GetAllAsync(5001, TestContext.Current.CancellationToken));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Stream_DoesNotRequestCount()
    {
        var (client, handler) = CreateClient();

        await client.Query<Probe>().Count().GetAllAsync(ct: TestContext.Current.CancellationToken);

        Assert.Null(handler.Requests[0].QueryOption("$count"));
    }

    [Fact]
    public async Task Action_ParameterByExpression_UsesTheSerializedPropertyName()
    {
        var (client, handler) = CreateClient("{}");

        await client.Action<ActionRequest, object>("DoIt")
            .WithParameter(r => r.Status, 3)
            .WithParameter(r => r.Note, "n")
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var (requestClient, requestHandler) = CreateClient("{}");
        await requestClient.Action<ActionRequest, object>("DoIt")
            .WithRequest(new ActionRequest { Status = 3, Note = "n" })
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("{\"Status\":3,\"Renamed\":\"n\"}", handler.Requests[0].Body);
        Assert.Equal(requestHandler.Requests[0].Body, handler.Requests[0].Body);
    }

    // ───────── FetchXML filters ─────────

    private static string Fetch(System.Linq.Expressions.Expression<Func<Probe, bool>> predicate)
        => new FetchXmlFilterVisitor().ToFetchXmlFilter(predicate);

    [Fact]
    public void Fetch_StringNamedNull_IsAValueNotANullCheck()
        => Assert.Equal("<condition attribute=\"name\" operator=\"eq\" value=\"null\" />", Fetch(x => x.Name == "null"));

    [Fact]
    public void Fetch_NullLiteral_IsANullCheck()
        => Assert.Equal("<condition attribute=\"name\" operator=\"not-null\" />", Fetch(x => x.Name != null));

    [Fact]
    public void Fetch_NullableValueAndHasValue_AreSupported()
    {
        Assert.Equal("<condition attribute=\"employees\" operator=\"gt\" value=\"5\" />", Fetch(x => x.Employees!.Value > 5));
        Assert.Equal("<condition attribute=\"employees\" operator=\"not-null\" />", Fetch(x => x.Employees.HasValue));
        Assert.Equal("<condition attribute=\"employees\" operator=\"null\" />", Fetch(x => !x.Employees.HasValue));
    }

    [Fact]
    public void Fetch_DateValues_AreUtc()
    {
        var value = new DateTimeOffset(2026, 11, 15, 9, 0, 0, TimeSpan.FromHours(-7)).LocalDateTime;

        Assert.Equal(
            "<condition attribute=\"createdon\" operator=\"gt\" value=\"2026-11-15T16:00:00Z\" />",
            Fetch(x => x.CreatedOn > value));
    }

    [Fact]
    public void Fetch_UnsupportedExpression_Throws()
    {
        Assert.Throws<NotSupportedException>(() => Fetch(x => x.Revenue == (x.StateCode > 0 ? 1m : 2m)));
        Assert.Throws<NotSupportedException>(() => Fetch(x => x.Primary!.FullName == "a"));
    }

    // ───────── Constant conditions ─────────

    // Dataverse ignores a constant in a filter (checked 2026-12-01): "true or X" and "false and X" both filtered by X,
    // and "false" alone returned every row. Constants are folded away before translation (#48).
    [Theory]
    [InlineData(true, "")]
    [InlineData(false, "statecode eq 1")]
    public void Filter_CapturedFlagOrCondition_IsFolded(bool flag, string expected)
    {
        Assert.Equal(expected, Filter(x => flag || x.StateCode == 1));
        Assert.Equal(expected, Filter(x => x.StateCode == 1 || flag));
    }

    [Fact]
    public void Filter_TrueAndCondition_IsTheCondition()
    {
        var on = true;

        Assert.Equal("statecode eq 1", Filter(x => on && x.StateCode == 1));
        Assert.Equal("statecode eq 1", Filter(x => x.StateCode == 1 && on));
        Assert.Equal("statecode eq 1 and revenue gt 5", Filter(x => x.StateCode == 1 && (!on || x.Revenue > 5)));
    }

    [Fact]
    public void Filter_OptionalFilterIdiom_DropsTheFilterWhenTheValueIsNull()
    {
        string? name = null;
        Assert.Equal(string.Empty, Filter(x => name == null || x.Name == name));

        name = "a";
        Assert.Equal("name eq 'a'", Filter(x => name == null || x.Name == name));
    }

    [Fact]
    public void Filter_AlwaysTrue_IsNoFilter()
    {
        Assert.Equal(string.Empty, Filter(x => true));
        Assert.Equal(string.Empty, Fetch(x => true));
    }

    [Fact]
    public void Filter_AlwaysFalse_Throws()
    {
        var off = false;

        Assert.Contains("always false", Assert.Throws<NotSupportedException>(() => Filter(x => off && x.StateCode == 1)).Message);
        Assert.Throws<NotSupportedException>(() => Filter(x => false));
        Assert.Throws<NotSupportedException>(() => Filter(x => !(!off || x.StateCode == 1)));
        Assert.Throws<NotSupportedException>(() => Fetch(x => off && x.StateCode == 1));
    }

    [Fact]
    public void Fetch_CapturedFlags_AreFolded()
    {
        bool on = true, off = false;
        const string condition = "<condition attribute=\"statecode\" operator=\"eq\" value=\"1\" />";

        Assert.Equal(condition, Fetch(x => off || x.StateCode == 1));
        Assert.Equal(condition, Fetch(x => on && x.StateCode == 1));
        Assert.Equal(string.Empty, Fetch(x => on || x.StateCode == 1));
    }

    // ───────── A condition compared with a constant ─────────

    // FetchXML nested the condition inside an attribute name (attribute="<condition ... />"), which is not XML (#50).
    // The comparison is now the condition or its negation, in both translators.
    [Fact]
    public void Filter_ConditionComparedWithAConstant_IsTheConditionOrItsNegation()
    {
        Assert.Equal("not (contains(name, 'a'))", Filter(x => x.Name.Contains("a") == false));
        Assert.Equal("contains(name, 'a')", Filter(x => x.Name.Contains("a") == true));
        Assert.Equal("contains(name, 'a')", Filter(x => x.Name.Contains("a") != false));
        Assert.Equal("not (contains(name, 'a'))", Filter(x => false == x.Name.Contains("a")));
        Assert.Equal("not (employees ne null)", Filter(x => x.Employees.HasValue == false));
        Assert.Equal("statecode gt 5", Filter(x => (x.StateCode > 5) == true));
        Assert.Equal("not (statecode gt 5 and revenue gt 1)", Filter(x => (x.StateCode > 5 && x.Revenue > 1) != true));
    }

    [Fact]
    public void Fetch_ConditionComparedWithAConstant_IsTheConditionOrItsNegation()
    {
        Assert.Equal("<condition attribute=\"name\" operator=\"not-like\" value=\"%a%\" />", Fetch(x => x.Name.Contains("a") == false));
        Assert.Equal("<condition attribute=\"name\" operator=\"like\" value=\"%a%\" />", Fetch(x => x.Name.Contains("a") != false));
        Assert.Equal("<condition attribute=\"employees\" operator=\"null\" />", Fetch(x => x.Employees.HasValue == false));
        Assert.Equal("<condition attribute=\"statecode\" operator=\"gt\" value=\"5\" />", Fetch(x => (x.StateCode > 5) == true));
        Assert.Equal("<condition attribute=\"statecode\" operator=\"le\" value=\"5\" />", Fetch(x => true != (x.StateCode > 5)));
    }

    [Fact]
    public void Filter_ConditionComparedWithACapturedFlag_IsFolded()
    {
        var wanted = false;

        Assert.Equal("not (contains(name, 'a'))", Filter(x => x.Name.Contains("a") == wanted));
    }

    [Fact]
    public void Fetch_TwoConditionsComparedWithEachOther_Throws()
    {
        var ex = Assert.Throws<NotSupportedException>(() => Fetch(x => (x.StateCode > 5) == (x.Revenue > 1)));

        Assert.Contains("not two conditions", ex.Message);
    }

    // ───────── FetchXML values with tabs and line breaks ─────────

    // A literal tab or line break in an attribute value becomes a space when the query is parsed, which the executor
    // does before sending it, so x.Name == "a\nb" was sent as "a b" (#54).
    [Fact]
    public void Fetch_TabsAndLineBreaksInAValue_AreCharacterReferences()
    {
        Assert.Equal("<condition attribute=\"name\" operator=\"eq\" value=\"a&#9;b&#10;c&#13;d\" />", Fetch(x => x.Name == "a\tb\nc\rd"));
        Assert.Equal("<condition attribute=\"name\" operator=\"like\" value=\"%a&#10;b%\" />", Fetch(x => x.Name.Contains("a\nb")));
    }

    [Fact]
    public async Task Fetch_TabsAndLineBreaksInAValue_ReachTheRequestUnchanged()
    {
        var (client, handler) = CreateClient();
        var names = new[] { "in\r\nlist" };

        await client.FetchBuilder<Probe>("probe")
            .AddFilter(x => x.Name == "a\tb\nc\rd" || names.Contains(x.Name))
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var sent = System.Xml.Linq.XElement.Parse(handler.Requests[0].QueryOption("fetchXml")!);
        Assert.Equal("a\tb\nc\rd", (string?)sent.Descendants("condition").First().Attribute("value"));
        Assert.Equal("in\r\nlist", sent.Descendants("value").Single().Value);
    }

    // ───────── Inputs that were sent on unchecked (#58) ─────────

    private class Tagged
    {
        public string Name { get; set; } = string.Empty;
        public List<string> Tags { get; set; } = [];
        public double Score { get; set; }
    }

    private static bool Contains(string text, string part) => text.Contains(part, StringComparison.Ordinal);

    // The list was evaluated, which failed with "unbound variable: x".
    [Fact]
    public void Filter_ContainsOnAListReadFromTheRecord_ThrowsNotSupported()
    {
        var odata = Assert.Throws<NotSupportedException>(() => new ODataExpressionVisitor().ToODataFilter((Tagged x) => x.Tags.Contains("a")));
        Assert.Contains("it is read from the record", odata.Message);

        Assert.Throws<NotSupportedException>(() => new FetchXmlFilterVisitor().ToFetchXmlFilter((Tagged x) => x.Tags.Contains("a")));
        Assert.Throws<NotSupportedException>(() => new ODataExpressionVisitor().ToODataFilter((Tagged x) => Contains(x.Name, "a")));
    }

    // EqualUserId("ownerid") was sent as PropertyName=''ownerid''.
    [Fact]
    public void Filter_QueryFunctionOnAColumnNamedByText_UsesTheName()
    {
        var column = "new_approverid";

        Assert.Equal("Microsoft.Dynamics.CRM.EqualUserId(PropertyName='ownerid')", Filter(x => DataverseFunctions.EqualUserId("ownerid")));
        Assert.Equal("Microsoft.Dynamics.CRM.EqualUserId(PropertyName='new_approverid') and statecode eq 0",
            Filter(x => DataverseFunctions.EqualUserId(column) && x.StateCode == 0));
        Assert.Equal("Microsoft.Dynamics.CRM.In(PropertyName='new_code',PropertyValues=[\"a\"])", Filter(x => DataverseFunctions.In("new_code", "a")));
    }

    [Fact]
    public void Filter_QueryFunctionOnSomethingThatIsNotAColumn_Throws()
    {
        Assert.Throws<NotSupportedException>(() => Filter(x => DataverseFunctions.EqualUserId(42)));
        Assert.Throws<NotSupportedException>(() => Filter(x => DataverseFunctions.EqualUserId("owner'id")));
        Assert.Throws<NotSupportedException>(() => Filter(x => DataverseFunctions.EqualUserId(null)));
    }

    // In(x.Name) was sent as PropertyValues=[], and a null value as "".
    [Fact]
    public void Filter_QueryFunctionWithNoValuesOrANullValue_Throws()
    {
        var none = Array.Empty<string>();

        Assert.Contains("was given no values", Assert.Throws<ArgumentException>(() => Filter(x => DataverseFunctions.In(x.Name))).Message);
        Assert.Throws<ArgumentException>(() => Filter(x => DataverseFunctions.NotIn(x.Name, none)));
        Assert.Contains("cannot contain null", Assert.Throws<NotSupportedException>(() => Filter(x => DataverseFunctions.In(x.Name, "a", null!))).Message);
    }

    // The comparison argument was dropped, and Dataverse does not match case.
    [Fact]
    public void Filter_StringFunctionWithAComparison_AcceptsOnlyOnesThatIgnoreCase()
    {
        Assert.Equal("contains(name, 'a')", Filter(x => x.Name.Contains("a", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal("startswith(name, 'a')", Filter(x => x.Name.StartsWith("a", StringComparison.InvariantCultureIgnoreCase)));
        Assert.Equal("<condition attribute=\"name\" operator=\"like\" value=\"%a\" />", Fetch(x => x.Name.EndsWith("a", StringComparison.CurrentCultureIgnoreCase)));

        var ex = Assert.Throws<NotSupportedException>(() => Filter(x => x.Name.Contains("a", StringComparison.Ordinal)));
        Assert.Contains("without regard to case", ex.Message);
        Assert.Throws<NotSupportedException>(() => Filter(x => x.Name.StartsWith("a", StringComparison.CurrentCulture)));
        Assert.Throws<NotSupportedException>(() => Filter(x => x.Name.StartsWith("a", false, null)));
        Assert.Throws<NotSupportedException>(() => Fetch(x => x.Name.EndsWith("a", StringComparison.Ordinal)));
    }

    // OData sent "employees gt null"; FetchXML already threw.
    [Fact]
    public void Filter_OrderingComparisonWithANullValue_Throws()
    {
        int? none = null;

        Assert.Contains("null has no order", Assert.Throws<NotSupportedException>(() => Filter(x => x.Employees > none)).Message);
        Assert.Throws<NotSupportedException>(() => Filter(x => none <= x.Employees));
        Assert.Contains("null has no order", Assert.Throws<NotSupportedException>(() => Fetch(x => x.Employees > none)).Message);
        Assert.Equal("employees eq null", Filter(x => x.Employees == none));
    }

    [Fact]
    public void Filter_EmptyList_SaysWhatToDo()
    {
        var empty = new List<int>();

        Assert.Contains("skip the query when the list is empty", Assert.Throws<ArgumentException>(() => Filter(x => empty.Contains(x.StateCode))).Message);
        Assert.Contains("skip the query when the list is empty", Assert.Throws<ArgumentException>(() => Fetch(x => empty.Contains(x.StateCode))).Message);
    }

    // NaN and the infinities were written as "NaN" and "Infinity".
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void Filter_NumberThatIsNotFinite_Throws(double value)
    {
        var values = new[] { value };

        Assert.Throws<NotSupportedException>(() => new ODataExpressionVisitor().ToODataFilter((Tagged x) => x.Score < value));
        Assert.Throws<NotSupportedException>(() => new FetchXmlFilterVisitor().ToFetchXmlFilter((Tagged x) => x.Score < value));
        Assert.Throws<NotSupportedException>(() => new ODataExpressionVisitor().ToODataFilter((Tagged x) => values.Contains(x.Score)));
        Assert.Throws<NotSupportedException>(() => AlternateKeyFormatter.FormatValue(value));
        Assert.Throws<NotSupportedException>(() => AlternateKeyFormatter.FormatValue((float)value));
    }

    // A byte[] was written as 'System.Byte[]' and a TimeSpan as quoted text.
    [Fact]
    public void AlternateKey_ValueOfATypeAKeyCannotHold_Throws()
    {
        var (client, _) = CreateClient();

        var ex = Assert.Throws<ArgumentException>(() => AlternateKeyFormatter.FormatValue(new byte[] { 1 }));
        Assert.Contains("byte[] cannot be an alternate key value", ex.Message);
        Assert.Throws<ArgumentException>(() => AlternateKeyFormatter.FormatValue(TimeSpan.FromHours(1)));
        Assert.Throws<ArgumentException>(() => AlternateKeyFormatter.FormatValue(new TimeOnly(1, 2), KeyPlacement.JsonBody));
        Assert.Throws<ArgumentException>(() => client.Entity<Probe>().UsingAlternateKey("new_code", new object()));
    }

    // ───────── Fractions of a second ─────────

    // Dataverse keeps whole seconds and drops a value's fraction (checked 2026-12-01). For >= and < that differs from
    // C#: a record at 12:00:01 is before 12:00:01.5, but "ge 12:00:01" matched it and "lt 12:00:01" did not (#60).
    [Fact]
    public void Filter_DateWithAFraction_IsRoundedUpForGreaterOrEqualAndLessThan()
    {
        var value = new DateTime(2026, 11, 18, 12, 0, 1, 500, DateTimeKind.Utc);

        Assert.Equal("createdon ge 2026-11-18T12:00:02Z", Filter(x => x.CreatedOn >= value));
        Assert.Equal("createdon lt 2026-11-18T12:00:02Z", Filter(x => x.CreatedOn < value));
        Assert.Equal("createdon ge 2026-11-18T12:00:02Z", Filter(x => value <= x.CreatedOn));
        Assert.Equal("createdon lt 2026-11-18T12:00:02Z", Filter(x => value > x.CreatedOn));
        Assert.Equal("<condition attribute=\"createdon\" operator=\"ge\" value=\"2026-11-18T12:00:02Z\" />", Fetch(x => x.CreatedOn >= value));
        Assert.Equal("<condition attribute=\"createdon\" operator=\"lt\" value=\"2026-11-18T12:00:02Z\" />", Fetch(x => value > x.CreatedOn));
    }

    [Fact]
    public void Filter_DateWithAFraction_IsTruncatedForTheOtherOperators()
    {
        var value = new DateTime(2026, 11, 18, 12, 0, 1, 500, DateTimeKind.Utc);

        Assert.Equal("createdon gt 2026-11-18T12:00:01Z", Filter(x => x.CreatedOn > value));
        Assert.Equal("createdon le 2026-11-18T12:00:01Z", Filter(x => x.CreatedOn <= value));
        Assert.Equal("createdon gt 2026-11-18T12:00:01Z", Filter(x => value < x.CreatedOn));
        Assert.Equal("createdon le 2026-11-18T12:00:01Z", Filter(x => value >= x.CreatedOn));
        Assert.Equal("createdon eq 2026-11-18T12:00:01Z", Filter(x => x.CreatedOn == value));
    }

    [Fact]
    public void Filter_DateWithoutAFraction_IsUnchanged()
    {
        var value = new DateTime(2026, 11, 18, 12, 0, 1, DateTimeKind.Utc);

        Assert.Equal("createdon ge 2026-11-18T12:00:01Z", Filter(x => x.CreatedOn >= value));
        Assert.Equal("createdon lt 2026-11-18T12:00:01Z", Filter(x => x.CreatedOn < value));
    }

    // ───────── Conversions around a column ─────────

    private enum ProbeState : long { Active = 0, Closed = 1 }

    // (int)x.Revenue == 5 is true for 5.7 in C#; it was sent as revenue eq 5, which is not (#56).
    [Fact]
    public void Filter_ConversionThatCanChangeTheColumnsValue_Throws()
    {
        var ex = Assert.Throws<NotSupportedException>(() => Filter(x => (int)x.Revenue == 5));
        Assert.Contains("converting decimal to int can change the value", ex.Message);

        Assert.Throws<NotSupportedException>(() => Filter(x => (double)x.Revenue > 5.5));
        Assert.Throws<NotSupportedException>(() => Filter(x => (short)x.StateCode == 1));
        Assert.Throws<NotSupportedException>(() => Filter(x => (int)x.Rank == 1));
        Assert.Throws<NotSupportedException>(() => Filter(x => (short)x.Employees!.Value == 1 || x.StateCode == 2));
        Assert.Throws<NotSupportedException>(() => Fetch(x => (int)x.Revenue == 5));
        Assert.Throws<NotSupportedException>(() => Fetch(x => new[] { 1, 2 }.Contains((int)x.Revenue)));
    }

    [Fact]
    public void Filter_ConversionThatKeepsTheColumnsValue_IsLookedThrough()
    {
        long big = 5;
        var limit = 2.5m;

        Assert.Equal("statecode eq 5", Filter(x => x.StateCode == big));           // int to long
        Assert.Equal("statecode gt 2.5", Filter(x => x.StateCode > limit));         // int to decimal
        Assert.Equal("employees eq 5", Filter(x => (long?)x.Employees == big));     // int? to long?
        Assert.Equal("statecode eq 1", Filter(x => (ProbeState)x.StateCode == ProbeState.Closed)); // a number to an enum
        Assert.Equal("rank eq 7", Filter(x => (long)x.Rank == 7));                  // uint to long
        Assert.Equal("<condition attribute=\"statecode\" operator=\"eq\" value=\"5\" />", Fetch(x => x.StateCode == big));
    }

    [Fact]
    public void Filter_ConversionOfAValue_IsComputedOnTheClient()
    {
        var precise = 5.7m;

        Assert.Equal("statecode eq 5", Filter(x => x.StateCode == (int)precise));
    }

    // ───────── char columns ─────────

    private class Coded
    {
        public char Grade { get; set; }
        public char? Initial { get; set; }
        public int Level { get; set; }
    }

    private static string CodedFilter(System.Linq.Expressions.Expression<Func<Coded, bool>> predicate)
        => new ODataExpressionVisitor().ToODataFilter(predicate);

    private static string CodedFetch(System.Linq.Expressions.Expression<Func<Coded, bool>> predicate)
        => new FetchXmlFilterVisitor().ToFetchXmlFilter(predicate);

    // C# compares characters as numbers, so x.Grade == 'A' was sent as grade eq 65 (#55).
    [Fact]
    public void Filter_CharColumn_IsComparedWithTheCharacter()
    {
        var grade = 'B';

        Assert.Equal("grade eq 'A'", CodedFilter(x => x.Grade == 'A'));
        Assert.Equal("grade ne 'A'", CodedFilter(x => x.Grade != 'A'));
        Assert.Equal("grade eq 'B'", CodedFilter(x => x.Grade == grade));
        Assert.Equal("grade eq 'A'", CodedFilter(x => 'A' == x.Grade));
        Assert.Equal("initial eq 'A'", CodedFilter(x => x.Initial == 'A'));
        Assert.Equal("initial eq null", CodedFilter(x => x.Initial == null));
        Assert.Equal("grade eq ''''", CodedFilter(x => x.Grade == '\''));
        Assert.Equal("level eq 65", CodedFilter(x => x.Level == 'A')); // an int column is still compared with the number
    }

    [Fact]
    public void Fetch_CharColumn_IsComparedWithTheCharacter()
    {
        Assert.Equal("<condition attribute=\"grade\" operator=\"eq\" value=\"A\" />", CodedFetch(x => x.Grade == 'A'));
        Assert.Equal("<condition attribute=\"initial\" operator=\"ne\" value=\"&amp;\" />", CodedFetch(x => x.Initial != '&'));
        Assert.Equal("<condition attribute=\"initial\" operator=\"null\" />", CodedFetch(x => x.Initial == null));
    }

    [Fact]
    public void Filter_CharColumnInAList_UsesTheCharacters()
    {
        var grades = new[] { 'A', 'B' };

        Assert.Equal("Microsoft.Dynamics.CRM.In(PropertyName='grade',PropertyValues=[\"A\",\"B\"])", CodedFilter(x => grades.Contains(x.Grade)));
        Assert.Equal("<condition attribute=\"grade\" operator=\"in\"><value>A</value><value>B</value></condition>", CodedFetch(x => grades.Contains(x.Grade)));
    }

    // ───────── Telemetry ─────────

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task Logs_IncludeTheQueryStringOnlyWhenEnabled(bool includeQuery, bool expectQuery)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddJsonResponse(_ => true, new { value = Array.Empty<object>() });
        var logger = new TestLogger<DataverseClient>();
        var client = new DataverseClient(
            new DataverseClientOptions
            {
                BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2",
                TokenProvider = () => Task.FromResult("test-token"),
                IncludeQueryInTelemetry = includeQuery
            },
            new HttpClient(handler),
            logger);

        await client.Query<Probe>().Where(x => x.Name == "secret").GetListAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(logger.Entries);
        Assert.All(logger.Entries, entry => Assert.Contains("/probes", entry.Message));
        Assert.All(logger.Entries, entry => Assert.Equal(expectQuery, entry.Message.Contains("secret")));
    }

    // ───────── Batch ─────────

    [Fact]
    public async Task Batch_ContentId_IsAHeaderOfTheMimePart()
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(string.Empty)
        });
        var client = new DataverseClient(
            "https://test.crm.dynamics.com/api/data/v9.2",
            () => Task.FromResult("test-token"),
            new HttpClient(handler));

        await client.Batch()
            .AddCreate(new Probe { Name = "a" })
            .AddGet("probes?$top=1")
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var body = handler.Requests[0].Body!;
        Assert.Matches(@"Content-ID: 1\r\n\r\nPOST ", body);
        Assert.Matches(@"Content-ID: 2\r\n\r\nGET ", body);
        Assert.Equal(2, body.Split("Content-ID:").Length - 1);
    }
}
