using System.Text.Json.Nodes;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Dataverse sends an empty column that was selected as an explicit null, not by leaving it out (established on
// 2026-12-01 for a lookup, _primarycontactid_value, and a whole number, numberofemployees). The library depends on
// this: DataverseColumnResolver.RejectNullWithItsName fails the read of that null into a non-nullable value-type
// property with an error naming it (a left-out column would leave the property at its default without one), and the
// Response options of JsonDefaults write nulls so test fakes look the same.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class NullColumnContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public NullColumnContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task AnEmptyLookupAndNumber_AreSentAsNull()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        // An account with only a name: no primary contact, no number of employees. Deleted by the fixture.
        var created = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "accounts",
            new JsonObject { ["name"] = $"Null contract {Guid.NewGuid():N}" },
            new Dictionary<string, string> { ["Prefer"] = "return=representation" }, ct);
        var id = (string)created["accountid"]!;

        var record = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"accounts({id})?$select=_primarycontactid_value,numberofemployees", ct: ct);

        Assert.True(record.TryGetPropertyValue("_primarycontactid_value", out var lookup), "the empty lookup was left out");
        Assert.Null(lookup);
        Assert.True(record.TryGetPropertyValue("numberofemployees", out var employees), "the empty number was left out");
        Assert.Null(employees);
    }

    // The schema validator (DVS043) takes a business-required column (ApplicationRequired) as never empty. This writes
    // to the test output whether the Web API enforces that level: a contact created without lastname, which is
    // business required. Deleted by the fixture.
    [Fact]
    public async Task ABusinessRequiredColumn_LeftOutOfACreate()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;

        string outcome;
        try
        {
            var created = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, "contacts",
                new JsonObject { ["firstname"] = $"Null contract {Guid.NewGuid():N}"[..40] },
                new Dictionary<string, string> { ["Prefer"] = "return=representation" }, ct);
            var record = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
                $"contacts({(string)created["contactid"]!})?$select=lastname", ct: ct);
            outcome = $"accepted; lastname afterwards: {record["lastname"]?.ToString() ?? "null"}";
        }
        catch (Dataverse.Fluent.Models.DataverseException ex)
        {
            outcome = $"rejected: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}";
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"POST contacts without lastname (ApplicationRequired): {outcome}");
    }
}
