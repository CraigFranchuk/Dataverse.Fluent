using System.Linq.Expressions;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;
using static Dataverse.Fluent.IntegrationTests.FilterValueTests;

namespace Dataverse.Fluent.IntegrationTests;

// FetchXML filter values by CLR type, checked by the rows they return, and compared with the same OData filter.
// The FetchXML visitor formats values on its own (bool as 1/0, dates as UTC with Z), so it is tested separately
// from FilterValueTests. Records created here are deleted by the fixture when the run ends.
[Collection("Dataverse Integration Tests")]
public class FetchXmlValueTests : IClassFixture<DataverseTestFixture>, IAsyncLifetime
{
    private readonly DataverseTestFixture _fixture;
    private readonly string _tag = "Fx " + Guid.NewGuid().ToString("N")[..8];

    private Guid _a, _b, _contact;
    private DateTime _aCreatedOn;

    public FetchXmlValueTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _contact = (await _fixture.Client.Entity<ValueContact>()
            .SetFrom(new ValueContact { LastName = _tag, BirthDate = new DateOnly(1990, 5, 17) })
            .ReturnRepresentation().CreateAsync(Ct)).Entity!.ContactId;

        var a = (await _fixture.Client.Entity<ValueAccount>()
            .SetFrom(new ValueAccount
            {
                Name = $"{_tag} A", Revenue = 123456789012.35m, Latitude = 47.6062, Employees = 42, CreditOnHold = true,
                Industry = Industry.Accounting, CreditLimit = 100m, Phone = $"{_tag} A",
            })
            .SetLookup("primarycontactid", "contacts", _contact)
            .ReturnRepresentation().CreateAsync(Ct)).Entity!;
        _a = a.AccountId;
        _aCreatedOn = a.CreatedOn;

        _b = (await _fixture.Client.Entity<ValueAccount>()
            .SetFrom(new ValueAccount
            {
                Name = $"{_tag} B", Revenue = 0.01m, Latitude = -33.8688, Employees = 0, CreditOnHold = false, CreditLimit = 100m,
                Phone = "other",
            })
            .ReturnRepresentation().CreateAsync(Ct)).Entity!.AccountId;
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    // The IDs of this class's accounts that match the filter, through FetchXML; and the same filter through OData.
    private async Task<Guid[]> FetchAsync(Expression<Func<FetchAccount, bool>> filter)
    {
        var tag = _tag;
        var rows = await _fixture.Client.FetchBuilder<FetchAccount>("account")
            .AddAttribute(x => x.AccountId)
            .AddFilter(x => x.Name.StartsWith(tag))
            .AddFilter(filter)
            .ExecuteAsync(Ct);
        return Order(rows.Select(r => r.AccountId));
    }

    private async Task<Guid[]> ODataAsync(Expression<Func<FetchAccount, bool>> filter)
    {
        var tag = _tag;
        var rows = await _fixture.Client.Query<FetchAccount>()
            .Select(x => new { x.AccountId })
            .Where(x => x.Name.StartsWith(tag))
            .Where(filter)
            .GetListAsync(Ct);
        return Order(rows.Select(r => r.AccountId));
    }

    private Guid[] Order(IEnumerable<Guid> ids) => ids.OrderBy(id => id == _a ? 0 : id == _b ? 1 : 2).ToArray();

    // Asserts the FetchXML and OData filters both return exactly the expected records.
    private async Task AssertBothAsync(Guid[] expected, Expression<Func<FetchAccount, bool>> filter)
    {
        Assert.Equal(expected, await FetchAsync(filter));
        Assert.Equal(expected, await ODataAsync(filter));
    }

    // ───────── Dates ─────────

