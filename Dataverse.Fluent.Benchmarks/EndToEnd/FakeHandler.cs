using System.Net;
using System.Net.Http.Headers;

namespace Dataverse.Fluent.Benchmarks.EndToEnd;

/// <summary>
/// Stands in for the network: takes the request body as a socket would, and answers with a canned response. What is
/// left to measure is the library's own work to build and send a request and to read the response.
/// </summary>
internal sealed class FakeHandler(Func<HttpResponseMessage> respond) : HttpMessageHandler
{
    /// <summary>The base URL of the environment the benchmarks pretend to call.</summary>
    public const string BaseUrl = "https://bench.crm.dynamics.com/api/data/v9.2";

    /// <summary>A client whose requests are answered by <paramref name="respond"/>, called once per request.</summary>
    public static DataverseClient CreateClient(Func<HttpResponseMessage> respond)
        => new(new DataverseClientOptions { BaseUrl = BaseUrl, TokenProvider = () => Task.FromResult("bench-token") },
            new HttpClient(new FakeHandler(respond)));

    /// <summary>A 200 response with a JSON body.</summary>
    public static HttpResponseMessage Json(byte[] body)
    {
        var content = new ByteArrayContent(body);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>A 200 response with a <c>$batch</c> body.</summary>
    public static HttpResponseMessage Multipart(byte[] body, string boundary)
    {
        var content = new ByteArrayContent(body);
        content.Headers.TryAddWithoutValidation("Content-Type", $"multipart/mixed; boundary={boundary}");
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
    }

    /// <summary>The 204 response to a create, with the URL of the new record.</summary>
    public static HttpResponseMessage Created()
    {
        var response = new HttpResponseMessage(HttpStatusCode.NoContent);
        response.Headers.TryAddWithoutValidation("OData-EntityId", $"{BaseUrl}/accounts({SampleData.Id(0)})");
        return response;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        // The body is written out, so the cost of serializing the content is measured.
        if (request.Content is not null)
            await request.Content.CopyToAsync(Stream.Null, cancellationToken).ConfigureAwait(false);

        return respond();
    }
}
