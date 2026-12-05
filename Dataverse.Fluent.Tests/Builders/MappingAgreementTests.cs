using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

/// <summary>
/// <see cref="DataverseEntityMapping"/> describes exactly what the client sends (issue #27): a member it does not
/// describe is rejected, a member it says is never written is not, by <c>SetFrom</c> or by <c>Set</c>.
/// </summary>
public class MappingAgreementTests
{
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [DataverseEntity("account", "accounts")]
    public class WithIncludedField
    {
        public string? Name { get; set; }

        [JsonInclude]
        public string? AccountNumber;
    }

    [DataverseEntity("account", "accounts")]
    public class WithIncludedPrivateProperty
    {
        public string? Name { get; set; }

        [JsonInclude]
        private string? AccountNumber { get; set; }
    }

    [DataverseEntity("account", "accounts")]
    public class Account
    {
        public string? Name { get; set; }

        [DataverseReadOnly(DataverseOperation.Create)]
        public string? AccountNumber { get; set; }

        // System.Text.Json reads it but cannot write it.
        public string? Description { private get; set; }

        // A private setter used through [JsonInclude] is still a public property: mapped, written and read.
        [JsonInclude]
        public string? Telephone1 { get; private set; }

        [JsonIgnore]
        public string? Scratch { get; set; }

        [JsonExtensionData]
        public Dictionary<string, JsonElement>? Extra { get; set; }

        [JsonPropertyName("statecode@OData.Community.Display.V1.FormattedValue")]
        public string? StateText { get; set; }

        [JsonPropertyName("_parentaccountid_value")]
        public Guid? ParentAccountId { get; set; }

        public void Fill(string description, string telephone)
        {
            Description = description;
            Telephone1 = telephone;
        }
    }

    private static EntityBuilder<Account> Builder() => new DataverseClient(new NullTransport()).Entity<Account>(Id);

