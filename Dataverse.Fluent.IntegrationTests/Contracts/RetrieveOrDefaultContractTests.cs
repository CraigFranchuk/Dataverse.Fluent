using System.Net;
using Dataverse.Fluent.IntegrationTests.Models;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Passed 2026-12-10 (#378). RetrieveOrDefaultAsync returns null for a 404 with 0x80040217 (an ID) or 0x80060891 (an
// alternate key). A GET by an ID that matches no record reads as null, a GET by an alternate key that matches no record
// is 404 0x80060891, and a GET to an entity set that does not exist is 404 0x80060888, which still throws. Nothing is created.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class RetrieveOrDefaultContractTests(DataverseTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ARetrieveOrDefault_ByAnIdThatMatchesNoRecord_IsNull()
    {
        ContractTest.RequireOptIn();

        var account = await fixture.Client.Entity<Account>(Guid.NewGuid()).RetrieveOrDefaultAsync(Ct);
        var withMetadata = await fixture.Client.Entity<Account>(Guid.NewGuid()).RetrieveWithMetadataOrDefaultAsync(Ct);

        Assert.Null(account);
        Assert.Null(withMetadata);
    }

    [Fact]
    public async Task ARetrieveOrDefault_ByAnAlternateKeyThatMatchesNoRecord_IsNull()
    {
        ContractTest.RequireOptIn();
        var column = fixture.Configuration.AccountAlternateKeyColumn;
        Assert.SkipWhen(string.IsNullOrWhiteSpace(column),
            "Set Dataverse:AccountAlternateKeyColumn to a text column with a single-column alternate key on Account.");

        var ex = await Assert.ThrowsAsync<DataverseException>(() => fixture.Client.Transport.ExecuteRequestAsync(
            HttpMethod.Get, $"accounts({column}='nokey{Guid.NewGuid():N}')", ct: Ct));
        TestContext.Current.TestOutputHelper?.WriteLine($"GET by an alternate key that matches no record: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");

        Assert.Equal((HttpStatusCode.NotFound, DataverseErrorCodes.KeyMatchesNoRecord), (ex.StatusCode, ex.ErrorCode));
        Assert.True(ex.IsRecordNotFound);
    }

    [Fact]
    public async Task ARetrieveOrDefault_FromAnEntitySetThatDoesNotExist_Throws()
    {
        ContractTest.RequireOptIn();

        var ex = await Assert.ThrowsAsync<DataverseException>(() => fixture.Client.Transport.ExecuteRequestAsync(
            HttpMethod.Get, $"nosuchentityset{Guid.NewGuid():N}({Guid.NewGuid()})", ct: Ct));
        TestContext.Current.TestOutputHelper?.WriteLine($"GET from an entity set that does not exist: {(int)ex.StatusCode} {ex.ErrorCode} {ex.Message}");

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
        Assert.Equal("0x80060888", ex.ErrorCode);
        Assert.False(ex.IsRecordNotFound);
    }
}