    [Fact]
    public async Task DateTime_IsReadAsUtc_LikeOData()
    {
        var utc = _aCreatedOn;
        var local = _aCreatedOn.ToLocalTime();
        var unspecified = DateTime.SpecifyKind(_aCreatedOn, DateTimeKind.Unspecified);
        var withMs = _aCreatedOn.AddMilliseconds(999);

        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn == utc);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn == local);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn == unspecified);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn == withMs);
        await AssertBothAsync([], x => x.Name.EndsWith(" A") && x.CreatedOn < utc);
        await AssertBothAsync([], x => x.Name.EndsWith(" A") && x.CreatedOn > utc);
    }

    [Fact]
    public async Task DateTime_WithAFraction_ComparesAsInCSharp()
    {
        // Dataverse drops a value's fraction, so until 2.0 ">= created + 0.5s" matched the record and "<" did not.
        var later = _aCreatedOn.AddMilliseconds(500);
        var earlier = _aCreatedOn.AddMilliseconds(-500);

        await AssertBothAsync([], x => x.Name.EndsWith(" A") && x.CreatedOn >= later);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn < later);
        await AssertBothAsync([], x => x.Name.EndsWith(" A") && x.CreatedOn > later);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn <= later);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn >= earlier);
        await AssertBothAsync([], x => x.Name.EndsWith(" A") && x.CreatedOn < earlier);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn > earlier);
        await AssertBothAsync([], x => x.Name.EndsWith(" A") && x.CreatedOn <= earlier);
    }

    [Fact]
    public async Task DateTime_AnHourOff_DoesNotMatch()
    {
        // Proves the Z is honoured: if Dataverse read the value in the user's time zone, one of these would match.
        var earlier = _aCreatedOn.AddHours(-1);
        var later = _aCreatedOn.AddHours(1);

        await AssertBothAsync([], x => x.Name.EndsWith(" A") && (x.CreatedOn == earlier || x.CreatedOn == later));
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && x.CreatedOn > earlier && x.CreatedOn < later);
    }

    [Fact]
    public async Task DateOnly_OnADateOnlyColumn()
    {
        var tag = _tag;
        var birthday = new DateOnly(1990, 5, 17);
        var dayAfter = birthday.AddDays(1);

        var on = await _fixture.Client.FetchBuilder<ValueContact>("contact").AddAttribute(c => c.ContactId)
            .AddFilter(c => c.LastName == tag && c.BirthDate == birthday).ExecuteAsync(Ct);
        var after = await _fixture.Client.FetchBuilder<ValueContact>("contact").AddAttribute(c => c.ContactId)
            .AddFilter(c => c.LastName == tag && c.BirthDate >= dayAfter).ExecuteAsync(Ct);

        Assert.Equal(_contact, Assert.Single(on).ContactId);
        Assert.Empty(after);
    }

    // ───────── Numbers, booleans, enums, null ─────────

    [Fact]
    public async Task Numbers()
    {
        long zero = 0;

        await AssertBothAsync([_a], x => x.Revenue == 123456789012.35m);
        await AssertBothAsync([_b], x => x.Revenue < 0.1m);
        await AssertBothAsync([_a], x => x.Latitude == 47.6062);
        await AssertBothAsync([_b], x => x.Latitude < -33.0);
        await AssertBothAsync([_a, _b], x => x.Latitude > -1e20);
        await AssertBothAsync([_a], x => x.Latitude > 1e-5);
        await AssertBothAsync([_a], x => x.Employees == 42);
        await AssertBothAsync([_a, _b], x => x.VersionNumber > zero);
    }

    [Fact]
    public async Task Bool_AsOneAndZero()
    {
        await AssertBothAsync([_a], x => x.CreditOnHold == true);
        await AssertBothAsync([_b], x => x.CreditOnHold == false);
        await AssertBothAsync([_b], x => !(x.CreditOnHold == true));
    }

    [Fact]
    public async Task Bool_UsedAsTheCondition_FiltersTheRecords()
    {
        // Until 1.1.1 both translators sent the bare column ($filter=creditonhold, or the attribute name as text in a
        // FetchXML filter), which Dataverse accepts and ignores: every record matched, with the flag set or not.
        await AssertBothAsync([_a], x => x.CreditOnHold!.Value);
        await AssertBothAsync([_b], x => !x.CreditOnHold!.Value);
        await AssertBothAsync([_a], x => x.Employees > 1 && x.CreditOnHold!.Value);
        await AssertBothAsync([_b], x => x.Employees == 0 || x.CreditOnHold!.Value && x.Employees == 0);

        // Until 2.0 a cast was not recognised and the bare column was sent again; FetchXML also dropped the negation.
        await AssertBothAsync([_a], x => (bool)x.CreditOnHold!);
        await AssertBothAsync([_b], x => !(bool)x.CreditOnHold!);
    }

    [Fact]
    public async Task Enum_AndNull()
    {
        await AssertBothAsync([_a], x => x.Industry == Industry.Accounting);
        await AssertBothAsync([_b], x => x.Industry == null);
        await AssertBothAsync([_a], x => x.Industry.HasValue);
        await AssertBothAsync([_b], x => !x.Industry.HasValue);
    }

    [Fact]
    public async Task ConstantOnTheLeft_MeansTheSame()
    {
        // Until 1.0.2 FetchXML sent the value as the attribute name (attribute="42"), which Dataverse rejected.
        await AssertBothAsync([_a], x => 42 == x.Employees);
        await AssertBothAsync([_a], x => 10 < x.Employees);
        await AssertBothAsync([_b], x => 10 >= x.Employees);
        await AssertBothAsync([_b], x => null == x.Industry);
    }

    [Fact]
    public async Task ColumnComparedWithColumn_ComparesTheTwoValues()
    {
        // Until 2.0 FetchXML sent the second column's name as the value (value="creditlimit"): Dataverse rejected it on a
        // number column, and on a text column it matched records holding that text.
        await AssertBothAsync([_a], x => x.Revenue > x.CreditLimit);
        await AssertBothAsync([_b], x => x.CreditLimit > x.Revenue);
        await AssertBothAsync([], x => x.Revenue == x.CreditLimit);
        await AssertBothAsync([_a], x => x.Name == x.Phone);
        await AssertBothAsync([_b], x => x.Name != x.Phone);
    }

    [Fact]
    public async Task ConstantConditions_AreFoldedAway()
    {
        // Dataverse ignores a constant in a filter. Until 2.0 it was sent ("true or ...", or the text 1 in FetchXML), so
        // "on || X" returned only X's records instead of every record.
        bool on = true, off = false;
        string? none = null;

        await AssertBothAsync([_a, _b], x => on || x.Employees == 42);
        await AssertBothAsync([_a], x => off || x.Employees == 42);
        await AssertBothAsync([_a], x => on && x.Employees == 42);
        await AssertBothAsync([_a, _b], x => none == null || x.Name == none);
    }

    [Fact]
    public async Task ConditionComparedWithAConstant_IsTheConditionOrItsNegation()
    {
        // Until 2.0 FetchXML nested the condition inside an attribute name, which failed as invalid XML.
        await AssertBothAsync([_b], x => x.Name.EndsWith(" A") == false);
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") != false);
        await AssertBothAsync([_b], x => x.Industry.HasValue == false);
        await AssertBothAsync([_a], x => (x.Employees > 1) == true);
        await AssertBothAsync([_b], x => true != (x.Employees > 1));
    }

    [Fact]
    public async Task Negation_OfAnAndOrOr()
    {
        await AssertBothAsync([_b], x => !(x.Employees == 42 && x.CreditOnHold == true));
        await AssertBothAsync([], x => !(x.Employees == 42 || x.CreditOnHold == false));
    }

    // ───────── Strings ─────────

    [Theory]
    [InlineData("a&b<c>d")]
    [InlineData("O'Brien \"q\"")]
    [InlineData("ünïcødé 日本語 😀")]
    [InlineData("a+b#c/d?e")]
    // Until 2.0 a line break in a FetchXML value was sent as a space. Not a tab: no condition matches one (see FilterValueTests).
    [InlineData("line\nbreak")]
    [InlineData("cr\r\nlf")]
    public async Task String_Eq_MatchesExactly(string suffix)
    {
        var name = $"{_tag} S {suffix}";
        var id = (await _fixture.Client.Entity<ValueAccount>().Set(x => x.Name, name).ReturnRepresentation().CreateAsync(Ct)).Entity!.AccountId;

        await AssertBothAsync([id], x => x.Name == name);
        await AssertBothAsync([id], x => x.Name.EndsWith(suffix));
    }

    // ───────── A char property ─────────

    [Fact]
    public async Task CharProperty_IsComparedWithTheCharacter()
    {
        // Until 2.0 x.Initial == 'Q' was sent as a comparison with the number 81.
        var name = $"{_tag} Q";
        var id = (await _fixture.Client.Entity<ValueAccount>().SetFrom(new ValueAccount { Name = name, Phone = "Q" })
            .ReturnRepresentation().CreateAsync(Ct)).Entity!.AccountId;
        var letters = new[] { 'Q', 'Z' };

        async Task<Guid[]> BothAsync(Expression<Func<CharAccount, bool>> filter)
        {
            var odata = await _fixture.Client.Query<CharAccount>().Select(x => new { x.AccountId }).Where(x => x.Name == name).Where(filter).GetListAsync(Ct);
            var fetch = await _fixture.Client.FetchBuilder<CharAccount>("account").AddAttribute(x => x.AccountId)
                .AddFilter(x => x.Name == name).AddFilter(filter).ExecuteAsync(Ct);
            Assert.Equal(odata.Select(r => r.AccountId), fetch.Select(r => r.AccountId));
            return [.. odata.Select(r => r.AccountId)];
        }

        Assert.Equal([id], await BothAsync(x => x.Initial == 'Q'));
        Assert.Equal([id], await BothAsync(x => letters.Contains(x.Initial!.Value)));
        Assert.Empty(await BothAsync(x => x.Initial == 'Z'));
        Assert.Empty(await BothAsync(x => x.Initial != 'Q'));
    }

    [EntitySet("accounts")]
    public class CharAccount
    {
        [JsonPropertyName("accountid")] public Guid AccountId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("telephone1")] public char? Initial { get; set; }
    }

    // ───────── Empty columns under negation ─────────

    [Fact]
    public async Task Negation_OnAnEmptyColumn()
    {
        // _c holds no value in any of the columns filtered on.
        var tag = _tag;
        var c = (await _fixture.Client.Entity<ValueAccount>().Set(x => x.Name, $"{tag} C").ReturnRepresentation().CreateAsync(Ct)).Entity!.AccountId;
        var fortyTwo = new List<int> { 42 };

        // As in C#, a record with an empty column is not equal to a value, does not contain it and is not in a list.
        await AssertBothAsync([_b, c], x => x.Employees != 42);
        await AssertBothAsync([_b, c], x => !(x.Employees == 42));
        await AssertBothAsync([_b, c], x => x.Phone != tag + " A");
        await AssertBothAsync([_b, c], x => !x.Phone!.Contains(tag));
        await AssertBothAsync([_b, c], x => x.CreditOnHold != true);

        // Until 2.0 the OData filter was not(In(...)), which Dataverse rejects; it is NotIn now.
        await AssertBothAsync([_b, c], x => !fortyTwo.Contains(x.Employees!.Value));
        await AssertBothAsync([_b, c], x => !(x.Employees > 5 && fortyTwo.Contains(x.Employees!.Value)));

        // Unlike C#, where !(null > 5) is true: an empty column matches neither an ordering comparison nor its negation.
        await AssertBothAsync([_b], x => !(x.Employees > 5));
        await AssertBothAsync([_a], x => !(x.Employees <= 5));
    }

    // ───────── Lists ─────────

    [Fact]
    public async Task ListOfDates_IsReadAsUtc_LikeAComparison()
    {
        // Until 2.0 the OData In list wrote a date in the general format with no zone, so a Local value was sent as
        // local time and matched nothing.
        var local = new[] { _aCreatedOn.ToLocalTime(), _aCreatedOn.AddDays(-30) };
        var utc = new[] { _aCreatedOn };
        var hourOff = new[] { _aCreatedOn.AddHours(1).ToLocalTime(), _aCreatedOn.AddHours(-1) };

        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && local.Contains(x.CreatedOn));
        await AssertBothAsync([_a], x => x.Name.EndsWith(" A") && utc.Contains(x.CreatedOn));
        await AssertBothAsync([], x => x.Name.EndsWith(" A") && hourOff.Contains(x.CreatedOn));
    }

    [Fact]
    public async Task ListOfBooleans_MatchesTheFlag()
    {
        var on = new[] { true };
        var off = new[] { false };
        var either = new[] { true, false };

        await AssertBothAsync([_a], x => on.Contains(x.CreditOnHold!.Value));
        await AssertBothAsync([_b], x => off.Contains(x.CreditOnHold!.Value));
        await AssertBothAsync([_a, _b], x => either.Contains(x.CreditOnHold!.Value));
    }

    [Fact]
    public async Task ListOfDateOnly_OnADateOnlyColumn()
    {
        var tag = _tag;
        var days = new[] { new DateOnly(1990, 5, 17), new DateOnly(2001, 1, 1) };
        var others = new[] { new DateOnly(1990, 5, 18) };

        var odata = await _fixture.Client.Query<ValueContact>().Where(c => c.LastName == tag && days.Contains(c.BirthDate!.Value)).GetListAsync(Ct);
        var fetch = await _fixture.Client.FetchBuilder<ValueContact>("contact").AddAttribute(c => c.ContactId)
            .AddFilter(c => c.LastName == tag && days.Contains(c.BirthDate!.Value)).ExecuteAsync(Ct);
        var none = await _fixture.Client.Query<ValueContact>().Where(c => c.LastName == tag && others.Contains(c.BirthDate!.Value)).GetListAsync(Ct);

        Assert.Equal(_contact, Assert.Single(odata).ContactId);
        Assert.Equal(_contact, Assert.Single(fetch).ContactId);
        Assert.Empty(none);
    }

    // ───────── Lookups ─────────

    [Fact]
    public async Task Lookup_EqAndIn()
    {
        // ids.Contains(x.Lookup!.Value) was rejected by the OData visitor until 1.0.2.
        var contact = _contact;
        var ids = new List<Guid> { Guid.NewGuid(), _contact };

        await AssertBothAsync([_a], x => x.PrimaryContactId == contact);
        await AssertBothAsync([_a], x => ids.Contains(x.PrimaryContactId!.Value));
        await AssertBothAsync([_b], x => x.PrimaryContactId == null);
    }

    // ───────── Options and raw FetchXML ─────────

    [Fact]
    public async Task NoLock_ReturnsTheSameRows()
    {
        var tag = _tag;

        var built = await _fixture.Client.FetchBuilder<FetchAccount>("account")
            .AddAttribute(x => x.AccountId).AddFilter(x => x.Name.StartsWith(tag)).NoLock().ExecuteAsync(Ct);
        var raw = await _fixture.Client.Fetch<FetchAccount>(
            $"<fetch><entity name='account'><attribute name='accountid'/><filter><condition attribute='name' operator='like' value='{tag}%'/></filter></entity></fetch>",
            new FetchXmlOptions { NoLock = true }).ExecuteAsync(Ct);

        Assert.Equal([_a, _b], Order(built.Select(r => r.AccountId)));
        Assert.Equal([_a, _b], Order(raw.Select(r => r.AccountId)));
    }

    [Fact]
    public async Task RawAggregate_DeserializesIntoAPoco()
    {
        var rows = await _fixture.Client.Fetch<AccountTotals>($"""
            <fetch aggregate='true'>
              <entity name='account'>
                <attribute name='accountid' alias='count' aggregate='count' />
                <attribute name='revenue' alias='total' aggregate='sum' />
                <attribute name='numberofemployees' alias='most' aggregate='max' />
                <attribute name='creditonhold' alias='onhold' groupby='true' />
                <filter><condition attribute='name' operator='like' value='{_tag}%' /></filter>
                <order alias='onhold' />
              </entity>
            </fetch>
            """).ExecuteAsync(Ct);

        Assert.Equal(2, rows.Count);
        var off = rows.Single(r => r.OnHold == false);
        var on = rows.Single(r => r.OnHold == true);
        Assert.Equal(1, on.Count);
        Assert.Equal(123456789012.35m, on.Total);
        Assert.Equal(42, on.Most);
        Assert.Equal(1, off.Count);
        Assert.Equal(0.01m, off.Total);
        Assert.Equal(0, off.Most);
    }

    // ───────── Models ─────────

    [EntitySet("accounts")]
    public class FetchAccount
    {
        [JsonPropertyName("accountid")] public Guid AccountId { get; set; }
        [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
        [JsonPropertyName("revenue")] public decimal? Revenue { get; set; }
        [JsonPropertyName("creditlimit")] public decimal? CreditLimit { get; set; }
        [JsonPropertyName("telephone1")] public string? Phone { get; set; }
        [JsonPropertyName("address1_latitude")] public double? Latitude { get; set; }
        [JsonPropertyName("numberofemployees")] public int? Employees { get; set; }
        [JsonPropertyName("creditonhold")] public bool? CreditOnHold { get; set; }
        [JsonPropertyName("industrycode")] public Industry? Industry { get; set; }
        [JsonPropertyName("versionnumber")] public long VersionNumber { get; set; }
        [JsonPropertyName("createdon")] public DateTime CreatedOn { get; set; }
        [JsonPropertyName("_primarycontactid_value")] public Guid? PrimaryContactId { get; set; }
    }

    // A raw FetchXML query is sent to the entity set's URL, so the POCO needs [EntitySet] even for an aggregate.
    [EntitySet("accounts")]
    public class AccountTotals
    {
        [JsonPropertyName("count")] public int Count { get; set; }
        [JsonPropertyName("total")] public decimal? Total { get; set; }
        [JsonPropertyName("most")] public int? Most { get; set; }
        [JsonPropertyName("onhold")] public bool? OnHold { get; set; }
    }
}
