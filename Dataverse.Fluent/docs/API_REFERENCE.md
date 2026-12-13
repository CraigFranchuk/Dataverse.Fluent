# API Reference

An overview of the public API. Every member also has XML documentation, so IntelliSense shows the details,
parameters and exceptions. The guides linked below show each area in use.

All asynchronous methods take an optional `CancellationToken`. Builders are single-use: a terminal method (`...Async`
or `To...Request`) consumes the builder, and calling a terminal method again throws `InvalidOperationException`. On
the single-record, association and annotation builders, a call that fails validation (no ID, say) sends nothing and
leaves the builder usable: correct it and call again.

## Client

### `DataverseClient` / `IDataverseClient`

| Constructor | Use |
|-------------|-----|
| `DataverseClient(string baseUrl, TokenCredential credential, HttpClient? httpClient = null, ILogger? logger = null)` | Authenticate with an Azure credential |
| `DataverseClient(string baseUrl, Func<Task<string>> tokenProvider, HttpClient? httpClient = null, ILogger? logger = null)` | Authenticate with a token delegate |
| `DataverseClient(DataverseClientOptions options, HttpClient? httpClient = null, ILogger? logger = null)` | Configure resilience, scope and telemetry |
| `DataverseClient(IDataverseTransport transport)` | Run over another transport (a test fake or a decorator); the caller keeps ownership |

