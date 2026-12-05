using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// A property with no <c>set</c> or <c>init</c> accessor holds a value the model computes: it is not a column unless
/// it is mapped explicitly or the constructor fills it (issue #30).
/// </summary>
public class ComputedPropertyTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [DataverseEntity("contact", "contacts")]
    public class Contact
    {
        public string? FirstName { get; set; }

        public string? LastName { get; private set; }

        public string? MiddleName { get; init; }

        public string Display => FirstName + "!";

        public string DisplayWithBody
        {
            get { return FirstName + "?"; }
        }

        public string? Nickname { get; }

        // Computed, but mapped explicitly.
        [DataverseColumn("fullname")]
        public string FullName => $"{FirstName} {LastName}";

        [JsonInclude]
        public string Suffix => "Jr.";
    }

    // Immutable: the only public constructor fills the get-only properties, so they are columns.
    [DataverseEntity("account", "accounts")]
    public class ImmutableAccount
    {
        public ImmutableAccount(string? name, string? accountNumber)
        {
            Name = name;
            AccountNumber = accountNumber;
        }

        public string? Name { get; }

        public string? AccountNumber { get; }

        public string Label => $"{Name} ({AccountNumber})";
    }

    [DataverseEntity("account", "accounts")]
    public class MarkedConstructor
    {
        public MarkedConstructor()
        {
        }

        [JsonConstructor]
        public MarkedConstructor(string? name)
        {
            Name = name;
        }

        public string? Name { get; }
    }

    // A resolver can map a computed property, as an attribute can.
    [DataverseEntity("account", "accounts")]
    public class Resolved
    {
        public string Code => "A";
    }

    private sealed class CodeResolver : IDataverseNameResolver
    {
        public string? ResolvePropertyName(MemberInfo member) => member.DeclaringType == typeof(Resolved) ? "new_code" : null;

        public string? ResolveEntitySetName(Type type) => null;
    }

    private static DataverseMemberKind Kind<T>(string property)
        => DataverseTypeMapping.Mappings.For<T>().Members.Single(m => m.Property.Name == property).Kind;

    [Theory]
    [InlineData(nameof(Contact.Display), DataverseMemberKind.Ignored)]
    [InlineData(nameof(Contact.DisplayWithBody), DataverseMemberKind.Ignored)]
    [InlineData(nameof(Contact.Nickname), DataverseMemberKind.Ignored)]
    [InlineData(nameof(Contact.FirstName), DataverseMemberKind.Column)]
    [InlineData(nameof(Contact.LastName), DataverseMemberKind.Column)]
    [InlineData(nameof(Contact.MiddleName), DataverseMemberKind.Column)]
    [InlineData(nameof(Contact.FullName), DataverseMemberKind.Column)]
    [InlineData(nameof(Contact.Suffix), DataverseMemberKind.Column)]
    public void AComputedProperty_IsNotAColumn_UnlessMappedExplicitly(string property, DataverseMemberKind kind)
        => Assert.Equal(kind, Kind<Contact>(property));

    [Fact]
    public async Task AComputedProperty_IsNeitherSelectedNorWritten()
    {
        var transport = new RecordingTransport();
        var client = new DataverseClient(transport);

        await client.Entity<Contact>(Id).SelectAll().RetrieveAsync(TestContext.Current.CancellationToken);
        var payload = client.Entity<Contact>().SetFrom(new Contact { FirstName = "Ann", MiddleName = "B" }).ToCreateRequest().Payload!;

        Assert.EndsWith("?$select=firstname,lastname,middlename,fullname,suffix", Uri.UnescapeDataString(transport.Requests[0].Url));
        Assert.Equal("{\"firstname\":\"Ann\",\"middlename\":\"B\",\"fullname\":\"Ann \",\"suffix\":\"Jr.\"}", payload.ToJsonString());
    }

    [Fact]
    public void Set_OnAComputedProperty_SaysHowToMapIt()
    {
        var ex = Assert.Throws<ArgumentException>(() => new DataverseClient(new RecordingTransport()).Entity<Contact>().Set(c => c.Display, "x"));

        Assert.StartsWith("Contact.Display has no set or init accessor, so it is computed rather than a column", ex.Message);
        Assert.Contains("Map it with [DataverseColumn] to write it", ex.Message);
    }

    [Fact]
    public async Task AGetOnlyPropertyTheConstructorFills_IsAColumn_SelectedAndRead()
    {
        var transport = new RecordingTransport("""{ "name": "Contoso", "accountnumber": "A-1" }""");
        var client = new DataverseClient(transport);

        var account = (await client.Entity<ImmutableAccount>(Id).SelectAll().RetrieveAsync(TestContext.Current.CancellationToken))!;

        Assert.Equal(DataverseMemberKind.Column, Kind<ImmutableAccount>(nameof(ImmutableAccount.Name)));
        Assert.Equal(DataverseMemberKind.Ignored, Kind<ImmutableAccount>(nameof(ImmutableAccount.Label)));
        Assert.EndsWith($"accounts({Id})?$select=name,accountnumber", Uri.UnescapeDataString(transport.Requests[0].Url));
        Assert.Equal("Contoso (A-1)", account.Label);
    }

    [Fact]
    public void AGetOnlyPropertyTheJsonConstructorFills_IsAColumn()
        => Assert.Equal(DataverseMemberKind.Column, Kind<MarkedConstructor>(nameof(MarkedConstructor.Name)));

    [Fact]
    public void AComputedPropertyAResolverNames_IsAColumn()
    {
        // The resolver answers for Resolved alone, so registering it cannot affect other tests.
        DataverseTypeMapping.RegisterResolver(new CodeResolver());

        Assert.Equal(DataverseMemberKind.Column, Kind<Resolved>(nameof(Resolved.Code)));
    }

    private sealed class RecordingTransport(string response = "{}") : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
        public List<DataverseRequest> Requests { get; } = [];

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Requests.Add(request);
            return Task.FromResult(DataverseResponse.FromJson(JsonNode.Parse(response)));
        }
    }
}
