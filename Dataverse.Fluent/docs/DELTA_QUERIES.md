# Delta Queries (Change Tracking)

Delta queries return only the records that were created, updated or deleted since a previous query. Each result
carries a delta link, the URL that resumes from that point, which makes them a good fit for synchronisation and change
notification.

Compared with polling on `modifiedon`, delta queries only transfer changed records, report deletions explicitly, and
rely on server-side tracking instead of client timestamp logic.

## Prerequisites

- Change tracking is enabled on the table (Power Apps maker portal: table properties > *Advanced options* >
  *Track changes*; classic: **Customize the System** > entity > **Data Services** > **Change tracking**).
- A valid access token with read permission on the table.

Some tables do not support change tracking.

## Basic usage

```csharp
// Initial query: returns the current state and a delta link
var results = await client.Delta<Account>()
    .Select(a => new { a.Name, a.Revenue, a.ModifiedOn })
    .ExecuteAsync();

var deltaLink = results.DeltaLink; // persist this

// Later: only what changed since then. The delta link keeps the columns of the initial query.
var changes = await client.Delta<Account>()
    .Since(deltaLink!)
    .ExecuteAsync();

foreach (var account in changes.Value)          // created or updated
    Console.WriteLine($"Changed: {account.Name}");

foreach (var deleted in changes.Deleted)        // deleted: id and reason only
    Console.WriteLine($"Deleted: {deleted.GetEntityId()} ({deleted.Removed?.Reason})");

deltaLink = changes.DeltaLink;                  // use for the next poll
```

Each delta link marks a point in time. Querying with it returns everything that changed after that point, plus a new
delta link:

```text
Initial query            -> delta link L1
  ...changes C1, C2, C3
Query Since(L1)          -> C1, C2, C3 + delta link L2
  ...changes C4, C5
Query Since(L2)          -> C4, C5 + delta link L3
```

A delta link is the whole `@odata.deltaLink` URL, such as
`https://org.crm.dynamics.com/api/data/v9.2/accounts?$select=name&$deltatoken=919042!08/22/2017`. Store and pass the
whole URL: `Since` throws `ArgumentException` for a bare `$deltatoken` value.

## Builder methods

| Method | Purpose |
|--------|---------|
| `Delta<T>()` | Create a delta query builder |
| `Since(deltaLink)` | Resume from the `DeltaLink` of a previous result |
| `Select(...)`, `Select(x => ...)`, `SelectAll()` | Choose columns, on an initial query only: with `Since` it throws. Dataverse refuses `$expand` on a delta query |
| `IncludeFormattedValues()` | Return formatted values for option sets and lookups |
| `WithHeaders(...)` | Add custom request headers |
| `ExecuteAsync()` | Read every page and return the whole change set as one `DeltaResults<T>` |
| `StreamAsync(pageSize)` | Stream the change set a page at a time, following `@odata.nextLink` |

A builder instance can be executed once; create a new builder for every query.

### `DeltaResults<T>`

| Property | Type | Description |
|----------|------|-------------|
| `Value` | `List<T>` | Created or updated entities |
| `Deleted` | `List<EntityReference>` | References to deleted entities |
| `DeltaLink` | `string?` | The delta link for the next query |
| `NextLink` | `string?` | The link to the next page, on a page from `StreamAsync()`; always `null` from `ExecuteAsync()` |

Dataverse returns the delta link only with the last page of a change set. `ExecuteAsync()` therefore reads every page
before it returns, and its result always has one. On a large table an initial `ExecuteAsync()` holds every row in
memory; to process the rows a page at a time, use `StreamAsync()` and keep the delta link from the last page.

`EntityReference.GetEntityId()` extracts the `Guid`; `Removed.Reason` gives the deletion reason.

## Polling loop

