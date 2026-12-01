using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// How Dataverse writes and returns each kind of date column (issue #32), with standard columns:
// - contact.birthdate: date-only behaviour (Edm.Date);
// - task.actualstart: user-local behaviour with the date-only format;
// - task.scheduledend: user-local behaviour with the date and time format.
// Each test writes what it sent and what came back to the test output. Records are deleted by the fixture.
// As established on 2026-12-01:
// - a date-only behaviour column is read and written as a bare date, "2026-12-01"; a date and time is rejected,
//   400 0x80048d19. A DateOnly property maps it.
// - a user-local column is a date and time whatever its format: a bare date is stored as midnight UTC and returned as
//   "2026-12-01T00:00:00Z", and a time is kept. A date picked in the Dataverse UI is midnight in the user's time zone,
//   so its UTC date can be the day before: DateOnly cannot read it without guessing, and DateTime maps it.
// - a date and time without an offset is read as UTC, as ODataLiteral writes one in a filter; an offset is converted.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class DateColumnContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public DateColumnContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Report(string outcome) => TestContext.Current.TestOutputHelper?.WriteLine(outcome);

    // Creates a record with one date value and reads the column back as Dataverse returns it, or reports the rejection.
    private async Task<(string? Returned, DataverseException? Rejection)> RoundTripAsync(string entitySet, string idColumn, JsonObject body, string column, string value)
    {
        body[column] = value;
        try
        {
            var created = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, entitySet, body,
                new Dictionary<string, string> { ["Prefer"] = "return=representation" }, Ct);
            var read = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
                $"{entitySet}({created[idColumn]})?$select={column}", ct: Ct);
            var returned = read[column]?.ToJsonString();
            Report($"{entitySet}.{column} written as {value}: returned {returned}");
            return (returned, null);
        }
        catch (DataverseException ex)
        {
            Report($"{entitySet}.{column} written as {value}: rejected, {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");
            return (null, ex);
        }
    }

    private static JsonObject Contact() => new() { ["lastname"] = $"Dates {Guid.NewGuid():N}"[..30] };

    private static JsonObject Task() => new() { ["subject"] = $"Dates {Guid.NewGuid():N}" };

    [Fact]
    public async Task ADateOnlyBehaviourColumn()
    {
        ContractTest.RequireOptIn();

        Assert.Equal("\"2026-12-01\"", (await RoundTripAsync("contacts", "contactid", Contact(), "birthdate", "2026-12-01")).Returned);
        Assert.Equal("0x80048d19", (await RoundTripAsync("contacts", "contactid", Contact(), "birthdate", "2026-12-01T00:00:00Z")).Rejection?.ErrorCode);
    }

    [Fact]
    public async Task AUserLocalColumnWithTheDateOnlyFormat()
    {
        ContractTest.RequireOptIn();

        Assert.Equal("\"2026-12-01T00:00:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "actualstart", "2026-12-01")).Returned);
        Assert.Equal("\"2026-12-01T00:00:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "actualstart", "2026-12-01T00:00:00Z")).Returned);
        Assert.Equal("\"2026-12-01T15:30:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "actualstart", "2026-12-01T15:30:00Z")).Returned);
    }

    [Fact]
    public async Task AUserLocalDateAndTimeColumn()
    {
        ContractTest.RequireOptIn();

        Assert.Equal("\"2026-12-01T10:00:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "scheduledend", "2026-12-01T10:00:00Z")).Returned);
        Assert.Equal("\"2026-12-01T10:00:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "scheduledend", "2026-12-01T10:00:00")).Returned);
        Assert.Equal("\"2026-12-01T08:00:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "scheduledend", "2026-12-01T10:00:00+02:00")).Returned);
        Assert.Equal("\"2026-12-01T00:00:00Z\"", (await RoundTripAsync("tasks", "activityid", Task(), "scheduledend", "2026-12-01")).Returned);
    }
}
