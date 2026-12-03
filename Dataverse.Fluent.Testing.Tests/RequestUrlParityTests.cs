namespace Dataverse.Fluent.Testing.Tests;

// The fake resolves a request URL as the HTTP transport does (#203). It keeps its own copy of the client's RequestUrl,
// whose internals are not part of the client's contract with the package; these tests keep the two in step.
public class RequestUrlParityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "accounts?$top=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "/accounts?$top=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "/api/data/v9.2/accounts?$top=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "/API/DATA/V9.2/accounts")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "/api/data/v9.2?$top=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "https://org.crm.dynamics.com/api/data/v9.2/accounts?$top=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "HTTPS://ORG.crm.dynamics.com/api/data/v9.2/accounts")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "https://org.crm.dynamics.com:443/api/data/v9.2/accounts#top")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "https://org.crm.dynamics.com")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "https://org.crm.dynamics.com?x=1")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "/api/data/v9.20/accounts")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "/api/data/v9.2/accounts(accountnumber='a b')")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "https://attacker.example.com/api/data/v9.2/accounts?$skiptoken=2")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "http://user:pw@other.example.com:8080/api/data/v9.2/accounts")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "https://[::1]:5000/api/data/v9.2/accounts")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "accounts#fragment")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2", "")]
    [InlineData("https://org.crm.dynamics.com/api/data/v9.2/", "https://org.crm.dynamics.com/api/data/v9.2/accounts")]
    [InlineData("https://org.crm.dynamics.com/", "https://org.crm.dynamics.com/accounts")]
    [InlineData("https://org.crm.dynamics.com", "/accounts")]
    public void TheFake_ResolvesAUrl_AsTheClientDoes(string baseUrl, string url)
    {
        Assert.Equal(RequestUrl.ToRelative(baseUrl, url), FakeRequest.ToRelative(url, baseUrl));
    }

    [Fact]
    public void AUrlLongerThanUriAccepts_IsResolvedAsTheClientDoes()
    {
        const string BaseUrl = "https://org.crm.dynamics.com/api/data/v9.2";
        var url = $"{BaseUrl}/accounts?$filter=" + new string('x', 70_000);

        Assert.Equal(RequestUrl.ToRelative(BaseUrl, url), FakeRequest.ToRelative(url, BaseUrl));
    }

    [Fact]
    public async Task ARootedUrl_IsMatchedAndRecordedRelativeToTheBaseUrl()
    {
        // #203: it was recorded as api/data/v9.2/accounts and matched no route.
        var fake = new FakeDataverseTransport();
        var route = fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());

        await fake.CreateClient().Transport.ExecuteRequestAsync(HttpMethod.Get, "/api/data/v9.2/accounts?$top=1", ct: Ct);

        var request = Assert.Single(route.Requests);
        Assert.Equal("accounts", request.Path);
        Assert.Equal("1", request.Query["$top"]);
    }

    [Fact]
    public async Task AnAbsoluteUrlOnAnotherHost_IsResolvedUnderTheBaseUrl()
    {
        var fake = new FakeDataverseTransport();
        var route = fake.OnGet("accounts").RespondWithEntities(Array.Empty<Account>());

        await fake.CreateClient().Transport.ExecuteRequestAsync(
            HttpMethod.Get, "https://other.example.com/api/data/v9.2/accounts?$skiptoken=2", ct: Ct);

        Assert.Equal("2", Assert.Single(route.Requests).Query["$skiptoken"]);
    }
}
