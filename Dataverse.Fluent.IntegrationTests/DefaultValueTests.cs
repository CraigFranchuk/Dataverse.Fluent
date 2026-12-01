namespace Dataverse.Fluent.IntegrationTests;

// A model with a non-nullable Guid key and no read-only marker, created with SetFrom (issue #31). Dataverse rejects an
// empty Guid key (Contracts/DefaultValueContractTests), so the unset key must be left out. Records are deleted by the
// fixture when the run ends.
[Collection("Dataverse Integration Tests")]
public class DefaultValueTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public DefaultValueTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [DataverseEntity("account", "accounts")]
    public class PlainAccount
    {
        public Guid AccountId { get; set; }

        public string? Name { get; set; }
    }

    [DataverseEntity("task", "tasks")]
    public class PlainTask
    {
        public Guid ActivityId { get; set; }

        public string? Subject { get; set; }

        public DateTime ScheduledEnd { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    public class PlainContact
    {
        public Guid ContactId { get; set; }

        public string? LastName { get; set; }

        public DateOnly BirthDate { get; set; }
    }

    // Dataverse rejects a date before 1753-01-01, so an unset DateTime or DateOnly must be left out.
    [Fact]
    public async Task SetFrom_ANewRecordWithUnsetDates_IsCreated()
    {
        var ct = TestContext.Current.CancellationToken;

        var task = await _fixture.Client.Entity<PlainTask>().SetFrom(new PlainTask { Subject = $"Defaults dates {Guid.NewGuid():N}" }).CreateAsync(ct);
        var contact = await _fixture.Client.Entity<PlainContact>().SetFrom(new PlainContact { LastName = $"Defaults {Guid.NewGuid():N}"[..30] }).CreateAsync(ct);

        Assert.NotEqual(Guid.Empty, task.Id!.Value);
        Assert.NotEqual(Guid.Empty, contact.Id!.Value);
    }

    [Fact]
    public async Task SetFrom_ANewRecordWithAnUnsetGuidKey_IsCreated()
    {
        var ct = TestContext.Current.CancellationToken;
        var name = $"Defaults key {Guid.NewGuid():N}";

        var created = await _fixture.Client.Entity<PlainAccount>().SetFrom(new PlainAccount { Name = name }).CreateAsync(ct);
        var account = await _fixture.Client.Entity<PlainAccount>(created.Id).RetrieveAsync(ct);

        Assert.Equal(created.Id, account!.AccountId);
        Assert.Equal(name, account.Name);
    }
}
