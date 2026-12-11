using System.Net;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests;

/// <summary>
/// <c>RetrieveOrDefaultAsync</c> and <c>RetrieveWithMetadataOrDefaultAsync</c> (#378): null for the 404 that says the
/// record does not exist (<see cref="DataverseException.IsRecordNotFound"/>), by ID or by alternate key; every other
/// failure throws as the retrieve does.
/// </summary>
public class RetrieveOrDefaultTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid Id = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private static DataverseClient Client(StubHandler primary)
        => new(new DataverseClientOptions
        {
            BaseUrl = BaseUrl,
            TokenProvider = () => Task.FromResult("t"),
            Resilience = new DataverseResilienceOptions
            {
                MaxRetryAttempts = 2,
                MedianFirstRetryDelay = TimeSpan.Zero,
                AttemptTimeout = TimeSpan.FromSeconds(10),
                TotalRequestTimeout = TimeSpan.FromSeconds(30)
            }
        }, httpClient: null, primaryHandler: primary, logger: null);

    private static HttpResponseMessage Error(HttpStatusCode status, string? code)
        => code is null
            ? new HttpResponseMessage(status)
            : StubHandler.Json($"{{\"error\":{{\"code\":\"{code}\",\"message\":\"m\"}}}}", status);

    private static HttpResponseMessage Record()
        => StubHandler.Json($"{{\"@odata.etag\":\"W/\\\"7\\\"\",\"accountid\":\"{Id}\",\"name\":\"Contoso\"}}");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ────────── RetrieveOrDefaultAsync ──────────

    [Fact]
    public async Task ARecordThatExists_IsReturned()
    {
        var primary = new StubHandler((_, _) => Record());
        using var client = Client(primary);

        var account = await client.Entity<TestAccount>(Id).RetrieveOrDefaultAsync(Ct);

        Assert.NotNull(account);
        Assert.Equal("Contoso", account.Name);
        var request = Assert.Single(primary.Requests);
        Assert.Equal(HttpMethod.Get, request.Method);
        Assert.Equal($"{BaseUrl}/testaccounts({Id})", request.RequestUri!.ToString());
    }

    [Theory]
    [InlineData("0x80040217")] // an ID that matches no record
    [InlineData("0x80060891")] // an alternate key that matches none
    public async Task ARecordThatDoesNotExist_IsNull(string code)
    {
        var primary = new StubHandler((_, _) => Error(HttpStatusCode.NotFound, code));
        using var client = Client(primary);

        var byId = await client.Entity<TestAccount>(Id).RetrieveOrDefaultAsync(Ct);
        var byKey = await client.Entity<TestAccount>().UsingAlternateKey(x => x.AccountNumber, "A-1").RetrieveOrDefaultAsync(Ct);

        Assert.Null(byId);
        Assert.Null(byKey);
        Assert.Equal(2, primary.Requests.Count); // a 404 is not retried
    }

    [Fact]
    public async Task ARecordThatDoesNotExist_WithAnExpand_IsNull()
    {
        // An expand reads the record through a different path (the one that checks the expanded collections).
        var primary = new StubHandler((_, _) => Error(HttpStatusCode.NotFound, "0x80040217"));
        using var client = Client(primary);

        var account = await client.Entity<TestAccount>(Id).Expand("contact_customer_accounts").RetrieveOrDefaultAsync(Ct);

        Assert.Null(account);
        Assert.Contains("$expand=", Assert.Single(primary.Requests).RequestUri!.ToString());
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "0x80060888")] // an entity set that does not exist: a mistake in the request
    [InlineData(HttpStatusCode.NotFound, null)]         // a 404 that says nothing
    [InlineData(HttpStatusCode.Forbidden, "0x80040220")]
    [InlineData(HttpStatusCode.BadRequest, "0x80060888")]
    [InlineData(HttpStatusCode.Forbidden, "0x80040217")] // the code alone does not make it a missing record
    [InlineData(HttpStatusCode.InternalServerError, null)]
    public async Task AnyOtherFailure_Throws(HttpStatusCode status, string? code)
    {
        var primary = new StubHandler((_, _) => Error(status, code));
        using var client = Client(primary);

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).RetrieveOrDefaultAsync(Ct));

        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task ARetrieveOrDefault_WithNoIdOrKey_Throws_RatherThanReturnNull()
    {
        var primary = new StubHandler((_, _) => Record());
        using var client = Client(primary);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Entity<TestAccount>().RetrieveOrDefaultAsync(Ct));

        Assert.Empty(primary.Requests);
    }

    [Fact]
    public async Task ARetrieveOrDefault_ConsumesTheBuilder_LikeARetrieve()
    {
        var primary = new StubHandler((_, _) => Error(HttpStatusCode.NotFound, "0x80040217"));
        using var client = Client(primary);
        var builder = client.Entity<TestAccount>(Id);

        Assert.Null(await builder.RetrieveOrDefaultAsync(Ct));

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => builder.RetrieveOrDefaultAsync(Ct));
        Assert.Contains("already been executed", ex.Message);
        Assert.Single(primary.Requests);
    }

    [Fact]
    public async Task ACancelledRetrieveOrDefault_Throws()
    {
        var primary = new StubHandler((_, _) => Record());
        using var client = Client(primary);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.Entity<TestAccount>(Id).RetrieveOrDefaultAsync(cts.Token));
    }

    // ────────── RetrieveWithMetadataOrDefaultAsync ──────────

    [Fact]
    public async Task WithMetadata_ARecordThatExists_IsReturnedWithItsETag()
    {
        var primary = new StubHandler((_, _) => Record());
        using var client = Client(primary);

        var result = await client.Entity<TestAccount>(Id).RetrieveWithMetadataOrDefaultAsync(Ct);

        Assert.NotNull(result);
        Assert.Equal("Contoso", result.Entity!.Name);
        Assert.Equal("W/\"7\"", result.ETag);
    }

    [Theory]
    [InlineData("0x80040217")]
    [InlineData("0x80060891")]
    public async Task WithMetadata_ARecordThatDoesNotExist_IsNull(string code)
    {
        var primary = new StubHandler((_, _) => Error(HttpStatusCode.NotFound, code));
        using var client = Client(primary);

        Assert.Null(await client.Entity<TestAccount>(Id).RetrieveWithMetadataOrDefaultAsync(Ct));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, "0x80060888")]
    [InlineData(HttpStatusCode.Forbidden, "0x80040220")]
    [InlineData(HttpStatusCode.InternalServerError, null)]
    public async Task WithMetadata_AnyOtherFailure_Throws(HttpStatusCode status, string? code)
    {
        var primary = new StubHandler((_, _) => Error(status, code));
        using var client = Client(primary);

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).RetrieveWithMetadataOrDefaultAsync(Ct));

        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task WithMetadata_WithNoIdOrKey_Throws_RatherThanReturnNull()
    {
        var primary = new StubHandler((_, _) => Record());
        using var client = Client(primary);

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Entity<TestAccount>().RetrieveWithMetadataOrDefaultAsync(Ct));
    }

    // ────────── On the read builder, after Select ──────────

    [Fact]
    public async Task OnTheReadBuilder_AfterSelect_ARecordThatDoesNotExist_IsNull()
    {
        var primary = new StubHandler((_, _) => Error(HttpStatusCode.NotFound, "0x80040217"));
        using var client = Client(primary);

        var account = await client.Entity<TestAccount>(Id).Select(x => new { x.Name }).RetrieveOrDefaultAsync(Ct);

        Assert.Null(account);
        Assert.Contains("$select=name", Assert.Single(primary.Requests).RequestUri!.ToString());
    }
}
