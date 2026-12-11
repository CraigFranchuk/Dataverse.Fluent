using System.Net;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Models;

namespace Dataverse.Fluent.IntegrationTests.Contracts;

// Dataverse.Fluent.Sales builds each of its actions as a request for a batch (SalesAction.ToRequestAsync) and reads a
// batched action's response from its operation's body (#384). These send, as raw requests, the shapes the Sales unit
// tests pin, because this project does not reference Dataverse.Fluent.Sales. They find out whether Dataverse:
// - applies an unbound action (CloseIncident) queued after an update of the same case, in one changeset;
// - rolls that update back when the action fails;
// - answers a bound action (QualifyLead) inside a batch with its body: the created records in "value", each with its
//   @odata.type and primary key;
// - answers a batched conversion (ConvertQuoteToSalesOrder, ConvertSalesOrderToInvoice) with the record it created,
//   honouring the Prefer header of that one operation (the lookup annotations a typed read needs);
// - applies a collection-bound action (FulfillSalesOrder) queued after an update of the same order, in one changeset.
// All were checked 2026-12-10 and passed.
// Each test deletes the records it creates; the fixture's own cleanup is the fallback for those it saw being created.
// The fixture does not see what an action creates (the account of QualifyLead, a resolution activity), so the cleanup
// checks itself: a record it could not delete, or could not look for, fails the test when it ends (DisposeAsync).
[Collection("Dataverse Integration Tests")]
[Trait("Category", "Contract")]
public class ActionInBatchContractTests : IClassFixture<DataverseTestFixture>, IAsyncDisposable
{
    private const int Active = 0;
    private const int Resolved = 1;
    private const int ProblemSolved = 5;
    private const int Qualified = 3;
    private const int QuoteActive = 1;
    private const int QuoteInProgress = 2;
    private const int QuoteWon = 4;
    private const int OrderFulfilled = 3;
    private const int OrderPartial = 100002;

    // The header SalesClient's conversions send, so the customer and owner are read with their table.
    private const string LookupAnnotations = "odata.include-annotations=\"Microsoft.Dynamics.CRM.lookuplogicalname\"";
    private const string CustomerTable = "_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname";

    private readonly DataverseTestFixture _fixture;

    // What the cleanup could not delete, or could not look for.
    private readonly List<string> _left = [];

    public ActionInBatchContractTests(DataverseTestFixture fixture)
    {
        _fixture = fixture;
    }

    private static string Name(string label) => $"Action contract {label} {Guid.NewGuid():N}";

    private static string Describe(BatchResult result)
        => string.Join(" | ", result.Results.Select(e => $"{e.ContentId}: {e.Outcome} {(int)e.StatusCode} {e.Body}"));

    private async Task<Guid> CreateAsync(string entitySet, JsonObject payload, CancellationToken ct)
    {
        using var response = await _fixture.Client.Transport.SendAsync(new DataverseRequest(HttpMethod.Post, entitySet) { Payload = payload }, ct);
        return Assert.NotNull(response.EntityId);
    }

    // A case needs a customer.
    private Task<Guid> CreateCaseAsync(Guid accountId, string title, CancellationToken ct)
        => CreateAsync("incidents", new JsonObject { ["title"] = title, ["customerid_account@odata.bind"] = $"/accounts({accountId})" }, ct);

    private Task<JsonObject> ReadCaseAsync(Guid caseId, CancellationToken ct)
        => _fixture.Client.Transport.ExecuteRequestAsync(HttpMethod.Get, $"incidents({caseId})?$select=title,statecode,statuscode", ct: ct);

    // An update only: without If-Match a PATCH of a missing record would create it.
    private static DataverseRequest UpdateTitle(Guid caseId, string title)
        => new(HttpMethod.Patch, $"incidents({caseId})")
        {
            Payload = new JsonObject { ["title"] = title },
            Headers = { ["If-Match"] = "*" }
        };

    // The request SalesClient.CloseIncident builds.
    private static DataverseRequest CloseIncident(Guid caseId) => CloseIncidentBoundTo($"/incidents({caseId})");

