using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A polymorphic lookup in a type created through its constructor, such as a positional record (issue #26). The
/// constructor still binds the property, and the lookup's ID and table fill it after construction.
/// </summary>
public class PolymorphicRecordTests
{
    private const string LookupAnnotation = "Microsoft.Dynamics.CRM.lookuplogicalname";
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [DataverseEntity("opportunity", "opportunities")]
    public record Opportunity(
        string? Name,
        [property: DataverseLookup("customerid")]
        [property: DataverseLookupTarget("account", "accounts", "customerid_account")]
        [property: DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        DataverseReference? CustomerId);

    // Set only by the constructor: a response cannot fill it.
    [DataverseEntity("opportunity", "opportunities")]
    public class ConstructorOnly
    {
        public ConstructorOnly(DataverseReference? customerId)
        {
            CustomerId = customerId;
        }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public DataverseReference? CustomerId { get; }
    }

    // A private setter is not used without [JsonInclude], as for every other property: the lookup is not read.
    [DataverseEntity("opportunity", "opportunities")]
    public class PrivateSetter
    {
        public string? Name { get; private set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public DataverseReference? CustomerId { get; private set; }
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonDefaults.CaseInsensitive)!;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APositionalRecord_IsRead_WhicheverPartComesFirst(bool annotationFirst)
    {
        var id = $"\"_customerid_value\": \"{AccountId}\"";
        var table = $"\"_customerid_value@{LookupAnnotation}\": \"account\"";

        var opportunity = Read<Opportunity>($"{{ \"name\": \"Big deal\", {(annotationFirst ? $"{table}, {id}" : $"{id}, {table}")} }}");

        Assert.Equal(new Opportunity("Big deal", new DataverseReference("account", AccountId)), opportunity);
    }

    [Fact]
    public void APositionalRecord_WithAnEmptyOrMissingLookup_ReadsNull()
    {
        Assert.Null(Read<Opportunity>("""{ "name": "n", "_customerid_value": null }""").CustomerId);
        Assert.Null(Read<Opportunity>("""{ "name": "n" }""").CustomerId);
    }

    [Fact]
    public async Task APositionalRecord_IsReadByAQuery_AndWrittenAsABind()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new FakeTransport($$"""
            { "value": [ { "name": "Big deal", "_customerid_value": "{{AccountId}}", "_customerid_value@{{LookupAnnotation}}": "account" } ] }
            """);
        var client = new DataverseClient(transport);

        var opportunity = Assert.Single(await client.Query<Opportunity>().GetListAsync(ct));
        await client.Entity<Opportunity>(Guid.NewGuid()).SetFrom(opportunity).UpdateAsync(ct);

        Assert.Equal(new DataverseReference("account", AccountId), opportunity.CustomerId);
        var payload = transport.Requests[1].Payload!;
        Assert.Equal($"{{\"name\":\"Big deal\",\"customerid_account@odata.bind\":\"/accounts({AccountId})\"}}", payload.ToJsonString());
    }

    [Fact]
    public void APositionalRecord_RoundTripsThroughTheResponseWriter()
    {
        var opportunity = new Opportunity("Big deal", new DataverseReference("contact", AccountId));

        var written = JsonSerializer.Serialize(opportunity, JsonDefaults.Response);

        Assert.DoesNotContain("\u0001", written, StringComparison.Ordinal);
        Assert.Equal(opportunity, Read<Opportunity>(written));
    }

    [Fact]
    public void ALookupSetOnlyByTheConstructor_IsRejected_NamingTheProperty()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => Read<ConstructorOnly>("""{ "_customerid_value": null }"""));

        Assert.StartsWith("ConstructorOnly.CustomerId is a polymorphic lookup set only by the constructor", ex.Message);
        Assert.Contains("Give the property an init accessor.", ex.Message);
    }

    [Fact]
    public void ALookupWithAPrivateSetter_IsNotRead_LikeAnyOtherPropertyWithOne()
    {
        var read = Read<PrivateSetter>($$"""
            { "name": "n", "_customerid_value": "{{AccountId}}", "_customerid_value@{{LookupAnnotation}}": "account" }
            """);

        Assert.Null(read.Name);
        Assert.Null(read.CustomerId);
    }

    private sealed class FakeTransport(string response) : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(request.Method == HttpMethod.Get
                ? DataverseResponse.FromJson(JsonNode.Parse(response))
                : DataverseResponse.Empty());
        }
    }
}
