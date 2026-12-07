using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A default Dataverse can never store means the property was not set, so payloads built from a record leave it out,
/// as they do an unset lookup (issue #31): <c>Guid.Empty</c>, rejected as a key, and a default date, 0001-01-01, before
/// Dataverse's 1753-01-01 minimum (both checked 2026-12-01). Other defaults, <c>false</c> and <c>0</c>, are values
/// Dataverse stores, so they are written.
/// </summary>
public class UnsetDefaultTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly DateTime When = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        public Guid AccountId { get; set; }

        public Guid? StageId { get; set; }

        public string? Name { get; set; }

        public int NumberOfEmployees { get; set; }

        public bool DoNotEmail { get; set; }

        public DateTime LastUsedInCampaign { get; set; }

        public DateTimeOffset? ModifiedOn { get; set; }

        public DateOnly OpenDealDate { get; set; }
    }

    private static DataverseClient Client(RecordingTransport? transport = null) => new(transport ?? new RecordingTransport());

    [Fact]
    public void SetFrom_LeavesUnsetGuidsAndDatesOut_ButWritesFalseAndZero()
    {
        var payload = Client().Entity<Account>()
            .SetFrom(new Account { Name = "n", StageId = Guid.Empty, ModifiedOn = default(DateTimeOffset) })
            .ToCreateRequest().Payload!;

        Assert.Equal("{\"name\":\"n\",\"numberofemployees\":0,\"donotemail\":false}", payload.ToJsonString());
    }

    [Fact]
    public void SetFrom_WritesGuidsAndDatesThatAreSet()
    {
        var account = new Account
        {
            AccountId = Id,
            StageId = Id,
            LastUsedInCampaign = When,
            ModifiedOn = new DateTimeOffset(When),
            OpenDealDate = new DateOnly(2026, 12, 1)
        };

        var payload = Client().Entity<Account>().SetFrom(account).ToCreateRequest().Payload!;

        Assert.Equal(Id.ToString(), (string?)payload["accountid"]);
        Assert.Equal(Id.ToString(), (string?)payload["stageid"]);
        Assert.True(payload.ContainsKey("lastusedincampaign"));
        Assert.True(payload.ContainsKey("modifiedon"));
        Assert.Equal("2026-12-01", (string?)payload["opendealdate"]);
    }

    [Fact]
    public void Set_StillSendsAnUnsetValue()
    {
        var payload = Client().Entity<Account>()
            .Set(a => a.StageId, Guid.Empty)
            .Set(a => a.OpenDealDate, default)
            .ToCreateRequest().Payload!;

        Assert.Equal(Guid.Empty.ToString(), (string?)payload["stageid"]);
        Assert.Equal("0001-01-01", (string?)payload["opendealdate"]);
    }

    [Fact]
    public async Task Batch_AndBulk_LeaveUnsetValuesOut()
    {
        var transport = new RecordingTransport();
        var account = new Account { Name = "n" };

        var batch = EntityPayload.Serialize(account, DataverseOperation.Create).AsObject();
        await Client(transport).Bulk<Account>().CreateAsync([account], TestContext.Current.CancellationToken);
        var bulk = transport.Requests.Single().Payload!["Targets"]![0]!.AsObject();

        Assert.Equal(["name", "numberofemployees", "donotemail"], batch.Select(p => p.Key));
        Assert.Equal(["@odata.type", "name", "numberofemployees", "donotemail"], bulk.Select(p => p.Key));
    }

    private sealed class RecordingTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(new JsonObject { ["Ids"] = new JsonArray(Guid.NewGuid().ToString()) }));
        }
    }
}