    [Fact]
    public void AnIncludedField_IsRejected_NamingIt()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For<WithIncludedField>());

        Assert.Equal("WithIncludedField.AccountNumber is a field marked [JsonInclude]. A model maps columns with public properties: " +
            "declare it as public string AccountNumber { get; set; }, or remove [JsonInclude].", ex.Message);
        Assert.Throws<InvalidOperationException>(() =>
            new DataverseClient(new NullTransport()).Entity<WithIncludedField>().SetFrom(new WithIncludedField { AccountNumber = "1" }));
    }

    [DataverseEntity("incident", "incidents")]
    public class TwoColumnsWithOneName
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("title")]
        public string? Subject { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class NamesThatDifferInCase
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("Title")]
        public string? Subject { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupAndItsValueName
    {
        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? Contact { get; set; }

        [JsonPropertyName("_primarycontactid_value")]
        public Guid? ContactValue { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupAndItsBind
    {
        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? Contact { get; set; }

        [JsonPropertyName("primarycontactid@odata.bind")]
        public string? ContactBind { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class TwoLookupsOnOneColumn
    {
        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? Contact { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? SameContact { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class ReferenceAndItsTable
    {
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public DataverseReference? Customer { get; set; }

        [JsonPropertyName("_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname")]
        public string? CustomerTable { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class ColumnAndNavigation
    {
        [JsonPropertyName("parentcaseid")]
        public string? Parent { get; set; }

        [JsonPropertyName("parentcaseid")]
        public ColumnAndNavigation? ParentCase { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class IgnoredTwin
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonIgnore]
        [JsonPropertyName("title")]
        public string? Subject { get; set; }

        // Computed: no setter and no mapping, so it holds no name.
        public string? title => Title;
    }

    // System.Text.Json rejects two properties under one name on the first read or write, naming one of them
    // (#224). The mapping rejects them first, naming both and the name: also a name only the client adds, such as a
    // lookup's bind or a polymorphic lookup's annotation.
    [Theory]
    [InlineData(typeof(TwoColumnsWithOneName), "Title", "Subject", "title")]
    [InlineData(typeof(NamesThatDifferInCase), "Title", "Subject", "Title")]
    [InlineData(typeof(LookupAndItsValueName), "Contact", "ContactValue", "_primarycontactid_value")]
    [InlineData(typeof(LookupAndItsBind), "Contact", "ContactBind", "primarycontactid@odata.bind")]
    [InlineData(typeof(TwoLookupsOnOneColumn), "Contact", "SameContact", "_primarycontactid_value")]
    [InlineData(typeof(ReferenceAndItsTable), "Customer", "CustomerTable", "_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname")]
    [InlineData(typeof(ColumnAndNavigation), "Parent", "ParentCase", "parentcaseid")]
    public void TwoPropertiesWithOneName_AreRejected_NamingBoth(Type model, string first, string second, string name)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For(model));

        Assert.Equal($"{model.Name}.{first} and {model.Name}.{second} are both mapped to '{name}'. " +
            "A name can be mapped by one property: remove one of them, or exclude it with [JsonIgnore].", ex.Message);
    }

    [Fact]
    public async Task TwoPropertiesWithOneName_FailARequest_WithTheSameMessage()
    {
        var client = new DataverseClient(new NullTransport());

        var read = await Assert.ThrowsAsync<InvalidOperationException>(
            () => client.Entity<TwoColumnsWithOneName>(Id).RetrieveAsync(TestContext.Current.CancellationToken));
        var write = Assert.Throws<InvalidOperationException>(
            () => client.Entity<LookupAndItsBind>().SetFrom(new LookupAndItsBind()));

        Assert.StartsWith("TwoColumnsWithOneName.Title and TwoColumnsWithOneName.Subject are both mapped to 'title'.", read.Message);
        Assert.StartsWith("LookupAndItsBind.Contact and LookupAndItsBind.ContactBind are both mapped to 'primarycontactid@odata.bind'.", write.Message);
    }

    [Fact]
    public void AnIgnoredProperty_HoldsNoName()
        => Assert.Equal(["title"], DataverseTypeMapping.Mappings.For<IgnoredTwin>().Members
            .Where(m => m.Kind != DataverseMemberKind.Ignored).Select(m => m.Name));

    [Fact]
    public void AnIncludedPropertyThatIsNotPublic_IsRejected_NamingIt()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => DataverseTypeMapping.Mappings.For<WithIncludedPrivateProperty>());

        Assert.StartsWith("WithIncludedPrivateProperty.AccountNumber is a property that is not public, marked [JsonInclude].", ex.Message);
    }

    [Fact]
    public void WhatTheMappingSaysIsWritten_IsWhatSetFromWrites()
    {
        var account = new Account
        {
            Name = "n",
            AccountNumber = "1",
            Scratch = "s",
            Extra = new() { ["x"] = JsonDocument.Parse("1").RootElement },
            StateText = "Active",
            ParentAccountId = Guid.NewGuid()
        };
        account.Fill("d", "555");

        var create = new DataverseClient(new NullTransport()).Entity<Account>().SetFrom(account).ToCreateRequest().Payload!;
        var update = Builder().SetFrom(account).ToUpdateRequest().Payload!;

        foreach (var member in DataverseTypeMapping.Mappings.For<Account>().Members)
        {
            Assert.True(member.IsWrittenOnCreate == create.ContainsKey(member.Name), $"{member.Property.Name} on create");
            Assert.True(member.IsWrittenOnUpdate == update.ContainsKey(member.Name), $"{member.Property.Name} on update");
        }

        Assert.Equal(["name", "telephone1"], update.Select(p => p.Key));
    }

    [Fact]
    public void APropertyWithoutAPublicGetter_IsAColumnThatIsNotWritten()
    {
        var member = DataverseTypeMapping.Mappings.For<Account>().Members.Single(m => m.Property.Name == nameof(Account.Description));

        Assert.Equal(DataverseMemberKind.Column, member.Kind);
        Assert.False(member.IsWrittenOnCreate);
        Assert.False(member.IsWrittenOnUpdate);
    }

    [Fact]
    public void Set_OnAnIgnoredProperty_Throws()
    {
        var ignored = Assert.Throws<ArgumentException>(() => Builder().Set(a => a.Scratch, "s"));
        var extension = Assert.Throws<ArgumentException>(() => Builder().Set(a => a.Extra, []));

        Assert.StartsWith("Account.Scratch is not a column ([JsonIgnore] or [JsonExtensionData]), so it is never written.", ignored.Message);
        Assert.StartsWith("Account.Extra is not a column", extension.Message);
    }

    [Fact]
    public void Set_OnAnAnnotation_Throws()
    {
        var ex = Assert.Throws<ArgumentException>(() => Builder().Set(a => a.StateText, "Active"));

        Assert.StartsWith("Account.StateText reads the annotation 'statecode@OData.Community.Display.V1.FormattedValue', which a write cannot set.", ex.Message);
    }

    [Fact]
    public void Set_OnALookupValueName_Throws_PointingAtDataverseLookup()
    {
        var ex = Assert.Throws<ArgumentException>(() => Builder().Set(a => a.ParentAccountId, Guid.NewGuid()));

        Assert.StartsWith("Account.ParentAccountId reads the lookup 'parentaccountid' by its value name '_parentaccountid_value', " +
            "which Dataverse rejects in a write. Map it with [DataverseLookup]", ex.Message);
    }

    [Fact]
    public void Set_OnAReadOnlyColumn_StillWritesIt_AndSetByName_WritesAnything()
    {
        var payload = Builder()
            .Set(a => a.AccountNumber, "1")
            .Set("scratch", "s")
            .ToUpdateRequest().Payload!;

        Assert.Equal("{\"accountnumber\":\"1\",\"scratch\":\"s\"}", payload.ToJsonString());
    }

    private sealed class NullTransport : IDataverseTransport
    {
        public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";

        public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
            => Task.FromResult(DataverseResponse.FromJson(new JsonObject()));
    }
}
