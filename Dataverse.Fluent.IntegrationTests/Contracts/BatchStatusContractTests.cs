using System.Net;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// The status of a $batch response, as established on 2026-12-03 (#208). The Testing package's FakeDataverseTransport
// depends on it to answer a batch as Dataverse does:
// - Without continue-on-error, a batch that stops at a failure is answered with the failing operation's own status
//   (404 for a missing record, 400 for an unknown column, 404 for a changeset whose update found no record), with the
//   multipart body. BatchBuilder reads that body from the DataverseException the transport throws.
// - With continue-on-error the batch is 200 whatever its operations return.
// Writes nothing: GETs, and an update-only PATCH (If-Match: *) of a record that does not exist.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class BatchStatusContractTests : IClassFixture<DataverseTestFixture>
{
    private static readonly Guid Missing = Guid.Parse("00000000-0000-0000-0000-00000000dead");
    private readonly DataverseTestFixture _fixture;

    public BatchStatusContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private async Task<string> ExistingAccountAsync()
    {
        var page = await _fixture.Client.Transport.ExecuteRequestAsync(
            HttpMethod.Get, "accounts?$select=accountid&$top=1", ct: TestContext.Current.CancellationToken);
        return (string)page["value"]![0]!["accountid"]!;
    }

    // Sends the batch through a transport that records the status of the $batch response itself.
    private async Task<(HttpStatusCode Status, BatchResult Result)> SendAsync(Func<Builders.BatchBuilder, Builders.BatchBuilder> build)
    {
        var status = new StatusRecorder(_fixture.Client.Transport);
        var result = await build(new DataverseClient(status).Batch()).ExecuteAsync(TestContext.Current.CancellationToken);
        return (status.Status, result);
    }

    [Fact]
    public async Task ABatchStoppedAtAMissingRecord_Is404()
    {
        ContractTest.RequireOptIn();
        var existing = await ExistingAccountAsync();

        var (status, result) = await SendAsync(b => b
            .AddGet($"accounts({existing})?$select=name")
            .AddGet($"accounts({Missing})?$select=name"));

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.True(result.Results[0].IsSuccess);
        Assert.Equal(HttpStatusCode.NotFound, result.Results[1].StatusCode);
    }

    [Fact]
    public async Task ABatchStoppedAtABadRequest_Is400()
    {
        ContractTest.RequireOptIn();
        var existing = await ExistingAccountAsync();

        var (status, result) = await SendAsync(b => b.AddGet($"accounts({existing})?$select=nosuchcolumn"));

        Assert.Equal(HttpStatusCode.BadRequest, status);
        Assert.Equal(HttpStatusCode.BadRequest, Assert.Single(result.Results).StatusCode);
    }

    [Fact]
    public async Task ABatchStoppedAtAFailedChangeset_HasTheOperationsStatus()
    {
        ContractTest.RequireOptIn();

        var (status, result) = await SendAsync(b => b.AddUpdate(Missing, new Models.Account { Name = "x" }));

        Assert.Equal(HttpStatusCode.NotFound, status);
        Assert.Equal(HttpStatusCode.NotFound, Assert.Single(result.Results).StatusCode);
    }

    [Fact]
    public async Task ABatchWithContinueOnError_Is200()
    {
        ContractTest.RequireOptIn();

        var (status, result) = await SendAsync(b => b.ContinueOnError().AddGet($"accounts({Missing})?$select=name"));

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal(HttpStatusCode.NotFound, Assert.Single(result.Results).StatusCode);
    }

    private sealed class StatusRecorder(IDataverseTransport inner) : IDataverseTransport
    {
        public HttpStatusCode Status { get; private set; }
        public string BaseUrl => inner.BaseUrl;

        public async Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            try
            {
                var response = await inner.SendAsync(request, ct);
                Status = response.StatusCode;
                return response;
            }
            catch (DataverseException ex)
            {
                Status = ex.StatusCode;
                throw;
            }
        }
    }
}