    // The same request with the case named by any bind value: a path, or a Content-ID reference ($1).
    private static DataverseRequest CloseIncidentBoundTo(string bind)
        => new(HttpMethod.Post, "CloseIncident")
        {
            Payload = new JsonObject
            {
                ["IncidentResolution"] = new JsonObject
                {
                    ["subject"] = "Resolved by the contract test",
                    ["incidentid@odata.bind"] = bind
                },
                ["Status"] = ProblemSolved
            }
        };

    // Deletes the records in the order given, so a child goes before its parent. A record that was never created (no
    // ID) is skipped, and one already gone is not an error. One that is still there after the deletes is reported when
    // the test ends. Not cancelled with the test: cleanup runs to the end.
    private async Task DeleteAsync(params (string EntitySet, Guid? Id)[] records)
    {
        foreach (var (entitySet, id) in records.Distinct())
        {
            if (id is { } existing && await DeleteOrReportAsync(entitySet, existing) is { } errors)
                _left.Add($"{entitySet}({existing}): {errors}");
        }
    }

    // The waits before a delete that failed is sent again. A delete is safe to repeat.
    private static readonly TimeSpan[] DeleteRetryDelays = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5)];

    // Returns null when the record is gone, whatever the delete returned, and the error of each attempt when it is
    // still there after the last one. As DeleteOrReportAsync of SalesClientTests: a delete of a record an action
    // touched has returned 0x80040251 both when it took effect (2026-12-05, #324) and when it did not (2026-12-06,
    // #347), so a delete that fails is followed by a read, and is sent again after a wait.
    private async Task<string?> DeleteOrReportAsync(string entitySet, Guid id)
    {
        var errors = new List<string>();
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await _fixture.Client.Transport.SendAsync(
                    new DataverseRequest(HttpMethod.Delete, $"{entitySet}({id})"), CancellationToken.None);
                return null;
            }
            catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
            {
                return null;
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                if (!await StillThereAsync(entitySet, id))
                    return null;
            }

            if (attempt == DeleteRetryDelays.Length)
                return $"still there after {errors.Count} deletes. {string.Join(" | ", errors.Distinct())}";

            await Task.Delay(DeleteRetryDelays[attempt], CancellationToken.None);
        }
    }

    // Whether the record is still in the environment. A read that fails for any other reason counts as still there,
    // so a record is never left behind without a report.
    private async Task<bool> StillThereAsync(string entitySet, Guid id)
    {
        try
        {
            using var response = await _fixture.Client.Transport.SendAsync(
                new DataverseRequest(HttpMethod.Get, $"{entitySet}({id})?$select=createdon"), CancellationToken.None);
            return true;
        }
        catch (DataverseException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
        catch (Exception)
        {
            return true;
        }
    }

    // The records of a table that match a filter, for the cleanup. A search that fails finds nothing and is reported
    // when the test ends, naming what it looked for, so the deletes that follow it still run.
    private async Task<List<(string EntitySet, Guid? Id)>> FindAsync(string entitySet, string key, string filter, string what)
    {
        try
        {
            var rows = await _fixture.Client.Transport.ExecuteRequestAsync(
                HttpMethod.Get, $"{entitySet}?$select={key}&$filter={filter}", ct: CancellationToken.None);
            return [.. rows["value"]!.AsArray().Select(r => (entitySet, (Guid?)Guid.Parse((string)r![key]!)))];
        }
        catch (Exception ex)
        {
            _left.Add($"{what} could not be looked for, so one may be left: {ex.Message}");
            return [];
        }
    }

    // CloseIncident creates a resolution activity, which the fixture does not see. It is deleted with its case, as the
    // cleanup of SalesClientTests relies on; one that is left is deleted here.
    private async Task DeleteCaseAsync(Guid? caseId)
    {
        if (caseId is not { } id)
            return;

        var resolutions = await FindAsync("incidentresolutions", "activityid", $"_incidentid_value eq {id}", $"A resolution of incidents({id})");
        await DeleteAsync(("incidents", id));
        await DeleteAsync([.. resolutions]);
    }

    // QualifyLead creates records the fixture does not see. They are looked for before anything is deleted, so the
    // cleanup does not depend on the response under test, and the account in two ways: by the lead it came from, and
    // by its name, which is the lead's company. The records the response named are deleted as well, whatever the
    // searches found. The order is that of SalesClientTests' cleanup.
    // Needs live check: that a record QualifyLead creates has the lead as its originatingleadid, and that the account
    // it creates has the lead's company as its name.
    private async Task DeleteLeadAndWhatItCreatedAsync(Guid? leadId, string company, IEnumerable<(string EntitySet, Guid? Id)> created)
    {
        if (leadId is not { } id)
            return;

        var fromLead = $"_originatingleadid_value eq {id}";
        var opportunities = await FindAsync("opportunities", "opportunityid", fromLead, $"An opportunity created from leads({id})");
        var contacts = await FindAsync("contacts", "contactid", fromLead, $"A contact created from leads({id})");
        var accounts = await FindAsync("accounts", "accountid", fromLead, $"An account created from leads({id})");
        var namedAccounts = await FindAsync("accounts", "accountid", $"name eq '{company}'", $"The account named '{company}'");

        // The same record more than once is deleted once.
        await DeleteAsync([.. opportunities, .. contacts, .. created.Where(c => c.EntitySet != "accounts")]);
        await DeleteAsync(("leads", id));
        await DeleteAsync([.. accounts, .. namedAccounts, .. created.Where(c => c.EntitySet == "accounts")]);
    }

    // A quote is created as a draft; it is made active, then won, as SalesClientTests does before converting it.
    private async Task<Guid> CreateWonQuoteAsync(Guid accountId, CancellationToken ct)
    {
        var quoteId = await CreateAsync("quotes", new JsonObject
        {
            ["name"] = Name("quote"),
            ["customerid_account@odata.bind"] = $"/accounts({accountId})"
        }, ct);

        using (await _fixture.Client.Transport.SendAsync(new DataverseRequest(HttpMethod.Patch, $"quotes({quoteId})")
        {
            Payload = new JsonObject { ["statecode"] = QuoteActive, ["statuscode"] = QuoteInProgress },
            Headers = { ["If-Match"] = "*" }
        }, ct)) { }

        using (await _fixture.Client.Transport.SendAsync(new DataverseRequest(HttpMethod.Post, "WinQuote")
        {
            Payload = new JsonObject
            {
                ["QuoteClose"] = new JsonObject
                {
                    ["subject"] = "Won by the contract test",
                    ["quoteid@odata.bind"] = $"/quotes({quoteId})"
                },
                ["Status"] = QuoteWon
            }
        }, ct)) { }

        return quoteId;
    }

    private Task<Guid> CreateOrderAsync(Guid accountId, CancellationToken ct)
        => CreateAsync("salesorders", new JsonObject
        {
            ["name"] = Name("order"),
            ["customerid_account@odata.bind"] = $"/accounts({accountId})"
        }, ct);

    // The ID a conversion's response names, or null when it names none (what the test is there to find out).
    private static Guid? IdIn(string? body, string key)
    {
        if (string.IsNullOrWhiteSpace(body))
            return null;

        return JsonNode.Parse(body) is JsonObject record && record[key] is JsonValue value
            && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id) && id != Guid.Empty
            ? id
            : null;
    }

    // Reports what the cleanup of the test left, or may have left. Here and not in the test's finally, so the report
    // does not replace a failed assertion of the test.
    public ValueTask DisposeAsync()
    {
        GC.SuppressFinalize(this);
        return _left.Count == 0
            ? ValueTask.CompletedTask
            : ValueTask.FromException(new InvalidOperationException(
                $"The cleanup left, or may have left, {_left.Count} records in the environment:\n" + string.Join("\n", _left)));
    }

    // Checked 2026-12-10: passed (#376). Dataverse resolves a Content-ID reference in the parameter of an action: the case is
    // created by the first operation of the changeset, CloseIncident's resolution binds it as "$1", both operations
    // succeed (204) and the case ends up resolved (statecode 1, statuscode 5). The outcome is also written to the test output.
    // Earlier finding (unrelated shape): "@odata.id": "$1" in the record parameter of an unbound action was a 404, 0x80060888.
    [Fact]
    public async Task AnUnboundAction_WithAParameterBoundToACaseCreatedEarlierInTheChangeset_IsResolved()
    {
        ContractTest.RequireOptIn();
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var title = Name("created");
        Guid? accountId = null;

        try
        {
            accountId = await CreateAsync("accounts", new JsonObject { ["name"] = Name("customer") }, ct);

            var result = await client.Batch()
                .Add(new DataverseRequest(HttpMethod.Post, "incidents")
                {
                    Payload = new JsonObject { ["title"] = title, ["customerid_account@odata.bind"] = $"/accounts({accountId.Value})" }
                }, out var created)
                .Add(CloseIncidentBoundTo(created.Token))
                .ExecuteAsync(ct);

            TestContext.Current.TestOutputHelper?.WriteLine($"Create then CloseIncident bound to {created.Token}: {Describe(result)}");
            var cases = await FindAsync("incidents", "incidentid", $"title eq '{title}'", $"The case titled '{title}'");
            foreach (var found in cases.Where(c => c.Id is not null))
            {
                var read = await ReadCaseAsync(found.Id!.Value, ct);
                TestContext.Current.TestOutputHelper?.WriteLine($"The case afterwards: statecode {(int?)read["statecode"]}, statuscode {(int?)read["statuscode"]}");
            }

            Assert.True(result.AllSucceeded, Describe(result));
            var resolved = await ReadCaseAsync(Assert.Single(cases).Id!.Value, ct);
            Assert.Equal(Resolved, (int?)resolved["statecode"]);
            Assert.Equal(ProblemSolved, (int?)resolved["statuscode"]);
        }
        finally
        {
            foreach (var found in await FindAsync("incidents", "incidentid", $"title eq '{title}'", $"The case titled '{title}'"))
                await DeleteCaseAsync(found.Id);
            await DeleteAsync(("accounts", accountId));
        }
    }

    [Fact]
    public async Task AnUnboundAction_AfterAnUpdateInTheSameChangeset_AppliesBoth()
    {
        ContractTest.RequireOptIn();
        // Checked 2026-12-10: passed (#384).
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var title = Name("resolved");
        Guid? accountId = null, caseId = null;

        try
        {
            accountId = await CreateAsync("accounts", new JsonObject { ["name"] = Name("customer") }, ct);
            caseId = await CreateCaseAsync(accountId.Value, Name("open"), ct);

            var result = await client.Batch()
                .Add(UpdateTitle(caseId.Value, title))
                .Add(CloseIncident(caseId.Value))
                .ExecuteAsync(ct);

            Assert.True(result.AllSucceeded, Describe(result));
            var read = await ReadCaseAsync(caseId.Value, ct);
            Assert.Equal(title, (string?)read["title"]);
            Assert.Equal(Resolved, (int?)read["statecode"]);
            Assert.Equal(ProblemSolved, (int?)read["statuscode"]);
        }
        finally
        {
            await DeleteCaseAsync(caseId);
            await DeleteAsync(("accounts", accountId));
        }
    }

    [Fact]
    public async Task AnUnboundActionThatFails_RollsBackTheUpdateBeforeItInTheChangeset()
    {
        ContractTest.RequireOptIn();
        // Checked 2026-12-10: passed (#384).
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var title = Name("open");
        Guid? accountId = null, caseId = null;

        try
        {
            accountId = await CreateAsync("accounts", new JsonObject { ["name"] = Name("customer") }, ct);
            caseId = await CreateCaseAsync(accountId.Value, title, ct);

            // The action names a case that does not exist, so it fails after the update of the real one.
            var result = await client.Batch()
                .Add(UpdateTitle(caseId.Value, Name("rolled back")))
                .Add(CloseIncident(Guid.NewGuid()))
                .ExecuteAsync(ct);

            Assert.False(result.AllSucceeded, Describe(result));
            Assert.Equal(BatchOperationOutcome.RolledBack, result.Results[0].Outcome);
            Assert.Equal(BatchOperationOutcome.Failed, result.Results[1].Outcome);
            var read = await ReadCaseAsync(caseId.Value, ct);
            Assert.Equal(title, (string?)read["title"]);
            Assert.Equal(Active, (int?)read["statecode"]);
        }
        finally
        {
            await DeleteCaseAsync(caseId);
            await DeleteAsync(("accounts", accountId));
        }
    }

    [Fact]
    public async Task ABoundAction_InABatch_AnswersWithTheRecordsItCreated()
    {
        ContractTest.RequireOptIn();
        // Checked 2026-12-10: passed (#384).
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var created = new List<(string EntitySet, Guid? Id)>();
        var company = Name("company");
        Guid? leadId = null;

        try
        {
            leadId = await CreateAsync("leads", new JsonObject
            {
                ["subject"] = Name("lead"),
                ["firstname"] = "Contract",
                ["lastname"] = "QualifyLead",
                ["companyname"] = company
            }, ct);

            // The request SalesClient.QualifyLead builds, asking for the account only.
            var result = await client.Batch()
                .Add(new DataverseRequest(HttpMethod.Post, $"leads({leadId})/Microsoft.Dynamics.CRM.QualifyLead")
                {
                    Payload = new JsonObject
                    {
                        ["CreateAccount"] = true,
                        ["CreateContact"] = false,
                        ["CreateOpportunity"] = false,
                        ["Status"] = Qualified
                    }
                }, out var qualify)
                .ExecuteAsync(ct);

            var operation = result[qualify];
            Assert.True(operation.IsSuccess, Describe(result));
            Assert.False(string.IsNullOrWhiteSpace(operation.Body), "The batched QualifyLead answered without a body.");

            // What the response names is noted for the cleanup before anything is asserted about it.
            var records = JsonNode.Parse(operation.Body)!["value"] as JsonArray;
            foreach (var record in records?.OfType<JsonObject>() ?? [])
            {
                foreach (var (entitySet, key) in new[] { ("accounts", "accountid"), ("contacts", "contactid"), ("opportunities", "opportunityid") })
                {
                    if (record[key] is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id))
                        created.Add((entitySet, id));
                }
            }

            var account = Assert.Single(Assert.IsType<JsonArray>(records))!;
            Assert.Equal("#Microsoft.Dynamics.CRM.account", (string?)account["@odata.type"]);
            Assert.True(Guid.TryParse((string?)account["accountid"], out var accountId) && accountId != Guid.Empty, operation.Body);
        }
        finally
        {
            await DeleteLeadAndWhatItCreatedAsync(leadId, company, created);
        }
    }

    // A conversion creates a record the fixture does not see. It is looked for by the record it came from as well as
    // by the ID the response names, so the cleanup does not depend on the response under test. An order close or
    // quote close activity is deleted with its order or quote, as the cleanup of SalesClientTests relies on.
    [Fact]
    public async Task AConversion_InABatch_AnswersWithTheRecordItCreated_WithTheLookupAnnotationsItAskedFor()
    {
        ContractTest.RequireOptIn();
        // Checked 2026-12-10: passed (#384).
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null, quoteId = null, orderId = null;

        try
        {
            accountId = await CreateAsync("accounts", new JsonObject { ["name"] = Name("customer") }, ct);
            quoteId = await CreateWonQuoteAsync(accountId.Value, ct);

            // The request SalesClient.ConvertQuoteToSalesOrder builds.
            var result = await client.Batch()
                .Add(new DataverseRequest(HttpMethod.Post, "ConvertQuoteToSalesOrder")
                {
                    Payload = new JsonObject
                    {
                        ["QuoteId"] = quoteId.Value.ToString(),
                        ["ColumnSet"] = new JsonObject { ["AllColumns"] = true }
                    },
                    Headers = { ["Prefer"] = LookupAnnotations }
                }, out var convert)
                .ExecuteAsync(ct);

            var operation = result[convert];
            orderId = IdIn(operation.Body, "salesorderid");
            Assert.True(operation.IsSuccess, Describe(result));
            Assert.False(string.IsNullOrWhiteSpace(operation.Body), "The batched ConvertQuoteToSalesOrder answered without a body.");

            var order = Assert.IsType<JsonObject>(JsonNode.Parse(operation.Body));
            Assert.True(orderId is not null, operation.Body);
            Assert.Equal(quoteId.Value.ToString(), (string?)order["_quoteid_value"]);
            Assert.Equal(accountId.Value.ToString(), (string?)order["_customerid_value"]);
            Assert.Equal("account", (string?)order[CustomerTable]);
        }
        finally
        {
            var orders = quoteId is { } quote
                ? await FindAsync("salesorders", "salesorderid", $"_quoteid_value eq {quote}", $"An order converted from quotes({quote})")
                : [];
            await DeleteAsync([.. orders, ("salesorders", orderId)]);
            await DeleteAsync(("quotes", quoteId), ("accounts", accountId));
        }
    }

    [Fact]
    public async Task AnOrderConversion_InABatch_AnswersWithTheInvoiceItCreated_WithTheLookupAnnotationsItAskedFor()
    {
        ContractTest.RequireOptIn();
        // Checked 2026-12-10: passed (#384).
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        Guid? accountId = null, orderId = null, invoiceId = null;

        try
        {
            accountId = await CreateAsync("accounts", new JsonObject { ["name"] = Name("customer") }, ct);
            orderId = await CreateOrderAsync(accountId.Value, ct);

            // The request SalesClient.ConvertSalesOrderToInvoice builds.
            var result = await client.Batch()
                .Add(new DataverseRequest(HttpMethod.Post, "ConvertSalesOrderToInvoice")
                {
                    Payload = new JsonObject
                    {
                        ["SalesOrderId"] = orderId.Value.ToString(),
                        ["ColumnSet"] = new JsonObject { ["AllColumns"] = true }
                    },
                    Headers = { ["Prefer"] = LookupAnnotations }
                }, out var convert)
                .ExecuteAsync(ct);

            var operation = result[convert];
            invoiceId = IdIn(operation.Body, "invoiceid");
            Assert.True(operation.IsSuccess, Describe(result));
            Assert.False(string.IsNullOrWhiteSpace(operation.Body), "The batched ConvertSalesOrderToInvoice answered without a body.");

            var invoice = Assert.IsType<JsonObject>(JsonNode.Parse(operation.Body));
            Assert.True(invoiceId is not null, operation.Body);
            Assert.Equal(orderId.Value.ToString(), (string?)invoice["_salesorderid_value"]);
            Assert.Equal(accountId.Value.ToString(), (string?)invoice["_customerid_value"]);
            Assert.Equal("account", (string?)invoice[CustomerTable]);
        }
        finally
        {
            var invoices = orderId is { } order
                ? await FindAsync("invoices", "invoiceid", $"_salesorderid_value eq {order}", $"An invoice converted from salesorders({order})")
                : [];
            await DeleteAsync([.. invoices, ("invoices", invoiceId)]);
            await DeleteAsync(("salesorders", orderId), ("accounts", accountId));
        }
    }

    [Fact]
    public async Task ACollectionBoundAction_AfterAnUpdateInTheSameChangeset_AppliesBoth()
    {
        ContractTest.RequireOptIn();
        // Checked 2026-12-10: passed (#384).
        var ct = TestContext.Current.CancellationToken;
        var client = _fixture.Client;
        var name = Name("fulfilled");
        Guid? accountId = null, orderId = null;

        try
        {
            accountId = await CreateAsync("accounts", new JsonObject { ["name"] = Name("customer") }, ct);
            orderId = await CreateOrderAsync(accountId.Value, ct);

            // The request SalesClient.FulfillSalesOrder builds: the action is bound to the salesorders collection.
            var result = await client.Batch()
                .Add(new DataverseRequest(HttpMethod.Patch, $"salesorders({orderId})")
                {
                    Payload = new JsonObject { ["name"] = name },
                    Headers = { ["If-Match"] = "*" }
                })
                .Add(new DataverseRequest(HttpMethod.Post, "salesorders/Microsoft.Dynamics.CRM.FulfillSalesOrder")
                {
                    Payload = new JsonObject
                    {
                        ["OrderClose"] = new JsonObject
                        {
                            ["@odata.type"] = "Microsoft.Dynamics.CRM.orderclose",
                            ["subject"] = "Fulfilled by the contract test",
                            ["salesorderid@odata.bind"] = $"/salesorders({orderId})"
                        },
                        ["Status"] = OrderPartial
                    }
                })
                .ExecuteAsync(ct);

            Assert.True(result.AllSucceeded, Describe(result));
            var read = await client.Transport.ExecuteRequestAsync(
                HttpMethod.Get, $"salesorders({orderId})?$select=name,statecode,statuscode", ct: ct);
            Assert.Equal(name, (string?)read["name"]);
            Assert.Equal(OrderFulfilled, (int?)read["statecode"]);
            Assert.Equal(OrderPartial, (int?)read["statuscode"]);
        }
        finally
        {
            await DeleteAsync(("salesorders", orderId), ("accounts", accountId));
        }
    }
}
