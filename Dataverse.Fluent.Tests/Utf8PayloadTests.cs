using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Dataverse.Fluent.Tests;

/// <summary>
/// A request can hold its JSON body as the UTF-8 it was written as (#336). The HTTP transport sends those bytes as
/// they are, and anything that reads <see cref="DataverseRequest.Payload"/> still gets the JSON as a tree.
/// </summary>
public class Utf8PayloadTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private const string Json = """{"Targets":[{"@odata.type":"Microsoft.Dynamics.CRM.account","name":"Café 東京","revenue":10.50}]}""";

    private static DataverseRequest Request() => DataverseRequest.WithUtf8Payload(HttpMethod.Post, "accounts", Encoding.UTF8.GetBytes(Json));

    // Answers from a delegate, keeping the body of each request as it was sent.
    private sealed class BodyHandler(Func<int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];
        public List<string?> ContentTypes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken));
            ContentTypes.Add(request.Content?.Headers.ContentType?.ToString());
            return respond(Bodies.Count);
        }
    }

    private static DataverseHttpTransport Transport(BodyHandler handler, Func<Task<string>>? tokens = null)
        => new(new DataverseClientOptions
        {
            BaseUrl = BaseUrl,
            TokenProvider = tokens ?? (() => Task.FromResult("t")),
            Resilience = new DataverseResilienceOptions { MedianFirstRetryDelay = TimeSpan.Zero }
        }, httpClient: null, primaryHandler: handler, logger: null);

    // A transport decorator, as an application may write one.
    private sealed class Decorator(IDataverseTransport inner, Action<DataverseRequest> onSend) : IDataverseTransport
    {
        public string BaseUrl => inner.BaseUrl;
        public ILogger Logger => NullLogger.Instance;

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            onSend(request);
            return inner.SendAsync(request, ct);
        }
    }

    [Fact]
    public void ARequestCreatedFromUtf8_HasAPayload_WithoutBuildingATree()
    {
        var request = Request();

        Assert.True(request.HasPayload);
        Assert.NotNull(request.PayloadUtf8);
    }

    [Fact]
    public void ReadingThePayload_GivesTheSameJsonAsATree_AndDropsTheBytes()
    {
        var request = Request();

        var payload = request.Payload;

        Assert.NotNull(payload);
        Assert.Equal("Café 東京", (string?)payload["Targets"]![0]!["name"]);
        Assert.Same(payload, request.Payload);
        Assert.Null(request.PayloadUtf8);
        Assert.True(request.HasPayload);
    }

    [Fact]
    public void SettingThePayload_ReplacesTheBytes()
    {
        var request = Request();

        request.Payload = new JsonObject { ["name"] = "other" };

        Assert.Null(request.PayloadUtf8);
        Assert.Equal("other", (string?)request.Payload["name"]);

        request.Payload = null;
        Assert.False(request.HasPayload);
    }

    [Fact]
    public async Task TheHttpTransport_SendsTheBytesAsTheyAre()
    {
        var handler = new BodyHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var transport = Transport(handler);

        using var response = await transport.SendAsync(Request(), TestContext.Current.CancellationToken);

        // Number text included: a tree would also keep "10.50", and the bytes certainly do.
        Assert.Equal(Json, Assert.Single(handler.Bodies));
        Assert.Equal("application/json; charset=utf-8", Assert.Single(handler.ContentTypes));
    }

    [Fact]
    public async Task ARequestWithUtf8AndContent_IsRejected()
    {
        var handler = new BodyHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var transport = Transport(handler);
        var request = Request();
        request.Content = new StringContent("raw");

        await Assert.ThrowsAsync<ArgumentException>(() => transport.SendAsync(request, TestContext.Current.CancellationToken));
        Assert.Empty(handler.Bodies);
    }

    [Fact]
    public async Task TheBody_IsSentAgainAfterA401()
    {
        var handler = new BodyHandler(n => new HttpResponseMessage(n == 1 ? HttpStatusCode.Unauthorized : HttpStatusCode.NoContent));
        var issued = 0;
        using var transport = Transport(handler, () => Task.FromResult($"token-{++issued}"));

        using var response = await transport.SendAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal([Json, Json], handler.Bodies);
    }

    [Fact]
    public async Task TheBody_IsSentAgainByARetry()
    {
        var handler = new BodyHandler(n => new HttpResponseMessage(n == 1 ? HttpStatusCode.TooManyRequests : HttpStatusCode.NoContent));
        using var transport = Transport(handler);

        using var response = await transport.SendAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal([Json, Json], handler.Bodies);
    }

    [Fact]
    public async Task ADecoratorThatChangesThePayload_HasItsChangeSent()
    {
        var handler = new BodyHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var http = Transport(handler);
        var decorator = new Decorator(http, request => request.Payload!["Extra"] = true);

        using var response = await decorator.SendAsync(Request(), TestContext.Current.CancellationToken);

        var sent = JsonNode.Parse(Assert.Single(handler.Bodies))!;
        Assert.True((bool)sent["Extra"]!);
        Assert.Equal("Café 東京", (string?)sent["Targets"]![0]!["name"]);
    }

    [Fact]
    public async Task ADecoratorThatOnlyReadsThePayload_SendsTheSameJson()
    {
        var handler = new BodyHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var http = Transport(handler);
        var seen = 0;
        var decorator = new Decorator(http, request => seen = request.Payload!["Targets"]!.AsArray().Count);

        using var response = await decorator.SendAsync(Request(), TestContext.Current.CancellationToken);

        Assert.Equal(1, seen);
        Assert.Equal(Json, Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task WithOptions_PassesTheBytesOn_WithoutBuildingATree()
    {
        var handler = new BodyHandler(_ => new HttpResponseMessage(HttpStatusCode.NoContent));
        using var http = Transport(handler);
        byte[]? passedOn = null;
        var inner = new Decorator(http, request => passedOn = request.PayloadUtf8);
        var scoped = RequestOptionsTransport.WithOptions(inner, new DataverseRequestOptions { BypassPowerAutomateFlows = true });
        var request = Request();
        var bytes = request.PayloadUtf8;

        using var response = await scoped.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Same(bytes, passedOn);
        Assert.Equal(Json, Assert.Single(handler.Bodies));
    }

    [Fact]
    public async Task ABulkCreate_SendsEachChunkAsUtf8()
    {
        var handler = new BodyHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($$"""{"Ids":["{{Guid.NewGuid()}}","{{Guid.NewGuid()}}"]}""", Encoding.UTF8, "application/json")
        });
        using var http = Transport(handler);
        var held = new List<bool>();
        using var client = new DataverseClient(new Decorator(http, request => held.Add(request.PayloadUtf8 is not null)));

        var result = await client.Bulk<TestAccount>().ChunkSize(2)
            .CreateAsync([new TestAccount { Name = "a" }, new TestAccount { Name = "b" }, new TestAccount { Name = "c" }, new TestAccount { Name = "d" }],
                TestContext.Current.CancellationToken);

        Assert.True(result.AllSucceeded);
        Assert.Equal([true, true], held);
        Assert.Equal(2, handler.Bodies.Count);
        Assert.All(handler.Bodies, body => Assert.Equal(2, JsonNode.Parse(body)!["Targets"]!.AsArray().Count));
    }
}
