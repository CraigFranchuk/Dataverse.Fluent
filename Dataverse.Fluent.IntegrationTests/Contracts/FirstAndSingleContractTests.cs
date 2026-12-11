using Dataverse.Fluent.IntegrationTests.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Passed 2026-12-10 (#377). FirstOrDefaultAsync and SingleOrDefaultAsync send $top=1 and $top=2 (top="1" and top="2" in
// FetchXML). These tests read accounts that already exist and create nothing: Dataverse answers a query and a FetchXML
// query with a top of 1 or 2 with at most that many rows, and the two-row answer of SingleOrDefaultAsync is an error. The
// Single tests skip when the environment has fewer than two accounts.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class FirstAndSingleContractTests(DataverseTestFixture fixture)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<int> AccountsUpTo2Async()
        => (await fixture.Client.Query<Account>().Select(a => new { a.AccountId }).Top(2).GetListAsync(Ct)).Count;

    [Fact]
    public async Task AQuery_FirstOrDefault_ReadsOneRow()
    {
        ContractTest.RequireOptIn();
        Assert.SkipWhen(await AccountsUpTo2Async() == 0, "The environment has no account.");

        var account = await fixture.Client.Query<Account>().Select(a => new { a.AccountId }).OrderBy(a => a.AccountId).FirstOrDefaultAsync(Ct);

        Assert.NotNull(account);
        Assert.NotEqual(Guid.Empty, account.AccountId);
    }

    [Fact]
    public async Task AQuery_SingleOrDefault_WithManyMatches_Throws()
    {
        ContractTest.RequireOptIn();
        Assert.SkipWhen(await AccountsUpTo2Async() < 2, "The environment has fewer than two accounts.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Client.Query<Account>().Select(a => new { a.AccountId }).SingleOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task AQuery_SingleOrDefault_WithNoMatch_IsNull()
    {
        ContractTest.RequireOptIn();

        var account = await fixture.Client.Query<Account>().Where(a => a.AccountId == Guid.NewGuid()).SingleOrDefaultAsync(Ct);

        Assert.Null(account);
    }

    [Fact]
    public async Task AFetch_FirstOrDefault_ReadsOneRow()
    {
        ContractTest.RequireOptIn();
        Assert.SkipWhen(await AccountsUpTo2Async() == 0, "The environment has no account.");

        var account = await fixture.Client.FetchBuilder<Account>().AddAttribute(a => a.AccountId).AddOrder(a => a.AccountId).FirstOrDefaultAsync(Ct);

        Assert.NotNull(account);
        Assert.NotEqual(Guid.Empty, account.AccountId);
    }

    [Fact]
    public async Task AFetch_SingleOrDefault_WithManyMatches_Throws()
    {
        ContractTest.RequireOptIn();
        Assert.SkipWhen(await AccountsUpTo2Async() < 2, "The environment has fewer than two accounts.");

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Client.FetchBuilder<Account>().AddAttribute(a => a.AccountId).SingleOrDefaultAsync(Ct));
    }

    [Fact]
    public async Task AFetch_SingleOrDefault_WithNoMatch_IsNull()
    {
        ContractTest.RequireOptIn();

        var account = await fixture.Client.FetchBuilder<Account>().AddAttribute(a => a.AccountId).AddFilter(a => a.AccountId == Guid.NewGuid()).SingleOrDefaultAsync(Ct);

        Assert.Null(account);
    }
}