Without an `HttpClient`, the client creates one with the retry, timeout and token pipeline described in the
[README](../README.md#create-a-client), and disposes it with the client.

| Entry point | Returns | Guide |
|-------------|---------|-------|
| `Query<T>(entitySet?)` | `QueryBuilder<T>` | [README: Queries](../README.md#queries) |
| `Entity<T>(id?, entitySet?)` | `EntityBuilder<T>` | [README: Single records](../README.md#single-records) |
| `Aggregate<T>(entitySet?)` | `AggregateBuilder<T>` | [README: Counts](../README.md#counts) |
| `Batch(batchId?)` | `BatchBuilder` | [README: Batches](../README.md#batches) |
| `DeepInsert<T>(parent, entitySet?)` | `DeepInsertBuilder<T>` | [Deep Insert](DEEP_INSERT_GUIDE.md) |
| `Associate()` | `AssociationBuilder` | [README: Deep insert and associations](../README.md#deep-insert-and-associations) |
| `FetchBuilder<T>(entityLogicalName?, options?)` | `FetchBuilder<T>` | [FetchXML Examples](FETCHXML_EXAMPLES.md) |
| `Fetch<T>(fetchXml, options?)` | `FetchQueryExecutor<T>` | [FetchXML Examples](FETCHXML_EXAMPLES.md) |
| `Delta<T>(entitySet?)` | `DeltaBuilder<T>` | [Delta Queries](DELTA_QUERIES.md) |
| `Action<TRequest, TResponse>(name)` | `ActionBuilder<TRequest, TResponse>` | [Actions and Functions](ACTIONS_AND_FUNCTIONS.md) |
| `Action<TRequest>(name)` | `ActionBuilder<TRequest>`, for an action that returns nothing | [Actions and Functions](ACTIONS_AND_FUNCTIONS.md) |
| `Action(name)` | `ActionBuilder`, with parameters by name | [Actions and Functions](ACTIONS_AND_FUNCTIONS.md) |
| `Function<TResponse>(name)` | `FunctionBuilder<TResponse>` | [Actions and Functions](ACTIONS_AND_FUNCTIONS.md) |
| `ForEntity<T>(id, entitySet?)` | `EntityFluentBuilder<T>` (bound `Action` / `Function`) | [Actions and Functions](ACTIONS_AND_FUNCTIONS.md) |
| `Annotation(annotationId?)` | `AnnotationBuilder` | [Annotations](ANNOTATIONS.md) |
| `Transport` | `IDataverseTransport` | [Transport](#transport) |
| `Bulk<T>(entitySet?, entityLogicalName?)` | `BulkBuilder<T>`: `ChunkSize`, `MaxDegreeOfParallelism`, `ContinueOnError`, then `CreateAsync`, `UpdateAsync`, `UpsertAsync` or `UpsertByAlternateKeyAsync`, returning a `BulkResult` | [Bulk Operations](BULK_OPERATIONS.md) |
| `WithOptions(configure)` / `WithOptions(DataverseRequestOptions)` | `IDataverseClient` that sends the options' headers with every request | [Request Options](REQUEST_OPTIONS.md) |

Every entry point is a member of `IDataverseClient`, so a class that implements it by wrapping another client, to record
or restrict what it does, sees every builder created through it. `WithOptions` has a default implementation: it returns
a `DataverseClient` over the wrapper's `Transport`. Implement `WithOptions(DataverseRequestOptions)` to keep your wrapper
around the client it returns; the other overload calls it.

The entity set comes from `[DataverseEntity]` or `[EntitySet]`; pass it explicitly for a type that has neither.

### Dependency injection

| Method | Registers |
|--------|-----------|
| `AddDataverseClient(baseUrl, credential)`, `(baseUrl, tokenProvider)`, `(baseUrl, sp => tokenProvider)` | The default client |
| `AddDataverseClient(Action<DataverseClientOptions>)`, `(IConfiguration, configure?)` | The default client from options or configuration |
| `AddKeyedDataverseClient(name, configure)`, `(name, IConfiguration, configure?)` | A named client, resolved with `[FromKeyedServices(name)]` |
| `IDataverseClientFactory.CreateClient(name?)` | Creates a registered client by name at runtime |

Each returns the `IHttpClientBuilder`, so you can add handlers. The default client is resolved as `IDataverseClient`,
`DataverseClient` and `IDataverseTransport`.

### `DataverseClientOptions`

| Property | Default | Meaning |
|----------|---------|---------|
| `BaseUrl` | (required) | The Web API URL, `https://.../api/data/v9.2` |
| `Credential` / `TokenProvider` | (one required) | How to obtain tokens |
| `Scope` | `https://{host}/.default` | The token scope requested from `Credential` |
| `Resilience` | enabled | `DataverseResilienceOptions`: `Enabled`, `MaxRetryAttempts` (3), `MedianFirstRetryDelay` (2 s), `AttemptTimeout` (150 s), `TotalRequestTimeout` (10 min) |
| `IncludeQueryInTelemetry` | `false` | Log request URLs with their query string |

## Queries

### `QueryBuilder<T>`

| Method | Purpose |
|--------|---------|
| `Where(predicate)`, `Where(string)` | `$filter`; repeated calls are combined with `and` |
| `WhereAny(predicates)` | A `$filter` group joining a run-time list with `or`, combined with `and` against the rest. Also on expands and aggregates |
| `Select(selector)`, `Select(params string[])` | `$select`; repeated calls add columns, and a column selected twice is sent once |
| `SelectAll()` | `$select` of every column the POCO maps (not its navigation, ignored or computed properties) |
| `OrderBy(keySelector, descending)`, `OrderBy(string)` | `$orderby`; repeated calls add sort keys after the earlier ones. Sorting a column already sorted the other way throws |
| `Expand(x => x.Navigation, configure?)`, `Expand<TRelated>(navigation, configure?)`, `Expand(string)` | `$expand`. A collection-valued navigation property is configured with `CollectionExpandBuilder<TRelated>`: `Select`, `SelectAll`, `Where`, `OrderBy`, `Top` and a nested `Expand`. A single-valued one, and any nested expand, with `ExpandBuilder<TRelated>`: `Select`, `SelectAll`, `Where` and `Expand`, because Dataverse refuses `$orderby` and `$top` there. In a query, an expand that nests a one-to-many relationship (a collection with its own `Expand`, or a collection inside another expand) takes no `OrderBy` or `Top`, and keeps the query from sending `$top` and `$count`; Dataverse refuses them with 0x80060888 (a retrieve accepts them). Options repeat by the same rules; expanding a navigation property twice throws |
| `Top(n)` | `$top`: caps the total number of rows |
| `PageSize(n)` | `Prefer: odata.maxpagesize` (1 to 5,000) |
| `Count()` | Request `@odata.count` with `GetPagedAsync()`, as `TotalCount` |
| `IncludeFormattedValues()` | Request display values |
| `GetListAsync()` | One page as a `List<T>`: at most 5,000 rows. A warning is logged when more rows match and no `Top` or `PageSize` was set |
| `FirstOrDefaultAsync()` | The first row, or `null`: sends `$top=1`. Not after `Top` or `PageSize`; add `OrderBy` when which row is first matters |
| `SingleOrDefaultAsync()` | The only row, or `null`: sends `$top=2` and throws `InvalidOperationException` when two rows come back |
| `GetListWithCountAsync()` | One page and `@odata.count`, which it always requests: `Count()` is not needed |
| `GetPagedAsync()`, `GetNextPageAsync(page)` | Page by page, as `PagedResult<T>` (`Items`, `TotalCount`, `HasMorePages`, `ContinuationToken`). The page keeps its `NextLink`, `PageSize` and `IncludesFormattedValues`, so the next one can be fetched from a new builder |
| `GetPagedAsync(continuationToken)` | Page by page across requests: the page after the one whose `ContinuationToken` is given, or the first page for `null`. The same query is built for every page; the token holds the position only. Needs `PageSize` with a token |
| `GetAllAsync(pageSize)` | Every page as one list |
| `StreamAsync(pageSize)` | Every row, one page at a time, as `IAsyncEnumerable<T>` |
| `ToRequest()` | The `DataverseRequest` `GetListAsync()` sends, for a batch: one page, read with `GetEntities<T>()`. A `Top` above 5,000 throws |
| `CountAsync()` | `$count` (Dataverse caps it at 5,000) |

`DataverseFunctions` holds markers for the Dataverse query functions (`Under`, `EqualUserId`, `LastXDays`, `In`, ...)
for use inside `Where`.

### `AggregateBuilder<T>`

`Where`, `WhereAny`, `GroupBy(selector)` (a column, or a column of a related record such as
`a => a.Currency!.CurrencyName`, returned as `transactioncurrency_currencyname`; records with an empty lookup are left
out), `Sum`, `Average`, `Min`, `Max`, `CountDistinct` (each with an alias),
`Count(alias)`, `IncludeFormattedValues()` (the label of a grouped choice, the display form of an aggregate), then
`GetListAsync<TResult>()` to read the rows into a type whose properties match the aliases. There is no `OrderBy` or
`Top`: Dataverse refuses `$orderby` with `$apply`, and `$top` alone limits the groups in no chosen order. For the top
groups by a value, use a FetchXML aggregate with `top` and `<order alias="..."/>`. An alias is an
identifier (a letter or underscore, then letters, digits or underscores), used once, and not the name of a grouped
column. Give the result properties nullable types: Dataverse leaves an aggregate over rows with no value out of the row, which
a non-nullable property reads as `0`. When Dataverse pages
the rows, every page is read.

## Single records

### `EntityBuilder<T>`

| Method | Purpose |
|--------|---------|
| `WithId(id)`, `UsingAlternateKey(name, value)`, `UsingAlternateKey(selector, value)` | Target the record; call `UsingAlternateKey` once per column of a composite key |
| `WithReference(batchReference)` | Target the record an earlier operation of the same batch changeset creates (`$1`), for `ToUpdateRequest()`, `ToUpsertRequest()` and `ToDeleteRequest()`. Sending the builder on its own throws |
| `WithPrefer(value)` | Add a `Prefer` value. `odata.include-annotations` is merged with the library's; `return=` is set with `ReturnRepresentation()` or `ReturnMinimal()` and throws here |
| `Related(x => x.Collection)`, `Related<TRelated>(name)` | A `QueryBuilder<TRelated>` over a collection-valued navigation property of the record (`accounts(id)/contact_customer_accounts`), addressed by ID or alternate key. Call it before any other option; the options go on the query. Consumes the builder |
| `DeleteAsync()`, `ToDeleteRequest()` | Delete. `DeleteAsync` completes without an exception when the record is already gone (404 "does not exist") |
| `DeleteAsync(etag)`, `ToDeleteRequest(etag)` | Delete only if the record still has that ETag (`If-Match`); 412 otherwise |

The first read option continues on `EntityReadBuilder<T>`; the first write option on `EntityWriteBuilder<T>`.

### `EntityReadBuilder<T>`

`Select`, `SelectAll()` (the columns the POCO maps), `Expand`, `IncludeFormattedValues`, then the terminals below. `Select`,
`SelectAll()` and `Expand` repeat as they do on a query: each call adds to the earlier ones.


| Terminal | Returns |
|----------|---------|
| `RetrieveAsync()` | `T?` |
| `RetrieveWithMetadataAsync()` | `DataverseEntityResult<T>`: `Entity`, `ETag`, `FormattedValues` |
| `RetrieveOrDefaultAsync()` | `T?`: `null` when no record has the ID or alternate key (a 404 with `0x80040217` or `0x80060891`); any other failure throws |
| `RetrieveWithMetadataOrDefaultAsync()` | `DataverseEntityResult<T>?`: `null` when the record does not exist, by the same rule |
| `ToRetrieveRequest()` | The `DataverseRequest`, for a batch; read with `GetEntity<T>()` |

### `EntityWriteBuilder<T>`

| Method | Purpose |
|--------|---------|
| `Set(selector, value)`, `Set(string, value)` | Set a column; `null` clears it |
| `SetFrom(entity)`, `SetFrom(entity, params string[] exclude)`, `SetFromExcept(entity, selectors)`, `SetFrom(entity, excludeReadOnly)` | Copy a POCO's non-null properties (see [SetFrom](SETFROM.md)) |
| `SetFrom(entity, NullValues, params string[] exclude)`, `SetFromExcept(entity, NullValues, selectors)` | As above, with `NullValues.Send` writing a null column as `null` and a null or empty lookup as a null bind, for a write whose model holds the whole record (see [Sending nulls](SETFROM.md#sending-nulls)) |
| `SetLookup(navigation, entitySet, id)`, `SetLookupByAlternateKey(...)`, `SetLookupByAlternateKeys(...)` | Bind a lookup (see [Lookup References](LOOKUP_REFERENCES.md)) |
| `WithRelated(x => x.Collection, builders)`, `WithRelated(name, builders)` | Create related records with this one (a deep insert), each written by its own `EntityWriteBuilder<TRelated>`; for `CreateAsync()` and `ToCreateRequest()` only (see [Deep Insert](DEEP_INSERT_GUIDE.md#from-a-write-builder)) |
| `SetLookup(x => x.Lookup, id)` | Bind a `[DataverseLookup]` property to the record with this ID; throws `EmptyRecordIdException` for `Guid.Empty` (where `Set` clears the lookup) and `ArgumentException` for a polymorphic lookup |
| `SetLookup(lookupField, batchReference)` | Bind a lookup named at run time to a batch reference (`"{lookupField}@odata.bind": "$1"`), with the rules of the typed overload in the next row |
| `SetLookup(x => x.Lookup, batchReference)`, `SetLookup(x => x.Lookup, entitySet, batchReference)` | Bind a `[DataverseLookup]` property to the record an earlier operation of the same batch changeset creates (`$1`); the second form names the target of a polymorphic lookup. For `To...Request()` only: sending the builder on its own throws |
| `WithETag(etag)` | Optimistic concurrency |
| `ReturnRepresentation()`, `ReturnRepresentation(selector)`, `ReturnMinimal()` | What the response contains. Repeated `ReturnRepresentation(selector)` calls add columns, as `Select` does on a read; `ReturnRepresentation()` and `ReturnMinimal()` clear them |

| Terminal | Sends | Returns |
|----------|-------|---------|
| `CreateAsync()` | POST | `DataverseCreateResult<T>`: `Id`, `Entity`, `EntityUrl` |
| `UpdateAsync()` | PATCH with `If-Match` (`*` or the ETag) | `T?` when a representation was requested |
| `UpsertAsync(resolution)` | PATCH (see [Upsert Conflict Resolution](UPSERT_CONFLICT_RESOLUTION.md)) | `DataverseUpsertResult<T>`: `Id`, `Entity`, `Created` |
| `ToCreateRequest()`, `ToUpdateRequest()`, `ToUpsertRequest(resolution)` | nothing | The `DataverseRequest`, for a batch |

## Batches

### `BatchBuilder`

| Method | Purpose |
|--------|---------|
| `AddCreate(entity)`, `AddCreate(entity, out reference)`, `AddCreate(entity, lookupBindings)` | Create; a `BatchReference` lets later operations in the changeset bind to the new record |
| `AddUpdate(id, entity)`, `AddUpsert(id, entity)`, `AddDelete<T>(id)`, `AddDelete(entitySet, id)` | Write by ID |
| `AddDeepInsert(parent, navigation, children)`, `AddAssociate(...)` | Related records |
| `AddRetrieve<T>(id, select...)`, `AddRetrieve<T>(entitySet, id, select...)`, `AddGet(relativeUrl)` | GET at the top level of the batch |
| `Add(request)`, `Add(request, out reference)` | A request from any builder's `To...Request()`. One whose URL starts with a reference (`WithReference`, or `$"{reference}/relationship"`) must follow the operation it refers to in the same changeset |
| `Add(request)`, `Add(request, out reference)` | A request from any builder's `To...Request()`: a write, an action or function, or a read (`ToRetrieveRequest()`, `QueryBuilder<T>.ToRequest()`, `FetchBuilder<T>.ToRequest()`). The reference finds its result |
| `NewChangeset()` | Start an independent transaction |
| `ContinueOnError()` | Keep going after a failed operation (not with `ExecuteOrThrowAsync()`) |
| `ExecuteAsync()` | `BatchResult`: `Results` (`ContentId`, `Outcome`, `StatusCode`, `Body`, `EntityId`, `Error` (the operation's `DataverseException`, or null), `GetEntity<T>()` for a record, `GetEntities<T>()` for the rows of a query; both throw when the operation did not succeed), `result[reference]` (the result of the operation a `BatchReference` was returned for), `ThrowIfAnyFailed()` |
| `ExecuteOrThrowAsync()` | For a batch that must succeed as a whole: the `BatchResult`, or the `DataverseException` of the operation Dataverse rejected (`BatchOperationException` when the response has no single error). Refuses `ContinueOnError()`, and a conditional GET beside other operations, before sending |

## Related records

| Builder | Methods |
|---------|---------|
| `DeepInsertBuilder<T>` | `WithRelated(entities, navigation)`, `WithRelated(entity, navigation)`, `WithRelated(x => x.Navigation, entities or entity)`, `ReturnRepresentation`, `WithPrefer`, `ExecuteAsync()` → `DataverseCreateResult<T>` |
| `AssociationBuilder` | `From(...)`, `Via(collectionNavigation)` or `ViaSingleValued(navigation)`, `To(...)`, `AssociateAsync()`, `DisassociateAsync()`; source and target by ID, alternate key or composite key. A single-valued disassociate takes no `To`: it clears the lookup |
| `AssociationBuilder<TSource>` | Returned by a typed `From<TSource>(...)`; adds `Via(x => x.Navigation)`, a navigation property of `TSource` or a `[DataverseLookup]` property (single-valued) |

## FetchXML

| Builder | Methods |
|---------|---------|
| `FetchBuilder<T>` | `AddAttribute`, `AddAttributes`, `AddAllAttributes`, `AddFilter(predicate)` (repeated calls are combined with `and`), `AddFilterAny(predicates)` (a run-time list joined with `or`), `AddLink(to, from, link => ...)` (a `link-entity`; in the link: `LinkType`, `Alias`, `AddAttribute`, `AddAttributes`, `AddFilter`, `AddLink`), aggregates (`Count`, `CountColumn`, `Sum`, `Average`, `Min`, `Max`, `GroupBy`; an aggregate's alias defaults to the method's name, a group's is required; also inside a link; read with `ExecuteAsync<TResult>()` or `StreamAsync<TResult>()`), `AddOrder` (by column, or by alias in an aggregate), `Top` (1 to 5,000), `Page(page, pageSize)` (not with `Top`), `Distinct`, `NoLock`, `BuildFetchXml()`, `ExecuteAsync()`, `StreamAsync()`, `FirstOrDefaultAsync()` and `SingleOrDefaultAsync()` (send `top="1"` and `top="2"`; not after `Top` or `Page`, and not for an aggregate), `ToRequest()` and `ToRequest<TResult>()` (the `DataverseRequest`, for a batch: one page, read with `GetEntities<T>()`) |
| `FetchQueryExecutor<T>` | `WithOptions(...)`, `ExecuteAsync()`, `StreamAsync()` |

`FetchXmlOptions`: `MaxPageSize` (5,000), `IncludeFormattedValues`, `NoLock`. Queries without `top` or `page` are paged
automatically: with Dataverse paging cookies, or by page number for an aggregate.

## Delta queries

`DeltaBuilder<T>`: `Since(deltaLink)` (the whole `DeltaLink` URL of a previous result), `Select(...)` or
`Select(x => ...)` (on an initial query only: with `Since` it throws), `IncludeFormattedValues`, `WithHeaders`, then
`ExecuteAsync()` (every page, as one result) or `StreamAsync(pageSize)` (a page at a time, 1 to 5,000 rows). Results
are `DeltaResults<T>`: `Value`, `Deleted` (`EntityReference` with `GetEntityId()` and `Removed.Reason`), `DeltaLink`
(from `ExecuteAsync()`, or on the last streamed page only), `NextLink`. There is no `Where`, `OrderBy`, `Top` or `Count`: Dataverse rejects them on delta queries.

## Actions and functions

| Builder | Methods |
|---------|---------|
| `ActionBuilder<TRequest, TResponse>` | `WithParameter(selector, value)`, `WithParameter(name, value)`, `WithRequest(request)`, `ExecuteAsync()`, `ToRequestAsync()` |
| `ActionBuilder<TRequest>` | The same, for an action that returns nothing: `ExecuteAsync()` returns a `Task` |
| `ActionBuilder` | `WithParameter(name, value)`, `ExecuteAsync()`, `ExecuteAsync<TResponse>()`, `ToRequestAsync()` |
| `FunctionBuilder<TResponse>` | `WithParameter(name, value)`, `ExecuteAsync()`, `ToRequestAsync()` |

## Notes and attachments

`AnnotationBuilder`: `Regarding(...)` (by ID or alternate key), `WithId`, `WithAlternateKey`, `WithSubject`,
`WithNoteText`, `WithFile(name, bytes or stream, mimeType?)`, `WithoutFile`, `ReturnRepresentation`, then
`CreateAsync()`, `RetrieveAsync()`, `UpdateAsync()`, `DeleteAsync()` or `DownloadFileAsync()` (null for a note without
an attachment). Only what was set is sent, so a field set to null is cleared on update. The `Annotation` model maps the
note's columns.

## Mapping

| Attribute | On | Purpose |
|-----------|----|---------|
| `[DataverseEntity(logicalName, entitySet)]` | class | Table logical name (FetchXML) and entity set (URLs) |
| `[EntitySet(name)]` | class | Entity set only |
| `[DataverseColumn(logicalName)]` or `[JsonPropertyName]` | property | Column name; otherwise the lowercased property name |
| `[DataverseLookup(logicalName, targetEntitySet)]` | `Guid`/`Guid?` property | A single-table lookup: read as `_x_value`, written as `@odata.bind` |
| `[DataverseReadOnly(operations)]` | property | Leave the column out of `SetFrom` and batch payloads for `Create`, `Update` or both |
| `[JsonIgnore]` | property | Never read, written or selected |

A property whose type is a mapped entity, or a collection of one, is a navigation property: it is read from
`$expand` and never written. Any other property that holds a class, or a collection of one, is an error when the type
is first used, because it would be selected and written as a column: map the related type with `[DataverseEntity]` or
`[EntitySet]`, or mark the property `[JsonIgnore]`. A dictionary is an error too. `string`, `byte[]`, a collection of
values (`List<int>`), and `object`, `JsonElement`, `JsonDocument` or `JsonNode` for a column read as raw JSON are
columns. A property with no `set` or `init` accessor, such as `public string Display => First + "!";`, is computed: it
is neither selected nor written, unless a mapping attribute (`[DataverseColumn]`, `[JsonPropertyName]`,
`[DataverseLookup]`, `[JsonInclude]`) names it, or the constructor System.Text.Json creates the type with fills it.
Attributes are the one way to map a model; see [Mapping Your Own Types](CUSTOM_TYPE_MAPPING.md), also for a class
that cannot be edited.

`DataverseEntityMapping.For<T>()` describes a type as the builders read and write it: its table and entity set, and
for each property its kind (column, lookup, polymorphic lookup, navigation, ignored), names, lookup targets, read-only
markers, and whether `SetFrom` sends it on create and on update. `Dataverse.Fluent.Schema` uses it to check models
against an environment; see [Schema Validation](SCHEMA_VALIDATION.md).

## Transport

`IDataverseTransport` has `BaseUrl` and one method, `SendAsync(DataverseRequest)`, which returns a
`DataverseResponse` (`StatusCode`, `GetHeader`, `EntityId`, `ReadAsync<T>()`, `ReadJsonObjectAsync()`,
`ReadStringAsync()`) and throws `DataverseException` for an unsuccessful response. `DataverseHttpTransport` is the HTTP
implementation. The extension methods `ExecuteRequestAsync(...)`, `ExecuteRequestAsync<T>(...)` and
`SendRequestAsync(HttpRequestMessage)` cover direct Web API calls:

```csharp
var whoAmI = await client.Transport.ExecuteRequestAsync(HttpMethod.Get, "WhoAmI");
```

`IDataverseTransport` also has a `Logger`, which the builders write their own warnings to, such as the one that
`GetListAsync` returned one page and Dataverse has more rows. `DataverseHttpTransport` returns the logger it was created
with; any other transport writes nothing unless it says otherwise. A decorator around another transport forwards it,
so the warnings are not lost:

```csharp
sealed class AuditingTransport(IDataverseTransport inner) : IDataverseTransport
{
    public string BaseUrl => inner.BaseUrl;
    public ILogger Logger => inner.Logger;

    public Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
    {
        Audit(request);
        return inner.SendAsync(request, ct);
    }
}
```

For a test fake, `DataverseResponse.FromEntity(record)` and `DataverseResponse.FromEntities(records, nextLink, totalCount)`
build responses with records in the shape Dataverse returns them, and `DataverseResponse.FromJson(json)` and
`DataverseResponse.Empty(entityUrl: ...)` build any other response. The `Dataverse.Fluent.Testing` package has a
ready-made fake: see its [README](../../Dataverse.Fluent.Testing/README.md).

## Errors

`DataverseException`: `StatusCode`, `ErrorCode`, `ActivityId`, `InnerError`, `RawResponse` and `Message`.
`BatchResult.ThrowIfAnyFailed()` throws a `BatchOperationException` when any operation did not succeed: its
`InnerExceptions` hold the `Error` of each operation Dataverse rejected, and `FailedOperations` also lists those rolled
back or not executed. `result[reference].Error` is one operation's error. `BatchBuilder.ExecuteOrThrowAsync()` throws
the rejected operation's `DataverseException` instead. See [Error Handling](ERROR_HANDLING.md).

## Telemetry

`DataverseTelemetry.ActivitySourceName` and `DataverseTelemetry.MeterName` name the OpenTelemetry source and meter.
The meter records `dataverse.client.requests`, `dataverse.client.duration`, `dataverse.client.errors` and
`dataverse.client.retries`. A request that is retried is one request, and its duration includes the waits before its
retries; `dataverse.client.retries` counts each attempt that was sent again, tagged with `http.request.method` and
either `http.response.status_code` or `error.type`.
