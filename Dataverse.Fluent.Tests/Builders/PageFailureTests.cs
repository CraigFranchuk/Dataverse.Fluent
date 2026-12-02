using System.Net;
using System.Text;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// What a paged read does when a page after the first fails, and when the reader stops early (#113): the rows already
/// read are yielded, the failure surfaces as the <see cref="DataverseException"/> Dataverse returned, and nothing is
/// requested after it or after the reader stops.
/// </summary>
public class PageFailureTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HttpResponseMessage Json(string body)
        => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    // A failure Dataverse returns for a page: not one the client retries.
    private static HttpResponseMessage Failure()
        => new(HttpStatusCode.BadRequest)
        {
            Content = new StringContent("""{"error":{"code":"0x80040217","message":"The page failed."}}""", Encoding.UTF8, "application/json")
        };

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(params HttpResponseMessage[] responses)
    {
        var handler = new TestHttpMessageHandler();
        foreach (var response in responses)
            handler.AddResponse(_ => true, response);
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static string QueryPage(string nextLink, params string[] names)
        => $$"""{"value":[{{string.Join(",", names.Select(n => $$"""{"name":"{{n}}"}"""))}}],"@odata.nextLink":"{{nextLink}}"}""";

    [Fact]
    public async Task Query_StreamAsync_AFailureOnPageTwo_YieldsTheFirstPageThenThrows()
    {
        var (client, handler) = Create(Json(QueryPage($"{BaseUrl}/testaccounts?$skiptoken=2", "A", "B")), Failure());
        var seen = new List<string>();

        var ex = await Assert.ThrowsAsync<DataverseException>(async () =>
        {
            await foreach (var account in client.Query<TestAccount>().StreamAsync(2, Ct))
                seen.Add(account.Name);
        });

        Assert.Equal(["A", "B"], seen);
        Assert.Equal(HttpStatusCode.BadRequest, ex.StatusCode);
        Assert.Equal("0x80040217", ex.ErrorCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Query_GetAllAsync_AFailureOnPageTwo_Throws_AndReturnsNothing()
    {
        var (client, handler) = Create(Json(QueryPage($"{BaseUrl}/testaccounts?$skiptoken=2", "A", "B")), Failure());

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Query<TestAccount>().GetAllAsync(2, Ct));

        Assert.Equal("0x80040217", ex.ErrorCode);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Fetch_StreamAsync_AFailureOnPageTwo_YieldsTheFirstPageThenThrows()
    {
        var (client, handler) = Create(
            Json("""{"value":[{"name":"A"}],"@Microsoft.Dynamics.CRM.morerecords":true}"""),
            Failure());
        var seen = new List<string>();

        await Assert.ThrowsAsync<DataverseException>(async () =>
        {
            await foreach (var account in client.Fetch<TestAccount>("<fetch><entity name='account'/></fetch>").StreamAsync(Ct))
                seen.Add(account.Name);
        });

        Assert.Equal(["A"], seen);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Delta_StreamAsync_AFailureOnPageTwo_YieldsTheFirstPageThenThrows()
    {
        var (client, handler) = Create(Json(QueryPage($"{BaseUrl}/testaccounts?$skiptoken=2", "A")), Failure());
        var pages = new List<DeltaResults<TestAccount>>();

        await Assert.ThrowsAsync<DataverseException>(async () =>
        {
            await foreach (var page in client.Delta<TestAccount>().StreamAsync(1, Ct))
                pages.Add(page);
        });

        Assert.Equal("A", Assert.Single(Assert.Single(pages).Value).Name);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task Delta_StreamAsync_StoppedAfterTheFirstPage_RequestsNothingMore()
    {
        // The first page has a next link and no delta link: a reader that stops there has no delta link to keep.
        var (client, handler) = Create(Json(QueryPage($"{BaseUrl}/testaccounts?$skiptoken=2", "A")));
        var delta = client.Delta<TestAccount>();

        DeltaResults<TestAccount>? first = null;
        await foreach (var page in delta.StreamAsync(1, Ct))
        {
            first = page;
            break;
        }

        Assert.NotNull(first!.NextLink);
        Assert.Null(first.DeltaLink);
        Assert.Single(handler.Requests);
        await Assert.ThrowsAsync<InvalidOperationException>(() => delta.ExecuteAsync(Ct));   // the builder stays consumed
    }

    [Fact]
    public async Task Query_StreamAsync_StoppedAfterTheFirstRow_RequestsNothingMore()
    {
        var (client, handler) = Create(Json(QueryPage($"{BaseUrl}/testaccounts?$skiptoken=2", "A", "B")));

        await foreach (var _ in client.Query<TestAccount>().StreamAsync(2, Ct))
            break;

        Assert.Single(handler.Requests);
    }
}
