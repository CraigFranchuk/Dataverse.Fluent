using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>Tests the <c>link-entity</c> support of <see cref="FetchBuilder{T}"/>.</summary>
public class FetchBuilderLinkTests
{
    private readonly TestHttpMessageHandler _handler = new();
    private readonly DataverseClient _client;

    public FetchBuilderLinkTests()
    {
        _client = new DataverseClient("https://test.api.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(_handler));
    }

    [Fact]
    public void AddLink_WithAFilter_WritesTheLinkAfterTheEntitysOwnParts()
    {
        var fetchXml = _client.FetchBuilder<Message>()
            .AddAttribute(m => m.Subject)
            .AddFilter(m => m.IsArchived == false)
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link
                .AddFilter(a => a.PortalEmployerId == "E-1001"))
            .BuildFetchXml();

        Assert.Equal(
            "<fetch><entity name=\"new_message\"><attribute name=\"new_subject\" />" +
            "<filter type=\"and\"><condition attribute=\"new_isarchived\" operator=\"eq\" value=\"0\" /></filter>" +
            "<link-entity name=\"account\" from=\"accountid\" to=\"new_employerlookup\" link-type=\"inner\">" +
            "<filter type=\"and\"><condition attribute=\"new_portalemployerid\" operator=\"eq\" value=\"E-1001\" /></filter>" +
            "</link-entity></entity></fetch>",
            fetchXml);
    }

    [Fact]
    public void AddLink_WithoutConfiguration_IsAnInnerJoin()
    {
        var fetchXml = _client.FetchBuilder<Message>().AddLink(m => m.Employer, (Employer a) => a.AccountId).BuildFetchXml();

        Assert.Contains("<link-entity name=\"account\" from=\"accountid\" to=\"new_employerlookup\" link-type=\"inner\" />", fetchXml);
    }

    [Fact]
    public void AddLink_Outer_WithAnAliasAndAttributes()
    {
        var fetchXml = _client.FetchBuilder<Message>()
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link
                .LinkType(FetchLinkType.Outer)
                .Alias("employer")
                .AddAttribute(a => a.Name)
                .AddAttributes(a => new { a.Name, a.PortalEmployerId }))
            .BuildFetchXml();

        Assert.Contains(
            "<link-entity name=\"account\" from=\"accountid\" to=\"new_employerlookup\" link-type=\"outer\" alias=\"employer\">" +
            "<attribute name=\"name\" /><attribute name=\"new_portalemployerid\" /></link-entity>",
            fetchXml);
    }

    [Fact]
    public void AddLink_Nested_AndFromTheKeyToAChildsLookup()
    {
        // Employer to its messages (the key to a child's lookup), and from each message to its employer again.
        var fetchXml = _client.FetchBuilder<Employer>()
            .AddLink(a => a.AccountId, (Message m) => m.Employer, link => link
                .AddFilter(m => m.IsArchived == false)
                .AddFilter(m => m.Subject == "Hello")
                .AddLink(m => m.Employer, (Employer a) => a.AccountId, nested => nested.Alias("again")))
            .BuildFetchXml();

        Assert.Contains(
            "<link-entity name=\"new_message\" from=\"new_employerlookup\" to=\"accountid\" link-type=\"inner\">" +
            "<filter type=\"and\"><condition attribute=\"new_isarchived\" operator=\"eq\" value=\"0\" />" +
            "<condition attribute=\"new_subject\" operator=\"eq\" value=\"Hello\" /></filter>" +
            "<link-entity name=\"account\" from=\"accountid\" to=\"new_employerlookup\" link-type=\"inner\" alias=\"again\" />" +
            "</link-entity>",
            fetchXml);
    }

    [Fact]
    public void AddLink_ReadingAttributesWithoutAnAlias_Throws()
    {
        var builder = _client.FetchBuilder<Message>()
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link.AddAttribute(a => a.Name));

        var ex = Assert.Throws<InvalidOperationException>(builder.BuildFetchXml);

        Assert.Contains("link to 'account' reads attributes but has no alias", ex.Message);
    }

    [Fact]
    public void AddLink_RejectsBadArguments()
    {
        var builder = _client.FetchBuilder<Message>();

        Assert.Throws<ArgumentNullException>(() => builder.AddLink<Guid?, Employer, Guid>(null!, a => a.AccountId));
        Assert.Throws<ArgumentNullException>(() => builder.AddLink<Guid?, Employer, Guid>(m => m.Employer, null!));
        Assert.Throws<ArgumentException>(() => builder.AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link.Alias(" ")));
        Assert.Throws<ArgumentException>(() => builder.AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link.Alias("a.b")));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            builder.AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link.LinkType((FetchLinkType)7)));
    }

    [Fact]
    public async Task ExecuteAsync_ReadsALinkedAttribute_ByItsAliasedName()
    {
        _handler.AddJsonResponse(
            req => req.Method == HttpMethod.Get,
            new { value = new[] { new Dictionary<string, object> { ["new_subject"] = "Hello", ["employer.name"] = "Contoso" } } });

        var rows = await _client.FetchBuilder<Message>()
            .AddAttribute(m => m.Subject)
            .AddLink(m => m.Employer, (Employer a) => a.AccountId, link => link.Alias("employer").AddAttribute(a => a.Name))
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var row = Assert.Single(rows);
        Assert.Equal("Hello", row.Subject);
        Assert.Equal("Contoso", row.EmployerName);
    }

    [DataverseEntity("new_message", "new_messages")]
    private sealed class Message
    {
        [JsonPropertyName("new_subject")]
        public string? Subject { get; set; }

        [JsonPropertyName("new_isarchived")]
        public bool? IsArchived { get; set; }

        [DataverseLookup("new_employerlookup", "accounts")]
        public Guid? Employer { get; set; }

        [DataverseReadOnly]
        [JsonPropertyName("employer.name")]
        public string? EmployerName { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    private sealed class Employer
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("new_portalemployerid")]
        public string? PortalEmployerId { get; set; }
    }
}
