using System.Reflection;

namespace Dataverse.Fluent.Tests;

/// <summary>
/// <see cref="DataverseMappings"/>: the client's mappings (<c>client.Mappings</c>), which follow the registered
/// resolvers, and mappings that stand alone, with resolvers of their own.
/// </summary>
public class DataverseMappingsTests
{
    [DataverseEntity("account", "accounts")]
    private class Account
    {
        [DataverseColumn("name")] public string? Name { get; set; }
        public Contact? PrimaryContact { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    private class Contact
    {
        public string? FullName { get; set; }
    }

    // Mapped by no attribute: only a resolver makes these models.
    private class Ticket
    {
        public string? Number { get; set; }
        public string Label => $"#{Number}";
        public Customer? Customer { get; set; }
    }

    private class Customer
    {
        public string? Name { get; set; }
    }

    private sealed class TicketResolver(string prefix = "") : IDataverseNameResolver
    {
        public string? ResolvePropertyName(MemberInfo member)
            => member.DeclaringType == typeof(Ticket) && member.Name == nameof(Ticket.Number) ? prefix + "ticketnumber"
                : member.DeclaringType == typeof(Ticket) && member.Name == nameof(Ticket.Label) ? prefix + "label"
                : null;

        public string? ResolveEntitySetName(Type type)
            => type == typeof(Ticket) ? "incidents" : type == typeof(Customer) ? "accounts" : null;

        public string? ResolveEntityLogicalName(Type type)
            => type == typeof(Ticket) ? "incident" : type == typeof(Customer) ? "account" : null;
    }

    // ────────── The client's mappings ──────────

    [Fact]
    public void ClientMappings_DescribeAType()
    {
        using var client = new DataverseClient("https://org.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"));

        var mapping = client.Mappings.For<Account>();

        Assert.Equal(("account", "accounts"), (mapping.LogicalName, mapping.EntitySet));
        Assert.Equal(["name", "primarycontact"], mapping.Members.Select(m => m.Name));
        Assert.Equal(typeof(Account), client.Mappings.For(typeof(Account)).Type);
        Assert.True(client.Mappings.IsMapped(typeof(Account)));
        Assert.False(client.Mappings.IsMapped(typeof(Ticket)));
    }

    [Fact]
    public void ClientMappings_AreTheProcessWideMappings_OnTheInterfaceToo()
    {
        using var client = new DataverseClient("https://org.crm.dynamics.com/api/data/v9.2", () => Task.FromResult("t"));
        IDataverseClient asInterface = client;

        Assert.Same(DataverseTypeMapping.Mappings, client.Mappings);
        Assert.Same(DataverseTypeMapping.Mappings, asInterface.Mappings);
    }

    [Fact]
    public void For_NullType_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => DataverseTypeMapping.Mappings.For(null!));
        Assert.Throws<ArgumentNullException>(() => DataverseTypeMapping.Mappings.IsMapped(null!));
        Assert.Throws<ArgumentNullException>(() => new DataverseMappings().For(null!));
        Assert.Throws<ArgumentNullException>(() => new DataverseMappings().IsMapped(null!));
    }

    // ────────── Mappings that stand alone ──────────

    [Fact]
    public void Standalone_WithNoResolver_MapsByAttributes()
    {
        var mappings = new DataverseMappings();

        var mapping = mappings.For<Account>();

        Assert.Equal(("account", "accounts"), (mapping.LogicalName, mapping.EntitySet));
        Assert.Equal(DataverseMemberKind.Navigation, mapping.Members.Single(m => m.Property.Name == "PrimaryContact").Kind);
        Assert.False(mappings.IsMapped(typeof(Ticket)));
        Assert.False(mappings.For<Customer>().IsMapped);
    }

    [Fact]
    public void Standalone_MapsByItsResolvers_ThenAttributes()
    {
        var mappings = new DataverseMappings(new TicketResolver());

        var ticket = mappings.For<Ticket>();

        Assert.True(mappings.IsMapped(typeof(Ticket)));
        Assert.Equal(("incident", "incidents"), (ticket.LogicalName, ticket.EntitySet));
        Assert.Equal("ticketnumber", ticket.Members.Single(m => m.Property.Name == "Number").Name);
        // A get-only property the resolver names is a column, not a computed one.
        Assert.Equal(DataverseMemberKind.Column, ticket.Members.Single(m => m.Property.Name == "Label").Kind);
        // A related type only the resolver maps is a navigation property.
        var customer = ticket.Members.Single(m => m.Property.Name == "Customer");
        Assert.Equal((DataverseMemberKind.Navigation, typeof(Customer)), (customer.Kind, customer.RelatedType));
        // Attributes still apply to what the resolver does not answer for.
        Assert.Equal("accounts", mappings.For<Account>().EntitySet);
    }

    [Fact]
    public void Standalone_ResolversAreConsultedInOrder()
    {
        var mappings = new DataverseMappings(new TicketResolver("first_"), new TicketResolver("second_"));

        Assert.Equal("first_ticketnumber", mappings.For<Ticket>().Members.Single(m => m.Property.Name == "Number").Name);
    }

    [Fact]
    public void Standalone_DoesNotRegisterItsResolvers_AndIsNotSeenByOthers()
    {
        var mappings = new DataverseMappings(new TicketResolver());
        mappings.For<Ticket>();

        Assert.False(DataverseTypeMapping.Mappings.IsMapped(typeof(Ticket)));
        Assert.False(DataverseTypeMapping.Mappings.For<Customer>().IsMapped);
        Assert.False(new DataverseMappings().IsMapped(typeof(Ticket)));
        // Without the resolver the related type is not mapped, so the property that holds it is refused.
        Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For<Ticket>());
        Assert.Throws<InvalidOperationException>(() => new DataverseMappings().For<Ticket>());
    }

    [Fact]
    public void Standalone_TwoWithDifferentResolvers_MapTheSameTypeDifferently()
    {
        var one = new DataverseMappings(new TicketResolver("a_"));
        var two = new DataverseMappings(new TicketResolver("b_"));

        Assert.Equal("a_ticketnumber", one.For<Ticket>().Members[0].Name);
        Assert.Equal("b_ticketnumber", two.For<Ticket>().Members[0].Name);
        Assert.Equal("a_ticketnumber", one.For<Ticket>().Members[0].Name);
    }

    [Fact]
    public void Standalone_InvalidMapping_Throws_LikeTheClient()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => new DataverseMappings().For<BadLookup>());

        Assert.Contains("[DataverseLookup]", ex.Message);
    }

    [DataverseEntity("incident", "incidents")]
    private class BadLookup
    {
        [DataverseLookup("customerid", "accounts")] public string? Customer { get; set; }
    }

    [Fact]
    public void Constructor_NullResolver_Throws()
    {
        Assert.Throws<ArgumentNullException>(() => new DataverseMappings(null!));
        Assert.Throws<ArgumentNullException>(() => new DataverseMappings(new TicketResolver(), null!));
    }

    [Fact]
    public void Constructor_CopiesTheResolvers()
    {
        IDataverseNameResolver[] resolvers = [new TicketResolver("a_")];
        var mappings = new DataverseMappings(resolvers);

        resolvers[0] = new TicketResolver("b_");

        Assert.Equal("a_ticketnumber", mappings.For<Ticket>().Members[0].Name);
    }
}
