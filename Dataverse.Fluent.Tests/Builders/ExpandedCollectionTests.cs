using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// An expanded collection that Dataverse cut short is logged (#110). As measured on 2026-12-02, a query for several
/// records returns at most 5,000 related rows per record and puts a <c>{navigation}@odata.nextLink</c> on every record,
/// cut short or not; a retrieve of one record has the link only when rows were left out.
/// </summary>
public class ExpandedCollectionTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private const string Contacts = "contact_customer_accounts";

    [DataverseEntity("account", "accounts")]
    private sealed class NavAccount
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("contact_customer_accounts")]
        public List<NavContact>? Contacts { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private sealed class NavContact
    {
        [JsonPropertyName("fullname")]
        public string? FullName { get; set; }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static (DataverseClient Client, TestHttpMessageHandler Handler, TestLogger<DataverseClient> Logger) Create(params JsonObject[] bodies)
    {
        var handler = new TestHttpMessageHandler();
        foreach (var body in bodies)
        {
            handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json")
            });
        }

        var logger = new TestLogger<DataverseClient>();
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler), logger), handler, logger);
    }

    private static List<LogEntry> Warnings(TestLogger<DataverseClient> logger)
        => logger.Entries.Where(e => e.Level == LogLevel.Warning).ToList();

    // An account with this many related contacts inline, and the nested link Dataverse adds.
    private static JsonObject Account(string name, int contacts, bool link = true)
    {
        var record = new JsonObject
        {
            ["accountid"] = Guid.NewGuid().ToString(),
            ["name"] = name,
            [Contacts] = new JsonArray([.. Enumerable.Range(0, contacts).Select(i => (JsonNode?)new JsonObject { ["fullname"] = $"{name} {i}" })]),
        };
        if (link)
            record[Contacts + "@odata.nextLink"] = $"{BaseUrl}/accounts({record["accountid"]})/{Contacts}?$select=fullname";
        return record;
    }

    private static JsonObject Page(params JsonObject[] records) => new() { ["value"] = new JsonArray([.. records]) };

    // ────────── Query ──────────

    [Fact]
    public async Task Query_ARecordWith5000RelatedRowsAndALink_LogsAWarning_AndReadsTheRows()
    {
        var (client, _, logger) = Create(Page(Account("Big", 5000), Account("Small", 2)));

        var accounts = await client.Query<NavAccount>().Expand(a => a.Contacts, e => e.Select(c => c.FullName)).GetListAsync(Ct);

        Assert.Equal([5000, 2], accounts.Select(a => a.Contacts!.Count));
        Assert.Equal("Big 4999", accounts[0].Contacts![^1].FullName);
        var warning = Assert.Single(Warnings(logger));
        Assert.Contains("accounts", warning.Message);
        Assert.Contains(Contacts, warning.Message);
        Assert.Contains("5000 related rows", warning.Message);
    }

    [Fact]
    public async Task Query_ALinkOnARecordWithFewerRows_LogsNothing()
    {
        // Dataverse puts the link on every record of a query, cut short or not.
        var (client, _, logger) = Create(Page(Account("A", 2), Account("B", 4999)));

        await client.Query<NavAccount>().Expand(a => a.Contacts).GetListAsync(Ct);

        Assert.Empty(Warnings(logger));
    }

    [Fact]
    public async Task Query_SeveralRecordsCutShort_LogOneWarningPerNavigationPerPage()
    {
        var (client, _, logger) = Create(Page(Account("A", 5000), Account("B", 5000)));

        await client.Query<NavAccount>().Expand(a => a.Contacts).GetListAsync(Ct);

        Assert.Single(Warnings(logger));
    }

    [Fact]
    public async Task Query_EveryPageOfAStream_IsChecked()
    {
        var first = Page(Account("A", 1));
        first["@odata.nextLink"] = BaseUrl + "/accounts?$skiptoken=2";
        var (client, handler, logger) = Create(first, Page(Account("B", 5000)));

        var names = new List<string?>();
        await foreach (var account in client.Query<NavAccount>().Expand(a => a.Contacts).StreamAsync(pageSize: 1, Ct))
            names.Add(account.Name);

        Assert.Equal(["A", "B"], names);
        Assert.Equal(2, handler.Requests.Count);
        Assert.Single(Warnings(logger));
    }

    [Fact]
    public async Task Query_ALinkWhoseNameIsEscaped_IsFound()
    {
        // Names are matched as UTF-8 without decoding them (#328); a name written with escape sequences, which Dataverse
        // does not send, is decoded first. "\u0040" is "@".
        var body = Page(Account("Big", 5000, link: false)).ToJsonString()
            .Replace("\"name\":\"Big\"", $"\"name\":\"Big\",\"{Contacts}\\u0040odata.nextLink\":\"{BaseUrl}/next\"", StringComparison.Ordinal);
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        var logger = new TestLogger<DataverseClient>();
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler), logger);

        await client.Query<NavAccount>().Expand(a => a.Contacts).GetListAsync(Ct);

        Assert.Contains(Contacts, Assert.Single(Warnings(logger)).Message);
    }

    [Fact]
    public async Task Query_ABodyThatIsNotAnObject_ReadsNoRecords()
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]", Encoding.UTF8, "application/json") });
        var client = new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler));

        var accounts = await client.Query<NavAccount>().Expand(a => a.Contacts).GetListAsync(Ct);

        Assert.Empty(accounts);
    }

    // ────────── Retrieve ──────────

    [Fact]
    public async Task Retrieve_ALinkOnTheRecord_LogsAWarningWithTheRowCount()
    {
        // A retrieve has the link only when rows were left out; with a page size, at fewer than 5,000.
        var (client, _, logger) = Create(Account("Big", 10));

        var account = await client.Entity<NavAccount>(Guid.NewGuid()).Expand(a => a.Contacts).RetrieveAsync(Ct);

        Assert.Equal(10, account!.Contacts!.Count);
        var warning = Assert.Single(Warnings(logger));
        Assert.Contains(Contacts, warning.Message);
        Assert.Contains("10 related rows", warning.Message);
    }

    [Fact]
    public async Task Retrieve_NoLink_LogsNothing()
    {
        var (client, _, logger) = Create(Account("Small", 3, link: false));

        var account = await client.Entity<NavAccount>(Guid.NewGuid()).Expand(a => a.Contacts).RetrieveAsync(Ct);

        Assert.Equal(3, account!.Contacts!.Count);
        Assert.Empty(Warnings(logger));
    }

    [Fact]
    public async Task RetrieveWithMetadata_ALinkOnTheRecord_LogsAWarning_AndKeepsTheETag()
    {
        var record = Account("Big", 5000);
        record["@odata.etag"] = "W/\"7\"";
        var (client, _, logger) = Create(record);

        var result = await client.Entity<NavAccount>(Guid.NewGuid()).Expand(a => a.Contacts).RetrieveWithMetadataAsync(Ct);

        Assert.Equal("W/\"7\"", result.ETag);
        Assert.Equal(5000, result.Entity!.Contacts!.Count);
        Assert.Single(Warnings(logger));
    }
}
