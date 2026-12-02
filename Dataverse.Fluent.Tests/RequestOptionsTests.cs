using System.Net;
using System.Text;
using System.Text.Json.Nodes;

namespace Dataverse.Fluent.Tests;

public class RequestOptionsTests
{
    private const string BaseUrl = "https://test.crm.dynamics.com/api/data/v9.2";

    private static readonly Guid UserObjectId = Guid.Parse("aaaaaaaa-0000-1111-2222-bbbbbbbbbbbb");
    private static readonly Guid SystemUserId = Guid.Parse("00aa00aa-bb11-cc22-dd33-44ee44ee44ee");

    // ────────── Headers ──────────

    [Theory]
    [InlineData(BusinessLogicBypass.CustomSync, "CustomSync")]
    [InlineData(BusinessLogicBypass.CustomAsync, "CustomAsync")]
    [InlineData(BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync, "CustomSync,CustomAsync")]
    public async Task BypassBusinessLogic_SendsTheBypassHeader(BusinessLogicBypass bypass, string expected)
    {
        var request = await SendOneAsync(o => o.BypassBusinessLogic = bypass);

        Assert.Equal(expected, request.Headers["MSCRM.BypassBusinessLogicExecution"]);
    }

    [Fact]
    public async Task EachOption_SendsItsDocumentedHeader()
    {
        var step1 = Guid.Parse("45e0c603-0d0b-466e-a286-d7fc1cda8361");
        var step2 = Guid.Parse("d5370603-e4b9-4b92-b765-5966492a4fd7");

        var request = await SendOneAsync(o =>
        {
            o.BypassPluginStepIds.Add(step1);
            o.BypassPluginStepIds.Add(step2);
            o.BypassPowerAutomateFlows = true;
            o.DetectDuplicates = true;
            o.SolutionUniqueName = "ExampleSolution";
            o.CallerObjectId = UserObjectId;
            o.Headers["MSCRM.SessionToken"] = "207:8#142792105#7=-1";
        });

        Assert.Equal($"{step1},{step2}", request.Headers["MSCRM.BypassBusinessLogicExecutionStepIds"]);
        Assert.Equal("true", request.Headers["MSCRM.SuppressCallbackRegistrationExpanderJob"]);
        Assert.Equal("false", request.Headers["MSCRM.SuppressDuplicateDetection"]);
        Assert.Equal("ExampleSolution", request.Headers["MSCRM.SolutionUniqueName"]);
        Assert.Equal(UserObjectId.ToString(), request.Headers["CallerObjectId"]);
        Assert.Equal("207:8#142792105#7=-1", request.Headers["MSCRM.SessionToken"]);
        Assert.False(request.Headers.ContainsKey("MSCRMCallerID"));
        Assert.False(request.Headers.ContainsKey("MSCRM.BypassBusinessLogicExecution"));
    }

    [Fact]
    public async Task CallerSystemUserId_SendsTheLegacyImpersonationHeader()
    {
        var request = await SendOneAsync(o => o.CallerSystemUserId = SystemUserId);

        Assert.Equal(SystemUserId.ToString(), request.Headers["MSCRMCallerID"]);
        Assert.False(request.Headers.ContainsKey("CallerObjectId"));
    }

    [Fact]
    public async Task DuplicateStepIds_AreSentOnce()
    {
        var step = Guid.NewGuid();

        var request = await SendOneAsync(o =>
        {
            o.BypassPluginStepIds.Add(step);
            o.BypassPluginStepIds.Add(step);
        });

        Assert.Equal(step.ToString(), request.Headers["MSCRM.BypassBusinessLogicExecutionStepIds"]);
    }

    // ────────── Scope ──────────

