using Dataverse.Fluent.Builders;

namespace Dataverse.Fluent.Tests.Builders;

// The URL forms are the ones Dataverse returns in OData-EntityId (checked 2026-12-01): accounts(<id>) for a create, and
// the alternate key, with text quoted and nothing percent-encoded, for an upsert through that key.
public class ODataEntityIdTests
{
    private const string Base = "https://org.crm.dynamics.com/api/data/v9.2/";
    private static readonly Guid Id = Guid.Parse("11111111-1111-1111-1111-111111111111");

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111")]
    [InlineData(Base + "accounts(11111111-1111-1111-1111-111111111111)")]
    [InlineData("  " + Base + "accounts(11111111-1111-1111-1111-111111111111)  ")]
    [InlineData(Base + "accounts(accountid=11111111-1111-1111-1111-111111111111)")]
    // An elastic table: the ID with its partition, whose text may hold anything.
    [InlineData(Base + "accounts(accountid=11111111-1111-1111-1111-111111111111,partitionid='p1')")]
    [InlineData(Base + "accounts(partitionid='p(1',accountid=11111111-1111-1111-1111-111111111111)")]
    [InlineData(Base + "accounts(accountid=11111111-1111-1111-1111-111111111111,partitionid='a,b=22222222-2222-2222-2222-222222222222')")]
    [InlineData(Base + "accounts(accountid=11111111-1111-1111-1111-111111111111,partitionid='o''b')")]
    public void TryParse_UrlThatIdentifiesTheRecordByItsId_ReturnsTheId(string url)
        => Assert.Equal(Id, ODataEntityId.TryParse(url));

    // Until 2.0 the first GUID after the last '(' was returned, so an alternate key's value was reported as the record
    // ID (#49).
    [Theory]
    [InlineData(Base + "accounts(new_externalid='11111111-1111-1111-1111-111111111111')")]
    [InlineData(Base + "accounts(new_code='k(11111111-1111-1111-1111-111111111111')")]
    [InlineData(Base + "accounts(new_code='a b&c')")]
    [InlineData(Base + "accounts(new_code='o''b')")]
    [InlineData(Base + "accounts(_parentaccountid_value=11111111-1111-1111-1111-111111111111)")]
    [InlineData(Base + "accounts(new_code='k(1',_parentaccountid_value=11111111-1111-1111-1111-111111111111)")]
    [InlineData(Base + "accounts(new_number=42,new_code='x')")]
    public void TryParse_UrlThatIdentifiesTheRecordByAnAlternateKey_ReturnsNull(string url)
        => Assert.Null(ODataEntityId.TryParse(url));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(Base + "accounts")]
    [InlineData(Base + "accounts(not-a-guid)")]
    [InlineData(Base + "accounts(11111111-1111-1111-1111-111111111111")]
    // Two unquoted GUIDs that are not lookups: the URL does not say which is the ID.
    [InlineData(Base + "accounts(a=11111111-1111-1111-1111-111111111111,b=22222222-2222-2222-2222-222222222222)")]
    public void TryParse_AnythingElse_ReturnsNull(string? url)
        => Assert.Null(ODataEntityId.TryParse(url));
}
