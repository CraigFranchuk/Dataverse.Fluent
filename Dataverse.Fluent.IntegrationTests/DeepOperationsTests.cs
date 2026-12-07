using Dataverse.Fluent.IntegrationTests.Models;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests;

[Collection("Dataverse Integration Tests")]
public class DeepOperationsTests : IAsyncDisposable
{
    private readonly DataverseTestFixture _fixture;
    private readonly List<Guid> _createdAccountIds = new();
    private readonly List<Guid> _createdContactIds = new();

    public DeepOperationsTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    [Fact]
    public async Task DeepInsert_AccountWithSingleContact_CreatesParentAndContact()
    {
        var accountName = $"Test Deep Insert Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 1000000
        };

        var contact = new Contact
        {
            FirstName = "John",
            LastName = "Doe",
            EmailAddress = $"john.doe.{Guid.NewGuid()}@example.com"
        };

        // Use a list even for single contact since contact_customer_accounts is a 1:N relationship
        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(new List<Contact> { contact }, "contact_customer_accounts")
            .ReturnRepresentation()
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.NotNull(result);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        Assert.Equal(accountName, result.Name);
        
        _createdAccountIds.Add(result.AccountId);

        var contacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {result.AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        foreach (var c in contacts)
        {
            _createdContactIds.Add(c.ContactId);
        }

        var created = Assert.Single(contacts);
        Assert.Equal(contact.EmailAddress, created.EmailAddress);
    }

    [Fact]
    public async Task DeepInsert_AccountWithMultipleContacts_CreatesParentAndContacts()
    {
        var accountName = $"Test Multi-Contact Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 2000000,
            NumberOfEmployees = 50
        };

        var contacts = new List<Contact>
        {
            new Contact
            {
                FirstName = "Alice",
                LastName = "Smith",
                EmailAddress = $"alice.smith.{Guid.NewGuid()}@example.com",
                JobTitle = "Manager"
            },
            new Contact
            {
                FirstName = "Bob",
                LastName = "Johnson",
                EmailAddress = $"bob.johnson.{Guid.NewGuid()}@example.com",
                JobTitle = "Developer"
            },
            new Contact
            {
                FirstName = "Charlie",
                LastName = "Brown",
                EmailAddress = $"charlie.brown.{Guid.NewGuid()}@example.com",
                JobTitle = "Analyst"
            }
        };

        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(contacts, "contact_customer_accounts")
            .ReturnRepresentation()
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.NotNull(result);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        Assert.Equal(accountName, result.Name);
        
        _createdAccountIds.Add(result.AccountId);

        // Clean up any contacts that were created
        var retrievedContacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {result.AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        foreach (var contact in retrievedContacts)
        {
            _createdContactIds.Add(contact.ContactId);
        }

        Assert.Equal(
            contacts.Select(c => c.EmailAddress).Order(),
            retrievedContacts.Select(c => c.EmailAddress).Order());
    }

    [Fact]
    public async Task DeepInsert_WithCustomPreferHeader_ReturnsExpectedData()
    {
        var accountName = $"Test Prefer Header Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 500000
        };

        var contact = new Contact
        {
            FirstName = "Jane",
            LastName = "Williams",
            EmailAddress = $"jane.williams.{Guid.NewGuid()}@example.com"
        };

        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(new List<Contact> { contact }, "contact_customer_accounts")
            .ReturnRepresentation()
            .WithPrefer("odata.include-annotations=\"*\"")
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.NotNull(result);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        
        _createdAccountIds.Add(result.AccountId);

        var contacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {result.AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        foreach (var c in contacts)
        {
            _createdContactIds.Add(c.ContactId);
        }
    }

    [Fact]
    public async Task DeepInsert_WithoutReturnRepresentation_ReturnsNull()
    {
        var accountName = $"Test No Return Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 750000
        };

        var contact = new Contact
        {
            FirstName = "Mike",
            LastName = "Davis",
            EmailAddress = $"mike.davis.{Guid.NewGuid()}@example.com"
        };

        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(new List<Contact> { contact }, "contact_customer_accounts")
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.Null(result);

        var accounts = await _fixture.Client.Query<Account>()
            .Where($"name eq '{accountName}'")
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.NotEmpty(accounts);
        _createdAccountIds.Add(accounts[0].AccountId);

