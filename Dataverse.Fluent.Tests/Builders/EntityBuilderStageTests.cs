using System.Net;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// Tests the typed stages of <see cref="EntityBuilder{T}"/>: reads continue on <see cref="EntityReadBuilder{T}"/>,
/// writes on <see cref="EntityWriteBuilder{T}"/>, and neither stage offers the other's options or terminals.
/// </summary>
public class EntityBuilderStageTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static (DataverseClient Client, TestHttpMessageHandler Handler) CreateClient(HttpStatusCode status = HttpStatusCode.NoContent)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(status) { Content = new StringContent(status == HttpStatusCode.NoContent ? "" : "{}") });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    private static string[] PublicMethodNames<TBuilder>() =>
        typeof(TBuilder).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.DeclaredOnly)
            .Select(m => m.Name)
            .Distinct()
            .ToArray();

    [Theory]
    [InlineData("Set")]
    [InlineData("SetFrom")]
    [InlineData("SetFromExcept")]
    [InlineData("SetLookup")]
    [InlineData("WithETag")]
    [InlineData("ReturnRepresentation")]
    [InlineData("ReturnMinimal")]
    [InlineData("CreateAsync")]
    [InlineData("UpdateAsync")]
    [InlineData("UpsertAsync")]
    [InlineData("DeleteAsync")]
    public void ReadStage_HasNoWriteMembers(string member)
    {
        Assert.DoesNotContain(member, PublicMethodNames<EntityReadBuilder<TestAccount>>());
    }

    [Theory]
    [InlineData("Select")]
    [InlineData("SelectAll")]
    [InlineData("Expand")]
    [InlineData("IncludeFormattedValues")]
    [InlineData("RetrieveAsync")]
    [InlineData("RetrieveWithMetadataAsync")]
    [InlineData("DeleteAsync")]
    public void WriteStage_HasNoReadMembers(string member)
    {
        Assert.DoesNotContain(member, PublicMethodNames<EntityWriteBuilder<TestAccount>>());
    }

    [Fact]
    public async Task Root_ReadCallsWithDiscardedResults_StillApplyToRetrieve()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK);

        var entity = client.Entity<TestAccount>(AccountId);
        entity.Select("name");
        entity.Expand("primarycontactid");
        await entity.RetrieveAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Equal("primarycontactid", request.QueryOption("$expand"));
    }

    [Fact]
    public async Task Root_WriteCallsWithDiscardedResults_StillApplyToTheWrite()
    {
        var (client, handler) = CreateClient();

        var entity = client.Entity<TestAccount>(AccountId);
        entity.Set("name", "Contoso");
        await entity.Set("revenue", 10m).UpdateAsync(TestContext.Current.CancellationToken);

        var json = Assert.Single(handler.Requests).Json;
        Assert.Equal("Contoso", json.GetProperty("name").GetString());
        Assert.Equal(10m, json.GetProperty("revenue").GetDecimal());
    }

    [Fact]
    public async Task Target_CanBeSetAfterEnteringTheReadStage()
    {
        var (client, handler) = CreateClient(HttpStatusCode.OK);

        await client.Entity<TestAccount>()
            .Select(a => a.Name)
            .UsingAlternateKey(a => a.AccountNumber, "ACC-001")
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"{BaseUrl}/testaccounts(accountnumber='ACC-001')?$select=name", Assert.Single(handler.Requests).DecodedUrl);
    }

    [Fact]
    public async Task Target_CanBeSetAfterEnteringTheWriteStage()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestAccount>()
            .Set(a => a.Name, "Contoso")
            .WithId(AccountId)
            .UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal($"{BaseUrl}/testaccounts({AccountId})", request.DecodedUrl);
    }

    [Fact]
    public async Task CreateAsync_WithAlternateKey_Throws_AndSendsNoRequest()
    {
        var (client, handler) = CreateClient();

        var write = client.Entity<TestAccount>()
            .UsingAlternateKey("accountnumber", "ACC-001")
            .Set("name", "Contoso");

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => write.CreateAsync(TestContext.Current.CancellationToken));
        Assert.Contains("UpsertAsync", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DeleteAsync_WithoutTarget_Throws()
    {
        var (client, handler) = CreateClient();

        await Assert.ThrowsAsync<InvalidOperationException>(() => client.Entity<TestAccount>().DeleteAsync(TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    // ────────── Conditional delete (#141) ──────────

    [Fact]
    public async Task DeleteAsync_WithAnETag_SendsItAsIfMatch()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestAccount>(AccountId).DeleteAsync("W/\"7\"", TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"{BaseUrl}/testaccounts({AccountId})", request.DecodedUrl);
        Assert.Equal("W/\"7\"", request.Header("If-Match"));
    }

    [Fact]
    public async Task DeleteAsync_WithoutAnETag_SendsNoIfMatch()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestAccount>(AccountId).DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(handler.Requests).Header("If-Match"));
    }

    [Fact]
    public async Task DeleteAsync_WithAnETag_KeepsThePreferValues()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestAccount>(AccountId).WithPrefer("odata.track-changes").DeleteAsync("W/\"7\"", TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("odata.track-changes", request.Header("Prefer"));
        Assert.Equal("W/\"7\"", request.Header("If-Match"));
    }

    [Fact]
    public async Task DeleteAsync_WithAnETag_ByAlternateKey_SendsItAsIfMatch()
    {
        var (client, handler) = CreateClient();

        await client.Entity<TestAccount>().UsingAlternateKey("accountnumber", "A-1").DeleteAsync("W/\"7\"", TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"{BaseUrl}/testaccounts(accountnumber='A-1')", request.DecodedUrl);
        Assert.Equal("W/\"7\"", request.Header("If-Match"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task DeleteAsync_WithABlankETag_Throws_AndLeavesTheBuilderUsable(string? etag)
    {
        // A blank ETag would make the delete unconditional, which the caller did not ask for.
        var (client, handler) = CreateClient();
        var entity = client.Entity<TestAccount>(AccountId);

        await Assert.ThrowsAnyAsync<ArgumentException>(() => entity.DeleteAsync(etag!, TestContext.Current.CancellationToken));
        Assert.ThrowsAny<ArgumentException>(() => entity.ToDeleteRequest(etag!));
        Assert.Empty(handler.Requests);

        await entity.DeleteAsync("W/\"7\"", TestContext.Current.CancellationToken);
        Assert.Single(handler.Requests);
    }

    [Fact]
    public void ToDeleteRequest_WithAnETag_CarriesItAsIfMatch()
    {
        var (client, _) = CreateClient();

        var conditional = client.Entity<TestAccount>(AccountId).ToDeleteRequest("W/\"7\"");
        var unconditional = client.Entity<TestAccount>(AccountId).ToDeleteRequest();

        Assert.Equal(HttpMethod.Delete, conditional.Method);
        Assert.Equal("W/\"7\"", conditional.Headers["If-Match"]);
        Assert.Empty(unconditional.Headers);
    }

    [Fact]
    public async Task ToDeleteRequest_WithAnETag_KeepsItInABatch()
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("--batch_response\r\n", System.Text.Encoding.UTF8, "multipart/mixed")
        });
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));

        await client.Batch().Add(client.Entity<TestAccount>(AccountId).ToDeleteRequest("W/\"7\"")).ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(handler.Requests).Body!;
        Assert.Contains($"DELETE {BaseUrl}/testaccounts({AccountId}) HTTP/1.1", body);
        Assert.Contains("If-Match: W/\"7\"\r\n", body);
    }
}
