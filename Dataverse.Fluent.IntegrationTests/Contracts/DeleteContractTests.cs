using System.Net;
using Dataverse.Fluent.IntegrationTests.Models;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Passed 2026-12-06 (#349). DeleteAsync reports a record that is already gone as a success, and tells it by the error
// code of the 404 (RequestSender.DeleteRecordAsync). These tests pin the answers it relies on:
// - a DELETE by an alternate key that matches no record is 404 0x80060891, not the 0x80040217 of a missing ID, so the
//   library accepts both;
// - a DELETE to an entity set that does not exist is 404 0x80060888, so a wrong entity set name still throws;
// - a disassociate sent a second time is accepted, so a retry after a transient failure does no harm when the first
//   attempt was applied.
// Each test also writes what it finds to the test output. Records created here are deleted by the fixture.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class DeleteContractTests(DataverseTestFixture fixture)
{
    private const string DoesNotExist = "0x80040217";
    private const string KeyMatchesNoRecord = "0x80060891";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<DataverseException> DeleteFailsAsync(string url)
        => await Assert.ThrowsAsync<DataverseException>(() => fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Delete, url, ct: Ct));

    private static void WriteOut(string what, DataverseException ex)
        => TestContext.Current.TestOutputHelper?.WriteLine($"{what}: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");

    // Nothing is deleted: no such entity set exists.
    [Fact]
    public async Task ADelete_ToAnEntitySetThatDoesNotExist_IsNotDoesNotExist()
    {
        ContractTest.RequireOptIn();

        var ex = await DeleteFailsAsync($"nosuchentityset{Guid.NewGuid():N}({Guid.NewGuid()})");

        WriteOut("DELETE to an entity set that does not exist", ex);
        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.NotEqual(DoesNotExist, ex.ErrorCode);
        Assert.NotEqual(KeyMatchesNoRecord, ex.ErrorCode);
    }

    // Nothing is deleted: no account has the key. Needs Dataverse:AccountAlternateKeyColumn.
    [Fact]
    public async Task ADelete_ByAnAlternateKeyThatMatchesNoRecord_Is404KeyMatchesNoRecord()
    {
        ContractTest.RequireOptIn();
        var column = fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");

        var ex = await DeleteFailsAsync($"accounts({column}='nokey{Guid.NewGuid():N}')");

        WriteOut("DELETE by an alternate key that matches no record", ex);
        Assert.Equal((HttpStatusCode.NotFound, KeyMatchesNoRecord), (ex.StatusCode, ex.ErrorCode));
    }

    // Creates an account and a contact, associates them, and disassociates them twice.
    [Fact]
    public async Task ASecondDisassociate_OfTheSamePair_IsAccepted()
    {
        ContractTest.RequireOptIn();
        var account = (await fixture.Client.Entity<Account>().Set(a => a.Name, $"Delete contract {Guid.NewGuid():N}").CreateAsync(Ct)).Id!.Value;
        var contact = (await fixture.Client.Entity<Contact>().Set(c => c.LastName, $"Delete contract {Guid.NewGuid():N}").CreateAsync(Ct)).Id!.Value;
        await fixture.Client.Associate().From<Account>(account).Via(a => a.Contacts).To<Contact>(contact).AssociateAsync(Ct);
        var url = $"accounts({account})/contact_customer_accounts({contact})/$ref";

        await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Delete, url, ct: Ct);
        await fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Delete, url, ct: Ct);

        TestContext.Current.TestOutputHelper?.WriteLine("A second disassociate of the same pair: accepted");
    }
}
