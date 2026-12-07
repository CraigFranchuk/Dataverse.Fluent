using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A multi-select choice column maps as a collection of the choice's values, which the Web API reads and writes as
/// text such as "1,3" (issue #33): an empty collection clears the column, and Contains filters with ContainValues.
/// </summary>
public class MultiSelectChoiceTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public enum Colour
    {
        Red = 100000000,
        Green = 100000001,
        Blue = 100000002
    }

    [DataverseEntity("incident", "incidents")]
    public class Case
    {
        [JsonPropertyName("new_colours")]
        public List<Colour>? Colours { get; set; }

        [JsonPropertyName("new_tags")]
        public int[]? Tags { get; set; }

        [JsonPropertyName("new_sizes")]
        public IReadOnlyList<int>? Sizes { get; set; }

        public string? Title { get; set; }
    }

    // Not mapped to a table: an action request or response keeps System.Text.Json's array.
    public class ActionRequest
    {
        public List<int>? Values { get; set; }
    }

    private static T Read<T>(string json) => JsonSerializer.Deserialize<T>(json, JsonDefaults.CaseInsensitive)!;

    private static EntityBuilder<Case> Builder() => new DataverseClient(new RecordingTransport()).Entity<Case>(Id);

    [Fact]
    public void TheText_IsReadAsACollectionOfValues()
    {
        var read = Read<Case>("""{ "new_colours": "100000000,100000002", "new_tags": "1,3", "new_sizes": "5" }""");

        Assert.Equal([Colour.Red, Colour.Blue], read.Colours);
        Assert.Equal([1, 3], read.Tags!);
        Assert.Equal([5], read.Sizes);
        Assert.Null(Read<Case>("""{ "new_colours": null }""").Colours);
    }

    [Fact]
    public void TextThatIsNotChoiceValues_Fails()
        => Assert.Throws<JsonException>(() => Read<Case>("""{ "new_tags": "1,x" }"""));

    [Fact]
    public void SetFrom_WritesTheValuesAsText_AnEmptyCollectionAsNull_AndLeavesNullOut()
    {
        var payload = Builder()
            .SetFrom(new Case { Colours = [Colour.Red, Colour.Blue], Tags = [], Sizes = null, Title = "t" })
            .ToUpdateRequest().Payload!;

        Assert.Equal("{\"new_colours\":\"100000000,100000002\",\"new_tags\":null,\"title\":\"t\"}", payload.ToJsonString());
    }

    [Fact]
    public void Set_WritesTheValuesAsText_AndAnEmptyCollectionOrNullClearsTheColumn()
    {
        var payload = Builder()
            .Set(c => c.Colours, [Colour.Green])
            .Set(c => c.Tags, [])
            .Set(c => c.Sizes, null)
            .ToUpdateRequest().Payload!;

        Assert.Equal("{\"new_colours\":\"100000001\",\"new_tags\":null,\"new_sizes\":null}", payload.ToJsonString());
    }

    [Fact]
    public async Task Batch_Bulk_AndTheResponseWriter_WriteText()
    {
        var transport = new RecordingTransport();
        var record = new Case { Colours = [Colour.Red, Colour.Green] };

        var batch = EntityPayload.Serialize(record, DataverseOperation.Create).AsObject();
        await new DataverseClient(transport).Bulk<Case>().CreateAsync([record], TestContext.Current.CancellationToken);
        var response = JsonSerializer.SerializeToNode(record, JsonDefaults.Response)!.AsObject();

        Assert.Equal("100000000,100000001", (string?)batch["new_colours"]);
        Assert.Equal("100000000,100000001", (string?)transport.Requests.Single().Payload!["Targets"]![0]!["new_colours"]);
        Assert.Equal("100000000,100000001", (string?)response["new_colours"]);
    }

    private static async Task<string> UrlAsync(Func<QueryBuilder<Case>, QueryBuilder<Case>> query)
    {
        var transport = new RecordingTransport();
        await query(new DataverseClient(transport).Query<Case>()).GetListAsync(TestContext.Current.CancellationToken);
        return Uri.UnescapeDataString(transport.Requests.Single().Url);
    }

    [Fact]
    public async Task Contains_FiltersWithContainValues()
    {
        var blue = Colour.Blue;

        var filter = await UrlAsync(q => q.Where(c => c.Colours!.Contains(Colour.Red) && !c.Colours.Contains(blue) && c.Tags!.Contains(3)));

        Assert.Contains(
            "$filter=Microsoft.Dynamics.CRM.ContainValues(PropertyName='new_colours',PropertyValues=[\"100000000\"]) and " +
            "Microsoft.Dynamics.CRM.DoesNotContainValues(PropertyName='new_colours',PropertyValues=[\"100000002\"]) and " +
            "Microsoft.Dynamics.CRM.ContainValues(PropertyName='new_tags',PropertyValues=[\"3\"])",
            filter);
    }

    [Fact]
    public void Contains_InFetchXml_UsesContainValues_AndItsNegationNotContainValues()
    {
        var fetchXml = new DataverseClient(new RecordingTransport()).FetchBuilder<Case>()
            .AddFilter(c => c.Colours!.Contains(Colour.Green))
            .AddFilter(c => !c.Tags!.Contains(3))
            .BuildFetchXml();

        Assert.Contains("<condition attribute=\"new_colours\" operator=\"contain-values\"><value>100000001</value></condition>", fetchXml);
        Assert.Contains("<condition attribute=\"new_tags\" operator=\"not-contain-values\"><value>3</value></condition>", fetchXml);
    }

    [Fact]
    public async Task ComparingTheColumnWithAValue_Throws_ButANullTestDoesNot()
    {
        List<Colour> red = [Colour.Red];

        var ex = await Assert.ThrowsAsync<NotSupportedException>(() => UrlAsync(q => q.Where(c => c.Colours == red)));
        var isNull = await UrlAsync(q => q.Where(c => c.Colours != null));

        Assert.Contains("Use x.Column.Contains(value)", ex.Message);
        Assert.Contains("$filter=new_colours ne null", isNull);
    }

    [Fact]
    public void ATypeNotMappedToATable_KeepsItsArray()
        => Assert.Equal("{\"Values\":[1,2]}", JsonSerializer.Serialize(new ActionRequest { Values = [1, 2] }, JsonDefaults.IgnoreNull));

    private sealed class RecordingTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(request.Method == HttpMethod.Get
                ? new JsonObject { ["value"] = new JsonArray() }
                : new JsonObject { ["Ids"] = new JsonArray(Guid.NewGuid().ToString()) }));
        }
    }
}