```csharp
string? deltaLink = await linkStore.GetAsync("accounts");

while (!ct.IsCancellationRequested)
{
    try
    {
        // The columns are chosen once, on the initial query; the delta link keeps them.
        var builder = string.IsNullOrEmpty(deltaLink)
            ? client.Delta<Account>().Select(a => new { a.AccountId, a.Name, a.Revenue })
            : client.Delta<Account>().Since(deltaLink);

        var results = await builder.ExecuteAsync(ct);

        foreach (var account in results.Value)
            await ProcessChangeAsync(account);
        foreach (var deleted in results.Deleted)
            await ProcessDeletionAsync(deleted.GetEntityId()!.Value);

        deltaLink = results.DeltaLink;
        await linkStore.SaveAsync("accounts", deltaLink);
        await Task.Delay(TimeSpan.FromMinutes(5), ct);
    }
    catch (DataverseException ex)
    {
        // transient failures are already retried by the client's resilience pipeline
        logger.LogError(ex, "Delta query failed. ActivityId: {ActivityId}", ex.ActivityId);
        await Task.Delay(TimeSpan.FromSeconds(30), ct);
    }
}
```

## Streaming large change sets

```csharp
await foreach (var page in client.Delta<Account>()
    .Since(deltaLink)
    .StreamAsync(pageSize: 2000, ct: ct))
{
    await externalSystem.UpsertAsync(page.Value);
    await externalSystem.DeleteAsync(page.Deleted.Select(d => d.GetEntityId()!.Value));

    // Only the last page has a delta link. Saving null from an earlier page would lose the stored one.
    if (page.DeltaLink is { } next)
        await linkStore.SaveAsync("accounts", next);
}
```

`pageSize`, from 1 to 5,000, is sent as `Prefer: odata.maxpagesize` on every page. If the stream stops before the last
page, the stored delta link is still the previous one, so the next run reads the same changes again: make the
processing of a change safe to repeat.

## Error handling

A delta link that Dataverse can no longer use fails with a client error (4xx): one that is invalid (tested), or one
that has expired. The status for an expired delta link has not been verified, so treat any 4xx from a `Since` query as
a reason to start again from an initial query:

```csharp
try
{
    return await client.Delta<Account>().Since(deltaLink).ExecuteAsync();
}
catch (DataverseException ex) when ((int)ex.StatusCode is >= 400 and < 500)
{
    // Start again from the current state, with the columns of the initial query.
    return await client.Delta<Account>().Select(a => new { a.AccountId, a.Name }).ExecuteAsync();
}
```

| Symptom | Likely cause |
|---------|--------------|
| A 4xx from a `Since` query | The delta link is invalid or has expired. Restart with an initial query. |
| HTTP 400 on an initial query | Change tracking not enabled, or an unsupported query option. |
| `DeltaLink` is `null` | On a page from `StreamAsync()`, more pages follow. From `ExecuteAsync()`, or on the last page, change tracking is not enabled on the table. |
| Deletions missing | Change tracking not enabled. |

For general error handling see [ERROR_HANDLING.md](ERROR_HANDLING.md).

## Limitations

- **Only `$select`.** Dataverse rejects `$filter`, `$orderby`, `$top` and `$count` on a change-tracking query ("isn't
  supported when Change Tracking is enabled"). so `DeltaBuilder` has no `Where`, `OrderBy`, `Top` or
  `Count` (removed in 1.0.2). Filter and order the returned changes in code, and use `StreamAsync(pageSize)` for page size.
- **The columns are fixed by the initial query.** The delta link carries its `$select`, so `Select()` with `Since()`
  throws `InvalidOperationException`. Start a new initial query to change the columns.
- **Delta links expire** after a retention period Dataverse sets.
- **Page size** is at most 5000 records.
- **Deletions** carry only the id and the reason, not the deleted record's data.

## Best practices

1. Persist delta links (database or configuration) so they survive restarts.
2. Handle an expired delta link by falling back to an initial query.
3. Poll every 5-15 minutes; delta queries count toward API limits.
4. Use `Select()` to retrieve only the columns you need.
5. Use `StreamAsync()` for large change sets.
6. Treat deletions as id-only.

## Tests

- Unit tests: `Dataverse.Fluent.Tests/Builders/DeltaBuilderTests.cs`.
- Integration tests: `DeltaQueryTests.cs` in the integration test project. They run on the Sales competitor table, which has
  change tracking enabled by default. See the
  [integration test README](../../Dataverse.Fluent.IntegrationTests/README.md).
