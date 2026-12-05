using System.Text.Json.Nodes;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// The targets of an overridden polymorphic lookup come from the most derived declaration that lists any (issue #28):
/// an override's own targets replace the list it overrides, and an override without any keeps it.
/// </summary>
public class OverriddenLookupTargetTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    public abstract class Sale
    {
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public virtual DataverseReference? CustomerId { get; set; }
    }

    // Repeats the base's list: the issue's case, which was rejected as declaring each target twice.
    [DataverseEntity("opportunity", "opportunities")]
    public class Repeating : Sale
    {
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public override DataverseReference? CustomerId { get; set; }
    }

    // Narrows the list to accounts.
    [DataverseEntity("opportunity", "opportunities")]
    public class AccountsOnly : Sale
    {
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public override DataverseReference? CustomerId { get; set; }
    }

    // Declares no targets: keeps the base's.
    [DataverseEntity("opportunity", "opportunities")]
    public class Keeping : Sale
    {
        public override DataverseReference? CustomerId { get; set; }
    }

    // Two levels: the nearest declaration with targets wins.
    [DataverseEntity("opportunity", "opportunities")]
    public class KeepingTheNarrowedList : AccountsOnly
    {
        public override DataverseReference? CustomerId { get; set; }
    }

    // A property hidden with 'new' overrides nothing, so it keeps nothing: it must declare its own targets.
    [DataverseEntity("opportunity", "opportunities")]
    public class Hiding : Sale
    {
        [DataverseLookup("customerid")]
        public new DataverseReference? CustomerId { get; set; }
    }

    private static IEnumerable<string> Targets<T>()
        => DataverseTypeMapping.Mappings.For<T>().Members.Single(m => m.Property.Name == nameof(Sale.CustomerId)).Targets.Select(t => t.LogicalName);

    [Fact]
    public void AnOverrideRepeatingTheBasesTargets_HasEachOnce()
        => Assert.Equal(["account", "contact"], Targets<Repeating>());

    [Fact]
    public void AnOverrideWithItsOwnTargets_ReplacesTheBasesList()
        => Assert.Equal(["account"], Targets<AccountsOnly>());

    [Fact]
    public void AnOverrideWithoutTargets_KeepsTheBasesList()
        => Assert.Equal(["account", "contact"], Targets<Keeping>());

    [Fact]
    public void TheNearestDeclarationWithTargets_Wins()
        => Assert.Equal(["account"], Targets<KeepingTheNarrowedList>());

    [Fact]
    public void AHidingProperty_DoesNotKeepTheHiddenPropertysTargets()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For<Hiding>());

        Assert.Contains("needs at least one [DataverseLookupTarget", ex.Message);
    }

    [Fact]
    public void TheReplacedList_IsTheOneWritesUse()
    {
        var client = new DataverseClient(new NullTransport());

        var account = client.Entity<AccountsOnly>(Id).SetFrom(new AccountsOnly { CustomerId = new DataverseReference("account", Id) })
            .ToUpdateRequest().Payload!;
        var ex = Assert.Throws<InvalidOperationException>(() =>
            client.Entity<AccountsOnly>(Id).Set(o => o.CustomerId, new DataverseReference("contact", Id)));

        Assert.Equal($"{{\"customerid_account@odata.bind\":\"/accounts({Id})\"}}", account.ToJsonString());
        Assert.Contains("'contact', which is not one of its targets (account)", ex.Message);
    }

    private sealed class NullTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
            => Task.FromResult(DataverseResponse.FromJson(new JsonObject()));
    }
}
