using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A <c>[JsonExtensionData]</c> property captures what the model does not map: annotations and columns it leaves out.
/// It is filled on read but is not a column, so it is never selected or written (issue #24).
/// </summary>
public class ExtensionDataTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        [DataverseReadOnly(DataverseOperation.Create)]
        public Guid? AccountId { get; set; }

        public string? Name { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }
    }

    private const string Response = """
        {"@odata.etag":"W/\"1\"","accountid":"11111111-1111-1111-1111-111111111111","name":"Contoso",
         "revenue@OData.Community.Display.V1.FormattedValue":"$1.00","_ownerid_value":"22222222-2222-2222-2222-222222222222"}
        """;

    private static Account Read() => JsonSerializer.Deserialize<Account>(Response, JsonDefaults.CaseInsensitive)!;

    [Fact]
    public void ItIsReportedAsIgnored_AndNeverWritten()
    {
        var member = DataverseTypeMapping.Mappings.For<Account>().Members.Single(m => m.Property.Name == nameof(Account.Extra));

        Assert.Equal(DataverseMemberKind.Ignored, member.Kind);
        Assert.False(member.IsWrittenOnCreate);
        Assert.False(member.IsWrittenOnUpdate);
    }

    [Fact]
    public void ItIsFilledOnRead()
    {
        var account = Read();

        Assert.Equal("Contoso", account.Name);
        Assert.Equal(["@odata.etag", "revenue@OData.Community.Display.V1.FormattedValue", "_ownerid_value"], account.Extra!.Keys);
    }

    [Fact]
    public async Task ItIsNotSelected()
    {
        var transport = new RecordingTransport();

        await new DataverseClient(transport).Entity<Account>(Id).SelectAll().RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith("accounts(11111111-1111-1111-1111-111111111111)?$select=accountid,name", Uri.UnescapeDataString(transport.Requests[0].Url));
    }

    [Fact]
    public void ARecordReadAndSentBack_DoesNotReturnWhatItCaptured()
    {
        var client = new DataverseClient(new RecordingTransport());
        var account = Read();

        var update = client.Entity<Account>(Id).SetFrom(account).ToUpdateRequest().Payload!;
        var create = client.Entity<Account>().SetFrom(account, excludeReadOnly: false).ToCreateRequest().Payload!;

        Assert.Equal("{\"name\":\"Contoso\"}", update.ToJsonString());
        Assert.Equal($"{{\"accountid\":\"{Id}\",\"name\":\"Contoso\"}}", create.ToJsonString());
    }

    [Fact]
    public async Task Batch_AndBulk_DoNotWriteIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var transport = new RecordingTransport();
        var client = new DataverseClient(transport);
        var account = Read();

        // The payload a batch AddUpdate or AddUpsert sends.
        var batch = EntityPayload.Serialize(account, DataverseOperation.Create, DataverseOperation.Update).AsObject();
        await client.Bulk<Account>().UpdateAsync([account], a => a.AccountId, ct);
        var bulk = transport.Requests.Single().Payload!["Targets"]![0]!.AsObject();

        Assert.Equal(["name"], batch.Select(p => p.Key));
        Assert.Equal("Contoso", (string?)bulk["name"]);
        Assert.DoesNotContain(bulk, p => p.Key is "@odata.etag" or "_ownerid_value" || p.Key.Contains("FormattedValue", StringComparison.Ordinal));
    }

    [Fact]
    public void TheResponseWriter_StillWritesIt_AsDataverseReturnedIt()
    {
        var written = JsonSerializer.SerializeToNode(Read(), JsonDefaults.Response)!.AsObject();

        Assert.Equal("W/\"1\"", (string?)written["@odata.etag"]);
        Assert.Equal("$1.00", (string?)written["revenue@OData.Community.Display.V1.FormattedValue"]);
    }

    private sealed class RecordingTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(new JsonObject()));
        }
    }
}
