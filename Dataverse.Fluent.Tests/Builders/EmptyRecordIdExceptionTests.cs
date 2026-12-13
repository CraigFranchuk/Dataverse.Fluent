using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// An empty ID is bad data, not a mistake in the calling code (#401): the write throws <see cref="EmptyRecordIdException"/>,
/// which a caller can catch on its own, and which names the lookup that was given the ID.
/// </summary>
public class EmptyRecordIdExceptionTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static DataverseClient Client()
        => new("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(new TestHttpMessageHandler()));

    [DataverseEntity("incident", "incidents")]
    private sealed class Case
    {
        [DataverseLookup("customerid", "accounts")]
        public Guid? Customer { get; set; }

        [DataverseLookup("parentcaseid", "incidents")]
        public Guid? ParentCase { get; set; }

        [DataverseLookup("ownerid", "systemusers")]
        public Guid Owner { get; set; }

        [DataverseLookup("regardingobjectid")]
        [DataverseLookupTarget("account", "accounts", "regardingobjectid_account")]
        [DataverseLookupTarget("contact", "contacts", "regardingobjectid_contact")]
        public DataverseReference? Regarding { get; set; }

        public string? Title { get; set; }
    }

    [Fact]
    public void ItIsAnArgumentException_SoCodeThatCatchesThatKeepsWorking()
    {
        Assert.True(typeof(ArgumentException).IsAssignableFrom(typeof(EmptyRecordIdException)));
        Assert.Throws<EmptyRecordIdException>(() => Client().Entity<Case>().SetLookup(x => x.Customer, Guid.Empty));
    }

    public static TheoryData<string, string, Action<DataverseClient>> LookupCalls() => new()
    {
        { "relatedEntityId", "Customer", c => c.Entity<Case>().SetLookup(x => x.Customer, Guid.Empty) },
        { "relatedEntityId", "Owner", c => c.Entity<Case>().SetLookup(x => x.Owner, Guid.Empty) },
        { "relatedEntityId", "ParentCase", c => c.Entity<Case>().SetLookup(x => x.ParentCase, "incidents", Guid.Empty) },
        { "relatedEntityId", "Regarding", c => c.Entity<Case>().SetLookup(x => x.Regarding, "accounts", Guid.Empty) },
        { "relatedEntityId", "customerid_account", c => c.Entity<Case>().SetLookup("customerid_account", "accounts", Guid.Empty) },
        { "relatedEntityId", "Customer", c => c.Entity<Case>().Set(x => x.Title, "t").SetLookup(x => x.Customer, Guid.Empty) },
    };

    [Theory]
    [MemberData(nameof(LookupCalls))]
    public void ALookupGivenAnEmptyId_NamesTheLookup(string parameter, string lookup, Action<DataverseClient> call)
    {
        var ex = Assert.Throws<EmptyRecordIdException>(() => call(Client()));

        Assert.Equal(lookup, ex.Lookup);
        Assert.Equal(parameter, ex.ParamName);
        Assert.StartsWith($"The ID for lookup '{lookup}' is Guid.Empty, which addresses no record.", ex.Message);
    }

    [Fact]
    public void TheMessageSaysHowToClearTheLookup_ForTheNameItWasGiven()
    {
        var typed = Assert.Throws<EmptyRecordIdException>(() => Client().Entity<Case>().SetLookup(x => x.Customer, Guid.Empty));
        var named = Assert.Throws<EmptyRecordIdException>(() => Client().Entity<Case>().SetLookup("customerid_account", "accounts", Guid.Empty));

        Assert.Equal(
            "The ID for lookup 'Customer' is Guid.Empty, which addresses no record. Pass the ID of the record to bind, or clear the lookup with Set(x => x.Customer, null). (Parameter 'relatedEntityId')",
            typed.Message);
        Assert.Equal(
            "The ID for lookup 'customerid_account' is Guid.Empty, which addresses no record. Pass the ID of the record to bind, or clear the lookup with Set(\"customerid_account@odata.bind\", null). (Parameter 'relatedEntityId')",
            named.Message);
    }

    [Fact]
    public void ARecordsOwnEmptyId_HasNoLookup()
    {
        var ex = Assert.Throws<EmptyRecordIdException>(() => Client().Entity<Case>().WithId(Guid.Empty));

        Assert.Null(ex.Lookup);
        Assert.Equal("id", ex.ParamName);
        Assert.StartsWith("The record ID is Guid.Empty, which addresses no record.", ex.Message);
    }

    public static TheoryData<string, Action<DataverseClient>> RecordIdCalls() => new()
    {
        { "Entity(id)", c => c.Entity<Case>(Guid.Empty) },
        { "Read.WithId", c => c.Entity<Case>().Select(x => x.Title).WithId(Guid.Empty) },
        { "Write.WithId", c => c.Entity<Case>().Set(x => x.Title, "t").WithId(Guid.Empty) },
        { "ForEntity", c => c.ForEntity<Case>(Guid.Empty) },
        { "Annotation(id)", c => c.Annotation(Guid.Empty) },
        { "Associate.From", c => c.Associate().From<Case>(Guid.Empty) },
        { "Associate.To", c => c.Associate().From<Case>(Id).Via("x").To("contacts", Guid.Empty) },
        { "Batch.AddUpdate", c => c.Batch().AddUpdate(Guid.Empty, new Case()) },
        { "Batch.AddDelete", c => c.Batch().AddDelete("incidents", Guid.Empty) },
        { "Batch.AddAssociate", c => c.Batch().AddAssociate("incidents", Id, "x", "contacts", Guid.Empty) },
        { "Batch.AddRetrieve", c => c.Batch().AddRetrieve<Case>(Guid.Empty) },
    };

    [Theory]
    [MemberData(nameof(RecordIdCalls))]
    public void EveryEmptyRecordId_ThrowsTheSameException(string site, Action<DataverseClient> call)
    {
        var ex = Assert.Throws<EmptyRecordIdException>(() => call(Client()));

        Assert.True(ex.Lookup is null, site);
        Assert.False(string.IsNullOrEmpty(ex.ParamName), site);
        Assert.StartsWith("The record ID is Guid.Empty, which addresses no record.", ex.Message);
    }

    [Fact]
    public void AReferenceWithAnEmptyId_ThrowsIt_WithoutALookup()
    {
        var ex = Assert.Throws<EmptyRecordIdException>(() => new DataverseReference("account", Guid.Empty));

        Assert.Null(ex.Lookup);
        Assert.Equal("id", ex.ParamName);
    }

    [Fact]
    public void ACodingError_IsNotAnEmptyRecordIdException()
    {
        var entity = Client().Entity<Case>();

        // A property with no [DataverseLookup], a null argument, an expression that is not a property.
        var notALookup = Record.Exception(() => entity.SetLookup(x => x.Title, Id));
        var nullLookup = Record.Exception(() => entity.SetLookup((System.Linq.Expressions.Expression<Func<Case, Guid?>>)null!, Id));
        var notAProperty = Record.Exception(() => entity.SetLookup(x => x.Owner.ToString(), Id));
        var wrongTarget = Record.Exception(() => entity.SetLookup(x => x.Regarding, "incidents", Id));

        foreach (var ex in new[] { notALookup, nullLookup, notAProperty, wrongTarget })
        {
            Assert.IsAssignableFrom<ArgumentException>(ex);
            Assert.IsNotType<EmptyRecordIdException>(ex);
        }
    }

    [Fact]
    public void TheCallerFromTheIssue_CanSingleOutAnEmptyIdAndKeepGoing()
    {
        var client = Client();
        var batch = client.Batch();
        var failures = new List<EmptyRecordIdException>();
        var rows = new[] { (Customer: Id, Parent: Id), (Customer: Guid.Empty, Parent: Id), (Customer: Id, Parent: Guid.Empty) };

        foreach (var row in rows)
        {
            try
            {
                batch.Add(client.Entity<Case>()
                    .SetLookup(x => x.Customer, row.Customer)
                    .SetLookup(x => x.ParentCase, row.Parent)
                    .ToCreateRequest(), out _);
            }
            catch (EmptyRecordIdException ex)
            {
                failures.Add(ex);
            }
        }

        Assert.Equal(new[] { "Customer", "ParentCase" }, failures.Select(f => f.Lookup));
    }

    [Fact]
    public void ACallThatThrows_ChangesNothing()
    {
        var write = Client().Entity<Case>().Set(x => x.Title, "t").SetLookup(x => x.Customer, Id);

        Assert.Throws<EmptyRecordIdException>(() => write.SetLookup(x => x.Customer, Guid.Empty));
        Assert.Throws<EmptyRecordIdException>(() => write.SetLookup(x => x.Regarding, "accounts", Guid.Empty));

        Assert.Equal(
            $"{{\"title\":\"t\",\"customerid@odata.bind\":\"/accounts({Id})\"}}",
            write.ToCreateRequest().Payload!.ToJsonString());
    }
}
