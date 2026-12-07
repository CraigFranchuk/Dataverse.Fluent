using Dataverse.Fluent.Models;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Tests.Builders;

public class EntityBuilderSelectTests
{
    private DataverseClient CreateTestClient(TestHttpMessageHandler handler)
    {
        var httpClient = new HttpClient(handler);
        return new DataverseClient(
            "https://test.crm.dynamics.com/api/data/v9.2",
            () => Task.FromResult("test-token"),
            httpClient
        );
    }

    [Fact]
    public async Task Select_WithMultipleProperties_BuildsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains($"testaccounts({accountId})?$select=name,revenue"),
            new { accountid = accountId, name = "Test Account", revenue = 1000000 }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .Select("name", "revenue")
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Test Account", result.Name);
    }

    [Fact]
    public async Task Select_WithLambdaExpression_BuildsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains($"testaccounts({accountId})?$select=name,revenue"),
            new { accountid = accountId, name = "Test Account", revenue = 1000000 }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .Select(a => new { a.Name, a.Revenue })
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Test Account", result.Name);
    }

    [Fact]
    public async Task Select_WithSingleProperty_BuildsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains($"testaccounts({accountId})?$select=name"),
            new { accountid = accountId, name = "Test Account" }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .Select(a => a.Name)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Test Account", result.Name);
    }

    [Fact]
    public async Task Select_WithJsonPropertyNameAttribute_UsesAttributeName()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains($"testaccounts({accountId})?$select=accountid,accountnumber"),
            new { accountid = accountId, accountnumber = "ACC-001" }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .Select(a => new { a.AccountId, a.AccountNumber })
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public void Select_WithNullLambda_ThrowsArgumentNullException()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        var builder = client.Entity<TestAccount>();

        Assert.Throws<ArgumentNullException>(() => 
            builder.Select((System.Linq.Expressions.Expression<Func<TestAccount, object>>)null!));
    }

    [Fact]
    public async Task Select_WithEmptyArray_SelectsNothing()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req => !req.DecodedUrl().Contains("$select="),
            new { accountid = accountId, name = "Test Account" }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .Select()  // Empty select
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task SelectAll_IncludesAllPropertiesFromType()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req =>
            {
                var url = req.DecodedUrl();
                return url.Contains("$select=") &&
                       url.Contains("accountid") &&
                       url.Contains("name") &&
                       url.Contains("revenue") &&
                       url.Contains("numberofemployees") &&
                       url.Contains("createdon") &&
                       url.Contains("statecode") &&
                       url.Contains("accountnumber");
            },
            new
            {
                accountid = accountId,
                name = "Test Account",
                revenue = 1000000,
                numberofemployees = 100,
                createdon = DateTime.UtcNow,
                statecode = 0,
                accountnumber = "ACC-001"
            }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .SelectAll()
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
        Assert.Equal("Test Account", result.Name);
        Assert.Equal(1000000, result.Revenue);
    }

    [Fact]
    public async Task SelectAll_DoesNotIncludeDuplicateProperties()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req =>
            {
                var url = req.DecodedUrl();
                var selectMatch = System.Text.RegularExpressions.Regex.Match(url, @"\$select=([^&]+)");
                if (!selectMatch.Success) return false;

                var properties = selectMatch.Groups[1].Value.Split(',');
                var distinctProperties = properties.Distinct().ToList();
                
                return properties.Length == distinctProperties.Count;
            },
            new { accountid = accountId, name = "Test Account" }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .SelectAll()
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task Select_CalledTwice_AddsToTheFirstSelection()
    {
        // A second Select used to replace the first here, while it added to it on a query (#105).
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        handler.AddJsonResponse(_ => true, new { accountid = accountId, name = "A", revenue = 1000000 });

        await client.Entity<TestAccount>()
            .WithId(accountId)
            .Select(a => a.Name)
            .Select(a => new { a.Revenue, a.Name })
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.Equal("name,revenue", Assert.Single(handler.Requests).QueryOption("$select"));
    }

    [Fact]
    public async Task Select_WithAlternateKey_BuildsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains("testaccounts(accountnumber='ACC-001')?$select=name,revenue"),
            new { accountid = Guid.NewGuid(), name = "Test Account", revenue = 1000000 }
        );

        var result = await client.Entity<TestAccount>()
            .UsingAlternateKey(a => a.AccountNumber, "ACC-001")
            .Select(a => new { a.Name, a.Revenue })
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task Select_WithCompositeAlternateKey_BuildsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains("testaccounts(accountnumber='ACC-001',statecode=0)?$select=name"),
            new { accountid = Guid.NewGuid(), name = "Test Account" }
        );

        var result = await client.Entity<TestAccount>()
            .UsingAlternateKey("accountnumber", "ACC-001")
            .UsingAlternateKey("statecode", 0)
            .Select(a => a.Name)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task Create_WithoutRepresentationSelector_SendsNoSelect()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { accountid = Guid.NewGuid() });

        await client.Entity<TestAccount>()
            .Set(a => a.Name, "New Account")
            .ReturnRepresentation()
            .CreateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://test.crm.dynamics.com/api/data/v9.2/testaccounts", request.DecodedUrl);
    }

    [Fact]
    public async Task ReturnRepresentation_WithSelector_SelectsTheReturnedPropertiesOnCreate()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { accountid = Guid.NewGuid(), name = "New Account" });

        var result = await client.Entity<TestAccount>()
            .Set(a => a.Name, "New Account")
            .ReturnRepresentation(a => new { a.Name, a.Revenue })
            .CreateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("name,revenue", request.QueryOption("$select"));
        Assert.Equal("return=representation", request.Header("Prefer"));
        Assert.Equal("New Account", result.Entity?.Name);
    }

    [Fact]
    public async Task ReturnRepresentation_WithSelector_SelectsTheReturnedPropertiesOnUpdate()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        handler.AddJsonResponse(_ => true, new { accountid = accountId, name = "Updated Account" });

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .Set(a => a.Name, "Updated Account")
            .ReturnRepresentation(a => a.Name)
            .UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal($"https://test.crm.dynamics.com/api/data/v9.2/testaccounts({accountId})?$select=name", request.DecodedUrl);
        Assert.Equal("Updated Account", result?.Name);
    }

    [Fact]
    public async Task ReturnRepresentation_WithSelector_SelectsTheReturnedPropertiesOnUpsertByAlternateKey()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { name = "Upserted" });

        await client.Entity<TestAccount>()
            .UsingAlternateKey(a => a.AccountNumber, "ACC-001")
            .Set(a => a.Name, "Upserted")
            .ReturnRepresentation(a => a.Name)
            .UpsertAsync(ct: TestContext.Current.CancellationToken);

        Assert.Equal(
            "https://test.crm.dynamics.com/api/data/v9.2/testaccounts(accountnumber='ACC-001')?$select=name",
            Assert.Single(handler.Requests).DecodedUrl);
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("upsert by key")]
    public async Task ReturnRepresentation_WithSelector_CalledTwice_CombinesTheColumns(string operation)
    {
        // A second selector call used to replace the first, while Select on a read adds to it (#120).
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { name = "A", revenue = 1 });
        var ct = TestContext.Current.CancellationToken;

        var write = operation switch
        {
            "create" => client.Entity<TestAccount>().Set(a => a.Name, "A"),
            "update" => client.Entity<TestAccount>(Guid.NewGuid()).Set(a => a.Name, "A"),
            _ => client.Entity<TestAccount>().UsingAlternateKey(a => a.AccountNumber, "ACC-001").Set(a => a.Name, "A"),
        };
        write = write.ReturnRepresentation(a => a.Name).ReturnRepresentation(a => new { a.Revenue, R2 = a.Revenue, a.Name });
        _ = operation switch
        {
            "create" => (object)await write.CreateAsync(ct),
            "update" => await write.UpdateAsync(ct),
            _ => await write.UpsertAsync(ct: ct),
        };

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name,revenue", request.QueryOption("$select"));
        Assert.Equal("return=representation", request.Header("Prefer"));
    }

    [Fact]
    public async Task ReturnRepresentation_TheFullRecordThenASelector_SelectsOnlyTheSelectorsColumns()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { name = "A" });

        await client.Entity<TestAccount>(Guid.NewGuid())
            .Set(a => a.Name, "A")
            .ReturnRepresentation()
            .ReturnRepresentation(a => a.Name)
            .UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Equal("return=representation", request.Header("Prefer"));
    }

    [Fact]
    public async Task ReturnRepresentation_MinimalThenASelector_ReturnsTheSelectedColumns()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        handler.AddJsonResponse(_ => true, new { name = "A" });

        await client.Entity<TestAccount>(Guid.NewGuid())
            .Set(a => a.Name, "A")
            .ReturnMinimal()
            .ReturnRepresentation(a => a.Name)
            .UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Equal("name", request.QueryOption("$select"));
        Assert.Equal("return=representation", request.Header("Prefer"));
    }

    [Theory]
    [InlineData("minimal", "return=minimal")]
    [InlineData("full", "return=representation")]
    [InlineData("off", null)]
    public async Task ReturnRepresentation_WithSelector_IsClearedByALaterReturnCall(string laterCall, string? expectedPrefer)
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();
        handler.AddResponse(_ => true, new HttpResponseMessage(System.Net.HttpStatusCode.NoContent));

        var write = client.Entity<TestAccount>(accountId)
            .Set(a => a.Name, "x")
            .ReturnRepresentation(a => a.Name);
        write = laterCall switch
        {
            "minimal" => write.ReturnMinimal(),
            "full" => write.ReturnRepresentation(),
            _ => write.ReturnRepresentation(false)
        };
        await write.UpdateAsync(TestContext.Current.CancellationToken);

        var request = Assert.Single(handler.Requests);
        Assert.Null(request.QueryOption("$select"));
        Assert.Equal(expectedPrefer, request.Header("Prefer"));
    }

    [Fact]
    public async Task SelectAll_CombinedWithOtherMethods_BuildsCorrectUrl()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var accountId = Guid.NewGuid();

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains($"testaccounts({accountId})?$select=") &&
                   req.Headers.Contains("Prefer"),
            new
            {
                accountid = accountId,
                name = "Test Account",
                revenue = 1000000,
                numberofemployees = 100,
                createdon = DateTime.UtcNow,
                statecode = 0,
                accountnumber = "ACC-001"
            }
        );

        var result = await client.Entity<TestAccount>()
            .WithId(accountId)
            .SelectAll()
            .IncludeFormattedValues()
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    [Fact]
    public async Task Select_WithTypeWithoutJsonAttributes_UsesLowercasePropertyNames()
    {
        var handler = new TestHttpMessageHandler();
        var client = CreateTestClient(handler);
        var id = Guid.NewGuid();

        handler.AddJsonResponse(
            req => req.DecodedUrl().Contains("?$select=") &&
                   req.DecodedUrl().Contains("name"),
            new { id = id, name = "Test" }
        );

        var result = await client.Entity<SimpleEntity>()
            .WithId(id)
            .Select(e => e.Name)
            .RetrieveAsync(TestContext.Current.CancellationToken);

        Assert.NotNull(result);
    }

    // Test POCO without JsonPropertyName attributes
    [EntitySet("simpleentities")]
    public class SimpleEntity
    {
        public Guid Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public int Value { get; set; }
    }
}
