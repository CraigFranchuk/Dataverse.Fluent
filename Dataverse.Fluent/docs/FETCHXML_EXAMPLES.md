# FetchXML Examples

FetchXML queries with the fluent builder and as raw XML. The POCO type needs an entity set mapping
(`[DataverseEntity]` or `[EntitySet]`), which the query URL uses; `[DataverseEntity]` also supplies the table's
logical name for the `<entity>` element. Queries without `top` or `page` are paged automatically, aggregates
included.

## Table of Contents
- [Basic Queries](#basic-queries)
- [Filtering](#filtering)
- [Joining a Related Table](#joining-a-related-table)
- [Aggregates](#aggregates)
- [Ordering](#ordering)
- [Pagination](#pagination)
- [Performance Options](#performance-options)
- [Raw FetchXML](#raw-fetchxml)
- [Advanced Scenarios](#advanced-scenarios)

## Basic Queries

### Select Specific Attributes

```csharp
using Dataverse.Fluent;

// Select specific attributes using lambda
var accounts = await client.FetchBuilder<Account>()
    .AddAttribute(a => a.Name)
    .AddAttribute(a => a.Revenue)
    .AddAttribute(a => a.CreatedOn)
    .ExecuteAsync();

// Or select multiple at once
var accounts = await client.FetchBuilder<Account>()
    .AddAttributes(a => new { a.Name, a.Revenue, a.CreatedOn })
    .ExecuteAsync();
```

### Select All Attributes

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .ExecuteAsync();
```

## Filtering

### Simple Equality Filter

```csharp
// Filter by StateCode (Active records)
var activeAccounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.StateCode == 0)
    .ExecuteAsync();
```

### Comparison Operators

```csharp
// Greater than
var highRevenueAccounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Revenue > 1000000)
    .ExecuteAsync();

// Less than or equal
var smallCompanies = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.NumberOfEmployees <= 50)
    .ExecuteAsync();

// Not equal
var nonZeroRevenue = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Revenue != 0)
    .ExecuteAsync();
```

### Comparing Two Columns

```csharp
// <condition attribute="revenue" operator="gt" valueof="creditlimit" />
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Revenue > a.CreditLimit)
    .ExecuteAsync();
```

A record where either column is empty matches none of `==`, `!=`, `>`, `>=`, `<` and `<=`. A column cannot be the text
of `Contains`, `StartsWith` or `EndsWith`: Dataverse does not support it, so the filter throws `NotSupportedException`.

### String Operations

```csharp
// Contains
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Name.Contains("Contoso"))
    .ExecuteAsync();

// Starts with
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Name.StartsWith("A"))
    .ExecuteAsync();

// Ends with
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Name.EndsWith("Inc"))
    .ExecuteAsync();
```

### Null Checks

```csharp
// Not null
var accountsWithNumber = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.AccountNumber != null)
    .ExecuteAsync();

// Is null
var accountsWithoutNumber = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.AccountNumber == null)
    .ExecuteAsync();
```

### Compound Filters (AND Logic)

```csharp
// Using && operator
var filteredAccounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Revenue > 1000000 && a.StateCode == 0)
    .ExecuteAsync();

// Using multiple AddFilter calls (implicit AND)
var filteredAccounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Revenue > 1000000)
    .AddFilter(a => a.StateCode == 0)
    .AddFilter(a => a.NumberOfEmployees > 100)
    .ExecuteAsync();
```

### OR Logic

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.StateCode == 0 || a.StateCode == 1)
    .ExecuteAsync();

// Complex OR with AND
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => (a.StateCode == 0 && a.Revenue > 1000000) || 
                     (a.StateCode == 1 && a.Revenue > 5000000))
    .ExecuteAsync();

// A list known only at run time: a <filter type="or"> inside the query's and filter
var prefixes = new[] { "Con", "Fab" };
var named = await client.FetchBuilder<Account>()
    .AddFilter(a => a.StateCode == 0)
    .AddFilterAny(prefixes.Select(p => (Expression<Func<Account, bool>>)(a => a.Name.StartsWith(p))))
    .ExecuteAsync();
```

## Joining a Related Table

`AddLink` adds a `link-entity`. The first column is the queried table's, the second the linked table's; the linked
type's `[DataverseEntity]` names the table.

```csharp
// <link-entity name="account" from="accountid" to="new_employerlookup" link-type="inner">
//   <filter type="and"><condition attribute="new_portalemployerid" operator="eq" value="E-1001" /></filter>
// </link-entity>
var messages = await client.FetchBuilder<Message>()
    .AddAttribute(m => m.Subject)
    .AddFilter(m => m.IsArchived == false)
    .AddLink(m => m.Employer, (Account a) => a.AccountId, link => link
        .AddFilter(a => a.PortalEmployerId == "E-1001"))
    .ExecuteAsync();
```

