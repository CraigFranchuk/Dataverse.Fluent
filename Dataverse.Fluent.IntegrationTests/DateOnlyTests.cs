using System.Text.Json;

namespace Dataverse.Fluent.IntegrationTests;

// A DateOnly property maps a date-only behaviour column; on a user-local column, which holds a date and time, the read
// fails with an error naming the property (issue #32; see Contracts/DateColumnContractTests). Records are deleted by
// the fixture when the run ends.
[Collection("Dataverse Integration Tests")]
public class DateOnlyTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public DateOnlyTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [DataverseEntity("contact", "contacts")]
    public class Contact
    {
        public string? LastName { get; set; }

        public DateOnly? BirthDate { get; set; }
    }

    [DataverseEntity("task", "tasks")]
    public class DateOnlyTask
    {
        public string? Subject { get; set; }

        // User-local with the date-only format: a date and time underneath.
        public DateOnly? ActualStart { get; set; }
    }

    [DataverseEntity("task", "tasks")]
    public class DateTimeTask
    {
        public DateTime? ActualStart { get; set; }
    }

    [Fact]
    public async Task ADateOnlyBehaviourColumn_RoundTripsThroughDateOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        var birthDate = new DateOnly(1990, 7, 14);

        var created = await _fixture.Client.Entity<Contact>()
            .SetFrom(new Contact { LastName = $"DateOnly {Guid.NewGuid():N}"[..30], BirthDate = birthDate })
            .CreateAsync(ct);
        var contact = await _fixture.Client.Entity<Contact>(created.Id).Select(c => c.BirthDate).RetrieveAsync(ct);

        Assert.Equal(birthDate, contact!.BirthDate);
    }

    [Fact]
    public async Task AUserLocalColumn_FailsThroughDateOnly_AndReadsThroughDateTime()
    {
        var ct = TestContext.Current.CancellationToken;

        // Written as a bare date, which Dataverse stores as midnight UTC.
        var created = await _fixture.Client.Entity<DateOnlyTask>()
            .SetFrom(new DateOnlyTask { Subject = $"DateOnly {Guid.NewGuid():N}", ActualStart = new DateOnly(2026, 12, 1) })
            .CreateAsync(ct);

        var ex = await Assert.ThrowsAsync<JsonException>(() =>
            _fixture.Client.Entity<DateOnlyTask>(created.Id).Select(t => t.ActualStart).RetrieveAsync(ct));
        var task = await _fixture.Client.Entity<DateTimeTask>(created.Id).Select(t => t.ActualStart).RetrieveAsync(ct);

        Assert.StartsWith("DateOnlyTask.ActualStart is DateOnly, but Dataverse returned '2026-12-01T00:00:00Z' for 'actualstart'", ex.Message);
        Assert.Equal(new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), task!.ActualStart!.Value.ToUniversalTime());
    }
}
