using System.Text.Json;
using Dataverse.Fluent.Builders;
using Xunit;

namespace Dataverse.Fluent.Tests.Builders
{
    public class FetchBuilderTests
    {
        private readonly TestHttpMessageHandler _handler;
        private readonly DataverseClient _client;

        public FetchBuilderTests()
        {
            _handler = new TestHttpMessageHandler();
            var httpClient = new HttpClient(_handler);
            _client = new DataverseClient(
                "https://test.api.crm.dynamics.com/api/data/v9.2",
                () => Task.FromResult("test-token"),
                httpClient
            );
        }

        [Fact]
        public void BuildFetchXml_WithSingleAttribute_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAttribute(a => a.Name);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<entity name=\"testaccount\">", fetchXml);
            Assert.Contains("<attribute name=\"name\" />", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithMultipleAttributes_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAttributes(a => new { a.Name, a.Revenue, a.CreatedOn });

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<attribute name=\"name\" />", fetchXml);
            Assert.Contains("<attribute name=\"revenue\" />", fetchXml);
            Assert.Contains("<attribute name=\"createdon\" />", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithAllAttributes_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes();

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<all-attributes />", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithFilter_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddFilter(a => a.Revenue > 100000);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<filter type=\"and\">", fetchXml);
            Assert.Contains("<condition attribute=\"revenue\" operator=\"gt\" value=\"100000\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithMultipleFilters_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddFilter(a => a.Revenue > 100000)
                   .AddFilter(a => a.StateCode == 0);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<filter type=\"and\">", fetchXml);
            Assert.Contains("attribute=\"revenue\" operator=\"gt\"", fetchXml);
            Assert.Contains("attribute=\"statecode\" operator=\"eq\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_RepeatedFilters_AreCombinedWithAnd_AndOrStaysInsideItsPredicate()
        {
            // AddFilter took an operator that applied to every filter, the last call's winning (#102), so
            // AddFilter(a, "or").AddFilter(b) sent "a and b". Separate calls are now always combined with and.
            var fetchXml = _client.FetchBuilder<TestAccount>()
                .AddFilter(a => a.Revenue > 1 || a.NumberOfEmployees > 2)
                .AddFilter(a => a.StateCode == 0)
                .BuildFetchXml();

            Assert.Equal(
                "<fetch><entity name=\"testaccount\"><filter type=\"and\">" +
                "<filter type=\"or\"><condition attribute=\"revenue\" operator=\"gt\" value=\"1\" />" +
                "<condition attribute=\"numberofemployees\" operator=\"gt\" value=\"2\" /></filter>" +
                "<condition attribute=\"statecode\" operator=\"eq\" value=\"0\" />" +
                "</filter></entity></fetch>",
                fetchXml);
        }

        [Fact]
        public void AddFilter_TakesNoOperator()
        {
            var addFilter = Assert.Single(typeof(FetchBuilder<TestAccount>).GetMethods(), m => m.Name == nameof(FetchBuilder<TestAccount>.AddFilter));

            Assert.Single(addFilter.GetParameters());
        }

        [Fact]
        public void BuildFetchXml_WithComplexFilter_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddFilter(a => a.Revenue > 100000 && a.StateCode == 0);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<filter", fetchXml);
            Assert.Contains("attribute=\"revenue\"", fetchXml);
            Assert.Contains("attribute=\"statecode\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithStringContains_GeneratesLikeCondition()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddFilter(a => a.Name.Contains("Test"));

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("operator=\"like\"", fetchXml);
            Assert.Contains("%Test%", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithStringStartsWith_GeneratesLikeCondition()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddFilter(a => a.Name.StartsWith("Test"));

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("operator=\"like\"", fetchXml);
            Assert.Contains("Test%", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithOrder_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddOrder(a => a.Name);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<order attribute=\"name\"", fetchXml);
            Assert.DoesNotContain("descending=\"true\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithOrderDescending_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .AddOrder(a => a.Revenue, descending: true);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<order attribute=\"revenue\" descending=\"true\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithTop_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .Top(10);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("<fetch top=\"10\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithDistinct_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .Distinct();

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("distinct=\"true\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithNoLock_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .NoLock();

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("no-lock=\"true\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithPage_GeneratesCorrectXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            builder.AddAllAttributes()
                   .Page(2, 100);

            var fetchXml = builder.BuildFetchXml();

            Assert.Contains("page=\"2\"", fetchXml);
            Assert.Contains("count=\"100\"", fetchXml);
        }

        [Fact]
        public async Task ExecuteAsync_WithValidResponse_ReturnsDeserializedEntities()
        {
            var expectedAccounts = new[]
            {
                new TestAccount { AccountId = Guid.NewGuid(), Name = "Test Account 1", Revenue = 50000 },
                new TestAccount { AccountId = Guid.NewGuid(), Name = "Test Account 2", Revenue = 75000 }
            };

            var responseJson = new
            {
                value = expectedAccounts
            };

            _handler.AddJsonResponse(
                req => req.RequestUri!.ToString().Contains("testaccounts") && req.Method == HttpMethod.Get,
                responseJson
            );

            var builder = _client.FetchBuilder<TestAccount>();
            var results = await builder.AddAllAttributes().ExecuteAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, results.Count);
            Assert.Equal("Test Account 1", results[0].Name);
            Assert.Equal("Test Account 2", results[1].Name);
        }

        [Fact]
        public async Task StreamAsync_WithMultiplePages_FollowsThePagingCookie_AndReturnsEveryRow()
        {
            // This test used to answer the first request without morerecords and assert Count >= 1, so it never paged (#113).
            const string rawCookie = "<cookie page=\"1\"><accountid last=\"{BBBB}\" first=\"{AAAA}\" /></cookie>";
            var annotation = $"<cookie pagenumber=\"2\" pagingcookie=\"{Uri.EscapeDataString(Uri.EscapeDataString(rawCookie))}\" istracking=\"False\" />";
            var requests = new List<HttpRequestMessage>();

            _handler.AddResponse(
                req => { requests.Add(req); return true; },
                new HttpResponseMessage
                {
                    StatusCode = System.Net.HttpStatusCode.OK,
                    Content = new StringContent(JsonSerializer.Serialize(new Dictionary<string, object>
                    {
                        ["value"] = new[]
                        {
                            new { accountid = Guid.NewGuid(), name = "Account 1", revenue = 10000 },
                            new { accountid = Guid.NewGuid(), name = "Account 2", revenue = 20000 }
                        },
                        ["@Microsoft.Dynamics.CRM.morerecords"] = true,
                        ["@Microsoft.Dynamics.CRM.fetchxmlpagingcookie"] = annotation
                    }), System.Text.Encoding.UTF8, "application/json")
                }
            );

            _handler.AddResponse(
                req => { requests.Add(req); return true; },
                new HttpResponseMessage
                {
                    StatusCode = System.Net.HttpStatusCode.OK,
                    Content = new StringContent(JsonSerializer.Serialize(new
                    {
                        value = new[]
                        {
                            new { accountid = Guid.NewGuid(), name = "Account 3", revenue = 30000 }
                        }
                    }), System.Text.Encoding.UTF8, "application/json")
                }
            );

            var results = new List<TestAccount>();
            await foreach (var account in _client.FetchBuilder<TestAccount>(options: new FetchXmlOptions { MaxPageSize = 2 })
                .AddAttribute(a => a.Name)
                .AddOrder(a => a.Name)
                .StreamAsync(TestContext.Current.CancellationToken))
            {
                results.Add(account);
            }

            Assert.Equal(["Account 1", "Account 2", "Account 3"], results.Select(r => r.Name));
            Assert.Equal(2, requests.Count);

            var first = FetchOf(requests[0]);
            Assert.Equal("1", (string?)first.Attribute("page"));
            Assert.Equal("2", (string?)first.Attribute("count"));
            Assert.Null(first.Attribute("paging-cookie"));

            var second = FetchOf(requests[1]);
            Assert.Equal("2", (string?)second.Attribute("page"));
            Assert.Equal("2", (string?)second.Attribute("count"));
            Assert.Equal(rawCookie, (string?)second.Attribute("paging-cookie"));
            Assert.Equal("name", (string?)second.Element("entity")!.Element("attribute")!.Attribute("name"));
        }

        private static System.Xml.Linq.XElement FetchOf(HttpRequestMessage request)
        {
            var query = request.RequestUri!.Query;
            var encoded = query[(query.IndexOf("fetchXml=", StringComparison.Ordinal) + "fetchXml=".Length)..];
            var end = encoded.IndexOf('&');
            return System.Xml.Linq.XElement.Parse(Uri.UnescapeDataString(end >= 0 ? encoded[..end] : encoded));
        }

        [Fact]
        public void BuildFetchXml_CompleteExample_GeneratesValidXml()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            var fetchXml = builder
                .AddAttributes(a => new { a.Name, a.Revenue, a.CreatedOn })
                .AddFilter(a => a.Revenue > 100000 && a.StateCode == 0)
                .AddOrder(a => a.CreatedOn, descending: true)
                .Top(50)
                .NoLock()
                .BuildFetchXml();

            Assert.Contains("<fetch", fetchXml);
            Assert.Contains("top=\"50\"", fetchXml);
            Assert.Contains("no-lock=\"true\"", fetchXml);
            Assert.Contains("<entity name=\"testaccount\">", fetchXml);
            Assert.Contains("<attribute name=\"name\"", fetchXml);
            Assert.Contains("<attribute name=\"revenue\"", fetchXml);
            Assert.Contains("<attribute name=\"createdon\"", fetchXml);
            Assert.Contains("<filter", fetchXml);
            Assert.Contains("<order attribute=\"createdon\" descending=\"true\"", fetchXml);
        }

        [Fact]
        public void BuildFetchXml_WithTop_DoesNotIncludePagination()
        {
            var builder = _client.FetchBuilder<TestAccount>();
            var fetchXml = builder
                .AddAllAttributes()
                .Top(10)
                .BuildFetchXml();

            // Should have 'top' attribute
            Assert.Contains("top=\"10\"", fetchXml);
            
            // Should NOT have pagination attributes (page/count)
            Assert.DoesNotContain("page=", fetchXml);
            Assert.DoesNotContain("count=", fetchXml);
        }

        [Fact]
        public async Task ExecuteAsync_WithTop_DoesNotApplyAutoPagination()
        {
            var expectedAccounts = new[]
            {
                new TestAccount { AccountId = Guid.NewGuid(), Name = "Test Account 1", Revenue = 50000 }
            };

            var responseJson = new
            {
                value = expectedAccounts
            };

            _handler.AddJsonResponse(
                req => {
                    var url = req.RequestUri!.ToString();
                    // Verify URL contains 'top' in the FetchXML but not 'page' or 'count'
                    var decodedUrl = Uri.UnescapeDataString(url);
                    return url.Contains("testaccounts") 
                        && decodedUrl.Contains("top=") 
                        && !decodedUrl.Contains("page=") 
                        && !decodedUrl.Contains("count=");
                },
                responseJson
            );

            var builder = _client.FetchBuilder<TestAccount>();
            var results = await builder
                .AddAllAttributes()
                .Top(10)
                .ExecuteAsync(TestContext.Current.CancellationToken);

            Assert.Single(results);
            Assert.Equal("Test Account 1", results[0].Name);
        }
    }
}