        var contacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {accounts[0].AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        foreach (var c in contacts)
        {
            _createdContactIds.Add(c.ContactId);
        }
    }

    [Fact]
    public async Task DeepInsert_WithCancellationToken_SupportsEarlyCancellation()
    {
        var accountName = $"Test Cancellation Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 1000000
        };

        var contact = new Contact
        {
            FirstName = "Test",
            LastName = "Cancel",
            EmailAddress = $"test.cancel.{Guid.NewGuid()}@example.com"
        };

        var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await _fixture.Client
                .DeepInsert(account)
                .WithRelated(new List<Contact> { contact }, "contact_customer_accounts")
                .ExecuteAsync(cts.Token);
        });
    }

    [Fact]
    public async Task DeepInsert_EmptyContactList_CreatesOnlyParent()
    {
        var accountName = $"Test Empty Contacts Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 800000
        };

        var emptyContacts = new List<Contact>();

        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(emptyContacts, "contact_customer_accounts")
            .ReturnRepresentation()
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.NotNull(result);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        Assert.Equal(accountName, result.Name);
        
        _createdAccountIds.Add(result.AccountId);

        var contacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {result.AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        Assert.Empty(contacts);
    }

    [Fact]
    public async Task DeepInsert_WithNullValues_HandlesNullsCorrectly()
    {
        var accountName = $"Test Nulls Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = null,
            NumberOfEmployees = null
        };

        var contact = new Contact
        {
            FirstName = "Null",
            LastName = "Test",
            EmailAddress = $"null.test.{Guid.NewGuid()}@example.com",
            PhoneNumber = null,
            JobTitle = null
        };

        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(new List<Contact> { contact }, "contact_customer_accounts")
            .ReturnRepresentation()
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.NotNull(result);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        Assert.Null(result.Revenue);
        Assert.Null(result.NumberOfEmployees);
        
        _createdAccountIds.Add(result.AccountId);

        var contacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {result.AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        foreach (var c in contacts)
        {
            _createdContactIds.Add(c.ContactId);
        }
    }

    [Fact]
    public async Task DeepInsert_ChainedWithRelated_CreatesComplexHierarchy()
    {
        var accountName = $"Test Chained Account {Guid.NewGuid()}";
        var account = new Account
        {
            Name = accountName,
            Revenue = 3000000,
            NumberOfEmployees = 75
        };

        var contact1 = new Contact
        {
            FirstName = "Primary",
            LastName = "Contact",
            EmailAddress = $"primary.{Guid.NewGuid()}@example.com",
            JobTitle = "CEO"
        };

        var contact2 = new Contact
        {
            FirstName = "Secondary",
            LastName = "Contact",
            EmailAddress = $"secondary.{Guid.NewGuid()}@example.com",
            JobTitle = "CFO"
        };

        var result = (await _fixture.Client
            .DeepInsert(account)
            .WithRelated(new List<Contact> { contact1 }, "contact_customer_accounts")
            .WithRelated(new List<Contact> { contact2 }, "contact_customer_accounts")
            .ReturnRepresentation()
            .ExecuteAsync(TestContext.Current.CancellationToken)).Entity;

        Assert.NotNull(result);
        Assert.NotEqual(Guid.Empty, result.AccountId);
        
        _createdAccountIds.Add(result.AccountId);

        var contacts = await _fixture.Client.Query<Contact>()
            .Where($"_parentcustomerid_value eq {result.AccountId}")
            .GetListAsync(TestContext.Current.CancellationToken);

        foreach (var contact in contacts)
        {
            _createdContactIds.Add(contact.ContactId);
        }

        // Until #138 the second WithRelated replaced the first, so only the secondary contact was created.
        Assert.Equal(["Primary", "Secondary"], contacts.Select(c => c.FirstName).Order());
    }

    // A model whose records hold their related records, to deep insert more than one level (#138).
    [EntitySet("accounts")]
    private sealed class AccountWithContacts
    {
        [System.Text.Json.Serialization.JsonPropertyName("name")]
        public string? Name { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("contact_customer_accounts")]
        public List<ContactWithTasks>? Contacts { get; set; }
    }

    [EntitySet("contacts")]
    private sealed class ContactWithTasks
    {
        [System.Text.Json.Serialization.JsonPropertyName("lastname")]
        public string? LastName { get; set; }

        [System.Text.Json.Serialization.JsonPropertyName("Contact_Tasks")]
        public List<TaskRecord>? Tasks { get; set; }
    }

    [EntitySet("tasks")]
    private sealed class TaskRecord
    {
        [System.Text.Json.Serialization.JsonPropertyName("subject")]
        public string? Subject { get; set; }
    }

    [Fact]
    public async Task DeepInsert_RecordsHeldOnTheModels_AreCreatedAtEveryLevel()
    {
        // Until #138 navigation properties were left out, so neither the contact on the parent nor the tasks were created.
        var ct = TestContext.Current.CancellationToken;
        var tag = Guid.NewGuid().ToString("N")[..8];
        var parent = new AccountWithContacts
        {
            Name = $"Deep levels {tag}",
            Contacts = [new ContactWithTasks { LastName = $"held {tag}", Tasks = [new TaskRecord { Subject = $"t1 {tag}" }] }]
        };
        var given = new ContactWithTasks { LastName = $"given {tag}", Tasks = [new TaskRecord { Subject = $"t2 {tag}" }, new TaskRecord { Subject = $"t3 {tag}" }] };

        var created = await _fixture.Client.DeepInsert(parent).WithRelated(p => p.Contacts, [given]).ExecuteAsync(ct);
        _createdAccountIds.Add(created.Id!.Value);

        var contacts = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"contacts?$select=lastname&$filter=_parentcustomerid_value eq {created.Id}", ct: ct);
        var tasks = await _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get,
            $"tasks?$select=subject,_regardingobjectid_value&$filter=endswith(subject,'{tag}')", ct: ct);
        var contactIds = contacts["value"]!.AsArray().ToDictionary(c => (string)c!["lastname"]!, c => (string)c!["contactid"]!);

        Assert.Equal([$"given {tag}", $"held {tag}"], contactIds.Keys.Order());
        var regarding = tasks["value"]!.AsArray().ToDictionary(t => (string)t!["subject"]!, t => (string)t!["_regardingobjectid_value"]!);
        Assert.Equal(contactIds[$"held {tag}"], regarding[$"t1 {tag}"]);
        Assert.Equal(contactIds[$"given {tag}"], regarding[$"t2 {tag}"]);
        Assert.Equal(contactIds[$"given {tag}"], regarding[$"t3 {tag}"]);
        // Deleting the account deletes its contacts, and their tasks with them.
    }

    [Fact]
    public async Task DeepInsert_SingleValued_CreatesTheRelatedRecordAndLinksIt()
    {
        // #143: a record given for a single-valued navigation property is created and set as the lookup.
        var ct = TestContext.Current.CancellationToken;
        var lastName = $"Deep single {Guid.NewGuid():N}";

        var created = await _fixture.Client
            .DeepInsert(new LookupMappingTests.LookupAccount { Name = $"Deep single {Guid.NewGuid()}" })
            .WithRelated(a => a.PrimaryContact, new LookupMappingTests.LookupContact { LastName = lastName })
            .ExecuteAsync(ct);
        _createdAccountIds.Add(created.Id!.Value);

        var account = await _fixture.Client.Entity<LookupMappingTests.LookupAccount>(created.Id.Value)
            .Select(a => a.PrimaryContactId)
            .Expand(a => a.PrimaryContact, e => e.Select(c => c.LastName))
            .RetrieveAsync(ct);
        Assert.NotNull(account!.PrimaryContactId);
        _createdContactIds.Add(account.PrimaryContactId!.Value);
        Assert.Equal(lastName, account.PrimaryContact!.LastName);
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var contactId in _createdContactIds)
        {
            try
            {
                await _fixture.Client.Entity<Contact>()
                    .WithId(contactId)
                    .DeleteAsync();
            }
            catch
            {
                // Ignore cleanup errors
            }
        }

        foreach (var accountId in _createdAccountIds)
        {
            try
            {
                await _fixture.Client.Entity<Account>()
                    .WithId(accountId)
                    .DeleteAsync();
            }
            catch
            {
                // Ignore cleanup errors
            }
        }
    }
}
