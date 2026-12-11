using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Sales.Actions;

namespace Dataverse.Fluent.Sales.Tests;

public class SalesClientQualifyLeadTests
{
    private static readonly Guid LeadId = Guid.Parse("fa912732-6ad1-f111-a05c-001dd80a6896");
    private static readonly Guid AccountId = Guid.Parse("2b922732-6ad1-f111-a05c-001dd80a6896");
    private static readonly Guid ContactId = Guid.Parse("2a922732-6ad1-f111-a05c-001dd80a6896");
    private static readonly Guid OpportunityId = Guid.Parse("75922732-6ad1-f111-a05c-001dd80a6896");

    [Fact]
    public async Task QualifyLead_PostsTheActionBoundToTheLead()
    {
        var transport = new FakeTransport();

        await new SalesClient(new DataverseClient(transport)).QualifyLead(LeadId).ExecuteAsync(TestContext.Current.CancellationToken);

        var call = Assert.Single(transport.Calls);
        Assert.Equal(HttpMethod.Post, call.Method);
        Assert.Equal($"leads({LeadId})/Microsoft.Dynamics.CRM.QualifyLead", call.Url);
    }

    [Fact]
    public async Task QualifyLead_SendsOnlyTheActionParameters()
    {
        var transport = new FakeTransport();

        await new SalesClient(new DataverseClient(transport))
            .QualifyLead(LeadId, createAccount: true, createContact: false, createOpportunity: true, status: Entities.LeadStatus.Qualified)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        // The lead is the binding parameter in the URL; the action has no LeadId parameter.
        var payload = Assert.Single(transport.Calls).Payload!;
        Assert.Equal(["CreateAccount", "CreateContact", "CreateOpportunity", "Status"], payload.Select(p => p.Key).Order());
        Assert.True(payload["CreateAccount"]!.GetValue<bool>());
        Assert.False(payload["CreateContact"]!.GetValue<bool>());
        Assert.True(payload["CreateOpportunity"]!.GetValue<bool>());
        Assert.Equal(3, payload["Status"]!.GetValue<int>());
    }

    // QualifyLead returns Collection(mscrm.crmbaseentity): full records keyed by their own primary key.
    private static JsonObject Created => new()
    {
        ["@odata.context"] = "https://org.crm.dynamics.com/api/data/v9.2/$metadata#Collection(Microsoft.Dynamics.CRM.crmbaseentity)",
        ["value"] = new JsonArray(
            Record("account", AccountId, ("name", "Contoso")),
            Record("contact", ContactId, ("_parentcustomerid_value", AccountId.ToString())),
            Record("opportunity", OpportunityId, ("_parentaccountid_value", AccountId.ToString())))
    };

    private static readonly DataverseReference[] CreatedReferences =
        [new DataverseReference("account", AccountId), new DataverseReference("contact", ContactId), new DataverseReference("opportunity", OpportunityId)];

    [Fact]
    public async Task QualifyLead_ReadsTheCreatedRecordsFromTheValueArray()
    {
        var transport = new FakeTransport { Response = Created };

        var response = await new SalesClient(new DataverseClient(transport)).QualifyLead(LeadId).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(CreatedReferences, response.CreatedEntities);
    }

    [Fact]
    public async Task QualifyLead_WithNoCreatedRecords_ReturnsAnEmptyList()
    {
        var transport = new FakeTransport { Response = new JsonObject { ["value"] = new JsonArray() } };

        var response = await new SalesClient(new DataverseClient(transport))
            .QualifyLead(LeadId, createAccount: false, createContact: false, createOpportunity: false)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Empty(response.CreatedEntities);
    }

    [Fact]
    public async Task QualifyLead_WithAnEmptyBody_ReturnsAnEmptyList()
    {
        var response = await new SalesClient(new DataverseClient(new FakeTransport { Response = [] })).QualifyLead(LeadId).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Empty(response.CreatedEntities);
    }

    [Fact]
    public async Task QualifyLead_WithANullValue_OrNoBody_ReturnsAnEmptyList()
    {
        var ct = TestContext.Current.CancellationToken;

        var nullValue = await new SalesClient(new DataverseClient(new FakeTransport { Response = new JsonObject { ["value"] = null } })).QualifyLead(LeadId).ExecuteAsync(ct);
        var noBody = await new SalesClient(new DataverseClient(new FakeTransport { NoBody = true })).QualifyLead(LeadId).ExecuteAsync(ct);

        Assert.Empty(nullValue.CreatedEntities);
        Assert.Empty(noBody.CreatedEntities);
    }

    private static JsonObject Record(string logicalName, Guid id, params (string Name, string Value)[] columns)
    {
        var record = new JsonObject
        {
            ["@odata.type"] = $"#Microsoft.Dynamics.CRM.{logicalName}",
            ["@odata.etag"] = "W/\"1447583518\"",
            [$"{logicalName}id"] = id.ToString(),
        };
        foreach (var (name, value) in columns)
            record[name] = value;
        return record;
    }

