using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// An action parameter bound to a record an earlier operation of the changeset creates (#376). Checked 2026-12-10
/// (<c>ActionInBatchContractTests</c>): Dataverse resolves <c>"incidentid@odata.bind": "$1"</c> in CloseIncident's
/// IncidentResolution, so the case is created and resolved in one changeset. Sent on its own, the reference means nothing.
/// </summary>
public class ActionBatchReferenceTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DataverseClient Client(StubHandler primary)
        => new(new DataverseClientOptions { BaseUrl = BaseUrl, TokenProvider = () => Task.FromResult("t") },
            httpClient: null, primaryHandler: primary, logger: null);

    private static StubHandler Accepts() => new((_, _) => new HttpResponseMessage(HttpStatusCode.NoContent));

    private static JsonObject Resolution(string bind) => new()
    {
        ["subject"] = "Done",
        ["incidentid@odata.bind"] = bind
    };

    private static BatchBuilder BatchWithACreate(DataverseClient client, out BatchReference created)
        => client.Batch().Add(new DataverseRequest(HttpMethod.Post, "incidents") { Payload = new JsonObject { ["title"] = "x" } }, out created);

    // ────────── A direct send is refused ──────────

    [Fact]
    public async Task AnAction_WithAnInnerParameterBoundToAReference_IsRefusedWhenSentOnItsOwn()
    {
        var primary = Accepts();
        using var client = Client(primary);
        BatchWithACreate(client, out var created);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Action("CloseIncident")
            .WithParameter("IncidentResolution", Resolution(created.Token))
            .WithParameter("Status", 5)
            .ExecuteAsync(Ct));

        Assert.Contains("incidentid", ex.Message);
        Assert.Contains("ToRequestAsync", ex.Message);
        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task AnActionWithAResponse_AndOneWithout_AreRefusedToo()
    {
        var primary = Accepts();
        using var client = Client(primary);
        BatchWithACreate(client, out var created);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Action("A").WithParameter("R", Resolution(created.Token)).ExecuteAsync<JsonObject>(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Action<DirectRequest>("A").WithRequest(new DirectRequest { Resolution = Resolution(created.Token) }).ExecuteAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Action<DirectRequest, JsonObject>("A").WithRequest(new DirectRequest { Resolution = Resolution(created.Token) }).ExecuteAsync(Ct));

        Assert.Empty(primary.Requests);
    }

    private sealed class DirectRequest
    {
        [JsonPropertyName("R")]
        public JsonObject? Resolution { get; set; }
    }

    [Fact]
    public async Task ARefusedAction_LeavesTheBuilderUsable_ForARequestForABatch()
    {
        using var client = Client(Accepts());
        BatchWithACreate(client, out var created);
        var action = client.Action("CloseIncident").WithParameter("IncidentResolution", Resolution(created.Token));

        await Assert.ThrowsAsync<InvalidOperationException>(() => action.ExecuteAsync(Ct));
        var request = await action.ToRequestAsync(Ct);

        Assert.Equal("$1", (string?)request.Payload!["IncidentResolution"]!["incidentid@odata.bind"]);
    }

    [Fact]
    public async Task AnAction_WithABindToARecord_IsSentAsBefore()
    {
        var primary = Accepts();
        using var client = Client(primary);

        await client.Action("CloseIncident").WithParameter("IncidentResolution", Resolution($"/incidents({Guid.NewGuid()})")).ExecuteAsync(Ct);

        Assert.Single(primary.Requests);
    }

    // ────────── A batch checks it ──────────

    [Fact]
    public async Task TheRequest_JoinsTheChangesetOfTheOperationItNames()
    {
        using var client = Client(Accepts());
        var batch = BatchWithACreate(client, out var created);
        var request = await client.Action("CloseIncident").WithParameter("IncidentResolution", Resolution(created.Token)).ToRequestAsync(Ct);

        batch.Add(request, out var closed);

        Assert.True(closed.ContentId > created.ContentId);
    }

    [Fact]
    public async Task TheRequest_IsRefusedByABatchThatDoesNotHoldTheOperationInTheCurrentChangeset()
    {
        using var client = Client(Accepts());
        var batch = BatchWithACreate(client, out var created);
        batch.NewChangeset();
        var request = await client.Action("CloseIncident").WithParameter("IncidentResolution", Resolution(created.Token)).ToRequestAsync(Ct);

        var ex = Assert.Throws<ArgumentException>(() => batch.Add(request));

        Assert.Contains("not an operation in the current changeset", ex.Message);
        Assert.Contains("incidentid", ex.Message);
    }

    [Fact]
    public async Task TheRequest_IsRefusedAfterAGetBetweenTheTwo()
    {
        using var client = Client(Accepts());
        var batch = BatchWithACreate(client, out var created);
        batch.Add(new DataverseRequest(HttpMethod.Get, "accounts?$top=1"));
        var request = await client.Action("CloseIncident").WithParameter("IncidentResolution", Resolution(created.Token)).ToRequestAsync(Ct);

        Assert.Throws<ArgumentException>(() => batch.Add(request));
    }

    // ────────── A BatchReference in a request model ──────────

    private sealed class Close
    {
        [JsonPropertyName("incidentid@odata.bind")]
        public BatchReference? Incident { get; set; }

        [JsonPropertyName("other@odata.bind")]
        public BatchReference Other { get; set; }
    }

    [Fact]
    public void ABatchReference_IsWrittenAsItsToken_AndReadBack()
    {
        using var client = Client(Accepts());
        BatchWithACreate(client, out var created);

        var json = JsonSerializer.Serialize(new Close { Incident = created, Other = created });
        var read = JsonSerializer.Deserialize<Close>(json)!;

        Assert.Equal("{\"incidentid@odata.bind\":\"$1\",\"other@odata.bind\":\"$1\"}", json);
        Assert.Equal(1, read.Incident!.Value.ContentId);
    }

    [Fact]
    public void ANullReference_IsWrittenAsNull()
    {
        using var client = Client(Accepts());
        BatchWithACreate(client, out var created);

        Assert.Equal("{\"incidentid@odata.bind\":null,\"other@odata.bind\":\"$1\"}", JsonSerializer.Serialize(new Close { Other = created }));
    }

    [Fact]
    public void ADefaultReference_IsRefusedWhenWritten()
    {
        var ex = Assert.Throws<JsonException>(() => JsonSerializer.Serialize(new Close()));

        Assert.Contains("not one a batch returned", ex.Message);
    }

    [Theory]
    [InlineData("\"$0\"")]
    [InlineData("\"1\"")]
    [InlineData("\"$x\"")]
    [InlineData("\"/incidents(1)\"")]
    public void ATextThatIsNotAReference_IsRefusedWhenRead(string json)
        => Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<BatchReference>(json));
}
