using System.Text.Json.Serialization;
using Dataverse.Fluent.IntegrationTests.Models;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests;

// The calling user needs prvBypassCustomBusinessLogic (bypass tests) and prvActOnBehalfOfAnotherUser (impersonation
// tests). An application user with the System Administrator role has both.
// Records created here, in a batch too, are deleted by the fixture when the run ends (see RecordTrackingTransport).
[Collection("Dataverse Integration Tests")]
public class RequestOptionsTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public RequestOptionsTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task BypassingBusinessLogicAndFlows_CreateUpdateAndDeleteSucceed()
    {
        var loader = _fixture.Client.WithOptions(o =>
        {
            o.BypassBusinessLogic = BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync;
            o.BypassPowerAutomateFlows = true;
        });
        var ct = TestContext.Current.CancellationToken;

        var created = await loader.Entity<Account>().Set(a => a.Name, $"Test Account Bypass {Guid.NewGuid()}").CreateAsync(ct);
        await loader.Entity<Account>(created.Id).Set(a => a.Revenue, 42m).UpdateAsync(ct);
        var updated = await loader.Entity<Account>(created.Id).Select(a => a.Revenue).RetrieveAsync(ct);
        await loader.Entity<Account>(created.Id).DeleteAsync(ct);

        Assert.Equal(42m, updated!.Revenue);
    }

    // ────────── Options in a batch ──────────
    // Checked on 2026-12-02 (#86), sending each header in an operation only and on the $batch request only:
    // - CallerObjectId and MSCRMCallerID are ignored in an operation (even naming a user that does not exist), and on
    //   the $batch request apply to every operation.
    // - MSCRM.SuppressDuplicateDetection and MSCRM.SolutionUniqueName apply in an operation and are ignored on the
    //   $batch request.
    // - MSCRM.SuppressCallbackRegistrationExpanderJob is read in both (an invalid value is rejected). An invalid
    //   MSCRM.BypassBusinessLogicExecution is accepted even in a direct request, so where it applies was not observed.
    // WithOptions sends every header in both places, which the tests below rely on.

    [Fact]
    public async Task BypassingBusinessLogic_InABatch_IsAccepted()
    {
        // Only that Dataverse accepts it: whether it bypassed anything would need a synchronous plug-in to observe.
        var loader = _fixture.Client.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync);

        var result = await loader.Batch()
            .AddCreate(new Account { Name = $"Test Account Bypass Batch 1 {Guid.NewGuid()}" })
            .AddCreate(new Account { Name = $"Test Account Bypass Batch 2 {Guid.NewGuid()}" })
            .ExecuteAsync(TestContext.Current.CancellationToken);

        result.ThrowIfAnyFailed();
        Assert.Equal(2, result.Results.Count);
    }

    [Fact]
    public async Task ImpersonatingAnotherUser_InABatch_CreatesTheRecordsAsThatUser()
    {
        var ct = TestContext.Current.CancellationToken;
        var user = await FindUserWhoCanCreateAccountsAsync(ct);
        Assert.SkipWhen(user is null, "No other enabled user in the environment can create accounts.");

        var asUser = _fixture.Client.WithOptions(o => o.CallerSystemUserId = user!.Value);
        var result = await asUser.Batch()
            .AddCreate(new Account { Name = $"Test Account Impersonation Batch {Guid.NewGuid()}" })
            .AddCreate(new Account { Name = $"Test Account Impersonation Batch {Guid.NewGuid()}" })
            .ExecuteAsync(ct);

        result.ThrowIfAnyFailed();
        foreach (var operation in result.Results)
            Assert.Equal(user, await CreatedByAsync(operation.EntityId!.Value, ct));
    }

    [Fact]
    public async Task ImpersonatingAnUnknownUser_InABatch_IsRejected()
    {
        // A rejection shows Dataverse read the impersonation for the batch; ignored, the record would be created.
        var ct = TestContext.Current.CancellationToken;
        var byObjectId = _fixture.Client.WithOptions(o => o.CallerObjectId = Guid.NewGuid());
        var bySystemUserId = _fixture.Client.WithOptions(o => o.CallerSystemUserId = Guid.NewGuid());

        await Assert.ThrowsAsync<DataverseException>(() =>
            byObjectId.Batch().AddCreate(new Account { Name = $"Test Account Unknown Caller Batch {Guid.NewGuid()}" }).ExecuteAsync(ct));
        await Assert.ThrowsAsync<DataverseException>(() =>
            bySystemUserId.Batch().AddCreate(new Account { Name = $"Test Account Unknown Caller Batch {Guid.NewGuid()}" }).ExecuteAsync(ct));
    }

    [Fact]
    public async Task DetectingDuplicates_InABatch_RejectsTheDuplicate()
    {
        var ct = TestContext.Current.CancellationToken;
        var rules = await _fixture.Client.Query<DuplicateRuleRow>()
            .Where("baseentityname eq 'account' and statecode eq 1 and name eq 'Accounts with the same Account Name'")
            .Select("name")
            .GetListAsync(ct);
        Assert.SkipWhen(rules.Count == 0, "The 'Accounts with the same Account Name' duplicate detection rule is not published.");

        var name = $"Test Account Duplicate Batch {Guid.NewGuid()}";
        await _fixture.Client.Entity<Account>().Set(a => a.Name, name).CreateAsync(ct);

        var result = await _fixture.Client.WithOptions(o => o.DetectDuplicates = true).Batch()
            .AddCreate(new Account { Name = name })
            .ExecuteAsync(ct);

        var operation = Assert.Single(result.Results);
        Assert.False(operation.IsSuccess);
        Assert.Contains("0x80040333", operation.Body);
    }

    [Fact]
    public async Task NamingASolution_InABatch_AppliesToTheOperation()
    {
        // An unknown solution is rejected, which shows Dataverse read the header in the operation.
        var result = await _fixture.Client.WithOptions(o => o.SolutionUniqueName = $"NoSuchSolution{Guid.NewGuid():N}").Batch()
            .AddCreate(new Account { Name = $"Test Account Solution Batch {Guid.NewGuid()}" })
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var operation = Assert.Single(result.Results);
        Assert.False(operation.IsSuccess);
        Assert.Contains("solution unique name", operation.Body);
    }

    [Fact]
    public async Task DetectingDuplicates_AllowsAUniqueRecord()
    {
        var strict = _fixture.Client.WithOptions(o => o.DetectDuplicates = true);

        var created = await strict.Entity<Account>()
            .Set(a => a.Name, $"Test Account Duplicate Detection {Guid.NewGuid()}")
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(Guid.Empty, created.Id);
    }

    [Fact]
    public async Task ImpersonatingTheCallingUser_ByObjectId_CreatesTheRecordAsThatUser()
    {
        var ct = TestContext.Current.CancellationToken;
        var me = await _fixture.Client.Function<ActionAndFunctionTests.WhoAmIResponse>("WhoAmI").ExecuteAsync(ct);
        var user = await _fixture.Client.Entity<SystemUserRow>(me!.UserId, "systemusers")
            .Select("azureactivedirectoryobjectid")
            .RetrieveAsync(ct);
        Assert.SkipWhen(user?.ObjectId is null, "The calling user has no Microsoft Entra object ID.");

        var asMe = _fixture.Client.WithOptions(o => o.CallerObjectId = user!.ObjectId);
        var created = await asMe.Entity<Account>().Set(a => a.Name, $"Test Account Impersonation {Guid.NewGuid()}").CreateAsync(ct);
        var audit = await _fixture.Client.Entity<CreatedByRow>(created.Id, "accounts")
            .Select("_createdby_value")
            .RetrieveAsync(ct);

        Assert.Equal(me.UserId, audit!.CreatedBy);
    }

    [Fact]
    public async Task ImpersonatingAnUnknownUser_IsRejected()
    {
        // Dataverse ignores headers it does not know, so a rejection shows it read the impersonation header.
        var ct = TestContext.Current.CancellationToken;
        var byObjectId = _fixture.Client.WithOptions(o => o.CallerObjectId = Guid.NewGuid());
        var bySystemUserId = _fixture.Client.WithOptions(o => o.CallerSystemUserId = Guid.NewGuid());

        await Assert.ThrowsAsync<DataverseException>(() =>
            byObjectId.Entity<Account>().Set(a => a.Name, $"Test Account Unknown Caller {Guid.NewGuid()}").CreateAsync(ct));
        await Assert.ThrowsAsync<DataverseException>(() =>
            bySystemUserId.Entity<Account>().Set(a => a.Name, $"Test Account Unknown Caller {Guid.NewGuid()}").CreateAsync(ct));
    }

    private async Task<Guid?> CreatedByAsync(Guid accountId, CancellationToken ct)
        => (await _fixture.Client.Entity<CreatedByRow>(accountId, "accounts").Select("_createdby_value").RetrieveAsync(ct))!.CreatedBy;

    // An enabled, interactive user other than the caller who can create an account, found by trying: a user without a
    // role that can is rejected, and nothing is created.
    private async Task<Guid?> FindUserWhoCanCreateAccountsAsync(CancellationToken ct)
    {
        var me = await _fixture.Client.Function<ActionAndFunctionTests.WhoAmIResponse>("WhoAmI").ExecuteAsync(ct);
        var users = await _fixture.Client.Query<UserIdRow>()
            .Where($"isdisabled eq false and accessmode eq 0 and applicationid eq null and systemuserid ne {me!.UserId}")
            .Select("systemuserid")
            .Top(10)
            .GetListAsync(ct);

        foreach (var user in users)
        {
            try
            {
                await _fixture.Client.WithOptions(o => o.CallerSystemUserId = user.Id).Entity<Account>()
                    .Set(a => a.Name, $"Test Account Impersonation Probe {Guid.NewGuid()}")
                    .CreateAsync(ct);
                return user.Id;
            }
            catch (DataverseException)
            {
                // This user has no role that can create accounts.
            }
        }

        return null;
    }

    [DataverseEntity("systemuser", "systemusers")]
    private sealed class UserIdRow
    {
        [JsonPropertyName("systemuserid")]
        public Guid Id { get; set; }
    }

    [DataverseEntity("duplicaterule", "duplicaterules")]
    private sealed class DuplicateRuleRow
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private sealed class SystemUserRow
    {
        [JsonPropertyName("azureactivedirectoryobjectid")]
        public Guid? ObjectId { get; set; }
    }

    private sealed class CreatedByRow
    {
        [JsonPropertyName("_createdby_value")]
        public Guid? CreatedBy { get; set; }
    }
}
