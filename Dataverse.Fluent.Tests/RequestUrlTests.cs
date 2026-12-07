namespace Dataverse.Fluent.Tests;

// How every part of the client resolves a request URL against the base URL (#79).
public class RequestUrlTests
{
    private const string BaseUrl = "https://org.crm.dynamics.com/api/data/v9.2";

    [Theory]
    [InlineData("accounts?$top=1", "accounts?$top=1")]
    [InlineData("/accounts?$top=1", "accounts?$top=1")]
    [InlineData("/api/data/v9.2/accounts?$top=1", "accounts?$top=1")]
    [InlineData("/API/DATA/V9.2/accounts", "accounts")]
    [InlineData("/api/data/v9.2?$top=1", "?$top=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2/accounts?$top=1", "accounts?$top=1")]
    [InlineData("HTTPS://ORG.crm.dynamics.com/api/data/v9.2/accounts", "accounts")]
    [InlineData("https://org.crm.dynamics.com:443/api/data/v9.2/accounts#top", "accounts")]
    [InlineData("https://org.crm.dynamics.com", "")]
    [InlineData("https://org.crm.dynamics.com?x=1", "?x=1")]
    // Only the whole leading segments are the base path.
    [InlineData("/api/data/v9.20/accounts", "api/data/v9.20/accounts")]
    // A key or query that holds characters Uri would escape is kept as written.
    [InlineData("/api/data/v9.2/accounts(accountnumber='a b')", "accounts(accountnumber='a b')")]
    [InlineData("", "")]
    public void ResolvesEveryForm_ToTheSameRelativeUrl(string url, string expected)
    {
        Assert.Equal(expected, RequestUrl.ToRelative(BaseUrl, url, out var otherHost));
        Assert.Null(otherHost);
    }

    [Theory]
    [InlineData("https://attacker.example.com/api/data/v9.2/accounts?$skiptoken=2", "attacker.example.com")]
    [InlineData("http://user:pw@other.example.com:8080/api/data/v9.2/accounts?$skiptoken=2", "other.example.com")]
    [InlineData("https://[::1]:5000/api/data/v9.2/accounts?$skiptoken=2", "[::1]")]
    public void AnAbsoluteUrlOnAnotherHost_ResolvesUnderTheBaseUrl_AndNamesTheHost(string url, string host)
    {
        Assert.Equal("accounts?$skiptoken=2", RequestUrl.ToRelative(BaseUrl, url, out var otherHost));
        Assert.Equal(host, otherHost);
    }

    [Fact]
    public void AUrlLongerThanUriAccepts_IsResolved()
    {
        // System.Uri cannot parse a URL over 65,519 characters; the length check must still see where it is going.
        var url = $"{BaseUrl}/accounts?$filter=" + new string('x', 70_000);

        Assert.Equal(70_000 + "accounts?$filter=".Length, RequestUrl.ToRelative(BaseUrl, url).Length);
    }

    [Theory]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2/")]
    [InlineData("https://org.crm.dynamics.com/")]
    [InlineData("https://org.crm.dynamics.com")]
    public void TheBaseUrl_MayEndInASlash_OrHaveNoPath(string baseUrl)
    {
        Assert.Equal("accounts", RequestUrl.ToRelative(baseUrl, baseUrl.TrimEnd('/') + "/accounts"));
    }
}
