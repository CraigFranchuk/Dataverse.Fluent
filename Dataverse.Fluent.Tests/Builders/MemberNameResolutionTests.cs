using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// An expression names the member the compiler bound to: an interface member in a method generic over an interface,
/// the base declaration of an overridden property, or the base property hidden by a <c>new</c> one. URLs and FetchXML
/// must still use the record type's own property, the one payloads are written with (issue #19).
/// </summary>
public class MemberNameResolutionTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public interface INamed
    {
        string? Name { get; set; }
        Guid? ParentId { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class NamedAccount : INamed
    {
        [DataverseColumn("fullname")]
        public string? Name { get; set; }

        [DataverseLookup("parentaccountid", "accounts")]
        public Guid? ParentId { get; set; }

        [JsonPropertyName("primarycontactid")]
        public OverridingContact? Contact { get; set; }
    }

    public abstract class Record
    {
        public abstract Guid Id { get; set; }

        public virtual string? Label { get; set; }

        // Inherited without an override: the base declaration is the record's property.
        [DataverseColumn("description")]
        public string? Notes { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    public class OverridingContact : Record
    {
        [DataverseColumn("contactid")]
        public override Guid Id { get; set; }

        [DataverseColumn("lastname")]
        public override string? Label { get; set; }
    }

    public class CodedBase
    {
        [DataverseColumn("basecode")]
        public int Code { get; set; }
    }

    [EntitySet("things")]
    public class CodedThing : CodedBase
    {
        [DataverseColumn("derivedcode")]
        public new int Code { get; set; }
    }

    private sealed class FakeTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(JsonNode.Parse("{\"value\":[]}")));
        }
    }

    private readonly FakeTransport _transport = new();
    private readonly DataverseClient _client;

    public MemberNameResolutionTests()
    {
        _client = new DataverseClient(_transport);
    }

    private string LastUrl => Uri.UnescapeDataString(_transport.Requests[^1].Url);

    private static string Payload<T>(EntityWriteBuilder<T> builder) => builder.ToCreateRequest().Payload!.ToJsonString();

    // ────────── A method generic over an interface ──────────

    private static Task QueryByName<T>(DataverseClient client) where T : class, INamed
        => client.Query<T>().Where(x => x.Name == "a").Select(x => x.Name).OrderBy(x => x.Name).GetListAsync();

    // Without the class constraint the compiler reads the member through a conversion to the interface.
    private static Task QueryByNameUnconstrained<T>(DataverseClient client) where T : INamed
        => client.Query<T>().Where(x => x.Name == "a").Select(x => x.Name).OrderBy(x => x.Name).GetListAsync();

    [Fact]
    public async Task GenericOverAnInterface_SelectFilterAndOrderBy_UseTheMappedColumn()
    {
        await QueryByName<NamedAccount>(_client);
        Assert.EndsWith("accounts?$select=fullname&$filter=fullname eq 'a'&$orderby=fullname asc", LastUrl);

        await QueryByNameUnconstrained<NamedAccount>(_client);
        Assert.EndsWith("accounts?$select=fullname&$filter=fullname eq 'a'&$orderby=fullname asc", LastUrl);
    }

    private static string SetName<T>(DataverseClient client) where T : INamed
        => Payload(client.Entity<T>().Set(x => x.Name, "v"));

    [Fact]
    public void GenericOverAnInterface_Set_WritesWhatSetFromWrites()
    {
        Assert.Equal("{\"fullname\":\"v\"}", SetName<NamedAccount>(_client));
        Assert.Equal("{\"fullname\":\"v\"}", Payload(_client.Entity<NamedAccount>().SetFrom(new NamedAccount { Name = "v" })));
    }

    private static Task QueryByParent<T>(DataverseClient client, Guid[] ids) where T : INamed
        => client.Query<T>()
            .Where(x => x.ParentId == Id || ids.Contains(x.ParentId!.Value) || DataverseFunctions.Under(x.ParentId, Id))
            .GetListAsync();

    [Fact]
    public async Task GenericOverAnInterface_ALookup_FiltersByItsValueAndLogicalName()
    {
        await QueryByParent<NamedAccount>(_client, [Id]);

        Assert.Contains($"_parentaccountid_value eq '{Id}'", LastUrl);
        Assert.Contains($"Microsoft.Dynamics.CRM.In(PropertyName='parentaccountid',PropertyValues=[\"{Id}\"])", LastUrl);
        Assert.Contains($"Microsoft.Dynamics.CRM.Under(PropertyName='parentaccountid',PropertyValue='{Id}')", LastUrl);
    }

    private static Task RetrieveByName<T>(DataverseClient client) where T : INamed
        => client.Entity<T>().UsingAlternateKey(x => x.Name, "a").RetrieveAsync();

    [Fact]
    public async Task GenericOverAnInterface_AlternateKey_UsesTheMappedColumn()
    {
        await RetrieveByName<NamedAccount>(_client);

        Assert.Contains("accounts(fullname='a')", LastUrl);
    }

    private static string FetchByName<T>(DataverseClient client) where T : INamed
        => client.FetchBuilder<T>().AddAttribute(x => x.Name).AddFilter(x => x.Name == "a").AddOrder(x => x.Name).BuildFetchXml();

    [Fact]
    public void GenericOverAnInterface_FetchXml_UsesTheMappedAttribute()
    {
        var fetchXml = FetchByName<NamedAccount>(_client);

        Assert.Contains("<attribute name=\"fullname\" />", fetchXml);
        Assert.Contains("<condition attribute=\"fullname\" operator=\"eq\" value=\"a\" />", fetchXml);
        Assert.Contains("<order attribute=\"fullname\"", fetchXml);
        Assert.DoesNotContain("\"name\"", fetchXml);
    }

    // ────────── An overridden property ──────────

    [Fact]
    public async Task Override_SelectFilterAndOrderBy_UseTheOverridesColumn()
    {
        await _client.Query<OverridingContact>()
            .Where(x => x.Id == Id && x.Label == "a")
            .Select(x => new { x.Id, x.Label })
            .OrderBy(x => x.Label)
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith($"contacts?$select=contactid,lastname&$filter=contactid eq '{Id}' and lastname eq 'a'&$orderby=lastname asc", LastUrl);
    }

    [Fact]
    public void Override_Set_AndSetFromExcept_UseTheOverridesColumn()
    {
        Assert.Equal($"{{\"contactid\":\"{Id}\",\"lastname\":\"b\"}}",
            Payload(_client.Entity<OverridingContact>().Set(x => x.Id, Id).Set(x => x.Label, "b")));

        var except = Payload(_client.Entity<OverridingContact>().SetFromExcept(new OverridingContact { Label = "b", Notes = "n" }, x => x.Label!));
        Assert.DoesNotContain("lastname", except);
        Assert.Contains("\"description\":\"n\"", except);
    }

    [Fact]
    public void Override_FetchXml_UsesTheOverridesAttribute()
    {
        var fetchXml = _client.FetchBuilder<OverridingContact>()
            .AddAttributes(x => new { x.Id, x.Label })
            .AddFilter(x => x.Label == "a")
            .BuildFetchXml();

        Assert.Contains("<attribute name=\"contactid\" />", fetchXml);
        Assert.Contains("<attribute name=\"lastname\" />", fetchXml);
        Assert.Contains("<condition attribute=\"lastname\" operator=\"eq\" value=\"a\" />", fetchXml);
    }

    [Fact]
    public async Task InheritedProperty_KeepsTheBaseColumn()
    {
        await _client.Query<OverridingContact>().Where(x => x.Notes == "n").Select(x => x.Notes).GetListAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith("contacts?$select=description&$filter=description eq 'n'", LastUrl);
    }

    [Fact]
    public async Task NavigationPath_ResolvesEachSegmentAgainstTheTypeItIsReadFrom()
    {
        await _client.Query<NamedAccount>().Where(x => x.Contact!.Label == "a").GetListAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith("accounts?$filter=primarycontactid/lastname eq 'a'", LastUrl);
    }

    // ────────── A property hidden with 'new' ──────────

    private static Task FilterByCode<T>(DataverseClient client) where T : CodedBase
        => client.Query<T>().Where(x => x.Code == 1).Select(x => x.Code).GetListAsync();

    [Fact]
    public async Task HiddenProperty_ThroughTheBaseType_UsesTheColumnThePayloadWrites()
    {
        await FilterByCode<CodedThing>(_client);

        Assert.EndsWith("things?$select=derivedcode&$filter=derivedcode eq 1", LastUrl);
        Assert.Equal("{\"derivedcode\":3}", Payload(_client.Entity<CodedThing>().SetFrom(new CodedThing { Code = 3 })));
    }
}
