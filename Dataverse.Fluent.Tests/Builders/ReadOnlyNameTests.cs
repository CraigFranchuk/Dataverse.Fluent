using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A property read by a name a write cannot set is read and never written (issue #25): a lookup's <c>_x_value</c>
/// mapped without <c>[DataverseLookup]</c>, which Dataverse rejects in a write, and an annotation such as a formatted
/// value or <c>@odata.etag</c>. A write-only <c>{navigation}@odata.bind</c> property is still written.
/// </summary>
public class ReadOnlyNameTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ParentId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        public Guid? AccountId { get; set; }

        public string? Name { get; set; }

        [JsonPropertyName("_parentaccountid_value")]
        public Guid? ParentAccountId { get; set; }

        [JsonPropertyName("statecode@OData.Community.Display.V1.FormattedValue")]
        public string? StateText { get; set; }

        [JsonPropertyName("@odata.etag")]
        public string? ETag { get; set; }

        [JsonPropertyName("parentcustomerid_account@odata.bind")]
        public string? CustomerBind { get; set; }
    }

    private const string Response = """
        {"@odata.etag":"W/\"7\"","accountid":"11111111-1111-1111-1111-111111111111","name":"Contoso",
         "_parentaccountid_value":"22222222-2222-2222-2222-222222222222",
         "statecode@OData.Community.Display.V1.FormattedValue":"Active"}
        """;

    private static Account Read()
    {
        var account = JsonSerializer.Deserialize<Account>(Response, JsonDefaults.CaseInsensitive)!;
        account.CustomerBind = $"/accounts({ParentId})";
        return account;
    }

    private static DataverseMemberMapping Member(string property)
        => DataverseTypeMapping.Mappings.For<Account>().Members.Single(m => m.Property.Name == property);

    [Fact]
    public void TheyAreRead()
    {
        var account = Read();

        Assert.Equal(ParentId, account.ParentAccountId);
        Assert.Equal("Active", account.StateText);
        Assert.Equal("W/\"7\"", account.ETag);
    }

    [Theory]
    [InlineData(nameof(Account.ParentAccountId), false)]
    [InlineData(nameof(Account.StateText), false)]
    [InlineData(nameof(Account.ETag), false)]
    [InlineData(nameof(Account.CustomerBind), true)]
    [InlineData(nameof(Account.Name), true)]
    public void TheMapping_SaysWhichAreWritten(string property, bool written)
    {
        var member = Member(property);

        Assert.Equal(DataverseMemberKind.Column, member.Kind);
        Assert.Equal(written, member.IsWrittenOnCreate);
        Assert.Equal(written, member.IsWrittenOnUpdate);
    }

    [Fact]
    public void SetFrom_DoesNotWriteThem_EvenWithoutReadOnlyFiltering()
    {
        var client = new DataverseClient(new RecordingTransport());
        var expected = $"{{\"name\":\"Contoso\",\"parentcustomerid_account@odata.bind\":\"/accounts({ParentId})\"}}";

        var update = client.Entity<Account>(Id).SetFrom(Read(), "accountid").ToUpdateRequest().Payload!;
        var unfiltered = client.Entity<Account>(Id).SetFrom(Read(), excludeReadOnly: false).ToUpdateRequest().Payload!;

        Assert.Equal(expected, update.ToJsonString());
        Assert.Equal($"{{\"accountid\":\"{Id}\",{expected[1..]}", unfiltered.ToJsonString());
    }

    [Fact]
    public async Task Batch_AndBulk_DoNotWriteThem()
    {
        var transport = new RecordingTransport();
        var account = Read();

        // The payload a batch AddCreate sends.
        var batch = EntityPayload.Serialize(account, DataverseOperation.Create).AsObject();
        await new DataverseClient(transport).Bulk<Account>().CreateAsync([account], TestContext.Current.CancellationToken);
        var bulk = transport.Requests.Single().Payload!["Targets"]![0]!.AsObject();

        Assert.Equal(["accountid", "name", "parentcustomerid_account@odata.bind"], batch.Select(p => p.Key));
        Assert.Equal(["@odata.type", "accountid", "name", "parentcustomerid_account@odata.bind"], bulk.Select(p => p.Key));
    }

    [Fact]
    public async Task TheLookupValue_IsStillSelectedAndFiltered()
    {
        var transport = new RecordingTransport();

        await new DataverseClient(transport).Query<Account>()
            .Where(a => a.ParentAccountId == ParentId)
            .Select(a => new { a.Name, a.ParentAccountId })
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith($"accounts?$select=name,_parentaccountid_value&$filter=_parentaccountid_value eq '{ParentId}'",
            Uri.UnescapeDataString(transport.Requests[0].Url));
    }

    [Fact]
    public void TheResponseWriter_StillWritesThem()
    {
        var written = JsonSerializer.SerializeToNode(Read(), JsonDefaults.Response)!.AsObject();

        Assert.Equal(ParentId.ToString(), (string?)written["_parentaccountid_value"]);
        Assert.Equal("Active", (string?)written["statecode@OData.Community.Display.V1.FormattedValue"]);
    }

    private sealed class RecordingTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(request.Url.EndsWith("CreateMultiple", StringComparison.Ordinal)
                ? new JsonObject { ["Ids"] = new JsonArray(Guid.NewGuid().ToString()) }
                : new JsonObject { ["value"] = new JsonArray() }));
        }
    }
}