    [Theory]
    [InlineData("@odata.type", "A record created by QualifyLead has no @odata.type.")]
    [InlineData("accountid", "The account created by QualifyLead has no 'accountid'.")]
    public async Task QualifyLead_WithACreatedRecordThatCannotBeIdentified_Throws(string missing, string reason)
    {
        // Until #185 such a record was returned with an empty ID.
        var record = Record("account", AccountId);
        record.Remove(missing);
        var transport = new FakeTransport { Response = new JsonObject { ["value"] = new JsonArray(record) } };

        var ex = await Assert.ThrowsAsync<JsonException>(() => new SalesClient(new DataverseClient(transport)).QualifyLead(LeadId).ExecuteAsync(TestContext.Current.CancellationToken));

        Assert.Equal("The response of 'QualifyLead' cannot be read as QualifyLeadResponse: " + reason, ex.Message);
    }

    // ───────────────────────── Read from a batch result (#384) ─────────────────────────

    // A QualifyLead queued in a batch is read from its operation's result, by the same converter as a direct call.
    private static BatchOperationResult Operation(string body, HttpStatusCode status = HttpStatusCode.OK, BatchOperationOutcome? outcome = null)
        => new(1, status, body, outcome: outcome);

    [Fact]
    public void ABatchedQualifyLead_IsReadWithGetEntity_AsTheReferencesInOrder()
    {
        var response = Operation(Created.ToJsonString()).GetEntity<QualifyLeadResponse>();

        Assert.NotNull(response);
        Assert.Equal(CreatedReferences, response.CreatedEntities);
    }

    [Theory]
    [InlineData("""{"@odata.context":"ctx","value":[]}""")]
    [InlineData("""{"@odata.context":"ctx","value":null}""")]
    [InlineData("""{"@odata.context":"ctx"}""")]
    public void ABatchedQualifyLead_ThatCreatedNothing_ReadsAsAnEmptyList(string body)
    {
        var response = Operation(body).GetEntity<QualifyLeadResponse>();

        Assert.NotNull(response);
        Assert.Empty(response.CreatedEntities);
    }

    // #387: an empty object is no response, as for a direct action read, which SalesClient turns into an empty list.
    [Fact]
    public void ABatchedQualifyLead_WithAnEmptyObject_ReadsAsNull()
    {
        Assert.Null(Operation("{}").GetEntity<QualifyLeadResponse>());
    }

    [Fact]
    public void ABatchedQualifyLead_WithoutABody_ReadsAsNull()
    {
        Assert.Null(Operation("", HttpStatusCode.NoContent).GetEntity<QualifyLeadResponse>());
    }

    [Theory]
    [InlineData("@odata.type", "A record created by QualifyLead has no @odata.type.")]
    [InlineData("accountid", "The account created by QualifyLead has no 'accountid'.")]
    public void ABatchedQualifyLead_WithACreatedRecordThatCannotBeIdentified_Throws(string missing, string reason)
    {
        var record = Record("account", AccountId);
        record.Remove(missing);
        var body = new JsonObject { ["value"] = new JsonArray(record) }.ToJsonString();

        var ex = Assert.Throws<JsonException>(() => Operation(body).GetEntity<QualifyLeadResponse>());

        Assert.Equal(reason, ex.Message);
    }

    [Fact]
    public void ABatchedQualifyLead_ThatFailedOrWasRolledBack_Throws_AsAnyBatchRead()
    {
        const string error = """{"error":{"code":"0x80040216","message":"The lead is already closed."}}""";

        var failed = Assert.Throws<DataverseException>(() => Operation(error, HttpStatusCode.BadRequest).GetEntity<QualifyLeadResponse>());
        Assert.Throws<InvalidOperationException>(
            () => Operation("", HttpStatusCode.FailedDependency, BatchOperationOutcome.RolledBack).GetEntity<QualifyLeadResponse>());

        Assert.Equal("0x80040216", failed.ErrorCode);
    }

    [Fact]
    public void QualifyLeadResponse_RoundTrips()
    {
        var response = new QualifyLeadResponse { CreatedEntities = CreatedReferences };

        var json = JsonSerializer.Serialize(response);
        var read = JsonSerializer.Deserialize<QualifyLeadResponse>(json);

        Assert.Equal(
            $$$"""{"value":[{"@odata.type":"#Microsoft.Dynamics.CRM.account","accountid":"{{{AccountId}}}"},{"@odata.type":"#Microsoft.Dynamics.CRM.contact","contactid":"{{{ContactId}}}"},{"@odata.type":"#Microsoft.Dynamics.CRM.opportunity","opportunityid":"{{{OpportunityId}}}"}]}""",
            json);
        Assert.Equal(CreatedReferences, read!.CreatedEntities);
    }

    private sealed class FakeTransport : IDataverseTransport
    {
        public string BaseUrl => "https://org.crm.dynamics.com/api/data/v9.2";
        public List<(HttpMethod Method, string Url, JsonObject? Payload)> Calls { get; } = [];
        public JsonObject Response { get; init; } = new() { ["value"] = new JsonArray() };
        public bool NoBody { get; init; }

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Calls.Add((request.Method, request.Url, request.Payload));
            return Task.FromResult(NoBody ? DataverseResponse.Empty() : DataverseResponse.FromJson(Response.DeepClone()));
        }
    }
}
