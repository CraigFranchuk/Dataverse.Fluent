using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests a write that addresses the record an earlier operation of the changeset creates (#368).
/// </summary>
public class BatchReferenceTargetTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid Id1 = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private readonly TestHttpMessageHandler _handler = new();
    private readonly DataverseClient _client;

    public BatchReferenceTargetTests()
    {
        _client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(_handler));
        _handler.AddResponse(
            _ => true,
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed") });
    }

    // A reference to the first operation of a batch, and the batch it belongs to.
    private (BatchBuilder Batch, BatchReference Reference) BatchWithCreate()
    {
        var batch = _client.Batch().Add(_client.Entity<TestAccount>().Set(a => a.Name, "New").ToCreateRequest(), out var reference);
        return (batch, reference);
    }

    private async Task<string> SendAsync(BatchBuilder batch)
    {
        await batch.ExecuteAsync(TestContext.Current.CancellationToken);
        return Assert.Single(_handler.Requests).Body!;
    }

    // ────────── Requests ──────────

    [Fact]
    public void ToUpdateRequest_WithReference_AddressesTheReference()
    {
        var (_, created) = BatchWithCreate();

        var request = _client.Entity<TestAccount>().WithReference(created).Set(a => a.StateCode, 1).ToUpdateRequest();

        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal("$1", request.Url);
        Assert.Equal("*", request.Headers["If-Match"]);
        Assert.Equal("{\"statecode\":1}", request.Payload!.ToJsonString());
    }

    [Fact]
    public void WithReference_IsOnTheWriteStageToo_AndKeepsTheRepresentationSelect()
    {
        var (_, created) = BatchWithCreate();

        var request = _client.Entity<TestAccount>()
            .Set(a => a.StateCode, 1)
            .WithReference(created)
            .ReturnRepresentation(a => a.Name)
            .ToUpdateRequest();

        Assert.Equal("$1?$select=name", request.Url);
    }

    [Fact]
    public void ToUpsertRequest_AndToDeleteRequest_WithReference_AddressTheReference()
    {
        var (_, created) = BatchWithCreate();

        var upsert = _client.Entity<TestAccount>().WithReference(created).Set(a => a.StateCode, 1).ToUpsertRequest();
        var delete = _client.Entity<TestAccount>().WithReference(created).ToDeleteRequest();

        Assert.Equal((HttpMethod.Patch, "$1"), (upsert.Method, upsert.Url));
        Assert.False(upsert.Headers.ContainsKey("If-Match"));
        Assert.Equal((HttpMethod.Delete, "$1"), (delete.Method, delete.Url));
    }

    [Fact]
    public void WithReference_OfAReferenceNoBatchReturned_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => _client.Entity<TestAccount>().WithReference(default));

        Assert.Equal("reference", ex.ParamName);
    }

    [Fact]
    public void WithReference_TogetherWithAnIdOrAnAlternateKey_Throws()
    {
        var (_, created) = BatchWithCreate();

        Assert.Throws<InvalidOperationException>(
            () => _client.Entity<TestAccount>(Id1).WithReference(created).Set(a => a.StateCode, 1).ToUpdateRequest());
        Assert.Throws<InvalidOperationException>(
            () => _client.Entity<TestAccount>().UsingAlternateKey(a => a.AccountNumber, "A-1").WithReference(created).ToDeleteRequest());
    }

    [Fact]
    public void ToCreateRequest_WithReference_Throws()
    {
        var (_, created) = BatchWithCreate();

        var ex = Assert.Throws<InvalidOperationException>(
            () => _client.Entity<TestAccount>().WithReference(created).Set(a => a.Name, "x").ToCreateRequest());

        Assert.Contains("ToUpdateRequest()", ex.Message);
    }

    // ────────── Sent on its own ──────────

    [Fact]
    public async Task ABuilderAddressedByReference_ThrowsWhenSentDirectly_AndStaysUsable()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, created) = BatchWithCreate();
        EntityWriteBuilder<TestAccount> Write() => _client.Entity<TestAccount>().WithReference(created).Set(a => a.StateCode, 1);

        var update = Write();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => update.UpdateAsync(ct));
        Assert.Contains("$1", ex.Message);
        Assert.Contains("ToUpdateRequest()", ex.Message);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Write().UpsertAsync(ct: ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Write().CreateAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<TestAccount>().WithReference(created).DeleteAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<TestAccount>().WithReference(created).DeleteAsync("W/\"1\"", ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => _client.Entity<TestAccount>().WithReference(created).RetrieveAsync(ct));
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => _client.Entity<TestAccount>().WithReference(created).Select(a => a.Name).RetrieveWithMetadataAsync(ct));

        Assert.Empty(_handler.Requests);
        Assert.Equal("$1", update.ToUpdateRequest().Url);
    }

    // ────────── In a batch ──────────

    [Fact]
    public async Task AnUpdateAtAReference_IsWrittenInTheCreatesChangeset()
    {
        var (batch, created) = BatchWithCreate();
        batch.Add(_client.Entity<TestAccount>().WithReference(created).Set(a => a.StateCode, 1).ToUpdateRequest());

        var body = await SendAsync(batch);

        Assert.Single(System.Text.RegularExpressions.Regex.Matches(body, "Content-Type: multipart/mixed; boundary=\"?changeset_"));
        var create = body.IndexOf($"POST {BaseUrl}/testaccounts HTTP/1.1\r\n", StringComparison.Ordinal);
        var update = body.IndexOf($"PATCH {BaseUrl}/$1 HTTP/1.1\r\n", StringComparison.Ordinal);
        Assert.True(create >= 0 && update > create, body);
        Assert.Contains("If-Match: *\r\n", body[update..]);
        Assert.Contains("{\"statecode\":1}", body[update..]);
    }

    [Fact]
    public async Task ARawRequest_CanWriteToACollectionOfTheReferencedRecord()
    {
        var (batch, created) = BatchWithCreate();
        batch.Add(new DataverseRequest(HttpMethod.Post, $"{created}/contact_customer_accounts")
        {
            Payload = new JsonObject { ["lastname"] = "Child" }
        });

        var body = await SendAsync(batch);

        Assert.Contains($"POST {BaseUrl}/$1/contact_customer_accounts HTTP/1.1\r\n", body);
    }

    [Fact]
    public void Add_OfARequestAtAReferenceOutsideTheCurrentChangeset_Throws()
    {
        DataverseRequest Update(BatchReference reference)
            => _client.Entity<TestAccount>().WithReference(reference).Set(a => a.StateCode, 1).ToUpdateRequest();

        // A new changeset between the two.
        var (afterNewChangeset, first) = BatchWithCreate();
        afterNewChangeset.NewChangeset();
        var ex = Assert.Throws<ArgumentException>(() => afterNewChangeset.Add(Update(first)));
        Assert.Equal("request", ex.ParamName);
        Assert.Contains("$1", ex.Message);
        Assert.Contains("current changeset", ex.Message);

        // A GET between the two closes the changeset.
        var (afterGet, second) = BatchWithCreate();
        afterGet.AddGet("WhoAmI");
        Assert.Throws<ArgumentException>(() => afterGet.Add(Update(second)));

        // No operation with that Content-ID yet, and a GET as the operation referred to.
        Assert.Throws<ArgumentException>(() => _client.Batch().Add(Update(first)));
        var afterOnlyAGet = _client.Batch().Add(new DataverseRequest(HttpMethod.Get, "WhoAmI"), out var get);
        Assert.Throws<ArgumentException>(() => afterOnlyAGet.Add(Update(get)));
    }

    [Fact]
    public void Add_OfAGetAtAReference_Throws()
    {
        var (batch, created) = BatchWithCreate();

        var ex = Assert.Throws<ArgumentException>(() => batch.Add(new DataverseRequest(HttpMethod.Get, $"{created}?$select=name")));

        Assert.Contains("GET", ex.Message);
    }

    [Theory]
    [InlineData("$metadata")]
    [InlineData("$1x")]
    [InlineData("$")]
    [InlineData("accounts?$top=1")]
    public void Add_OfAUrlThatOnlyLooksLikeAReference_IsNotChecked(string url)
        => _client.Batch().Add(new DataverseRequest(HttpMethod.Post, url) { Payload = new JsonObject() });
}
