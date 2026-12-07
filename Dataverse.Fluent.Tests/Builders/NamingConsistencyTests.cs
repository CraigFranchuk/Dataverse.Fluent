using System.Net;
using System.Reflection;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// URL building ($select/$filter) and JSON payloads must agree on property names; Dataverse property
/// names are case-sensitive, so a mismatch makes writes fail and reads silently lose values.
/// </summary>
public class NamingConsistencyTests
{
    [EntitySet("plains")]
    private class PlainEntity
    {
        public string? FullName { get; set; }
    }

    // A class that cannot be edited, as from another generator: no library attribute. [JsonPropertyName] names a
    // column whose name is not the property's, and the entity set is passed to the call.
    private class GeneratedEntity
    {
        [System.Text.Json.Serialization.JsonPropertyName("new_generatedid")]
        public Guid Id { get; set; }

        public string? Title { get; set; }
    }

    // Action/function payload types are not entity types and keep default (PascalCase) naming.
    private class ActionRequest
    {
        public string? Target { get; set; }
    }

    private static (DataverseClient Client, List<(string Url, string Body)> Requests) CreateClient(params object[] responses)
    {
        var handler = new TestHttpMessageHandler();
        var requests = new List<(string, string)>();
        foreach (var response in responses)
        {
            handler.AddJsonResponse(req =>
            {
                requests.Add((req.DecodedUrl(), req.Content?.ReadAsStringAsync().GetAwaiter().GetResult() ?? string.Empty));
                return true;
            }, response);
        }

        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));
        return (client, requests);
    }

    [Fact]
    public async Task EntityWithoutAttributes_UsesLowercaseNamesInUrlAndPayload()
    {
        var (client, requests) = CreateClient(new { value = Array.Empty<object>() }, new { });

        await client.Query<PlainEntity>().Select(p => p.FullName).GetListAsync(TestContext.Current.CancellationToken);
        await client.Entity<PlainEntity>().SetFrom(new PlainEntity { FullName = "x" }).CreateAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith("plains?$select=fullname", requests[0].Url);
        Assert.Equal("{\"fullname\":\"x\"}", requests[1].Body);
    }

    [Fact]
    public async Task AClassWithNoTableAttribute_IsReadAndWritten_WithTheEntitySetPassedToTheCall()
    {
        var id = Guid.NewGuid();
        var (client, requests) = CreateClient(
            new { value = new[] { new Dictionary<string, object> { ["new_generatedid"] = id, ["title"] = "read" } } },
            new { });

        var read = await client.Query<GeneratedEntity>("new_generateds").Select(g => new { g.Id, g.Title }).GetListAsync(TestContext.Current.CancellationToken);
        await client.Entity<GeneratedEntity>(entitySet: "new_generateds").SetFrom(new GeneratedEntity { Id = id, Title = "t" }).CreateAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith("new_generateds?$select=new_generatedid,title", requests[0].Url);
        Assert.Equal(id, read[0].Id);
        Assert.Equal("read", read[0].Title);
        Assert.Equal($"{{\"new_generatedid\":\"{id}\",\"title\":\"t\"}}", requests[1].Body);
    }

    [Fact]
    public void AClassWithNoTableAttribute_NeedsTheEntitySet()
    {
        var (client, _) = CreateClient();

        var ex = Assert.Throws<InvalidOperationException>(() => client.Query<GeneratedEntity>());

        Assert.Contains("[EntitySet(", ex.Message);
        Assert.Contains("pass the entity set name explicitly", ex.Message);
        Assert.DoesNotContain("Resolver", ex.Message);
    }

    [Fact]
    public async Task ActionRequest_KeepsPascalCaseParameterNames()
    {
        var (client, requests) = CreateClient(new { });

        await client.Action<ActionRequest, object>("DoSomething").WithRequest(new ActionRequest { Target = "x" }).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("{\"Target\":\"x\"}", requests[0].Body);
    }
}
