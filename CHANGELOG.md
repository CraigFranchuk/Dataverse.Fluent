# Changelog

All notable changes to the `Dataverse.Fluent`, `Dataverse.Fluent.Sales`, `Dataverse.Fluent.Testing`,
`Dataverse.Fluent.Schema` and `Dataverse.Fluent.Tool` packages are recorded here. The packages follow
[semantic versioning](https://semver.org/).

## 2.1.0 (2026-12-13)

### Dataverse.Fluent

- `EmptyRecordIdException` (an `ArgumentException`) is thrown for `Guid.Empty` as a record's ID and as the record a lookup binds to,
  in place of a plain `ArgumentException`, so a caller that expects an empty ID (a source row with no customer) can catch it
  without also catching coding errors. Its `Lookup` property names the lookup that was given the ID (the property name for
  `SetLookup(x => x.Customer, id)`, the lookup field for `SetLookup("field", set, id)`), and is `null` for a record's own ID;
  the message now names it too: "The ID for lookup 'Customer' is Guid.Empty, which addresses no record. ...". `ParamName` is
  unchanged. The `DataverseReference` constructor throws it for an empty ID. A null or empty alternate key value, and a bulk
  write's record with no primary key, are still a plain `ArgumentException`. (#401)
- **Breaking:** only for code that tests the exact type or the text: `Assert.Throws<ArgumentException>` for an empty ID no
  longer matches (use `EmptyRecordIdException`, or `ThrowsAny`), and the message for a lookup now names it. A `catch
  (ArgumentException)` is unaffected. (#401)

## 2.1.0-beta.5 (2026-12-10)

### Dataverse.Fluent

- An action's parameter can be bound to a record an earlier operation of the same changeset creates: Dataverse resolves
  `"incidentid@odata.bind": "$1"` in `CloseIncident`'s `IncidentResolution` (checked 2026-12-10). A `BatchReference` is written
  as its token, so a property of a request class can hold one. `ActionBuilder.ExecuteAsync()` now throws, before anything is
  sent, for a request with such a bind at any depth, and `BatchBuilder.Add` checks it against the current changeset as it
  does a top-level one. (#376)
- `WithRelated(x => x.Collection, builders)` and `WithRelated(name, builders)` on `EntityBuilder<T>` and `EntityWriteBuilder<T>`
  create related records with the record in one request (a deep insert), each written by its own write builder: lookups by
  alternate key or batch reference, explicit nulls and read-only rules apply to each, and `ToCreateRequest()` builds the
  request for a batch. For a create only: an update or upsert with related records throws, as does a child addressed by an
  ID, alternate key or batch reference, or one that sets `WithETag`, `WithPrefer` or a `Return...` option. A lookup bound
  to a batch reference inside a child is now found by the batch's changeset checks and by the direct-send refusal, as the
  parent's is. Checked 2026-12-10 for a create and in a batch changeset; a child's lookup bound to `$n` is not confirmed against Dataverse. (#381)
- `Entity<T>().Related(x => x.Collection)` and `Related<TRelated>("navigation_property")` query a collection-valued navigation
  property of one record, addressed by ID or alternate key (`accounts(id)/contact_customer_accounts`), and return a
  `QueryBuilder<TRelated>`: `Select`, `Where`, `OrderBy`, `Top`, paging, `CountAsync()` and `ToRequest()` work on it. The
  library writes the path, and quotes and escapes an alternate key as a retrieve does. It throws, before anything is sent,
  with no ID or key, for a batch reference, after a read or write option on the same builder, or for a name that holds a path.
  Checked 2026-12-10, by ID and by an alternate key with an apostrophe. (#380)
- `FirstOrDefaultAsync()` and `SingleOrDefaultAsync()` on `QueryBuilder<T>` and `FetchBuilder<T>` read one row. The first sends
  `$top=1` (`top="1"` in FetchXML) and returns the row or `null`; the second sends a top of 2, returns the row or `null`, and
  throws `InvalidOperationException` when two rows come back. Both throw, before anything is sent, after `Top` or `PageSize`
  (`Page` on a FetchXML query) and, on `FetchBuilder<T>`, for an aggregate. In a batch, `Top(1).ToRequest()` is unchanged. Checked 2026-12-10. (#377)
- `RetrieveOrDefaultAsync()` and `RetrieveWithMetadataOrDefaultAsync()` on `EntityBuilder<T>` and `EntityReadBuilder<T>`
  return `null` when no record has the ID or alternate key, instead of throwing. Only the 404 that says the record does not
  exist counts (`DataverseException.IsRecordNotFound`, the rule `DeleteAsync` uses); a 403, a 429, a 5xx and a 404 for a
  table that does not exist throw as `RetrieveAsync()` does (checked 2026-12-10). A `GetEntityOrDefault<T>()` for a retrieve in a batch is not
  part of this. (#378)
- `DataverseException.IsRecordNotFound` is true for a 404 that says a record does not exist (`0x80040217` for an ID,
  `0x80060891` for an alternate key), and false for any other 404, such as a table that does not exist (`0x80060888`).
  The codes are public as `DataverseErrorCodes`. `DeleteAsync` uses the same rule. A write that binds a lookup to an ID
  or alternate key matching no record reports these codes too (checked 2026-12-10), so `IsRecordNotFound` is true for it. (#379)
- **Breaking:** `SetLookup(lookupField, relatedEntitySet, id)`, `SetLookup(lookup, relatedEntitySet, id)`,
  `SetLookupByAlternateKey` and `SetLookupByAlternateKeys` throw `ArgumentException` for `Guid.Empty` and for a null,
  empty-string or `Guid.Empty` key value, where `Guid.Empty` was sent as `/accounts(00000000-...)` and a null key as the
  OData `null` literal ([#383](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/383)). Whitespace and `0`/`false` key values are unaffected.
  - before: `.SetLookup("parentcustomerid_account", "accounts", Guid.Empty)`
  - after: that throws; `.Set("parentcustomerid_account@odata.bind", null)` or `Set(x => x.Lookup, null)` clears the
    lookup.
- Added `SetLookup(x => x.Lookup, Guid id)` on `EntityBuilder<T>` and `EntityWriteBuilder<T>`: it binds a
  `[DataverseLookup]` property from the attribute's navigation property and entity set, throws for `Guid.Empty`, and
  throws for a polymorphic lookup, where it points at the overloads that name the table
  ([#383](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/383)). `Set(x => x.Lookup, id)` keeps its meaning: it sets or clears.
- Added `SetLookup(string lookupField, BatchReference reference)`: it writes `"{lookupField}@odata.bind": "$n"` for a
  lookup named at run time, with the changeset check and the direct-send guard of the typed overload
  ([#375](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/375)).
- Added `NullValues` and `SetFrom(entity, NullValues, params string[])` / `SetFromExcept(entity, NullValues, ...)`:
  `NullValues.Send` writes a null column as `null` and a null or `Guid.Empty` lookup as a null bind, for a write that
  carries the whole record, such as `UsingAlternateKey(...).SetFrom(contact, NullValues.Send).UpsertAsync()`.
  `Omit` is the default and `SetFrom(entity)` is unchanged ([#382](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/382)). The nulls are sent by every operation.
  Checked against a live environment (2026-12-10): Dataverse accepts `"column": null` on a create and on an update (an
  update clears the column), accepts a null for a column that is only business required (the name of an account is
  stored empty), and stores a null for a column with a default value without applying the default. A batch takes the
  request: `batch.Add(builder.SetFrom(entity, NullValues.Send).ToUpsertRequest())`. A null for a column named in
  `UsingAlternateKey` is left out of the body, whichever call comes first, because an upsert whose body carries its key
  column as null answered 404 `0x80060891` and still created the record.
- **Behaviour change** (fix): two `SetFrom` calls on a polymorphic lookup written through different tables now send only
  the later bind; they sent two binds for one column ([#382](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/382)).
- **Behaviour change:** `BatchOperationResult.GetEntity<T>()` returns `null` for an empty response object (`{}`), as it
  does for no body, where it returned an instance with nothing set
  ([#387](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/387)). Dataverse answers an action without a result
  with `{}`, and a direct action read already took it as no response. A batched `ConvertQuoteToSalesOrder` that answered
  `{}` therefore reads as `null`, not as a `SalesOrder` with an empty ID. It also applies to `GetEntity<JsonObject>()`,
  which gave an empty object and now gives `null`, as `Action<..., JsonObject>` does on a direct call.
- **Breaking:** `BatchResult.Errors` is renamed `Failures`, as on `BulkResult`, and `BatchResult.HasErrors` is removed
  ([#390](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/390)). `Errors` listed every operation that did not
  succeed, including those rolled back or not executed, whose `BatchOperationResult.Error` is null, so the name read as
  the errors Dataverse returned. `HasErrors` was `!AllSucceeded`. `Failures` keeps the meaning of `Errors`, and its docs
  say which results carry an `Error`:
  - before: `if (result.HasErrors) Log(result.Errors.Select(r => r.ContentId));`
  - after: `if (!result.AllSucceeded) Log(result.Failures.Select(r => r.ContentId));`
- `BatchBuilder.ExecuteOrThrowAsync()` sends a batch that must succeed as a whole and, when Dataverse rejects an
  operation, throws that operation's `DataverseException`
  ([#385](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/385)), so a sequence of single requests made into
  one changeset keeps its `catch (DataverseException)`, and a failed batch cannot go unnoticed. The exception is the
  operation's `BatchOperationResult.Error` ([#374](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/374)), the
  first of `ThrowIfAnyFailed()`'s `InnerExceptions`, with the operation's `StatusCode`, `ErrorCode` and `ActivityId`.
  A response with no error to throw (it could not be read), or more than one, throws `BatchOperationException`.
  `ContinueOnError()`, and a conditional GET beside other operations, are refused with `InvalidOperationException`
  before anything is sent: such a batch can have several failures, so read its results from `ExecuteAsync()`.
- `BatchOperationResult.Error` is the `DataverseException` Dataverse returned for one operation of a batch
  ([#374](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/374)).
  - A caller can throw one operation's error and log another's, or report each changeset of a `ContinueOnError()`
    batch on its own, without pairing `InnerExceptions` with `FailedOperations`:
    `if (result[update].Error is { } error) throw error;`.
  - For a `Failed` operation it is the operation's own error; for `ChangesetFailed` it is the changeset's, one instance
    shared by its operations.
  - It is null when the operation succeeded, was rolled back or was not executed, so check `IsSuccess` to know whether
    an operation was applied.
  - It is the same instance on every read: the one `ThrowIfAnyFailed()` puts in `InnerExceptions`, and the one
    `GetEntity<T>()`, `GetEntities<T>()` and `ExecuteOrThrowAsync()` throw. A second `GetEntity<T>()` on a failed
    operation throws that instance again, where it threw a new one.
- **Behaviour change:** `ThrowIfAnyFailed()` counts one error for each changeset that failed without naming an
  operation, found by the `Error` its operations share
  ([#374](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/374)).
  - Two such changesets next to each other, whose errors had the same status, body and request ID, were one error;
    they are now two.
  - A `ChangesetFailed` result built with the public constructor has an error of its own, so such results built by
    hand are one error each, where adjacent equal ones were one.
  - Dataverse names the failing operation, so this changes only responses from a test double or another service.

### Dataverse.Fluent.Sales

- The close records' ID is no longer `required`. `IncidentResolutionRecord`, `OpportunityCloseRecord`,
  `QuoteCloseRecord` and `OrderCloseRecord` name their record by the ID, or by a new `IncidentReference`,
  `OpportunityReference`, `QuoteReference` or `SalesOrderReference`: a `BatchReference` for a record an earlier operation of
  the same changeset creates (checked 2026-12-10, a case created and resolved in one changeset). Naming the record both
  ways, or neither, throws when the request is built. (#376)
- **Breaking:** every `SalesClient` action is built first and sent second, so it can also be queued in a batch
  ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)). The 23 `...Async` methods are removed,
  with no obsolete forms. Each is replaced by a method of the same name without `Async` and without the cancellation
  token, which returns a `SalesAction` (or a `SalesAction<TResponse>` for `QualifyLead`, `ConvertQuoteToSalesOrder`
  and `ConvertSalesOrderToInvoice`). `ExecuteAsync(ct)` sends it and `ToRequestAsync(ct)` builds its request:
  - before: `await sales.CloseIncidentAsync(id, ct: ct)`; after: `await sales.CloseIncident(id).ExecuteAsync(ct)`;
  - before: `SalesOrder order = await sales.ConvertQuoteToSalesOrderAsync(quoteId, ct: ct)`; after:
    `SalesOrder order = await sales.ConvertQuoteToSalesOrder(quoteId).ExecuteAsync(ct)`.

  The parameters, their defaults and the requests sent are unchanged, and a direct call returns what it returned: a
  non-null `QualifyLeadResponse`, `SalesOrder` or `Invoice`, with `JsonException` for a conversion that returns no
  record. A call without `ExecuteAsync`, such as `sales.CloseIncident(id);`, compiles and sends nothing. An action is
  used once, as the action builder it wraps: after `ExecuteAsync`, including one that failed, or `ToRequestAsync`, a
  second call on the same `SalesAction` throws `InvalidOperationException`. Call the `SalesClient` method again for
  another request or a retry.
- **Breaking:** an override of a `SalesClient` method has the new signature, such as
  `public override SalesAction<QualifyLeadResponse> QualifyLead(Guid leadId, QualifyLeadRequest request)`
  ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)). It now applies to the batched request
  as well as the direct call. It can change the request, but no longer wrap the send or replace the response:
  `SalesAction` is sealed and only `SalesClient` creates one. For the same reason a mocking library cannot stand in for
  `SalesClient`; test with `new SalesClient(fake.CreateClient())` from `Dataverse.Fluent.Testing`.
- **Breaking:** `QualifyLead(leadId, request)`, `ConvertQuoteToSalesOrder(request)` and
  `ConvertSalesOrderToInvoice(request)` throw `ArgumentNullException` for a null request, and `ArgumentException` for a
  `DataverseReference` without its table, from the call itself, as the other request forms already did
  ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)). Their `...Async` forms threw from the task
  they returned.
- **Breaking:** a `QualifyLeadResponse` serialized with `System.Text.Json` has the shape of the action's response,
  `{"value":[{"@odata.type":"#Microsoft.Dynamics.CRM.account","accountid":"..."}]}`, where it was
  `{"CreatedEntities":[{"LogicalName":"account","Id":"..."}]}`
  ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)). That is what lets the class be read from the
  response itself, on a direct call and from a batch result. JSON written by an earlier version reads back with no
  created records, and without an error. Code that stores the response as JSON, or returns it from an API, should map
  it to a type of its own.
- Every Sales action can be queued in a batch ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)):
  `batch.Add(incidentUpdate.ToUpdateRequest()).Add(await sales.CloseIncident(caseId).ToRequestAsync())` updates a case
  and resolves it in one changeset. `ToRequestAsync` builds the request `ExecuteAsync` sends, and sends nothing itself
  except, for a record parameter, the one read of its table's primary key. Checked against a live environment
  (2026-12-10): `CloseIncident` after an update of the same case in one changeset applies both, a failing
  `CloseIncident` rolls the update back, and `FulfillSalesOrder` (bound to the `salesorders` collection) after an
  update of the same order applies both.
- `QualifyLeadResponse` is read from a batch result, with `result[reference].GetEntity<QualifyLeadResponse>()`
  ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)): `CreatedEntities` maps to the
  response's `value`. A converted order or invoice is read with `GetEntity<SalesOrder>()` or `GetEntity<Invoice>()`.
  Both are nullable there: a response with no record (no body, or `{}`) reads as `null`
  ([#387](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/387)), where a direct conversion throws. Checked against a live environment (2026-12-10): a batched `QualifyLead` answers with its created records in
  `value`, and a batched conversion with the record it created, with the table of its customer.
- **Behaviour change:** the `JsonException` of `QualifyLead` for a created record without `@odata.type` or its ID has
  new text ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)). A direct call throws *The response
  of 'QualifyLead' cannot be read as QualifyLeadResponse: A record created by QualifyLead has no @odata.type.* or *The
  response of 'QualifyLead' cannot be read as QualifyLeadResponse: The account created by QualifyLead has no
  'accountid'.*, where it threw *The response of 'QualifyLead' cannot be read: a created record has no @odata.type.*
  and *The response of 'QualifyLead' cannot be read: the created account has no 'accountid'.*
  `GetEntity<QualifyLeadResponse>()` on a batch result throws the same text without the *The response of 'QualifyLead'
  cannot be read as QualifyLeadResponse:* prefix.
- Cases are documented as part of this package ([#384](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/384)):
  the main README and the actions guide name `CloseIncident` and point here, the package description names cases, and
  the package tags gain `customerservice`, `case` and `incident`. Resolving a case stays in `Dataverse.Fluent.Sales`;
  there is no separate Customer Service package.

## 2.1.0-beta.4 (2026-12-10)

### Dataverse.Fluent

- A write in a batch can address the record an earlier operation of the same changeset creates
  ([#368](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/368)), so a create and the update that must follow
  it are one atomic round trip:
  `batch.Add(client.Entity<Task>().Set(...).ToCreateRequest(), out var task)`, then
  `batch.Add(client.Entity<Task>().WithReference(task).Set(t => t.StateCode, 1).ToUpdateRequest())`.
  `WithReference(BatchReference)` is on `EntityBuilder<T>` and `EntityWriteBuilder<T>`, and `ToUpdateRequest()`,
  `ToUpsertRequest()` and `ToDeleteRequest()` then write the reference (`$1`) as the URL. Such a builder is for a batch
  only: `UpdateAsync`, `UpsertAsync`, `DeleteAsync`, `RetrieveAsync` and a create throw `InvalidOperationException`,
  and so does a reference combined with an ID or alternate key. Dataverse resolves a reference in a URL (a bound
  action's included) and in a lookup binding, for a record created by a POST or an upsert; it does not resolve one in
  an action's record parameter.
- `Batch().Add(request)` throws `ArgumentException` for a request whose URL starts with a reference (`$1`,
  `$1/contact_customer_accounts`) to an operation that is not in the current changeset, or that is a GET
  ([#368](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/368)). It is the check `AddCreate` makes for a
  lookup bound to a reference; until now Dataverse rejected such a request after the round trip.
- `SetLookup(c => c.ParentAccount, reference)` binds a `[DataverseLookup]` property to the record an earlier operation
  of the same batch changeset creates ([#369](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/369)):
  `batch.Add(client.Entity<Account>().Set(...).ToCreateRequest(), out var account)`, then
  `batch.Add(client.Entity<Contact>().Set(...).SetLookup(c => c.ParentAccount, account).ToCreateRequest())`. The
  navigation property comes from the attribute and the bind is the reference (`$1`). For a polymorphic lookup,
  `SetLookup(c => c.Customer, "accounts", reference)` names the entity set of the target. On `EntityBuilder<T>` and
  `EntityWriteBuilder<T>`, for `ToCreateRequest()`, `ToUpdateRequest()` and `ToUpsertRequest()`.
- A lookup bound to a batch reference is checked wherever it was written, a bind by name
  (`Set("x@odata.bind", reference.Token)`) included ([#369](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/369)):
  `Batch().Add(request)` throws `ArgumentException` when the reference is not an operation in the current changeset,
  the check `AddCreate` makes for its lookup bindings, and `CreateAsync`, `UpdateAsync` and `UpsertAsync` throw
  `InvalidOperationException`, because a reference means nothing outside a batch. Until now Dataverse rejected such a
  request after the round trip.
- A batch takes the reads the typed builders build, and reads their results typed
  ([#370](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/370)), so several independent lookups cost one
  round trip without a hand-written URL:
  `batch.Add(client.Query<Contact>().Where(c => c.ExternalId == "C-2002").ToRequest(), out var contacts)`, then
  `result[contacts].GetEntities<Contact>()`.
  - `EntityBuilder<T>.ToRetrieveRequest()` and `EntityReadBuilder<T>.ToRetrieveRequest()` build the request
    `RetrieveAsync` sends: the ID or alternate key, `Select`, `Expand`, and the `Prefer` header for formatted values
    and a polymorphic lookup.
  - `QueryBuilder<T>.ToRequest()` builds the request `GetListAsync` sends. A `Top` above 5,000 throws
    `InvalidOperationException`: it takes several requests.
  - `FetchBuilder<T>.ToRequest()` builds the query's request, and `ToRequest<TResult>()` that of a query whose rows are
    another type, such as an aggregate.
  - `BatchOperationResult.GetEntities<T>()` reads the rows of a collection response, with the naming rules and
    converters of a direct read. It throws `InvalidOperationException` for a response that is not a collection.
  - `BatchResult` has an indexer that takes the `BatchReference` of `Add(request, out reference)` or `AddCreate`, so a
    result is found without counting Content-IDs.

  A batched query is one request and returns one page (at most 5,000 rows): nothing follows a next link, so state the
  limit with `Top`. A retrieve of a record that does not exist is a failed operation (404), as it is an exception
  from `RetrieveAsync`; add `ContinueOnError()` and check `IsSuccess` when the record may be missing.
- **Behaviour change:** `BatchOperationResult.GetEntity<T>()` throws for an operation that did not succeed
  ([#370](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/370)): the `DataverseException` a direct request
  throws when Dataverse rejected the operation, and `InvalidOperationException` when it was rolled back or not
  executed. Until now it read the error body as a record and returned one with nothing set.
- A batch operation whose URL is longer than Dataverse accepts inside `$batch` (about 65,000 characters with the base
  URL) throws `InvalidOperationException` when it is added
  ([#370](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/370)). A URL too long for a direct request, such as
  a FetchXML query with a long `In` list, is fine in a batch.

## 2.1.0-beta.3 (2026-12-09)

### Dataverse.Fluent

- `FetchBuilder<T>` builds aggregate queries ([#366](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/366)):
  `client.FetchBuilder<Message>().Count(m => m.MessageId).AddFilter(...).AddLink(...).ExecuteAsync<CountRow>()`.
  `Count`, `CountColumn` (with an optional `distinct`), `Sum`, `Average`, `Min` and `Max` write an aggregate, and
  `GroupBy` a group, optionally by a part of a date (`FetchDateGrouping`); adding one makes the query
  `aggregate="true"`. An aggregate's alias is optional and defaults to the method's name in lowercase (`count`,
  `average`); a group's is required. The same methods are on `FetchLinkBuilder<TLinked>`. `AddOrder("alias")` orders by alias.
  `ExecuteAsync<TResult>()` and `StreamAsync<TResult>()` read the rows into a type mapped to the aliases, which needs no
  table mapping: the query goes to the entity set of `T`. What Dataverse refuses throws `InvalidOperationException` when
  the FetchXML is built: an aggregate with plain attributes or with an order by attribute, the same alias twice, and
  an order by an alias that is not declared. An aggregate query read with `ExecuteAsync()` or
  `StreamAsync()` (as `T`) throws too.

## 2.1.0-beta.2 (2026-12-08)

### Dataverse.Fluent

- **Behaviour change:** `Guid.Empty` as a record ID throws `ArgumentException` when the call is made, naming the
  parameter ([#358](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/358)). Until now the request was sent to
  `{set}(00000000-0000-0000-0000-000000000000)` and Dataverse rejected it after a round trip, with an error that did
  not point at the missing ID. It applies wherever an ID addresses a record: `Entity<T>(id)` and `WithId`,
  `ForEntity<T>(id)`, `Annotation(id)` and its `WithId`, `Associate().From` and `To`, and the batch `AddUpdate`,
  `AddUpsert`, `AddDelete`, `AddRetrieve` and `AddAssociate`. Leaving the ID out, as for a create, is unchanged, and so
  is a lookup value: `Set(x => x.Lookup, Guid.Empty)` still clears the lookup.

- `SetLookup(x => x.ParentMessage, entitySet, id)` binds a `[DataverseLookup]` property to a record in an entity set
  given at run time ([#357](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/357)). The navigation property
  comes from the attribute and the entity set from the argument, for a record type that is read from several tables
  through the `entitySet` override, where the attribute cannot name the table a lookup points at. A polymorphic lookup
  is bound through the target with that entity set. On `EntityBuilder<T>` and `EntityWriteBuilder<T>`.

- `FetchXmlOptions.EntitySet` sends a FetchXML query to another entity set than the one the result type is mapped to
  ([#356](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/356)):
  `client.Fetch<Row>(fetchXml, new FetchXmlOptions { EntitySet = "new_messages" })`, and the same option on
  `FetchBuilder<T>(entityLogicalName, options)`. One row type can read several tables, and a row type without
  `[DataverseEntity]` (an aggregate or ID-only row) can be read at all; until now each table needed its own subclass.
  The set is not derived from the FetchXML's `<entity name>`: that would need metadata.

- `FetchBuilder<T>.AddLink` joins a related table with a `link-entity`
  ([#355](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/355)):
  `AddLink(m => m.Employer, (Account a) => a.AccountId, link => link.AddFilter(a => a.PortalEmployerId == "E-1001"))`.
  The first column is this table's and the second the linked table's, whose `[DataverseEntity]` names it. In the link,
  `LinkType(FetchLinkType.Outer)` makes the join outer (inner otherwise), `Alias` names it, `AddFilter` filters on the
  linked table, `AddAttribute` and `AddAttributes` read its columns, and `AddLink` nests another link. A linked
  attribute comes back as `{alias}.{attribute}`, read by a property mapped to that name; a link that reads attributes
  without an alias throws when the FetchXML is built. New types: `FetchLinkBuilder<TLinked>` and `FetchLinkType`.

- `Via(x => x.Exemption)` takes a `[DataverseLookup]` property
  ([#354](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/354)): the relationship is the attribute's
  navigation property, single-valued, so `From<Contact>(id).Via(x => x.Exemption).DisassociateAsync()` clears the
  lookup without naming it as a string. Until now `Via` threw `ArgumentException` for a lookup mapped as a `Guid?`. A
  `DataverseReference` is taken when its targets share one navigation property (`ownerid`); one with a navigation
  property per table throws, and is named with `ViaSingleValued`.

- `SetLookupByAlternateKey(x => x.Employer, (Account a) => a.PortalEmployerId, "E-1001")` binds a `[DataverseLookup]`
  property by alternate key ([#353](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/353)). The navigation
  property and the related entity set come from the attribute, as they do for `Set(x => x.Employer, id)`; until now
  both were strings. A polymorphic lookup binds to the target whose table is the related type's.
  `SetLookupByAlternateKeys(x => x.Employer, keys)` is the composite-key form. Both are on `EntityBuilder<T>` and
  `EntityWriteBuilder<T>`.

## 2.1.0-beta.1 (2026-12-08)

### Dataverse.Fluent

- A filter on a polymorphic lookup reached through a related record ends its path at the lookup value
  ([#352](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/352)).
  `Where(x => x.ParentCase.Customer.Id == id)` writes `parentcaseid/_customerid_value eq ...`; until now it wrote
  `parentcaseid/_customerid_value/id`, which Dataverse rejects. Reading another member of the reference there
  (`x.ParentCase.Customer.LogicalName`) throws `NotSupportedException`, as it does on the record's own lookup.

## 2.0.0 (2026-12-06)

2.0 makes each call do what it says: a request 1.x would have sent wrong, or that Dataverse refuses, fails when it is
built, with a message saying what to do. Every package has breaking changes; **[Migrating to
2.0](Dataverse.Fluent/docs/MIGRATING_TO_2.0.md) lists each one with the code before and after.**

- `IDataverseClient` has `Action`, `Bulk` and `WithOptions` as members, and `WithOptions` can turn an option off.
- Expands nest to any depth, and `ExpandBuilder` and `CollectionExpandBuilder` offer only what Dataverse accepts.
- Attributes are the one way to map a model: name resolvers are removed.
- The mapping is what the client sends: computed and `[JsonExtensionData]` properties are left out, and a property
  that holds an unmapped class throws.
- Deep inserts create the records on navigation properties; each batch result has an `Outcome`.
- Sales: action parameters are `required`, records are `DataverseReference`s, and state and status are nullable.
- Testing: routes match paths as Dataverse does, with case, `*` within a segment and `**` across segments.
- Schema and the tool: new findings (DVS004, DVS017, DVS018, DVS042, DVS043), `fix --change-types`, safer `fix` and
  `scaffold`, and a tool that refuses a project built against another major version.

### Dataverse.Fluent

- **Breaking:** a delete of a record that is already gone is a success, and a delete that fails is sent again
  ([#349](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/349)). `Entity<T>().DeleteAsync()`, with or
  without an ETag or by alternate key, and `Annotation().DeleteAsync()` complete without an exception when Dataverse
  answers 404 "does not exist" (`0x80040217`, or `0x80060891` for an alternate key that matches no record); until now
  they threw `DataverseException`. Code that caught that 404 to learn that the record
  was missing no longer gets it. A 404 for any other reason, such as an entity set that does not exist, still throws.
  A direct DELETE is now retried on a transient failure (5xx, 408, a timeout, a network error), as a GET is: the
  second attempt deletes the record or finds it gone. Not changed: a DELETE inside a `$batch` that is answered 404 is
  still a failed operation, a `$batch` that holds a delete is not sent again, and a 404 from a disassociate or a raw
  DELETE request still throws.
- A `$batch` request's parts are written as UTF-8 into buffers used again for each part
  ([#337](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/337)). Each part's request line and headers were
  built as a string and its payload as an array of its own, then both were copied into the part. A batch of 1000
  creates allocates 4.6 MB where it allocated 6.2 MB, and 6.1 MB where it allocated 9.4 MB through `WithOptions`
  (BenchmarkDotNet, .NET 10, Arm64, over a fake HTTP handler). What is sent is the same. No public API change.
- `SetFrom` moves the values of the serialized record into the request's payload, where it copied each one
  ([#334](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/334)). A create with `SetFrom` allocates 12.4 KB
  where it allocated 14.5 KB (BenchmarkDotNet, .NET 10, Arm64, over a fake HTTP handler). The payload is the same. No
  public API change.
- A `$batch` response is parsed without copying each part
  ([#333](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/333)). The response was read into one string,
  split into a copy of every part, and each part's headers were split into lines several times. It is now read as the
  UTF-8 it arrives as and parsed by position, and the only text created is what a result keeps: its body and its
  headers. A batch of 1000 creates went from 16.1 ms and 16.6 MB allocated to 4.1 ms and 6.2 MB, and one of 1000
  retrieves with a 1 MB response from 15.6 ms and 17.8 MB to 7.6 ms and 6.3 MB (BenchmarkDotNet short job, .NET 10,
  Arm64, over a fake HTTP handler; the times are rough). The results are the same. No public API change.
- A bulk operation sends each request's body as it was written
  ([#336](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/336)). Since #329 a chunk's JSON was written to
  UTF-8, parsed again when the chunk was sent, and written a second time by the HTTP transport. The request now
  carries the bytes and `DataverseHttpTransport` sends them as they are. A bulk create of 10,000 records in requests
  of 1000 went from 51.8 ms and 82.5 MB allocated to 35.4 ms and 63.9 MB (BenchmarkDotNet, .NET 10, Arm64, over a
  fake HTTP handler). Nothing changes for a custom transport or a test: `DataverseRequest.Payload` still returns the
  body as a `JsonObject`, built when it is first read, and a change made to it is what is sent. No public API change.
- Retries are visible ([#339](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/339)). The `Dataverse.Fluent`
  meter has a new counter, `dataverse.client.retries`: one for each attempt the resilience pipeline sent again,
  tagged with `http.request.method` and either `http.response.status_code` or `error.type`. Each retry is also logged
  as a warning with the attempt number and the wait before the next attempt, which is the `Retry-After` of a
  throttled response. Until now a request that was throttled and waited looked like one slow request:
  `dataverse.client.duration` times the whole send, the waits included. This applies to the pipeline the client
  builds for itself, to `AddDataverseClient`, and to `AddDataverseResilience`; the last two log through
  `ILogger<DataverseClient>`. The logged URL has no query string.
- Paging across requests: `PagedResult<T>.ContinuationToken` and `GetPagedAsync(continuationToken)`
  ([#317](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/317)). A web endpoint builds the same query for
  every page and carries one string between requests: `null` fetches the first page, and a `null` token on a page
  means it is the last. The token is the position in the query (the `$skiptoken` of the next link, as base64url),
  not the query, so it is URL-safe and a token that comes back from a browser cannot change the filter or the
  columns. A token with no `PageSize()` throws `InvalidOperationException`, and a value that is not a token throws
  `ArgumentException`, before a request is sent. This replaces building a `PagedResult<T>` by hand to continue from a
  kept next link; `GetNextPageAsync(page)` is unchanged. `GetPagedAsync(default)` is now ambiguous: write
  `GetPagedAsync()` or `GetPagedAsync(ct)`.
- **Breaking:** name resolvers are removed: attributes are the one way to map a model
  ([#321](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/321)). `IDataverseNameResolver`,
  `DataverseTypeMapping` (`RegisterResolver`, `ClearResolvers`, `IsMapped`) and the public `AttributeNameResolver` are
  gone. A type now maps the same way for every client, and nothing is registered at startup. Map a class with
  `[DataverseEntity]` or `[EntitySet]`, and a property whose column is not its name in lowercase with
  `[DataverseColumn]` or `[JsonPropertyName]`. For a class that cannot be edited, name the table in the call
  (`client.Query<T>("accounts")`); its columns are read by `[JsonPropertyName]` or the lowercase name.
  `DataverseTypeMapping.IsMapped(type)` is `DataverseEntityMapping.IsMappedToTable(type)`. A resolver named a table
  and its columns only: lookups, read-only columns and related records already needed the attributes. See
  [Migrating to 2.0](Dataverse.Fluent/docs/MIGRATING_TO_2.0.md).
- Docs: in a query, an expand that nests a one-to-many relationship limits what Dataverse accepts
  ([#304](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/304)). A collection with a nested expand takes no
  `OrderBy` or `Top`, and the query sends no `$top` or `$count` (`PageSize()`, `StreamAsync()` and `CountAsync()`
  work). The README showed such a query; it now shows a retrieve of one record, which accepts every option. The client
  leaves these rules to Dataverse, whose error (0x80060888) names them.
- Faster reads of a query with an expand, a delta page and `RetrieveWithMetadataAsync`
  ([#328](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/328)). Each response was parsed into a `JsonObject`,
  then written back to UTF-8 and parsed again to read the records. It is now parsed once, and the records are read from
  its own bytes. A page of 5,000 records with an expand took 23 ms and allocated 16 MB; it now takes 5 ms and 2.2 MB, as
  much as the same query without an expand. A delta page of 5,000 records went from 25 ms and 17 MB to 5 ms and 2.3 MB.
  The warning for an expanded collection that Dataverse cut short is unchanged.
- Less memory for a bulk write, and JSON bodies sent without a UTF-16 copy
  ([#329](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/329)). `Bulk<T>()` held every record as a
  `JsonObject` tree until its chunk was sent; it now holds each chunk as its UTF-8 JSON, and builds the chunk's
  `Payload` from it when the chunk is sent. A create of 10,000 records held 22 MB when its first chunk was sent; it now
  holds 3.8 MB. Building the tree again costs about 0.4 ms per 1,000 records. A request's JSON payload, and each part
  of a `$batch`, is now written straight to UTF-8 instead of to a string that was then encoded again: a batch of 100
  creates allocates 1.17 MB instead of 1.34 MB. The bodies sent are unchanged, and a request still reaches the
  transport with its `Payload`.
- Fixed: `Set(x => ...)` rebuilt the record type's JSON metadata on every call until the process's first `SetFrom`,
  bulk, batch or deep insert write ([#327](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/327)). The
  library's serializer options are now read-only from the start, so System.Text.Json resolves each type once. Five
  `Set` calls on a 10-property model took 135 µs and allocated 146 KB; they now take about 3 µs and 7 KB. Callers need
  no change.
- Fixed: `SetFromExcept` takes `Expression<Func<T, object?>>` selectors, so excluding a nullable reference property
  (`a => a.EmailAddress`) no longer gives a CS8603 nullable warning
  ([#302](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/302)). Callers need no change.
- Fixed: a property named in an expression could be sent under a different name from the one payloads and reads use
  ([#19](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/19)). An expression holds the member the compiler
  bound to: the interface member in a method generic over an interface (`where T : IHasName`), the base declaration
  of an overridden property, or the base property hidden by a `new` one. Its name was resolved from that member, which
  carries none of the model's attributes, so `Where(x => x.Name == "a")` could send `name` while `SetFrom` wrote
  `fullname`. `$select`, `$filter`, `$orderby`, navigation paths, query functions, `Set(x => ...)`, `SetFromExcept`,
  alternate keys, bulk keys, annotation and association keys and FetchXML now use the record type's own property, as
  `SetFrom`, `SelectAll()` and reads do. **A query that relied on the old name now sends the mapped column.**
- Changed: reading an empty column into a non-nullable value-type property still fails, but with an error you can act
  on ([#21](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/21)). Dataverse returns an empty column as
  `null`, and System.Text.Json's "The JSON value could not be converted to System.Int32" did not say which model
  property was wrong. On a type mapped to a table, the `JsonException` now names the property and the column and says
  to make the property nullable: *Account.Employees is int, but Dataverse returned null for 'numberofemployees', which
  it does for an empty column. Make the property int? to read an empty value.* The read is not changed to use a
  default such as `0`, because `SetFrom` would write it back over the empty column. A `[JsonConverter]` on the
  property that handles `null` is still used, and a property with `[JsonNumberHandling]` keeps System.Text.Json's
  message. Docs: model a lookup that can be empty, like any optional column, as nullable (`Guid?`).
- Fixed: a polymorphic lookup that is not sent failed the write when it held a reference that cannot be written
  ([#22](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/22)): one to a table that is not among its
  `[DataverseLookupTarget]`s, such as a team owner on a model that lists only users, or one read without the
  `lookuplogicalname` annotation. `SetFrom(record).UpdateAsync()` threw for a lookup marked `[DataverseReadOnly]`, and
  `SetFromExcept` and `SetFrom(record, exclude)` threw for an excluded one, although neither is written. Such a lookup is
  now left out like any other read-only or excluded property, in `SetFrom`, batches, bulk operations and deep inserts.
  A lookup that is written still throws: at `SetFrom` when no operation leaves it out, and otherwise when the operation
  that sends it is built.
- **Breaking:** a property that holds a class, or a collection of one, must hold a type mapped to a table
  ([#23](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/23)). A related record whose type had no
  `[DataverseEntity]` or `[EntitySet]` mapping was treated as a column: `SelectAll()` selected it, and
  `SetFrom`, batches and bulk operations wrote it as a nested object, which on a create is a deep insert of the related
  record. Such a model, and a property that is a dictionary, now throw `InvalidOperationException` when the type is
  first used, naming the property and the type: map the related type, or mark the property `[JsonIgnore]`. This also
  applies to typed `Expand(x => x.Navigation)` and `WithRelated`, which accepted an unmapped related type. `string`,
  `byte[]`, collections of values such as `List<int>`, and `object`, `JsonElement`, `JsonDocument` and `JsonNode` for a
  column read as raw JSON are unchanged. The schema validator reports the error as DVS003.
- Fixed: a `[JsonExtensionData]` property was mapped as a column
  ([#24](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/24)). `SelectAll()` requested it by its property
  name, and a record read and sent back with `SetFrom`, a batch or a bulk operation wrote everything it had captured:
  `@odata.etag`, formatted-value annotations and the `_x_value` of lookups the model leaves out. It is now filled on
  read but never selected or written, and `DataverseEntityMapping` reports it as `Ignored`, so the schema validator no
  longer looks for a column of its name. The `dataverse-fluent` tool leaves it alone in the same way.
- Fixed: a property read by a name a write cannot set was written by `SetFrom`, batches, bulk operations and deep
  inserts ([#25](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/25)). A lookup mapped by its value name,
  `[JsonPropertyName("_parentaccountid_value")]`, made the write fail: Dataverse rejects that name with HTTP 400. An
  annotation, such as `[JsonPropertyName("statecode@OData.Community.Display.V1.FormattedValue")]` or `@odata.etag`,
  sent a value that sets nothing. Such a property is now read, selected and filtered as before but never written, and
  `DataverseEntityMapping` reports `IsWrittenOnCreate` and `IsWrittenOnUpdate` as false for it. A write-only
  `{navigation}@odata.bind` property is still written; a lookup that should be written is mapped with
  `[DataverseLookup]`.
- Fixed: a type created through its constructor with a polymorphic lookup among the parameters, such as a positional
  record `record Opportunity(string? Name, [property: DataverseLookup("customerid")] ... DataverseReference?
  CustomerId)`, could be written but not read ([#26](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/26)):
  every read threw System.Text.Json's "Each parameter in the deserialization constructor ... must bind to an object
  property". It is now read; the lookup's ID and table fill the property through its `init` accessor. A lookup set
  only by a constructor, with no `set` or `init` accessor, cannot be filled from a response and now throws an
  `InvalidOperationException` that names the property, instead of the same constructor error.
- **Breaking:** `DataverseEntityMapping` now describes exactly what the client sends
  ([#27](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/27)).
  - A field, or a property that is not public, marked `[JsonInclude]` was read and written by System.Text.Json but
    left out of the mapping, `SelectAll()` and read-only filtering. Such a model now throws
    `InvalidOperationException` when the type is first used: map the column with a public property.
  - A property without a public getter was reported as written but never was; it is now reported as not written.
  - `Set(x => x.Property, value)` throws `ArgumentException` for a property `SetFrom` never writes: `[JsonIgnore]` or
    `[JsonExtensionData]`, an annotation, a lookup mapped by its `_x_value` name (which Dataverse rejects), or a
    property without a public getter. It used to write it. `Set("name", value)` still writes any name, and `Set` still
    writes a `[DataverseReadOnly]` property.
- Fixed: an overridden polymorphic lookup that repeated its `[DataverseLookupTarget]`s was rejected with "declares the
  target 'account' more than once" ([#28](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/28)): the attribute
  is inherited, so the base property's targets and the override's were read together. The targets now come from the
  most derived declaration that lists any: an override that declares targets replaces the overridden list, so it can
  narrow it, and one that declares none keeps it. The `dataverse-fluent fix` command no longer adds a target to an
  override that keeps the overridden targets, which would replace them; it asks for the target on the overridden
  property instead.
- Fixed: a model with C# `required` members could not be read with a `Select` that left one out
  ([#29](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/29)): System.Text.Json failed the read with "missing
  required properties", while a `required DataverseReference` was not enforced at all. On a type mapped to a table,
  `required` now constrains only the code that creates a record; a property a response leaves out reads as its default.
  `[JsonRequired]` is still enforced, now also on a polymorphic lookup, whose ID the response must then contain. Types
  that are not mapped to a table, such as action and function responses, keep `required` as System.Text.Json applies
  it.
- **Breaking:** a property with no `set` or `init` accessor is no longer a column
  ([#30](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/30)). A computed property such as `public string
  Display => First + "!";` was requested by `SelectAll()` (`$select=...,display`) and written by `SetFrom`, batches and
  bulk operations, though no response can fill it. It is now ignored, and `Set` on it throws `ArgumentException`. It is
  still a column when a mapping attribute (`[DataverseColumn]`, `[JsonPropertyName]`, `[DataverseLookup]`,
  `[JsonInclude]`) names it, or when the constructor System.Text.Json creates the type with takes it, as
  in an immutable class. The `dataverse-fluent scaffold` command no longer lists such a property as left for `validate`.
- Fixed: `SetFrom`, batches, bulk operations and deep inserts wrote the default of an unset `Guid` or date, which
  Dataverse rejects ([#31](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/31)). A new record whose
  non-nullable `Guid` key was not set or marked read-only failed to create with 400 "Expected non-empty Guid."
  (0x80040203), and an unset `DateTime`, `DateTimeOffset` or `DateOnly` (0001-01-01) failed with 400 "less than
  minimum value supported by CrmDateTime" (0x80040239; both checked 2026-12-01). These defaults are now treated as unset
  and left out, as an unset lookup is; an explicit `Set` still sends them. Other defaults, `false` and `0`, are still
  written: Dataverse stores them, so an unset `bool`, number or enum replaces the column's value on update. Model a
  column that can be empty as nullable.
- Changed: reading a date and time into a `DateOnly` property fails with an error that names the property and the
  column ([#32](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/32)), instead of System.Text.Json's "could not
  be converted to System.Nullable`1[System.DateOnly]". A `DateOnly` maps a column with the Date Only behaviour, which
  Dataverse returns as a bare date. Any other date column, including a User Local column with the Date Only format, is
  a date and time (checked 2026-12-01): a date picked in the Dataverse UI is midnight in the user's time zone, so its
  UTC date can be the day before, and the read would have to guess. Map such a column as `DateTime?`, or give the
  property a `[JsonConverter]` that chooses the date, as Entity Framework requires a value converter for a type that
  does not match its column. Checked at the same time: a date and time written without an offset is read as UTC by
  Dataverse, as the library writes one in a filter.
- Added: multi-select choice columns ([#33](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/33)). On a type
  mapped to a table, a property that is a list of an enum or an integer type (`List<Colour>`, `int[]`,
  `IReadOnlyList<int>`, ...) maps a multi-select column: the Web API's text, `"100000000,100000001"`, is read into the
  list and written from it by `SetFrom`, `Set`, batches and bulk operations. An empty list is written as `null`, which
  clears the column (Dataverse rejects `""`). In filters, `x.Colours.Contains(value)` is sent as `ContainValues` and
  `!x.Colours.Contains(value)` as `DoesNotContainValues` (FetchXML: `contain-values`, `not-contain-values`), because
  Dataverse rejects `not` around a query function; comparing the column with a value throws `NotSupportedException`.
  Checked 2026-12-01: Dataverse indexes the values for these filters after a write, so a filter can miss a record for a
  few seconds after it is written.
- Fixed: a FetchXML filter comparing two columns sent the second column's name as a value
  ([#46](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/46)). `AddFilter(a => a.Name == a.Phone)` sent
  `value="telephone1"`, which matched records whose name is the text "telephone1"; on a number column Dataverse
  rejected it. It now sends `valueof="telephone1"`, which compares the two columns and returns the same records as the
  OData filter (checked 2026-12-01 for `==`, `!=`, `>`, `>=`, `<` and `<=`; a record where either column is empty
  matches none of them). A column as the text of `Contains`, `StartsWith` or `EndsWith` (`a.Name.Contains(a.Other)`)
  now throws `NotSupportedException` in both OData and FetchXML filters: FetchXML matched the column's name as text,
  and Dataverse rejects the OData form.
- Fixed: a nullable boolean column cast to `bool` and used as the condition returned every record
  ([#47](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/47)). `Where(x => (bool)x.CreditOnHold)` sent the
  bare column (`$filter=creditonhold`, or the attribute name as text in FetchXML), which Dataverse accepts and ignores,
  and in FetchXML `!(bool)x.CreditOnHold` also lost its negation. A cast column is now compared with `true`, as
  `x.CreditOnHold.Value` already was.
- Fixed: a condition that does not depend on the record, such as a captured flag, was sent as a constant, which
  Dataverse ignores ([#48](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/48)). Checked 2026-12-01:
  `$filter=true or name eq 'a'` and `$filter=false and name eq 'a'` both filter by the name alone, `$filter=false`
  returns every record, and the FetchXML forms behave the same way. So `Where(x => includeAll || x.Age > 1)` filtered
  by age when `includeAll` was true, and `Where(x => enabled && x.Age > 1)` returned records when `enabled` was false.
  Constant conditions are now folded before translation, in OData and FetchXML filters: `true && X` and `false || X`
  send `X`, and a filter that is always true sends no filter, so `Where(x => name == null || x.Name == name)` works as
  an optional filter. **A filter that is always false now throws `NotSupportedException`**, because Dataverse has no
  constant condition to express it; skip the query when the condition does not hold.
- Fixed: a write through an alternate key could report the key's value as the record's ID
  ([#49](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/49)). Dataverse identifies a record upserted through
  an alternate key by that key (`accounts(new_externalid='...')`), and the ID was read as the first GUID in it. When
  the key's text was a GUID, or the key held a lookup, `UpsertAsync(...).Id`, `DataverseResponse.EntityId` and a batch
  result's `EntityId` returned that value, which is not the record's ID (checked 2026-12-01, for an upsert that
  creates and one that updates). The ID is now read only from `accounts(<id>)` or from the one unquoted GUID among
  named keys that is not a lookup (the elastic-table form, `accounts(accountid=<id>,partitionid='p1')`, including a
  partition ID that holds parentheses or commas); otherwise it is `null`, as it already was for other key values.
  **Code that used the returned `Id` after an upsert by a GUID-valued key now gets `null`**; request
  `ReturnRepresentation()` to learn the ID.
- Fixed: a FetchXML filter comparing a condition with `true` or `false` was not valid XML
  ([#50](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/50)). `AddFilter(x => x.Name.Contains("a") == false)`,
  `x.Employees.HasValue == false` and `(x.Age > 5) == true` nested the condition inside an attribute name
  (`attribute="<condition ... />"`), which failed with an `XmlException` when the query ran. A condition compared with
  a constant, or with a captured flag, is now the condition or its negation in both OData and FetchXML filters:
  `x.Name.Contains("a") == false` is sent as `!x.Name.Contains("a")`. A FetchXML filter that compares two conditions
  with each other (`(x.A > 1) == (x.B > 2)`) has no translation and now throws `NotSupportedException`.
- Fixed: `Contains`, `StartsWith` and `EndsWith` with a `char` did not escape wildcards
  ([#51](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/51)). `Where(x => x.Name.Contains('%'))` matched
  every record and `StartsWith('_')` every record with a name, in OData and FetchXML filters, because only a `string`
  was escaped. A `char` is now escaped like a string and matches literally. Null text
  (`x.Name.Contains(value)` with `value` null) was sent as `contains(name, null)`, and in FetchXML as the text "null",
  which matched names containing "null"; it now throws `ArgumentNullException`, as `string.Contains` does.
- Fixed: a FetchXML filter on a list that holds `null` sent the text "null"
  ([#52](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/52)). `AddFilter(x => names.Contains(x.Name))` with
  a `null` in `names` sent `<value>null</value>`, which matches a record whose name is the text "null". It now throws
  `NotSupportedException`, as the same filter in `Where` already did; test the column for `null` separately.
- Fixed: a line break or a tab in a FetchXML filter value was sent as a space
  ([#54](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/54)). `AddFilter(x => x.Name == "line\nbreak")`
  wrote the character as it is inside `value="..."`, and an XML parser, including the one the query passes through
  before it is sent, turns that into a space, so the filter looked for "line break" and found nothing. A carriage
  return inside a list (`names.Contains(x.Name)`) was lost the same way. Tabs, line feeds and carriage returns are now
  written as character references, by the filter translator and when the query is serialized, which also covers a raw
  FetchXML query that holds them as references. Checked 2026-12-01: `"line\nbreak"` and `"cr\r\nlf"` now match through
  FetchXML as they do through OData.
- Fixed: a local `DateTime` in a list filter matched nothing
  ([#53](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/53)). In `Where(x => dates.Contains(x.CreatedOn))`
  and `DataverseFunctions.In`, a date was written in the general format with no time zone (`"11/18/2026 12:00:00"`),
  so a `DateTimeKind.Local` value was sent as local time, where `x.CreatedOn == date` and the FetchXML filter send
  UTC. Dates in a list are now written as in a comparison (`"2026-11-18T20:00:00Z"`, and `"2026-11-18"` for a
  `DateOnly`), and booleans as `"true"` and `"false"`. Checked 2026-12-01: Dataverse accepted the old text for a UTC
  date, a `DateOnly` and a boolean, so only local dates returned the wrong records.
- Fixed: a filter evaluated the guarded side of `&&` and `||`
  ([#57](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/57)). The parts of a filter that do not depend on the
  record are computed before it is translated, and the right side was computed even when the left side had decided the
  result, so `Where(x => criteria == null || x.Name == criteria.Name)` threw when `criteria` was null. The right side
  is now computed only when it is needed, as in C#, and `condition ? a : b` with a condition that does not depend on
  the record is translated as the branch it selects. **Changed:** when a value cannot be computed, the filter throws
  `InvalidOperationException` naming the expression, with the cause as its inner exception. Before, a null reference
  surfaced as `TargetException` ("Non-static method requires a target"), an exception in a property getter as
  `TargetInvocationException`, and a cast of an empty nullable as `ArgumentException`, while a method's own exception
  was thrown as it was. `nullable.HasValue` on an empty captured nullable is now `false` instead of an error.
- Fixed: `Where(x => !list.Contains(x.Column))` always failed
  ([#59](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/59)). It was sent as `not (Microsoft.Dynamics.CRM.In(...))`,
  and Dataverse rejects `not` around a query function ("Not operator along with the Custom Named Condition operators
  is not allowed", checked 2026-12-01). A negated query function is now sent as its opposite: `!list.Contains(x.Column)`
  and `!DataverseFunctions.In(...)` as `NotIn`, and likewise `EqualUserId`/`NotEqualUserId`,
  `EqualBusinessId`/`NotEqualBusinessId`, `Under`/`NotUnder` and `ContainValues`/`DoesNotContainValues`. A negation
  that covers more than the function is moved in to it (`!(a && list.Contains(x.Column))` is sent as
  `not (a) or NotIn(...)`), and a negated function with no opposite, such as `!DataverseFunctions.LastXDays(...)`,
  throws `NotSupportedException`. The same check recorded how an empty column behaves under negation, which OData and
  FetchXML filters agree on: `!=`, `!(x == value)`, `!x.Name.Contains(...)` and `!list.Contains(...)` match a record
  whose column is empty, as in C#; `!(x.Column > value)` and the other negated ordering comparisons do not, where C#
  would.
- Fixed: a filter on a `char` property compared the column with a number
  ([#55](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/55)). C# compares characters as numbers, so
  `Where(x => x.Grade == 'A')` was sent as `grade eq 65` (FetchXML `value="65"`). It is now sent as `grade eq 'A'`,
  in OData and FetchXML filters, for `char` and `char?` properties.
- Changed: a filter that casts a column to a narrower numeric type now throws `NotSupportedException`
  ([#56](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/56)). The cast was dropped, so
  `Where(x => (int)x.Revenue == 5)` was sent as `revenue eq 5`, which does not match 5.7 as the C# does. A conversion
  that keeps the value (`int` to `long` or `decimal`, to a nullable, between an enum and its number) is still looked
  through, and a cast of a value rather than a column is still computed before the filter is sent.
- Fixed: `>=` and `<` against a date and time with a fraction of a second were off by up to a second
  ([#60](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/60)). Dataverse keeps these columns to the second
  and drops the fraction of a value it is given (checked 2026-12-01), so for a record created at 12:00:01,
  `Where(x => x.CreatedOn >= t)` with `t` at 12:00:01.5 returned it and `x.CreatedOn < t` did not, the reverse of the
  C#. For those two operators the value is now rounded up to the next second, in OData and FetchXML filters. `==`,
  `>` and `<=` already agreed with C# and still drop the fraction; a value with no fraction is unchanged.
- Changed: filter and key inputs that were sent on unchecked now fail before the request, with an error that says why
  ([#58](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/58)):
  - `x.Tags.Contains(value)` on a list property that is not a multi-select column, or any `Contains` whose list is
    read from the record, throws `NotSupportedException` instead of `InvalidOperationException: unbound variable: x`.
  - A `DataverseFunctions` call can name its column by logical name, for a column that is not on the model:
    `DataverseFunctions.EqualUserId("ownerid")`. It was sent as `PropertyName=''ownerid''`. Any other value in place
    of the column throws `NotSupportedException`.
  - `DataverseFunctions.In`, `NotIn`, `ContainValues` and `DoesNotContainValues` throw `ArgumentException` when given
    no values, and `NotSupportedException` for a `null` value, as `list.Contains` does. They sent `PropertyValues=[]`
    and `""`.
  - `Contains`, `StartsWith` and `EndsWith` with a comparison accept only the ones that ignore case
    (`StringComparison.OrdinalIgnoreCase`, ...), because Dataverse matches text without regard to case. A
    case-sensitive comparison, which was dropped, throws `NotSupportedException`.
  - `x.Column > value`, `>=`, `<` or `<=` with a `null` value throws `NotSupportedException` in an OData filter, as
    it already did in FetchXML. It was sent as `column gt null`.
  - The error for an empty list in `list.Contains(x.Column)` says what to do: skip the query.
  - `double.NaN` and the infinities throw `NotSupportedException` in filters and alternate keys. They were written as
    `NaN` and `Infinity`.
  - An alternate key value of a type a key cannot hold (`byte[]`, `TimeSpan`, `TimeOnly`, an arbitrary object) throws
    `ArgumentException` when the key is set. It was written with `ToString()`, such as `'System.Byte[]'`.
- Fixed: the options of `WithOptions` were left out of the operations of a batch when another transport wrapped the
  client they were set on ([#75](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/75)), as in
  `new DataverseClient(new AuditingTransport(client.WithOptions(...).Transport))`. The headers were sent on the
  `$batch` request only, where Dataverse does not apply them to the operations, so a batch ran without the
  impersonation or bypass that every other request had. A query or key the client sends inside `$batch` itself (a URL
  over 28,000 characters, or a key containing `&`, `?` or `+`) lost them the same way, and a second `WithOptions` on
  the wrapping client kept only its own options. The headers are now written into every operation wherever the
  options sit among the transports. A transport of your own only has to pass a request's `Content` on unchanged.
- Changed: an impersonation header a request sets itself replaces the impersonation from `WithOptions`, whichever of
  `CallerObjectId` and `MSCRMCallerID` names it. Both headers were sent when the request used the other one.
- Fixed: a read the client sends inside `$batch` was not retried on a transient failure
  ([#76](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/76)). A query whose URL is over 28,000 characters,
  and a retrieve by a key containing `&`, `?` or `+`, travel as a GET inside `POST $batch`, and a POST is retried only
  on HTTP 429 or when the connection could not be established. Such a read failed on the first 503 or timeout, where
  the same read with a shorter URL was retried. A `$batch` that holds only GET operations is now retried like a GET.
  This includes a batch you build yourself from `AddRetrieve` and `AddGet` alone. A batch with any write is still
  never sent twice.
- Fixed: a `Prefer` value set with `WithOptions(o => o.Headers["Prefer"] = ...)` was dropped from every request whose
  builder sends `Prefer` itself ([#77](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/77)). With
  `odata.include-annotations="*"` in the options, `GetListAsync()` returned annotations and `GetAllAsync()`, which
  sends a page size, did not. `Prefer` is a list of preferences, so the two values are now joined:
  `odata.include-annotations="*",odata.maxpagesize=10`. A preference the request names replaces the same one from the
  options, and `odata.include-annotations` lists are united. The same applies to the operations of a batch.
- Changed: `WithOptions` rejects a header in `DataverseRequestOptions.Headers` that cannot be sent with every request
  ([#78](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/78)). `Headers["Content-Type"]` was accepted, and
  every request then failed with `'Content-Type' is not a valid request header`, while each operation of a batch got
  two `Content-Type` lines. `WithOptions` now throws `ArgumentException`, with what to use instead, for
  `Authorization`, `Accept`, `If-Match`, `If-None-Match`, `Content-ID`, any content header (`Content-Type`,
  `Content-Length`, `Expires`, ...) and the connection headers (`Host`, `Connection`, `Transfer-Encoding`, ...).
  Header values, including `SolutionUniqueName`, must now be printable ASCII; a tab is allowed. .NET refuses a request
  header that is not ASCII when it sends the request, so such a value failed on every request instead.
- Fixed: a rooted URL that already holds the API path, such as the next link `/api/data/v9.2/accounts?$skiptoken=...`,
  got the API path twice when the client sent it inside `$batch`
  ([#79](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/79)): `.../api/data/v9.2/api/data/v9.2/accounts`,
  which failed with a 404. This happened for a next link over 28,000 characters, and for a rooted URL given to
  `BatchBuilder.Add` or `AddGet`. A direct request, a `$batch` operation and the length check now resolve a URL the
  same way. As a result, an absolute next link on another host is now measured and checked like any other: the
  transport always sent it to the configured host, but a long one skipped `$batch` and failed, and one over the
  batched limit was sent instead of failing before the request. A custom transport whose `BaseUrl` ends in `/` no
  longer produces `//` in a batch operation.
- Changed: smaller client and request option defects
  ([#83](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/83)):
  - `DataverseRequestOptions.Headers` rejects a header that a property sends, such as `CallerObjectId`, whether or
    not the property is set. Only a header whose property was also set was rejected, so `CallerSystemUserId` together
    with `Headers["CallerObjectId"] = "not-a-guid"` sent both impersonation headers, one of them unvalidated.
  - `DataverseClientOptions.BaseUrl` (and the `baseUrl` of every constructor and DI registration) must include the
    Web API path and have no query string or fragment. `https://org.crm.dynamics.com` was accepted, and every request
    then failed with an HTML 404. **A base URL without a path now fails when the client is created**, with a message
    that shows the URL to use.
  - A request the client sends inside `$batch` on its own (a long URL, or a key containing `&`, `?` or `+`) now
    returns the operation's response headers, such as `ETag`, `Preference-Applied` and the request ID, and its own
    `Content-Type`. Only the record's URL was kept, and the content type was always `application/json`, even for a
    `$count`.
  - An unknown `BypassBusinessLogic` value throws `ArgumentException` whose message names `BypassBusinessLogic` and
    the value. It was an `ArgumentOutOfRangeException` for a parameter named `bypass`, which is not a name you wrote.
- **Breaking:** `Action<TRequest>(name)`, `Action(name)`, `Bulk<T>()` and both `WithOptions` overloads are members of
  `IDataverseClient` and `DataverseClient`, and `DataverseClientExtensions` is removed
  ([#80](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/80)). As extension methods they went straight to
  `client.Transport`, so a class that implements `IDataverseClient` by wrapping another client, to record or restrict
  what it does, was bypassed for exactly these calls, and `WithOptions` always returned a plain `DataverseClient`.
  - Calling code does not change: `client.Bulk<Account>()` and `client.WithOptions(...)` compile as before. Code
    compiled against 1.x must be recompiled.
  - A class that implements `IDataverseClient` must add `Action<TRequest>`, `Action` and `Bulk<T>`, usually by
    forwarding them. `WithOptions` has a default implementation, which returns a `DataverseClient` over your `Transport`
    as before; implement `WithOptions(DataverseRequestOptions)` to return your wrapper around the result instead.
  - `WithOptions` on a client whose `Transport` is `null`, such as a mock of the interface, throws
    `InvalidOperationException` saying to fake `IDataverseTransport` instead. It returned a client that failed with
    `NullReferenceException` on its first request.
- **Breaking:** a `WithOptions` call on a client returned by `WithOptions` can now turn an option off
  ([#81](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/81)). It could only add or replace, so a client that
  impersonated a user, or bypassed flows, could not derive one that did not.
  - The delegate of `WithOptions(o => ...)` receives a copy of the client's current options, so
    `asUser.WithOptions(o => o.CallerObjectId = null)` stops impersonating and
    `loader.WithOptions(o => o.BypassPowerAutomateFlows = false)` lets flows run. Calls that only add an option, such
    as `importer.WithOptions(o => o.CallerObjectId = id)`, behave as before.
  - **`WithOptions(DataverseRequestOptions)` now sends exactly the options passed**, replacing the client's current
    ones. It used to add to them, so `asUser.WithOptions(new DataverseRequestOptions { DetectDuplicates = true })`
    kept impersonating and now does not. Use the delegate overload to add to the current options.
  - Setting `CallerObjectId` clears `CallerSystemUserId`, and the reverse, since a request acts for one user. Setting
    both in one call no longer throws `ArgumentException`; the later one is used.
  - Options set beneath a transport of your own cannot be seen, so they cannot be turned off from above it.
- Added: `IDataverseTransport.Logger`, the logger the builders write their own warnings to
  ([#82](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/82)). A transport of your own that wraps another,
  such as an auditing decorator, can now forward it (`public ILogger Logger => inner.Logger;`). The builders found the
  logger through an internal interface, so a client over a decorator logged nothing, and the warning that
  `GetListAsync` returned one page while Dataverse has more rows was lost. The property has a default implementation
  that writes nothing, so an existing transport compiles unchanged. `DataverseHttpTransport.Logger` returns the logger
  it was created with.
- Fixed: a query whose URL was just under the 64,000-character limit could return its first page and then throw
  `InvalidOperationException` ([#85](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/85)). The link to a next
  page is longer than the query: Dataverse adds the first and last values of the page's ordering columns, which adds
  320 characters to an OData query ordered by the primary key, and 279 to a FetchXML query. Dataverse accepts up to
  65,219 characters inside `$batch` (measured live), so a next page, from `GetAllAsync`, `StreamAsync`,
  `GetNextPageAsync` or FetchXML paging, may now be up to 65,000. A query's own URL is still held to 64,000, so a
  query that is too long fails before any row is returned. A next page that is still too long, which ordering by a
  long text column can cause (a 155-character name added about 3,500), throws with a message saying so.
- **Breaking:** `Batch().Add(request)` throws `ArgumentException` when the request sets `CallerObjectId` or
  `MSCRMCallerID` itself ([#86](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/86)). A live check showed
  that Dataverse ignores impersonation in an operation inside `$batch`, even naming a user that does not exist, and
  applies the impersonation on the `$batch` request to every operation. Such an operation ran as the batch's user, or
  as the calling user, not as the one it named. Send it on its own, or in a batch from a client that impersonates its
  user. The same check showed that `DetectDuplicates` and `SolutionUniqueName` apply only when written in an operation,
  and are ignored on the `$batch` request. `WithOptions` sends its headers in both places, so batches from it were
  already right; the documentation, which said no header on the `$batch` request applies to its operations, is
  corrected.
- Fixed: `Delta<T>().ExecuteAsync()` returned only the first page of a change set
  ([#101](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/101)). Dataverse returns the delta token only with
  the last page, so on a table with more rows than a page (5,000) the result had no token and a `NextLink` that nothing
  followed. A polling loop that kept `results.DeltaToken`, as the documentation showed, kept `null`, ran a fresh initial
  query on every poll, and never read past the first 5,000 rows or started tracking changes. `ExecuteAsync()` now reads
  every page and returns the whole change set with its token; `NextLink` on its result is always `null`. **An initial
  query on a large table now holds every row in memory**: use `StreamAsync()` to process it a page at a time. The
  streaming example also saved the token of every page, overwriting a stored token with `null` until the last page; it
  now keeps only the last page's token.
- **Breaking:** `FetchBuilder<T>.AddFilter` no longer takes a `filterOperator`
  ([#102](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/102)). The operator was kept in one place and
  applied to every filter, the last call's winning, so `AddFilter(a, "or").AddFilter(b)` sent `a and b` and returned
  the wrong rows; any other text, such as `"xor"`, was written into the query as it was. Separate `AddFilter` calls are
  now always combined with `and`, as `Where` is in every other builder. Write `||` inside one predicate for `or`:
  `AddFilter(a => a.StateCode == 0 || a.StateCode == 1)`.
- **Breaking:** `QueryBuilder<T>.GetNextPageAsync(string nextLink)` is removed, and the next page keeps the formatted
  values of the first ([#103](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/103)). A next link carries the
  query but none of its preferences. The string overload sent only the preferences of the builder it was called on, so
  on a new builder it sent no page size, and Dataverse returned 5,000 rows instead of the page size of the first page.
  `GetNextPageAsync(PagedResult<T>)` kept the page size on the page but not formatted values, which a new builder then
  left out. `PagedResult<T>` now has `IncludesFormattedValues`, and the next page is requested with the page size and
  formatted values of the page before it. To continue a query from a link kept elsewhere, as a web request might, build
  the page from its parts: `new PagedResult<T>([], nextLink, null, pageSize, includesFormattedValues)`.
- **Breaking:** a lambda that selects, sorts, groups or aggregates by a property that is not a column throws
  `ArgumentException` ([#104](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/104)). A navigation property, a
  computed property (no `set` or `init` and no mapping), a `[JsonIgnore]` or `[JsonExtensionData]` property, and a
  property that reads an annotation were sent as columns: `Select(a => new { a.Name, a.Contacts })` sent
  `$select=name,contact_customer_accounts`, and `Select(a => a.CreatedOnFormatted)` sent
  `$select=createdon@OData.Community.Display.V1.FormattedValue`, neither of which names a column. `SelectAll()` already
  left them out (#24, #30); the lambdas now agree with it. This covers `Select` and `OrderBy` on queries and expands,
  `Select` on a retrieve, `ReturnRepresentation(selector)`, `GroupBy` and the aggregates, and `FetchBuilder`'s
  `AddAttribute`, `AddAttributes` and `AddOrder`. The message names the property and what to do instead: for a
  navigation property, `Expand`; for a formatted value, select the column it formats and call
  `IncludeFormattedValues()`. A get-only property mapped with `[DataverseColumn]` is still a column.
- **Breaking:** repeated `Select`, `OrderBy` and `Expand` calls follow one rule in every read builder
  ([#105](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/105)). They used to combine in some builders and
  replace in others, so moving a chain from a query to a retrieve lost columns, and a second `OrderBy` inside an expand
  dropped the first sort key.
  - Each call now adds to what earlier calls set, and a name given twice is sent once. **`Select` and `SelectAll()` on a
    retrieve now add to the selection instead of replacing it**, and `Select()` with no arguments no longer clears it.
    `OrderBy` inside an expand adds sort keys instead of replacing them. A query no longer sends `$select=name,name`.
  - `OrderBy` on a column already sorted in the other direction throws `ArgumentException`: the first key decides the
    order, so the second could never take effect. `FetchBuilder.AddOrder` follows the same rule.
  - Expanding a navigation property that is already expanded throws `ArgumentException`, whether either call is typed,
    named or a raw string. Its options cannot be merged, and Dataverse would receive the navigation property twice. Put
    all of a navigation property's options in one `Expand` call.
- **Breaking:** `GetListWithCountAsync()` always requests the count, and returns it as `long` rather than `long?`
  ([#106](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/106)). It sent `$count=true` only after `Count()`,
  and otherwise returned the rows with a `null` total, the README's own example included. It now throws
  `InvalidOperationException` if Dataverse leaves the count out, as `CountAsync()` does. `Count()` is no longer needed
  with it; it still requests the count for `GetPagedAsync()`, as `PagedResult<T>.TotalCount`. Code that read the total
  as nullable, with `.Value`, `.HasValue` or `?? 0`, no longer compiles: use the total directly.
- **Breaking:** delta query fixes ([#107](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/107)).
  - `DeltaResults<T>.DeltaToken` is renamed `DeltaLink`, and `Since(string deltaToken)` takes `deltaLink`. The value has
    always been the whole `@odata.deltaLink` URL, not a token, and `Since` sent it as the request URL: a caller who kept
    only the `$deltatoken` value sent `GET {base}/{token}` and got a 404. `Since` now throws `ArgumentException` for a
    value without a `$deltatoken`, saying to pass the whole link.
  - `Select` together with `Since` throws `InvalidOperationException`, in either order. The delta link keeps the columns
    of the query that returned it, so the `Select` was silently ignored. Choose the columns on the initial query.
  - `DeltaBuilder` gains a lambda `Select(x => new { x.Name, x.Revenue })`, as every other read builder has.
  - A `Prefer` header given to `WithHeaders` under any casing, such as `prefer`, is combined with the builder's own
    preferences. It was dropped: the header names were compared with their case.
  - `StreamAsync(pageSize)` throws `ArgumentOutOfRangeException` for a page size above 5,000, as `QueryBuilder` does,
    instead of using 5,000.
  - The documentation said an expired delta link returns HTTP 410 Gone, which has not been verified; an invalid one
    returns a 4xx. It now says to restart on any 4xx from a `Since` query. The XML documentation of `DeltaLink`,
    `NextLink` and `EntityReference.Removed`, which described other members, is corrected.
- **Breaking:** `AggregateBuilder` fixes ([#108](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/108)).
  - An alias must be an OData identifier: a letter or underscore, then letters, digits or underscores, at most 128
    characters. It was only checked for whitespace and written into `$apply` as it was, so `Count("n,name with max as
    x")` added a third aggregate. An alias used twice, or one that is also a grouped column, throws too: a result row
    would have two values under one name.
  - `GetListAsync` follows `@odata.nextLink` and returns every row. It returned the first page and dropped the link.
    Whether Dataverse pages `$apply` results is not yet verified; a contract test records it.
  - A row that cannot be read into the result type, most often a `null` aggregate read into a non-nullable property,
    throws a `JsonException` that names the type and says to make the property nullable, instead of System.Text.Json's
    bare message. The documentation says to give result properties nullable types.
  - The error for grouping or aggregating by a lookup suggested "a raw $apply", which `AggregateBuilder` cannot send. It
    now recommends a FetchXML aggregate, and says that grouping by a column of the related record has to be sent through
    `client.Transport`.
  - The first integration tests for aggregates: each aggregate and a group-by over seeded accounts, and an aggregate
    over no rows. Contract tests record what Dataverse does with a lookup in `$apply`, many groups, and an empty set.
- Changed: `StreamAsync` on `QueryBuilder` and `DeltaBuilder` consumes the builder, checks its page size and builds the
  request when it is called, not when the stream is first read
  ([#109](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/109)). It was an async iterator, so none of that ran
  until the first row was read: in between, the builder could be changed, which changed the request, or run again, and
  an out-of-range page size threw far from the call. `FetchBuilder.StreamAsync` already worked this way. A token passed
  with `WithCancellation` is still honoured.
- Fixed: reads that returned fewer rows than exist without saying so
  ([#110](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/110)). Each was checked against Dataverse first;
  contract tests now pin what it does.
  - A FetchXML aggregate was read as one request, so one with more than 5,000 groups returned the first 5,000 and dropped
    the rest. Dataverse pages it with `morerecords`, and page 2 by number returns the rest (7,552 groups as 5,000 and
    2,552, all distinct). Aggregates are now paged by page number, without the paging cookie, which holds no position
    for an aggregate.
  - An expanded collection holds at most 5,000 related rows per record in a query; in a retrieve, at most 5,000 or the
    page size asked for. Rows left out are behind a `{navigation}@odata.nextLink` the model cannot hold, so the
    collection looked complete. The client now logs a warning when this happens: in a retrieve, whenever the link is
    there (Dataverse adds it only when rows were left out); in a query, when a record holds 5,000 related rows and the
    link (Dataverse adds the link to every record of a query). A query or retrieve with an expand now reads the response
    as a JSON document to check it.
  - Not a defect: `Top` above 5,000 with `GetPagedAsync` and `GetNextPageAsync`. The next link keeps `$top`, so the last
    page holds only the rest. A FetchXML `top` above 5,000 is refused by Dataverse, so a `top` query is one page.
  - The documentation said an aggregate over no rows is `null`. Dataverse leaves it out of the row: a nullable property
    reads `null`, a non-nullable one `0`, even for a `max`.
- Smaller read fixes ([#111](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/111)), each checked against
  Dataverse and pinned by a contract test:
  - **Breaking:** `FetchBuilder.Top` and `Page` throw `InvalidOperationException` when both are set, in either order.
    Dataverse refuses the pair ("The top attribute can't be specified with paging attribute page"), so the request
    failed. `Top` throws `ArgumentOutOfRangeException` above 5,000, which Dataverse refuses too.
  - `CountAsync` with a filter reads only `@odata.count`. Dataverse returns one row with it (`$top=0` is refused), and the
    row was read into the model, so a row that did not fit it, such as a `null` in a non-nullable property, failed the
    count. A `Select` on the query now limits the row's columns.
  - A FetchXML paging cookie that Dataverse hands back twice throws, as a repeated next link does, instead of paging
    forever.
  - A terminal call rejected for its input no longer uses up the builder, so it can be corrected and run: `Top` with
    `PageSize`, a page size out of range, an aggregation with nothing to aggregate, or a retrieve with no ID or key. A
    request that fails still uses it up.
  - Not defects, now documented: `AddAllAttributes()` includes any attribute added before or after it, so their order
    does not matter, and a FetchXML query with no attribute returns every populated column, as `<all-attributes/>` does.
- Added: `WhereAny` on `QueryBuilder`, the expand builders and `AggregateBuilder`, and `AddFilterAny` on `FetchBuilder`
  ([#116](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/116)). Each joins a run-time list of predicates with
  `or`, as one group combined with `and` against the rest of the filter, such as a list of name prefixes the user
  typed: a variable number of conditions cannot be written as one lambda. It takes a list, which can be written inline: `WhereAny([a => ..., a => ...])`. The
  predicates are combined into one before translation, so a member that is always true makes the group add no filter, one
  that is always false drops out, a group that is always false throws as `Where` does, and an empty list throws.
- Added: `AggregateBuilder<T>.GroupBy` takes a column of a related record, reached through a single-valued navigation
  property: `GroupBy(a => a.Currency!.CurrencyName)` sends `groupby((transactioncurrencyid/currencyname))`
  ([#124](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/124)). It is how to group by a lookup, which `$apply`
  cannot group by directly; the lookup error now points at it. No member is added. As checked against Dataverse: the
  value comes back named `{related table}_{column}` (`transactioncurrency_currencyname`); **records whose lookup is empty
  are left out of every group**, so counts and sums cover only records with a related record; and a path to a user
  (`createdby`, `owninguser`) fails inside Dataverse. A collection, a lookup of the related record, and a path more than
  one level deep, which Dataverse refuses, throw `ArgumentException`.
- Added: `AggregateBuilder<T>.IncludeFormattedValues()`
  ([#123](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/123)). It returns the label of a grouped choice column
  (`statecode` 0 as `Active`) and the display form of an aggregate, read with a result property named
  `column@OData.Community.Display.V1.FormattedValue`. `AggregateBuilder` gets no `OrderBy` or `Top`, as checked against
  Dataverse: it refuses `$orderby` with `$apply`, by an alias or a grouped column, and refuses `orderby()` and `top()`
  transforms; it accepts `$top`, but that limits the groups in no chosen order. The documentation gives a FetchXML
  aggregate with `top` and `<order alias="..."/>` for the top groups by a value; contract tests pin each behaviour.
- Changed: repeated `ReturnRepresentation(selector)` calls add to the columns a write returns, as `Select` does on a read
  ([#120](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/120)). A second call replaced the first, and a column
  selected twice was sent twice, so `.ReturnRepresentation(a => a.Name).ReturnRepresentation(a => a.Revenue)` returned
  only the revenue. `ReturnRepresentation()`, `ReturnRepresentation(false)` and `ReturnMinimal()` still clear the
  selection: between them and a selector call, the last call wins.
- **Breaking:** an ETag given to `WithETag` is no longer silently left out, which let a write meant to be conditional
  overwrite a concurrent change ([#135](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/135)).
  - `WithETag` throws `ArgumentException` for a null, empty or whitespace ETag. `UpdateAsync` sent `If-Match: *` for
    one, so `WithETag(read.ETag!)` with an ETag that was never read made the update unconditional.
  - `UpsertAsync` and `ToUpsertRequest` throw `InvalidOperationException` when `WithETag` was called. `Upsert` and
    `PreventUpdate` sent no `If-Match` and `PreventCreate` sent `If-Match: *`, dropping the ETag; an upsert creates the
    record when the version does not match, so it cannot carry the condition.
  - **Removed** `UpsertConflictResolution.PreventCreate` and `UpsertConflictResolution.IfUnmodifiedSince`. They sent
    exactly what `UpdateAsync()` and `WithETag(etag).UpdateAsync()` send, with the same read-only filtering. Replace
    `UpsertAsync(PreventCreate)` with `UpdateAsync()`, and `WithETag(etag).UpsertAsync(IfUnmodifiedSince)` with
    `WithETag(etag).UpdateAsync()`; likewise `ToUpsertRequest` with `ToUpdateRequest`. `UpdateAsync` returns the
    record (with `ReturnRepresentation()`) rather than a `DataverseUpsertResult<T>`. `PreventUpdate` keeps its value.
  - The documentation of `UpsertConflictResolution` described the opposite headers: `Upsert` sends no conditional
    header, not `If-Match: *`.
- Fixed: a terminal call that failed validation, and so sent nothing, consumed the builder
  ([#137](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/137)). Correcting the mistake on the same builder,
  such as `update.WithId(id)` after `UpdateAsync()` threw for a missing ID, then failed with "has already been
  executed". The builder is now marked used only when the request is ready to send or return. This applies to the
  terminals of `Entity<T>()` (create, update, upsert, delete, retrieve and their `To...Request` forms), `Associate()`
  and `Annotation()`. A builder that was used still reports that first, before any validation. A failed call also
  leaves the payload as it was: the properties `SetFrom` copied that are read-only for an operation are left out of that
  operation's request, not removed from the builder.
  - The same applies to `Bulk<T>()` and `Function()`
    ([#155](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/155)). A bulk call given a null record, a record
    without its key, or two records with the same key can be made again on the same builder with corrected records. A
    function call whose enum parameter has no member to send can be made again once the parameter is corrected.
- **Breaking:** a deep insert no longer silently leaves out related records it is given
  ([#138](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/138)). This affects `DeepInsert(...)` and
  `BatchBuilder.AddDeepInsert`.
  - A second `WithRelated` for one collection-valued relationship replaced the first, so its records were never
    created. Calls now add up.
  - A single-valued relationship given a record twice, or one relationship given both a record and a collection, throws
    `ArgumentException`. Before, one silently replaced the other.
  - **Records held on the models' navigation properties are now created**, at any depth: `parent.Contacts`, a child's
    `Tasks`, and so on. They were left out, so there was no way to deep insert more than one level. Records given with
    `WithRelated`, or as `AddDeepInsert`'s children, add to those the parent holds. A navigation property marked
    `[DataverseReadOnly(DataverseOperation.Create)]`, or holding an empty collection, is still left out.
    `SetFrom`, batches and bulk operations still leave navigation properties out. **A record read with `$expand` and
    then deep inserted now creates copies of the related records it holds.**
  - A navigation property that both binds an existing record (its lookup is set) and holds a new one throws
    `ArgumentException`; Dataverse rejected the payload with HTTP 400. A record that holds its own parent, directly or
    further down, throws too.
  - Checked against Dataverse on 2026-12-02: records two levels down are created and linked to their own parents.
- **Breaking:** `AssociationBuilder` ties the source, the relationship and the target together, which it did not
  ([#139](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/139)).
  - A single-valued disassociate (`ViaSingleValued(...).DisassociateAsync()`) required `To(...)`, although the request,
    `DELETE {source}/{navigation}/$ref`, names no target, and it clears the lookup whichever record it holds. It now
    takes no target, and **throws `InvalidOperationException` when one is given**, since a check that does not happen
    would be implied. Remove `To(...)` from such calls. An associate, and a collection-valued disassociate, still
    require one.
  - **`Via<TSource>(x => x.Navigation)` is replaced by `Via(x => x.Navigation)`** on the stage a typed `From<TSource>`
    returns, the new `AssociationBuilder<TSource>`. The source type is inferred instead of repeated, and can no longer
    name another type's navigation property: `From<Account>(id).Via<Contact>(c => c.Tasks)` compiled and sent a
    contact's relationship on an account. Replace `.From<Account>(id).Via<Account>(a => a.Contacts)` with
    `.From<Account>(id).Via(a => a.Contacts)`. A source given by entity set name takes `Via(string)` or
    `ViaSingleValued(string)`, as before.
- **Breaking:** smaller defects in the write builders' requests are fixed
  ([#144](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/144)). Each was checked on 2026-12-02.
  - **`WithPrefer` throws `ArgumentException` for a `return=` preference**, on `Entity<T>()` and its read and write
    stages and on `DeepInsert()`. `ReturnRepresentation(a => new { a.Name }).WithPrefer("return=minimal")` sent
    `return=representation,return=minimal` and kept the `$select`. Use `ReturnRepresentation()` or `ReturnMinimal()`.
    A blank value throws too; the deep insert builder ignored one, and the others sent an empty preference.
  - An `odata.include-annotations` preference given to `WithPrefer` is merged with the annotations the library
    requests into one list. Given two, Dataverse returns only the first one's annotations, although
    `Preference-Applied` lists both. The caller's was sent first, so reading a polymorphic lookup
    (`DataverseReference`) lost its table.
  - `Annotation()` and `DeepInsert()` send their requests through the same path as the other builders, which moves a
    request into `$batch` when Dataverse would reject it directly. Their requests do not need it today.
  - `Annotation().Regarding<T>()` keeps the documented convention for a type without a mapped logical name (the
    lowercased type name, as for FetchXML and bulk operations). Its documentation now says so, and that a wrong name
    fails with HTTP 400 naming the undeclared `objectid_` property.
- **Breaking:** a value set explicitly before `SetFrom` is no longer lost
  ([#142](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/142)). `SetFrom` copied over it, and for a
  `[DataverseReadOnly]` property then left it out of the request, so `Set("createdon", x).SetFrom(account)` sent no
  `createdon` when `account` held one, and sent `x` when it did not. **`SetFrom` no longer copies over a property set
  with `Set`, `SetLookup` or `SetLookupByAlternateKey`**, whichever call comes first; before, the later call won.
  Setting one target of a polymorphic lookup also replaces another target's binding that `SetFrom` copied, so only one
  value for the column is sent. Between two `SetFrom` calls the later copy still wins.
- Fixed: a delete could not be made conditional on an ETag, although a comment in `EntityBuilder` said the
  `If-Match` set on the builder applied to it ([#141](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/141)).
  `WithETag` moves to the write stage, which has no delete, so nothing could set one. New `DeleteAsync(etag)` and
  `ToDeleteRequest(etag)` send the ETag as `If-Match`; Dataverse then deletes nothing, with 412, when the record has
  changed since it was read (checked on 2026-12-02, directly and in a batch). A null, empty or whitespace ETag throws
  `ArgumentException`. `DeleteAsync()` and `ToDeleteRequest()` are unchanged.
- **Breaking:** `Annotation()` no longer drops attachments and changes it is given, can clear a field, and holds a
  streamed file in memory once ([#140](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/140)). Each Dataverse
  behaviour below was checked on 2026-12-02.
  - `WithFile` throws `ArgumentException` for an empty or whitespace file name. Before, it accepted one and the file was
    silently not sent. A directory in the name is dropped, so `C:\docs\report.pdf` is sent as `report.pdf`; Dataverse
    stored it as `Cdocsreport.pdf`. An empty file is sent, and Dataverse keeps it with a size of 0.
  - Only what was set is sent. `WithSubject(null)` and `WithNoteText(null)` send null, which on an update clears the
    field; before, a null or empty value was left out, so neither could be cleared. `WithSubject` now takes a `string?`.
  - New `WithoutFile()` removes a note's attachment on update. It clears the content, file name and MIME type: clearing
    the content alone leaves the name. `CreateAsync` throws when it was called.
  - `UpdateAsync` sends `Regarding(...)`, which moves the note to another record; before, it was silently ignored.
    `UpdateAsync` throws `InvalidOperationException` when `ReturnRepresentation()` was requested, since it returns
    nothing, and when nothing was set; before, it sent an empty `PATCH`.
  - `CreateAsync` creates the note with the ID given to `WithId` or `Annotation(id)`; before, it was ignored.
  - **`DownloadFileAsync` returns null for a note without an attachment.** Its result is now nullable, so
    `var (name, mime, content) = await ...DownloadFileAsync()` needs a null check first. Before, it returned
    `("unknown", "application/octet-stream", [])`, which a caller could not tell from an empty file named `unknown`.
  - **Removed** `DeleteAsync(Guid)`, `RetrieveAsync(Guid)` and `DownloadFileAsync(Guid)`. They ignored the builder,
    including its single-use guard, and duplicated `Annotation(id).DeleteAsync()` and the like. Replace
    `client.Annotation().RetrieveAsync(id)` with `client.Annotation(id).RetrieveAsync()`.
  - **Removed** `WithFileAsync`, which returned `Task<AnnotationBuilder>` and broke the chain. `WithFile(name, stream)`
    now keeps the stream and reads it asynchronously when `CreateAsync` or `UpdateAsync` sends the request, from its
    current position, without disposing it. A seekable stream is read into one array of its length, rather than copied
    into a `MemoryStream` and then into an array. The stream parameter is renamed `content`, as in the byte-array
    overload.
- Fixed: associating to a record given by alternate key failed when the key held a space, `%`, `&` or `+`
  ([#136](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/136)). Each case was checked against Dataverse on
  2026-12-02.
  - `Associate()...To(key...).AssociateAsync()` writes the target's key into `@odata.id` in the body, which Dataverse
    does not URL-decode. The key was percent-encoded as if it were in the URL, so Dataverse looked for `a%20b` and
    answered "A record with the specified key values does not exist". It is now written as is, as
    `SetLookupByAlternateKey` writes a bind.
  - A target key containing `#` or `?` throws `ArgumentException` before anything is sent. Dataverse cannot find a
    record by one in `@odata.id`, encoded or not. Give the target by its ID. `DisassociateAsync` still accepts such a
    key, because it puts the key in the URL, where it works.
  - A key containing `%` followed by two hex digits, such as `a%20b`, is sent inside `$batch`. IIS rejected the
    direct request as double escaping, with an HTML 404. This applies wherever a key goes in the URL: `UsingAlternateKey`,
    `Associate().From(...)`, and the target of `DisassociateAsync`.
  - `AssociateAsync` keeps POST for a single-valued navigation property: Dataverse sets the lookup with POST as well as
    with PUT.
- Read builder gaps ([#112](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/112)), each checked against
  Dataverse and pinned by a contract test:
  - `QueryBuilder<T>.SelectAll()` and `DeltaBuilder<T>.SelectAll()` select the columns the POCO maps, as
    `EntityReadBuilder<T>.SelectAll()` does. A query without `Select` asks Dataverse for every column of the table.
  - Expands nest: the expand builders have `Expand` overloads, typed, by name and raw, to any depth, and `SelectAll()`.
  - **Breaking:** `ExpandBuilder<TParent, TRelated>` is split by what Dataverse accepts. It refuses `$orderby` and `$top`
    on a single-valued navigation property and on any nested expand ("Only $select and $filter clause can be provided
    while doing $expand on many-to-one relationship or nested one-to-many relationship"), so
    `Expand(a => a.PrimaryContact, e => e.Top(5))` compiled and then failed. `ExpandBuilder<TRelated>` has `Select`,
    `SelectAll`, `Where` and `Expand`, for a single-valued navigation property and every nested expand.
    `CollectionExpandBuilder<TRelated>` adds `OrderBy` and `Top`, for a collection expanded directly from a query or
    retrieve, and for an expand named by string, whose kind the builder cannot tell. `TParent`, which no member used, is
    gone. Code that names neither type compiles unchanged; code that does names the new one.
  - The single-valued `Expand` overload throws when it is reached with a collection-valued property, which happens only
    when the configure lambda compiles against the collection type itself, such as `e => e.Select(l => l.Capacity)`; the
    collection overload is preferred whenever both compile.

- Fixed: cancelling a bulk operation discarded its result
  ([#157](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/157)). `CreateAsync`, `UpdateAsync`, `UpsertAsync`
  and `UpsertByAlternateKeyAsync` threw a plain `OperationCanceledException`, so the IDs of the chunks already written
  were lost and a retry created those records again. They now throw `BulkOperationCanceledException`, which derives
  from `OperationCanceledException` and carries the `BulkResult` in `Result`: chunks that completed are `Succeeded`
  with their IDs, a chunk cancelled while its request was in flight is `Failed` with the cancellation as its `Error`
  (Dataverse may or may not have applied it), and the rest are `NotSent`. An existing
  `catch (OperationCanceledException)` still catches it.

- **Breaking:** `BatchResult.ThrowIfAnyFailed()` always throws `BatchOperationException`, and each result says what
  happened to its operation ([#158](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/158)).
  - It threw `DataverseException` when exactly one result was not 2xx and `BatchOperationException` otherwise. Rolled
    back and not-executed operations counted, so one rejected operation in a changeset of several, or anywhere but
    last without `ContinueOnError()`, threw the aggregate, and a `catch (DataverseException)` silently missed it.
    **Catch `BatchOperationException` instead**; the rejected operation's `DataverseException` is its first inner
    exception.
  - `InnerExceptions` now hold only the operations Dataverse rejected, in batch order. They held a synthetic HTTP 424
    exception for every rolled-back or not-executed operation too, often ahead of the cause. `FailedOperations` lists
    the rejected operations first, then the others.
  - `Message` names each rejected operation with its Dataverse error and counts the rest. It listed status codes only.
  - `BatchOperationResult.Outcome` (`Succeeded`, `Failed`, `RolledBack`, `NotExecuted`, `ChangesetFailed`) replaces
    `WasRolledBack`. A not-executed operation could be told from a 424 Dataverse returned only by the text of its
    `Body`. The constructor's `wasRolledBack` parameter is now `outcome`; left out, the outcome follows from the
    status code.
    **Replace `op.WasRolledBack` with `op.Outcome == BatchOperationOutcome.RolledBack`.**

- Fixed: a batch response could be reported against the wrong operation
  ([#159](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/159)). The parts of a `$batch` response were
  flattened into one list and matched to operations mostly by position.
  - A response part that could not be read was dropped, so every later operation was given the response of the one
    after it, and could be reported as a success with another operation's body. The part now keeps its place and its
    operation is reported as `NotExecuted`.
  - A changeset that returned fewer parts than it has operations took the response of the next changeset or GET.
    Responses are now matched changeset by changeset, and inside a changeset by `Content-ID`.
  - A changeset error that named no operation of the changeset was reported as the failure of its first operation,
    with the others rolled back. Every operation of the changeset now reports the error with the new outcome
    `BatchOperationOutcome.ChangesetFailed`, and `BatchOperationException` holds one inner exception for the
    changeset. Dataverse does name the operation (checked 2026-12-02), so this affects only a response another
    service or a test double produces.

- **Breaking:** `BatchBuilder.AddRetrieve<T>(id, "name", "revenue")` no longer reads its first column as the entity set
  ([#160](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/160)). The signature was `AddRetrieve<T>(Guid id,
  string? entitySet = null, params string[] select)`, so the call compiled, sent `GET name(<id>)?$select=revenue` and
  failed at the server. It is now `AddRetrieve<T>(Guid id, params string[] select)`, and the entity set, when it is not
  the type's own, comes first: `AddRetrieve<T>(string entitySet, Guid id, params string[] select)`, as in
  `AddDelete(entitySet, id)`. A blank entity set or column name throws `ArgumentException`. **A call that passed the
  entity set second, `AddRetrieve<T>(id, "accounts", "name")`, still compiles and now selects a column named `accounts`:
  move the entity set in front of the ID.** A call that named the `entitySet:` argument no longer compiles; one that
  named `select:` is unaffected.

- **Breaking:** a record `Bulk<T>()` cannot serialize (a lookup that cannot be bound, a getter that throws) no longer
  fails its own chunk after the chunks before it were written: `Bulk<T>()` serialized each chunk's records just before
  sending it ([#162](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/162)). Every record is now serialized
  before the first request: the call throws `ArgumentException` naming the record's index, with the cause as its inner
  exception, sends nothing and leaves the builder usable. It was a `Failed` chunk before.
- Fixed: a `CreateMultiple` response whose `Ids` did not hold one ID per record was reported as `Succeeded`, with
  `SucceededCount` 3 and `Ids.Count` 1 for three records and one ID, which broke "`Ids[i]` is record `StartIndex + i`"
  ([#162](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/162)). The chunk is now `Failed`, with an
  `InvalidOperationException` that says the records may have been written.

- Fixed: `Bulk<T>().UpsertByAlternateKeyAsync` failed for every record that did not exist yet, with "An unexpected
  error occurred" (0x80040216) ([#163](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/163)). It sent the
  key twice, in `@odata.id` and as the record's own column, which Dataverse rejects on a create. The key columns are
  now left out of each target: Dataverse creates the record with its key set from `@odata.id`.

- **Breaking:** `object` as the response type of an action or a function now gives the response as raw JSON (a
  `JsonElement`) through every entry point ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)).
  `Function<object>(...)` and `Action<TRequest, object>(...)` returned `null` whatever the response held, while
  `Action(name).ExecuteAsync<object>()` returned the `JsonElement`. For an action without a response, use
  `Action<TRequest>(name)` or `Action(name)`.
- Added: a function or an action that returns a collection or a single value can be read as one
  ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). `Function<List<Queue>>("RetrieveUserQueues")`
  reads the `value` array of the response, and `Function<int>(...)` its `value`; it threw a bare `JsonException`
  before, and needed a wrapper class with a `value` property.
- **Breaking:** a response that cannot be read as the response type is reported
  ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). A body that was not a JSON object returned
  `null`. It now throws `JsonException` that names the operation and the type, as a body that does not fit the type
  does.
- Fixed: `Function<T>().WithParameter` wrote a `char` as the JSON string `"a"`, which Dataverse rejects as a syntax
  error ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). It is written as `'a'`, as a string
  is. A `TimeOnly` is written as `12:30:05`, not a JSON string; NaN and infinity throw `NotSupportedException`, not
  `NaN` in the URL; and a collection of enums is written by member name, `["Entity","Attributes"]`, not as numbers.
- Fixed: a `DataverseReference` passed as an action or function parameter was sent as
  `{"LogicalName":"account","Id":"..."}`, which Dataverse rejects
  ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). It is now sent as the record Dataverse
  reads; see the entry for [#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196).
- Fixed: `Action<TRequest>().WithParameter(r => r.Property, value)` ignored a `[JsonConverter]` on the property, which
  `WithRequest` honours ([#164](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/164)). Both now send the
  same value.

- **Breaking:** `Batch().AddCreate<T>(null)` no longer posts `{}` and creates a blank record
  ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)). `AddCreate`, `AddUpdate` and `AddUpsert` now
  throw `ArgumentNullException` for a `null` entity, as `AddDeepInsert` does.
- Fixed: `Batch().AddAssociate` wrote a `null` or blank entity set or navigation property into the URL ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)). It throws
  `ArgumentException`.
- Changed: `Batch().ExecuteAsync()` throws `InvalidOperationException` for a batch of more than 1,000 operations,
  counting those inside changesets, without sending it ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)). Dataverse rejects such a batch as a whole (400,
  0x80060888), so nothing was applied before either.
- Fixed: a `304 Not Modified` response to a conditional GET in a batch was reported as a failure, so
  `ThrowIfAnyFailed` threw for a record that had not changed
  ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)). Its outcome is now `Succeeded`.
  Without `ContinueOnError()` Dataverse stops the batch at such a GET and answers all of it with 304 and no body: a
  batch of that one GET now returns its 304 result where it threw `DataverseException`, and a batch that holds other
  operations too throws `InvalidOperationException` before it is sent, asking for `ContinueOnError()`, because their
  results would be lost.
- **Breaking:** an operation added to a `BatchBuilder` after `ExecuteAsync` is no longer accepted and never sent
  ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)). Every `Add*` method now throws
  `InvalidOperationException` on a consumed builder.
- Added: `FunctionBuilder<TResponse>.ToRequestAsync()`, so a function can be queued in a batch from its builder, as an
  action can ([#165](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/165)): `batch.Add(await client.Function<T>(name).WithParameter(...).ToRequestAsync())`. It is a GET, so it is
  added at the top level of the batch.
- Fixed: a polymorphic lookup in the record an action or a function returns was read without its table, so the record
  could not be written back ([#178](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/178)). Dataverse returns
  `_customerid_value@Microsoft.Dynamics.CRM.lookuplogicalname` on an action's response only when the request asks for
  it (checked 2026-12-02 with `ConvertQuoteToSalesOrder` and `ConvertSalesOrderToInvoice`), and actions and functions
  did not ask. A `DataverseReference` read without its table made `SetFrom(record).UpdateAsync()` throw. Actions and
  functions whose response is read as a mapped record with a polymorphic lookup, or a collection of one, now send
  `Prefer: odata.include-annotations="Microsoft.Dynamics.CRM.lookuplogicalname"`, as queries already did. This includes
  their `ToRequestAsync()` for batches. In `Dataverse.Fluent.Sales`, the orders and invoices that `ConvertQuoteToSalesOrderAsync`
  and `ConvertSalesOrderToInvoiceAsync` return now carry their customer's and owner's table.
- Added: a record is passed to an action or function as a `DataverseReference`, through `WithParameter` or a property
  of the request class: `.WithParameter("Target", DataverseReference.To<Account>(id))` or
  `new DataverseReference("task", id)` ([#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)).
  The library sends it as Dataverse reads it, by its table and primary key:
  `{"@odata.type":"Microsoft.Dynamics.CRM.task","activityid":"<id>"}`. The key is not always `<logicalname>id`, and a
  mapping does not hold it, so the library reads it from the table's metadata the first time the table is passed, and
  keeps it for the environment: one extra request per table. A table the environment does not have throws
  `InvalidOperationException` naming the parameter and the table; a reference read without its table throws
  `ArgumentException`. The other form Dataverse accepts, `{"@odata.id":"campaigns(<id>)"}`, is not used: checked on
  2026-12-03, `QualifyLead` accepts its `SourceCampaignId` in that form and ignores it, while the key form sets the
  campaign. In the Testing package, `FakeDataverseTransport` answers the metadata read with `<logicalname>id` unless a
  route answers it ([#201](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/201)).
- **Breaking:** `ToRequest()` on `ActionBuilder<TRequest, TResponse>`, `ActionBuilder<TRequest>`, `ActionBuilder` and
  `FunctionBuilder<TResponse>` is replaced by `ToRequestAsync(ct)`
  ([#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)), because a record parameter may need its
  table's key read before the request can be built. Queue an operation in a batch with `batch.Add(await
  builder.ToRequestAsync())`. Without a record parameter it sends nothing.
- Changed: a model with two properties under one name is rejected with a message that names both
  ([#224](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/224)): *Incident.Title and Incident.Subject are
  both mapped to 'title'. A name can be mapped by one property: remove one of them, or exclude it with [JsonIgnore].*
  Such a model never worked: System.Text.Json threw on the first read or write, naming one property ("The JSON
  property name for 'Incident.title' collides with another property"). The `InvalidOperationException` now comes from
  the mapping, so `DataverseEntityMapping.For` throws it too. Names are compared without case, as responses are read.
  It covers the names the client adds: a `[DataverseLookup]` next to a property mapped to its `_x_value` or to its
  `x@odata.bind`, and a polymorphic lookup next to a property mapped to its `lookuplogicalname` annotation. A
  property excluded with `[JsonIgnore]`, or a computed one, holds no name.

### Dataverse.Fluent.Sales

- **Breaking:** a record read without its name columns and written back with `SetFrom` no longer sends `""` over the
  stored names ([#177](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/177)). `Account.Name`,
  `Contact.FirstName` and `LastName`, `Lead.Subject` and `LastName`, `Opportunity.Name`, `Incident.Title`, `Quote.Name`,
  `SalesOrder.Name`, `Invoice.Name`, `Product.Name` and `ProductNumber`, and `PriceLevel.Name` were `string` with a
  `string.Empty` default, so a `$select` that left one out, or a conversion with a partial `columns` list, wrote it back
  as an empty string: `{"firstname":"","lastname":"","jobtitle":"CEO"}`. They are now `string?` with no default, so an
  unread name is `null` and `SetFrom` leaves it out. Dataverse returns an empty column as `null`, which the properties
  already held at runtime; the type now says so. Code that relied on a non-null default gets nullable warnings.
- **Breaking:** the parameters an action needs are `required` members of its request class
  ([#183](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/183)), so a request that leaves one out does not
  compile. Before, it sent a zero or omitted the parameter: `new WinQuoteRequest()` posted `{"Status":0}`, and `new
  ConvertSalesOrderToInvoiceRequest()` posted an empty `SalesOrderId`. The members are `Status` on `QualifyLeadRequest`,
  `WinOpportunityRequest`, `LoseOpportunityRequest`, `CloseIncidentRequest`, `WinQuoteRequest`, `CloseQuoteRequest`,
  `FulfillSalesOrderRequest` and `CancelSalesOrderRequest`; `QuoteId` and `SalesOrderId` on the two convert requests;
  the close record (`OpportunityClose`, `QuoteClose`, `OrderClose`, `IncidentResolution`), which is no longer nullable;
  and the ID of the record it closes (`OpportunityId`, `QuoteId`, `SalesOrderId`, `IncidentId`; see
  [#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)). The short overloads already set all of them.
- Fixed: `AddDynamicsSalesClient()` and `AddKeyedDynamicsSalesClient(name)` replaced a `SalesClient` registered
  before them, and a second call added a second registration
  ([#184](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/184)). A derived client registered with
  `services.AddScoped<SalesClient>(...)` was resolved as the base class when the call came after it. Both now add
  their registration only when there is none, so the order does not matter and a second call changes nothing.
- **Breaking:** the `AddDynamicsSalesClient` and `AddKeyedDynamicsSalesClient` overloads that also registered the
  Dataverse client (`(baseUrl, tokenProvider)`, `(baseUrl, sp => tokenProvider)`, `(baseUrl, credential)`, `(configure)`
  and `(name, configure)`) are removed ([#184](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/184)). They
  lagged the core registration: none took `configureResilience` or an `IConfiguration`. Register the Dataverse client
  with `AddDataverseClient` or `AddKeyedDataverseClient`, with any of their overloads, then call
  `AddDynamicsSalesClient()` or `AddKeyedDynamicsSalesClient(name)`: `services.AddDataverseClient(url, credential);
  services.AddDynamicsSalesClient();`.
- **Breaking:** `StateCode` and `StatusCode` on every model are nullable enums, and `SetFrom` writes a status reason
  that is set ([#182](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/182)). Both were non-nullable and marked
  `[DataverseReadOnly(DataverseOperation.Create)]`, which leaves a property out of creates and updates alike: `new Lead
  { StatusCode = LeadStatus.Contacted }` was created as New without an error, a record read with a `$select` that left
  out `statecode` read as `Open` or `Active`, and a new `Product` read as `Active` with the status reason `Draft`. Now
  an unread state or status reason is `null`. `StatusCode` has no marker, so `SetFrom` sends it on create and update
  when it is set. `StateCode` is marked `CreateAndUpdate` and is still never sent: it cannot be set on create, and
  Dataverse rejects even an unchanged `statecode` on a resolved case ("use the CloseIncidentRequest message instead").
  Checked against Dataverse on 2026-12-03: a status reason of the state a new record starts in is accepted on create for
  every table, one of another state is rejected ("3 is not a valid status code for state code LeadState.Open"), and an
  unchanged one is accepted on update, a won opportunity and a resolved case included. Code that compares or casts these
  properties as non-nullable needs `?.Value` or a nullable type, such as `new OpportunityStatus?[] { ...
  }.Contains(o.StatusCode)` in a filter. `Product.PriceLevelId` keeps its marker, because Dataverse accepts it only once
  the product exists; its documentation now says to set it with `Set`.
- **Breaking:** `ConvertQuoteToSalesOrderAsync` and `ConvertSalesOrderToInvoiceAsync` no longer return a blank
  `SalesOrder` or `Invoice` when the response holds no record (no body, or `{}`)
  ([#181](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/181)). The call looked successful, and the next step
  sent its empty ID: `ConvertSalesOrderToInvoice {"SalesOrderId":"00000000-0000-0000-0000-000000000000"}`. They now
  throw `JsonException` naming the action: *The response of 'ConvertQuoteToSalesOrder' cannot be read as SalesOrder: it
  holds no record.*
- **Breaking:** `CalculatePriceRequest.Target` is a required `DataverseReference`, and `CalculatePriceTarget` is removed
  ([#180](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/180)). The target could name only an opportunity or a
  quote, and its `@odata.type` defaulted to `""`, which Dataverse rejects ("A type named '' could not be resolved").
  `CalculatePriceAsync` now names any record, such as `DataverseReference.To<SalesOrder>(id)` or
  `DataverseReference.To<Invoice>(id)`. Added `CalculatePriceRequest.ParentId`, the record a product line belongs to,
  which the action's metadata has. The documentation said the action is bound; it is unbound. Checked against Dataverse
  on 2026-12-03: the request is accepted for an opportunity, a quote, a sales order, an invoice and a quote line. With
  the system pricing calculation, Dataverse already totals a record when a line changes; the action runs an
  organisation's custom pricing. `CalculateOpportunityPriceAsync` and `CalculateQuotePriceAsync` send the same request
  as before.
- **Breaking:** a record parameter is a `DataverseReference`, and `ActionRecord` is removed
  ([#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)). `QualifyLeadRequest.OpportunityCustomerId`,
  `OpportunityCurrencyId` and `SourceCampaignId` were a `JsonObject` built with `ActionRecord.Reference`; write
  `DataverseReference.To<Account>(id)` or `new DataverseReference("campaign", id)`. The close records name the record
  they close by its ID: `OpportunityCloseRecord.OpportunityId`, `QuoteCloseRecord.QuoteId`,
  `OrderCloseRecord.SalesOrderId` and `IncidentResolutionRecord.IncidentId` replace the `OpportunityODataBind`,
  `QuoteODataBind`, `SalesOrderODataBind` and `IncidentODataBind` strings, which had to be written as
  `"/opportunities(<id>)"`. `OrderCloseRecord.ODataType`, which had to stay `Microsoft.Dynamics.CRM.orderclose`, is no
  longer public. The short forms send the same requests as before.
- Added: `ProcessInstanceId` on `QualifyLeadRequest`, `ConvertQuoteToSalesOrderRequest` and
  `ConvertSalesOrderToInvoiceRequest`, the business process flow to carry over to the new record
  ([#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196)). Without it, `QualifyLead` carries over the lead's own flow (checked 2026-12-03).
- **Breaking:** `QualifyLeadResponse.CreatedEntities` is an `IReadOnlyList<DataverseReference>` that is never `null`,
  and `CreatedEntityReference` is removed ([#185](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/185)). It
  duplicated `DataverseReference`, and a created record without `@odata.type` or without its `<logicalname>id` key was
  returned with an empty ID. `QualifyLeadAsync` now throws `JsonException` for one: *The response of 'QualifyLead'
  cannot be read: the created account has no 'accountid'.* `entity.LogicalName` and `entity.Id` read as before;
  `entity.ODataType` is gone.
- Added: a `status` parameter on `WinOpportunityAsync`, defaulting to `OpportunityStatus.Won`, as the other short forms
  have ([#185](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/185)), so a won status reason an organisation added needs no request object.
- Fixed: the `SalesClient` constructor, `QualifyLeadResponse` and most request properties had no XML documentation,
  because the project suppressed the warning for every file ([#185](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/185)). They are documented, and the suppression applies
  only to `Entities/`, whose members are named after their columns and options.
- Fixed: the README said each request class carries every parameter its action has
  ([#186](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/186)). Checked against `$metadata` on 2026-12-03,
  three are left out: `ProcessInstanceId` on `QualifyLead` and the two conversions, and the undocumented `Caller` and
  `LeadQualificationV2Param`; the README no longer claims otherwise. `ProcessInstanceId` is added by
  [#196](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/196). The
  quote-to-invoice example, which fulfils the order after invoicing it, is now run by an integration test: invoicing
  leaves the order active.

### Dataverse.Fluent.Testing

- Added: `RespondWithEntities` takes `deltaLink`, for the last page of a delta query, and `moreRecords`, for a FetchXML
  query with another page; the fake gives each such page a paging cookie of its own
  ([#210](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/210)). Neither could be answered without building the
  body by hand: `DeltaResults.DeltaLink` was null, and FetchXML paging stopped after the first page.
- Changed: `RespondWithCreated` throws `InvalidOperationException` for a request that asked for the record back
  (`ReturnRepresentation()`), pointing to `RespondWithEntity(record, HttpStatusCode.Created)`; it answered 204, so
  `result.Entity` was silently null ([#210](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/210)).
- Changed: `On` and its shortcuts throw `ArgumentException` for a path pattern that could never match: a URL, one ending
  in `/`, or one holding a query such as `accounts?$top=1`
  ([#210](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/210)).
- Docs: the README says that a `$batch` route is for a failure of the batch itself, and that Content-ID references are
  not resolved; `FakeRequest.Headers` names `MSCRM.BypassBusinessLogicExecution`; and every README example, and the
  example in `FakeDataverseTransport`'s documentation, is run by `ReadmeExampleTests`
  ([#210](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/210)).
- Fixed: the fake's `$batch` response differed from Dataverse's in three places
  ([#208](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/208)). A batch that stopped at a failure was always
  400; checked on 2026-12-03, Dataverse answers it with the failing operation's own status (404, 400, ...), and a new
  contract test pins this. A conditional GET answered 304 without continue-on-error stopped the batch as a failure with
  400; Dataverse answers the whole batch with 304 and no body. And the part of a top-level GET carried a Content-ID,
  which Dataverse's never does. A transport that wraps the fake now sees the response Dataverse sends; results read
  through `BatchBuilder` are unchanged.
- Fixed: `FakeRequest.Body` of a JSON request was not the text the HTTP transport sends
  ([#209](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/209)). It escaped characters the transport writes
  as they are, so a name `O'Brien & Søn` was recorded as `O\u0027Brien \u0026 S\u00F8n` and
  `Assert.Contains("O'Brien", request.Body)` failed. It is now written as the transport writes it.
- Changed: the message for a request no route matches names the request's decoded query, marks a route narrowed with
  `When` as `(when …)`, and says when a route matched the method and path but its condition rejected the request
  ([#207](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/207)). It read *No route … matches GET accounts.
  Routes: GET accounts* when a condition was what failed. `FakeRoute.ToString()` adds the `(when …)` marker.
- Fixed: an operation in a `$batch` that no route matched did not fail the test when an earlier failure stopped the
  batch or its changeset before it ran ([#206](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/206)), so a
  test of a failure path passed whatever else the code put in the batch. The fake now finds a route for every
  operation before running any, and throws `InvalidOperationException` naming the first that has none.
- **Breaking:** a route's path pattern is compared with its case
  ([#205](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/205)). Routes ignored case, so code that sent
  `Accounts` or `whoami` passed against the fake. Checked on 2026-12-03, Dataverse answers an entity set, function,
  bound function namespace or name, parameter, navigation property or key name in another case with 404 or 400
  (`0x80060888`). A new contract test pins this.
- **Breaking:** `*` in a route's path pattern matches within one path segment, and the new `**` matches any text
  including `/` ([#204](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/204)). `OnGet("accounts(*)")`,
  documented for retrieves, also answered a bound function such as
  `accounts(<id>)/Microsoft.Dynamics.CRM.RetrievePrincipalAccess(...)`, and `OnPatch("accounts(*)")` a nested key path,
  so a test passed on a request it had not set up. Use `accounts(*)/**` for anything under a record.
- **Breaking:** only a route for `$batch` answers a `$batch` request
  ([#204](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/204)). A wildcard or predicate route set up for other
  requests, such as `OnPost("*")` or `On(r => r.Method == HttpMethod.Post)`, answered the batch whole, and every
  operation was then reported as not executed. Such a route now answers the operations.
- Fixed: the fake resolved a request URL differently from the HTTP transport
  ([#203](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/203)). A rooted URL that holds the API path,
  `/api/data/v9.2/accounts?$top=1`, was recorded as `api/data/v9.2/accounts` and matched no route; a base path was
  removed from `/api/data/v9.20/...` as a plain prefix; and an absolute URL longer than `System.Uri` accepts was not
  resolved. The fake now follows the transport's rules, and a test checks that the two agree.
- Fixed: the URL of an operation inside a `$batch` was read only up to its first space
  ([#202](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/202)). The batch writes a URL as it was given, and
  Dataverse reads raw spaces in it, so `AddGet("accounts?$filter=name eq 'Contoso'&$top=1")` was recorded with
  `$filter` `name` and no `$top`, and `AddGet("accounts(name='Contoso Ltd')")` matched no route. The URL is now
  everything between the method and the HTTP version.
- Fixed: the library's read of a table's primary key column, made when a record is passed to an action or function,
  was answered by the fake with `<logicalname>id` before any route was consulted
  ([#201](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/201)). That is wrong for some tables (a task's key is
  `activityid`), and a table the environment does not have could not be simulated. A route that matches the read now
  answers it and records it; without one the fake still answers `<logicalname>id`, unrecorded.
- **Breaking:** a `FakeDataverseTransport` created without a base URL has one of its own,
  `https://<guid>.fake.crm.dynamics.com/api/data/v9.2`, and `FakeDataverseTransport.DefaultBaseUrl` is removed
  ([#201](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/201)). The library keeps the key it reads for the
  base URL, so fakes that shared one could see a key another test had set up. Build expected URLs from `fake.BaseUrl`.
- Fixed: a route that answered with a status that is not a success returned it to the caller as a successful response
  when the request was sent on its own ([#200](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/200)).
  `RespondWithJson(errorBody, HttpStatusCode.NotFound)` made `RetrieveAsync` return a blank record instead of throwing,
  while the same route inside a batch failed the operation. Such a response, from `RespondWithJson`, `RespondWithEntity`
  or `Respond`, is now thrown as a `DataverseException` read from its body, as the HTTP transport throws it (304 Not
  Modified included). **A test that relied on receiving the response now gets the exception.**

### Dataverse.Fluent.Schema

- A model is a class mapped with `[DataverseEntity]` or `[EntitySet]`: with name resolvers removed
  ([#321](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/321)), `FindModels` and the messages no longer
  mention a registered resolver.
- Added: DVS042 (info), a column that can be updated but not set on create (`statecode`) and that `SetFrom` sends on
  create. Dataverse accepts it there and ignores it without an error (checked against a live environment on
  2026-12-03). There is no fix: a create-only read-only marker also keeps the property out of updates, where the
  column can be set ([#233](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/233)).
- Fixed: the scaffolder answered `Column` for a column the Web API does not return as a property, so a model written
  from the answer failed the `$select` check (DVS013). An activity party list (`to`, `cc`) and a column whose metadata
  says it is not valid for read (`isprivate`) are now `NotFound` with the reason, and are no longer suggested for a
  name that matches nothing. Both were checked against a live environment on 2026-12-03
  ([#226](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/226)).
- Added: DVS018 (info), a `string` on a uniqueidentifier, a lookup read by its value name, or a date column. The
  validator accepts the string (#227), and now names the type that holds the value: `Guid?`, or `DateOnly?` /
  `DateTime?` by the column's behaviour. The finding carries a fix of the new kind `SchemaFixKind.SetType`, with the
  type in the new `SchemaFix.ClrType`; it is the first fix that changes a type rather than an attribute
  ([#241](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/241)).
- **Breaking:** `ScaffoldedProperty.TypeFits` says whether the type given is the one to keep. It is now `false` for a
  `string` on an ID or a date column, which the validator accepts with DVS018, so a scaffolded model gets the typed
  form as it did before #227 ([#241](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/241)).
- Changed: a metadata response that is paged (it carries `@odata.nextLink`) makes validation and scaffolding throw
  `NotSupportedException`. The reader reads one page, and a second page would have been left out without a sign: a
  lookup on it would look like one with no targets
  ([#234](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/234)).
- Tests: coverage gaps closed ([#234](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/234)): the live
  `$select` check over several requests and with rejections that name no column, failing and paged metadata requests,
  entity sets read 25 at a time and kept, each side of a many-to-many relationship, an ignored DVS010 and the live
  check, and the scaffolder's owner, image, BigInt, state and status columns. The fake environment the tests use now
  matches table names with their case.
- **Breaking:** API design gaps in the validator ([#233](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/233)):
  - `ValidateAsync(transport, assembly)` throws `ArgumentException` when the assembly has no models. It used to return
    "0 models checked", so a CI step kept passing after the models moved.
  - A code in `IgnoreCodes` that is not in `SchemaCodes` (`"DVS10"`) makes validation throw `ArgumentException`. It
    used to be accepted and ignore nothing.
  - `SchemaFinding.Model` is the model that was validated, also for a property inherited from a base class, and such a
    property is reported once for each model that inherits it. It used to be reported once against the base class,
    which named neither the model nor its table. The new `SchemaFinding.DeclaringModel` is the class whose source
    declares the property. `dataverse-fluent fix` edits that class once for the findings that share a fix, and
    reports the ones that need a different change to the same property.
- Added: `SchemaValidationOptions.Ignore(code, model, property)` leaves a code out for one model (and the models
  derived from it) or one of its properties, so one justified exception no longer turns the check off everywhere. The
  tool takes the same as `--ignore DVS024:Incident.RegardingObjectId` or `--ignore DVS024:Incident`.
- Changed: a check whose findings are all ignored is not run. With DVS014 and DVS015 ignored the options of an enum
  are not requested; with DVS013 and DVS005 ignored for a model its live `$select` retrieve is not sent.
- Fixed: smaller validator defects ([#232](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/232)):
  - A lookup whose metadata lists no targets was reported as DVS022, "not the entity set of a table 'objectid' can
    point at ()". With nothing to compare against, the mapped table is no longer checked.
  - `{navigation}@odata.bind` on a collection-valued navigation property (`Incident_Tasks@odata.bind`) was reported as
    DVS031. One-to-many and many-to-many navigation properties are now searched too.
  - A relationship without a navigation property name ended validation in a `NullReferenceException`. Such a
    relationship is left out.
  - An enum based on `ulong` with a member above `long.MaxValue` ended validation in an `OverflowException`, and a
    `long` member such as 4294967297 was taken for option 1. Members are compared by their full value, and one outside
    the `int` range is reported as DVS014.
  - Only the column an annotation is on was checked. Added: DVS017 (error), `SchemaCodes.AnnotationNotReturned`, for a
    misspelled annotation such as `prioritycode@OData.Community.Display.V1.FormatedValue`. An annotation on
    `_title_value` of a column that is not a lookup is DVS020, and one on the display value of another column
    (`prioritycodename@...`) is DVS016. Each such property was never filled.
- Changed: a live `$select` check that fails with anything but 401 or 403 now throws the `DataverseException`
  ([#231](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/231)). A 429, 500 or 503 on the retrieve was
  reported as DVS005 (info) and the check skipped, so `ThrowIfAny()` passed or failed depending on whether the
  environment was busy. A failed metadata request already threw. DVS005 is still reported when the caller cannot read
  the table (401 or 403), and when the table rejects every retrieve by ID.
- Fixed: a table read that failed could leave a metadata request running after `ValidateAsync` or `ScaffoldAsync` had
  thrown ([#230](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/230)). The lookups and date behaviours of a
  table are read together; when one failed, the exception left while the other was still running, and that request
  then failed with an `ObjectDisposedException` nothing observed, which reaches
  `TaskScheduler.UnobservedTaskException`. Both requests now finish before the failure is thrown. The exception the
  caller gets is unchanged.
- Fixed: DVS027 (a lookup mapped as a plain column) suggested `[DataverseLookup("new_regionid", "new_regions")]`
  without the navigation property, so following it gave DVS021 on the next run
  ([#229](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/229)). For a lookup to one table on a `Guid`, the
  finding now carries the fix DVS028 has, `SchemaFixKind.MapAsLookup`, with the entity set, the navigation property,
  and `[DataverseReadOnly]` for the operations the lookup cannot be written by; its text comes from the fix, and
  `Suggestion` is `null`. `dataverse-fluent fix` applies it: it replaces a `[JsonPropertyName]` or `[DataverseColumn]`
  that names the lookup, or adds the attribute to a property mapped by its own name. On another type the same mapping
  is the suggestion, with "Declare it as Guid?".
- Added: DVS004 (error), `SchemaCodes.LogicalNameCaseMismatch`: the model's logical name is the table's in another
  case, such as `[DataverseEntity("Account", "accounts")]`
  ([#228](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/228)). The validator found the table and compared
  nothing, while the client sends the name as the model writes it, in `@odata.type`, FetchXML and a
  `DataverseReference`. The finding carries the table's name and a fix, `SchemaFixKind.SetLogicalName` with the new
  `SchemaFix.LogicalName`, which `dataverse-fluent fix` applies. The table's entity set and columns are still checked.
- Fixed: a `string` property on a lookup read by its value name (`_ownerid_value`) or on a date column is no longer
  reported as an incompatible type (DVS011), and one on a uniqueidentifier column is no longer a lossy type (DVS012)
  ([#227](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/227)). Dataverse sends all three as JSON strings,
  and the client reads them. `string` now fits every such column, date-only or date and time. `dataverse-fluent
  scaffold` follows the same rule: it keeps a `string` on an ID or a date column, where it wrote `Guid?` or
  `DateTime?` before. A `string` on a lookup column it maps is still changed, because `[DataverseLookup]` needs a
  `Guid`.
- Fixed: the scaffolder proposed mappings the validator rejects
  ([#226](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/226)). `ScaffoldedProperty.TypeFits` now judges the
  type as it is declared, the way the validator does:
  - **Breaking:** a value type that is not nullable (`int`, `bool`, `Guid`) does not fit a column or lookup
    that can be empty (DVS043). Pass the declared type in `ScaffoldProperty.Type`: `typeof(int?)` for `int?`. The new
    `ScaffoldedProperty.CanBeEmpty` says whether the column can be empty.
  - **Breaking:** a multi-select choice is recommended as `List<int>`, not `string`; the new
    `ScaffoldedProperty.IsMultiSelectChoice` marks it, and `IncludeChoiceOptions` reads its options. `string` and a
    list still fit.
  - A type with its own `[JsonConverter]` fits, as the validator does not judge it.
- **Breaking:** DVS024 is one warning per property, not one per table the polymorphic lookup leaves out
  ([#225](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/225)). A regarding lookup can point at every table
  enabled for activities, so one mapping decision gave a warning per table, and one more whenever a table was enabled in
  the environment. The finding names the tables (*'regardingobjectid' can also point at contact, task, lead, queue and
  12 more*) and its fix adds them all: `SchemaFixKind.AddLookupTarget` is renamed to `AddLookupTargets`, and the targets
  are in the new `SchemaFix.Targets` instead of `TargetLogicalName`, `EntitySet` and `NavigationProperty`.
  `ScaffoldedLookupTarget`, which a fix and a scaffolded property now share, is renamed to `SchemaLookupTarget`.
  `dataverse-fluent fix` adds a `[DataverseLookupTarget]` for each, as before.
- Fixed: a model with two properties under one name is reported as DVS003, once, against the model
  ([#224](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/224)). It passed validation, because the live
  `$select` check kept the first of the two, although the client can neither read nor write it. The rejection is the
  client's own (see Dataverse.Fluent above), so the finding carries the same message.
- Fixed: the live `$select` check no longer reports every column of a model as DVS013 when the table rejects the
  retrieve itself ([#223](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/223)). A 400 that names no column
  was narrowed down to single columns and each was reported, with a message that had nothing to do with it. Before a
  column is blamed for such a 400, the retrieve is now sent once without a `$select`; when that fails with 400 as well,
  the model gets one DVS005 (info) and no DVS013.
- Changed: a multi-select choice column mapped as a list of an enum or an integer type is no longer reported as an
  incompatible type (DVS011), and the suggestion for one that is incompatible is `List<int>?` or a list of an enum;
  `string` is still accepted. With `CheckChoiceEnums`, the enum's members are checked against the column's options
  ([#33](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/33)).
- Added: DVS043 (error), `SchemaCodes.NotNullable`: a non-nullable value type (`int`, `bool`, `Guid`, `DateTime`, an
  enum) mapped to a column or lookup that can be empty (requirement level `None` or `Recommended`)
  ([#31](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/31),
  [#222](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/222)). Dataverse returns an empty column as `null`,
  so reading a record where it is empty fails; an unset `bool`, number or enum is also written by `SetFrom` as `false`
  or `0` over the column's value. It covers columns, lookups mapped with `[DataverseLookup]` and lookups read by their
  value name, and leaves out `createdon`, `modifiedon`, `statuscode` and `versionnumber`, which Dataverse always
  fills. The validator now reads each column's requirement level. **A model with such a property now fails
  `ThrowIfAny()`**: declare the property as nullable.
- **Breaking:** DVS028 is now an info hint, and its constant is renamed from `SchemaCodes.LookupValueWritten` to
  `SchemaCodes.LookupReadByValueName` ([#25](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/25)). A lookup
  mapped by its value name is no longer written, so it is not an error: it is read-only. The hint, and its fix to
  `[DataverseLookup]`, are reported for a lookup the model could write; not for one Dataverse sets itself (`createdby`)
  or one marked `[DataverseReadOnly(DataverseOperation.CreateAndUpdate)]`.
- **Breaking:** DVS042 and `SchemaCodes.AnnotationWritten` are removed: an annotation property is never written, so
  there is nothing to mark. DVS042 is now the code of the not-set-on-create finding above, so a 1.x `IgnoreCodes` entry
  or `--ignore DVS042` hides that finding.

### Dataverse.Fluent.Tool

- **Breaking:** `--resolver` is removed, with name resolvers
  ([#321](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/321)). The tool checks models mapped with
  attributes.
- The tool leaves a `[JsonExtensionData]` property alone, as the client and the validator do: it is no longer a column
  ([#24](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/24)). See Dataverse.Fluent above.
- `fix` no longer adds a `[DataverseLookupTarget]` to an override that keeps the overridden property's targets, which
  would replace them; it asks for the target on the overridden property instead
  ([#28](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/28)). See Dataverse.Fluent above.
- `scaffold` no longer lists a property with no `set` or `init` accessor as left for `validate`: it is not a column
  ([#30](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/30)). See Dataverse.Fluent above.
- Changed: `scaffold` makes a non-nullable value type nullable when its column can be empty (`int` becomes `int?`), and
  keeps it on a column Dataverse always fills, such as the primary key. It writes a multi-select choice as `List<int>?`,
  or with `--enums` as a list of its enum ([#226](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/226)).
- `fix` applies the new DVS004 fix, which writes the table's logical name in its own case in `[DataverseEntity]`
  ([#228](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/228)). See Dataverse.Fluent.Schema above.
- `fix` applies DVS027's new fix to a lookup held in a `Guid` as a plain column: it replaces a `[JsonPropertyName]` or
  `[DataverseColumn]` that names the lookup with `[DataverseLookup]`, or adds the attribute to a property mapped by its
  own name ([#229](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/229)). See Dataverse.Fluent.Schema above.
- `fix` edits a property inherited from a base class once, in the class that declares it, for the findings its models
  share, and reports the ones that need a different change to the same property
  ([#233](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/233)).
- `--ignore` takes a model or one of its properties as well as a code: `--ignore DVS024:Incident` or `--ignore
  DVS024:Incident.RegardingObjectId` leaves the code out for that model (and the models derived from it) or that
  property only ([#233](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/233)).
- Added: `fix --change-types` applies DVS018's fix, which changes a `string` on an ID or a date column to `Guid?`,
  `DateOnly?` or `DateTime?`, qualifying `System.` where the file does not import it. Without the option the fix is
  listed as not applied, because a changed type can break code that uses the property. `scaffold` writes the typed form
  for such a `string`, as it did in 1.3.0; `--skip Model.Property` keeps one that is text on purpose
  ([#241](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/241)).
- Fixed: `fix` and `scaffold` read every source file as UTF-8, so a file in a code page (Windows-1252, say) lost each
  character that is not ASCII when it was written back, anywhere in the file. A file that is not UTF-8 is now read as
  Windows-1252 and written back in it, with every byte outside the edit unchanged; a UTF-32 file with a byte order mark
  is read as UTF-32. An edit that adds a character the file's encoding cannot hold is held back, with a message to save
  the file as UTF-8 ([#252](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/252)).
- Fixed: a project with its own `System.Text.Json.dll` in its output folder (it references the package) got findings for
  a correct model, such as `DVS010 Column 'number' does not exist`, because its `[JsonPropertyName]` and `[JsonIgnore]`
  were not seen. The tool now reads a model with the assemblies of its own .NET runtime, whatever copies the output
  folder holds. A project that needs a newer `System.Text.Json` than that runtime has is not checked: the tool stops
  with both versions and exit code 2 ([#253](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/253)).
- Fixed: a model in a class library that used a type from a NuGet package (an attribute from Newtonsoft.Json, say) could
  not be read, because a library's output folder does not hold its packages' assemblies. The run ended with `DVS003 ...
  cannot be read (FileNotFoundException)` or a bare `FileNotFoundException`. The tool now finds those assemblies in the
  project's NuGet package folders. An assembly that is still not found stops the run with exit code 2 and a message that
  names it, in place of a finding on the model; for a `.dll` target the message says to pass the project
  ([#254](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/254)).
- Fixed: `fix` and `scaffold` read the source with no preprocessor symbol defined, so for a property declared under `#if
  NET8_0_OR_GREATER ... #else ... #endif` they edited the `#else` copy, which the compiler does not build. The source is
  now read with the project's symbols (`DEBUG`, `NET10_0`, `NET8_0_OR_GREATER`, the project's own) and language version,
  for the framework and configuration in use. A model or property that an `#if` leaves out is reported as that, in place
  of "not declared in the project's source" ([#255](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/255)).
- Fixed: `fix --no-build` run twice, or run on source edited since the build, added `[DataverseLookup]` or a
  `[DataverseLookupTarget]` a second time, which does not compile. `fix --no-build` now stops with exit code 2 when a
  source file is newer than the assembly, with a message to build or to leave out `--no-build`. The two fixes also leave
  a property that already has the attribute (or names the table) as it is, and say so
  ([#256](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/256)).
- Fixed: for a property with both `[JsonPropertyName]` and `[DataverseColumn]`, `scaffold` read the column name from
  whichever was written first, where the client reads `[DataverseColumn]`. With `[JsonPropertyName]` first, the property
  was checked against the wrong column and could get that column's type. `scaffold` now reads `[DataverseColumn]` first,
  as the client does ([#257](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/257)).
- Fixed: `scaffold` changed the type of a property that has its own `[JsonConverter]` (a `string` over a
  `JsonConverter<string>` on a Guid column became `Guid?`, which the converter no longer matches). The converter decides
  what the property holds, as `validate` already assumed: the type is kept, and the mapping and read-only marker are
  still written ([#258](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/258)).
- Fixed: `scaffold` read the properties of the one declaration that carries `[DataverseEntity]` or `[EntitySet]`, so a
  property in another part of a `partial` class, in a base class, or given as a positional parameter of a record was not
  mapped and not reported, and the run exited with 0. A model's properties are now read from every part of it and from
  its base classes in the source, and each is edited in the file that declares it. A base class that models of different
  tables inherit is left and listed, and so are the positional parameters of a record. `--skip` takes the name of the
  base class as well as the model's ([#259](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/259)).
- Fixed: a type change by `scaffold` or `fix --change-types` kept the property's initializer, so `public string
  IncidentId { get; set; } = "";` became `public Guid? IncidentId { get; set; } = "";`, which does not compile. An
  initializer that only stood for "no value" in the old type (a literal, `string.Empty`, `default`, `null!`) is now
  removed with the type change, and the change says so. A type that is only made nullable (`int` to `int?`) keeps its
  initializer. Over any other initializer (`= Defaults.Id`) the type is not changed: `scaffold` lists the property as
  left, with the reason, and still writes its mapping; `fix` reports why the fix was not applied
  ([#260](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/260)).
- Fixed: the qualified name `fix` writes for a new attribute did not compile inside a namespace with a part named
  `Dataverse`: in `Contoso.Dataverse.Models`, `[Dataverse.Fluent.DataverseReadOnly(...)]` is looked for in
  `Contoso.Dataverse` (CS0234). `fix` and `scaffold` now look the name up where it is written and write the least that
  binds there: nothing where the namespace is imported, `Dataverse.Fluent.` where that binds, and
  `global::Dataverse.Fluent.` otherwise; `System.` and `System.Collections.Generic.` likewise. `fix` now reads the
  project's global usings on every run (not only with `--change-types`), so `<Using Include="Dataverse.Fluent" />` gives
  an unqualified attribute, and it copies the qualifier of an existing attribute only when that attribute is one of
  Dataverse.Fluent's ([#261](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/261)).
- Fixed: `fix` found the declaration to edit by name alone, so it could edit the wrong one and report the fix as
  applied. An explicit interface implementation of the same name (`string? INamed.Name => Name;`) is no longer taken for
  the property; a type is matched by its name and its number of type parameters, so the fix for `Twin.Name` no longer
  lands on `Twin<T>.Name`; and a property inherited from a generic base class (`EntityBase<TKey>`), which was reported
  as "EntityBase`1 is not declared in the project's source", is fixed once in the base class. A generic type is named in
  messages as its source writes it ([#262](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/262)).
- Fixed: exit code 1, which means findings, was also given for arguments that do not parse (an unknown option, a missing
  value, no command) and for a cancelled run, which ended with a stack trace. Both now exit with 2, the code for a run
  that did not happen, and a cancelled run prints one line. A mistyped option with no project given (`validate --url ...
  --warning-as-errors`) was taken for the project; it is now refused as an option the command does not have (write
  `./-name` for a project whose name starts with `-`)
  ([#263](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/263)).
- **Breaking:** the tool's `error:` lines are written to standard error, where the command line's own errors already
  went; the report stays on standard output. A script that read the error from standard output must read standard error
  ([#263](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/263)).
- Fixed: `fix` and `scaffold` wrote one file after another, in place. A file that could not be written (read-only, say)
  stopped the run with the earlier files already changed and nothing saying so, and an interrupted write could leave a
  source file cut short. Now nothing is written unless every file can be: a file that is read-only, in use, gone, or
  changed on disk since it was read stops the run before the first write, with exit code 2 and the file's name, and
  `--dry-run` warns of it. Each file is written beside the original and put in its place in one step, keeping its
  attributes. If that still fails, the error lists the files written and the ones not
  ([#264](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/264)).
- Fixed: the check that holds a wrong edit back before `fix` or `scaffold` writes it only parsed the edited file and
  looked for the attribute or type by name, so it accepted edits that do not compile: a second `[DataverseLookup]`
  (CS0579), a new type over the old initializer (CS0029), a qualifier that does not bind (CS0234). The edited file is
  now compiled as well, and held back for an error in the code the tool wrote that the file did not have before. An
  attribute that is allowed once must be on the property once, and the property is found by its place in the file, not
  by its name ([#265](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/265)).
- Fixed: `scaffold` decided whether to write `?` on a reference type from the project's `Nullable` property alone, so a
  file with `#nullable disable` got `DataverseReference?` (warning CS8632, an error with warnings as errors), a file
  with `#nullable enable` in a project with it off got a plain reference type on a column that can be empty, and
  `<Nullable>annotations</Nullable>` was read as off. The nullable context is now read where each property is written,
  from the project's setting as the compiler reads it and the `#nullable` directives before the property
  ([#266](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/266)).
- Fixed: a failed sign-in printed only the first line of the error, with or without `--verbose`. For
  `DefaultAzureCredential` that line is the same for every failure ("failed to retrieve a token from the included
  credentials"), so a CI run with a wrong secret could not be diagnosed from its log. The tool now prints why each
  credential failed (`AADSTS7000215: Invalid client secret provided`), with the trace and correlation IDs, and
  `--verbose` prints the whole exception. The value of `AZURE_CLIENT_SECRET` is never printed
  ([#267](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/267)).
- Fixed: `scaffold --table --dry-run` with an `--output` that exists printed the model and exited with 0; the real run
  refuses and exits with 2. The dry run now refuses as well
  ([#268](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/268)).
- **Breaking:** `fix --dry-run` writes nothing, so it now exits as `validate` would on the models as they are: 1 for an
  error, fixable or not, and for a warning with `--warnings-as-errors`. It used to exit from the findings it could not
  fix, so with every error fixable it exited with 0 although the models were still wrong
  ([#268](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/268)).
- Fixed: the diff `fix --dry-run` and `scaffold --dry-run` print left out git's `\ No newline at end of file`, so a file
  without a final newline looked as if the tool would add one
  ([#268](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/268)).
- Fixed: the diff compared the whole of a file before and after its edits, in memory that grew with the square of the
  distance between the first and the last edit: 138 MB for a 6,000-line file edited near each end. It is now built from
  the edits, comparing only the lines they touch ([#269](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/269)).
- Fixed: `scaffold --table` wrote `--class` and `--namespace` into the model as given, so `--class "My Class"` wrote a
  file that did not compile and reported success. Both must now be C# names, with `@` before a keyword, and are checked
  before the environment is read; the model is compiled before it is written, and one that would not compile is shown
  and not written, with exit 2 ([#270](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/270)).
- Fixed: an enum member named from a repeated option label could take a name another label already had (`ActiveOption2`,
  `Active`, `Active`). Each member now gets a name of its own
  ([#270](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/270)).
- Fixed: `fix` connects before and after the rebuild, and made a new credential each time, so `fix --interactive` asked
  for a browser sign-in twice. A run now signs in once and every connection uses that credential
  ([#271](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/271)).
- Fixed: the tool ran `dotnet` in its own working directory, so the SDK came from the `global.json` found from there,
  not from the project's folder, and `validate ../other/App.csproj` could build with another SDK than `dotnet build` in
  that folder. `dotnet` now runs in the project's folder. A cancelled run also left the build running; it now stops
  `dotnet` and the processes it started ([#272](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/272)).
- Fixed: `fix` and `scaffold` edited any file in the project's source but those under `obj`, including a generated file
  (`.g.cs`, `.Designer.cs`, an `<auto-generated>` comment at its start), whose edit the next generation undoes, and a
  package's content file in the NuGet package folder, which a restore puts back. Neither is edited now: the fix is
  listed as not applied, and scaffold lists the properties, each with the reason. A linked file outside the project's
  folder is still edited, and the report names it by its full path
  ([#273](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/273)).
- **Breaking:** a project built against an older major version of Dataverse.Fluent was read with the tool's copy
  without a word, and a model that used what the new version removed failed with an error that said nothing about
  versions. The tool now stops on a project built against another major version, as it did on a newer one, with exit
  code 2 and the command that installs the tool of the project's version: update the tool and the project's
  Dataverse.Fluent together. A run on a project built against an older version of the same major starts by naming both
  versions ([#274](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/274)).
- Docs: the README said `--force` was for `fix` only (`scaffold` takes it too) and that `fix` changes only
  string-literal arguments (it also rewrites `[DataverseReadOnly]`, replaces a mapping by a lookup's `_x_value` name,
  and with `--change-types` a type). It now gives the exit codes of `fix`, `fix --dry-run` and `scaffold` as well as
  `validate`'s, says that `fix --no-build` does not rebuild or check again, and that a solution file is not read
  ([#275](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/275)).
- Fixed: a build of a project with several target frameworks could keep the tool waiting for minutes after it ended. The
  build's MSBuild worker nodes, kept alive for reuse, held its output open; the tool now builds without node reuse
  ([#276](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/276)).
- Fixed: the check of an edit before it is written failed with `ArgumentOutOfRangeException` on an edit near the end of
  a file (a new lookup target, an enum), and could look for errors outside the edit: it placed an inserted text after
  itself ([#276](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/276)).
- Fixed: `scaffold --enums` indented an enum's members with four spaces in a file indented with tabs; they now take the
  file's indentation ([#276](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/276)).
- Tests: fix and scaffold are run end to end, compiling the model and validating it again after the edit, for each kind
  of fix and for scaffolding a model and a table ([#276](https://github.com/CraigFranchuk/Dataverse.Fluent/issues/276)).

## 1.3.0 (2026-11-20)

### Dataverse.Fluent

- `Expand(x => x.Navigation, configure?)` on `Query<T>()` and `Entity<T>()` expands a relationship by the model's
  navigation property instead of by name. The name sent is the one the property is mapped to, and the related type is
  inferred for the nested `Select`, `Where` and `OrderBy`. The string overloads remain for relationships that are not
  on the model.
- `DeepInsert(...).WithRelated(x => x.Navigation, related)` and `Associate().Via<TSource>(x => x.Navigation)` take a
  navigation property in the same way. `Via` treats a property that holds one record as single-valued.
- A property that is not a navigation property (a column, a lookup ID or a `[JsonIgnore]` property) throws
  `ArgumentException`.
- Source compatibility: `Expand<TRelated>(null)` with a bare `null` no longer compiles, because it is ambiguous
  between the overloads. No other call is affected.
- `GetListAsync()` and `GetListWithCountAsync()` log a warning when they return a page and Dataverse has more rows,
  and the query set neither `Top()` nor `PageSize()`. They return one page of at most 5,000 rows, so such a list is
  incomplete without the call having asked for a limit; the warning names `GetAllAsync()` and `StreamAsync()`. The
  behaviour of both methods is unchanged. The warning goes to the client's logger, so a client over a custom
  `IDataverseTransport` (a fake or a decorator) logs nothing.
- `client.Action<TRequest>(name)` runs an action that returns nothing; `ExecuteAsync` returns a `Task`. It replaces
  writing `object` as the response type (`Action<TRequest, object>`), which still works.
- `client.Action(name)` runs an action without a request class: parameters are set by name with `WithParameter`, and
  `ExecuteAsync()` or `ExecuteAsync<TResponse>()` sends it.
- Both are also on `ForEntity<T>(id)` for bound actions, and both have `ToRequest()` for use in a batch.

### Dataverse.Fluent.Sales

- New models: `SalesOrder`, `SalesOrderDetail`, `Invoice`, `InvoiceDetail`, `Product` and `PriceLevel`, with their
  lookups, read-only columns, date-only columns and line-item navigation properties (`SalesOrder.Details`,
  `Invoice.Details`), and enums for their choices (`SalesOrderState`/`SalesOrderStatus`,
  `InvoiceState`/`InvoiceStatus`, `ProductState`/`ProductStatus`, `PriceLevelState`/`PriceLevelStatus`,
  `PaymentTerms`, `ShippingMethod`, `FreightTerms`, `ProductStructure`, `ProductType`). They are checked against a
  live environment with the schema validator.
- New actions on `SalesClient`: `WinQuoteAsync`, `CloseQuoteAsync`, `FulfillSalesOrderAsync`,
  `CancelSalesOrderAsync` and `ConvertSalesOrderToInvoiceAsync`, which returns the created `Invoice`.
- Every action has an overload that takes its request object, such as
  `QualifyLeadAsync(leadId, QualifyLeadRequest, ct)` and `WinOpportunityAsync(WinOpportunityRequest, ct)`, and the
  short form calls it. `CalculatePriceAsync(CalculatePriceRequest, ct)` is the request form of the two price
  calculations.
- The request classes carry the parameters they lacked: `QualifyLeadRequest.OpportunityCustomerId`,
  `OpportunityCurrencyId` and `SourceCampaignId` (built with the new `ActionRecord.Reference`), and
  `ConvertQuoteToSalesOrderRequest.QuoteCloseDate`, `QuoteCloseStatus`, `QuoteCloseSubject` and
  `QuoteCloseDescription`, which close an active quote as part of the conversion.
- The `SalesClient` methods are virtual, so a derived client can change an action by overriding the overload that
  takes the request.
- **Breaking:** `ConvertQuoteToSalesOrderAsync` returns the created order as a `SalesOrder` instead of a
  `ConvertQuoteToSalesOrderResponse`, which is removed. `SalesOrderId`, `Name`, `OrderNumber` and `TotalAmount`
  have the same names on `SalesOrder`.
- **Breaking:** the state, status reason and other standard choice columns of the Sales models are enums instead of
  `int`. The values were read from a live environment's metadata and are checked against it by the integration tests.
  - `StateCode` and `StatusCode` on `Account`, `Contact`, `Lead`, `Opportunity`, `Quote` and `Incident`:
    `AccountState`/`AccountStatus`, `ContactState`/`ContactStatus`, `LeadState`/`LeadStatus`,
    `OpportunityState`/`OpportunityStatus`, `QuoteState`/`QuoteStatus`, `IncidentState`/`IncidentStatus`.
  - `Account.IndustryCode` and `Lead.IndustryCode` (`Industry`), `Lead.LeadSourceCode` (`LeadSource`),
    `Lead.PurchaseTimeFrame` (`PurchaseTimeFrame`), `Opportunity.RatingCode` (`OpportunityRating`),
    `Incident.PriorityCode` (`IncidentPriority`), `Incident.CaseOriginCode` (`CaseOrigin`) and
    `Incident.SatisfactionCode` (`CustomerSatisfaction`).
  - To migrate, compare with the enum member instead of the number (`o.StateCode == OpportunityState.Won`), or cast.
    An option an organisation added is read as its number and written with a cast, such as `(LeadStatus)100000001`.
  - `Incident.CaseTypeCode`, `Incident.SeverityCode`, `Opportunity.PriorityCode` and `Opportunity.SalesStageCode`
    stay `int?`: their shipped options are placeholders that each organisation defines.
- **Breaking:** `QualifyLeadAsync` takes `LeadStatus status = LeadStatus.Qualified` and `CloseIncidentAsync` takes
  `IncidentStatus status = IncidentStatus.ProblemSolved`, instead of `int`.
- **Breaking (binary):** `LoseOpportunityAsync` has a new `status` parameter before the cancellation token,
  `OpportunityStatus.Canceled` by default as before, so an opportunity can be lost as `OutSold`. Recompile; a call
  that passes the cancellation token by position must name it.

## 1.2.0 (2026-11-20)

Two new packages check models against an environment's metadata at design time. The client itself still never reads
metadata. See [Schema Validation](Dataverse.Fluent/docs/SCHEMA_VALIDATION.md).

### Dataverse.Fluent.Schema (new)

- `DataverseSchemaValidator.ValidateAsync(transport, assembly or types)` compares each model with `EntityDefinitions`
  and returns a `SchemaReport` of findings. Each finding has a code (`SchemaCodes`), a severity, a message, a
  suggestion where one is known, and a `SchemaFix` where the correction is mechanical. `ThrowIfAny(severity)` fails a
  test with every finding in its message. It checks:
  - tables and entity sets;
  - that each column exists, with "did you mean" suggestions;
  - that no property maps the display value of another column (`createdbyname`);
  - property types against column types (a date-only column must be `DateOnly`, money `decimal`);
  - enum members against the options of a choice column;
  - lookups: target entity sets, navigation properties, polymorphic targets, and lookups mapped as plain columns or by
    their `_x_value` name;
  - navigation properties, and the table each one's type maps;
  - columns that `SetFrom` sends but Dataverse ignores.
- A live `$select` check retrieves a random ID per model with every mapped column selected. A 404 proves Dataverse
  accepts them all. Validation sends `GET` requests only.
- Columns that exist in Dataverse but are not on a model are never reported.
- `DataverseModelScaffolder.ScaffoldAsync(transport, request)` describes how named properties of a table should be
  mapped: the column each one matches (by name, ignoring case), the type that holds it and whether a given type fits,
  lookup targets with their entity sets and navigation properties, read-only operations, and the options of a choice
  column. A property that matches no column comes back as `NotFound` with the closest names.

### Dataverse.Fluent.Tool (new)

- The `dataverse-fluent` dotnet tool. `validate <project>` builds a project and prints its models' findings, and exits
  with 1 when there are errors (or warnings, with `--warnings-as-errors`), so it can run in CI. `fix <project>` applies
  the mechanical fixes to the source, then rebuilds and checks again; `--dry-run` prints a diff instead. A fix changes
  only string-literal attribute arguments and keeps each file's encoding and line endings. It signs in with
  `DefaultAzureCredential`, or with a browser via `--interactive`.
- `scaffold <project>` fills in the project's models from the environment. For each class with `[DataverseEntity]`
  or `[EntitySet]`, a property without a mapping is matched to a column by name and gets `[DataverseColumn]` or
  `[DataverseLookup]` (with its targets), `[DataverseReadOnly]` where Dataverse does not accept a write, and a new type
  when its own cannot hold the column. `[DataverseEntity("incident")]` gets its entity set. The project is read from
  source and not built, so a model does not have to compile first; a second run changes nothing. `--enums` writes an
  enum per choice column. `scaffold --table incident --columns title,customerid --output Models/Incident.cs` writes a
  new model instead. (#4)
- `scaffold` reads the source the way the compiler does, without a restore or a build: constants, aliases and your own
  types are understood, and a name that does not resolve is taken as it is written. A property it deliberately leaves
  for `validate` (a computed property, a column mapping to a lookup's name) is listed, and `--skip Model.Property`
  leaves out a property that is not a column.
- `scaffold` and `fix` parse each edited file again before writing it. A file whose edit would break it, or leave an
  attribute on the wrong declaration, is held back with its diff printed, and the others are written; the exit code is
  2. `--force` writes it anyway.

### Dataverse.Fluent

- `DataverseEntityMapping.For<T>()` describes a type as the builders read and write it: its table and entity set, and
  for each property its kind, names, lookup targets, read-only markers, related type, and whether `SetFrom` sends it on
  create and on update. The schema validator is built on it.
- `DataverseTypeMapping.IsMapped(type)` tells whether an attribute or a registered resolver maps a type to a table. It
  reads none of the type's properties, so it does not throw for a type whose property mappings are invalid.
- Fixed: a model that hides a base class's property with `new` and a different type threw `ArgumentException` when the
  client first used it. The derived property is now the model's, as it is for System.Text.Json.

### Dataverse.Fluent.Sales

- The live tests check every Sales model with the schema validator, in place of the hand-written metadata comparison
  added in 1.1.1. No model changed.

## 1.1.1 (2026-11-20)

Each fix follows from a check against a live environment.

### Dataverse.Fluent

- Fixed: a boolean column used on its own as a condition, as in `Where(x => x.IsActive)`, `!x.IsActive` or
  `x.Age > 1 && x.IsActive`, did not filter. OData sent the bare column (`$filter=isactive`) and FetchXML the
  attribute name as text inside the `<filter>`; Dataverse accepts both and ignores them, so every record matched,
  with the flag set or not. Such a condition is now sent as `isactive eq true` (`<condition operator="eq" value="1">`
  in FetchXML), in `Query`, `Expand`, `Aggregate` and `FetchBuilder` filters. Comparisons such as
  `x.IsActive == true` were not affected. **Queries that used the bare form return fewer rows.**
- Fixed: `Set(x => x.Property, value)` ignored a `[JsonConverter]` on the property, so it could send a different value
  from `SetFrom`, batches and bulk operations, which use the converter.
- Fixed: in a FetchXML filter, a polymorphic lookup's ID compared from the left (`id == x.Customer.Id`) was sent with
  the ID as the attribute name. The comparison is now turned around, as it is for other columns.
- Changed: the HTTP pipelines the library builds no longer store cookies. Dataverse sets an `ARRAffinity` cookie on
  every response, which sent every later request from a client to the same web server; Microsoft recommends dropping
  it for parallel requests, such as bulk operations with `MaxDegreeOfParallelism`. An `HttpClient` you pass to the
  client, or a primary handler you set with `ConfigurePrimaryHttpMessageHandler`, is not changed.
- Docs: map a date-only column (Date Only behaviour, `Edm.Date`) as `DateOnly?`. Dataverse rejects a date and time
  for it with HTTP 400. Polymorphic lookups and bulk operations are now covered in Best Practices.

### Dataverse.Fluent.Sales

This release makes breaking changes to the Sales models, marked below. The package is days old, so the models are
corrected now rather than carried in their wrong form until 2.0.

- **Breaking**, fixed: `Opportunity.EstimatedCloseDate`, `Opportunity.ActualCloseDate` and `Quote.ExpiresOn` are now
  `DateOnly?` (were `DateTime?`). They are date-only columns, and Dataverse rejects a date and time for them
  (HTTP 400), so a create or update with a value failed, including `SetFrom` on a retrieved record.
- **Breaking**, fixed: `Quote.CloseDatedon` is removed. It mapped `closedatedon`, which does not exist, so it was never
  read and a request that selected, filtered or wrote it failed. The close date is the new `Quote.ClosedOn`
  (`closedon`, a `DateOnly?`).
- **Breaking:** the polymorphic lookups are now `DataverseReference?` (were read-only `Guid?`): `CustomerId` on
  `Incident`, `Opportunity` and `Quote`, `Contact.ParentCustomerId`, and `OwnerId` on every model. A read returns the
  table as well as the ID, and `Set`, `SetFrom`, batches and bulk operations write the bind for the table the
  reference points at, so `SetLookup("customerid_account", ...)` is no longer needed. Filter by ID with
  `x.CustomerId!.Id == id` (was `x.CustomerId == id`). `SetFrom` sends `OwnerId` on create only, so writing back a
  retrieved record never reassigns it; reassign with `Set(x => x.OwnerId, reference)`.
- **Breaking:** `Lead.EstimatedRevenue` is renamed `AnnualRevenue`. It maps `revenue`, the company's annual revenue,
  not the lead's estimated value; that is the new `Lead.EstimatedAmount` (`estimatedamount`).
- Fixed: `Incident.SatisfactionCode` mapped `satisfactioncode`, which does not exist; it now maps
  `customersatisfactioncode`. Before, it was never read, and a request that selected, filtered or wrote it failed.
- Fixed: columns Dataverse sets itself are marked `[DataverseReadOnly]`, so `SetFrom` no longer sends values that
  Dataverse silently ignores: `Contact.FullName`, `Lead.FullName`, `Incident.EscalatedOn` and `Quote.RevisionNumber`
  are never sent, and `Incident.TicketNumber`, `Quote.QuoteNumber` and `IsProductOverridden` on opportunity and quote
  lines are sent on create only.

## 1.1.0 (2026-11-19)

### Dataverse.Fluent

- `WithOptions` returns a client that sends Dataverse's optional request headers with every request:
  `BypassBusinessLogic` (`CustomSync`/`CustomAsync`), `BypassPluginStepIds`, `BypassPowerAutomateFlows`,
  `DetectDuplicates`, `SolutionUniqueName`, impersonation with `CallerObjectId` or `CallerSystemUserId`, and any other
  header through `Headers`. Batches built from that client carry the headers in every operation, because Dataverse
  does not apply the headers of a `$batch` request to the operations inside it.
  See [Request Options](Dataverse.Fluent/docs/REQUEST_OPTIONS.md).
- `Bulk<T>()` writes many records with `CreateMultiple`, `UpdateMultiple` and `UpsertMultiple` (by primary key or
  alternate key, including composite keys). Records are sent in chunks (`ChunkSize`, default 100), optionally in
  parallel (`MaxDegreeOfParallelism`). The `BulkResult` reports each chunk as succeeded, failed or not sent, with the
  created IDs in input order, and `ThrowIfAnyFailed()` throws `BulkOperationException`. Missing and duplicate keys are
  rejected before anything is sent. See [Bulk Operations](Dataverse.Fluent/docs/BULK_OPERATIONS.md).
- Polymorphic lookups (customer, owner, regarding) map as a `DataverseReference` (table logical name and ID) with
  `[DataverseLookup("column")]` and one `[DataverseLookupTarget(logicalName, entitySet, navigationProperty)]` per
  table. `SetFrom`, `Set`, batches and bulk operations write the bind for the table the reference points at.
  Queries, retrieves, FetchXML, delta queries and batch retrieves request the `lookuplogicalname` annotation
  automatically when a type needs it, so reads fill in the table. Filters use `x.Lookup.Id`. See
  [Lookup References](Dataverse.Fluent/docs/LOOKUP_REFERENCES.md#polymorphic-lookups).
- `DataverseLookupAttribute.TargetEntitySet` is now `string?`: it is `null` for a polymorphic lookup.
- `DataverseResponse.FromEntity(record)` and `DataverseResponse.FromEntities(records, nextLink, totalCount)` build
  responses for a test fake with records in the shape Dataverse returns them: mapped column names, lookups as
  `_x_value`, and a `DataverseReference` with its `lookuplogicalname` annotation. The builders read them back unchanged.

### Dataverse.Fluent.Testing (new package)

- `FakeDataverseTransport`, a fake transport for unit testing code that uses the client. Routes match a method and a
  path (`fake.OnGet("accounts(*)")`), optionally narrowed with `When`; the route added last wins, and a request no
  route matches throws, naming the request and the routes. Responses are queued per route: records
  (`RespondWithEntities`, `RespondWithEntity` with an ETag), creates (`RespondWithCreated`, `RespondWithBulkCreated`),
  `RespondWithNoContent`, raw JSON, Dataverse errors (`RespondWithError`, thrown as `DataverseException`) and other
  exceptions. Every request is recorded with its decoded path, query options, headers and payload.
- `$batch` requests are answered operation by operation through the same routes, with changeset rollback and
  continue-on-error behaviour as Dataverse reports it. `Operations` lists every operation, batched or not.
  See the [README](Dataverse.Fluent.Testing/README.md).

## 1.0.2 (2026-11-18)

Filter translation was checked construct by construct against a live environment. These fixes follow from it.

### Dataverse.Fluent

- Fixed: `Contains`, `StartsWith` and `EndsWith` in lambda filters (OData and FetchXML) did not escape the SQL
  wildcards Dataverse applies, so `Name.Contains("a_b")` also matched `aXb`, and `Contains("[x")` matched unrelated
  records. `%`, `_` and `[` are now escaped and the text matches literally. Use a raw `Where("...")` filter for wildcard
  patterns. **Queries that relied on the wildcards return fewer rows.**
- Fixed: `list.Contains(x.Column)` was sent as the OData `in` operator, which Dataverse rejects (HTTP 501). It is now
  sent as the equivalent `Microsoft.Dynamics.CRM.In` query function.
- Fixed: `DataverseFunctions.In`, `NotIn`, `ContainValues` and `DoesNotContainValues` failed with "Invalid JSON" when a
  value contained an apostrophe. The values are now sent as a JSON array of double-quoted strings.
- Changed: filters using arithmetic (`+`, `-`, `*`, `/`, `%`) or the string functions `ToLower`, `ToUpper`, `Trim`,
  `Length`, `Substring`, `IndexOf` and `string.Concat` were sent to Dataverse, which rejects them (HTTP 501). They now
  throw `NotSupportedException` before the request is sent, with the reason. The 1.0.0 notes listed them as supported;
  they never worked.
- Changed: `Aggregate<T>().GroupBy(...)` and the aggregate methods throw `NotSupportedException` for a lookup column,
  which OData `$apply` cannot group or aggregate by (Dataverse returned HTTP 400). Use a FetchXML aggregate instead.
- Fixed: `SetFromExcept(x => x.Lookup)` and `SetFrom(entity, "lookupcolumn")` did not exclude a lookup, because a
  lookup is written under its `@odata.bind` name rather than the name it is read by.
- Fixed: retrieving, updating, upserting, deleting or associating a record by an alternate key containing `&`, `?` or
  `+` always failed with an HTML error page, because IIS rejects these characters in a URL path. Such a request is now
  sent inside `$batch`, where it works. The caller sees the same result or `DataverseException` as from a direct
  request.
- Fixed: `SetLookupByAlternateKey` (and an annotation's "regarding" alternate key) percent-encoded the key, but a bind is
  in the JSON body, which Dataverse does not URL-decode. A key with a space, `&`, `+` or `%` was looked up literally
  (`a%20b`) and not found. The key is now written as is.
- Changed: an alternate key containing a character Dataverse cannot accept throws `ArgumentException` before anything
  is sent: `/` and `\` when addressing a record, and `/`, `\`, `#` and `?` in a bind. Dataverse rejected these
  requests anyway.
- Fixed: a query whose URL was too long, such as an `In` filter with about 700 IDs or FetchXML with about 500, failed with
  HTTP 400 or 414 and an HTML error page. A direct GET fails above about 29,700 characters, below the documented
  32,768. Such a request, and its next links and FetchXML pages, is now sent inside `$batch`, which accepts URLs of up
  to about 64,000 characters. Longer requests throw `InvalidOperationException` before sending, suggesting the query be
  split.
- Fixed: function parameters of type `Guid`, `DateTime` and `DateTimeOffset` were sent quoted, and enums as integers,
  so every such call failed with "Expression of type 'Edm.String' (or 'Edm.Int32') cannot be converted…". GUIDs and
  dates are now unquoted (dates in UTC), `DateOnly` is supported, and an enum is sent as
  `Microsoft.Dynamics.CRM.{Type}'{Member}'` (comma-separated for `[Flags]`). The C# enum's type and member names must
  match Dataverse's; an undefined value throws `ArgumentException`.
- Fixed: `Top(n).GetListAsync()` and `GetListWithCountAsync()` with `n` above 5,000 returned only 5,000 rows, with no
  sign that more existed. Dataverse returns at most 5,000 rows per response and answers a larger `$top` with a next
  link. These methods now follow the next links to return up to `n` rows.
- Fixed: `DataverseException.ActivityId` was always `null`, because it read `x-ms-activity-id`, a header Dataverse
  does not send. It now reads the request ID from `x-ms-service-request-id` (or `REQ_ID`), and for an operation that
  failed inside `$batch`, that operation's own `REQ_ID`.
- Fixed: when IIS rejected a request before it reached Dataverse, the exception message was the whole HTML error page.
  It is now a one-line message with the page title. The page is still in `RawResponse`.
- Fixed: a 401 had an empty body, so the message gave no reason. It now includes the reason from Dataverse's
  `401_Error_Reason` header.
- Fixed: a delta query with `Since(token)` reported a deleted record as a changed one, an item in `Value` with an
  empty ID, and left `Deleted` empty. Dataverse sends a deletion as a `$deletedEntity` with a bare `id`, not the
  `@removed` form the library looked for. Deletions are now in `Deleted`, with `GetEntityId()` and `Removed.Reason`.
- **Breaking:** removed `DeltaBuilder.Where`, `OrderBy`, `Top` and `Count`, and `DeltaResults.Count`. Dataverse rejects
  `$filter`, `$orderby`, `$top` and `$count` on every change-tracking query, so a delta query using them always failed
  (and `DeltaResults.Count` was never set). Filter and order the changes in code, and use `StreamAsync(pageSize)` for
  page size. This breaks semantic versioning for a patch release; the methods never worked.
- Fixed: a lambda filter with the value on the left, such as `10 < x.Employees` or `null == x.Lookup`, failed. OData
  sent `10 lt numberofemployees`, which Dataverse rejects ("The right side of the operator must be a constant value"),
  and FetchXML sent the value as the attribute name (`attribute="10"`). The comparison is now turned around
  (`numberofemployees gt 10`).
- Fixed: `ids.Contains(x.NullableColumn.Value)`, the usual way to test a nullable lookup against a list of `Guid`s,
  threw `NotSupportedException` in OData filters. FetchXML already accepted it.
- Fixed: an enum action parameter (such as `AccessRights` for `GenerateSharedLink`) was sent as its integer value,
  which Dataverse rejects ("Cannot read the value '1' as a quote"). `WithParameter` and `WithRequest` now send it by
  member name (`"ReadAccess"`, or `"ReadAccess, WriteAccess"` for flags), and an undefined value throws
  `ArgumentException`. An enum inside an object parameter, a choice column, is still sent as an integer.
- Fixed: `Annotation().CreateAsync()` without `ReturnRepresentation()` returned an `Annotation` whose `AnnotationId`
  was `Guid.Empty`. Dataverse returns no body then, and the ID in the `OData-EntityId` header was not read. It is now.
- Docs: a delta token comes only with the last page. On a table with more than 5,000 rows, an initial `ExecuteAsync()`
  returns a `NextLink` and no token; use `StreamAsync()` for the initial sync.
- Docs: an upsert by alternate key does not return the record's ID (Dataverse identifies the record by key in
  `OData-EntityId`), contrary to the previous example. Use `ReturnRepresentation()` to get it.
- The package and repository URLs point to `github.com/CraigFranchuk/Dataverse.Fluent`.

## 1.0.1 (2026-11-18)

### Dataverse.Fluent

- Fixed: `CountAsync()` on a query with a filter failed with `Could not find a property named '...' on type
  'Edm.Int32'`. It sent `{set}/$count?$filter=...`, and Dataverse applies a filter on the `/$count` segment to the
  count rather than to the records. A filtered count now requests one row with `$count=true` and returns
  `@odata.count`. A count without a filter still uses `/$count`.

## 1.0.0 (2026-11-16)

The first release.

### Dataverse.Fluent

#### Queries

- `Query<T>()` with lambda filters translated to OData: comparison, logical and arithmetic operators, string
  functions, `in`, null checks, navigation paths, and the Dataverse query functions through `DataverseFunctions`.
  Values that do not depend on the record are evaluated on the client; an expression with no OData translation throws
  `NotSupportedException` rather than sending a different query.
- `Select`, `OrderBy` and `Expand` (with nested options) from lambdas or raw OData; `Top`, `PageSize`, `Count`.
- Paging with `GetPagedAsync`/`GetNextPageAsync`, `GetAllAsync` and `StreamAsync`, following `@odata.nextLink` and
  re-sending `odata.maxpagesize` on every page.
- `CountAsync`, `GetListWithCountAsync`, and server-side aggregation with `Aggregate<T>()` (`$apply`).

#### Single records

- Create, retrieve, update, upsert and delete by ID or alternate key (including composite keys).
- `UpdateAsync` always sends `If-Match`, so it never creates a record; ETag concurrency with `WithETag`.
- Upsert strategies: `Upsert`, `PreventUpdate`, `PreventCreate` and `IfUnmodifiedSince`. `UpsertAsync` returns the
  record's ID and, with a representation, whether it was created.
- `CreateAsync` returns the new ID from `OData-EntityId`. `ReturnRepresentation()`, optionally with `$select`, and
  `ReturnMinimal()`.
- `RetrieveWithMetadataAsync` surfaces the ETag and formatted values without modelling annotations on the POCO.
- Typed read and write stages, so options that do not apply to an operation do not compile.

#### Mapping

- `[DataverseEntity]` (table logical name and entity set) and `[EntitySet]`; `[DataverseColumn]` or
  `[JsonPropertyName]` for columns, with a lowercase fallback.
- `[DataverseLookup]`: a lookup read, selected and filtered as `_x_value` and written as `@odata.bind`.
- Navigation properties are read from `$expand` and never written, so a retrieved record can be written back.
- `SetFrom` leaves out `null` properties and those marked `[DataverseReadOnly]` for the operation.
- `IDataverseNameResolver` for mapping generated types without the library's attributes.

#### Batches and related records

- `Batch()` with transactional changesets, standalone GETs, Content-ID references between operations in a changeset,
  continue-on-error, and per-operation results that report rolled-back siblings.
- `BatchBuilder.Add` accepts a request from any builder (`ToCreateRequest`, `ToUpsertRequest`, `ToDeleteRequest`,
  `ActionBuilder.ToRequest`, ...).
- Deep insert, and associating or disassociating records through collection- and single-valued navigation properties.

#### More of the Web API

- FetchXML through `FetchBuilder<T>()` or raw XML, with automatic paging-cookie paging.
- Delta queries (change tracking) with `Delta<T>()`.
- Bound and unbound actions and functions.
- Notes and file attachments with `Annotation()`.

#### Transport, authentication and resilience

- Authentication with any `TokenCredential` or a token delegate; tokens are cached until shortly before they expire
  and refreshed when Dataverse rejects them.
- Write-safe retries: GET requests on transient failures, writes only on HTTP 429 or when the connection could not be
  established, so a write is never applied twice. `Retry-After` is honoured, with a circuit breaker and timeouts sized
  for Dataverse. Configurable through `DataverseResilienceOptions`.
- Dependency injection with `AddDataverseClient`, multiple environments with `AddKeyedDataverseClient` and
  `IDataverseClientFactory`, options bound from configuration and validated at startup.
- `IDataverseTransport`, a one-method interface every builder sends through, for test fakes and decorators;
  `DataverseHttpTransport` is the HTTP implementation.
- `DataverseException` with the HTTP status, Dataverse error code, activity ID and inner error.
- `DataverseResponse` bodies can be read more than once, so a transport decorator can inspect a response before the
  builder reads it.
- Logging through `ILogger`, and OpenTelemetry traces and metrics. Request URLs are logged without their query string
  unless `IncludeQueryInTelemetry` is set.

### Dataverse.Fluent.Sales

- Mapped models for account, contact, lead, opportunity, opportunity product, quote, quote detail and case, with their
  single-table lookups mapped.
- `SalesClient` with `QualifyLeadAsync`, `WinOpportunityAsync`, `LoseOpportunityAsync`,
  `CalculateOpportunityPriceAsync`, `CalculateQuotePriceAsync`, `CloseIncidentAsync` and
  `ConvertQuoteToSalesOrderAsync`.
- `AddDynamicsSalesClient` and `AddKeyedDynamicsSalesClient` for dependency injection.

### Requirements

- .NET 10 or later. The unit tests run on .NET 10 and .NET 11.
- Not compatible with Native AOT or trimming: serialization and name resolution use reflection.
