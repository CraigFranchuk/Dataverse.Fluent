# Migrating to 2.0

2.0 makes each call do what it says. Where 1.x sent a request that was not the one written, or one Dataverse refuses,
2.0 fails when the request is built, with a message that says what to do. Most of the breaking changes are of that
kind, so code that compiles can still meet a new exception: read the behaviour changes as well as the compile errors.

This guide lists every breaking change, by package, with the code before and after. Each links to its issue; the
[CHANGELOG](../../CHANGELOG.md) has the full entry, and the fixes that change nothing correct code relied on.

## Before you start

1. Update every Dataverse.Fluent package, and the `dataverse-fluent` tool, to 2.0 together. The packages share one
   version, and tool 2.0 stops on a project built against Dataverse.Fluent 1.x (exit code 2).
2. Rebuild, and work through the compile errors below, package by package.
3. Read the behaviour changes, and search your code for what each names.
4. Run schema validation. 2.0 adds error findings (DVS004, DVS017, DVS043) that make `ThrowIfAny()` fail for a model
   that passed in 1.x; see [Dataverse.Fluent.Schema](#dataversefluentschema).

## Dataverse.Fluent

### Compile errors

**A class that implements `IDataverseClient`** must implement `Action<TRequest>(name)`, `Action(name)` and `Bulk<T>()`
([#80](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/80)). They were extension methods that went straight to
`client.Transport`, so a wrapper that records or restricts what a client does was bypassed for them.
`DataverseClientExtensions` is removed; `client.Bulk<Account>()` and `client.WithOptions(...)` compile as before, but
code compiled against 1.x must be recompiled.

```csharp
// 2.0: add these to a class that wraps another client
public ActionBuilder Action(string actionName) => _inner.Action(actionName);
public ActionBuilder<TRequest> Action<TRequest>(string actionName) where TRequest : class
    => _inner.Action<TRequest>(actionName);
public BulkBuilder<T> Bulk<T>(string? entitySet = null, string? entityLogicalName = null) where T : class
    => _inner.Bulk<T>(entitySet, entityLogicalName);
```

`WithOptions` has a default implementation that returns a `DataverseClient` over your `Transport`, as before; implement
`WithOptions(DataverseRequestOptions)` to return your wrapper instead. On a client whose `Transport` is `null`, such as
a mock of the interface, `WithOptions` throws `InvalidOperationException`: fake `IDataverseTransport` instead.

**`ExpandBuilder<TParent, TRelated>` is now `ExpandBuilder<TRelated>` and `CollectionExpandBuilder<TRelated>`**
([#112](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/112)). Dataverse refuses `$orderby` and `$top` on a
single-valued navigation property and on a nested expand, so only `CollectionExpandBuilder`, for a collection expanded
directly from a query or retrieve, has `OrderBy` and `Top`. A lambda that names neither type compiles unchanged.

```csharp
// 1.x
static void Recent(ExpandBuilder<Account, Contact> e) => e.Select(c => c.FullName).Top(5);
// 2.0
static void Recent(CollectionExpandBuilder<Contact> e) => e.Select(c => c.FullName).Top(5);
```

`Expand(a => a.PrimaryContact, e => e.Top(5))`, which compiled and then failed at the server, no longer compiles.
Expands now nest: `e.Expand(...)` on either builder.

**`FetchBuilder<T>.AddFilter` takes no `filterOperator`**
([#102](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/102)). One operator applied to every filter, the last
call's winning, so `AddFilter(a, "or").AddFilter(b)` sent `a and b`. Separate calls are combined with `and`; write `||`
inside one predicate.

```csharp
// 1.x
var fetch = client.FetchBuilder<Account>().AddFilter(a => a.StateCode == 0, "or").AddFilter(a => a.StateCode == 1);
// 2.0
var fetch = client.FetchBuilder<Account>().AddFilter(a => a.StateCode == 0 || a.StateCode == 1);
```

**`QueryBuilder<T>.GetNextPageAsync(string nextLink)` is removed**
([#103](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/103)). On a new builder it sent no page size, so
Dataverse returned 5,000 rows. In a loop, pass the page you have: `query.GetNextPageAsync(page)`. To continue in a later
request, keep the page's `ContinuationToken` instead of its `NextLink`, and pass it to `GetPagedAsync` on the same
query ([#317](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/317)); `null` fetches the first page, so one
call serves every page. A token is not a next link: one stored by 1.x code cannot be passed.

```csharp
// 1.x
var page = await client.Query<Account>().OrderBy(a => a.Name).PageSize(50).GetPagedAsync();
string? saved = page.NextLink;
var next = await client.Query<Account>().GetNextPageAsync(saved);
// 2.0
var page = await client.Query<Account>().OrderBy(a => a.Name).PageSize(50).GetPagedAsync();
string? saved = page.ContinuationToken;
var next = await client.Query<Account>().OrderBy(a => a.Name).PageSize(50).GetPagedAsync(saved);
```

**`GetListWithCountAsync()` returns the count as `long`**, and always requests it
([#106](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/106)). It returned `null` unless `Count()` was called
first. It throws `InvalidOperationException` if Dataverse leaves the count out.

```csharp
// 1.x
var (accounts, total) = await client.Query<Account>().Count().GetListWithCountAsync();
long count = total ?? 0;
// 2.0
var (accounts, total) = await client.Query<Account>().GetListWithCountAsync();
long count = total;
```

**`DeltaResults<T>.DeltaToken` is `DeltaLink`**, and `Since` takes `deltaLink`
([#107](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/107)). The value was always the whole
`@odata.deltaLink` URL. Keep the whole link: `Since` throws `ArgumentException` for a value without a `$deltatoken`.

```csharp
// 1.x
var changes = await client.Delta<Account>().Since(savedLink).ExecuteAsync();
savedLink = changes.DeltaToken!;
// 2.0
var changes = await client.Delta<Account>().Since(savedLink).ExecuteAsync();
savedLink = changes.DeltaLink!;
```

**`UpsertConflictResolution.PreventCreate` and `IfUnmodifiedSince` are removed**
([#135](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/135)). They sent exactly what an update sends. Use
`UpdateAsync()` (or `ToUpdateRequest()`), which returns the record with `ReturnRepresentation()` rather than a
`DataverseUpsertResult<T>`.

```csharp
// 1.x
await client.Entity<Account>(id).SetFrom(account).UpsertAsync(UpsertConflictResolution.PreventCreate);
await client.Entity<Account>(id).WithETag(etag).SetFrom(account)
    .UpsertAsync(UpsertConflictResolution.IfUnmodifiedSince);
// 2.0
await client.Entity<Account>(id).SetFrom(account).UpdateAsync();
await client.Entity<Account>(id).WithETag(etag).SetFrom(account).UpdateAsync();
```

**`Annotation()`: the ID overloads, `WithFileAsync` and the non-null `DownloadFileAsync` are gone**
([#140](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/140)). `DeleteAsync(Guid)`, `RetrieveAsync(Guid)` and
`DownloadFileAsync(Guid)` ignored the builder; give the ID to `Annotation(id)`. `WithFile(name, stream)` keeps the
stream and reads it when the request is sent, so it replaces `WithFileAsync`; its parameter is renamed `content`.
`DownloadFileAsync()` returns `null` for a note without an attachment, where it returned an empty file named `unknown`.

```csharp
// 1.x
var note = await client.Annotation().RetrieveAsync(noteId);
await client.Annotation().DeleteAsync(noteId);
var (fileName, mimeType, bytes) = await client.Annotation(noteId).DownloadFileAsync();
var builder = await client.Annotation().WithSubject("Report").WithFileAsync("report.pdf", stream);
await builder.CreateAsync();
// 2.0
var note = await client.Annotation(noteId).RetrieveAsync();
await client.Annotation(noteId).DeleteAsync();
if (await client.Annotation(noteId).DownloadFileAsync() is { } file) // null without an attachment
{
    var (fileName, mimeType, bytes) = file;
}
await client.Annotation().WithSubject("Report").WithFile("report.pdf", stream).CreateAsync();
```

**`Via<TSource>(x => x.Navigation)` is `Via(x => x.Navigation)`** on the builder a typed `From<TSource>` returns
([#139](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/139)). The source type is inferred, and can no longer
name another type's navigation property.

```csharp
// 1.x
await client.Associate().From<Account>(id).Via<Account>(a => a.Contacts).To<Contact>(contactId).AssociateAsync();
// 2.0
await client.Associate().From<Account>(id).Via(a => a.Contacts).To<Contact>(contactId).AssociateAsync();
```

**`BatchBuilder.AddRetrieve` takes the entity set first**
([#160](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/160)). It was
`AddRetrieve<T>(Guid id, string? entitySet = null, params string[] select)`, so `AddRetrieve<T>(id, "name", "revenue")`
read `name` as the entity set. **A call that passed the entity set second still compiles, and now selects a column of
that name**: search for `AddRetrieve` and move the entity set in front of the ID. A call that named `entitySet:` no
longer compiles.

```csharp
// 1.x
batch.AddRetrieve<Account>(id, "accounts", "name", "revenue");
// 2.0
batch.AddRetrieve<Account>("accounts", id, "name", "revenue");
```

**`BatchOperationResult.WasRolledBack` is `Outcome`**
([#158](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/158)), which also tells a not-executed operation from a
rejected one. The constructor's `wasRolledBack` parameter is `outcome`.

```csharp
// 1.x
var rolledBack = result.Results.Where(op => op.WasRolledBack);
// 2.0
var rolledBack = result.Results.Where(op => op.Outcome == BatchOperationOutcome.RolledBack);
```

**`ToRequest()` on the action builders is `ToRequestAsync(ct)`**
([#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)): a record parameter may need its table's key read
first. Without a record parameter it sends nothing. `FunctionBuilder<TResponse>` has `ToRequestAsync` too, new in 2.0.

```csharp
// 1.x
batch.Add(client.Action("new_Recalculate").ToRequest());
// 2.0
batch.Add(await client.Action("new_Recalculate").ToRequestAsync());
```

**`IDataverseNameResolver` and `DataverseTypeMapping` are removed**
([#321](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/321)). Attributes are the one way to map a model, so a
type maps the same way for every client and nothing is registered at startup.

| 1.x | 2.0 |
|-----|-----|
| A resolver that names a type's table | `[DataverseEntity("account", "accounts")]` or `[EntitySet("accounts")]` on the class |
| A resolver that names a property's column | `[DataverseColumn("new_name")]` or `[JsonPropertyName("new_name")]` on the property; none is needed when the column is the property name in lowercase |
| `DataverseTypeMapping.RegisterResolver(...)`, `ClearResolvers()` | Removed: there is nothing to register |
| `DataverseTypeMapping.IsMapped(type)` | `DataverseEntityMapping.IsMappedToTable(type)` |
| `AttributeNameResolver` | Removed from the public API |

```csharp
// 1.x: a class with no attribute, mapped by a registered resolver
DataverseTypeMapping.RegisterResolver(new GeneratedNameResolver());
var accounts = await client.Query<Generated.Account>().GetListAsync();

// 2.0, when the class can be edited: map it
[DataverseEntity("account", "accounts")]
public class Account { public string? Name { get; set; } }

// 2.0, when it cannot: name the table in the call; columns are read by [JsonPropertyName] or the lowercase name
var accounts = await client.Query<Generated.Account>("accounts").GetListAsync();
```

A class that cannot be edited and needs a lookup written, a polymorphic lookup, a read-only column or a related record
needs a class of your own with the library's attributes; `dataverse-fluent scaffold` writes one. See
[Mapping Your Own Types](CUSTOM_TYPE_MAPPING.md).

### Behaviour changes

#### Mapping

- **A property that holds a class, or a collection of one, must hold a type mapped to a table**
  ([#23](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/23)). 1.x selected such a property and wrote it as a
  nested object, which on a create is a deep insert. A model with one, or with a dictionary property, throws
  `InvalidOperationException` when the type is first used, naming the property. Map the related type with
  `[DataverseEntity]`, or mark the property `[JsonIgnore]`. Values (`string`, `byte[]`, `List<int>`) and raw JSON
  (`object`, `JsonElement`, `JsonDocument`, `JsonNode`) are unchanged.

  ```csharp
  // 1.x
  public Address? BillingAddress { get; set; } // a class of your own, not a table
  // 2.0
  [JsonIgnore] public Address? BillingAddress { get; set; }
  ```

- **A `[JsonInclude]` field or non-public property throws** when the type is first used
  ([#27](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/27)); 1.x read and wrote it but left it out of
  `SelectAll()` and read-only filtering. Map the column with a public property.
- **A property with no `set` or `init` accessor is not a column**
  ([#30](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/30)), unless a mapping attribute names
  it, or the constructor System.Text.Json uses takes it. 1.x selected and wrote `public string Display => ...`.
- **`Set(x => x.Property, value)` throws `ArgumentException` for a property `SetFrom` never writes**
  ([#27](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/27),
  [#30](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/30)): `[JsonIgnore]`, `[JsonExtensionData]`, an
  annotation, a lookup mapped by its `_x_value` name, a computed property, or one without a public getter.
  `Set("name", value)` still writes any name.

#### Request options

- **`WithOptions(DataverseRequestOptions)` sends exactly the options passed**, replacing the client's
  ([#81](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/81)). It added to them, so on an impersonating client
  it kept impersonating; now it does not. The delegate overload receives a copy of the current options, so it adds to
  them, and can now turn one off (`o => o.CallerObjectId = null`). Setting `CallerObjectId` clears
  `CallerSystemUserId`, and the reverse.

  ```csharp
  // 1.x: still impersonates
  var checkedClient = asUser.WithOptions(new DataverseRequestOptions { DetectDuplicates = true });
  // 2.0: the delegate adds to the current options
  var checkedClient = asUser.WithOptions(o => o.DetectDuplicates = true);
  ```

- **`Batch().Add(request)` throws `ArgumentException` for a request that sets `CallerObjectId` or `MSCRMCallerID`
  itself** ([#86](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/86)). Dataverse ignores impersonation inside
  `$batch`, so the operation did not run as that user. Send it on its own, or in a batch from a client that
  impersonates the user.

#### Queries and reads

- **A lambda that selects, sorts, groups or aggregates by a property that is not a column throws `ArgumentException`**
  ([#104](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/104)): a navigation property (use `Expand`), a
  formatted-value property (select the column it formats and call `IncludeFormattedValues()`), or a computed,
  `[JsonIgnore]` or `[JsonExtensionData]` property. It covers `Select`, `OrderBy`, `GroupBy`, the aggregates,
  `ReturnRepresentation(selector)` and `FetchBuilder`'s `AddAttribute`, `AddAttributes` and `AddOrder`.
- **Repeated `Select`, `OrderBy` and `Expand` calls add to each other in every builder**
  ([#105](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/105)). **On a retrieve, `Select` and `SelectAll()`
  add to the selection** where they replaced it, and `Select()` with no arguments no longer clears it. `OrderBy` inside
  an expand adds a sort key. `OrderBy` on a column already sorted the other way, and a second `Expand` of the same
  navigation property, throw `ArgumentException`: put all of a navigation property's options in one `Expand`.
- **Delta queries** ([#107](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/107)): `Select` together with
  `Since` throws `InvalidOperationException`, because the delta link keeps the columns of the query that returned it;
  choose them on the initial query. `StreamAsync(pageSize)` throws above 5,000.
- **Aggregates** ([#108](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/108)): an alias must be an OData
  identifier, used once, and not a grouped column. `GetListAsync` follows `@odata.nextLink` and returns every row. A
  `null` aggregate read into a non-nullable property throws a `JsonException` that says so: give result properties
  nullable types.
- **`FetchBuilder.Top` and `Page` together throw `InvalidOperationException`**, and `Top` throws above 5,000
  ([#111](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/111)). Dataverse refuses both.

#### Writes

- **`WithETag` throws for a null, empty or whitespace ETag**, and **`UpsertAsync` and `ToUpsertRequest` throw after
  `WithETag`** ([#135](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/135)). 1.x sent `If-Match: *` for a
  blank ETag, and dropped the ETag from an upsert, so a write meant to be conditional was not.
- **A deep insert creates the records held on the models' navigation properties**, at any depth
  ([#138](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/138)). 1.x left them out. **A record read with
  `$expand` and then deep inserted now creates copies of the related records it holds**: clear the navigation property,
  or mark it `[DataverseReadOnly(DataverseOperation.Create)]`. A second `WithRelated` for one collection adds to the
  first, where it replaced it; a single-valued relationship given two records throws.
- **`SetFrom` no longer copies over a property set with `Set`, `SetLookup` or `SetLookupByAlternateKey`**, whichever
  comes first ([#142](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/142)). In 1.x the later call won.
- **`WithPrefer` throws `ArgumentException` for a `return=` preference**, and for a blank one
  ([#144](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/144)). Use `ReturnRepresentation()` or
  `ReturnMinimal()`.
- **A single-valued disassociate throws `InvalidOperationException` when given a target**
  ([#139](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/139)). It clears the lookup whatever it holds, so
  remove `To(...)` from `ViaSingleValued(...).DisassociateAsync()`.
- **Notes** ([#140](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/140)): `WithFile` throws for a blank file
  name and drops a directory from it. `WithSubject(null)` and `WithNoteText(null)` clear the field on update, where they
  were left out. `UpdateAsync` sends `Regarding(...)`, and throws when nothing was set or `ReturnRepresentation()` was
  asked for. `CreateAsync` uses the ID given to `WithId` or `Annotation(id)`.
- **`Bulk<T>()` serializes every record before the first request**
  ([#162](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/162)). A record that cannot be serialized throws
  `ArgumentException` naming its index and sends nothing; in 1.x its chunk failed after earlier chunks were written.

#### Batches

- **`BatchResult.ThrowIfAnyFailed()` always throws `BatchOperationException`**
  ([#158](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/158)). 1.x threw `DataverseException` when exactly
  one result failed, so a `catch (DataverseException)` worked only sometimes. The rejected operation's
  `DataverseException` is the first inner exception, and `InnerExceptions` hold only the operations Dataverse rejected.

  ```csharp
  // 1.x
  try { result.ThrowIfAnyFailed(); }
  catch (DataverseException ex) { Console.WriteLine(ex.Message); }
  // 2.0
  try { result.ThrowIfAnyFailed(); }
  catch (BatchOperationException ex) { Console.WriteLine(ex.InnerExceptions[0].Message); }
  ```

- **`AddCreate`, `AddUpdate` and `AddUpsert` throw `ArgumentNullException` for a `null` entity**, and every `Add*`
  throws `InvalidOperationException` after `ExecuteAsync`
  ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)). 1.x created a blank record, and accepted an
  operation it never sent.

#### Actions and functions

- **`object` as the response type gives the response as a `JsonElement`** through every entry point
  ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). `Function<object>(...)` and
  `Action<TRequest, object>(...)` returned `null`. For an action without a response, use `Action<TRequest>(name)` or
  `Action(name)`.
- **A response that is not a JSON object throws `JsonException`**, naming the operation and the type
  ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). It returned `null`.

## Dataverse.Fluent.Sales

### Compile errors

**The parameters an action needs are `required` members** of its request class
([#183](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/183)), and **a record the action names is a
`DataverseReference` or an ID** ([#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)). `ActionRecord`
is removed, and the close records take the ID of the record they close in place of an `...ODataBind` string. The short
overloads, such as `WinOpportunityAsync(id, revenue)`, send the same requests as before.

```csharp
// 1.x
await sales.WinOpportunityAsync(new WinOpportunityRequest
{
    Status = 3,
    OpportunityClose = new OpportunityCloseRecord
    {
        OpportunityODataBind = $"/opportunities({id})",
        ActualRevenue = 5000m,
    },
});
var lead = new QualifyLeadRequest
{
    CreateOpportunity = true,
    OpportunityCustomerId = ActionRecord.Reference<Account>(accountId),
};
// 2.0
await sales.WinOpportunityAsync(new WinOpportunityRequest
{
    Status = 3,
    OpportunityClose = new OpportunityCloseRecord
    {
        OpportunityId = id,
        ActualRevenue = 5000m,
    },
});
var lead = new QualifyLeadRequest
{
    Status = 3,
    CreateOpportunity = true,
    OpportunityCustomerId = DataverseReference.To<Account>(accountId),
};
```

The required members are `Status` on the qualify, win, lose, close, fulfill and cancel requests; `QuoteId` and
`SalesOrderId` on the two convert requests; the close record, which is no longer nullable; and the ID in it
(`OpportunityId`, `QuoteId`, `SalesOrderId`, `IncidentId`). `OrderCloseRecord.ODataType` is no longer public.

**`CalculatePriceRequest.Target` is a required `DataverseReference`**, and `CalculatePriceTarget` is removed
([#180](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/180)). It can name any record.

```csharp
// 1.x
await sales.CalculatePriceAsync(new CalculatePriceRequest
{
    Target = new CalculatePriceTarget { ODataType = "Microsoft.Dynamics.CRM.quote", QuoteId = quoteId },
});
// 2.0
await sales.CalculatePriceAsync(new CalculatePriceRequest { Target = DataverseReference.To<Quote>(quoteId) });
```

**`QualifyLeadResponse.CreatedEntities` is an `IReadOnlyList<DataverseReference>` that is never `null`**, and
`CreatedEntityReference` is removed ([#185](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/185)).
`LogicalName` and `Id` read as before; `ODataType` is gone.

```csharp
// 1.x
foreach (CreatedEntityReference created in response.CreatedEntities ?? [])
    Console.WriteLine($"{created.LogicalName} {created.Id}");
// 2.0
foreach (DataverseReference created in response.CreatedEntities)
    Console.WriteLine($"{created.LogicalName} {created.Id}");
```

**The `AddDynamicsSalesClient` and `AddKeyedDynamicsSalesClient` overloads that also registered the Dataverse client
are removed** ([#184](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/184)). Register the client with
`AddDataverseClient` or `AddKeyedDataverseClient`, any overload, then add the sales client. The removed overloads
returned the `IHttpClientBuilder`; configure HTTP on the `AddDataverseClient` call.

```csharp
// 1.x
services.AddDynamicsSalesClient(url, credential);
// 2.0
services.AddDataverseClient(url, credential);
services.AddDynamicsSalesClient();
```

**`StateCode` and `StatusCode` on every model are nullable enums**
([#182](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/182)). An unread state or status reason is `null`,
where 1.x read `Open` or `Active`. A comparison such as `o.StateCode == OpportunityState.Won` compiles as before; an
assignment to the enum type, or an array of the enum in a filter, does not. A cast such as `(int)o.StateCode` still
compiles, and throws `InvalidOperationException` when the value is `null`: search for those too.

```csharp
// 1.x
OpportunityState state = opportunity.StateCode;
var open = client.Query<Opportunity>()
    .Where(o => new[] { OpportunityStatus.InProgress }.Contains(o.StatusCode));
// 2.0
OpportunityState? state = opportunity.StateCode;
var open = client.Query<Opportunity>()
    .Where(o => new OpportunityStatus?[] { OpportunityStatus.InProgress }.Contains(o.StatusCode));
```

**The name columns are `string?`** with no default: `Account.Name`, `Contact.FirstName` and `LastName`, `Lead.Subject`
and `LastName`, `Opportunity.Name`, `Incident.Title`, `Quote.Name`, `SalesOrder.Name`, `Invoice.Name`, `Product.Name`
and `ProductNumber`, and `PriceLevel.Name` ([#177](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/177)). They
were `string` with a `string.Empty` default, so a record read without one wrote `""` over the stored name. Code that
relied on the default gets nullable warnings, errors under warnings as errors.

**`WinOpportunityAsync(id, revenue, ...)` has a `status` parameter before `ct`**, defaulting to `OpportunityStatus.Won`.
A call that passed the cancellation token by position now passes it as the status and does not compile; name it. A
class that overrides the method adds the parameter.

```csharp
// 1.x
await sales.WinOpportunityAsync(id, 5000m, "Won", DateTime.UtcNow, null, ct);
// 2.0
await sales.WinOpportunityAsync(id, 5000m, "Won", DateTime.UtcNow, null, ct: ct);
```

### Behaviour changes

- **`SetFrom` writes `StatusCode` when it is set**, on create and update
  ([#182](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/182)). 1.x never sent it, so
  `new Lead { StatusCode = LeadStatus.Contacted }` was created as New without an error. Dataverse accepts a status
  reason of the state a new record starts in, and rejects another on create. `StateCode` is still never sent.
- **`ConvertQuoteToSalesOrderAsync` and `ConvertSalesOrderToInvoiceAsync` throw `JsonException`** when the response
  holds no record ([#181](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/181)). They returned a blank record,
  whose empty ID the next step sent.
- **`QualifyLeadAsync` throws `JsonException`** for a created record without `@odata.type` or its ID
  ([#185](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/185)). It returned an empty ID.

## Dataverse.Fluent.Testing

**`FakeDataverseTransport.DefaultBaseUrl` is removed**, and a fake created without a base URL has one of its own,
`https://<guid>.fake.crm.dynamics.com/api/data/v9.2`
([#201](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/201)), so fakes no longer share state through it. Build
expected URLs from `fake.BaseUrl`.

```csharp
// 1.x
Assert.Equal($"{FakeDataverseTransport.DefaultBaseUrl}/accounts", fake.Requests[0].Url);
// 2.0
Assert.Equal($"{fake.BaseUrl}/accounts", fake.Requests[0].Url);
```

Routes now match a path as Dataverse does. A test that passed against 1.x can fail with no route answering:

- **A route's path pattern is compared with its case**
  ([#205](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/205)). Dataverse answers `Accounts` or `whoami` with
  404 or 400, so `OnGet("Accounts")` no longer answers a request for `accounts`.
- **`*` matches within one path segment, and `**` matches any text including `/`**
  ([#204](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/204)). `OnGet("accounts(*)")` answered a bound
  function or a navigation path under a record too.

  ```csharp
  // 1.x: also answered accounts(<id>)/contact_customer_accounts
  fake.OnGet("accounts(*)").RespondWithJson("{\"value\":[]}");
  // 2.0
  fake.OnGet("accounts(*)/**").RespondWithJson("{\"value\":[]}");
  ```

- **Only a route for `$batch` answers a `$batch` request**
  ([#204](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/204)). A wildcard or predicate route, such as
  `OnPost("*")`, answered the batch whole and every operation was reported as not executed; it now answers the
  operations.

## Dataverse.Fluent.Schema

### Compile errors

**`SchemaFixKind.AddLookupTarget` is `AddLookupTargets`**, and its tables are in the new `SchemaFix.Targets`; DVS024 is
one finding per property, naming every table the lookup leaves out
([#225](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/225)). `ScaffoldedLookupTarget` is
`SchemaLookupTarget`.

```csharp
// 1.x
if (fix.Kind == SchemaFixKind.AddLookupTarget) Console.WriteLine(fix.TargetLogicalName);
// 2.0
if (fix.Kind == SchemaFixKind.AddLookupTargets)
    foreach (var target in fix.Targets) Console.WriteLine(target.LogicalName);
```

**`SchemaCodes.LookupValueWritten` is `LookupReadByValueName`**, and DVS028 is an info hint: a lookup mapped by its
value name is read-only ([#25](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/25)).
**`SchemaCodes.AnnotationWritten` is removed**: an annotation property is never written.

### Behaviour changes

- **DVS042 is a different finding.** The 1.x DVS042 (an annotation property written) is gone, and DVS042 is now the info
  finding for a column that cannot be set on create but that `SetFrom` sends there, such as `statecode`. An
  `IgnoreCodes.Add("DVS042")` or `--ignore DVS042` kept from 1.x hides the new finding.
- **New error findings fail `ThrowIfAny()`** for models that passed in 1.x: DVS043, a non-nullable value type (`int`,
  `bool`, `Guid`, an enum) on a column or lookup that can be empty (declare it nullable); DVS004, a logical name in
  another case than the table's; and DVS017, a misspelled annotation. DVS003 is now also reported for a property that
  holds an unmapped class ([#23](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/23)), and for two properties
  under one name ([#224](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/224)).
- **`ValidateAsync(transport, assembly)` throws `ArgumentException` when the assembly has no models**, and a code in
  `IgnoreCodes` that is not in `SchemaCodes` throws too
  ([#233](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/233)). 1.x returned "0 models checked", and ignored
  nothing for a mistyped code.
- **`SchemaFinding.Model` is the model validated**, also for a property inherited from a base class, which is reported
  once per model that inherits it ([#233](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/233)). The new
  `SchemaFinding.DeclaringModel` is the class that declares the property.
- **`ScaffoldedProperty.TypeFits` judges the type as declared**
  ([#226](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/226),
  [#241](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/241)): a non-nullable value type does not fit a column
  that can be empty (pass `typeof(int?)` for `int?` in `ScaffoldProperty.Type`), a multi-select choice is recommended as
  `List<int>`, and a `string` on an ID or a date column does not fit.

## The dataverse-fluent tool

- **`--resolver` is removed** ([#321](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/321)), with
  `IDataverseNameResolver`. The tool checks models mapped with attributes.
- **The tool stops on a project built against another major version** of Dataverse.Fluent, with exit code 2 and the
  command that installs the matching tool ([#274](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/274)). Update
  the tool and the project's packages together.
- **`error:` lines go to standard error**; the report stays on standard output
  ([#263](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/263)). Arguments that do not parse, and a cancelled
  run, exit with 2, where they exited with 1, the code for findings.
- **`fix --dry-run` exits as `validate` would** on the models as they are: 1 for an error, fixable or not
  ([#268](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/268)). It exited with 0 when every error was
  fixable.
- **`fix --no-build` stops with exit code 2 when a source file is newer than the assembly**
  ([#256](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/256)). Build first, or leave out `--no-build`.
- **`fix` and `scaffold` leave generated files and package content files alone**
  ([#273](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/273)), and **`dotnet` runs in the project's folder**,
  so the project's `global.json` picks the SDK ([#272](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/272)).
