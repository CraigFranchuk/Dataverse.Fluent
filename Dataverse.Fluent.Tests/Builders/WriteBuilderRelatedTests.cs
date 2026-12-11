using System.Net;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// <c>WithRelated</c> on a write builder (#381): related records created with the record in one request, each written by
/// its own builder. For a create only; the records' builders are read when it is called, and consumed.
/// </summary>
public class WriteBuilderRelatedTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [DataverseEntity("incident", "incidents")]
    private sealed class Case
    {
        [JsonPropertyName("incidentid")]
        public Guid CaseId { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [DataverseLookup("customerid_account", "accounts")]
        public Guid? Customer { get; set; }

        [JsonPropertyName("incident_documents")]
        public List<Document>? Documents { get; set; }
    }

    [DataverseEntity("document", "documents")]
    private sealed class Document
    {
        [JsonPropertyName("documentid")]
        public Guid DocumentId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("stamp")]
        public string? Stamp { get; set; }

        [DataverseLookup("regardingid_incident", "incidents")]
        public Guid? RegardingCase { get; set; }

        [DataverseLookup("ownerid_account", "accounts")]
        public Guid? OwnerAccount { get; set; }

        [JsonPropertyName("document_notes")]
        public List<Note>? Notes { get; set; }
    }

    [DataverseEntity("note", "notes")]
    private sealed class Note
    {
        [JsonPropertyName("text")]
        public string? Text { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    private sealed class Employer
    {
        [JsonPropertyName("accountid")]
        public Guid AccountId { get; set; }

        [JsonPropertyName("externalid")]
        public string? ExternalId { get; set; }

        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private static DataverseClient Client(StubHandler primary)
        => new(new DataverseClientOptions { BaseUrl = BaseUrl, TokenProvider = () => Task.FromResult("t") },
            httpClient: null, primaryHandler: primary, logger: null);

    private static StubHandler Created()
        => new((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.NoContent);
            response.Headers.Add("OData-EntityId", $"{BaseUrl}/incidents({Guid.NewGuid()})");
            return response;
        });

    private static EntityWriteBuilder<Document> DocumentWrite(DataverseClient client, string name)
        => client.Entity<Document>().Set(d => d.Name, name);

    private static JsonArray Array(DataverseRequest request, string name = "incident_documents")
        => request.Payload![name]!.AsArray();

    // ────────── The payload ──────────

    [Fact]
    public void TheRelatedRecords_AreNestedUnderTheNavigation_EachAsItsBuilderWouldCreateIt()
    {
        using var client = Client(Created());

        var request = client.Entity<Case>()
            .Set(c => c.Title, "Broken")
            .WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf"), DocumentWrite(client, "b.pdf")])
            .ToCreateRequest();

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("incidents", request.Url);
        Assert.Equal("Broken", (string?)request.Payload!["title"]);
        var documents = Array(request);
        Assert.Equal(["a.pdf", "b.pdf"], documents.Select(d => (string?)d!["name"]));
        Assert.Equal(["name"], documents[0]!.AsObject().Select(p => p.Key));
    }

    [Fact]
    public void ByName_AndFromTheFirstStageOfTheEntityBuilder_NestsTheSameWay()
    {
        using var client = Client(Created());

        var byName = client.Entity<Case>().Set(c => c.Title, "x")
            .WithRelated("incident_documents", [DocumentWrite(client, "a.pdf")]).ToCreateRequest();
        var first = client.Entity<Case>()
            .WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf")]).ToCreateRequest();

        Assert.Equal("a.pdf", (string?)Array(byName)[0]!["name"]);
        Assert.Equal("a.pdf", (string?)Array(first)[0]!["name"]);
    }

    [Fact]
    public void TheParentBindsALookupByAlternateKey_AndCreatesRelatedRecords()
    {
        using var client = Client(Created());

        var request = client.Entity<Case>()
            .Set(c => c.Title, "Broken")
            .SetLookupByAlternateKey(c => c.Customer, (Employer e) => e.ExternalId, "E-1")
            .WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf")])
            .ToCreateRequest();

        Assert.Equal("/accounts(externalid='E-1')", (string?)request.Payload!["customerid_account@odata.bind"]);
        Assert.Single(Array(request));
    }

    [Fact]
    public void ARelatedRecord_KeepsItsOwnLookupsNullsAndReadOnlyRules()
    {
        using var client = Client(Created());
        var account = Guid.NewGuid();
        var withStamp = new Document { Name = "c.pdf", Description = "d", Stamp = "server-side" };

        var request = client.Entity<Case>()
            .Set(c => c.Title, "x")
            .WithRelated(c => c.Documents,
            [
                client.Entity<Document>().Set(d => d.Name, "a.pdf").Set(d => d.Description, null).SetLookupByAlternateKey(d => d.OwnerAccount, (Employer e) => e.ExternalId, "E-2"),
                client.Entity<Document>().SetLookup(d => d.OwnerAccount, account),
                client.Entity<Document>().SetFrom(withStamp)
            ])
            .ToCreateRequest();

        var documents = Array(request);
        Assert.Null(documents[0]!["description"]);
        Assert.True(documents[0]!.AsObject().ContainsKey("description")); // an explicit null is sent
        Assert.Equal("/accounts(externalid='E-2')", (string?)documents[0]!["ownerid_account@odata.bind"]);
        Assert.Equal($"/accounts({account})", (string?)documents[1]!["ownerid_account@odata.bind"]);
        Assert.Equal("c.pdf", (string?)documents[2]!["name"]);
        Assert.False(documents[2]!.AsObject().ContainsKey("stamp")); // read-only for a create
    }

    [Fact]
    public void ARelatedRecord_CanHaveRelatedRecordsOfItsOwn()
    {
        using var client = Client(Created());
        var document = client.Entity<Document>().Set(d => d.Name, "a.pdf")
            .WithRelated(d => d.Notes, [client.Entity<Note>().Set(n => n.Text, "n1"), client.Entity<Note>().Set(n => n.Text, "n2")]);

        var request = client.Entity<Case>().Set(c => c.Title, "x").WithRelated(c => c.Documents, [document]).ToCreateRequest();

        var notes = request.Payload!["incident_documents"]![0]!["document_notes"]!.AsArray();
        Assert.Equal(["n1", "n2"], notes.Select(n => (string?)n!["text"]));
    }

    [Fact]
    public void RecordsForOneNavigation_AddUpOverCalls()
    {
        using var client = Client(Created());

        var request = client.Entity<Case>()
            .WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf")])
            .WithRelated("incident_documents", [DocumentWrite(client, "b.pdf"), DocumentWrite(client, "c.pdf")])
            .ToCreateRequest();

        Assert.Equal(["a.pdf", "b.pdf", "c.pdf"], Array(request).Select(d => (string?)d!["name"]));
    }

    [Fact]
    public void AnEmptyCollection_AddsNothing()
    {
        using var client = Client(Created());

        var request = client.Entity<Case>().Set(c => c.Title, "x").WithRelated(c => c.Documents, []).ToCreateRequest();

        Assert.False(request.Payload!.ContainsKey("incident_documents"));
    }

    [Fact]
    public void TheRelatedBuilders_AreReadWhenCalled_ASequenceOnce_AndConsumed()
    {
        using var client = Client(Created());
        var reads = 0;
        IEnumerable<EntityWriteBuilder<Document>> Lazy()
        {
            reads++;
            yield return DocumentWrite(client, "a.pdf");
        }

        var parent = client.Entity<Case>().WithRelated(c => c.Documents, Lazy());
        var request = parent.ToCreateRequest();

        Assert.Equal(1, reads);
        Assert.Single(Array(request));
    }

    [Fact]
    public void ARelatedBuilder_ChangedAfterTheCall_DoesNotChangeTheRequest_AndCannotBeUsedAgain()
    {
        using var client = Client(Created());
        var document = DocumentWrite(client, "a.pdf");
        var parent = client.Entity<Case>().WithRelated(c => c.Documents, [document]);

        var ex = Assert.Throws<InvalidOperationException>(() => document.Set(d => d.Name, "b.pdf").ToCreateRequest());

        Assert.Contains("already been executed", ex.Message);
        Assert.Equal("a.pdf", (string?)Array(parent.ToCreateRequest())[0]!["name"]);
    }

    [Fact]
    public async Task CreateAsync_SendsOnePostWithTheRelatedRecords()
    {
        string? sent = null;
        var primary = new StubHandler((request, _) =>
        {
            sent = request.Content!.ReadAsStringAsync().GetAwaiter().GetResult();
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        });
        using var client = Client(primary);

        await client.Entity<Case>().Set(c => c.Title, "x")
            .WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf"), DocumentWrite(client, "b.pdf")]).CreateAsync(Ct);

        var request = Assert.Single(primary.Requests);
        Assert.Equal($"{BaseUrl}/incidents", request.RequestUri!.ToString());
        var body = JsonNode.Parse(sent!)!;
        Assert.Equal(2, body["incident_documents"]!.AsArray().Count);
    }

    // ────────── Only a create ──────────

    [Fact]
    public async Task AnUpdateOrUpsert_WithRelatedRecords_Throws_AndSendsNothing()
    {
        var primary = Created();
        using var client = Client(primary);
        var id = Guid.NewGuid();
        EntityWriteBuilder<Case> Parent() => client.Entity<Case>(id).Set(c => c.Title, "x").WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf")]);

        Assert.Contains("only with a create", Assert.Throws<InvalidOperationException>(() => Parent().ToUpdateRequest()).Message);
        Assert.Throws<InvalidOperationException>(() => Parent().ToUpsertRequest());
        await Assert.ThrowsAsync<InvalidOperationException>(() => Parent().UpdateAsync(Ct));
        await Assert.ThrowsAsync<InvalidOperationException>(() => Parent().UpsertAsync(ct: Ct));
        Assert.Empty(primary.Requests);
    }

    // ────────── What a related record may not be ──────────

    [Fact]
    public void ARelatedRecord_AddressedByAnIdAlternateKeyOrReference_Throws()
    {
        using var client = Client(Created());
        var batch = client.Batch().Add(client.Entity<Case>().Set(c => c.Title, "x").ToCreateRequest(), out var reference);

        var byId = client.Entity<Document>(Guid.NewGuid()).Set(d => d.Name, "a");
        var byKey = client.Entity<Document>().UsingAlternateKey("name", "k").Set(d => d.Description, "a");
        var byReference = client.Entity<Document>().WithReference(reference).Set(d => d.Name, "a");

        foreach (var document in new[] { byId, byKey, byReference })
        {
            var ex = Assert.Throws<ArgumentException>(() => client.Entity<Case>().WithRelated(c => c.Documents, [document]));
            Assert.Contains("cannot be addressed", ex.Message);
        }

        Assert.NotNull(batch);
    }

    [Fact]
    public void ARelatedRecord_WithAnOptionForARequestOfItsOwn_Throws()
    {
        using var client = Client(Created());
        var builders = new[]
        {
            client.Entity<Document>().Set(d => d.Name, "a").WithETag("W/\"1\""),
            client.Entity<Document>().Set(d => d.Name, "a").WithPrefer("odata.include-annotations=*"),
            client.Entity<Document>().Set(d => d.Name, "a").ReturnRepresentation(),
            client.Entity<Document>().Set(d => d.Name, "a").ReturnMinimal(),
            client.Entity<Document>().Set(d => d.Name, "a").ReturnRepresentation(d => d.Name),
        };

        foreach (var document in builders)
        {
            var ex = Assert.Throws<ArgumentException>(() => client.Entity<Case>().WithRelated(c => c.Documents, [document]));
            Assert.Contains("does not have", ex.Message);
        }
    }

    [Fact]
    public void ANullRecord_TheSameBuilderTwice_ABuilderAlreadyUsed_AndTheParentItself_Throw()
    {
        using var client = Client(Created());
        var document = DocumentWrite(client, "a.pdf");
        var used = DocumentWrite(client, "b.pdf");
        used.ToCreateRequest();

        Assert.Throws<ArgumentException>(() => client.Entity<Case>().WithRelated(c => c.Documents, [DocumentWrite(client, "a"), null!]));
        Assert.Contains("twice", Assert.Throws<ArgumentException>(() => client.Entity<Case>().WithRelated(c => c.Documents, [document, document])).Message);
        Assert.Contains("already been executed", Assert.Throws<InvalidOperationException>(() => client.Entity<Case>().WithRelated(c => c.Documents, [used])).Message);
        Assert.Throws<ArgumentNullException>(() => client.Entity<Case>().WithRelated(c => c.Documents, (IEnumerable<EntityWriteBuilder<Document>>)null!));
        var parent = client.Entity<Case>().Set(c => c.Title, "x");
        Assert.Throws<ArgumentException>(() => parent.WithRelated("incident_documents", new[] { parent }));
    }

    [Fact]
    public void ACallThatThrows_LeavesTheParentAndTheRecordsBuildersAsTheyWere()
    {
        using var client = Client(Created());
        var good = DocumentWrite(client, "a.pdf");
        var bad = client.Entity<Document>(Guid.NewGuid()).Set(d => d.Name, "b");
        var parent = client.Entity<Case>().Set(c => c.Title, "x");

        Assert.Throws<ArgumentException>(() => parent.WithRelated(c => c.Documents, [good, bad]));

        Assert.Single(parent.WithRelated(c => c.Documents, [good]).ToCreateRequest().Payload!["incident_documents"]!.AsArray());
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("incident_documents@odata.bind")]
    public void ABlankOrQualifiedName_Throws(string name)
    {
        using var client = Client(Created());

        Assert.Throws<ArgumentException>(() => client.Entity<Case>().WithRelated<Document>(name, [DocumentWrite(client, "a")]));
    }

    [Fact]
    public void AnythingElseThanANavigationProperty_Throws()
    {
        using var client = Client(Created());

        // The typed Title is a string, an IEnumerable<char>: it compiles, and the model says it is a column.
        var ex = Assert.Throws<ArgumentException>(() => client.Entity<Case>().WithRelated<char>(c => c.Title, []));

        Assert.Contains("not a navigation property", ex.Message);
    }

    // ────────── Against the record's own writes to the navigation ──────────

    [Fact]
    public void ANavigation_AlreadyWrittenWithSetOrLinkedByALookup_Throws()
    {
        using var client = Client(Created());

        var set = client.Entity<Case>().Set("incident_documents", new JsonArray());
        var bound = client.Entity<Case>().Set("incident_documents@odata.bind", "/x(1)");

        Assert.Throws<ArgumentException>(() => set.WithRelated(c => c.Documents, [DocumentWrite(client, "a")]));
        Assert.Throws<ArgumentException>(() => bound.WithRelated(c => c.Documents, [DocumentWrite(client, "a")]));
    }

    [Fact]
    public void SetOnANavigation_ThatHasRelatedRecords_Throws()
    {
        using var client = Client(Created());
        var parent = client.Entity<Case>().WithRelated(c => c.Documents, [DocumentWrite(client, "a")]);

        Assert.Throws<InvalidOperationException>(() => parent.Set("incident_documents", new JsonArray()));
        Assert.Throws<InvalidOperationException>(() => parent.Set("incident_documents@odata.bind", "/x(1)"));
        parent.Set("title", "fine");
    }

    // ────────── In a batch ──────────

    [Fact]
    public void TheRequest_JoinsABatchChangeset()
    {
        using var client = Client(Created());

        var batch = client.Batch().Add(client.Entity<Case>().Set(c => c.Title, "x")
            .WithRelated(c => c.Documents, [DocumentWrite(client, "a.pdf")]).ToCreateRequest(), out var created);

        Assert.True(created.ContentId > 0);
        Assert.NotNull(batch);
    }

    [Fact]
    public async Task ARelatedRecord_BoundToAnEarlierOperationOfTheChangeset_IsAccepted_ButNotSentOnItsOwn()
    {
        using var client = Client(Created());
        var batch = client.Batch().Add(client.Entity<Employer>().Set(e => e.Name, "Contoso").ToCreateRequest(), out var account);
        EntityWriteBuilder<Case> Parent() => client.Entity<Case>().Set(c => c.Title, "x")
            .WithRelated(c => c.Documents, [client.Entity<Document>().Set(d => d.Name, "a").SetLookup(d => d.OwnerAccount, account)]);

        batch.Add(Parent().ToCreateRequest(), out var created); // the reference is one the changeset holds

        Assert.True(created.ContentId > account.ContentId);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Parent().CreateAsync(Ct));
    }

    [Fact]
    public async Task ARelatedRecord_BoundToAReference_CannotBeSentOnItsOwn()
    {
        using var client = Client(Created());
        client.Batch().Add(client.Entity<Employer>().Set(e => e.Name, "Contoso").ToCreateRequest(), out var account);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Entity<Case>().Set(c => c.Title, "x")
            .WithRelated(c => c.Documents, [client.Entity<Document>().Set(d => d.Name, "a").SetLookup(d => d.OwnerAccount, account)])
            .CreateAsync(Ct));

        Assert.Contains("batch reference", ex.Message);
    }

    [Fact]
    public void ARelatedRecord_BoundToAReferenceOutsideTheChangeset_IsRefusedByTheBatch()
    {
        using var client = Client(Created());
        var batch = client.Batch().Add(client.Entity<Employer>().Set(e => e.Name, "Contoso").ToCreateRequest(), out var account);
        batch.NewChangeset();

        var request = client.Entity<Case>().Set(c => c.Title, "x")
            .WithRelated(c => c.Documents, [client.Entity<Document>().Set(d => d.Name, "a").SetLookup(d => d.OwnerAccount, account)])
            .ToCreateRequest();

        var ex = Assert.Throws<ArgumentException>(() => batch.Add(request));
        Assert.Contains("not an operation in the current changeset", ex.Message);
    }
}
