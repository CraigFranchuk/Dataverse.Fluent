using System.Net;
using System.Text;
using Dataverse.Fluent.Models;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.Tests;

/// <summary>
/// A delete leaves the record gone (#349): a record that is already gone is a success, and a delete that fails with a
/// transient error is sent again. Only the 404 that says the record does not exist counts (by ID or by alternate key),
/// and only for the delete of a record.
/// </summary>
public class IdempotentDeleteTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private const string DoesNotExist = "0x80040217";
    private const string KeyMatchesNoRecord = "0x80060891";
    private const string KeyMatchesNoRecordMessage = "A record with the specified key values does not exist in account entity";
    private static readonly Guid Id = Guid.Parse("00000000-0000-0000-0000-000000000001");

    private static DataverseClient Client(StubHandler primary, ILogger? logger = null)
        => new(new DataverseClientOptions
        {
            BaseUrl = BaseUrl,
            TokenProvider = () => Task.FromResult("t"),
            Resilience = new DataverseResilienceOptions
            {
                MaxRetryAttempts = 3,
                MedianFirstRetryDelay = TimeSpan.Zero,
                AttemptTimeout = TimeSpan.FromSeconds(10),
                TotalRequestTimeout = TimeSpan.FromSeconds(30)
            }
        }, httpClient: null, primaryHandler: primary, logger: logger);

    // The body of a Dataverse error.
    private static string ErrorJson(string code, string message)
        => new System.Text.Json.Nodes.JsonObject
        {
            ["error"] = new System.Text.Json.Nodes.JsonObject { ["code"] = code, ["message"] = message }
        }.ToJsonString();

    private static HttpResponseMessage NoContent() => new(HttpStatusCode.NoContent);

    private static HttpResponseMessage NotFound(string? code = DoesNotExist, string message = "account With Id = 1 Does Not Exist")
        => code is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : StubHandler.Json(ErrorJson(code, message), HttpStatusCode.NotFound);

    // ────────── A record already gone ──────────

    [Fact]
    public async Task ADelete_OfARecordAlreadyGone_Completes()
    {
        var primary = new StubHandler((_, _) => NotFound());
        using var client = Client(primary);

        await client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(primary.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
    }

    [Fact]
    public async Task AConditionalDelete_OfARecordAlreadyGone_Completes()
    {
        var primary = new StubHandler((_, _) => NotFound());
        using var client = Client(primary);

        await client.Entity<TestAccount>(Id).DeleteAsync("W/\"1\"", TestContext.Current.CancellationToken);

        Assert.Equal("W/\"1\"", Assert.Single(primary.Requests).Headers.IfMatch.ToString());
    }

    [Fact]
    public async Task ADeleteByAlternateKey_OfARecordAlreadyGone_Completes()
    {
        // An alternate key that matches no record has its own code (checked 2026-12-06, DeleteContractTests).
        var primary = new StubHandler((_, _) => NotFound(KeyMatchesNoRecord, KeyMatchesNoRecordMessage));
        using var client = Client(primary);

        await client.Entity<TestAccount>().UsingAlternateKey(x => x.AccountNumber, "A-1").DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Single(primary.Requests);
    }

    [Fact]
    public async Task AnAnnotationDelete_OfOneAlreadyGone_Completes()
    {
        var primary = new StubHandler((_, _) => NotFound(message: "annotation With Id = 1 Does Not Exist"));
        using var client = Client(primary);

        await client.Annotation().WithId(Id).DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"{BaseUrl}/annotations({Id})", Assert.Single(primary.Requests).RequestUri!.ToString());
    }

    [Fact]
    public async Task ADelete_OfARecordAlreadyGone_IsLogged()
    {
        var logger = new TestLogger<DataverseClient>();
        using var client = Client(new StubHandler((_, _) => NotFound()), logger);

        await client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken);

        var entry = Assert.Single(logger.Entries, e => e.Level == LogLevel.Information);
        Assert.Equal($"Dataverse delete: testaccounts({Id}) does not exist, so there was nothing to delete", entry.Message);
    }

    [Fact]
    public async Task ADeleteSentInsideABatch_OfARecordAlreadyGone_Completes()
    {
        // A key holding & is sent inside $batch (see RequestSender), and its 404 comes back in the part.
        var body = "--batchresponse_1\r\nContent-Type: multipart/mixed; boundary=changesetresponse_2\r\n\r\n"
                   + "--changesetresponse_2\r\nContent-Type: application/http\r\nContent-ID: 1\r\n\r\n"
                   + "HTTP/1.1 404 Not Found\r\nContent-Type: application/json; odata.metadata=minimal\r\n\r\n"
                   + ErrorJson(KeyMatchesNoRecord, KeyMatchesNoRecordMessage) + "\r\n"
                   + "--changesetresponse_2--\r\n--batchresponse_1--\r\n";
        var primary = new StubHandler((_, _) =>
        {
            var content = new StringContent(body, Encoding.UTF8);
            content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/mixed; boundary=batchresponse_1");
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = content };
        });
        using var client = Client(primary);

        await client.Entity<TestAccount>().UsingAlternateKey(x => x.AccountNumber, "a&b").DeleteAsync(TestContext.Current.CancellationToken);

        Assert.EndsWith("/$batch", Assert.Single(primary.Requests).RequestUri!.AbsolutePath);
    }

    // ────────── Any other 404 is still an error ──────────

    [Theory]
    // 0x80060888 is what a DELETE to an entity set that does not exist gets (checked 2026-12-06, DeleteContractTests).
    [InlineData("0x80060888", "Resource not found for the segment 'testacounts'.")]
    [InlineData("0x8006088a", "Resource not found for the segment 'testacounts'.")]
    [InlineData("", "Not found")]
    [InlineData(null, "")]
    public async Task ADelete_Answered404ForAnotherReason_Throws(string? code, string message)
    {
        using var client = Client(new StubHandler((_, _) => NotFound(code, message)));

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.NotFound, ex.StatusCode);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.PreconditionFailed)]
    public async Task ADelete_ThatFailsForAnotherReason_Throws_EvenWithTheSameErrorCode(HttpStatusCode status)
    {
        foreach (var code in new[] { DoesNotExist, KeyMatchesNoRecord })
        {
            var primary = new StubHandler((_, _) => StubHandler.Json(ErrorJson(code, "no"), status));
            using var client = Client(primary);

            var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken));

            Assert.Equal(status, ex.StatusCode);
            Assert.Single(primary.Requests);
        }
    }

    [Fact]
    public async Task OtherOperations_ByAnAlternateKeyThatMatchesNoRecord_StillThrow()
    {
        using var client = Client(new StubHandler((_, _) => NotFound(KeyMatchesNoRecord, KeyMatchesNoRecordMessage)));
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>().UsingAlternateKey(x => x.AccountNumber, "A-1").RetrieveAsync(ct));
        await Assert.ThrowsAsync<DataverseException>(() => client.Transport.ExecuteRequestAsync(HttpMethod.Delete, "testaccounts(accountnumber='A-1')", ct: ct));
    }

    [Fact]
    public async Task OtherOperations_OnARecordThatDoesNotExist_StillThrow()
    {
        using var client = Client(new StubHandler((_, _) => NotFound()));
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).RetrieveAsync(ct));
        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).Set("name", "x").UpdateAsync(ct));
        // A disassociate and a raw DELETE are not the delete of a record: their 404 says something else is missing.
        await Assert.ThrowsAsync<DataverseException>(() => client.Associate()
            .From("testaccounts", Id).Via("contact_customer_accounts").To("contacts", Guid.NewGuid()).DisassociateAsync(ct));
        await Assert.ThrowsAsync<DataverseException>(() => client.Transport.ExecuteRequestAsync(HttpMethod.Delete, $"testaccounts({Id})", ct: ct));
    }

    [Fact]
    public async Task ADeleteInABatch_OfARecordAlreadyGone_IsStillAFailedOperation()
    {
        // In a changeset Dataverse has rolled back the other operations, so the client cannot call it a success.
        var body = "--batchresponse_1\r\nContent-Type: multipart/mixed; boundary=changesetresponse_2\r\n\r\n"
                   + "--changesetresponse_2\r\nContent-Type: application/http\r\nContent-ID: 2\r\n\r\n"
                   + "HTTP/1.1 404 Not Found\r\nContent-Type: application/json; odata.metadata=minimal\r\n\r\n"
                   + ErrorJson(DoesNotExist, "account With Id = 1 Does Not Exist") + "\r\n"
                   + "--changesetresponse_2--\r\n--batchresponse_1--\r\n";
        var primary = new StubHandler((_, _) =>
        {
            var content = new StringContent(body, Encoding.UTF8);
            content.Headers.ContentType = System.Net.Http.Headers.MediaTypeHeaderValue.Parse("multipart/mixed; boundary=batchresponse_1");
            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = content };
        });
        using var client = Client(primary);

        var result = await client.Batch()
            .AddCreate(new TestAccount { Name = "kept only if the delete works" })
            .AddDelete<TestAccount>(Id)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.False(result.AllSucceeded);
        Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
        Assert.Equal(HttpStatusCode.NotFound, result.Results[1].StatusCode);
        Assert.False(result.Results[1].IsSuccess);
    }

    // ────────── A delete that fails is sent again ──────────

    [Theory]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    [InlineData(HttpStatusCode.RequestTimeout)]
    public async Task ADelete_ThatFailsWithATransientError_IsSentAgain(HttpStatusCode transient)
    {
        var primary = new StubHandler((_, n) => n == 1 ? new HttpResponseMessage(transient) : NoContent());
        using var client = Client(primary);

        await client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, primary.Requests.Count);
        Assert.All(primary.Requests, r => Assert.Equal(HttpMethod.Delete, r.Method));
    }

    [Fact]
    public async Task ADelete_ThatWasAppliedBeforeItFailed_SucceedsWhenSentAgain()
    {
        // The first attempt deleted the record and its answer was an error; the second finds the record gone.
        var primary = new StubHandler((_, n) => n == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : NotFound());
        using var client = Client(primary);

        await client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, primary.Requests.Count);
    }

    [Fact]
    public async Task ADelete_ThatKeepsFailing_ThrowsAfterTheLastAttempt()
    {
        var primary = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = Client(primary);

        var ex = await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.Equal(4, primary.Requests.Count); // the first, and MaxRetryAttempts more
    }

    [Fact]
    public async Task ADelete_ThatFailsWithAnErrorThatIsNotTransient_IsNotSentAgain()
    {
        var primary = new StubHandler((_, _) => StubHandler.Json(ErrorJson("0x80040251", "There is no active transaction."), HttpStatusCode.BadRequest));
        using var client = Client(primary);

        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).DeleteAsync(TestContext.Current.CancellationToken));

        Assert.Single(primary.Requests);
    }

    [Fact]
    public async Task ADisassociate_ThatFailsWithATransientError_IsSentAgain()
    {
        var primary = new StubHandler((_, n) => n == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) : NoContent());
        using var client = Client(primary);

        await client.Associate()
            .From("testaccounts", Id).Via("contact_customer_accounts").To("contacts", Guid.NewGuid())
            .DisassociateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, primary.Requests.Count);
    }

    [Fact]
    public async Task OtherWrites_ThatFailWithATransientError_AreStillNotSentAgain()
    {
        var primary = new StubHandler((_, _) => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        using var client = Client(primary);
        var ct = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>().Set("name", "x").CreateAsync(ct));
        await Assert.ThrowsAsync<DataverseException>(() => client.Entity<TestAccount>(Id).Set("name", "x").UpdateAsync(ct));

        Assert.Equal([HttpMethod.Post, HttpMethod.Patch], primary.Requests.Select(r => r.Method));
    }
}
