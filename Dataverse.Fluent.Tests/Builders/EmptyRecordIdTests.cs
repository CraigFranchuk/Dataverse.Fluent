using Dataverse.Fluent.Builders;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A record ID that addresses a record must not be <see cref="Guid.Empty"/> (#358): the call throws, naming the
/// parameter, before any request is built.
/// </summary>
public class EmptyRecordIdTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    private static DataverseClient Client()
        => new("https://test.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"), new HttpClient(new TestHttpMessageHandler()));

    public static TheoryData<string, string, Action<DataverseClient>> Calls() => new()
    {
        { "Entity(id)", "id", c => c.Entity<TestAccount>(Guid.Empty) },
        { "Entity.WithId", "id", c => c.Entity<TestAccount>().WithId(Guid.Empty) },
        { "Read.WithId", "id", c => c.Entity<TestAccount>().Select(a => a.Name).WithId(Guid.Empty) },
        { "Write.WithId", "id", c => c.Entity<TestAccount>().Set("name", "x").WithId(Guid.Empty) },
        { "ForEntity", "entityId", c => c.ForEntity<TestAccount>(Guid.Empty) },
        { "Annotation(id)", "annotationId", c => c.Annotation(Guid.Empty) },
        { "Annotation.WithId", "annotationId", c => c.Annotation().WithId(Guid.Empty) },
        { "From<T>", "id", c => c.Associate().From<TestAccount>(Guid.Empty) },
        { "From(set)", "id", c => c.Associate().From("accounts", Guid.Empty) },
        { "To<T>", "id", c => c.Associate().From<TestAccount>(Id).Via("x").To<TestContact>(Guid.Empty) },
        { "To(set)", "id", c => c.Associate().From<TestAccount>(Id).Via("x").To("contacts", Guid.Empty) },
        { "AddUpdate", "id", c => c.Batch().AddUpdate(Guid.Empty, new TestAccount()) },
        { "AddUpsert", "id", c => c.Batch().AddUpsert(Guid.Empty, new TestAccount()) },
        { "AddDelete<T>", "id", c => c.Batch().AddDelete<TestAccount>(Guid.Empty) },
        { "AddDelete(set)", "id", c => c.Batch().AddDelete("accounts", Guid.Empty) },
        { "AddAssociate source", "id1", c => c.Batch().AddAssociate("accounts", Guid.Empty, "x", "contacts", Id) },
        { "AddAssociate target", "id2", c => c.Batch().AddAssociate("accounts", Id, "x", "contacts", Guid.Empty) },
        { "AddRetrieve<T>", "id", c => c.Batch().AddRetrieve<TestAccount>(Guid.Empty) },
        { "AddRetrieve(set)", "id", c => c.Batch().AddRetrieve<TestAccount>("accounts", Guid.Empty) },
    };

    [Theory]
    [MemberData(nameof(Calls))]
    public void AnEmptyId_Throws_NamingTheParameter(string site, string parameter, Action<DataverseClient> call)
    {
        var ex = Assert.Throws<EmptyRecordIdException>(() => call(Client()));

        Assert.Equal(parameter, ex.ParamName);
        Assert.Contains("Guid.Empty", ex.Message);
        Assert.NotNull(site);
    }

    [Fact]
    public void NoId_IsStillAccepted()
    {
        var client = Client();

        // A create has no ID; neither has an annotation that is still to be created.
        Assert.NotNull(client.Entity<TestAccount>());
        Assert.NotNull(client.Entity<TestAccount>(null));
        Assert.NotNull(client.Annotation());
        Assert.NotNull(client.Entity<TestAccount>(Id).WithId(Id));
    }
}