In the link:

- `LinkType(FetchLinkType.Outer)` makes the join outer; it is inner otherwise.
- `Alias("employer")` names the link.
- `AddAttribute` and `AddAttributes` read columns of the linked table. The link then needs an alias: the value comes
  back as `{alias}.{attribute}`, and the result type reads it with a property mapped to that name.
- `AddLink` links the linked table to another one.

```csharp
public class Message
{
    [JsonPropertyName("new_subject")]
    public string? Subject { get; set; }

    [DataverseLookup("new_employerlookup", "accounts")]
    public Guid? Employer { get; set; }

    [DataverseReadOnly]
    [JsonPropertyName("employer.name")]
    public string? EmployerName { get; set; }
}

var messages = await client.FetchBuilder<Message>()
    .AddAttribute(m => m.Subject)
    .AddLink(m => m.Employer, (Account a) => a.AccountId, link => link
        .LinkType(FetchLinkType.Outer)
        .Alias("employer")
        .AddAttribute(a => a.Name))
    .ExecuteAsync();
```

## Aggregates

`Count`, `CountColumn`, `Sum`, `Average`, `Min` and `Max` make the query an aggregate (`aggregate="true"`), and
`GroupBy` groups it. Each result has an alias, and the rows are read with `ExecuteAsync<TResult>()` (or
`StreamAsync<TResult>()`) into a type whose properties are mapped to the aliases. That type needs no table mapping: the
query is sent to the entity set of the builder's type.

```csharp
public class CountRow
{
    [JsonPropertyName("count")]
    public int Count { get; set; }
}

// <fetch aggregate="true"><entity name="new_message">
//   <attribute name="new_messageid" aggregate="count" alias="count" />
//   <filter type="and"><condition attribute="new_isarchived" operator="eq" value="0" /></filter>
//   <link-entity name="account" from="accountid" to="new_employerlookup" link-type="inner">...</link-entity>
// </entity></fetch>
var rows = await client.FetchBuilder<Message>()
    .Count(m => m.MessageId)
    .AddFilter(m => m.IsArchived == false)
    .AddLink(m => m.Employer, (Account a) => a.AccountId, link => link
        .AddFilter(a => a.PortalEmployerId == employerId))
    .ExecuteAsync<CountRow>();
```

- `Count(selector)` counts rows; `CountColumn(selector)` counts the rows with a value in the column, and with
  `distinct: true` its different values.
- The alias of an aggregate is optional: left out, it is the method's name in lowercase (`count`, `countcolumn`,
  `sum`, `average`, `min`, `max`). Give one when the query has the same function twice: `Sum(m => m.Size, "bytes")`.
  A group always takes an alias.
- `GroupBy(selector, alias)` returns one row per value. `GroupBy(selector, FetchDateGrouping.Month, alias)` groups by
  a part of a date: day, week, month, quarter, year, fiscal period or fiscal year. The part is a number, except a
  fiscal period, which is text such as `"2026-04"`.
- The same methods are available inside `AddLink`, to group by or aggregate a column of the linked table.
- `AddOrder("alias", descending: true)` orders by an aggregate or a group, also one added inside a link. An
  aggregate is ordered by alias, not by attribute.

```csharp
// The ten employers with the most messages, by the month the messages were sent.
var rows = await client.FetchBuilder<Message>()
    .GroupBy(m => m.Employer, "employer")
    .GroupBy(m => m.SentOn, FetchDateGrouping.Month, "month")
    .Count(m => m.MessageId)
    .AddOrder("count", descending: true)
    .Top(10)
    .ExecuteAsync<MessagesByEmployer>();
```

These throw `InvalidOperationException` when the FetchXML is built, because Dataverse refuses them:

- an aggregate or group together with `AddAttribute`, `AddAttributes` or `AddAllAttributes` (group by the column to
  read it);
- the same alias twice;
- `AddOrder` by attribute in an aggregate query, or by an alias that no aggregate or group has.

Dataverse refuses an aggregate over more than 50,000 rows (error `0x8004e023`): filter the rows first. An aggregate
with more than 5,000 groups is read page by page. An aggregate over rows with no value is left out of the row, so give
such properties nullable types.

## Ordering

### Single Property Ordering

```csharp
// Ascending
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddOrder(a => a.Name)
    .ExecuteAsync();

// Descending
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddOrder(a => a.Revenue, descending: true)
    .ExecuteAsync();
```

### Multiple Property Ordering

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddOrder(a => a.Revenue, descending: true)
    .AddOrder(a => a.Name)
    .ExecuteAsync();
```

## Pagination

### Limit Results (Top N)

```csharp
var top10Accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddOrder(a => a.Revenue, descending: true)
    .Top(10)
    .ExecuteAsync();
