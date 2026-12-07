using System.Net;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// The <c>Prefer</c> header: values given to <c>WithPrefer</c>, and the annotations the library adds (#144).
/// </summary>
public class PreferHeaderTests
{
    private const string FormattedValue = "OData.Community.Display.V1.FormattedValue";
    private const string LookupLogicalName = "Microsoft.Dynamics.CRM.lookuplogicalname";

    [DataverseEntity("contact", "contacts")]
    private sealed class PolyContact
    {
        [JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [JsonPropertyName("lastname")]
        public string? LastName { get; set; }

        [DataverseLookup("parentcustomerid")]
        [DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
        [DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
        public DataverseReference? ParentCustomerId { get; set; }
    }

    private static (DataverseClient Client, TestHttpMessageHandler Handler) Create(HttpStatusCode status = HttpStatusCode.OK)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(status) { Content = new StringContent(status == HttpStatusCode.NoContent ? "" : "{}") });
        return (new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    // ────────── Joining ──────────

    [Theory]
    [InlineData(new[] { "odata.continue-on-error" }, "odata.continue-on-error")]
    [InlineData(new[] { "return=representation", "odata.include-annotations=\"A\"" }, "return=representation,odata.include-annotations=\"A\"")]
    [InlineData(new[] { "odata.include-annotations=\"A\"", "odata.include-annotations=\"B\"" }, "odata.include-annotations=\"A,B\"")]
    [InlineData(new[] { "odata.include-annotations=\"A,B\"", "x", "odata.include-annotations=\"B,C\"" }, "odata.include-annotations=\"A,B,C\",x")]
    [InlineData(new[] { "odata.include-annotations=\"A\"", "odata.include-annotations=\"*\"" }, "odata.include-annotations=\"*\"")]
    [InlineData(new[] { "ODATA.Include-Annotations=A", "odata.include-annotations=\"B\"" }, "odata.include-annotations=\"A,B\"")]
    [InlineData(new[] { "x,odata.include-annotations=\"A,B\",y" }, "x,odata.include-annotations=\"A,B\",y")]
    public void Join_MergesEveryIncludeAnnotationsIntoOne(string[] preferences, string expected)
    {
        Assert.Equal(expected, PreferHeader.Join(preferences));
    }

    [Fact]
    public async Task Retrieve_WithACallersAnnotations_SendsOneListWithTheLookupAnnotation()
    {
        // Given two lists, Dataverse returns only the first one's annotations (checked 2026-12-02): the caller's list,
        // sent first, dropped the lookup annotation a DataverseReference is read by.
        var (client, handler) = Create();

        await client.Entity<PolyContact>(Guid.NewGuid())
            .WithPrefer($"odata.include-annotations=\"{FormattedValue}\"")
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"odata.include-annotations=\"{FormattedValue},{LookupLogicalName}\"", Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task WriteWithARepresentation_WithACallersAnnotations_SendsOneList()
    {
        var (client, handler) = Create(HttpStatusCode.Created);

        await client.Entity<PolyContact>()
            .Set(c => c.LastName, "x")
            .ReturnRepresentation()
            .WithPrefer($"odata.include-annotations=\"{FormattedValue}\"")
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"return=representation,odata.include-annotations=\"{FormattedValue},{LookupLogicalName}\"",
            Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task DeepInsert_WithACallersAnnotations_SendsOneList()
    {
        var (client, handler) = Create(HttpStatusCode.Created);

        await client.DeepInsert(new PolyContact { LastName = "x" })
            .WithPrefer($"odata.include-annotations=\"{FormattedValue}\"")
            .ReturnRepresentation()
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"odata.include-annotations=\"{FormattedValue},{LookupLogicalName}\",return=representation",
            Assert.Single(handler.Requests).Header("Prefer"));
    }

    // ────────── WithPrefer does not set return= ──────────

    public static TheoryData<string> ReturnPreferences =>
    [
        "return=minimal", "return=representation", "RETURN=minimal", " return = minimal",
        "odata.continue-on-error,return=minimal", "odata.include-annotations=\"a,b\",return=representation",
    ];

    [Theory]
    [MemberData(nameof(ReturnPreferences))]
    public void WithPrefer_RejectsAReturnPreference_OnEveryBuilder(string value)
    {
        // ReturnRepresentation(selector).WithPrefer("return=minimal") sent both preferences and kept the $select.
        var (client, _) = Create();

        var write = Assert.Throws<ArgumentException>(() => client.Entity<PolyContact>().Set(c => c.LastName, "x")
            .ReturnRepresentation(c => c.LastName).WithPrefer(value));
        Assert.Contains("ReturnMinimal()", write.Message);

        Assert.Throws<ArgumentException>(() => client.Entity<PolyContact>().WithPrefer(value));
        Assert.Throws<ArgumentException>(() => client.Entity<PolyContact>().Select(c => c.LastName).WithPrefer(value));
        Assert.Throws<ArgumentException>(() => client.DeepInsert(new PolyContact()).WithPrefer(value));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void WithPrefer_RejectsABlankValue_OnEveryBuilder(string? value)
    {
        // The deep insert builder ignored one; the others sent an empty preference.
        var (client, _) = Create();

        Assert.ThrowsAny<ArgumentException>(() => client.Entity<PolyContact>().WithPrefer(value!));
        Assert.ThrowsAny<ArgumentException>(() => client.Entity<PolyContact>().Select(c => c.LastName).WithPrefer(value!));
        Assert.ThrowsAny<ArgumentException>(() => client.Entity<PolyContact>().Set(c => c.LastName, "x").WithPrefer(value!));
        Assert.ThrowsAny<ArgumentException>(() => client.DeepInsert(new PolyContact()).WithPrefer(value!));
    }

    [Theory]
    [InlineData("odata.continue-on-error")]
    [InlineData("odata.track-changes")]
    [InlineData("respond-async")]
    [InlineData("returnsomething=1")]
    public async Task WithPrefer_PassesOtherPreferencesThrough(string value)
    {
        var (client, handler) = Create(HttpStatusCode.NoContent);

        await client.Entity<PolyContact>(Guid.NewGuid()).Set(c => c.LastName, "x").WithPrefer(value).UpdateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(value, Assert.Single(handler.Requests).Header("Prefer"));
    }
}
