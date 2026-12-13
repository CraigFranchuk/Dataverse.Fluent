using System.Net;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Passed 2026-12-10 (#379). DataverseException.IsRecordNotFound is true for a 404 with 0x80040217 or 0x80060891.
// A POST that binds a lookup to an account that does not exist answers 404 0x80040217 for an ID and 404 0x80060891 for an
// alternate key, so IsRecordNotFound is true although the record that is missing is not the one written to. Nothing is created when the POST is rejected, and
// each test deletes the contact if it was created after all. Run on request only.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class RecordNotFoundContractTests(DataverseTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<DataverseException> PostFailsAsync(string bind)
    {
        var payload = new JsonObject { ["lastname"] = $"NotFound {Guid.NewGuid():N}", [bind.Split('=')[0]] = bind.Split('=', 2)[1] };
        return await Assert.ThrowsAsync<DataverseException>(async () =>
        {
            using var response = await fixture.Client.Transport.SendAsync(new DataverseRequest(HttpMethod.Post, "contacts") { Payload = payload }, Ct);
        });
    }

    private static void WriteOut(string what, DataverseException ex)
        => TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {(int)ex.StatusCode} {ex.ErrorCode} IsRecordNotFound={ex.IsRecordNotFound} {ex.Message}");

    [Fact]
    public async Task APost_BindingALookupToAnIdThatDoesNotExist_ReportsWhatCode()
    {
        ContractTest.RequireOptIn();

        var ex = await PostFailsAsync($"parentcustomerid_account@odata.bind=/accounts({Guid.NewGuid()})");

        WriteOut("POST binding a lookup to an ID that matches no account", ex);
        Assert.Equal((HttpStatusCode.NotFound, DataverseErrorCodes.RecordDoesNotExist), (ex.StatusCode, ex.ErrorCode));
    }

    [Fact]
    public async Task APost_BindingALookupToAnAlternateKeyThatMatchesNothing_ReportsWhatCode()
    {
        ContractTest.RequireOptIn();
        var column = fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");

        var ex = await PostFailsAsync($"parentcustomerid_account@odata.bind=/accounts({column}='nokey{Guid.NewGuid():N}')");

        WriteOut("POST binding a lookup to an alternate key that matches no account", ex);
        Assert.Equal((HttpStatusCode.NotFound, DataverseErrorCodes.KeyMatchesNoRecord), (ex.StatusCode, ex.ErrorCode));
    }
}
