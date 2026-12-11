# Dataverse.Fluent

A fluent, strongly typed C# client for the Microsoft Dataverse Web API, for .NET 10 and later.

The client has no metadata dependency: it never downloads, caches or parses the environment's entity model. Your
POCOs and the calls you write are the model, so a client is ready as soon as it is constructed. See
[Design Philosophy](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/DESIGN_PHILOSOPHY.md).

## Features

- Queries with C# lambdas translated to OData (`$filter`, `$select`, `$orderby`, `$expand`), paging and streaming
- Create, retrieve, update, upsert and delete, by ID or alternate key, with ETag concurrency control
- Batches with transactional changesets, and deep insert of related records
- Bulk create, update and upsert (`CreateMultiple`, `UpdateMultiple`, `UpsertMultiple`) in chunks, in parallel
- FetchXML, through a fluent builder or as raw XML, with automatic paging
- Aggregations (`$apply`), delta queries (change tracking), actions and functions, notes and file attachments
- Lookups, including polymorphic customer, owner and regarding lookups, and related records mapped on the POCO, so a retrieved record can be written back unchanged
- Request options: bypass custom business logic and flows, impersonate a user, detect duplicates
- Write-safe retries, throttling (HTTP 429) handling, token caching, dependency injection and multiple environments
- `DataverseException` with the Dataverse error code and activity ID

## Installation

```bash
dotnet add package Dataverse.Fluent
```

The client authenticates with any Azure `TokenCredential` or with a delegate that returns a bearer token. To use
`DefaultAzureCredential` or managed identity, also add `Azure.Identity`.

Upgrading from 1.x? [Migrating to 2.0](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/MIGRATING_TO_2.0.md)
lists every breaking change, with the code before and after.

## Quick start

### Create a client

```csharp
using Azure.Identity;
using Dataverse.Fluent;

var client = new DataverseClient(
    "https://yourorg.api.crm.dynamics.com/api/data/v9.2",
    new DefaultAzureCredential());
```

Tokens are requested for `https://yourorg.api.crm.dynamics.com/.default` and cached until shortly before they expire.
Any other token source works through a delegate:

```csharp
var client = new DataverseClient(
    "https://yourorg.api.crm.dynamics.com/api/data/v9.2",
    tokenProvider: () => GetTokenAsync()); // e.g. MSAL AcquireTokenForClient
```

A client created without an `HttpClient` sends requests through this pipeline:

- **Write-safe retries.** GET and DELETE requests are retried on transient failures. POST, PATCH, PUT and `$batch`
  requests are retried only on HTTP 429, honouring `Retry-After`, or when the connection could not be established.
  A create or an update that times out or fails with a 5xx is never sent twice. A delete can be: a record that is
  already gone is a success. A `$batch` that holds only GET operations is retried like a GET.
- **A circuit breaker** that throttling (429) does not trip.
- **Timeouts sized for Dataverse:** 150 seconds per attempt, above Dataverse's 2-minute execution limit, and
  10 minutes in total.
- **Token caching with refresh on 401.** A rejected token is refreshed and the request sent once more.

If you pass your own `HttpClient`, its pipeline is used as is and retries are up to you.

### Map a table

```csharp
using System.Text.Json.Serialization;
using Dataverse.Fluent;

[DataverseEntity("account", "accounts")]          // table logical name and entity set
public class Account
{
    [DataverseReadOnly(DataverseOperation.Create)] // assigned by Dataverse
    public Guid AccountId { get; set; }

    public string? Name { get; set; }              // unmapped names are lowercased: "name"

    [JsonPropertyName("accountnumber")]
    public string? AccountNumber { get; set; }

    public decimal? Revenue { get; set; }

    [DataverseLookup("primarycontactid", "contacts")]
    public Guid? PrimaryContactId { get; set; }    // read as _primarycontactid_value, written as a bind

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    public DateTime? CreatedOn { get; set; }
}
```

Model only the columns you use. Properties that are `null` are left out of create and update payloads (a write whose model holds the whole
record can send them with `SetFrom(entity, NullValues.Send)`), and
properties marked `[DataverseReadOnly]` are left out of the operations named.

Map a date-only column (a Date Only column with the Date Only behaviour, `Edm.Date` in the Web API) as `DateOnly?`.
Dataverse rejects a date and time for such a column with HTTP 400, so a `DateTime` property cannot be written to it
unless it has a `[JsonConverter]` that writes the date alone. `Set`, `SetFrom`, batches and bulk operations all use a
property's own converter. Any other date column is a date and time in the Web API, whose date depends on a time zone:
map it as `DateTime?`. Reading one into a `DateOnly` fails with an error that names the property.

### Query

```csharp
var accounts = await client.Query<Account>()
    .Select(a => new { a.Name, a.Revenue })
    .Where(a => a.Revenue > 1_000_000 && a.Name!.StartsWith("Con"))
    .OrderBy(a => a.Revenue, descending: true)
    .Top(10)
    .GetListAsync();
```

