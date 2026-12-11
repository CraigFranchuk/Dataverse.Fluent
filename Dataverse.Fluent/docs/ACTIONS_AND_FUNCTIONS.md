# Actions and Functions

Dataverse exposes operations beyond create, read, update and delete as *actions* and *functions*.

| | Actions | Functions |
|--|---------|-----------|
| HTTP method | POST | GET |
| Side effects | May change data | Read only |
| Parameters | JSON body | Query string (sent as parameter aliases) |
| Builder | `Action<TRequest, TResponse>(name)` | `Function<TResponse>(name)` |

Either kind can be *unbound* (called on its own) or *bound* to a record (`ForEntity<T>(id)`). Whether an operation is
an action or a function, and whether it is bound, is fixed by Dataverse: check the
[Web API action](https://learn.microsoft.com/power-apps/developer/data-platform/webapi/reference/actions) and
[function](https://learn.microsoft.com/power-apps/developer/data-platform/webapi/reference/functions) references or the
environment's `$metadata`. Calling one the wrong way returns 404.

Request and response types are plain classes. Parameter names are case-sensitive and usually PascalCase, so map
them with `[JsonPropertyName]` or name the properties to match.

## Dynamics 365 actions that are already typed

The `Dataverse.Fluent.Sales` package has these actions typed, with their request classes, so they need no request
class or action name of your own: `QualifyLead`, `WinOpportunity`, `LoseOpportunity`, `CalculatePrice`, `WinQuote`,
`CloseQuote`, `ConvertQuoteToSalesOrder`, `FulfillSalesOrder`, `CancelSalesOrder`, `ConvertSalesOrderToInvoice` and
`CloseIncident`.

Resolving a Customer Service case is in that package too: `CloseIncident`, with `CloseIncidentRequest`,
`IncidentResolutionRecord` and `IncidentStatus`.

```csharp
var sales = new SalesClient(client);

await sales.CloseIncident(caseId, "Fixed by restart").ExecuteAsync();
```

Each one is sent with `ExecuteAsync()` or queued in a batch with `ToRequestAsync()`; see
[In a batch](#in-a-batch) and the package's
[README](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent.Sales/README.md).

## Response types

The response type decides how the response is read, for actions and functions alike:

| Response type | Read from |
|---------------|-----------|
| A class, e.g. `WhoAmIResponse` | The response object |
| A collection (`List<T>`, `T[]`) or a single value (`int`, `string`, `Guid`) | The response's `value` property, where Dataverse puts a collection or a single value |
| `JsonObject`, `JsonElement` or `object` | The response as raw JSON (`object` gives a `JsonElement`) |

```csharp
// systemusers(<id>)/Microsoft.Dynamics.CRM.RetrieveUserQueues(...) answers {"@odata.context": ..., "value": [...]}
List<Queue>? queues = await client.ForEntity<SystemUser>(userId)
    .Function<List<Queue>>("RetrieveUserQueues").WithParameter("IncludePublic", true).ExecuteAsync();
```

The result is `null` (or the type's default) when the response has no body or is an empty object, which Dataverse
returns for an action without a result. A response that cannot be read as the type throws `JsonException` naming the
operation and the type.

## Unbound functions

```csharp
public class WhoAmIResponse
{
    public Guid UserId { get; set; }
    public Guid BusinessUnitId { get; set; }
    public Guid OrganizationId { get; set; }
}

var me = await client.Function<WhoAmIResponse>("WhoAmI").ExecuteAsync();
```

Parameters are added with `WithParameter(name, value)`. Strings, characters, numbers, booleans, GUIDs, dates (in UTC,
unquoted), `DateOnly` and `TimeOnly` are written as OData literals; any other object, such as a string array, is sent
as JSON. NaN and infinity throw `NotSupportedException`.

A record is passed as a `DataverseReference`, for functions and actions alike: `DataverseReference.To<Account>(id)`
for a mapped type, or `new DataverseReference("campaign", id)` for any table. The library sends what Dataverse needs to
find the record (its table and its primary key), so no OData is written by hand. A property of a request class can be a
`DataverseReference` too.

```csharp
var account = await client.Function<RollupAccount>("CalculateRollupField")
    .WithParameter("Target", DataverseReference.To<Account>(accountId))
    .WithParameter("FieldName", "opendeals")
    .ExecuteAsync();
```

The primary key column is not always `<table>id` (a task's is `activityid`), so the library reads it from the
environment's metadata the first time a table is passed, and keeps it for that environment. That is one extra request per
table, made by `ExecuteAsync` or `ToRequestAsync`. A table the environment does not have throws
`InvalidOperationException` naming the parameter and the table. A reference read without its table (a lookup read
without its `lookuplogicalname` annotation) throws `ArgumentException` when it is passed.

An enum parameter is written as its Dataverse enum member, `Microsoft.Dynamics.CRM.{Type}'{Member}'`; Dataverse rejects
the integer value. Declare a C# enum with the same type and member names as the Dataverse enum, and mark it `[Flags]`
when Dataverse's is (a combination is sent as `'Entity,Attributes'`):

```csharp
[Flags]
public enum EntityFilters { Entity = 1, Attributes = 2, Privileges = 4, Relationships = 8 }

// RetrieveEntity(EntityFilters=@p1,...)?@p1=Microsoft.Dynamics.CRM.EntityFilters'Entity,Attributes'
var account = await client.Function<JsonObject>("RetrieveEntity")
    .WithParameter("EntityFilters", EntityFilters.Entity | EntityFilters.Attributes)
    .WithParameter("LogicalName", "account")
    .WithParameter("MetadataId", Guid.Empty)
    .WithParameter("RetrieveAsIfPublished", false)
    .ExecuteAsync();
```

## Bound functions

```csharp
// systemusers(<id>)/Microsoft.Dynamics.CRM.RetrieveUserPrivileges
var privileges = await client
    .ForEntity<SystemUser>(userId)
    .Function<RetrieveUserPrivilegesResponse>("RetrieveUserPrivileges")
    .ExecuteAsync();
```

`ForEntity<T>(id)` takes the entity set from `T`'s mapping; pass it explicitly for an unmapped type:
`ForEntity<object>(userId, "systemusers")`.

## Unbound actions

Pass the parameters as a request object, or one at a time:

```csharp
public class WinOpportunityRequest
{
    public OpportunityClose? OpportunityClose { get; set; }
    public int Status { get; set; }
}

public class OpportunityClose
{
    [JsonPropertyName("subject")]
    public string? Subject { get; set; }

    [JsonPropertyName("opportunityid@odata.bind")]
    public string? Opportunity { get; set; }
}

await client.Action<WinOpportunityRequest>("WinOpportunity")
    .WithRequest(new WinOpportunityRequest
    {
        Status = 3,
        OpportunityClose = new() { Subject = "Won", Opportunity = $"/opportunities({opportunityId})" }
    })
    .ExecuteAsync();

// The same, parameter by parameter
await client.Action<WinOpportunityRequest>("WinOpportunity")
    .WithParameter(r => r.Status, 3)
    .WithParameter(r => r.OpportunityClose, new OpportunityClose { Subject = "Won", Opportunity = $"/opportunities({opportunityId})" })
    .ExecuteAsync();
```

`WithParameter(r => r.Property, value)` uses the name the serializer writes for the property and a `[JsonConverter]`
on it, so it sends what `WithRequest` sends.

`Action<TRequest>(name)` is for an action that returns nothing. For one that returns a value, name the response type
as well: `Action<TRequest, TResponse>(name)`.

An action with a few parameters does not need a request class. `Action(name)` takes them by name, exactly as the
action declares them:

```csharp
await client.Action("new_Recalculate").WithParameter("Mode", 2).ExecuteAsync();

var score = await client.Action("new_Score").WithParameter("Mode", 2).ExecuteAsync<ScoreResult>();
```

An enum parameter is written by member name, as Dataverse requires (it rejects the integer): `"ReadAccess"`, or
`"ReadAccess, WriteAccess"` for a `[Flags]` combination. As for functions, the C# enum's member names must match the
Dataverse enum's. This applies to a parameter that is itself an enum or a list of enums. An enum inside an object
parameter (a choice column of a record) is still written as its integer value.

```csharp
[Flags]
public enum AccessRights { None = 0, ReadAccess = 1, WriteAccess = 2 }

var link = await client.Action<SharedLinkRequest, SharedLinkResponse>("GenerateSharedLink")
    .WithParameter(p => p.Target, DataverseReference.To<Account>(accountId))
    .WithParameter(p => p.SharedRights, AccessRights.ReadAccess)
    .ExecuteAsync();
```

Dates can be of any `DateTime` kind: Dataverse reads a value without an offset as UTC, whatever the user's time zone.

## Bound actions

```csharp
// leads(<id>)/Microsoft.Dynamics.CRM.QualifyLead
var created = await client
    .ForEntity<Lead>(leadId)
    .Action<QualifyLeadRequest, JsonObject>("QualifyLead")
    .WithRequest(new QualifyLeadRequest { CreateAccount = true, CreateContact = true, CreateOpportunity = false, Status = 3 })
    .ExecuteAsync();
```

A `JsonObject` response type gives the raw response when it does not map neatly to a class; QualifyLead returns a
collection of the created records. `Dataverse.Fluent.Sales` reads it as a `QualifyLeadResponse`, whose
`CreatedEntities` are the created records as `DataverseReference` values:
`QualifyLeadResponse qualified = await sales.QualifyLead(leadId).ExecuteAsync();`

## In a batch

`ToRequestAsync()` builds an action's or a function's request without sending it, so it can run inside a batch. It is
asynchronous because a record parameter may need its table's primary key read first (see above); with no record
parameter it sends nothing. An action joins the current changeset; a function is a GET, so it is added at the top level
of the batch:

```csharp
var win = await client.Action<WinOpportunityRequest>("WinOpportunity").WithRequest(request).ToRequestAsync();
var count = await client.Function<JsonObject>("RetrieveTotalRecordCount").WithParameter("EntityNames", new[] { "account" }).ToRequestAsync();

var result = await client.Batch().Add(win).Add(count).ExecuteAsync();
```

A response that is a class, or raw JSON (`JsonObject`), is read from its operation with
`result[reference].GetEntity<TResponse>()`, where the reference is the one `Add(request, out reference)` gives. It is
`null` when the operation has no body, or an empty object (`{}`), which Dataverse returns for an action without a
result, as a direct call reads it. The `value` property is not unwrapped as it is on a direct call: a collection response is
read with `GetEntities<T>()`, and a single value from the `value` property of `Body`.

The actions of `Dataverse.Fluent.Sales` are queued the same way, without naming the action or building its request:

```csharp
// Update a case, then resolve it, in one changeset
await client.Batch()
    .Add(client.Entity<Incident>(caseId).Set(i => i.Description, "Restarted the service").ToUpdateRequest())
    .Add(await sales.CloseIncident(caseId, "Fixed by restart").ToRequestAsync())
    .ExecuteOrThrowAsync();
```

A parameter can name a record that an earlier operation of the same changeset creates, with its reference
(`"incidentid@odata.bind": "$1"`). Dataverse resolves it (checked 2026-12-10, #376: a case created and resolved by
`CloseIncident` in one changeset). A property of a request class can be a `BatchReference`, which is written as its token
(`[JsonPropertyName("incidentid@odata.bind")] public BatchReference? Incident { get; set; }`). The request means something
only inside that changeset, so `ExecuteAsync()` refuses to send it on its own, and `Batch().Add(request)` refuses it unless
the operation it names is in the current changeset:

```csharp
var batch = client.Batch().Add(client.Entity<Incident>().Set(i => i.Title, "Printer").ToCreateRequest(), out var created);
batch.Add(await sales.CloseIncident(new CloseIncidentRequest
{
    IncidentResolution = new IncidentResolutionRecord { Subject = "Fixed", IncidentReference = created },
    Status = (int)IncidentStatus.ProblemSolved
}).ToRequestAsync());
```

Checked against a live environment (2026-12-10, #384): an action after a write in the same changeset runs, and the
write is rolled back when the action fails; an action bound to a record (`QualifyLead`) or to a collection
(`FulfillSalesOrder`) runs in a changeset; and a batched action answers with its response body, honouring the `Prefer`
header of its own operation.

## Errors

A failed call throws `DataverseException`. A 404 usually means the name is wrong, or the operation was called as the
wrong kind (an action as a function, or unbound instead of bound); a 400 means a parameter is missing or has the
wrong type. See [Error Handling](ERROR_HANDLING.md).
