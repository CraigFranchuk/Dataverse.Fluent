using System.Net;
using System.Text;
using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

public class AnnotationBuilderTests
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

    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");

    // Creates the annotation against an empty response and returns the request that was sent.
    private async Task<CapturedRequest> SendCreateAsync(Func<AnnotationBuilder, AnnotationBuilder> configure)
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await configure(client.Annotation()).CreateAsync();

        return Assert.Single(handler.Requests);
    }

    private static string? Property(CapturedRequest request, string name)
        => request.Json.TryGetProperty(name, out var value) ? value.ToString() : null;

    [Fact]
    public void Constructor_WithNullClient_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => new AnnotationBuilder(null!));
    }

    [Fact]
    public async Task Regarding_WithEntityTypeAndId_BindsToEntitySet()
    {
        var request = await SendCreateAsync(a => a.Regarding("account", AccountId).WithSubject("s"));

        Assert.Equal($"/accounts({AccountId})", Property(request, "objectid_account@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithGenericType_BindsToTypeEntitySet()
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithSubject("s"));

        Assert.Equal($"/testaccounts({AccountId})", Property(request, "objectid_testaccount@odata.bind"));
    }

    [Fact]
    public void Regarding_WithNullEntityType_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotation = client.Annotation();

        Assert.Throws<ArgumentNullException>(() => annotation.Regarding(null!, Guid.NewGuid()));
    }

    [Fact]
    public async Task WithFile_WithCustomMimeType_SendsThatMimeType()
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId)
            .WithFile("test.dat", Encoding.UTF8.GetBytes("Test file content"), "application/custom"));

        Assert.Equal("application/custom", Property(request, "mimetype"));
    }

    [Fact]
    public void WithFile_WithNullFileName_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var fileContent = Encoding.UTF8.GetBytes("Test");

        var annotation = client.Annotation();

        Assert.Throws<ArgumentNullException>(() => annotation.WithFile(null!, fileContent));
    }

    [Fact]
    public void WithFile_WithNullContent_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        Assert.Throws<ArgumentNullException>(() => annotation.WithFile("test.txt", (byte[])null!));
    }

    [Fact]
    public async Task WithFile_WithStream_SendsStreamContent()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("Stream content"));

        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithFile("test.txt", stream));

        Assert.Equal(Convert.ToBase64String(Encoding.UTF8.GetBytes("Stream content")), Property(request, "documentbody"));
    }

    [Fact]
    public void WithFile_WithNullStream_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        Assert.Throws<ArgumentNullException>(() => annotation.WithFile("test.txt", (Stream)null!));
    }

    [Fact]
    public async Task ReturnRepresentation_False_SendsNoPreferHeader()
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId)
            .ReturnRepresentation()
            .ReturnRepresentation(false));

        Assert.Null(request.Header("Prefer"));
    }

    [Fact]
    public async Task CreateAsync_WithoutRegarding_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation()
            .WithSubject("Test Subject");

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.CreateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CreateAsync_WithBasicAnnotation_SendsPostRequest()
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId)
            .WithSubject("Test Subject")
            .WithNoteText("Test note text"));

        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("/api/data/v9.2/annotations", request.Uri.AbsolutePath);
        Assert.Equal("Test Subject", Property(request, "subject"));
        Assert.Equal("Test note text", Property(request, "notetext"));
        Assert.Null(Property(request, "documentbody"));
        Assert.Null(Property(request, "isdocument"));
        Assert.Null(request.Header("Prefer"));
    }

    [Fact]
    public async Task CreateAsync_WithFile_SendsBase64EncodedContent()
    {
        var fileContent = Encoding.UTF8.GetBytes("Test file content");

        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId)
            .WithSubject("Document")
            .WithFile("test.txt", fileContent));

        Assert.Equal(Convert.ToBase64String(fileContent), Property(request, "documentbody"));
        Assert.Equal("test.txt", Property(request, "filename"));
        Assert.Equal("text/plain", Property(request, "mimetype")); // inferred from the extension
        Assert.True(request.Json.GetProperty("isdocument").GetBoolean());
    }

    [Fact]
    public async Task CreateAsync_WithReturnRepresentation_AddsPreferHeader()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();

        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.Created)
        {
            Content = new StringContent(
                $"{{\"annotationid\":\"{annotationId}\",\"subject\":\"Test\",\"notetext\":\"Note\"}}",
                Encoding.UTF8, "application/json")
        });

        var annotation = await client.Annotation()
            .Regarding<TestAccount>(AccountId)
            .WithSubject("Test")
            .WithNoteText("Note")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal("return=representation", Assert.Single(handler.Requests).Header("Prefer"));
        Assert.Equal(annotationId, annotation.AnnotationId);
        Assert.Equal("Test", annotation.Subject);
    }

    [Fact]
    public async Task UpdateAsync_WithoutAnnotationId_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation()
            .WithSubject("Updated Subject");

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.UpdateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateAsync_WithAnnotationId_SendsPatchRequest()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Annotation()
            .WithId(annotationId)
            .WithSubject("Updated Subject")
            .WithNoteText("Updated text")
            .UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Patch, request.Method);
        Assert.Equal($"/api/data/v9.2/annotations({annotationId})", request.Uri.AbsolutePath);
        Assert.Equal("*", request.Header("If-Match")); // update-only: never creates a note
        Assert.Equal("Updated Subject", Property(request, "subject"));
        Assert.Equal("Updated text", Property(request, "notetext"));
        Assert.Null(Property(request, "documentbody"));
    }

    [Fact]
    public async Task UpdateAsync_WithFile_UpdatesFileContent()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();
        var fileContent = Encoding.UTF8.GetBytes("Updated file content");
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Annotation()
            .WithId(annotationId)
            .WithFile("updated.pdf", fileContent)
            .UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(Convert.ToBase64String(fileContent), Property(request, "documentbody"));
        Assert.Equal("updated.pdf", Property(request, "filename"));
        Assert.Equal("application/pdf", Property(request, "mimetype"));
        Assert.True(request.Json.GetProperty("isdocument").GetBoolean());
    }

    [Fact]
    public async Task DeleteAsync_WithoutAnnotationId_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.DeleteAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DeleteAsync_WithAnnotationIdSet_SendsDeleteRequest()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Annotation().WithId(annotationId).DeleteAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"/api/data/v9.2/annotations({annotationId})", request.Uri.AbsolutePath);
    }

    [Fact]
    public async Task RetrieveAsync_WithoutAnnotationId_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.RetrieveAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RetrieveAsync_WithAnnotationIdSet_ReturnsAnnotation()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();

        handler.AddResponse(
            req => req.Method == HttpMethod.Get &&
                   req.RequestUri!.ToString().Contains($"/annotations({annotationId})"),
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"annotationid\":\"{annotationId}\",\"subject\":\"Test\"}}", 
                    Encoding.UTF8, "application/json")
            }
        );

        var annotation = await client.Annotation()
            .WithId(annotationId)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(annotation);
        Assert.Equal(annotationId, annotation.AnnotationId);
    }

    [Fact]
    public async Task DownloadFileAsync_WithoutAnnotationId_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.DownloadFileAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DownloadFileAsync_WithAnnotationIdSet_ReturnsFileContent()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();
        var fileContent = Encoding.UTF8.GetBytes("Test content");
        var base64Content = Convert.ToBase64String(fileContent);

        handler.AddResponse(
            req => req.Method == HttpMethod.Get &&
                   req.RequestUri!.ToString().Contains($"/annotations({annotationId})"),
            new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    $"{{\"filename\":\"doc.pdf\",\"mimetype\":\"application/pdf\",\"documentbody\":\"{base64Content}\"}}", 
                    Encoding.UTF8, "application/json")
            }
        );

        var (fileName, mimeType, content) = Assert.NotNull(await client.Annotation()
            .WithId(annotationId)
            .DownloadFileAsync(TestContext.Current.CancellationToken));

        Assert.Equal("doc.pdf", fileName);
        Assert.Equal("application/pdf", mimeType);
        Assert.Equal(fileContent, content);
    }

    [Fact]
    public async Task CreateAsync_WithAllFields_SendsCompletePayload()
    {
        var fileContent = Encoding.UTF8.GetBytes("Test content");

        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount>(AccountId)
            .WithSubject("Contract Document")
            .WithNoteText("Signed contract attached")
            .WithFile("contract.pdf", fileContent, "application/pdf")
            .ReturnRepresentation());

        Assert.Equal(
            ["documentbody", "filename", "isdocument", "mimetype", "notetext", "objectid_testaccount@odata.bind", "subject"],
            request.Json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("return=representation", request.Header("Prefer"));
    }

    [Fact]
    public async Task CreateAsync_WithAuthenticationToken_IncludesAuthorizationHeader()
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithSubject("Test"));

        Assert.Equal("Bearer test-token", request.Header("Authorization"));
    }

    [Fact]
    public async Task CreateAsync_SendsRequestToAnnotationsEndpoint()
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithSubject("Test"));

        Assert.Equal("https://test.crm.dynamics.com/api/data/v9.2/annotations", request.Uri.AbsoluteUri);
    }

    [Fact]
    public async Task CreateAsync_WithDataverseException_PropagatesError()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddResponse(
            req => true,
            new HttpResponseMessage(HttpStatusCode.BadRequest)
            {
                Content = new StringContent("{\"error\":{\"code\":\"0x80040217\",\"message\":\"Test error\"}}", Encoding.UTF8, "application/json")
            }
        );

        await Assert.ThrowsAsync<DataverseException>(
            () => client.Annotation()
                .Regarding<TestAccount>(accountId)
                .WithSubject("Test")
                .CreateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Client_Annotation_CreatesNewAnnotationBuilder()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation1 = client.Annotation();
        var annotation2 = client.Annotation();

        Assert.NotNull(annotation1);
        Assert.NotNull(annotation2);
        Assert.NotSame(annotation1, annotation2);
    }

    [Fact]
    public async Task Client_Annotation_WithAnnotationId_UsesProvidedId()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var annotationId = Guid.NewGuid();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Annotation(annotationId).DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal($"/api/data/v9.2/annotations({annotationId})", Assert.Single(handler.Requests).Uri.AbsolutePath);
    }

    #region Alternate Key Tests

    [Fact]
    public async Task Regarding_WithAlternateKeyString_BindsByAlternateKey()
    {
        var request = await SendCreateAsync(a => a.Regarding("account", "accountnumber", "ACC-001").WithSubject("s"));

        Assert.Equal("/accounts(accountnumber='ACC-001')", Property(request, "objectid_account@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithAlternateKey_ClearsEntityId()
    {
        // First set using ID, then switch to alternate key
        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount>(AccountId)
            .Regarding<TestAccount, string>(x => x.AccountNumber!, "ACC-001"));

        Assert.Equal("/testaccounts(accountnumber='ACC-001')", Property(request, "objectid_testaccount@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithEntityId_ClearsAlternateKey()
    {
        // First set using alternate key, then switch to ID
        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount, string>(x => x.AccountNumber!, "ACC-001")
            .Regarding<TestAccount>(AccountId));

        Assert.Equal($"/testaccounts({AccountId})", Property(request, "objectid_testaccount@odata.bind"));
    }

    [Fact]
    public void WithAlternateKey_WithoutPriorRegardingAlternateKey_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        Assert.Throws<InvalidOperationException>(() => 
            annotation.WithAlternateKey("somekey", "value"));
    }

    [Fact]
    public void WithAlternateKey_TypedExpression_WithoutPriorRegarding_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        Assert.Throws<InvalidOperationException>(() =>
            annotation.WithAlternateKey<TestAccount, string?>(a => a.AccountNumber, "value"));
    }

    [Fact]
    public async Task WithAlternateKey_TypedExpression_WithPriorRegarding_AddsKeyPart()
    {
        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount, string>(x => x.AccountNumber!, "ACC-001")
            .WithAlternateKey<TestAccount, string>(x => x.Name, "Test"));

        Assert.Equal("/testaccounts(accountnumber='ACC-001',name='Test')", Property(request, "objectid_testaccount@odata.bind"));
    }

    [Fact]
    public void WithAlternateKey_TypedExpression_WithNullExpression_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation()
            .Regarding<TestAccount, string?>(a => a.AccountNumber, "ACC-001");

        Assert.Throws<ArgumentNullException>(() =>
            annotation.WithAlternateKey<TestAccount, string>(null!, "value"));
    }

    [Fact]
    public void Regarding_TypedExpression_WithNullExpression_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation();

        Assert.Throws<ArgumentNullException>(() =>
            annotation.Regarding<TestAccount, string>(null!, "value"));
    }

    [Fact]
    public async Task CreateAsync_WithAlternateKey_SendsCorrectODataBind()
    {
        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount, string>(x => x.AccountNumber!, "ACC-001")
            .WithSubject("Test with Alternate Key"));

        Assert.Equal("/testaccounts(accountnumber='ACC-001')", Property(request, "objectid_testaccount@odata.bind"));
        Assert.Equal("Test with Alternate Key", Property(request, "subject"));
    }

    [Fact]
    public async Task CreateAsync_WithCompositeAlternateKey_SendsCorrectODataBind()
    {
        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount, string>(x => x.AccountNumber!, "ACC-001")
            .WithAlternateKey("customfield", "value")
            .WithSubject("Test with Composite Key"));

        Assert.Equal("/testaccounts(accountnumber='ACC-001',customfield='value')", Property(request, "objectid_testaccount@odata.bind"));
    }

    [Fact]
    public async Task CreateAsync_WithAlternateKeyAndFile_SendsCorrectRequest()
    {
        var fileContent = Encoding.UTF8.GetBytes("Test file");

        var request = await SendCreateAsync(a => a
            .Regarding<TestAccount, string>(x => x.AccountNumber!, "ACC-001")
            .WithSubject("Document with Alternate Key")
            .WithFile("test.txt", fileContent));

        Assert.Equal("/testaccounts(accountnumber='ACC-001')", Property(request, "objectid_testaccount@odata.bind"));
        Assert.Equal(Convert.ToBase64String(fileContent), Property(request, "documentbody"));
    }

    [Fact]
    public async Task CreateAsync_WithoutRegardingObjectId_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var annotation = client.Annotation()
            .WithSubject("Test");

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.CreateAsync(TestContext.Current.CancellationToken));
    }

    #endregion

    [Theory]
    [InlineData("report.pdf", "application/pdf")]
    [InlineData("letter.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("budget.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("deck.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation")]
    [InlineData("legacy.doc", "application/msword")]
    [InlineData("data.csv", "text/csv")]
    [InlineData("page.htm", "text/html")]
    [InlineData("photo.JPG", "image/jpeg")]          // extension match is case-insensitive
    [InlineData("photo.jpeg", "image/jpeg")]
    [InlineData("logo.svg", "image/svg+xml")]
    [InlineData("bundle.zip", "application/zip")]
    [InlineData("payload.json", "application/json")]
    [InlineData("clip.mp4", "video/mp4")]
    [InlineData("archive.tar.gz", "application/octet-stream")] // unknown extension
    [InlineData("README", "application/octet-stream")]         // no extension
    public async Task WithFile_InfersTheMimeTypeFromTheExtension(string fileName, string expected)
    {
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithFile(fileName, [1, 2, 3]));

        Assert.Equal(expected, Property(request, "mimetype"));
    }

    #region Regarding Entity Set Tests

    [Theory]
    [InlineData("account", "accounts")]
    [InlineData("opportunity", "opportunities")]     // consonant + y
    [InlineData("msdyn_journey", "msdyn_journeys")]  // vowel + y
    [InlineData("customeraddress", "customeraddresses")]
    [InlineData("fax", "faxes")]
    [InlineData("new_match", "new_matches")]
    [InlineData("new_wish", "new_wishes")]
    public async Task Regarding_WithEntityType_PluralizesTheEntitySetName(string entityType, string expectedEntitySet)
    {
        var request = await SendCreateAsync(a => a.Regarding(entityType, AccountId).WithSubject("s"));

        Assert.Equal($"/{expectedEntitySet}({AccountId})", Property(request, $"objectid_{entityType}@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithAlternateKey_PluralizesTheEntitySetName()
    {
        var request = await SendCreateAsync(a => a.Regarding("opportunity", "name", "BigDeal").WithSubject("s"));

        Assert.Equal("/opportunities(name='BigDeal')", Property(request, "objectid_opportunity@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithExplicitEntitySet_UsesIt()
    {
        var request = await SendCreateAsync(a => a.Regarding("new_widget", AccountId, entitySet: "new_widgetcollection").WithSubject("s"));

        Assert.Equal($"/new_widgetcollection({AccountId})", Property(request, "objectid_new_widget@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithAlternateKeyAndExplicitEntitySet_UsesIt()
    {
        var request = await SendCreateAsync(a => a.Regarding("new_widget", "new_code", "W-1", entitySet: "new_widgetcollection").WithSubject("s"));

        Assert.Equal("/new_widgetcollection(new_code='W-1')", Property(request, "objectid_new_widget@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithGenericType_UsesTheEntitySetAttribute()
    {
        var request = await SendCreateAsync(a => a.Regarding<Opportunity>(AccountId).WithSubject("s"));

        Assert.Equal($"/opportunities({AccountId})", Property(request, "objectid_opportunity@odata.bind"));
    }

    [Fact]
    public async Task Regarding_WithGenericTypeAndAlternateKey_UsesTheEntitySetAttribute()
    {
        var request = await SendCreateAsync(a => a.Regarding<Opportunity, string>(o => o.Name, "BigDeal").WithSubject("s"));

        Assert.Equal("/opportunities(name='BigDeal')", Property(request, "objectid_opportunity@odata.bind"));
    }

    [Fact]
    public void Regarding_WithGenericTypeWithoutAnEntitySet_Throws()
    {
        var handler = new TestHttpMessageHandler();
        var annotation = CreateTestClient(handler).Annotation();

        var ex = Assert.Throws<InvalidOperationException>(() => annotation.Regarding<Widget>(AccountId));
        Assert.Contains("EntitySet", ex.Message);
        Assert.Throws<InvalidOperationException>(() => annotation.Regarding<Widget, string>(w => w.Code, "W-1"));
    }

    [EntitySet("opportunities")]
    private class Opportunity
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string Name { get; set; } = "";
    }

    private class Widget
    {
        [System.Text.Json.Serialization.JsonPropertyName("new_code")]
        public string Code { get; set; } = "";
    }

    #endregion

    [Fact]
    public async Task CreateAsync_WithoutARepresentation_ReadsTheIdFromTheHeader()
    {
        // As Dataverse answers: 204 with no body, the new record's URL in OData-EntityId. The ID was Guid.Empty until 1.0.2.
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var noteId = Guid.Parse("22222222-2222-2222-2222-222222222222");
        var response = new HttpResponseMessage(HttpStatusCode.NoContent);
        response.Headers.Add("OData-EntityId", $"https://test.crm.dynamics.com/api/data/v9.2/annotations({noteId})");
        handler.AddResponse(_ => true, response);

        var note = await client.Annotation().Regarding("account", AccountId).WithSubject("s").CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(noteId, note.AnnotationId);
    }

    // ───────── #140: files ─────────

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"C:\docs\")]
    [InlineData("folder/")]
    public void WithFile_WithoutAName_Throws(string fileName)
    {
        var annotation = CreateTestClient(new TestHttpMessageHandler()).Annotation();

        Assert.Throws<ArgumentException>(() => annotation.WithFile(fileName, [1]));
        Assert.Throws<ArgumentException>(() => annotation.WithFile(fileName, new MemoryStream([1])));
    }

    [Theory]
    [InlineData(@"C:\docs\report.pdf")]
    [InlineData("/home/me/report.pdf")]
    [InlineData(@"..\up/report.pdf")]
    [InlineData("report.pdf")]
    public async Task WithFile_DropsTheDirectory(string fileName)
    {
        // Dataverse does not reject a path: it drops the separators, keeping "Cdocsreport.pdf".
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithFile(fileName, [1]));

        Assert.Equal("report.pdf", Property(request, "filename"));
        Assert.Equal("application/pdf", Property(request, "mimetype"));
    }

    [Fact]
    public async Task WithFile_WithEmptyContent_SendsAnEmptyFile()
    {
        // Dataverse keeps an empty attachment: the name, a size of 0 and no body (checked live, #140).
        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithFile("empty.txt", []));

        Assert.Equal("", Property(request, "documentbody"));
        Assert.Equal("empty.txt", Property(request, "filename"));
    }

    [Fact]
    public async Task WithFile_WithStream_ReadsItWhenTheRequestIsSent()
    {
        using var stream = new MemoryStream();
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));
        var annotation = CreateTestClient(handler).Annotation().Regarding<TestAccount>(AccountId).WithFile("late.txt", stream);

        stream.Write("written later"u8);
        stream.Position = 0;
        await annotation.CreateAsync(TestContext.Current.CancellationToken);

        Assert.Equal(Convert.ToBase64String("written later"u8.ToArray()), Property(Assert.Single(handler.Requests), "documentbody"));
        Assert.True(stream.CanRead); // not disposed: the stream belongs to the caller
    }

    [Fact]
    public async Task WithFile_WithStream_ReadsFromTheCurrentPosition()
    {
        using var stream = new MemoryStream("skip:keep"u8.ToArray()) { Position = 5 };

        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithFile("part.txt", stream));

        Assert.Equal(Convert.ToBase64String("keep"u8.ToArray()), Property(request, "documentbody"));
    }

    [Fact]
    public async Task WithFile_WithAStreamThatCannotSeek_SendsItAll()
    {
        var content = Enumerable.Range(0, 100_000).Select(i => (byte)i).ToArray();
        using var stream = new ForwardOnlyStream(content);

        var request = await SendCreateAsync(a => a.Regarding<TestAccount>(AccountId).WithFile("big.bin", stream));

        Assert.Equal(Convert.ToBase64String(content), Property(request, "documentbody"));
    }

    [Fact]
    public void WithFile_WithAStreamThatCannotBeRead_Throws()
    {
        var stream = new MemoryStream();
        stream.Dispose();

        Assert.Throws<ArgumentException>(() => CreateTestClient(new TestHttpMessageHandler()).Annotation().WithFile("x.txt", stream));
    }

    [Fact]
    public async Task WithFile_ThenWithoutFile_RemovesTheAttachment()
    {
        var request = await SendUpdateAsync(a => a.WithFile("a.txt", [1]).WithoutFile());

        Assert.Equal(["documentbody", "filename", "isdocument", "mimetype"], request.Json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.False(request.Json.GetProperty("isdocument").GetBoolean());
    }

    [Fact]
    public async Task WithoutFile_ThenWithFile_AttachesTheFile()
    {
        var request = await SendUpdateAsync(a => a.WithoutFile().WithFile("a.txt", [1]));

        Assert.Equal("a.txt", Property(request, "filename"));
        Assert.True(request.Json.GetProperty("isdocument").GetBoolean());
    }

    [Fact]
    public async Task WithoutFile_ClearsTheContentNameAndMimeType()
    {
        // Clearing documentbody alone leaves the name, and isdocument alone leaves the content (checked live, #140).
        var request = await SendUpdateAsync(a => a.WithoutFile());

        Assert.Equal(System.Text.Json.JsonValueKind.Null, request.Json.GetProperty("documentbody").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, request.Json.GetProperty("filename").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, request.Json.GetProperty("mimetype").ValueKind);
        Assert.False(request.Json.GetProperty("isdocument").GetBoolean());
    }

    [Fact]
    public async Task CreateAsync_WithoutFile_Throws()
    {
        var handler = new TestHttpMessageHandler();
        var annotation = CreateTestClient(handler).Annotation().Regarding<TestAccount>(AccountId).WithoutFile();

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.CreateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("WithoutFile", ex.Message);
        Assert.Empty(handler.Requests);
    }

    // ───────── #140: download ─────────

    private async Task<(string FileName, string MimeType, byte[] Content)?> DownloadAsync(string body)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });

        return await CreateTestClient(handler).Annotation(Guid.NewGuid()).DownloadFileAsync();
    }

    [Fact]
    public async Task DownloadFileAsync_WithoutAnAttachment_ReturnsNull()
    {
        Assert.Null(await DownloadAsync("""{"filename":null,"mimetype":null,"documentbody":null}"""));
    }

    [Fact]
    public async Task DownloadFileAsync_OfAnEmptyFile_ReturnsEmptyContent()
    {
        // As Dataverse stores a zero-byte attachment: the name and MIME type, but no body.
        var file = Assert.NotNull(await DownloadAsync("""{"filename":"empty.txt","mimetype":"text/plain","documentbody":null}"""));

        Assert.Equal("empty.txt", file.FileName);
        Assert.Equal("text/plain", file.MimeType);
        Assert.Empty(file.Content);
    }

    [Fact]
    public async Task DownloadFileAsync_WithoutAMimeType_ReportsOctetStream()
    {
        var file = Assert.NotNull(await DownloadAsync("""{"filename":"x.bin","mimetype":null,"documentbody":"AQ=="}"""));

        Assert.Equal("application/octet-stream", file.MimeType);
        Assert.Equal([1], file.Content);
    }

    [Fact]
    public async Task DownloadFileAsync_MatchesThePositionalPatternTheGuideShows()
    {
        var file = await DownloadAsync("""{"filename":"a.txt","mimetype":"text/plain","documentbody":"AQ=="}""");
        var none = await DownloadAsync("""{"filename":null,"mimetype":null,"documentbody":null}""");

        Assert.True(file is (var name, var mime, var content) && name == "a.txt" && mime == "text/plain" && content.Length == 1);
        Assert.False(none is (var _, var _, var _));
    }

    // ───────── #140: update sends what was set ─────────

    private async Task<CapturedRequest> SendUpdateAsync(Func<AnnotationBuilder, AnnotationBuilder> configure)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await configure(CreateTestClient(handler).Annotation(Guid.NewGuid())).UpdateAsync();

        return Assert.Single(handler.Requests);
    }

    [Fact]
    public async Task UpdateAsync_WithNull_ClearsTheField()
    {
        var request = await SendUpdateAsync(a => a.WithSubject(null).WithNoteText(null));

        Assert.Equal(System.Text.Json.JsonValueKind.Null, request.Json.GetProperty("subject").ValueKind);
        Assert.Equal(System.Text.Json.JsonValueKind.Null, request.Json.GetProperty("notetext").ValueKind);
    }

    [Fact]
    public async Task UpdateAsync_WithAnEmptyString_SendsIt()
    {
        var request = await SendUpdateAsync(a => a.WithSubject("").WithNoteText(""));

        Assert.Equal("", Property(request, "subject"));
        Assert.Equal("", Property(request, "notetext"));
    }

    [Fact]
    public async Task UpdateAsync_LeavesOutWhatWasNotSet()
    {
        var request = await SendUpdateAsync(a => a.WithNoteText("only this"));

        Assert.Equal(["notetext"], request.Json.EnumerateObject().Select(p => p.Name));
    }

    [Fact]
    public async Task UpdateAsync_WithRegarding_MovesTheNote()
    {
        // Dataverse moves a note to another record on a PATCH of the regarding binding (checked live, #140).
        var request = await SendUpdateAsync(a => a.Regarding("contact", AccountId));

        Assert.Equal(["objectid_contact@odata.bind"], request.Json.EnumerateObject().Select(p => p.Name));
        Assert.Equal($"/contacts({AccountId})", Property(request, "objectid_contact@odata.bind"));
    }

    [Fact]
    public async Task UpdateAsync_WithNothingSet_Throws()
    {
        var handler = new TestHttpMessageHandler();
        var annotation = CreateTestClient(handler).Annotation(Guid.NewGuid());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.UpdateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Nothing to update", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UpdateAsync_WithReturnRepresentation_Throws()
    {
        var handler = new TestHttpMessageHandler();
        var annotation = CreateTestClient(handler).Annotation(Guid.NewGuid()).WithSubject("s").ReturnRepresentation();

        await Assert.ThrowsAsync<InvalidOperationException>(() => annotation.UpdateAsync(TestContext.Current.CancellationToken));

        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task UpdateAsync_WithReturnRepresentationTurnedOff_Sends()
    {
        var request = await SendUpdateAsync(a => a.WithSubject("s").ReturnRepresentation(false));

        Assert.Equal("s", Property(request, "subject"));
    }

    [Fact]
    public async Task CreateAsync_WithAnId_CreatesTheNoteWithIt()
    {
        // Dataverse creates the note with the ID given in the body (checked live, #140).
        var noteId = Guid.NewGuid();

        var request = await SendCreateAsync(a => a.WithId(noteId).Regarding<TestAccount>(AccountId).WithSubject("s"));

        Assert.Equal(noteId.ToString(), Property(request, "annotationid"));
    }

    [Fact]
    public async Task CreateAsync_WithABadRegardingKey_DoesNotUseTheBuilder()
    {
        // A key Dataverse cannot take in a JSON body is rejected before the builder is used, so it can be corrected.
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));
        var annotation = CreateTestClient(handler).Annotation().Regarding("account", "accountnumber", "A#1").WithSubject("s");

        await Assert.ThrowsAsync<ArgumentException>(() => annotation.CreateAsync(TestContext.Current.CancellationToken));
        annotation.Regarding("account", "accountnumber", "A-1");
        await annotation.CreateAsync(TestContext.Current.CancellationToken);

        Assert.Single(handler.Requests);
    }

    // Reads like a network stream: no length, no seeking, and a few bytes at a time.
    private sealed class ForwardOnlyStream(byte[] content) : Stream
    {
        private int _position;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            var n = Math.Min(Math.Min(count, 1000), content.Length - _position);
            Array.Copy(content, _position, buffer, offset, n);
            _position += n;
            return n;
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