`GetListAsync()` returns one page: at most 5,000 rows, even when more match. To read every matching row use
`GetAllAsync()` or `StreamAsync()`; see [Paging](#paging).

For one row, `FirstOrDefaultAsync()` sends `$top=1` and returns the row or `null`; `SingleOrDefaultAsync()` sends `$top=2`
and throws `InvalidOperationException` when two rows match. Both are on `FetchBuilder<T>` too (`top="1"` and `top="2"`).

```csharp
var incident = await client.Query<Incident>()
    .Select(x => new { x.IncidentId, x.StateCode })
    .Where(x => x.ExternalId == externalId)
    .SingleOrDefaultAsync();   // null when none; throws when more than one
```

### Create, update and delete

```csharp
var created = await client.Entity<Account>()
    .SetFrom(new Account { Name = "Contoso", Revenue = 5_000_000 })
    .CreateAsync();

Guid id = created.Id!.Value; // from the OData-EntityId response header

await client.Entity<Account>(id)
    .Set(a => a.Revenue, 6_000_000m)
    .UpdateAsync();            // sends If-Match: *, so it never creates a record

await client.Entity<Account>(id).DeleteAsync();
```

## Dependency injection and multiple environments

```csharp
// The default client, resolved as IDataverseClient
services.AddDataverseClient("https://yourorg.api.crm.dynamics.com/api/data/v9.2", new DefaultAzureCredential());

// More environments, bound from configuration and resolved by key
var credential = new DefaultAzureCredential();
services.AddKeyedDataverseClient("source", configuration.GetSection("Dataverse:Source"), o => o.Credential = credential);
services.AddKeyedDataverseClient("target", configuration.GetSection("Dataverse:Target"), o => o.Credential = credential);

public class Migrator(
    [FromKeyedServices("source")] IDataverseClient source,
    [FromKeyedServices("target")] IDataverseClient target) { }

// Or choose the environment at runtime
var client = serviceProvider.GetRequiredService<IDataverseClientFactory>().CreateClient("target");
```

```json
{
  "Dataverse": {
    "Source": { "BaseUrl": "https://source.crm.dynamics.com/api/data/v9.2" },
    "Target": {
      "BaseUrl": "https://target.crm.dynamics.com/api/data/v9.2",
      "Resilience": { "MaxRetryAttempts": 5, "AttemptTimeout": "00:03:00", "TotalRequestTimeout": "00:15:00" }
    }
  }
}
```

Options are validated: an HTTPS URL, exactly one of `Credential` and `TokenProvider`, and consistent timeouts. Errors
name the client and are raised on first use, or at startup under a host.

## Queries

### Filters

Lambda filters are translated to OData. Values that do not depend on the record, such as `DateTime.UtcNow.AddDays(-7)`
or a captured variable, are evaluated on the client first. An expression that has no OData translation throws
`NotSupportedException` instead of sending a different query.

```csharp
var since = DateTime.UtcNow.AddDays(-7);
var states = new[] { 0, 1 };

var accounts = await client.Query<Account>()
    .Where(a => a.CreatedOn > since)
    .Where(a => a.Name!.Contains("Corp") || a.AccountNumber == null) // repeated Where calls are combined with "and"
    .GetListAsync();

var raw = await client.Query<Account>().Where("revenue gt 1000000").GetListAsync(); // raw OData

// A list known only at run time, joined with "or": (statecode eq 0) and (startswith(name, 'Con') or startswith(...))
var prefixes = new[] { "Con", "Fab", "Nor" };
var named = await client.Query<Account>()
    .Where(a => a.StateCode == 0)
    .WhereAny(prefixes.Select(p => (Expression<Func<Account, bool>>)(a => a.Name!.StartsWith(p))))
    .GetListAsync();
```

`WhereAny` takes a list (a short one can be written inline, `WhereAny([a => ..., a => ...])`), and is on queries, expands
and aggregates; FetchXML has `AddFilterAny`.
A member that is always true makes the group add no filter, and one that is always false drops out; an empty list
throws.

| C# | OData |
|----|-------|
| `==`, `!=`, `>`, `>=`, `<`, `<=` | `eq`, `ne`, `gt`, `ge`, `lt`, `le` |
| `&&`, `\|\|`, `!` | `and`, `or`, `not`, with grouping preserved |
| `Contains`, `StartsWith`, `EndsWith` on a string column | `contains`, `startswith`, `endswith`, matching the text literally |
| `string.IsNullOrEmpty(a.Column)` | `column eq null or column eq ''` |
| `list.Contains(a.Column)` | `Microsoft.Dynamics.CRM.In(...)` |
| `a.Nullable.HasValue` | `column ne null` |
| `a.Flag`, `!a.Flag` (a boolean column as the condition) | `flag eq true`, `not (flag eq true)` |
| `a.Revenue > a.CreditLimit` (two columns) | `revenue gt creditlimit`; in FetchXML, `valueof="creditlimit"` |
| `a.Related.Column` | `related/column` |
| `DataverseFunctions.Under(a.ParentAccountId, id)`, `EqualUserId`, `LastXDays`, ... | `Microsoft.Dynamics.CRM.*` query functions |

A condition that does not depend on the record is evaluated and removed, so an optional filter can be written in one
expression: `Where(a => name == null || a.Name == name)` sends no filter when `name` is null. Dataverse ignores a
constant in a filter instead of applying it, so a filter that is always false (`Where(a => enabled && ...)` with
`enabled` false) has no translation and throws `NotSupportedException`; skip the query in that case. A condition
compared with a constant is the condition or its negation: `a.Name.Contains("x") == false` is sent as
`!a.Name.Contains("x")`.

Dataverse treats `%`, `_` and `[` as wildcards in string functions; the library escapes them, so
`Name.Contains("50%")` matches the text `50%` only. Use a raw `Where("...")` filter for wildcard patterns. The text
must be a value: Dataverse cannot match one column against another's text, so `a.Name.Contains(a.Other)` throws
`NotSupportedException`.

A record whose column is empty matches `a.Column != value`, `!(a.Column == value)`, `!a.Name.Contains("x")` and
`!list.Contains(a.Column)`, as it does in C#. It does not match an ordering comparison or its negation: `a.Revenue > 5`
and `!(a.Revenue > 5)` both leave it out, where C# would include it in the second. Add `|| a.Revenue == null` when
those records are wanted. `!list.Contains(a.Column)` is sent as `NotIn`, because Dataverse rejects `not` around a query
function; a negated `DataverseFunctions` call is sent as its opposite where one exists.

When two columns are compared with `==`, `!=`, `>`, `>=`, `<` or `<=`, a record where either column is empty matches
none of them, `!=` included.

Dataverse does not support arithmetic or the other OData string functions (`tolower`, `toupper`, `trim`, `length`,
`substring`, `indexof`, `concat`) in `$filter`, so a lambda that needs them throws `NotSupportedException`. String
comparisons are already case-insensitive, so `ToLower()` is not needed.

A long query, such as an `In` filter with hundreds of IDs, can pass the URL length Dataverse accepts for a direct
request (about 29,700 characters). The library then sends it, and its later pages, inside `$batch`, up to 64,000
characters. Beyond that it throws `InvalidOperationException` before sending anything; split the IDs into several
queries. The link to a later page is longer than the query, so it may run to 65,000, just under what Dataverse accepts.
Ordering by a long text column can still push it over, since Dataverse puts the ordering values in the link.

### Selecting, ordering and expanding

```csharp
var accounts = await client.Query<Account>()
    .Select(a => new { a.Name, a.PrimaryContactId })
    .OrderBy(a => new { a.Revenue, a.Name }, descending: true)
    .Expand<Contact>("primarycontactid", e => e.Select(c => c.FullName))
    .GetListAsync();
```

`Select` and `OrderBy` take only properties of the entity. A computed value or a property of a related record throws
`ArgumentException`; select related columns inside `Expand`.

When the model has a navigation property for the relationship, expand it by that property instead of by name. The
name sent is the one the property is mapped to, and the related type is inferred:

```csharp
public class Account
{
    // ...
    [JsonPropertyName("contact_customer_accounts")]
    public List<Contact>? Contacts { get; set; }
}

var accounts = await client.Query<Account>()
    .Expand(a => a.Contacts, e => e.Select(c => c.FullName).Top(5))
    .GetListAsync();
```

An expand can expand the related record's own navigation properties, to any depth. A collection expanded directly from
the query or retrieve takes `Select`, `Where`, `OrderBy` and `Top`; a single related record, and anything expanded inside
an expand, takes only `Select`, `Where` and `Expand`, which is all Dataverse accepts there. A `Where` on a single related
record returns it as `null` when it does not match.

```csharp
var accounts = await client.Query<Account>()
    .SelectAll()
    .Expand(a => a.Contacts, e => e
        .Select(c => c.FullName)
        .Expand(c => c.Owner, o => o.Select(u => u.FullName)))
    .Expand(a => a.PrimaryContact, e => e.Select(c => c.FullName))
    .GetListAsync();
```

In a query, an expand that nests a one-to-many relationship (a collection with an expand of its own, or a collection
expanded inside another expand) narrows what Dataverse accepts further: that collection takes no `OrderBy` or `Top`, and
the query sends no `$top` or `$count`. `PageSize()`, `StreamAsync()` with `Top()`, and a separate `CountAsync()` still
work. A retrieve of one record has no such limit:

```csharp
var account = await client.Entity<Account>(accountId)
    .Expand(a => a.Contacts, e => e
        .OrderBy(c => c.FullName)
        .Top(5)
        .Expand(c => c.Owner, o => o.Select(u => u.FullName)))
    .RetrieveAsync();
```

`DeepInsert(...).WithRelated(a => a.Contacts, contacts)` and `Associate().From<Account>(id).Via(a => a.Contacts)` take a
navigation property in the same way.

An expanded collection holds at most 5,000 related rows per record (in a retrieve, at most the page size, if one is
set). When Dataverse leaves related rows out, the client logs a warning, because the collection does not say so. To read
every related row, query the related table filtered by the record, which pages.

### Paging

Dataverse pages with the `Prefer: odata.maxpagesize` header and `@odata.nextLink`. `Top()` caps the total number of
rows; it is not a page size. Dataverse does not support `$skip`.

```csharp
// Page by page, for example behind a UI
var query = client.Query<Account>().OrderBy(a => a.Name).PageSize(50).Count();
var page = await query.GetPagedAsync();
Console.WriteLine($"{page.Items.Count} of {page.TotalCount}");
while (page.HasMorePages)
    page = await query.GetNextPageAsync(page);   // re-sends the page size and formatted values the page was requested with

// Every row, one page at a time; Top() caps the total
await foreach (var account in client.Query<Account>().StreamAsync(pageSize: 2000))
    Console.WriteLine(account.Name);

// Everything as one list
var all = await client.Query<Account>().GetAllAsync();
```

To page across requests, as a web endpoint does, run the same query for every page and carry one value between
them: the page's `ContinuationToken`.

```csharp
app.MapGet("/accounts", async (string? page, IDataverseClient client, CancellationToken ct) =>
{
    var result = await client.Query<Account>()
        .Where(a => a.StateCode == 0)
        .OrderBy(a => a.Name)
        .PageSize(50)
        .GetPagedAsync(page, ct);                                   // null: the first page

    return new { result.Items, next = result.ContinuationToken };   // null: no more pages
});
```

The token is a position in the query, not the query, and is safe in a URL as it is. The filter, columns and page size
are the ones in the code for every page, so a token that comes back from a browser cannot change what is read; a
whole `NextLink` could. It does show the sort values and IDs of the first and last rows of the page it came from.
`PageSize()` is required with a token, and Dataverse refuses a token used with a different `OrderBy`.

`GetListAsync()` and `GetListWithCountAsync()` do not page: they return the first page only. When they are called
with neither `Top()` nor `PageSize()` and Dataverse has more rows than the page holds, the client logs a warning,
because the list is incomplete without the call having asked for a limit. The warning needs a logger: one is supplied
by dependency injection, or pass an `ILogger<DataverseClient>` to the `DataverseClient` constructor.

### Counts

`GetListWithCountAsync()` returns a page together with `@odata.count`, the number of records that match, which it
always requests. `CountAsync()` returns just the number of matching records. Dataverse caps both counts at 5,000; count larger sets with an aggregate:

```csharp
var (items, total) = await client.Query<Account>().Where(a => a.Revenue > 0).GetListWithCountAsync();

var rows = await client.Aggregate<Account>()
    .Where(a => a.Revenue > 0)
    .Count("total")
    .GetListAsync<CountResult>(); // class CountResult { [JsonPropertyName("total")] public int Total { get; set; } }
```

### Formatted values

`IncludeFormattedValues()` asks Dataverse for display values such as option-set labels. Read them from a single
record with `RetrieveWithMetadataAsync()`, or map them on the POCO:

```csharp
[JsonPropertyName("industrycode@OData.Community.Display.V1.FormattedValue")]
public string? IndustryName { get; set; }
```

## Single records

`client.Entity<T>()` targets one record. The first read option (`Select`, `Expand`, `IncludeFormattedValues`)
continues on a read builder and the first write option (`Set`, `SetFrom`, `WithETag`, `ReturnRepresentation`, ...) on
a write builder, so each chain offers only the options that apply to it.

```csharp
// Retrieve
var account = await client.Entity<Account>(id).Select(a => new { a.Name, a.Revenue }).RetrieveAsync();
var byKey = await client.Entity<Account>().UsingAlternateKey(a => a.AccountNumber, "ACC-001").RetrieveAsync();

// Retrieve a record that may not exist: null when no record has the ID or key. A 403, a 429, a 5xx, or a 404 for a table
// that does not exist still throws.
var maybe = await client.Entity<Account>().UsingAlternateKey(a => a.AccountNumber, "ACC-001").RetrieveOrDefaultAsync();

// The records related to one record (accounts(...)/account_grants), addressed by ID or alternate key; the query takes
// Select, Where, OrderBy, Top, paging, CountAsync() and ToRequest() as any other
var grants = await client.Entity<Account>().UsingAlternateKey(a => a.ExternalId, employerId)
    .Related(a => a.Grants).Select(g => new { g.GrantId, g.Title }).GetAllAsync();
var documents = await client.Entity<Grant>(grantId).Related<Document>("grant_documents").CountAsync();

// Retrieve with the ETag and formatted values
var result = await client.Entity<Account>(id).IncludeFormattedValues().RetrieveWithMetadataAsync();

// Create and return the record
var created = await client.Entity<Account>().Set(a => a.Name, "Fabrikam").ReturnRepresentation().CreateAsync();
Account fabrikam = created.Entity!;

// Update only if the record has not changed since it was read (412 otherwise)
await client.Entity<Account>(id).WithETag(result.ETag!).Set(a => a.Name, "Renamed").UpdateAsync();

// Clear a column
await client.Entity<Account>(id).Set("description", null).UpdateAsync();

// Delete only if the record has not changed since it was read (412 otherwise)
var current = await client.Entity<Account>(id).RetrieveWithMetadataAsync();
await client.Entity<Account>(id).DeleteAsync(current.ETag!);
```

### Upsert

```csharp
var upserted = await client.Entity<Account>()
    .UsingAlternateKey(a => a.AccountNumber, "ACC-001")
    .Set(a => a.Name, "Contoso")
    .UpsertAsync();

Guid? recordId = upserted.Id;
```

`UpsertAsync(UpsertConflictResolution.PreventUpdate)` only creates. To only update, use `UpdateAsync`, which never
creates a record; with `WithETag`, it updates only when the ETag still matches. See
[Upsert Conflict Resolution](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/UPSERT_CONFLICT_RESOLUTION.md).

### Lookups

A `[DataverseLookup]` property is read as `_{column}_value` and written as `{navigation}@odata.bind`, so `SetFrom` and
`Set` handle it:

```csharp
await client.Entity<Account>(id).Set(a => a.PrimaryContactId, contactId).UpdateAsync();
await client.Entity<Account>(id).Set(a => a.PrimaryContactId, null).UpdateAsync(); // clears it
```

`Set` with `Guid.Empty` clears the lookup too. When the lookup must name a record, `SetLookup(a => a.PrimaryContactId, contactId)`
binds it and throws for `Guid.Empty` instead of clearing it.

A polymorphic lookup, such as a customer, owner or regarding lookup, is a `DataverseReference` (table and ID), with one
target per table it can point at. Reads fill in the table, and writes send the bind for that table:

```csharp
[DataverseLookup("parentcustomerid")]
[DataverseLookupTarget("account", "accounts", "parentcustomerid_account")]
[DataverseLookupTarget("contact", "contacts", "parentcustomerid_contact")]
public DataverseReference? ParentCustomerId { get; set; }

await client.Entity<Contact>(id).Set(c => c.ParentCustomerId, DataverseReference.To<Account>(accountId)).UpdateAsync();
```

`SetFrom` never writes navigation properties (related records loaded with `$expand`), so a retrieved record can be
written back as is. See [Lookup References](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/LOOKUP_REFERENCES.md).

## Batches

Write operations are grouped into changesets, which succeed or fail together. GET operations go to the top level of
the batch.

```csharp
var result = await client.Batch()
    .AddCreate(new Account { Name = "Parent" }, out var parent)
    .AddCreate(new Contact { LastName = "Child" },
        new Dictionary<string, BatchReference> { ["parentcustomerid_account"] = parent }) // binds to the new parent
    .NewChangeset()                                                                       // an independent transaction
    .AddUpdate(existingId, new Account { Revenue = 3_000_000 })
    .AddRetrieve<Account>(otherId, "name", "revenue")
    .ExecuteAsync();

foreach (var op in result.Results)
    Console.WriteLine($"{op.ContentId}: {op.Outcome} {(int)op.StatusCode}");

result.ThrowIfAnyFailed(); // BatchOperationException when any operation did not succeed
```

Each result has an `Outcome`:

| `Outcome` | Meaning |
|-----------|---------|
| `Succeeded` | Dataverse applied the operation. |
| `Failed` | Dataverse rejected the operation. `StatusCode` and `Body` are its response. |
| `RolledBack` | Another operation in the same changeset failed, so this one was undone. It has no response of its own and reports HTTP 424. |
| `NotExecuted` | The batch stopped at an earlier failure (without `ContinueOnError()`), so this one never ran. It reports HTTP 424. |
| `ChangesetFailed` | The operation's changeset failed and the response does not say which operation caused it. Each operation of the changeset carries the changeset's error. Dataverse names the failing operation, so expect this only from a test double or another service. |

Each result's `Error` is the `DataverseException` Dataverse returned for it: for `Failed`, its own; for
`ChangesetFailed`, the changeset's, the same on each of its operations. It is null for an operation that succeeded, was
rolled back or was not executed, so check `IsSuccess` to know whether an operation was applied. A caller can throw one
operation's error and log another's:

```csharp
var result = await client.Batch()
    .Add(client.Entity<Account>(accountId).Set(a => a.Name, "Contoso").ToUpdateRequest(), out var update)
    .NewChangeset()
    .AddCreate(new Contact { LastName = "Smith" }, out var contact)
    .ExecuteAsync();

if (result[update].Error is { } updateError) throw updateError;   // must succeed
if (result[contact].Error is { } contactError) logger.LogWarning(contactError, "The contact was not created");
```

`ThrowIfAnyFailed()` throws a `BatchOperationException`. Its `InnerExceptions` hold the `Error` of each operation
Dataverse rejected (one per changeset that failed without naming an operation), so the first is the cause;
`FailedOperations` also lists the operations rolled back or not executed as a consequence.

```csharp
try
{
    result.ThrowIfAnyFailed();
}
catch (BatchOperationException ex)
{
    foreach (DataverseException error in ex.InnerExceptions)
        Console.WriteLine($"{error.StatusCode} {error.ErrorCode}: {error.Message}");
}
```

A batch that must succeed as a whole, such as a sequence of single requests made into one changeset, can throw a
`DataverseException` when it fails, so its callers keep catching `DataverseException`. `ExecuteOrThrowAsync()` sends
the batch and, when Dataverse rejects an operation, throws that operation's `DataverseException` (its `Error`, the first
of `ThrowIfAnyFailed()`'s `InnerExceptions`):

```csharp
var result = await client.Batch()
    .AddCreate(new Account { Name = "Parent" }, out var parent)
    .AddCreate(new Contact { LastName = "Child" },
        new Dictionary<string, BatchReference> { ["parentcustomerid_account"] = parent })
    .ExecuteOrThrowAsync(); // DataverseException when Dataverse rejects an operation
var parentId = result[parent].EntityId;
```

Without `ContinueOnError()`, Dataverse stops a batch at its first failure, so a failed batch has one error; changesets
before it stay applied. `ExecuteOrThrowAsync()` refuses `ContinueOnError()`, and a conditional GET beside other
operations (which needs it), with `InvalidOperationException` before sending: such a batch can have several failures,
so read its results from `ExecuteAsync()`. It throws `BatchOperationException` when the response carries no error to
throw (it could not be read), or more than one. The error is the one Dataverse gives the operation inside the batch,
which is not always what the request does on its own: a delete of a record that is already gone fails inside a batch
(404, and its changeset is rolled back), where `DeleteAsync` completes.

Any write builder can produce its request without sending it, so a batch supports alternate keys, ETags, lookups and
actions as well. Writes go to the current changeset:

```csharp
await client.Batch()
    .Add(client.Entity<Account>().UsingAlternateKey(a => a.AccountNumber, "ACC-001").Set(a => a.Revenue, 5m).ToUpsertRequest())
    .Add(client.Entity<Contact>(oldContactId).ToDeleteRequest())
    .ExecuteAsync();
```

A request from a write builder binds a lookup to a record created earlier in the changeset with
`SetLookup(x => x.Lookup, reference)`. The navigation property comes from `[DataverseLookup]`:

```csharp
await client.Batch()
    .Add(client.Entity<Account>().Set(a => a.Name, "Contoso").ToCreateRequest(), out var account)
    .Add(client.Entity<Contact>()
        .Set(c => c.LastName, "Rivera")
        .SetLookup(c => c.ParentAccount, account)   // "parentcustomerid_account@odata.bind": "$1"
        .ToCreateRequest())
    .ExecuteAsync();
```

For a lookup that can point at several tables, name the entity set of the new record:
`SetLookup(c => c.Customer, "accounts", account)`; for a lookup named at run time, `SetLookup("new_EmployeeId", account)`
writes `"new_EmployeeId@odata.bind": "$1"`. `Add` throws when the reference is not an operation in the current
changeset (after `NewChangeset()` or a GET), and a request that carries a reference throws when it is sent on its own
(`CreateAsync()`).

A write can address the record an earlier operation of the same changeset creates, with `WithReference`. The create
and the write that follows it then succeed or fail together, for example to create a record and move it to a state
it cannot be created in:

```csharp
await client.Batch()
    .Add(client.Entity<Task>()
        .Set(t => t.Subject, "Handoff 2026-Q3")
        .ToCreateRequest(), out var task)
    .Add(client.Entity<Task>()
        .WithReference(task)            // the URL is $1, which Dataverse resolves to the new task
        .Set(t => t.StateCode, 1)
        .Set(t => t.StatusCode, 5)
        .ToUpdateRequest())
    .ExecuteAsync();
```

The reference is resolved only inside its changeset: `Add` throws when the operation it refers to is not in the
current changeset (after `NewChangeset()` or a GET), and a builder addressed by a reference throws when it is sent on
its own (`UpdateAsync()`) or read. `ToDeleteRequest()` and `ToUpsertRequest()` take a reference too. For anything else
at the new record, start a raw request's URL with the reference, such as
`new DataverseRequest(HttpMethod.Post, $"{task}/Task_Annotation")` to create a related record. A record created by
an upsert can be referenced as well as one created by a POST, and a bound action can be called at the reference
(`$"{queue}/Microsoft.Dynamics.CRM.AddToQueue"`). A reference stands in a URL, a lookup binding or the `@odata.id` of
an association: Dataverse does not resolve one in an action's record parameter (404 "Resource not found for the
segment '$1'"), so call an unbound action on the new record after the batch, with the ID from the create's result.

The read builders do the same, so several independent reads cost one round trip. `Add(request, out reference)` hands
back a reference that finds the operation's result:

```csharp
var batch = client.Batch();

batch.Add(client.Entity<Account>()
        .UsingAlternateKey(a => a.AccountNumber, "A-1001")
        .Select(a => new { a.AccountId, a.StateCode })
        .ToRetrieveRequest(), out var account)
    .Add(client.Query<Contact>()
        .Select(c => c.ContactId)
        .Where(c => c.ExternalId == "C-2002")
        .ToRequest(), out var contacts)
    .Add(client.FetchBuilder<Team>()
        .AddAttribute(t => t.TeamId)
        .AddFilter(t => t.Name == "Reviewers")
        .ToRequest(), out var teams);

var result = await batch.ExecuteAsync();

Account? a = result[account].GetEntity<Account>();
List<Contact> c = result[contacts].GetEntities<Contact>();
List<Team> t = result[teams].GetEntities<Team>();
```

- **One page.** A batched query is one request: it returns at most 5,000 rows (or `PageSize`), and nothing follows a
  next link. State the limit with `Top` when more rows could match, or run the query on its own with `GetAllAsync()`
  or `StreamAsync()`. A FetchXML query that `ExecuteAsync()` pages through returns its first page only.
- **A record that may be missing.** A retrieve of a record that does not exist is a failed operation (404), as it is
  an exception from `RetrieveAsync()`, and without `ContinueOnError()` the batch stops there. Add `ContinueOnError()`
  and check `result[account].IsSuccess` before reading it, or `result[account].Error?.IsRecordNotFound` to tell a missing
  record from another failure; `GetEntity<T>()` and `GetEntities<T>()` throw the operation's `DataverseException` when
  it failed.
- **Aggregates.** `FetchBuilder<T>.ToRequest<TResult>()` builds a query whose rows are another type; read them with
  `GetEntities<TResult>()`.
- **Long URLs.** A URL travels in the batch's body, so a query too long for a direct request works here, up to about
  65,000 characters; a longer one throws when it is added.

## Bulk operations

For many records of one table, `Bulk<T>()` uses `CreateMultiple`, `UpdateMultiple` and `UpsertMultiple`, which are
faster than a batch. Records are sent in chunks, optionally in parallel, and the result reports each chunk.

```csharp
var result = await client.Bulk<Account>()
    .ChunkSize(500)
    .MaxDegreeOfParallelism(4)
    .CreateAsync(accounts);
result.ThrowIfAnyFailed();

await client.Bulk<Account>().UpdateAsync(changes, a => a.AccountId);
await client.Bulk<Account>().UpsertByAlternateKeyAsync(accounts, a => a.AccountNumber);
```

On a standard table each chunk is one transaction: when a record fails, its chunk is rolled back. See
[Bulk Operations](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/BULK_OPERATIONS.md).

## Request options

`WithOptions` returns a client that sends Dataverse's optional headers with every request, including each operation
of a batch. It covers bypassing custom plug-ins, workflows and Power Automate flows, impersonating another user,
duplicate detection and solution association. The original client is not changed.

```csharp
var loader = client.WithOptions(o =>
{
    o.BypassBusinessLogic = BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync;
    o.BypassPowerAutomateFlows = true;
});

var asUser = client.WithOptions(o => o.CallerObjectId = userObjectId); // impersonation
```

See [Request Options](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/REQUEST_OPTIONS.md).

## Deep insert and associations

```csharp
var created = await client.DeepInsert(new Account { Name = "Contoso" })
    .WithRelated(new[] { new Contact { LastName = "One" }, new Contact { LastName = "Two" } }, "contact_customer_accounts")
    .ExecuteAsync();

await client.Associate()
    .From<Account>(accountId)
    .Via("contact_customer_accounts")
    .To<Contact>(contactId)
    .AssociateAsync();
```

## FetchXML

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAttributes(a => new { a.Name, a.Revenue, a.PrimaryContactId })
    .AddFilter(a => a.Revenue > 1_000_000 && a.PrimaryContactId != null)
    .AddOrder(a => a.Revenue, descending: true)
    .ExecuteAsync();                       // follows paging cookies until every page is read

var raw = await client.Fetch<Account>("""
    <fetch>
      <entity name="account">
        <attribute name="name" />
        <filter><condition attribute="statecode" operator="eq" value="0" /></filter>
      </entity>
    </fetch>
    """).ExecuteAsync();
```

`BuildFetchXml()` returns the XML without sending it, and `StreamAsync()` yields rows page by page. See
[FetchXML Examples](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/FETCHXML_EXAMPLES.md).

## Delta queries

Change tracking must be enabled on the table.

```csharp
var initial = await client.Delta<Account>().Select(a => new { a.Name, a.Revenue }).ExecuteAsync();
var deltaLink = initial.DeltaLink; // persist this: the whole URL

var changes = await client.Delta<Account>().Since(deltaLink!).ExecuteAsync();
foreach (var account in changes.Value) Console.WriteLine($"Changed: {account.Name}");
foreach (var deleted in changes.Deleted) Console.WriteLine($"Deleted: {deleted.GetEntityId()}");
```

A delta link that has expired or is invalid fails with a 4xx; restart with an initial query. See
[Delta Queries](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/DELTA_QUERIES.md).

## Actions, functions and notes

```csharp
var me = await client.Function<WhoAmIResponse>("WhoAmI").ExecuteAsync();

await client.Action<WinOpportunityRequest>("WinOpportunity").WithRequest(request).ExecuteAsync();

var note = await client.Annotation()
    .Regarding<Account>(accountId)
    .WithSubject("Signed contract")
    .WithFile("contract.pdf", pdfBytes)
    .CreateAsync();
```

## Testing your code

The `Dataverse.Fluent.Testing` package has a fake transport. Your code runs the real builders, the fake answers from
routes the test sets up, and the test asserts on the exact requests that were sent, including each operation of a
batch.

```csharp
var fake = new FakeDataverseTransport();
fake.OnGet("accounts").RespondWithEntities([new Account { Name = "Contoso" }]);
fake.OnPatch("accounts(*)").RespondWithError(HttpStatusCode.PreconditionFailed);

await new MyService(fake.CreateClient()).RunAsync();

Assert.Equal("revenue gt 0", fake.Requests[0].Query["$filter"]);
```

See the [Dataverse.Fluent.Testing README](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent.Testing/README.md).

Without the package, fake the one-method `IDataverseTransport` interface yourself and wrap it in a `DataverseClient`.
`DataverseResponse.FromEntity` and `FromEntities` build responses with records in the shape Dataverse returns them.

```csharp
sealed class FakeTransport : IDataverseTransport
{
    public string BaseUrl => "https://test.crm.dynamics.com/api/data/v9.2";
    public List<DataverseRequest> Requests { get; } = [];

    public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
    {
        Requests.Add(request);
        return Task.FromResult(DataverseResponse.FromJson(new JsonObject { ["value"] = new JsonArray() }));
    }
}

var transport = new FakeTransport();
await new DataverseClient(transport).Query<Account>().Where(a => a.Revenue > 0).GetListAsync();
Assert.Equal("accounts?$filter=revenue%20gt%200", transport.Requests.Single().Url);
```

The same interface lets you decorate the HTTP transport, for example to audit requests:
`new DataverseClient(new AuditingTransport(new DataverseHttpTransport(options)))`. Requests that no builder covers can
be sent through `client.Transport`.

## Documentation

| Guide | Covers |
|-------|--------|
| [Getting Started](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/GETTING_STARTED.md) | App registration, authentication, a first program |
| [Migrating to 2.0](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/MIGRATING_TO_2.0.md) | Every breaking change from 1.x, with the code before and after |
| [API Reference](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/API_REFERENCE.md) | Entry points and builders |
| [Best Practices](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/BEST_PRACTICES.md) | Production guidance |
| [Design Philosophy](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/DESIGN_PHILOSOPHY.md) | Why there is no metadata dependency |
| [Mapping Your Own Types](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/CUSTOM_TYPE_MAPPING.md) | How a class maps to a table |
| [Schema Validation](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/SCHEMA_VALIDATION.md) | Checking models against an environment, and fixing them |
| [Error Handling](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/ERROR_HANDLING.md) | `DataverseException` and what is retried |
| [Actions and Functions](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/ACTIONS_AND_FUNCTIONS.md) | Bound and unbound actions and functions |
| [Annotations](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/ANNOTATIONS.md) | Notes and file attachments |
| [Deep Insert](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/DEEP_INSERT_GUIDE.md) | Creating related records in one request |
| [Delta Queries](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/DELTA_QUERIES.md) | Change tracking |
| [Bulk Operations](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/BULK_OPERATIONS.md) | `CreateMultiple`, `UpdateMultiple`, `UpsertMultiple` |
| [Request Options](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/REQUEST_OPTIONS.md) | Bypassing business logic, impersonation, duplicate detection |
| [FetchXML Examples](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/FETCHXML_EXAMPLES.md) | Fluent and raw FetchXML |
| [Lookup References](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/LOOKUP_REFERENCES.md) | Mapping and setting lookups |
| [SetFrom](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/SETFROM.md) | Writing POCOs and leaving out read-only columns |
| [Upsert Conflict Resolution](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/UPSERT_CONFLICT_RESOLUTION.md) | Upsert modes and ETags |

For Dynamics 365 Sales and Customer Service cases, the `Dataverse.Fluent.Sales` package adds mapped tables and typed
actions such as `QualifyLead`, `WinOpportunity` and `CloseIncident` (to resolve a case), sent directly or queued in a
batch. `Dataverse.Fluent.Schema` checks your models against an environment's
metadata in a test, and the `Dataverse.Fluent.Tool` package's `dataverse-fluent` command does the same from the command
line and fixes the mechanical mistakes.

Licensed under the [MIT License](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/LICENSE).
