namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// <c>StreamAsync</c> on <c>QueryBuilder</c> and <c>DeltaBuilder</c> consumes the builder, checks its arguments and builds
/// the request when it is called (#109). It was an async iterator, so none of that ran until the stream was first read:
/// the builder could still be changed or run again, and a bad page size threw far from the call.
/// </summary>
public class StreamStartTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(int responses = 1)
    {
        var handler = new TestHttpMessageHandler();
        for (var i = 0; i < responses; i++)
            handler.AddJsonResponse(_ => true, new Dictionary<string, object> { ["value"] = Array.Empty<object>(), ["@odata.deltaLink"] = BaseUrl + "/testaccounts?$deltatoken=1" });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task Drain<T>(IAsyncEnumerable<T> stream)
    {
        await foreach (var _ in stream) { }
    }

    // ────────── QueryBuilder ──────────

    [Theory]
    [InlineData(0)]
    [InlineData(5001)]
    public void Query_AnOutOfRangePageSize_ThrowsWhenStreamAsyncIsCalled(int pageSize)
    {
        var (client, handler) = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => client.Query<TestAccount>().StreamAsync(pageSize, Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Query_StreamAsync_ConsumesTheBuilderWhenCalled()
    {
        var (client, handler) = Create();
        var query = client.Query<TestAccount>();

        _ = query.StreamAsync(ct: Ct);   // not read

        Assert.Throws<InvalidOperationException>(() => query.StreamAsync(ct: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => query.GetListAsync(Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Query_AChangeAfterStreamAsync_DoesNotChangeTheRequest()
    {
        var (client, handler) = Create();
        var query = client.Query<TestAccount>().Select("name");

        var stream = query.StreamAsync(pageSize: 10, Ct);
        query.Where("statecode eq 0").Select("revenue").OrderBy("name").IncludeFormattedValues().Top(1);
        await Drain(stream);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Null(request.QueryOption("$filter"));
        Assert.Null(request.QueryOption("$orderby"));
        Assert.Equal("odata.maxpagesize=10", request.Header("Prefer"));
    }

    [Fact]
    public async Task Query_ATokenPassedWithWithCancellation_IsHonoured()
    {
        var (client, handler) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Only the token given to WithCancellation is cancelled; the one passed to StreamAsync is not.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in client.Query<TestAccount>().StreamAsync(ct: CancellationToken.None).WithCancellation(cts.Token)) { }
        });

        Assert.Empty(handler.Requests);
    }

    // ────────── DeltaBuilder ──────────

    [Theory]
    [InlineData(0)]
    [InlineData(5001)]
    public void Delta_AnOutOfRangePageSize_ThrowsWhenStreamAsyncIsCalled(int pageSize)
    {
        var (client, handler) = Create();

        Assert.Throws<ArgumentOutOfRangeException>(() => client.Delta<TestAccount>().StreamAsync(pageSize, Ct));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Delta_StreamAsync_ConsumesTheBuilderWhenCalled()
    {
        var (client, handler) = Create();
        var delta = client.Delta<TestAccount>();

        _ = delta.StreamAsync(ct: Ct);   // not read

        Assert.Throws<InvalidOperationException>(() => delta.StreamAsync(ct: Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => delta.ExecuteAsync(Ct));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Delta_AChangeAfterStreamAsync_DoesNotChangeTheRequest()
    {
        var (client, handler) = Create();
        var delta = client.Delta<TestAccount>().Select("name");

        var stream = delta.StreamAsync(pageSize: 10, Ct);
        delta.Select("revenue").IncludeFormattedValues().WithHeaders(new Dictionary<string, string> { ["x-later"] = "1" });
        await Drain(stream);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Equal("odata.track-changes,odata.maxpagesize=10", request.Header("Prefer"));
        Assert.Null(request.Header("x-later"));
    }

    [Fact]
    public async Task Delta_ATokenPassedWithWithCancellation_IsHonoured()
    {
        var (client, handler) = Create();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in client.Delta<TestAccount>().StreamAsync(ct: CancellationToken.None).WithCancellation(cts.Token)) { }
        });

        Assert.Empty(handler.Requests);
    }
}