    [Fact]
    public async Task Headers_ApplyToEveryKindOfRequest()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.CallerObjectId = UserObjectId);
        var ct = TestContext.Current.CancellationToken;

        await client.Query<TestAccount>().GetListAsync(ct);
        await client.Entity<TestAccount>().Set(a => a.Name, "Contoso").CreateAsync(ct);
        await client.Entity<TestAccount>(Guid.NewGuid()).Set(a => a.Name, "Fabrikam").UpdateAsync(ct);
        await client.Entity<TestAccount>(Guid.NewGuid()).DeleteAsync(ct);
        await client.Transport.ExecuteRequestAsync(HttpMethod.Post, "WhoAmI", ct: ct);

        Assert.Equal(5, transport.Requests.Count);
        Assert.All(transport.Requests, r => Assert.Equal(UserObjectId.ToString(), r.Headers["CallerObjectId"]));
    }

    [Fact]
    public async Task BuilderHeaders_AreKept_AlongsideTheScopedHeaders()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.DetectDuplicates = true);

        await client.Entity<TestAccount>(Guid.NewGuid()).Set(a => a.Name, "x").ReturnRepresentation().UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("*", request.Headers["If-Match"]);
        Assert.Equal("return=representation", request.Headers["Prefer"]);
        Assert.Equal("false", request.Headers["MSCRM.SuppressDuplicateDetection"]);
    }

    [Fact]
    public async Task AHeaderTheRequestSets_TakesPrecedence()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.SolutionUniqueName = "Default");

        await client.Transport.ExecuteRequestAsync(HttpMethod.Post, "webresourceset",
            headers: new Dictionary<string, string> { ["mscrm.solutionuniquename"] = "Override" },
            ct: TestContext.Current.CancellationToken);

        Assert.Equal("Override", Assert.Single(transport.Requests).Headers["MSCRM.SolutionUniqueName"]);
    }

    // ────────── Prefer (#77) ──────────

    [Fact]
    public async Task APreferenceInTheOptions_IsKept_WhenTheBuilderSendsItsOwn()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.Headers["Prefer"] = "odata.include-annotations=\"*\"");
        var ct = TestContext.Current.CancellationToken;

        await client.Query<TestAccount>().GetListAsync(ct);
        await client.Query<TestAccount>().GetAllAsync(pageSize: 10, ct);
        await client.Entity<TestAccount>(Guid.NewGuid()).Set(a => a.Name, "x").ReturnRepresentation().UpdateAsync(ct);

        Assert.Equal("odata.include-annotations=\"*\"", transport.Requests[0].Headers["Prefer"]);
        Assert.Equal("odata.include-annotations=\"*\",odata.maxpagesize=10", transport.Requests[1].Headers["Prefer"]);
        Assert.Equal("odata.include-annotations=\"*\",return=representation", transport.Requests[2].Headers["Prefer"]);
    }

    [Theory]
    // A preference the request names replaces the same one from the options; the others are kept.
    [InlineData("return=minimal,odata.maxpagesize=50", "return=representation", "odata.maxpagesize=50,return=representation")]
    [InlineData("odata.maxpagesize=50", "ODATA.MAXPAGESIZE=10", "ODATA.MAXPAGESIZE=10")]
    [InlineData("odata.continue-on-error", "odata.continue-on-error", "odata.continue-on-error")]
    // A comma inside a quoted value does not end the preference.
    [InlineData("odata.include-annotations=\"a,b\", respond-async", "odata.maxpagesize=10", "odata.include-annotations=\"a,b\",respond-async,odata.maxpagesize=10")]
    // Annotations add up, and "*" covers any list.
    [InlineData("odata.include-annotations=\"a,b\"", "odata.include-annotations=\"b,c\",odata.maxpagesize=10", "odata.include-annotations=\"a,b,c\",odata.maxpagesize=10")]
    [InlineData("odata.include-annotations=\"*\"", "odata.include-annotations=\"b\"", "odata.include-annotations=\"*\"")]
    [InlineData("odata.include-annotations=\"a\"", "odata.include-annotations=*", "odata.include-annotations=\"*\"")]
    public async Task PreferValues_AreCombinedByPreference(string fromOptions, string fromRequest, string expected)
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.Headers["Prefer"] = fromOptions);

        await client.Transport.ExecuteRequestAsync(HttpMethod.Get, "testaccounts",
            headers: new Dictionary<string, string> { ["prefer"] = fromRequest },
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(expected, Assert.Single(transport.Requests).Headers["Prefer"]);
    }

    [Fact]
    public async Task NestedOptions_SeeThePreferenceTheyChange()
    {
        // The delegate receives the current Prefer value (#81), so it can add to it or replace it.
        var transport = new FakeTransport();
        var annotated = new DataverseClient(transport).WithOptions(o => o.Headers["Prefer"] = "odata.include-annotations=\"a\"");
        var ct = TestContext.Current.CancellationToken;

        await annotated.WithOptions(o => o.Headers["Prefer"] += ",odata.maxpagesize=100").Query<TestAccount>().GetListAsync(ct);
        await annotated.WithOptions(o => o.Headers["Prefer"] = "odata.maxpagesize=100").Query<TestAccount>().GetListAsync(ct);

        Assert.Equal("odata.include-annotations=\"a\",odata.maxpagesize=100", transport.Requests[0].Headers["Prefer"]);
        Assert.Equal("odata.maxpagesize=100", transport.Requests[1].Headers["Prefer"]);
    }

    [Fact]
    public async Task Batch_APreferenceInTheOptions_IsKeptInAPartThatSendsItsOwn()
    {
        var (client, handler) = CreateHttpClient();
        var scoped = client.WithOptions(o => o.Headers["Prefer"] = "odata.include-annotations=\"*\"");
        var update = scoped.Entity<TestAccount>(Guid.NewGuid()).Set(a => a.Name, "x").ReturnRepresentation().ToUpdateRequest();

        await scoped.Batch().Add(update).ContinueOnError().ExecuteAsync(TestContext.Current.CancellationToken);

        var batch = Assert.Single(handler.Requests);
        Assert.Contains("Prefer: odata.include-annotations=\"*\",return=representation\r\n", batch.Body!);
        Assert.Equal("odata.include-annotations=\"*\",odata.continue-on-error", batch.Header("Prefer"));
    }

    [Fact]
    public async Task TheOriginalClient_IsUnchanged()
    {
        var transport = new FakeTransport();
        var original = new DataverseClient(transport);
        _ = original.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync);

        await original.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("MSCRM.BypassBusinessLogicExecution", Assert.Single(transport.Requests).Headers.Keys);
    }

    [Fact]
    public async Task TheCallersRequest_IsNotModified()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.BypassPowerAutomateFlows = true);
        var request = new DataverseRequest(HttpMethod.Get, "testaccounts");

        using var response = await client.Transport.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Empty(request.Headers);
        Assert.Equal("true", Assert.Single(transport.Requests).Headers["MSCRM.SuppressCallbackRegistrationExpanderJob"]);
    }

    [Fact]
    public async Task OptionsChangedAfterwards_DoNotAffectTheClient()
    {
        var transport = new FakeTransport();
        var options = new DataverseRequestOptions { SolutionUniqueName = "First" };
        var client = new DataverseClient(transport).WithOptions(options);

        options.SolutionUniqueName = "Second";
        options.CallerObjectId = UserObjectId;
        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("First", request.Headers["MSCRM.SolutionUniqueName"]);
        Assert.False(request.Headers.ContainsKey("CallerObjectId"));
    }

    [Fact]
    public void NoOptions_ReturnsTheSameClient()
    {
        var client = new DataverseClient(new FakeTransport());

        Assert.Same(client, client.WithOptions(_ => { }));
    }

    [Fact]
    public void TheReturnedClient_SharesTheTransportsBaseUrl()
    {
        var client = new DataverseClient(new FakeTransport()).WithOptions(o => o.DetectDuplicates = true);

        Assert.Equal(BaseUrl, client.Transport.BaseUrl);
    }

    [Fact]
    public async Task NestedOptions_AreMerged_AndTheNewerValueWins()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport)
            .WithOptions(o =>
            {
                o.BypassBusinessLogic = BusinessLogicBypass.CustomSync;
                o.SolutionUniqueName = "Inner";
                o.CallerObjectId = UserObjectId;
            })
            .WithOptions(o =>
            {
                o.SolutionUniqueName = "Outer";
                o.CallerSystemUserId = SystemUserId;
            });

        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("CustomSync", request.Headers["MSCRM.BypassBusinessLogicExecution"]);
        Assert.Equal("Outer", request.Headers["MSCRM.SolutionUniqueName"]);
        // Impersonating a new user replaces the previous one, whichever header named it.
        Assert.Equal(SystemUserId.ToString(), request.Headers["MSCRMCallerID"]);
        Assert.False(request.Headers.ContainsKey("CallerObjectId"));
    }

    // ────────── Changing and turning off options (#81) ──────────

    [Fact]
    public async Task NestedOptions_CanTurnEachOptionOff()
    {
        var transport = new FakeTransport();
        var step = Guid.NewGuid();
        var loader = new DataverseClient(transport).WithOptions(o =>
        {
            o.BypassBusinessLogic = BusinessLogicBypass.CustomSync;
            o.BypassPluginStepIds.Add(step);
            o.BypassPowerAutomateFlows = true;
            o.DetectDuplicates = true;
            o.SolutionUniqueName = "Loader";
            o.CallerObjectId = UserObjectId;
            o.Headers["MSCRM.Custom"] = "x";
        });

        var plain = loader.WithOptions(o =>
        {
            o.BypassBusinessLogic = BusinessLogicBypass.None;
            o.BypassPluginStepIds.Clear();
            o.BypassPowerAutomateFlows = false;
            o.DetectDuplicates = false;
            o.SolutionUniqueName = null;
            o.CallerObjectId = null;
            o.Headers.Remove("MSCRM.Custom");
        });
        await plain.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(Assert.Single(transport.Requests).Headers);
    }

    [Fact]
    public async Task NestedOptions_StartFromTheCurrentOnes()
    {
        var transport = new FakeTransport();
        var loader = new DataverseClient(transport).WithOptions(o =>
        {
            o.BypassBusinessLogic = BusinessLogicBypass.CustomSync;
            o.BypassPowerAutomateFlows = true;
            o.CallerObjectId = UserObjectId;
        });
        DataverseRequestOptions? seen = null;

        var withoutFlowsBypass = loader.WithOptions(o =>
        {
            seen = o;
            o.BypassPowerAutomateFlows = false;
            o.BypassBusinessLogic |= BusinessLogicBypass.CustomAsync;
        });
        await withoutFlowsBypass.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(UserObjectId, seen!.CallerObjectId);
        var request = Assert.Single(transport.Requests);
        Assert.Equal("CustomSync,CustomAsync", request.Headers["MSCRM.BypassBusinessLogicExecution"]);
        Assert.Equal(UserObjectId.ToString(), request.Headers["CallerObjectId"]);
        Assert.False(request.Headers.ContainsKey("MSCRM.SuppressCallbackRegistrationExpanderJob"));
    }

    [Fact]
    public async Task NestedOptions_DoNotChangeTheClientTheyCameFrom()
    {
        var transport = new FakeTransport();
        var asUser = new DataverseClient(transport).WithOptions(o => o.CallerObjectId = UserObjectId);

        _ = asUser.WithOptions(o => { o.CallerObjectId = null; o.DetectDuplicates = true; });
        await asUser.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(UserObjectId.ToString(), request.Headers["CallerObjectId"]);
        Assert.False(request.Headers.ContainsKey("MSCRM.SuppressDuplicateDetection"));
    }

    [Fact]
    public async Task TurningEveryOptionOff_ReturnsAClientWithoutOptions()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport);
        var asUser = client.WithOptions(o => o.CallerObjectId = UserObjectId);

        var plain = asUser.WithOptions(o => o.CallerObjectId = null);
        await plain.Batch().AddCreate(new TestAccount { Name = "x" }).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Same(transport, plain.Transport);
        Assert.DoesNotContain("CallerObjectId", Assert.Single(transport.Requests).Headers.Keys);
    }

    [Fact]
    public async Task OptionsPassedAsAnObject_ReplaceTheCurrentOnes()
    {
        var transport = new FakeTransport();
        var asUser = new DataverseClient(transport).WithOptions(o => o.CallerObjectId = UserObjectId);

        await asUser.WithOptions(new DataverseRequestOptions { DetectDuplicates = true })
            .Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal("false", request.Headers["MSCRM.SuppressDuplicateDetection"]);
        Assert.False(request.Headers.ContainsKey("CallerObjectId"));
    }

    [Fact]
    public async Task OptionsBehindATransportOfYourOwn_CannotBeSeen_AndStillApply()
    {
        // The delegate cannot see options set on the client a decorator wraps, so it starts empty and its headers are
        // sent over them (a header in both takes the newer value).
        var transport = new FakeTransport();
        var inner = new DataverseClient(transport).WithOptions(o => { o.CallerObjectId = UserObjectId; o.SolutionUniqueName = "Inner"; });
        DataverseRequestOptions? seen = null;

        var outer = new DataverseClient(new PassThroughTransport(inner.Transport)).WithOptions(o =>
        {
            seen = o;
            o.SolutionUniqueName = "Outer";
        });
        await outer.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        Assert.Null(seen!.CallerObjectId);
        var request = Assert.Single(transport.Requests);
        Assert.Equal("Outer", request.Headers["MSCRM.SolutionUniqueName"]);
        Assert.Equal(UserObjectId.ToString(), request.Headers["CallerObjectId"]);
    }

    [Fact]
    public void ARequestsOwnImpersonation_CannotBeAddedToABatch()
    {
        // It used to be written into its part, replacing the scoped one there. Dataverse ignores impersonation in a part
        // and applies the batch request's (checked 2026-12-02, #86), so the operation would have run as UserObjectId.
        var (client, _) = CreateHttpClient();
        var asUser = client.WithOptions(o => o.CallerObjectId = UserObjectId);
        var request = asUser.Entity<TestAccount>().Set(a => a.Name, "x").ToCreateRequest();
        request.Headers["MSCRMCallerID"] = SystemUserId.ToString();

        Assert.Throws<ArgumentException>(() => asUser.Batch().Add(request));
    }

    // ────────── Batches ──────────

    [Fact]
    public async Task Batch_WritesTheHeadersIntoEveryPart()
    {
        // Dataverse reads most option headers only in the operation they are written in (checked 2026-12-02, #86).
        var (client, handler) = CreateHttpClient();
        var scoped = client.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync);

        await scoped.Batch()
            .AddCreate(new TestAccount { Name = "One" })
            .AddCreate(new TestAccount { Name = "Two" })
            .AddRetrieve<TestAccount>(Guid.NewGuid())
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var batch = Assert.Single(handler.Requests);
        Assert.Equal(3, CountOccurrences(batch.Body!, "MSCRM.BypassBusinessLogicExecution: CustomSync,CustomAsync\r\n"));
        Assert.Equal("CustomSync,CustomAsync", batch.Header("MSCRM.BypassBusinessLogicExecution"));
    }

    [Fact]
    public async Task Batch_AnOperationsOwnHeader_TakesPrecedenceInItsPart()
    {
        var (client, handler) = CreateHttpClient();
        var scoped = client.WithOptions(o => o.SolutionUniqueName = "Default");
        var request = scoped.Entity<TestAccount>().Set(a => a.Name, "x").ToCreateRequest();
        request.Headers["MSCRM.SolutionUniqueName"] = "Override";

        await scoped.Batch().Add(request).ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(handler.Requests).Body!;
        Assert.Contains("MSCRM.SolutionUniqueName: Override\r\n", body);
        Assert.DoesNotContain("MSCRM.SolutionUniqueName: Default", body);
    }

    [Fact]
    public async Task Batch_FromNestedOptions_WritesAllTheHeadersIntoEachPart()
    {
        var (client, handler) = CreateHttpClient();
        var scoped = client
            .WithOptions(o => o.BypassPowerAutomateFlows = true)
            .WithOptions(o => o.CallerObjectId = UserObjectId);

        await scoped.Batch().AddCreate(new TestAccount { Name = "One" }).ExecuteAsync(TestContext.Current.CancellationToken);

        var body = Assert.Single(handler.Requests).Body!;
        Assert.Contains("MSCRM.SuppressCallbackRegistrationExpanderJob: true\r\n", body);
        Assert.Contains($"CallerObjectId: {UserObjectId}\r\n", body);
    }

    [Fact]
    public async Task Batch_WithoutOptions_WritesNoExtraHeaders()
    {
        var (client, handler) = CreateHttpClient();

        await client.Batch().AddCreate(new TestAccount { Name = "One" }).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.DoesNotContain("MSCRM.", Assert.Single(handler.Requests).Body!);
    }

    // ────────── Other transports around the options (#75) ──────────

    [Fact]
    public async Task Batch_ThroughATransportWrappingTheOptions_WritesTheHeadersIntoEveryPart()
    {
        var (client, handler) = CreateHttpClient();
        var scoped = client.WithOptions(o => o.CallerObjectId = UserObjectId);
        var decorated = new DataverseClient(new PassThroughTransport(scoped.Transport));

        await decorated.Batch()
            .AddCreate(new TestAccount { Name = "One" })
            .AddRetrieve<TestAccount>(Guid.NewGuid())
            .ExecuteAsync(TestContext.Current.CancellationToken);

        var batch = Assert.Single(handler.Requests);
        Assert.Equal(2, CountOccurrences(batch.Body!, $"CallerObjectId: {UserObjectId}\r\n"));
        Assert.Equal(UserObjectId.ToString(), batch.Header("CallerObjectId"));
    }

    [Fact]
    public async Task ARequestSentInsideBatch_ThroughATransportWrappingTheOptions_CarriesTheHeaders()
    {
        // A key with an ampersand is sent inside $batch (see RequestSender), where only a part's own headers apply.
        var (client, handler) = CreateHttpClient(BatchResponse("200 OK", """{"name":"Special"}"""));
        var scoped = client.WithOptions(o => o.CallerObjectId = UserObjectId);
        var decorated = new DataverseClient(new PassThroughTransport(scoped.Transport));

        var account = await decorated.Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .RetrieveAsync(TestContext.Current.CancellationToken);

        var batch = Assert.Single(handler.Requests);
        Assert.EndsWith("/$batch", batch.Uri.AbsolutePath);
        Assert.Contains($"CallerObjectId: {UserObjectId}\r\n", batch.Body!);
        Assert.Equal("Special", account!.Name);
    }

    [Fact]
    public async Task ARequestSentInsideBatch_CarriesTheHeaders()
    {
        var (client, handler) = CreateHttpClient(BatchResponse("200 OK", """{"name":"Special"}"""));
        var scoped = client.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync);

        await scoped.Entity<TestAccount>()
            .UsingAlternateKey(x => x.AccountNumber, "a&b")
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Contains("MSCRM.BypassBusinessLogicExecution: CustomSync\r\n", Assert.Single(handler.Requests).Body!);
    }

    [Fact]
    public async Task NestedOptions_AroundAnotherTransport_AreAllWrittenIntoEachPart_AndTheNewerValueWins()
    {
        var (client, handler) = CreateHttpClient();
        var inner = client.WithOptions(o =>
        {
            o.BypassBusinessLogic = BusinessLogicBypass.CustomSync;
            o.SolutionUniqueName = "Inner";
            o.CallerObjectId = UserObjectId;
        });
        var outer = new DataverseClient(new PassThroughTransport(inner.Transport)).WithOptions(o =>
        {
            o.SolutionUniqueName = "Outer";
            o.CallerSystemUserId = SystemUserId;
        });

        await outer.Batch().AddCreate(new TestAccount { Name = "One" }).ExecuteAsync(TestContext.Current.CancellationToken);

        var batch = Assert.Single(handler.Requests);
        Assert.Contains("MSCRM.BypassBusinessLogicExecution: CustomSync\r\n", batch.Body!);
        Assert.Contains("MSCRM.SolutionUniqueName: Outer\r\n", batch.Body!);
        Assert.DoesNotContain("MSCRM.SolutionUniqueName: Inner", batch.Body!);
        // Impersonating a new user replaces the previous one, whichever header named it.
        Assert.Contains($"MSCRMCallerID: {SystemUserId}\r\n", batch.Body!);
        Assert.DoesNotContain("CallerObjectId", batch.Body!);
        // The $batch request itself carries the same headers.
        Assert.Equal("Outer", batch.Header("MSCRM.SolutionUniqueName"));
        Assert.Equal(SystemUserId.ToString(), batch.Header("MSCRMCallerID"));
        Assert.Null(batch.Header("CallerObjectId"));
    }

    [Fact]
    public async Task AnImpersonationTheRequestSets_ReplacesTheScopedOne_WhicheverHeaderNamesIt()
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.CallerObjectId = UserObjectId);

        await client.Transport.ExecuteRequestAsync(HttpMethod.Post, "WhoAmI",
            headers: new Dictionary<string, string> { ["MSCRMCallerID"] = SystemUserId.ToString() },
            ct: TestContext.Current.CancellationToken);

        var request = Assert.Single(transport.Requests);
        Assert.Equal(SystemUserId.ToString(), request.Headers["MSCRMCallerID"]);
        Assert.False(request.Headers.ContainsKey("CallerObjectId"));
    }

    [Fact]
    public async Task Batch_TheCallersBatchBody_IsNotModified()
    {
        // The options transport writes its headers into a copy of the batch, as it sends a copy of the request.
        var seen = new List<string>();
        var recording = new PassThroughTransport(new FakeTransport()) { OnSend = r => seen.Add(r.Content!.ReadAsStringAsync().GetAwaiter().GetResult()) };
        var inner = new DataverseClient(recording).WithOptions(o => o.DetectDuplicates = true);
        var outer = new PassThroughTransport(inner.Transport) { OnSend = r => seen.Add(r.Content!.ReadAsStringAsync().GetAwaiter().GetResult()) };

        await new DataverseClient(outer).Batch().AddCreate(new TestAccount { Name = "One" }).ExecuteAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, seen.Count);
        Assert.DoesNotContain("MSCRM.SuppressDuplicateDetection", seen[0]);          // above the options
        Assert.Contains("MSCRM.SuppressDuplicateDetection: false\r\n", seen[1]);     // below them
    }

    // ────────── Coverage (#87) ──────────

    [Fact]
    public async Task ALongQuerySentInsideBatch_CarriesTheOptionsInItsPart_IncludingPreferences()
    {
        // A URL over the direct limit is sent as a GET inside $batch, where only the part's own headers apply.
        var (client, handler) = CreateHttpClient(BatchResponse("200 OK", """{"value":[{"name":"A"}]}"""));
        var scoped = client.WithOptions(o =>
        {
            o.CallerObjectId = UserObjectId;
            o.Headers["Prefer"] = "odata.include-annotations=\"*\"";
        });
        var ids = Enumerable.Range(0, 1000).Select(_ => Guid.NewGuid()).ToList();

        var rows = await scoped.Query<TestAccount>()
            .Where(a => ids.Contains(a.AccountId))
            .GetAllAsync(pageSize: 50, TestContext.Current.CancellationToken);

        Assert.Equal("A", Assert.Single(rows).Name);
        var batch = Assert.Single(handler.Requests);
        Assert.EndsWith("/$batch", batch.Uri.AbsolutePath);
        Assert.Contains($"CallerObjectId: {UserObjectId}\r\n", batch.Body!);
        Assert.Contains("Prefer: odata.include-annotations=\"*\",odata.maxpagesize=50\r\n", batch.Body!);
    }

    [Fact]
    public async Task TheOptionsTransport_CopiesEveryMemberOfTheRequest()
    {
        // The options transport sends a copy of each request. A property added to DataverseRequest must be copied in
        // RequestOptionsTransport.SendAsync, and then added to this list.
        var properties = typeof(DataverseRequest)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Select(p => p.Name)
            .Order(StringComparer.Ordinal);
        Assert.Equal(["Content", "Headers", "Method", "Payload", "Url"], properties);

        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(o => o.DetectDuplicates = true);
        using var content = new StringContent("raw");
        var request = new DataverseRequest(HttpMethod.Patch, "testaccounts(accountnumber='a')")
        {
            Payload = new JsonObject { ["name"] = "x" },
            Content = content,
            Headers = { ["If-Match"] = "*" }
        };

        using var response = await client.Transport.SendAsync(request, TestContext.Current.CancellationToken);

        var sent = Assert.Single(transport.Requests);
        Assert.NotSame(request, sent);
        Assert.Equal(HttpMethod.Patch, sent.Method);
        Assert.Equal(request.Url, sent.Url);
        Assert.Same(request.Payload, sent.Payload);
        Assert.Same(content, sent.Content);
        Assert.Equal("*", sent.Headers["If-Match"]);
        Assert.Equal("false", sent.Headers["MSCRM.SuppressDuplicateDetection"]);
    }

    // ────────── Over HTTP ──────────

    [Fact]
    public async Task Headers_ReachTheHttpRequest()
    {
        var (client, handler) = CreateHttpClient(new HttpResponseMessage(HttpStatusCode.NoContent));
        var scoped = client.WithOptions(o =>
        {
            o.BypassBusinessLogic = BusinessLogicBypass.CustomSync;
            o.CallerObjectId = UserObjectId;
        });

        await scoped.Entity<TestAccount>(Guid.NewGuid()).DeleteAsync(TestContext.Current.CancellationToken);

        var sent = Assert.Single(handler.Requests);
        Assert.Equal("CustomSync", sent.Header("MSCRM.BypassBusinessLogicExecution"));
        Assert.Equal(UserObjectId.ToString(), sent.Header("CallerObjectId"));
        Assert.Equal("Bearer t", sent.Header("Authorization"));
    }

    // ────────── Validation ──────────

    [Fact]
    public void SettingOneImpersonationId_ClearsTheOther()
    {
        // A request acts for one user, so the later impersonation replaces the earlier (#81).
        var options = new DataverseRequestOptions { CallerObjectId = UserObjectId };

        options.CallerSystemUserId = SystemUserId;
        Assert.Null(options.CallerObjectId);

        options.CallerObjectId = UserObjectId;
        Assert.Null(options.CallerSystemUserId);

        // Clearing one leaves the other as it is.
        options.CallerSystemUserId = null;
        Assert.Equal(UserObjectId, options.CallerObjectId);
    }

    [Fact]
    public void EmptyGuids_AreRejected()
    {
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.CallerObjectId = Guid.Empty));
        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.CallerSystemUserId = Guid.Empty));
        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.BypassPluginStepIds.Add(Guid.Empty)));
    }

    [Fact]
    public void AnUnknownBypassValue_IsRejected()
    {
        var client = new DataverseClient(new FakeTransport());

        var ex = Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.BypassBusinessLogic = (BusinessLogicBypass)4));

        // Named after the property the caller set (#83), not a private parameter.
        Assert.Contains("BypassBusinessLogic has an unknown value: 4", ex.Message);
        Assert.Null(ex.ParamName);
    }

    // ────────── Headers a property sets (#83) ──────────

    [Theory]
    [InlineData("MSCRM.BypassBusinessLogicExecution", "BypassBusinessLogic")]
    [InlineData("MSCRM.BypassBusinessLogicExecutionStepIds", "BypassPluginStepIds")]
    [InlineData("MSCRM.SuppressCallbackRegistrationExpanderJob", "BypassPowerAutomateFlows")]
    [InlineData("mscrm.suppressduplicatedetection", "DetectDuplicates")]
    [InlineData("MSCRM.SolutionUniqueName", "SolutionUniqueName")]
    [InlineData("CallerObjectId", "CallerObjectId")]
    [InlineData("MSCRMCallerID", "CallerSystemUserId")]
    public void AHeaderAPropertySets_IsRejected_EvenWhenThePropertyIsNot(string header, string property)
    {
        var client = new DataverseClient(new FakeTransport());

        var ex = Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.Headers[header] = "value"));

        Assert.Contains($"set by the {property} property", ex.Message);
    }

    [Fact]
    public void ARawImpersonationHeader_CannotBeAddedToTheOtherImpersonation()
    {
        // Both impersonation headers would have been sent, one of them unvalidated.
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentException>(() => client.WithOptions(o =>
        {
            o.CallerSystemUserId = SystemUserId;
            o.Headers["CallerObjectId"] = "not-a-guid";
        }));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Bad\r\nInjected: header")]
    public void AnInvalidSolutionName_IsRejected(string name)
    {
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.SolutionUniqueName = name));
    }

    [Theory]
    [InlineData("Has Space")]
    [InlineData("Colon:Name")]
    [InlineData("Line\r\nBreak")]
    public void AnInvalidHeaderName_IsRejected(string name)
    {
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.Headers[name] = "value"));
    }

    [Theory]
    [InlineData("a\r\nInjected: header")]
    [InlineData("a\nb")]
    [InlineData("a\0b")]
    public void AHeaderValueWithALineBreak_IsRejected(string value)
    {
        // Batch parts are written as raw text, where a line break would inject headers into the multipart body.
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.Headers["MSCRM.Custom"] = value));
    }

    // ────────── Headers the client sets per request (#78) ──────────

    [Theory]
    [InlineData("Content-Type")]
    [InlineData("content-length")]
    [InlineData("Content-Encoding")]
    [InlineData("Content-Disposition")]
    [InlineData("Expires")]
    [InlineData("Last-Modified")]
    public void AContentHeader_IsRejected(string name)
    {
        var client = new DataverseClient(new FakeTransport());

        var ex = Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.Headers[name] = "text/plain"));

        Assert.Contains($"'{name}'", ex.Message);
        Assert.Contains("content header", ex.Message);
    }

    [Theory]
    [InlineData("Authorization", "credential")]
    [InlineData("authorization", "CallerObjectId")]
    [InlineData("Accept", "JSON")]
    [InlineData("If-Match", "WithETag")]
    [InlineData("If-None-Match", "UpsertConflictResolution")]
    [InlineData("Content-ID", "batch")]
    [InlineData("Host", "connection")]
    [InlineData("Transfer-Encoding", "connection")]
    [InlineData("Connection", "connection")]
    public void AHeaderTheClientSetsPerRequest_IsRejected_SayingWhy(string name, string reason)
    {
        var client = new DataverseClient(new FakeTransport());

        var ex = Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.Headers[name] = "value"));

        Assert.Contains($"'{name}'", ex.Message);
        Assert.Contains(reason, ex.Message);
    }

    [Theory]
    [InlineData("Société")]
    [InlineData("café")]
    [InlineData("a\u0001b")]
    [InlineData("a\u007fb")]
    public void AHeaderValueThatIsNotPrintableAscii_IsRejected(string value)
    {
        var client = new DataverseClient(new FakeTransport());

        var ex = Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.Headers["MSCRM.Custom"] = value));

        Assert.Contains("printable ASCII", ex.Message);
    }

    [Fact]
    public void ASolutionNameThatIsNotAscii_IsRejected()
    {
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentException>(() => client.WithOptions(o => o.SolutionUniqueName = "Société"));
    }

    [Fact]
    public async Task AHeaderValueWithATabOrPunctuation_IsSent()
    {
        var request = await SendOneAsync(o =>
        {
            o.Headers["MSCRM.Custom"] = "a\tb ~!\"#;=,";
            o.Headers["Prefer"] = "odata.include-annotations=\"*\"";
        });

        Assert.Equal("a\tb ~!\"#;=,", request.Headers["MSCRM.Custom"]);
    }

    [Fact]
    public async Task EveryAcceptedHeader_CanBeSentOverHttp()
    {
        // The transport adds each header to an HttpRequestMessage, which refuses what WithOptions should have refused.
        var (client, handler) = CreateHttpClient(new HttpResponseMessage(HttpStatusCode.NoContent));
        var scoped = client.WithOptions(o =>
        {
            o.Headers["MSCRM.Custom"] = "a\tb";
            o.Headers["Prefer"] = "odata.include-annotations=\"*\"";
            o.Headers["x-ms-correlation-request-id"] = Guid.NewGuid().ToString();
        });

        await scoped.Entity<TestAccount>(Guid.NewGuid()).DeleteAsync(TestContext.Current.CancellationToken);

        Assert.Equal("a\tb", Assert.Single(handler.Requests).Header("MSCRM.Custom"));
    }

    [Fact]
    public void ACustomHeaderThatAPropertySets_IsRejected()
    {
        var client = new DataverseClient(new FakeTransport());

        var ex = Assert.Throws<ArgumentException>(() => client.WithOptions(o =>
        {
            o.DetectDuplicates = true;
            o.Headers["mscrm.suppressduplicatedetection"] = "true";
        }));
        Assert.Contains("set it there", ex.Message);
    }

    [Fact]
    public void NullArguments_AreRejected()
    {
        var client = new DataverseClient(new FakeTransport());

        Assert.Throws<ArgumentNullException>(() => client.WithOptions((Action<DataverseRequestOptions>)null!));
        Assert.Throws<ArgumentNullException>(() => client.WithOptions((DataverseRequestOptions)null!));    }

    // ────────── Helpers ──────────

    private static async Task<DataverseRequest> SendOneAsync(Action<DataverseRequestOptions> configure)
    {
        var transport = new FakeTransport();
        var client = new DataverseClient(transport).WithOptions(configure);

        await client.Query<TestAccount>().GetListAsync(TestContext.Current.CancellationToken);

        return Assert.Single(transport.Requests);
    }

    private static (DataverseClient Client, TestHttpMessageHandler Handler) CreateHttpClient(HttpResponseMessage? response = null)
    {
        var handler = new TestHttpMessageHandler();
        handler.AddResponse(_ => true, response ?? new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("--batch_response\r\n", Encoding.UTF8, "multipart/mixed")
        });
        return (new DataverseClient(BaseUrl, () => Task.FromResult("t"), new HttpClient(handler)), handler);
    }

    // A $batch response with one top-level part.
    private static HttpResponseMessage BatchResponse(string statusLine, string body)
    {
        var part = "Content-Type: application/http\r\nContent-Transfer-Encoding: binary\r\n\r\n"
                   + $"HTTP/1.1 {statusLine}\r\nContent-Type: application/json; odata.metadata=minimal\r\n\r\n{body}\r\n";

        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent($"--batchresponse_1\r\n{part}--batchresponse_1--\r\n", Encoding.UTF8, "multipart/mixed")
        };
    }

    // A transport a user wrote around another one, such as an auditing decorator: it passes each request on unchanged.
    private sealed class PassThroughTransport(IDataverseTransport inner) : IDataverseTransport
    {
        public Action<DataverseRequest>? OnSend { get; init; }
        public string BaseUrl => inner.BaseUrl;

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            OnSend?.Invoke(request);
            return inner.SendAsync(request, ct);
        }
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        for (var index = text.IndexOf(value, StringComparison.Ordinal); index >= 0; index = text.IndexOf(value, index + value.Length, StringComparison.Ordinal))
            count++;
        return count;
    }

    private sealed class FakeTransport : IDataverseTransport
    {
        public string BaseUrl => RequestOptionsTests.BaseUrl;
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            DataverseResponse response = request.Method == HttpMethod.Get
                ? DataverseResponse.FromJson(new JsonObject { ["value"] = new JsonArray() })
                : DataverseResponse.Empty(entityUrl: $"{BaseUrl}/testaccounts({Guid.NewGuid()})");
            return Task.FromResult(response);
        }
    }
}
