# Dataverse.Fluent.Testing

A fake transport for unit testing code that uses [Dataverse.Fluent](https://www.nuget.org/packages/Dataverse.Fluent).
Your code runs the real fluent builders, the fake answers their requests from routes your test sets up, and the test
asserts on the exact requests that were sent. No Dataverse environment and no mocking library are needed.

```bash
dotnet add package Dataverse.Fluent.Testing
```

## A first test

```csharp
using Dataverse.Fluent.Testing;

[Fact]
public async Task Onboarding_CreatesAContactForTheAccount()
{
    var accountId = Guid.NewGuid();
    var fake = new FakeDataverseTransport();
    fake.OnGet("accounts").RespondWithEntities([new Account { AccountId = accountId, Name = "Contoso" }]);
    fake.OnPost("contacts").RespondWithCreated();

    var service = new OnboardingService(fake.CreateClient());   // takes IDataverseClient
    await service.OnboardAsync("Contoso", "Smith");

    var query = fake.Requests[0];
    Assert.Equal("name eq 'Contoso'", query.Query["$filter"]);

    var create = fake.Requests[1];
    Assert.Equal("Smith", (string?)create.Payload!["lastname"]);
    Assert.Equal($"/accounts({accountId})", (string?)create.Payload["parentcustomerid_account@odata.bind"]);
}
```

To inject the fake through dependency injection, register the client it creates:
`services.AddSingleton<IDataverseClient>(fake.CreateClient())`. For Dynamics 365 Sales,
`new SalesClient(fake.CreateClient())` works the same way:

```csharp
var fake = new FakeDataverseTransport();
var win = fake.OnPost("WinOpportunity").RespondWithNoContent();

await new SalesClient(fake.CreateClient()).WinOpportunity(opportunityId, 1000m).ExecuteAsync();

Assert.Equal(1000m, (decimal?)Assert.Single(win.Requests).Payload!["OpportunityClose"]!["actualrevenue"]);
```

## Routes

A route matches a method and a path. The path is relative to the base URL, decoded, and without the query string:
`accounts`, `accounts(00000000-0000-0000-0000-000000000001)`, `accounts/Microsoft.Dynamics.CRM.CreateMultiple`, `WhoAmI`.
`*` matches any text within one path segment, `**` matches any text including `/`, and the rest must match with its
case, because Dataverse rejects `Accounts` or `whoami` with a 404.

```csharp
fake.OnGet("accounts")            // queries
fake.OnGet("accounts(*)")         // retrieves by ID or alternate key
fake.OnPost("accounts")           // creates
fake.OnPatch("accounts(*)")       // updates and upserts
fake.OnDelete("accounts(*)")      // deletes
fake.OnPost("WinOpportunity")     // unbound actions
fake.OnGet("accounts(*)/**")      // anything under a record: bound functions, related records
fake.On(HttpMethod.Get, "...")    // any method
fake.On(r => r.Path.EndsWith("/$ref"))   // any condition
```

A pattern that could never match a path is refused with `ArgumentException`: a URL, a pattern ending in `/`, or one
with a query (`accounts?$top=1`). Match a query option with `When`.

`When` narrows a route, for example by query option:

```csharp
fake.OnGet("accounts")
    .When(r => r.GetQueryOption("$filter")?.Contains("statecode eq 0") == true)
    .RespondWithEntities(activeAccounts);
```

When several routes match a request, the one added last answers it. A test can therefore override a default route
set up in a shared fixture. A request that no route matches throws `InvalidOperationException`. The message names
the request with its query, says which route matched the method and path but not its `When` condition, and lists the
routes. A test cannot pass on a request it did not expect.

## Responses

| Method | Answers |
|--------|---------|
| `RespondWithEntities(records, nextLink?, totalCount?, deltaLink?, moreRecords?)` | Queries, FetchXML, delta queries: `{ "value": [...] }` |
| `RespondWithEntity(record, statusCode?, etag?)` | Retrieves, function and action results, creates that return the record |
| `RespondWithCreated(id?)` | Creates and upserts: 204 with the `OData-EntityId` header (a new ID per request when omitted). A request with `ReturnRepresentation()` throws: answer it with `RespondWithEntity(record, HttpStatusCode.Created)` |
| `RespondWithBulkCreated()` | `CreateMultiple`: one new ID per record in the request |
| `RespondWithNoContent()` | Updates, deletes, associations |
| `RespondWithJson(json, statusCode?)` | Any JSON body |
| `RespondWithError(statusCode, errorCode?, message?)` | A Dataverse error, thrown as `DataverseException` |
| `Throw(exception)` | A failure that never reached Dataverse, such as `HttpRequestException` |
| `Respond(request => response)` | Anything else, built from the request |

Records are written in the shape Dataverse returns them, so the builders read them back into your types. That
includes mapped column names, lookups as `_x_value`, and a `DataverseReference` with its table.

Each `Respond…` call queues one response. Requests get them in order, and the last one repeats. That is how paging
and retry tests work:

```csharp
fake.OnGet("accounts")
    .RespondWithEntities(firstPage, nextLink: $"{fake.BaseUrl}/accounts?$skiptoken=2")
    .RespondWithEntities(secondPage);

var all = await client.Query<Account>().GetAllAsync();
```

A page's `ContinuationToken` is taken from the `$skiptoken` of its `nextLink`, so code that pages with
`GetPagedAsync(continuationToken)` is tested the same way: the second request carries `$skiptoken=2`.

Each kind of query learns of its next page in its own way, so `RespondWithEntities` takes the one it reads: `nextLink`
for a query or a delta query, `moreRecords` for FetchXML, and `deltaLink` on the last page of a delta query.

```csharp
fake.OnGet("accounts")
    .RespondWithEntities(changes, deltaLink: $"{fake.BaseUrl}/accounts?$deltatoken=1");

var delta = await client.Delta<Account>().ExecuteAsync();   // delta.DeltaLink is the link above

fake.OnGet("accounts")
    .RespondWithEntities(firstPage, moreRecords: true)
    .RespondWithEntities(secondPage);

var fetched = await client.Fetch<Account>(fetchXml).ExecuteAsync();   // two requests, page="1" and page="2"
```

A route with no response fails the request that matches it.

## Errors

```csharp
fake.OnPatch("accounts(*)").RespondWithError(HttpStatusCode.PreconditionFailed, "0x80060882", "The version has changed");

var ex = await Assert.ThrowsAsync<DataverseException>(() => service.RenameAsync(id, "Fabrikam"));
Assert.Equal(HttpStatusCode.PreconditionFailed, ex.StatusCode);
```

The exception has the status code, `ErrorCode`, message and an `ActivityId`, the same as one from the HTTP transport.

Any response whose status is not a success is thrown the same way, as the HTTP transport throws it, whichever method
queued it: `RespondWithJson(errorBody, HttpStatusCode.NotFound)` throws a `DataverseException` read from `errorBody`.
Inside a batch the operation fails instead.

## Assertions

`fake.Requests` lists every request in the order it was sent, and `route.Requests` lists the requests one route
answered. Each `FakeRequest` has:

| Member | Holds |
|--------|-------|
| `Method`, `Url` | The method, and the URL as the builder sent it |
| `Path` | The decoded path relative to the base URL, without the query |
| `Query`, `GetQueryOption(name)` | The decoded query options: `Query["$filter"]`, `Query["$select"]`, ... |
| `Headers`, `GetHeader(name)` | Headers such as `Prefer`, `If-Match`, `MSCRM.BypassBusinessLogicExecution` |
| `Payload` | The JSON body of a write, as a copy |
| `Body` | The body as text |

## Batches

A `$batch` request is split into its operations. Each operation is answered by the routes like a request of its own,
and the fake returns the multipart response Dataverse would send:

- A failed operation fails its changeset. The other operations in it are reported as rolled back, and the operations
  after it in that changeset are not run.
- Without `ContinueOnError()`, the batch stops at the first failure, and the batch response has that operation's
  status, as Dataverse's does. With it, later changesets still run and the batch response is 200.
- A conditional GET answered 304 Not Modified stops a batch without `ContinueOnError()`, which is then a 304 with no
  body; with it, the GET's part is the 304.
- Every operation needs a route, even one that a failure stops before it runs: the batch throws
  `InvalidOperationException` for an operation no route matches, as a request sent on its own would.

`fake.Requests` holds the batch as one request, with its operations in `BatchOperations`. `fake.Operations` holds
every operation, whether it was sent on its own or inside a batch, so a test can assert on what was written without
caring how it was sent:

```csharp
var creates = fake.Operations.Where(r => r.Method == HttpMethod.Post && r.Path == "contacts");
Assert.Equal(3, creates.Count());
```

Each batch operation has a `ContentId`, and its `Batch` property points to the batch it was part of. To answer
operations differently, route the operations. A route for `POST $batch` answers the batch request as a whole, which is
for a failure of the batch itself, such as `RespondWithError(HttpStatusCode.ServiceUnavailable)`. No other route
answers a batch, so a catch-all such as `OnPost("*")` or `On(r => r.Method == HttpMethod.Post)` answers its operations,
not the batch.

The fake is thread-safe, so it also works with parallel bulk operations
(`Bulk<T>().MaxDegreeOfParallelism(4)`).

## What the fake does not do

The fake does not store data, so a create is not visible to a later query. It does not hold metadata either: when a
record is passed to an action or function, the library reads the table's primary key column once
(`GET EntityDefinitions(LogicalName='task')?$select=PrimaryIdAttribute`), and without a route for it the fake answers
`<logicalname>id` and does not record the read. For a table whose key is not that, add a route:

```csharp
fake.OnGet("EntityDefinitions(LogicalName='task')")
    .RespondWithJson(new JsonObject { ["PrimaryIdAttribute"] = "activityid" });
```

The library keeps the key for the base URL. Each fake created without one has a base URL of its own, so tests do not
see each other's keys; build expected URLs from `fake.BaseUrl`.

In a batch, the fake does not resolve Content-ID references: a `$1` bound in a payload is recorded as written, and a
reference to an operation that does not exist is not caught. Assert on the payload to check it.

It also does not evaluate filters: every
route returns exactly the records you give it, whatever the request's `$filter`. To check that your code builds the
right filter, assert on `Query["$filter"]`. To check how Dataverse itself behaves, run integration tests against a test
environment.

Licensed under the [MIT License](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/LICENSE).