```

### Specific Page

```csharp
// Get page 2 with 100 records per page
var page2 = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .Page(page: 2, pageSize: 100)
    .ExecuteAsync();
```

`Top` takes 1 to 5,000, the most Dataverse accepts; leave it out to page through every row. `Top` and `Page` cannot be
combined: Dataverse refuses the pair, so the builder throws when the second is set. Without any `AddAttribute`, the query
returns every column that has a value, as `AddAllAttributes()` does.

### Stream All Results with Automatic Pagination

```csharp
// Process large datasets efficiently
int count = 0;
await foreach (var account in client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.StateCode == 0)
    .StreamAsync())
{
    Console.WriteLine($"{account.Name}: ${account.Revenue:N2}");
    count++;
}
Console.WriteLine($"Processed {count} accounts");
```

## Performance Options

### No-Lock Queries

`NoLock()` adds `no-lock="true"` to the query:

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .NoLock()
    .ExecuteAsync();
```

### Distinct Results

```csharp
var distinctIndustries = await client.FetchBuilder<Account>()
    .AddAttribute(a => a.IndustryCode)
    .Distinct()
    .ExecuteAsync();
```

### Combined Performance Options

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.Revenue > 1000000)
    .NoLock()
    .Top(100)
    .ExecuteAsync();
```

## Raw FetchXML

### Execute Pre-built FetchXML

```csharp
string fetchXml = @"
<fetch top='10' no-lock='true'>
  <entity name='account'>
    <attribute name='name' />
    <attribute name='revenue' />
    <filter type='and'>
      <condition attribute='revenue' operator='gt' value='1000000' />
      <condition attribute='statecode' operator='eq' value='0' />
    </filter>
    <order attribute='createdon' descending='true' />
  </entity>
</fetch>";

var accounts = await client.Fetch<Account>(fetchXml).ExecuteAsync();
```

### Aggregates

Map each `alias` to a property. The query is sent to the entity set's URL, so the result type needs `[EntitySet]`
even though its properties are not columns:

```csharp
[EntitySet("accounts")]
public class AccountTotals
{
    [JsonPropertyName("count")] public int Count { get; set; }
    [JsonPropertyName("total")] public decimal? Total { get; set; }
    [JsonPropertyName("onhold")] public bool? OnHold { get; set; }
}

var totals = await client.Fetch<AccountTotals>("""
    <fetch aggregate='true'>
      <entity name='account'>
        <attribute name='accountid' alias='count' aggregate='count' />
        <attribute name='revenue' alias='total' aggregate='sum' />
        <attribute name='creditonhold' alias='onhold' groupby='true' />
      </entity>
    </fetch>
    """).ExecuteAsync();
```

For the groups with the largest values, order by an alias and take the top: `Aggregate<T>()` cannot, because Dataverse
refuses `$orderby` with OData `$apply`.

```csharp
[EntitySet("accounts")]
public class AccountsByName
{
    [JsonPropertyName("name")] public string? Name { get; set; }
    [JsonPropertyName("count")] public int Count { get; set; }
}

var largest = await client.Fetch<AccountsByName>("""
    <fetch aggregate='true' top='10'>
      <entity name='account'>
        <attribute name='name' alias='name' groupby='true' />
        <attribute name='accountid' alias='count' aggregate='count' />
        <order alias='count' descending='true' />
      </entity>
    </fetch>
    """).ExecuteAsync();
```

An aggregate with more than 5,000 groups is read page by page, like any other query. Dataverse refuses an aggregate over
more than 50,000 rows (error `0x8004e023`): filter the rows first. It leaves an aggregate over rows with no value out of
the row, so give such properties nullable types, or a non-nullable one reads `0`.

### With Options

```csharp
var accounts = await client.Fetch<Account>(fetchXml)
    .WithOptions(opts =>
    {
        opts.IncludeFormattedValues = true;
        opts.NoLock = true;
        opts.MaxPageSize = 5000;
    })
    .ExecuteAsync();
```

### One Row Type for Several Tables

`EntitySet` sends the query to another entity set than the one the result type is mapped to. A row type that fits
several tables, or one that has no table of its own (an aggregate or ID-only row), then needs no subclass per table.
The set must be the one of the FetchXML's `<entity name>`: the client reads no metadata, so it does not derive it.

```csharp
public class CountRow
{
    [JsonPropertyName("total")]
    public int Total { get; set; }
}

var rows = await client.Fetch<CountRow>(fetchXml)   // <entity name="new_message">
    .WithOptions(opts => opts.EntitySet = "new_messages")
    .ExecuteAsync();
