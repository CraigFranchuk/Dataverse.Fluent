using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// What Dataverse does with the default values a model of non-nullable value types sends on create, which SetFrom
// writes for every such property (issue #31). Each test writes the outcome to the test output. As established on
// 2026-12-01:
// - an empty Guid key is rejected, 400 0x80040203 "Expected non-empty Guid.": SetFrom leaves Guid.Empty out
//   (DataverseColumnResolver), so a new record's unset key no longer fails the create;
// - a choice of 0 that is not an option is rejected, 400 0x8004431a "outside the valid range";
// - a date or date and time before 1753-01-01, such as default(DateTime), is rejected, 400 0x80040239;
// - false and 0 are accepted and stored, so an unset bool or int overwrites the column without an error.
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class DefaultValueContractTests : IClassFixture<DataverseTestFixture>
{
    private readonly DataverseTestFixture _fixture;

    public DefaultValueContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static void Report(string outcome) => TestContext.Current.TestOutputHelper?.WriteLine(outcome);

    // Creates a record (deleted by the fixture) and returns it as Dataverse stored it, or the rejection.
    private async Task<(JsonObject? Record, DataverseException? Rejection)> CreateAsync(string entitySet, JsonObject body)
    {
        try
        {
            var record = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Post, entitySet, body,
                new Dictionary<string, string> { ["Prefer"] = "return=representation" }, Ct);
            return (record, null);
        }
        catch (DataverseException ex)
        {
            return (null, ex);
        }
    }

    private static string Describe(DataverseException? rejection, string stored)
        => rejection is null ? $"accepted; stored {stored}" : $"rejected: {(int)rejection.StatusCode} {rejection.ErrorCode} {rejection.Message}";

    private static string Name(string label) => $"Defaults {label} {Guid.NewGuid():N}";

    [Fact]
    public async Task AnEmptyPrimaryKey_OnCreate()
    {
        ContractTest.RequireOptIn();

        var (record, rejection) = await CreateAsync("accounts",
            new JsonObject { ["name"] = Name("key"), ["accountid"] = Guid.Empty.ToString() });

        Report($"POST accounts with accountid {Guid.Empty}: {Describe(rejection, $"accountid {record?["accountid"]}")}");
        Assert.Equal("0x80040203", rejection?.ErrorCode);
    }

    [Fact]
    public async Task AChoiceOfZero_OnCreate()
    {
        ContractTest.RequireOptIn();

        var (record, rejection) = await CreateAsync("accounts",
            new JsonObject { ["name"] = Name("choice"), ["industrycode"] = 0 });

        Report($"POST accounts with industrycode 0 (no such option): {Describe(rejection, $"industrycode {record?["industrycode"]}")}");
        Assert.Equal("0x8004431a", rejection?.ErrorCode);
    }

    [Fact]
    public async Task TheMinimumDateTime_OnCreate()
    {
        ContractTest.RequireOptIn();

        var (record, rejection) = await CreateAsync("tasks",
            new JsonObject { ["subject"] = Name("datetime"), ["scheduledend"] = "0001-01-01T00:00:00Z" });

        Report($"POST tasks with scheduledend 0001-01-01T00:00:00Z: {Describe(rejection, $"scheduledend {record?["scheduledend"]}")}");
        Assert.Equal("0x80040239", rejection?.ErrorCode);
    }

    [Fact]
    public async Task TheMinimumDate_OnADateOnlyColumn_OnCreate()
    {
        ContractTest.RequireOptIn();

        var (record, rejection) = await CreateAsync("contacts",
            new JsonObject { ["lastname"] = Name("date")[..40], ["birthdate"] = "0001-01-01" });

        Report($"POST contacts with birthdate 0001-01-01: {Describe(rejection, $"birthdate {record?["birthdate"]}")}");
        Assert.Equal("0x80040239", rejection?.ErrorCode);
    }

    [Fact]
    public async Task FalseAndZero_OnCreate()
    {
        ContractTest.RequireOptIn();

        var (record, rejection) = await CreateAsync("accounts",
            new JsonObject { ["name"] = Name("false"), ["donotemail"] = false, ["numberofemployees"] = 0 });

        Report($"POST accounts with donotemail false and numberofemployees 0: {Describe(rejection, $"donotemail {record?["donotemail"]}, numberofemployees {record?["numberofemployees"]}")}");
        Assert.Null(rejection);
        Assert.False((bool)record!["donotemail"]!);
        Assert.Equal(0, (int)record["numberofemployees"]!);
    }
}
