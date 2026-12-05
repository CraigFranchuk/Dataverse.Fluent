using System.Net;

namespace Dataverse.Fluent.Tests.Builders;

public class AssociationBuilderTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private DataverseClient CreateTestClient(TestHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
        return new DataverseClient(BaseUrl, () => Task.FromResult("test-token"), httpClient);
    }

    // ───────────────────────── Associate with primary keys ─────────────────────────

    [Fact]
    public async Task AssociateAsync_WithPrimaryKeys_PostsCorrectRefUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains($"testaccounts({accountId})/contact_customer_accounts/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>(accountId)
            .Via("contact_customer_accounts")
            .To<TestContact>(contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AssociateAsync_WithPrimaryKeys_SendsCorrectODataIdPayload()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();

        string? capturedBody = null;
        handler.AddResponse(
            req =>
            {
                capturedBody = req.Content?.ReadAsStringAsync().Result;
                return req.Method == HttpMethod.Post &&
                       req.RequestUri!.ToString().Contains("/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>(accountId)
            .Via("contact_customer_accounts")
            .To<TestContact>(contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(capturedBody);
        Assert.Contains($"testcontacts({contactId})", capturedBody);
        Assert.Contains("@odata.id", capturedBody);
        Assert.Contains(BaseUrl, capturedBody);
    }

    [Fact]
    public async Task AssociateAsync_WithExplicitEntitySets_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains($"accounts({accountId})/contact_customer_accounts/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From("accounts", accountId)
            .Via("contact_customer_accounts")
            .To("contacts", contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    // ───────────────────────── Associate with alternate keys ─────────────────────────

    [Fact]
    public async Task AssociateAsync_WithSourceAlternateKey_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains("testaccounts(accountnumber='ACC-001')/contact_customer_accounts/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>("accountnumber", "ACC-001")
            .Via("contact_customer_accounts")
            .To<TestContact>(contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AssociateAsync_WithTargetAlternateKey_SendsCorrectODataIdPayload()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        string? capturedBody = null;
        handler.AddResponse(
            req =>
            {
                capturedBody = req.Content?.ReadAsStringAsync().Result;
                return req.Method == HttpMethod.Post &&
                       req.RequestUri!.ToString().Contains("/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>(accountId)
            .Via("contact_customer_accounts")
            .To<TestContact>("emailaddress1", "alice@example.com")
            .AssociateAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(capturedBody);
        Assert.Contains("testcontacts(emailaddress1='alice@example.com')", capturedBody);
    }

    [Fact]
    public async Task AssociateAsync_WithStronglyTypedAlternateKey_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains("testaccounts(accountnumber='ACC-002')");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount, string?>(a => a.AccountNumber, "ACC-002")
            .Via("contact_customer_accounts")
            .To<TestContact>(contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AssociateAsync_WithCompositeAlternateKey_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains("testaccounts(accountnumber='ACC-003',name='Contoso')");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>(new Dictionary<string, object>
            {
                { "accountnumber", "ACC-003" },
                { "name", "Contoso" }
            })
            .Via("contact_customer_accounts")
            .To<TestContact>(contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AssociateAsync_WithExplicitEntitySetAndAlternateKey_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains("accounts(accountnumber='ACC-004')/contact_customer_accounts/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From("accounts", "accountnumber", "ACC-004")
            .Via("contact_customer_accounts")
            .To("contacts", contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AssociateAsync_WithExplicitEntitySetAndCompositeKey_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains("accounts(accountnumber='ACC-005',name='Fabrikam')");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From("accounts", new Dictionary<string, object>
            {
                { "accountnumber", "ACC-005" },
                { "name", "Fabrikam" }
            })
            .Via("contact_customer_accounts")
            .To("contacts", contactId)
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AssociateAsync_WithBothAlternateKeys_PostsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        string? capturedBody = null;
        handler.AddResponse(
            req =>
            {
                capturedBody = req.Content?.ReadAsStringAsync().Result;
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Post &&
                       url.Contains("testaccounts(accountnumber='ACC-006')");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>("accountnumber", "ACC-006")
            .Via("contact_customer_accounts")
            .To<TestContact>("emailaddress1", "bob@example.com")
            .AssociateAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(capturedBody);
        Assert.Contains("testcontacts(emailaddress1='bob@example.com')", capturedBody);
    }

    // ───────────────────────── Disassociate collection-valued ─────────────────────────

    [Fact]
    public async Task DisassociateAsync_CollectionValued_DeletesCorrectRefUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        var contactId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Delete &&
                       url.Contains($"testaccounts({accountId})/contact_customer_accounts({contactId})/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>(accountId)
            .Via("contact_customer_accounts")
            .To<TestContact>(contactId)
            .DisassociateAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task DisassociateAsync_CollectionValuedWithAlternateKeys_DeletesCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddResponse(
            req =>
            {
                var url = req.RequestUri!.ToString();
                return req.Method == HttpMethod.Delete &&
                       url.Contains($"testaccounts({accountId})/contact_customer_accounts(emailaddress1='test@example.com')/$ref");
            },
            new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestAccount>(accountId)
            .Via("contact_customer_accounts")
            .To<TestContact>("emailaddress1", "test@example.com")
            .DisassociateAsync(TestContext.Current.CancellationToken);
    }

    // ───────────────────────── Associate single-valued ─────────────────────────

    [Fact]
    public async Task AssociateAsync_SingleValued_PostsTheTargetToTheRef()
    {
        // #143: the method was asserted nowhere. Dataverse sets the lookup with POST as with PUT (checked 2026-12-02, #136).
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestContact>(contactId)
            .ViaSingleValued("parentcustomerid_account")
            .To<TestAccount>(accountId)
            .AssociateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal($"/api/data/v9.2/testcontacts({contactId})/parentcustomerid_account/$ref", request.Uri.AbsolutePath);
        Assert.Equal($"https://test.crm.dynamics.com/api/data/v9.2/testaccounts({accountId})", request.Json.GetProperty("@odata.id").GetString());
    }

    // ───────────────────────── Disassociate single-valued ─────────────────────────

    [Fact]
    public async Task DisassociateAsync_SingleValued_DeletesTheRef_WithoutATarget()
    {
        // Until #139 a target was required here, although the request does not name one.
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var contactId = Guid.NewGuid();
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate()
            .From<TestContact>(contactId)
            .ViaSingleValued("parentcustomerid_account")
            .DisassociateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.Equal($"/api/data/v9.2/testcontacts({contactId})/parentcustomerid_account/$ref", request.Uri.AbsolutePath);
    }

    [Fact]
    public async Task DisassociateAsync_SingleValued_WithATarget_Throws_AndSendsNothing()
    {
        // The lookup is cleared whichever record it holds, so a target would suggest a check that does not happen.
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Associate()
            .From<TestContact>(Guid.NewGuid())
            .ViaSingleValued("parentcustomerid_account")
            .To<TestAccount>(Guid.NewGuid())
            .DisassociateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("takes no target", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DisassociateAsync_CollectionValued_WithoutATarget_Throws()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Associate()
            .From<TestAccount>(Guid.NewGuid())
            .Via("contact_customer_accounts")
            .DisassociateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Target entity must be specified", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task AssociateAsync_SingleValued_StillRequiresATarget()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => client.Associate()
            .From<TestContact>(Guid.NewGuid())
            .ViaSingleValued("parentcustomerid_account")
            .AssociateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("Target entity must be specified", ex.Message);
    }

    // ───────────────────────── Validation ─────────────────────────

    [Fact]
    public async Task AssociateAsync_WithoutSource_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Associate()
                .Via("contact_customer_accounts")
                .To<TestContact>(Guid.NewGuid())
                .AssociateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AssociateAsync_WithoutNavigation_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Associate()
                .From<TestAccount>(Guid.NewGuid())
                .To<TestContact>(Guid.NewGuid())
                .AssociateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AssociateAsync_WithoutTarget_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Associate()
                .From<TestAccount>(Guid.NewGuid())
                .Via("contact_customer_accounts")
                .AssociateAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Via_WithNullNavigationProperty_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().Via(null!));
    }

    [Fact]
    public void Via_WithEmptyNavigationProperty_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().Via(""));
    }

    [Fact]
    public void ViaSingleValued_WithNullNavigationProperty_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().ViaSingleValued(null!));
    }

    [Fact]
    public void From_WithEmptyEntitySet_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().From("", Guid.NewGuid()));
    }

    [Fact]
    public void To_WithEmptyEntitySet_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().To("", Guid.NewGuid()));
    }

    [Fact]
    public void From_WithEmptyAlternateKeyDict_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().From<TestAccount>(new Dictionary<string, object>()));
    }

    [Fact]
    public void To_WithNullAlternateKeyDict_ThrowsArgumentException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        Assert.Throws<ArgumentException>(() =>
            client.Associate().To<TestContact>((Dictionary<string, object>)null!));
    }

    [Fact]
    public async Task DisassociateAsync_WithoutSource_ThrowsInvalidOperationException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            client.Associate()
                .Via("contact_customer_accounts")
                .To<TestContact>(Guid.NewGuid())
                .DisassociateAsync(TestContext.Current.CancellationToken));
    }

    // ───────────────────────── Fluent chaining ─────────────────────────

    [Fact]
    public async Task Associate_FluentChaining_AllMethodsReturnSameBuilder()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddResponse(
            req => req.Method == HttpMethod.Post && req.RequestUri!.ToString().Contains("/$ref"),
            new HttpResponseMessage(HttpStatusCode.NoContent));

        // Verify fluent chaining compiles and executes without error
        await client.Associate()
            .From<TestAccount>(Guid.NewGuid())
            .Via("contact_customer_accounts")
            .To<TestContact>(Guid.NewGuid())
            .AssociateAsync(TestContext.Current.CancellationToken);
    }

    // ───────────────────────── Target addressed by alternate key ─────────────────────────

    [Theory]
    [InlineData("typed", "testcontacts(emailaddress1='a@example.com')")]
    [InlineData("typed composite", "testcontacts(emailaddress1='a@example.com',lastname='O''Neil')")]
    [InlineData("entity set", "contacts(emailaddress1='a@example.com')")]
    [InlineData("entity set composite", "contacts(emailaddress1='a@example.com',lastname='O''Neil')")]
    public async Task AssociateAsync_TargetByAlternateKey_SendsODataIdWithTheKey(string overload, string expectedTarget)
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));
        var keys = new Dictionary<string, object> { ["emailaddress1"] = "a@example.com", ["lastname"] = "O'Neil" };
        var accountId = Guid.NewGuid();

        var builder = client.Associate().From<TestAccount>(accountId).Via("contact_customer_accounts");
        builder = overload switch
        {
            "typed" => builder.To<TestContact, string?>(c => c.EmailAddress, "a@example.com"),
            "typed composite" => builder.To<TestContact>(keys),
            "entity set" => builder.To("contacts", "emailaddress1", "a@example.com"),
            "entity set composite" => builder.To("contacts", keys),
            _ => throw new ArgumentOutOfRangeException(nameof(overload))
        };
        await builder.AssociateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"/api/data/v9.2/testaccounts({accountId})/contact_customer_accounts/$ref", request.Uri.AbsolutePath);
        Assert.Equal($"{BaseUrl}/{expectedTarget}", request.Json.GetProperty("@odata.id").GetString());
    }

    // Dataverse does not URL-decode @odata.id, so a target's key is written as is; percent-encoded, it is not found
    // (checked 2026-12-02, #136).
    [Theory]
    [InlineData("a b")]
    [InlineData("50%")]
    [InlineData("a%20b")]
    [InlineData("a&b+c")]
    [InlineData("é日本")]
    public async Task AssociateAsync_TargetByAlternateKey_WritesTheValueAsIs(string value)
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));

        await client.Associate().From<TestAccount>(Guid.NewGuid()).Via("contact_customer_accounts")
            .To<TestContact>("emailaddress1", value).AssociateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"{BaseUrl}/testcontacts(emailaddress1='{value}')", request.Json.GetProperty("@odata.id").GetString());
    }

    [Fact]
    public async Task AssociateAsync_TargetByCompositeAlternateKey_WritesTheValuesAsIs()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));
        var keys = new Dictionary<string, object> { ["emailaddress1"] = "a b", ["lastname"] = "O'Neil & Co" };

        var builder = client.Associate().From<TestAccount>(Guid.NewGuid()).Via("contact_customer_accounts").To<TestContact>(keys);
        keys["lastname"] = "changed after To()";
        await builder.AssociateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"{BaseUrl}/testcontacts(emailaddress1='a b',lastname='O''Neil & Co')",
            request.Json.GetProperty("@odata.id").GetString());
    }

    [Theory]
    [InlineData("a#b")]
    [InlineData("a?b")]
    public async Task AssociateAsync_TargetKeyThatDataverseCannotReadInTheBody_Throws_AndSendsNothing(string value)
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => client.Associate().From<TestAccount>(Guid.NewGuid())
            .Via("contact_customer_accounts").To<TestContact>("emailaddress1", value)
            .AssociateAsync(TestContext.Current.CancellationToken));

        Assert.Contains("cannot be used to bind or link", ex.Message);
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task DisassociateAsync_TargetByAlternateKey_PercentEncodesTheValueInThePath()
    {
        // The disassociate puts the target's key in the URL, where # is addressable once encoded.
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddResponse(_ => true, new HttpResponseMessage(HttpStatusCode.NoContent));
        var accountId = Guid.NewGuid();

        await client.Associate().From<TestAccount>(accountId).Via("contact_customer_accounts")
            .To<TestContact>("emailaddress1", "a b#c").DisassociateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Delete, request.Method);
        Assert.EndsWith($"testaccounts({accountId})/contact_customer_accounts(emailaddress1='a%20b%23c')/$ref", request.Uri.AbsoluteUri);
    }

    [Fact]
    public void To_WithAKeyThatCannotBeUsedAnywhere_ThrowsAtOnce()
    {
        var builder = CreateTestClient(new TestHttpMessageHandler()).Associate().From<TestAccount>(Guid.NewGuid()).Via("nav");

        Assert.Throws<ArgumentException>(() => builder.To<TestContact>("emailaddress1", "a/b"));
        Assert.Throws<ArgumentException>(() => builder.To("contacts", new Dictionary<string, object> { ["k"] = "a\\b" }));
    }

    [Fact]
    public void To_WithInvalidAlternateKeyArguments_Throws()
    {
        var client = CreateTestClient(new TestHttpMessageHandler());
        var builder = client.Associate().From<TestAccount>(Guid.NewGuid()).Via("nav");

        Assert.Throws<ArgumentNullException>(() => builder.To<TestContact, string?>(null!, "x"));
        Assert.Throws<ArgumentException>(() => builder.To<TestContact>(new Dictionary<string, object>()));
        Assert.Throws<ArgumentException>(() => builder.To("contacts", new Dictionary<string, object>()));
        Assert.ThrowsAny<ArgumentException>(() => builder.To(" ", "emailaddress1", "x"));
        Assert.ThrowsAny<ArgumentException>(() => builder.To(" ", new Dictionary<string, object> { ["k"] = 1 }));
    }
}
