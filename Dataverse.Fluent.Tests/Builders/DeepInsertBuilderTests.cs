using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;
using Xunit;

namespace Dataverse.Fluent.Tests.Builders;

public class DeepInsertBuilderTests
{
    private DataverseClient CreateTestClient(TestHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
        return new DataverseClient(
            "https://test.crm.dynamics.com/api/data/v9.2",
            () => Task.FromResult("test-token"),
            httpClient
        );
    }

    [Fact]
    public void Constructor_WithNullClient_ThrowsArgumentNullException()
    {
        // Arrange
        var parent = new TestAccount { Name = "Parent Account" };

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => new DeepInsertBuilder<TestAccount>(null!, parent));
    }

    [Fact]
    public void Constructor_WithNullParent_ThrowsArgumentNullException()
    {
        // Arrange
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() => new DeepInsertBuilder<TestAccount>(client.Transport, null!));
    }

    [Fact]
    public void WithRelated_NullCollection_ThrowsArgumentNullException()
    {
        // Arrange
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var parent = new TestAccount { Name = "Parent Account" };

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            client.DeepInsert(parent)
                .WithRelated((IEnumerable<TestContact>)null!, "contact_customer_accounts"));
    }

    [Fact]
    public void WithRelated_NullSingleEntity_ThrowsArgumentNullException()
    {
        // Arrange
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var parent = new TestAccount { Name = "Parent Account" };

        // Act & Assert
        Assert.Throws<ArgumentNullException>(() =>
            client.DeepInsert(parent)
                .WithRelated<TestContact>((TestContact)null!, "primarycontactid"));
    }

    [Fact]
    public void WithRelated_EmptyRelationshipName_ThrowsArgumentException()
    {
        // Arrange
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var parent = new TestAccount { Name = "Parent Account" };
        var children = new List<TestContact> { new TestContact { FirstName = "John", LastName = "Doe" } };

        // Act & Assert
        Assert.Throws<ArgumentException>(() =>
            client.DeepInsert(parent)
                .WithRelated(children, ""));
    }

    [Fact]
    public async Task ReturnRepresentation_SetsPreferHeader()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}") });

        await client.DeepInsert(new TestAccount { Name = "Parent Account" }).ReturnRepresentation().ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("return=representation", Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task ReturnRepresentation_False_TurnsItOff()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.DeepInsert(new TestAccount { Name = "Parent Account" })
            .ReturnRepresentation()
            .ReturnRepresentation(false)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Null(Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task WithPrefer_AddsCustomPreferHeader()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.DeepInsert(new TestAccount { Name = "Parent Account" })
            .WithPrefer("odata.include-annotations=\"*\"")
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("odata.include-annotations=\"*\"", Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteAsync_WithParentOnly_SendsPostRequest()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var parent = new TestAccount { Name = "Parent Account", Revenue = 1000000 };

        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent("""{ "accountid": "11111111-1111-1111-1111-111111111111", "name": "Parent Account", "revenue": 1000000 }""",
                System.Text.Encoding.UTF8, "application/json")
        });

        var result = (await client.DeepInsert(parent).ReturnRepresentation().ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/data/v9.2/testaccounts", request.Uri.AbsolutePath);
        Assert.Equal("Parent Account", request.Json.GetProperty("name").GetString());
        Assert.Equal(1000000m, request.Json.GetProperty("revenue").GetDecimal());

        Assert.NotNull(result);
        Assert.Equal("Parent Account", result.Name);
        Assert.Equal(1000000, result.Revenue);
    }

    [Fact]
    public async Task ExecuteAsync_WithMultipleRelationships_SendsAllNestedData()
    {
        var contacts = new List<TestContact> { new TestContact { FirstName = "John", LastName = "Doe" } };
        var opportunities = new List<TestOpportunity> { new TestOpportunity { Name = "Big Deal", EstimatedValue = 500000 } };

        using var payload = await CapturePayloadAsync(b => b
            .WithRelated(contacts, "contact_customer_accounts")
            .WithRelated(opportunities, "opportunity_customer_accounts"));

        Assert.Equal("John", payload.RootElement.GetProperty("contact_customer_accounts")[0].GetProperty("firstname").GetString());
        var opportunity = payload.RootElement.GetProperty("opportunity_customer_accounts")[0];
        Assert.Equal("Big Deal", opportunity.GetProperty("name").GetString());
        Assert.Equal(500000m, opportunity.GetProperty("estimatedvalue").GetDecimal());
    }

    [Fact]
    public async Task ExecuteAsync_WithoutReturnRepresentation_ReturnsNull()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        var result = (await client.DeepInsert(new TestAccount { Name = "Parent Account" }).ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.Null(result);
        Assert.Null(Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteAsync_WithPreferHeader_IncludesInRequest()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.Created) { Content = new StringContent("{}") });

        await client.DeepInsert(new TestAccount { Name = "Parent Account" })
            .ReturnRepresentation()
            .WithPrefer("odata.include-annotations=\"*\"")
            .ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("return=representation,odata.include-annotations=\"*\"", Assert.Single(handler.Requests).Header("Prefer"));
    }

    [Fact]
    public async Task ExecuteAsync_WithDataverseError_ThrowsDataverseException()
    {
        // Arrange
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var parent = new TestAccount { Name = "Parent Account" };

        var errorJson = @"{
            ""error"": {
                ""code"": ""0x80040217"",
                ""message"": ""Validation error""
            }
        }";

        handler.AddResponse(
            req => req.Method == HttpMethod.Post,
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent(errorJson, System.Text.Encoding.UTF8, "application/json")
            }
        );

        // Act & Assert
        await Assert.ThrowsAsync<DataverseException>(() =>
            client.DeepInsert(parent).ExecuteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ExecuteAsync_UsesCorrectEntitySetName()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.DeepInsert(new TestAccount { Name = "Parent Account" }).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/api/data/v9.2/testaccounts", Assert.Single(handler.Requests).Uri.AbsolutePath);
    }

    [Fact]
    public async Task ExecuteAsync_WithCustomEntitySet_UsesProvidedName()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.DeepInsert(new TestAccount { Name = "Parent Account" }, "custom_accounts").ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("/api/data/v9.2/custom_accounts", Assert.Single(handler.Requests).Uri.AbsolutePath);
    }

    // Test POCOs
    [EntitySet("testaccounts")]
    private class TestAccount
    {
        [System.Text.Json.Serialization.JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("revenue")]
        public decimal? Revenue { get; set; }
    }

    [EntitySet("testcontacts")]
    private class TestContact
    {
        [System.Text.Json.Serialization.JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("firstname")]
        public string FirstName { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("lastname")]
        public string LastName { get; set; } = string.Empty;
    }

    [EntitySet("testopportunities")]
    private class TestOpportunity
    {
        [System.Text.Json.Serialization.JsonPropertyName("opportunityid")]
        public Guid OpportunityId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = string.Empty;

        [System.Text.Json.Serialization.JsonPropertyName("estimatedvalue")]
        public decimal? EstimatedValue { get; set; }
    }

    private class ReadOnlyChild
    {
        [DataverseReadOnly]
        [System.Text.Json.Serialization.JsonPropertyName("contactid")]
        public Guid ContactId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("firstname")]
        public string? FirstName { get; set; }
    }

    // ────────── Collections bind to the single-entity overload ──────────
    // A List<T> or T[] argument binds to WithRelated<TRelated>(TRelated, string) with TRelated = List<T>,
    // because an exact type match beats the conversion to IEnumerable<T>.

    private static async Task<JsonDocument> CapturePayloadAsync(Func<DeepInsertBuilder<TestAccount>, DeepInsertBuilder<TestAccount>> configure)
    {
        var handler = new TestHttpMessageHandler();
        var client = new DataverseClient("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(handler));

        var body = string.Empty;
        handler.AddResponse(
            req => { body = req.Content!.ReadAsStringAsync().GetAwaiter().GetResult(); return true; },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await configure(client.DeepInsert(new TestAccount { Name = "Parent" })).ExecuteAsync();
        return JsonDocument.Parse(body);
    }

    [Fact]
    public async Task ExecuteAsync_WithRelatedList_SendsEveryChild()
    {
        var children = new List<TestContact> { new() { FirstName = "John" }, new() { FirstName = "Jane" } };

        using var payload = await CapturePayloadAsync(b => b.WithRelated(children, "contact_customer_accounts"));

        var nested = payload.RootElement.GetProperty("contact_customer_accounts");
        Assert.Equal(JsonValueKind.Array, nested.ValueKind);
        Assert.Equal(["John", "Jane"], nested.EnumerateArray().Select(c => c.GetProperty("firstname").GetString()));
    }

    [Fact]
    public async Task ExecuteAsync_WithRelatedArray_SendsEveryChild()
    {
        TestContact[] children = [new() { FirstName = "John" }, new() { FirstName = "Jane" }];

        using var payload = await CapturePayloadAsync(b => b.WithRelated(children, "contact_customer_accounts"));

        Assert.Equal(2, payload.RootElement.GetProperty("contact_customer_accounts").GetArrayLength());
    }

    [Fact]
    public async Task ExecuteAsync_WithRelatedList_ExcludesReadOnlyChildProperties()
    {
        var children = new List<ReadOnlyChild> { new() { ContactId = Guid.NewGuid(), FirstName = "John" } };

        using var payload = await CapturePayloadAsync(b => b.WithRelated(children, "contact_customer_accounts"));

        var child = payload.RootElement.GetProperty("contact_customer_accounts")[0];
        Assert.False(child.TryGetProperty("contactid", out _));
        Assert.Equal("John", child.GetProperty("firstname").GetString());
    }

    [Fact]
    public async Task ExecuteAsync_WithEmptyRelatedList_OmitsNavigationProperty()
    {
        using var payload = await CapturePayloadAsync(b => b.WithRelated(new List<TestContact>(), "contact_customer_accounts"));

        Assert.False(payload.RootElement.TryGetProperty("contact_customer_accounts", out _));
        Assert.Equal("Parent", payload.RootElement.GetProperty("name").GetString());
    }

    [Fact]
    public async Task ExecuteAsync_WithSingleRelated_SendsNestedObject_NotArray()
    {
        using var payload = await CapturePayloadAsync(b => b.WithRelated(new TestContact { FirstName = "John" }, "primarycontactid"));

        var nested = payload.RootElement.GetProperty("primarycontactid");
        Assert.Equal(JsonValueKind.Object, nested.ValueKind);
        Assert.Equal("John", nested.GetProperty("firstname").GetString());
    }

    // ────────── Every related record given is sent (#138) ──────────

    [EntitySet("testaccounts")]
    private class NavAccount
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [DataverseLookup("primarycontactid", "testcontacts")]
        public Guid? PrimaryContactId { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("primarycontactid")]
        public NavContact? PrimaryContact { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("contact_customer_accounts")]
        public List<NavContact>? Contacts { get; set; }

        [DataverseReadOnly]
        [System.Text.Json.Serialization.JsonPropertyName("Account_Tasks")]
        public List<NavTask>? Tasks { get; set; }
    }

    [EntitySet("testcontacts")]
    private class NavContact
    {
        [System.Text.Json.Serialization.JsonPropertyName("lastname")]
        public string? LastName { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("Contact_Tasks")]
        public List<NavTask>? Tasks { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("parentcustomerid_account")]
        public NavAccount? ParentAccount { get; set; }
    }

    [EntitySet("testtasks")]
    private class NavTask
    {
        [System.Text.Json.Serialization.JsonPropertyName("subject")]
        public string? Subject { get; set; }
    }

    private sealed class CapturingTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];
        public List<string?> Bodies { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            Bodies.Add(request.Content?.ReadAsStringAsync(ct).GetAwaiter().GetResult());
            return Task.FromResult(request.Url == "$batch"
                ? new DataverseResponse(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("--batchresponse_1--", System.Text.Encoding.UTF8, "multipart/mixed")
                })
                : DataverseResponse.Empty());
        }
    }

    private static async Task<System.Text.Json.Nodes.JsonObject> SentAsync(Func<DataverseClient, DeepInsertBuilder<NavAccount>> build)
    {
        var transport = new CapturingTransport();
        await build(new DataverseClient(transport)).ExecuteAsync(TestContext.Current.CancellationToken);
        return Assert.Single(transport.Requests).Payload!;
    }

    private static string[] Names(System.Text.Json.Nodes.JsonNode? array, string property)
        => array!.AsArray().Select(r => r![property]!.GetValue<string>()).ToArray();

    [Fact]
    public async Task WithRelated_CalledAgainForACollection_AddsToIt()
    {
        // The second call replaced the first, so its contact was never created.
        var sent = await SentAsync(c => c.DeepInsert(new NavAccount { Name = "p" })
            .WithRelated(new List<NavContact> { new() { LastName = "first" } }, "contact_customer_accounts")
            .WithRelated(a => a.Contacts, [new NavContact { LastName = "second" }]));

        Assert.Equal(["first", "second"], Names(sent["contact_customer_accounts"], "lastname"));
    }

    [Fact]
    public async Task RecordsHeldOnTheModels_AreSent_AtEveryLevel()
    {
        var parent = new NavAccount
        {
            Name = "p",
            Contacts = [new NavContact { LastName = "on the parent", Tasks = [new NavTask { Subject = "t1" }] }],
            PrimaryContact = new NavContact { LastName = "primary", Tasks = [new NavTask { Subject = "t2" }] },
        };
        var child = new NavContact { LastName = "k1", Tasks = [new NavTask { Subject = "t3" }, new NavTask { Subject = "t4" }] };

        var sent = await SentAsync(c => c.DeepInsert(parent).WithRelated(a => a.Contacts, [child]));

        var contacts = sent["contact_customer_accounts"]!.AsArray();
        Assert.Equal(["on the parent", "k1"], Names(contacts, "lastname"));
        Assert.Equal(["t1"], Names(contacts[0]!["Contact_Tasks"], "subject"));
        Assert.Equal(["t3", "t4"], Names(contacts[1]!["Contact_Tasks"], "subject"));
        Assert.Equal("primary", (string?)sent["primarycontactid"]!["lastname"]);
        Assert.Equal(["t2"], Names(sent["primarycontactid"]!["Contact_Tasks"], "subject"));
    }

    [Fact]
    public async Task NavigationProperties_ThatAreEmptyOrReadOnlyForCreate_AreLeftOut()
    {
        var sent = await SentAsync(c => c.DeepInsert(new NavAccount
        {
            Name = "p",
            Contacts = [],
            Tasks = [new NavTask { Subject = "read-only" }],
            PrimaryContact = new NavContact { LastName = "k", Tasks = [] },
        }));

        Assert.False(sent.ContainsKey("contact_customer_accounts"));
        Assert.False(sent.ContainsKey("Account_Tasks"));
        Assert.False(sent["primarycontactid"]!.AsObject().ContainsKey("Contact_Tasks"));
    }

    [Fact]
    public void ASingleValuedRelationship_GivenTwice_Throws()
    {
        var client = new DataverseClient(new CapturingTransport());

        var twice = Assert.Throws<ArgumentException>(() => client.DeepInsert(new NavAccount { Name = "p" })
            .WithRelated(a => a.PrimaryContact, new NavContact { LastName = "a" })
            .WithRelated(a => a.PrimaryContact, new NavContact { LastName = "b" }));
        var heldAndGiven = Assert.Throws<ArgumentException>(() => client.DeepInsert(new NavAccount { Name = "p", PrimaryContact = new NavContact() })
            .WithRelated(a => a.PrimaryContact, new NavContact { LastName = "b" }));

        Assert.Contains("given a related record twice", twice.Message);
        Assert.Contains("given a related record twice", heldAndGiven.Message);
    }

    [Fact]
    public void ARelationship_GivenARecordAndACollection_Throws()
    {
        var client = new DataverseClient(new CapturingTransport());

        var recordThenCollection = Assert.Throws<ArgumentException>(() => client.DeepInsert(new NavAccount { Name = "p" })
            .WithRelated(new NavContact(), "contact_customer_accounts")
            .WithRelated(new List<NavContact> { new() }, "contact_customer_accounts"));
        var collectionThenRecord = Assert.Throws<ArgumentException>(() => client.DeepInsert(new NavAccount { Name = "p", Contacts = [new NavContact()] })
            .WithRelated(new NavContact(), "contact_customer_accounts"));

        Assert.Contains("both a single related record and a collection", recordThenCollection.Message);
        Assert.Contains("both a single related record and a collection", collectionThenRecord.Message);
    }

    [Fact]
    public void ALookupAndANewRecord_ForOneNavigationProperty_Throw()
    {
        // Dataverse rejects the payload with HTTP 400 (checked 2026-12-02).
        var client = new DataverseClient(new CapturingTransport());
        var contactId = Guid.NewGuid();

        var onTheModel = Assert.Throws<ArgumentException>(() =>
            client.DeepInsert(new NavAccount { Name = "p", PrimaryContactId = contactId, PrimaryContact = new NavContact() }));
        var given = Assert.Throws<ArgumentException>(() => client.DeepInsert(new NavAccount { Name = "p", PrimaryContactId = contactId })
            .WithRelated(a => a.PrimaryContact, new NavContact()));

        Assert.Contains("NavAccount.PrimaryContact ('primarycontactid')", onTheModel.Message);
        Assert.Contains("existing one with its lookup", given.Message);
    }

    [Fact]
    public void ARecordThatHoldsItsParent_Throws()
    {
        var client = new DataverseClient(new CapturingTransport());
        var parent = new NavAccount { Name = "p" };
        var child = new NavContact { LastName = "k", ParentAccount = parent };

        var given = Assert.Throws<ArgumentException>(() => client.DeepInsert(parent).WithRelated(a => a.Contacts, [child]));
        parent.Contacts = [child];
        var held = Assert.Throws<ArgumentException>(() => client.DeepInsert(parent));

        Assert.Contains("holds itself", given.Message);
        Assert.Contains("holds itself", held.Message);
    }

    [Fact]
    public async Task ARelatedRecordGivenTwice_IsNotACycle()
    {
        // The same instance in two places creates two records; only a record that holds one of its own holders is a cycle.
        var shared = new NavContact { LastName = "same" };

        var sent = await SentAsync(c => c.DeepInsert(new NavAccount { Name = "p", PrimaryContact = shared, Contacts = [shared] }));

        Assert.Equal("same", (string?)sent["primarycontactid"]!["lastname"]);
        Assert.Equal(["same"], Names(sent["contact_customer_accounts"], "lastname"));
    }

    [Fact]
    public async Task AWithRelatedThatThrows_LeavesTheBuilderAsItWas()
    {
        var transport = new CapturingTransport();
        var builder = new DataverseClient(transport).DeepInsert(new NavAccount { Name = "p" })
            .WithRelated(a => a.Contacts, [new NavContact { LastName = "kept" }]);

        Assert.Throws<ArgumentException>(() => builder.WithRelated(new NavContact(), "contact_customer_accounts"));
        await builder.ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["kept"], Names(Assert.Single(transport.Requests).Payload!["contact_customer_accounts"], "lastname"));
    }

    [Fact]
    public async Task Batch_AddDeepInsert_SendsTheRecordsTheModelsHold_WithTheChildrenGiven()
    {
        var transport = new CapturingTransport();
        var parent = new NavAccount { Name = "p", Contacts = [new NavContact { LastName = "on the parent" }] };
        var child = new NavContact { LastName = "given", Tasks = [new NavTask { Subject = "t" }] };

        await new DataverseClient(transport).Batch().AddDeepInsert(parent, "contact_customer_accounts", child)
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(transport.Bodies)!;
        Assert.Contains("\"contact_customer_accounts\":[{\"lastname\":\"on the parent\"},{\"lastname\":\"given\",\"Contact_Tasks\":[{\"subject\":\"t\"}]}]", body);
    }
}
