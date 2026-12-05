using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests;

// IDataverseClient is the whole surface (#80): code written against it reaches an implementation that wraps another
// client for every builder, and WithOptions can keep the wrapper.
public class ClientInterfaceTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid UserObjectId = Guid.Parse("aaaaaaaa-0000-1111-2222-bbbbbbbbbbbb");

    [Fact]
    public void EveryBuilder_IsCreatedThroughTheInterface()
    {
        var wrapper = new RecordingClient(new DataverseClient(new FakeTransport()));
        IDataverseClient client = wrapper;

        // These three were extension methods that went straight to the transport, past the wrapper.
        _ = client.Action<ActionRequest>("WinOpportunity");
        _ = client.Action("new_Recalculate");
        _ = client.Bulk<TestAccount>();

        Assert.Equal(["Action<ActionRequest>", "Action", "Bulk<TestAccount>"], wrapper.Calls);
    }

    [Fact]
    public async Task WithOptions_ByDefault_SendsThroughTheWrappersTransport()
    {
        var transport = new FakeTransport();
        IDataverseClient client = new RecordingClient(new DataverseClient(transport));

        var scoped = client.WithOptions(o => o.CallerObjectId = UserObjectId);
        await scoped.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.IsType<DataverseClient>(scoped);
        Assert.Equal(UserObjectId.ToString(), Assert.Single(transport.Requests).Headers["CallerObjectId"]);
    }

    [Fact]
    public async Task WithOptions_CanBeOverridden_ToKeepTheWrapper()
    {
        var transport = new FakeTransport();
        IDataverseClient client = new WrappingClient(new DataverseClient(transport));

        var scoped = client.WithOptions(o => o.CallerObjectId = UserObjectId);
        await scoped.Bulk<TestAccount>().CreateAsync([new TestAccount { Name = "x" }], TestContext.Current.CancellationToken);

        // The Action<DataverseRequestOptions> overload calls the overridden one, so the wrapper is kept...
        var wrapper = Assert.IsType<WrappingClient>(scoped);
        Assert.Equal(["Bulk<TestAccount>"], wrapper.Calls);
        // ...and the options still reach the request.
        Assert.Equal(UserObjectId.ToString(), Assert.Single(transport.Requests).Headers["CallerObjectId"]);
    }

    [Fact]
    public async Task WithOptions_ThroughAWrapper_StartsFromTheWrappedClientsOptions()
    {
        // The wrapper forwards the scoped client's transport, so the default WithOptions(o => ...) sees its options (#81).
        var transport = new FakeTransport();
        IDataverseClient client = new RecordingClient(new DataverseClient(transport).WithOptions(o => o.CallerObjectId = UserObjectId));

        await client.WithOptions(o => o.CallerObjectId = null).Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(transport.Requests).Headers);
    }

    [Fact]
    public void WithOptions_OnAClientWithNoTransport_SaysHowToTest()
    {
        // A mock of IDataverseClient returns null for Transport; WithOptions used to build a client that failed with
        // NullReferenceException on its first request.
        IDataverseClient mock = new NoTransportClient();

        var ex = Assert.Throws<InvalidOperationException>(() => mock.WithOptions(o => o.DetectDuplicates = true));

        Assert.Contains("fake IDataverseTransport", ex.Message);
        // Options that set nothing need no transport.
        Assert.Same(mock, mock.WithOptions(_ => { }));
    }

    [Fact]
    public void WithOptions_RejectsNullArguments()
    {
        IDataverseClient client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentNullException>(() => client.WithOptions((Action<DataverseRequestOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => client.WithOptions((DataverseRequestOptions)null!));
        // The interface's default implementations check too.
        IDataverseClient wrapper = new RecordingClient(client);
        Assert.Throws<ArgumentNullException>(() => wrapper.WithOptions((Action<DataverseRequestOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => wrapper.WithOptions((DataverseRequestOptions)null!));
    }

    [Fact]
    public void TheConcreteClient_HasEveryInterfaceMember()
    {
        // A member reached only through the interface (a default implementation) cannot be called on a variable typed
        // DataverseClient, which is how most code holds it.
        var publicMethods = typeof(DataverseClient).GetMethods().Select(m => m.ToString()).ToHashSet();

        Assert.All(typeof(IDataverseClient).GetMethods(), m => Assert.Contains(m.ToString(), publicMethods));
    }

    public sealed class ActionRequest
    {
        public string? Name { get; set; }
    }

    // A client that wraps another and records the builders created through it, as an auditing wrapper would. It does
    // not override WithOptions, so it gets the default.
    private class RecordingClient(IDataverseClient inner) : IDataverseClient
    {
        public List<string> Calls { get; } = [];

        public IDataverseTransport Transport => inner.Transport;
        public QueryBuilder<T> Query<T>(string? entitySet = null) => inner.Query<T>(entitySet);
        public AggregateBuilder<T> Aggregate<T>(string? entitySet = null) => inner.Aggregate<T>(entitySet);
        public EntityBuilder<T> Entity<T>(Guid? id = null, string? entitySet = null) => inner.Entity<T>(id, entitySet);
        public BatchBuilder Batch(Guid? batchId = null) => inner.Batch(batchId);
        public AnnotationBuilder Annotation(Guid? annotationId = null) => inner.Annotation(annotationId);
        public DeltaBuilder<T> Delta<T>(string? entitySet = null) => inner.Delta<T>(entitySet);
        public ActionBuilder<TRequest, TResponse> Action<TRequest, TResponse>(string actionName) where TRequest : class => inner.Action<TRequest, TResponse>(actionName);
        public FunctionBuilder<TResponse> Function<TResponse>(string functionName) => inner.Function<TResponse>(functionName);
        public EntityFluentBuilder<T> ForEntity<T>(Guid entityId, string? entitySet = null) => inner.ForEntity<T>(entityId, entitySet);
        public FetchBuilder<T> FetchBuilder<T>(string? entityLogicalName = null, FetchXmlOptions? options = null) => inner.FetchBuilder<T>(entityLogicalName, options);
        public FetchQueryExecutor<T> Fetch<T>(string fetchXml, FetchXmlOptions? options = null) => inner.Fetch<T>(fetchXml, options);
        public DeepInsertBuilder<T> DeepInsert<T>(T parentEntity, string? entitySet = null) => inner.DeepInsert(parentEntity, entitySet);
        public AssociationBuilder Associate() => inner.Associate();

        public ActionBuilder<TRequest> Action<TRequest>(string actionName) where TRequest : class
        {
            Calls.Add($"Action<{typeof(TRequest).Name}>");
            return inner.Action<TRequest>(actionName);
        }

        public ActionBuilder Action(string actionName)
        {
            Calls.Add("Action");
            return inner.Action(actionName);
        }

        public BulkBuilder<T> Bulk<T>(string? entitySet = null, string? entityLogicalName = null) where T : class
        {
            Calls.Add($"Bulk<{typeof(T).Name}>");
            return inner.Bulk<T>(entitySet, entityLogicalName);
        }
    }

    // A wrapper that keeps itself around the client WithOptions returns.
    private sealed class WrappingClient(IDataverseClient inner) : RecordingClient(inner), IDataverseClient
    {
        private readonly IDataverseClient _inner = inner;

        IDataverseClient IDataverseClient.WithOptions(DataverseRequestOptions options) => new WrappingClient(_inner.WithOptions(options));
    }

    [Fact]
    public void Mappings_ByDefault_AreTheProcessWideMappings()
    {
        IDataverseClient wrapper = new RecordingClient(new DataverseClient(new FakeTransport()));

        Assert.Same(DataverseTypeMapping.Mappings, wrapper.Mappings);
    }

    // What a mocking library generates: every member returns its default, Transport included.
    private sealed class NoTransportClient : IDataverseClient
    {
        public IDataverseTransport Transport => null!;
        public QueryBuilder<T> Query<T>(string? entitySet = null) => null!;
        public AggregateBuilder<T> Aggregate<T>(string? entitySet = null) => null!;
        public EntityBuilder<T> Entity<T>(Guid? id = null, string? entitySet = null) => null!;
        public BatchBuilder Batch(Guid? batchId = null) => null!;
        public AnnotationBuilder Annotation(Guid? annotationId = null) => null!;
        public DeltaBuilder<T> Delta<T>(string? entitySet = null) => null!;
        public ActionBuilder<TRequest, TResponse> Action<TRequest, TResponse>(string actionName) where TRequest : class => null!;
        public FunctionBuilder<TResponse> Function<TResponse>(string functionName) => null!;
        public EntityFluentBuilder<T> ForEntity<T>(Guid entityId, string? entitySet = null) => null!;
        public FetchBuilder<T> FetchBuilder<T>(string? entityLogicalName = null, FetchXmlOptions? options = null) => null!;
        public FetchQueryExecutor<T> Fetch<T>(string fetchXml, FetchXmlOptions? options = null) => null!;
        public DeepInsertBuilder<T> DeepInsert<T>(T parentEntity, string? entitySet = null) => null!;
        public AssociationBuilder Associate() => null!;
        public ActionBuilder<TRequest> Action<TRequest>(string actionName) where TRequest : class => null!;
        public ActionBuilder Action(string actionName) => null!;
        public BulkBuilder<T> Bulk<T>(string? entitySet = null, string? entityLogicalName = null) where T : class => null!;
    }

    private sealed class FakeTransport : IDataverseTransport
    {
        public string BaseUrl => ClientInterfaceTests.BaseUrl;
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            DataverseResponse response = request.Method == HttpMethod.Get
                ? DataverseResponse.FromJson(new JsonObject { ["value"] = new JsonArray() })
                : DataverseResponse.FromJson(new JsonObject { ["Ids"] = new JsonArray(Guid.NewGuid().ToString()) });
            return Task.FromResult(response);
        }
    }
}
