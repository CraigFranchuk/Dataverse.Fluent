using System.Net;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Sales;
using Microsoft.Extensions.DependencyInjection;

namespace Dataverse.Fluent.Testing.Tests;

/// <summary>The examples in the package README and in the XML documentation, run as written.</summary>
public class ReadmeExampleTests
{
    private static readonly Guid AccountId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid ContactId = Guid.Parse("22222222-2222-2222-2222-222222222222");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ────────── A first test ──────────

    [Fact]
    public async Task Onboarding_CreatesAContactForTheAccount()
    {
        var accountId = Guid.NewGuid();
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { AccountId = accountId, Name = "Contoso" }]);
        fake.OnPost("contacts").RespondWithCreated();

        var service = new OnboardingService(fake.CreateClient());
        await service.OnboardAsync("Contoso", "Smith");

        var query = fake.Requests[0];
        Assert.Equal("name eq 'Contoso'", query.Query["$filter"]);

        var create = fake.Requests[1];
        Assert.Equal("Smith", (string?)create.Payload!["lastname"]);
        Assert.Equal($"/accounts({accountId})", (string?)create.Payload["parentcustomerid_account@odata.bind"]);
    }

    [Fact]
    public async Task TheClient_CanBeRegisteredForDependencyInjection()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { Name = "Contoso" }]);
        var services = new ServiceCollection();

        services.AddSingleton<IDataverseClient>(fake.CreateClient());

        using var provider = services.BuildServiceProvider();
        var accounts = await provider.GetRequiredService<IDataverseClient>().Query<Account>().GetListAsync(Ct);
        Assert.Equal("Contoso", Assert.Single(accounts).Name);
    }

    [Fact]
    public async Task TheSalesClient_WorksTheSameWay()
    {
        var fake = new FakeDataverseTransport();
        var win = fake.OnPost("WinOpportunity").RespondWithNoContent();

        await new SalesClient(fake.CreateClient()).WinOpportunity(AccountId, 1000m).ExecuteAsync(Ct);

        Assert.Equal(1000m, (decimal?)Assert.Single(win.Requests).Payload!["OpportunityClose"]!["actualrevenue"]);
    }

    // ────────── Routes ──────────

    [Fact]
    public async Task TheRoutes_AnswerWhatTheReadmeSaysTheyDo()
    {
        var fake = new FakeDataverseTransport();
        var queries = fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());
        var retrieves = fake.OnGet("accounts(*)").RespondWithEntity(new Account { Name = "Contoso" });
        var creates = fake.OnPost("accounts").RespondWithCreated();
        var updates = fake.OnPatch("accounts(*)").RespondWithNoContent();
        var deletes = fake.OnDelete("accounts(*)").RespondWithNoContent();
        var actions = fake.OnPost("WinOpportunity").RespondWithNoContent();
        var underARecord = fake.OnGet("accounts(*)/**").RespondWithEntity(new WhoAmIResponse());
        var associations = fake.On(r => r.Path.EndsWith("/$ref")).RespondWithNoContent();
        var client = fake.CreateClient();

        await client.Query<Account>().GetListAsync(Ct);
        await client.Entity<Account>(AccountId).RetrieveAsync(Ct);
        await client.Entity<Account>().UsingAlternateKey("accountnumber", "A-1").RetrieveAsync(Ct);
        await client.Entity<Account>().Set(a => a.Name, "Contoso").CreateAsync(Ct);
        await client.Entity<Account>(AccountId).Set(a => a.Name, "Fabrikam").UpdateAsync(Ct);
        await client.Entity<Account>(AccountId).Set(a => a.Name, "Fabrikam").UpsertAsync(ct: Ct);
        await client.Entity<Account>(AccountId).DeleteAsync(Ct);
        await client.Action("WinOpportunity").ExecuteAsync(Ct);
        await client.ForEntity<Account>(AccountId).Function<WhoAmIResponse>("RetrievePrincipalAccess").WithParameter("Principal", "x").ExecuteAsync(Ct);
        await client.Associate().From<Account>(AccountId).Via("contact_customer_accounts").To<Contact>(ContactId).AssociateAsync(Ct);

        Assert.Single(queries.Requests);
        Assert.Equal(2, retrieves.Requests.Count);
        Assert.Single(creates.Requests);
        Assert.Equal(2, updates.Requests.Count);
        Assert.Single(deletes.Requests);
        Assert.Single(actions.Requests);
        Assert.Single(underARecord.Requests);
        Assert.Single(associations.Requests);
    }

    [Fact]
    public async Task AnyMethod_IsRoutedWithOn()
    {
        var fake = new FakeDataverseTransport();
        var route = fake.On(HttpMethod.Get, "WhoAmI").RespondWithEntity(new WhoAmIResponse { UserId = ContactId });

        var me = await fake.CreateClient().Function<WhoAmIResponse>("WhoAmI").ExecuteAsync(Ct);

        Assert.Equal(ContactId, me!.UserId);
        Assert.Single(route.Requests);
    }

    [Fact]
    public async Task When_NarrowsARoute_ByQueryOption()
    {
        var fake = new FakeDataverseTransport();
        Account[] activeAccounts = [new Account { Name = "Active" }];
        var route = fake.OnGet("accounts")
            .When(r => r.GetQueryOption("$filter")?.Contains("statecode eq 0") == true)
            .RespondWithEntities(activeAccounts);

        var body = await fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Get, "accounts?$filter=statecode eq 0", ct: Ct);

        Assert.Equal("Active", (string?)body["value"]![0]!["name"]);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Get, "accounts", ct: Ct));
        Assert.Single(route.Requests);
    }

    [Fact]
    public async Task When_WithGetQueryOption_SkipsRequestsWithoutTheOption()
    {
        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { Name = "All" }]);
        fake.OnGet("accounts")
            .When(r => r.GetQueryOption("$filter")?.Contains("revenue", StringComparison.Ordinal) == true)
            .RespondWithEntities([new Account { Name = "Large" }]);

        var client = fake.CreateClient();

        Assert.Equal("All", Assert.Single(await client.Query<Account>().GetListAsync(Ct)).Name);
        Assert.Equal("Large", Assert.Single(await client.Query<Account>().Where(a => a.Revenue > 5).GetListAsync(Ct)).Name);
        Assert.Null(fake.Requests[0].GetQueryOption("$filter"));
    }

    // ────────── Responses ──────────

    [Fact]
    public async Task Pages_AreQueuedOnOneRoute()
    {
        var fake = new FakeDataverseTransport();
        Account[] firstPage = [new Account { Name = "One" }], secondPage = [new Account { Name = "Two" }];
        var client = fake.CreateClient();

        fake.OnGet("accounts")
            .RespondWithEntities(firstPage, nextLink: $"{fake.BaseUrl}/accounts?$skiptoken=2")
            .RespondWithEntities(secondPage);

        var all = await client.Query<Account>().GetAllAsync(ct: Ct);

        Assert.Equal(["One", "Two"], all.Select(a => a.Name));
    }

    [Fact]
    public async Task ADeltaQuery_ReadsTheDeltaLink()
    {
        var fake = new FakeDataverseTransport();
        Account[] changes = [new Account { Name = "Changed" }];
        var client = fake.CreateClient();

        fake.OnGet("accounts")
            .RespondWithEntities(changes, deltaLink: $"{fake.BaseUrl}/accounts?$deltatoken=1");

        var delta = await client.Delta<Account>().ExecuteAsync(Ct);

        Assert.Equal("Changed", Assert.Single(delta.Value).Name);
        Assert.Equal($"{fake.BaseUrl}/accounts?$deltatoken=1", delta.DeltaLink);
    }

    [Fact]
    public async Task AFetchXmlQuery_IsPagedWithMoreRecords()
    {
        var fake = new FakeDataverseTransport();
        Account[] firstPage = [new Account { Name = "One" }], secondPage = [new Account { Name = "Two" }];
        var client = fake.CreateClient();
        const string fetchXml = "<fetch><entity name='account'><attribute name='name' /></entity></fetch>";

        fake.OnGet("accounts")
            .RespondWithEntities(firstPage, moreRecords: true)
            .RespondWithEntities(secondPage);

        var fetched = await client.Fetch<Account>(fetchXml).ExecuteAsync(Ct);

        Assert.Equal(["One", "Two"], fetched.Select(a => a.Name));
        var pages = fake.Requests.Select(r => XElement.Parse(r.Query["fetchXml"])).ToList();
        Assert.Equal(["1", "2"], pages.Select(p => (string?)p.Attribute("page")));
        Assert.Null(pages[0].Attribute("paging-cookie"));
        Assert.NotNull(pages[1].Attribute("paging-cookie"));
    }

    // ────────── Errors ──────────

    [Fact]
    public async Task AnError_IsThrownAsADataverseException()
    {
        var fake = new FakeDataverseTransport();
        var service = new RenamingService(fake.CreateClient());
        var id = AccountId;

        fake.OnPatch("accounts(*)").RespondWithError(HttpStatusCode.PreconditionFailed, "0x80060882", "The version has changed");

        var ex = await Assert.ThrowsAsync<DataverseException>(() => service.RenameAsync(id, "Fabrikam"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, ex.StatusCode);
        Assert.Equal("0x80060882", ex.ErrorCode);
        Assert.NotNull(ex.ActivityId);
    }

    // ────────── Batches ──────────

    [Fact]
    public async Task Operations_HoldWhatWasWritten_InABatchOrNot()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("contacts").RespondWithCreated();
        var client = fake.CreateClient();

        await client.Batch()
            .AddCreate(new Contact { LastName = "One" })
            .AddCreate(new Contact { LastName = "Two" })
            .ExecuteAsync(Ct);
        await client.Entity<Contact>().Set(c => c.LastName, "Three").CreateAsync(Ct);

        var creates = fake.Operations.Where(r => r.Method == HttpMethod.Post && r.Path == "contacts");
        Assert.Equal(3, creates.Count());
    }

    // ────────── What the fake does not do ──────────

    [Fact]
    public async Task ATableWhoseKeyIsNotLogicalNameId_IsGivenARoute()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("SomeAction").RespondWithNoContent();

        fake.OnGet("EntityDefinitions(LogicalName='task')")
            .RespondWithJson(new JsonObject { ["PrimaryIdAttribute"] = "activityid" });

        await fake.CreateClient().Action("SomeAction").WithParameter("Target", new DataverseReference("task", AccountId)).ExecuteAsync(Ct);

        Assert.True(fake.Requests[^1].Payload!["Target"]!.AsObject().ContainsKey("activityid"));
    }

    [Fact]
    public async Task AContentIdReference_IsRecordedAsWritten()
    {
        var fake = new FakeDataverseTransport();
        fake.OnPost("accounts").RespondWithCreated();
        fake.OnPost("contacts").RespondWithCreated();

        await fake.CreateClient().Batch()
            .AddCreate(new Account { Name = "Contoso" }, out var account)
            .AddCreate(new Contact { LastName = "Smith" }, new Dictionary<string, BatchReference> { ["parentcustomerid_account"] = account })
            .ExecuteAsync(Ct);

        Assert.Equal("$1", (string?)fake.Operations[1].Payload!["parentcustomerid_account@odata.bind"]);
    }

    // ────────── The XML documentation of FakeDataverseTransport ──────────

    [Fact]
    public async Task TheClassExample_Runs()
    {
        var contactId = ContactId;

        var fake = new FakeDataverseTransport();
        fake.OnGet("accounts").RespondWithEntities([new Account { Name = "Contoso" }]);
        fake.OnPost("contacts").RespondWithCreated(contactId);

        var service = new MyService(fake.CreateClient());
        await service.OnboardAsync();

        var create = fake.Operations.Single(r => r.Method == HttpMethod.Post);
        Assert.Equal("Smith", (string?)create.Payload!["lastname"]);
    }

    private sealed class OnboardingService(IDataverseClient client)
    {
        public async Task OnboardAsync(string accountName, string lastName)
        {
            var account = (await client.Query<Account>().Where(a => a.Name == accountName).Top(1).GetListAsync()).Single();

            await client.Entity<Contact>()
                .SetFrom(new Contact { LastName = lastName, ParentCustomerId = DataverseReference.To<Account>(account.AccountId) })
                .CreateAsync();
        }
    }

    private sealed class RenamingService(IDataverseClient client)
    {
        public Task RenameAsync(Guid id, string name) => client.Entity<Account>(id).Set(a => a.Name, name).UpdateAsync();
    }

    private sealed class MyService(IDataverseClient client)
    {
        public async Task OnboardAsync()
        {
            _ = (await client.Query<Account>().GetListAsync()).Single();
            await client.Entity<Contact>().SetFrom(new Contact { LastName = "Smith" }).CreateAsync();
        }
    }
}