```

`FetchBuilder<T>(entityLogicalName, options)` takes the same option.

### Stream Raw FetchXML

```csharp
await foreach (var account in client.Fetch<Account>(fetchXml).StreamAsync())
{
    await ProcessAccountAsync(account);
}
```

## Advanced Scenarios

### Build and Inspect FetchXML

```csharp
var builder = client.FetchBuilder<Account>()
    .AddAttributes(a => new { a.Name, a.Revenue })
    .AddFilter(a => a.Revenue > 1000000 && a.StateCode == 0)
    .AddOrder(a => a.Revenue, descending: true)
    .Top(100)
    .NoLock();

// Get the generated FetchXML without executing
string fetchXml = builder.BuildFetchXml();
Console.WriteLine(fetchXml);

// Execute when ready
var results = await builder.ExecuteAsync();
```

### Complex Filtering Example

```csharp
var accounts = await client.FetchBuilder<Account>()
    .AddAttributes(a => new 
    { 
        a.Name, 
        a.Revenue, 
        a.NumberOfEmployees, 
        a.CreatedOn 
    })
    .AddFilter(a => 
        (a.Revenue > 1000000 && a.NumberOfEmployees > 100) ||
        (a.Revenue > 5000000 && a.NumberOfEmployees > 50)
    )
    .AddFilter(a => a.StateCode == 0)
    .AddFilter(a => a.Name.Contains("Corp") || a.Name.Contains("Inc"))
    .AddOrder(a => a.Revenue, descending: true)
    .AddOrder(a => a.CreatedOn, descending: true)
    .NoLock()
    .Top(50)
    .ExecuteAsync();
```

### Batch Processing with Streaming

```csharp
var batchSize = 100;
var batch = new List<Account>();

await foreach (var account in client.FetchBuilder<Account>()
    .AddAllAttributes()
    .AddFilter(a => a.StateCode == 0)
    .StreamAsync())
{
    batch.Add(account);
    
    if (batch.Count >= batchSize)
    {
        await ProcessBatchAsync(batch);
        batch.Clear();
    }
}

// Process remaining items
if (batch.Count > 0)
{
    await ProcessBatchAsync(batch);
}
```

### Cancellation Token Support

```csharp
using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));

try
{
    var accounts = await client.FetchBuilder<Account>()
        .AddAllAttributes()
        .ExecuteAsync(cts.Token);
}
catch (OperationCanceledException)
{
    Console.WriteLine("Query timed out");
}
```

### Error Handling

```csharp
try
{
    var accounts = await client.FetchBuilder<Account>()
        .AddAllAttributes()
        .AddFilter(a => a.Revenue > 1000000)
        .ExecuteAsync();
}
catch (DataverseException ex)
{
    Console.WriteLine($"Error Code: {ex.ErrorCode}");
    Console.WriteLine($"Status: {ex.StatusCode}");
    Console.WriteLine($"Activity ID: {ex.ActivityId}");
    Console.WriteLine($"Message: {ex.Message}");
}
```

## Performance Tips

1. **Stream large result sets** with `StreamAsync()` instead of loading every row into a list
2. **Select only the attributes you need**; `AddAllAttributes()` returns every column
3. **Use `Top()`** when you need only the first rows
4. **Use `Page()`** for user-facing paging; it runs a single request for that page
5. **Filter on the server** with `AddFilter`
6. **Pass a cancellation token** so abandoned queries stop

## Complete Example: Account Search

```csharp
public async Task<List<Account>> SearchAccountsAsync(
    string searchTerm,
    decimal? minRevenue,
    int? minEmployees,
    int maxResults = 100,
    CancellationToken ct = default)
{
    var builder = client.FetchBuilder<Account>()
        .AddAttributes(a => new 
        { 
            a.AccountId,
            a.Name, 
            a.Revenue, 
            a.NumberOfEmployees,
            a.CreatedOn 
        })
        .AddFilter(a => a.StateCode == 0)
        .AddOrder(a => a.Revenue, descending: true)
        .NoLock()
        .Top(maxResults);

    // Add optional search term filter
    if (!string.IsNullOrWhiteSpace(searchTerm))
    {
        builder.AddFilter(a => 
            a.Name.Contains(searchTerm) || 
            a.AccountNumber.Contains(searchTerm));
    }

    // Add optional revenue filter
    if (minRevenue.HasValue)
    {
        builder.AddFilter(a => a.Revenue >= minRevenue.Value);
    }

    // Add optional employee count filter
    if (minEmployees.HasValue)
    {
        builder.AddFilter(a => a.NumberOfEmployees >= minEmployees.Value);
    }

    return await builder.ExecuteAsync(ct);
}

// Usage
var results = await SearchAccountsAsync(
    searchTerm: "Contoso",
    minRevenue: 1000000,
    minEmployees: 50,
    maxResults: 25
);
```
