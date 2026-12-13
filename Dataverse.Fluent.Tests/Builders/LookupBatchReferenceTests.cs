using System.Net;
using System.Text;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests a lookup bound to the record an earlier operation of the changeset creates, from its
/// <see cref="DataverseLookupAttribute"/> property (#369).
/// </summary>
public class LookupBatchReferenceTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private readonly TestHttpMessageHandler _handler = new();
    private readonly DataverseClient _client;

    public LookupBatchReferenceTests()
    {
        _client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(_handler));
        _handler.AddResponse(
            _ => true,
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed") });
    }

    // A batch whose first operation creates an account, and the reference to it.
    private (BatchBuilder Batch, BatchReference Reference) BatchWithCreate()
    {
        var batch = _client.Batch().Add(_client.Entity<TestAccount>().Set(a => a.Name, "Contoso").ToCreateRequest(), out var reference);
        return (batch, reference);
    }

    // ────────── Requests ──────────

    [Fact]
    public void SetLookup_WithAReference_BindsTheAttributesNavigationPropertyToTheReference()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>()
            .Set(c => c.LastName, "Rivera")
            .SetLookup(c => c.Employer, account)
            .ToCreateRequest();

        Assert.Equal("{\"lastname\":\"Rivera\",\"new_EmployerId@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_WithAReference_IsOnTheEntityBuilder_AndForAnUpdateAndAnUpsert()
    {
        var (_, account) = BatchWithCreate();
        var id = Guid.NewGuid();

        var update = _client.Entity<LookupContact>(id).SetLookup(c => c.Employer, account).ToUpdateRequest();
        var upsert = _client.Entity<LookupContact>(id).SetLookup(c => c.Employer, account).ToUpsertRequest();

        Assert.Equal("{\"new_EmployerId@odata.bind\":\"$1\"}", update.Payload!.ToJsonString());
        Assert.Equal("{\"new_EmployerId@odata.bind\":\"$1\"}", upsert.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_WithAReference_ReplacesAnEarlierValueOfTheLookup()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>()
            .Set(c => c.Employer, Guid.NewGuid())
            .SetLookup(c => c.Employer, account)
            .ToCreateRequest();

        Assert.Equal("{\"new_EmployerId@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfAPolymorphicLookup_BindsTheTargetOfTheEntitySet()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>()
            .Set(c => c.Customer, new DataverseReference("contact", Guid.NewGuid()))
            .SetLookup(c => c.Customer, "accounts", account)
            .ToCreateRequest();

        // The contact target set before is dropped: both write the same column.
        Assert.Equal("{\"parentcustomerid_account@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfAPolymorphicLookup_WithoutAnEntitySet_Throws()
    {
        var (_, account) = BatchWithCreate();

        var ex = Assert.Throws<ArgumentException>(() => _client.Entity<LookupContact>().SetLookup(c => c.Customer, account));

        Assert.Equal("lookup", ex.ParamName);
        Assert.Contains("accounts, contacts", ex.Message);
        Assert.Contains("SetLookup(lookup, relatedEntitySet, reference)", ex.Message);
    }

    [Fact]
    public void SetLookup_OfAPolymorphicLookup_WithAnEntitySetThatIsNotATarget_Throws()
    {
        var (_, account) = BatchWithCreate();

        var ex = Assert.Throws<ArgumentException>(() => _client.Entity<LookupContact>().SetLookup(c => c.Customer, "leads", account));

        Assert.Equal("relatedEntitySet", ex.ParamName);
    }

    [Fact]
    public void SetLookup_OfASingleTargetLookup_WithAnEntitySet_UsesTheAttributesNavigationProperty()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>().SetLookup(c => c.Employer, "accounts", account).ToCreateRequest();

        Assert.Equal("{\"new_EmployerId@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfAPropertyThatIsNotALookup_Throws()
    {
        var (_, account) = BatchWithCreate();

        var ex = Assert.Throws<ArgumentException>(() => _client.Entity<LookupContact>().SetLookup(c => c.LastName, account));

        Assert.Equal("lookup", ex.ParamName);
        Assert.Contains("is not a lookup", ex.Message);
    }

    [Fact]
    public void SetLookup_WithAReferenceNoBatchReturned_Throws()
    {
        Assert.Equal("reference", Assert.Throws<ArgumentException>(
            () => _client.Entity<LookupContact>().SetLookup(c => c.Employer, default(BatchReference))).ParamName);
        Assert.Equal("reference", Assert.Throws<ArgumentException>(
            () => _client.Entity<LookupContact>().SetLookup(c => c.Customer, "accounts", default(BatchReference))).ParamName);
    }

    // ────────── Sent on its own ──────────

    [Fact]
    public async Task ARequestWithALookupBoundToAReference_ThrowsWhenSentDirectly_AndStaysUsable()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, account) = BatchWithCreate();
        var id = Guid.NewGuid();

        var create = _client.Entity<LookupContact>().SetLookup(c => c.Employer, account);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => create.CreateAsync(ct));
        Assert.Contains("'new_EmployerId'", ex.Message);
        Assert.Contains("$1", ex.Message);
        Assert.Contains("ToCreateRequest()", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<LookupContact>(id).SetLookup(c => c.Employer, account).UpdateAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<LookupContact>(id).SetLookup(c => c.Employer, account).UpsertAsync(ct: ct));

        // A bind written by name is the same request.
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _client.Entity<LookupContact>().Set("new_EmployerId@odata.bind", account.Token).CreateAsync(ct));

        Assert.Empty(_handler.Requests);
        Assert.NotNull(create.ToCreateRequest());
    }

    // ────────── In a batch ──────────

    [Fact]
    public async Task ACreateWithALookupBoundToAReference_IsWrittenInTheCreatesChangeset()
    {
        var (batch, account) = BatchWithCreate();
        batch.Add(_client.Entity<LookupContact>().Set(c => c.LastName, "Rivera").SetLookup(c => c.Employer, account).ToCreateRequest());

        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(_handler.Requests).Body!;
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "Content-Type: multipart/mixed; boundary=\"?changeset_"));
        var contact = body.IndexOf($"POST {BaseUrl}/contacts HTTP/1.1\r\n", StringComparison.Ordinal);
        Assert.True(contact > body.IndexOf($"POST {BaseUrl}/testaccounts HTTP/1.1\r\n", StringComparison.Ordinal), body);
        Assert.Contains("{\"lastname\":\"Rivera\",\"new_EmployerId@odata.bind\":\"$1\"}", body[contact..]);
    }

    [Fact]
    public void Add_OfALookupBoundToAReferenceOutsideTheCurrentChangeset_Throws()
    {
        DataverseRequest Contact(BatchReference reference)
            => _client.Entity<LookupContact>().SetLookup(c => c.Employer, reference).ToCreateRequest();

        // A new changeset between the two.
        var (afterNewChangeset, first) = BatchWithCreate();
        afterNewChangeset.NewChangeset();
        var ex = Assert.Throws<ArgumentException>(() => afterNewChangeset.Add(Contact(first)));
        Assert.Equal("request", ex.ParamName);
        Assert.Contains("$1", ex.Message);
        Assert.Contains("'new_EmployerId'", ex.Message);
        Assert.Contains("current changeset", ex.Message);

        // A GET between the two closes the changeset.
        var (afterGet, second) = BatchWithCreate();
        afterGet.AddGet("WhoAmI");
        Assert.Throws<ArgumentException>(() => afterGet.Add(Contact(second)));

        // No operation with that Content-ID, and a bind written by name.
        Assert.Throws<ArgumentException>(() => _client.Batch().Add(Contact(first)));
        Assert.Throws<ArgumentException>(() => _client.Batch().Add(
            _client.Entity<LookupContact>().Set("new_EmployerId@odata.bind", first.Token).ToCreateRequest()));
    }

    [Fact]
    public void Add_OfABindThatIsNotAReference_IsNotChecked()
    {
        var id = Guid.NewGuid();

        _client.Batch()
            .Add(_client.Entity<LookupContact>().Set(c => c.Employer, id).ToCreateRequest())
            .Add(_client.Entity<LookupContact>().Set("new_EmployerId@odata.bind", "$filter").Set("lastname", "$1").ToCreateRequest());
    }

    // ────────── A lookup named at run time (#375) ──────────

    [Fact]
    public void SetLookup_OfANamedLookup_WithAReference_WritesTheBindWithTheToken()
    {
        var (_, account) = BatchWithCreate();
        var id = Guid.NewGuid();

        var create = _client.Entity<LookupContact>().SetLookup("new_EmployeeId", account).ToCreateRequest();
        var update = _client.Entity<LookupContact>(id).SetLookup("new_EmployeeId", account).ToUpdateRequest();
        var upsert = _client.Entity<LookupContact>(id).SetLookup("new_EmployeeId", account).ToUpsertRequest();

        Assert.Equal("{\"new_EmployeeId@odata.bind\":\"$1\"}", create.Payload!.ToJsonString());
        Assert.Equal("{\"new_EmployeeId@odata.bind\":\"$1\"}", update.Payload!.ToJsonString());
        Assert.Equal("{\"new_EmployeeId@odata.bind\":\"$1\"}", upsert.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfANamedLookup_IsOnTheWriteBuilderToo()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>().Set(c => c.LastName, "Rivera").SetLookup("new_EmployeeId", account).ToCreateRequest();

        Assert.Equal("{\"lastname\":\"Rivera\",\"new_EmployeeId@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfANamedLookup_WithABlankName_Throws()
    {
        var (_, account) = BatchWithCreate();
        var entity = _client.Entity<LookupContact>();

        Assert.Throws<ArgumentNullException>(() => entity.SetLookup(null!, account));
        Assert.Equal("lookupField", Assert.Throws<ArgumentException>(() => entity.SetLookup("", account)).ParamName);
        Assert.Equal("lookupField", Assert.Throws<ArgumentException>(() => entity.SetLookup("  ", account)).ParamName);
    }

    [Fact]
    public void SetLookup_OfANamedLookup_WithTheBindSuffix_Throws()
    {
        var (_, account) = BatchWithCreate();

        var ex = Assert.Throws<ArgumentException>(() => _client.Entity<LookupContact>().SetLookup("new_EmployeeId@odata.bind", account));

        Assert.Equal("lookupField", ex.ParamName);
        Assert.Equal(
            "'new_EmployeeId@odata.bind' is not a navigation property name: pass it without '@odata.bind' (the suffix is added). (Parameter 'lookupField')",
            ex.Message);
    }

    [Fact]
    public void SetLookup_OfANamedLookup_WithAReferenceNoBatchReturned_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => _client.Entity<LookupContact>().SetLookup("new_EmployeeId", default(BatchReference)));

        Assert.Equal("reference", ex.ParamName);
        Assert.Equal(
            "The reference is not one a batch returned. Use the reference from BatchBuilder.Add(request, out reference) or AddCreate(entity, out reference). (Parameter 'reference')",
            ex.Message);
    }

    [Fact]
    public async Task ARequestWithANamedLookupBoundToAReference_ThrowsWhenSentDirectly_AndStaysUsable()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, account) = BatchWithCreate();
        var id = Guid.NewGuid();

        var create = _client.Entity<LookupContact>().SetLookup("new_EmployeeId", account);
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => create.CreateAsync(ct));
        Assert.Contains("'new_EmployeeId'", ex.Message);
        Assert.Contains("$1", ex.Message);
        Assert.Contains("ToCreateRequest()", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<LookupContact>(id).SetLookup("new_EmployeeId", account).UpdateAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<LookupContact>(id).SetLookup("new_EmployeeId", account).UpsertAsync(ct: ct));

        Assert.Empty(_handler.Requests);
        Assert.NotNull(create.ToCreateRequest());
    }

    [Fact]
    public async Task ACreateWithANamedLookupBoundToAReference_IsWrittenInTheCreatesChangeset()
    {
        var (batch, account) = BatchWithCreate();
        batch.Add(_client.Entity<LookupContact>().Set(c => c.LastName, "Rivera").SetLookup("new_EmployeeId", account).ToCreateRequest());

        await batch.ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(_handler.Requests).Body!;
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "Content-Type: multipart/mixed; boundary=\"?changeset_"));
        var contact = body.IndexOf($"POST {BaseUrl}/contacts HTTP/1.1\r\n", StringComparison.Ordinal);
        Assert.True(contact > body.IndexOf($"POST {BaseUrl}/testaccounts HTTP/1.1\r\n", StringComparison.Ordinal), body);
        Assert.Contains("{\"lastname\":\"Rivera\",\"new_EmployeeId@odata.bind\":\"$1\"}", body[contact..]);
    }

    [Fact]
    public void Add_OfANamedLookupBoundToAReferenceOutsideTheCurrentChangeset_Throws()
    {
        DataverseRequest Contact(BatchReference reference)
            => _client.Entity<LookupContact>().SetLookup("new_EmployeeId", reference).ToCreateRequest();

        var (afterNewChangeset, first) = BatchWithCreate();
        afterNewChangeset.NewChangeset();
        var ex = Assert.Throws<ArgumentException>(() => afterNewChangeset.Add(Contact(first)));
        Assert.Equal("request", ex.ParamName);
        Assert.Contains("'new_EmployeeId'", ex.Message);
        Assert.Contains("current changeset", ex.Message);

        var (afterGet, second) = BatchWithCreate();
        afterGet.AddGet("WhoAmI");
        Assert.Throws<ArgumentException>(() => afterGet.Add(Contact(second)));

        var ex2 = Assert.Throws<ArgumentException>(() => _client.Batch().Add(Contact(first)));
        Assert.Contains("'new_EmployeeId'", ex2.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SetLookup_OfAMappedLookupByName_ReplacesTheMappedValue_AndWinsOverSetFrom(bool setFromFirst)
    {
        var (_, account) = BatchWithCreate();
        var copied = new LookupContact { LastName = "Smith", Employer = Guid.NewGuid() };
        var builder = _client.Entity<LookupContact>();

        var write = setFromFirst
            ? builder.SetFrom(copied).SetLookup("new_EmployerId", account)
            : builder.SetLookup("new_EmployerId", account).SetFrom(copied);

        Assert.Equal("$1", (string?)write.ToCreateRequest().Payload!["new_EmployerId@odata.bind"]);
    }

    [Fact]
    public void SetLookup_OfAMappedLookupByName_ReplacesAnEarlierSet()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>().Set(c => c.Employer, Guid.NewGuid()).SetLookup("new_EmployerId", account).ToCreateRequest();

        Assert.Equal("{\"new_EmployerId@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfAPolymorphicLookupsBindName_ReplacesTheOtherBind()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>()
            .SetFrom(new LookupContact { Customer = new DataverseReference("contact", Guid.NewGuid()) })
            .SetLookup("parentcustomerid_account", account)
            .ToCreateRequest();

        Assert.Equal("{\"parentcustomerid_account@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void SetLookup_OfAPolymorphicLookupsBindName_ReplacesTheOtherBindOfAnExplicitSet()
    {
        var (_, account) = BatchWithCreate();

        var request = _client.Entity<LookupContact>()
            .Set(c => c.Customer, new DataverseReference("contact", Guid.NewGuid()))
            .SetLookup("parentcustomerid_account", account)
            .ToCreateRequest();

        Assert.Equal("{\"parentcustomerid_account@odata.bind\":\"$1\"}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void Add_OfSeveralReferenceBinds_ChecksEveryOne()
    {
        // The first reference is in the current changeset, the second in a closed one: in either order of the binds.
        var batch = _client.Batch().Add(_client.Entity<TestAccount>().Set(a => a.Name, "A").ToCreateRequest(), out var outside);
        batch.NewChangeset();
        batch.Add(_client.Entity<TestAccount>().Set(a => a.Name, "B").ToCreateRequest(), out var inside);

        DataverseRequest Contact(string first, BatchReference firstRef, string second, BatchReference secondRef)
            => _client.Entity<LookupContact>().SetLookup(first, firstRef).SetLookup(second, secondRef).ToCreateRequest();

        var ex = Assert.Throws<ArgumentException>(() => batch.Add(Contact("new_InsideId", inside, "new_OutsideId", outside)));
        Assert.Equal("request", ex.ParamName);
        Assert.Contains("'new_OutsideId'", ex.Message);
        Assert.Contains("$1", ex.Message);

        var ex2 = Assert.Throws<ArgumentException>(() => batch.Add(Contact("new_OutsideId", outside, "new_InsideId", inside)));
        Assert.Contains("'new_OutsideId'", ex2.Message);

        // Both inside the current changeset: accepted.
        batch.Add(Contact("new_InsideId", inside, "new_AlsoInsideId", inside));
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class LookupContact
    {
        [JsonPropertyName("lastname")]
        public string? LastName { get; set; }

        [DataverseLookup("new_employerid", "accounts", NavigationProperty = "new_EmployerId")]
        public Guid? Employer { get; set; }

        [DataverseLookup("parentcustomerid")]
        [DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
        [DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
        public DataverseReference? Customer { get; set; }
    }
}
