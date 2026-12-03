using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Testing.Tests;

// FakeRequest.Body is the text the HTTP transport sends (#209). The fake keeps its own copy of how the transport writes
// a payload, because the client's internals are not part of its contract with the package; these tests keep the two
// in step.
public class RecordedBodyParityTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task TheBody_IsTheTextTheTransportSends()
    {
        // It escaped ' & and non-ASCII letters, which the transport writes as they are.
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();

        await fake.CreateClient().Entity<Account>().Set(a => a.Name, "O'Brien & Søn <Ltd> \"quoted\"").CreateAsync(Ct);

        var request = Assert.Single(fake.Requests);
        Assert.Contains("O'Brien & Søn <Ltd>", request.Body, StringComparison.Ordinal);
        Assert.Contains("\\\"quoted\\\"", request.Body, StringComparison.Ordinal);
        Assert.Equal(request.Payload!.ToJsonString(JsonDefaults.PayloadSerialization), request.Body);
    }

    [Fact]
    public async Task AnActionsBody_IsTheTextTheTransportSends()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("SomeAction").RespondWithNoContent();

        await fake.CreateClient().Action("SomeAction")
            .WithParameter("Text", "a'b&c é 😀")
            .WithParameter("When", new DateTimeOffset(2026, 12, 3, 10, 0, 0, TimeSpan.Zero))
            .WithParameter("Amount", 12.5m)
            .WithParameter("Ids", new[] { AccountId })
            .ExecuteAsync(Ct);

        var request = Assert.Single(fake.Requests);
        Assert.Equal(request.Payload!.ToJsonString(JsonDefaults.PayloadSerialization), request.Body);
    }

    [Theory]
    [InlineData("plain")]
    [InlineData("O'Brien & Søn")]
    [InlineData("<script>\"\\</script>")]
    [InlineData("line\nbreak\ttab")]
    [InlineData("😀 \u2028 \u0001")]
    public void ThePayloadText_MatchesTheTransports(string value)
    {
        var payload = new JsonObject
        {
            ["text"] = value,
            ["number"] = 1.5m,
            ["nested"] = new JsonObject { ["list"] = new JsonArray("a", value, null) }
        };

        Assert.Equal(
            payload.ToJsonString(JsonDefaults.PayloadSerialization),
            payload.ToJsonString(FakeDataverseTransport.PayloadText));
    }
}
