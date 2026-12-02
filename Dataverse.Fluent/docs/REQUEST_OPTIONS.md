# Request Options

Dataverse changes how a request is processed when it carries certain headers. These headers can bypass custom
business logic, impersonate another user, turn on duplicate detection, or add solution components to a solution.
`WithOptions` returns a client that sends them with every request:

```csharp
var loader = client.WithOptions(o =>
{
    o.BypassBusinessLogic = BusinessLogicBypass.CustomSync | BusinessLogicBypass.CustomAsync;
    o.BypassPowerAutomateFlows = true;
});

await loader.Batch()
    .AddCreate(new Account { Name = "Contoso" })
    .AddCreate(new Account { Name = "Fabrikam" })
    .ExecuteAsync();
```

The original client is not changed. The returned client shares its transport, so it is cheap to create and needs no
disposal. Do not use it after the original client is disposed.

## Options

| Property | Header | Effect |
|----------|--------|--------|
| `BypassBusinessLogic` | `MSCRM.BypassBusinessLogicExecution` | Skips custom synchronous (`CustomSync`) and/or asynchronous (`CustomAsync`) plug-ins and workflows. Requires `prvBypassCustomBusinessLogic`. |
| `BypassPluginStepIds` | `MSCRM.BypassBusinessLogicExecutionStepIds` | Skips only the listed plug-in steps (three by default). Requires `prvBypassCustomBusinessLogic`. |
| `BypassPowerAutomateFlows` | `MSCRM.SuppressCallbackRegistrationExpanderJob: true` | Skips triggering Power Automate flows. Flow owners are not notified. |
| `DetectDuplicates` | `MSCRM.SuppressDuplicateDetection: false` | Makes a create or update that matches a duplicate detection rule fail with HTTP 412. The Web API does not detect duplicates by default. |
| `SolutionUniqueName` | `MSCRM.SolutionUniqueName` | Adds created or updated solution components to this unmanaged solution. |
| `CallerObjectId` | `CallerObjectId` | Impersonates the user with this Microsoft Entra object ID. Requires `prvActOnBehalfOfAnotherUser`. |
| `CallerSystemUserId` | `MSCRMCallerID` | Impersonates the user with this `systemuserid`. This is the legacy header; prefer `CallerObjectId`. |
| `Headers` | any | Other headers, such as one added to Dataverse after this release. |

Bypassing business logic never skips logic in solutions published by Microsoft, and it does not stop Power Automate
flows. See Microsoft's [Bypass custom Dataverse logic](https://learn.microsoft.com/power-apps/developer/data-platform/bypass-custom-business-logic)
and [Impersonate another user](https://learn.microsoft.com/power-apps/developer/data-platform/impersonate-another-user).

The `tag` and `partitionid` optional parameters go in the query string, not a header, so these options do not cover
them.

## Preferences

`Prefer` is a list of preferences, and most builders send some of their own: a page size, annotations,
`return=representation`. A `Prefer` value in `Headers` is joined with them, not replaced by them:

```csharp
var annotated = client.WithOptions(o => o.Headers["Prefer"] = "odata.include-annotations=\"*\"");

await annotated.Query<Account>().GetAllAsync(pageSize: 100);
// Prefer: odata.include-annotations="*",odata.maxpagesize=100
```

When the request and the options name the same preference, the request's value is sent. The exception is
`odata.include-annotations`, where the two lists are united, so a builder that asks for the annotations it reads does
not take away the ones you asked for.

## Impersonation

```csharp
var asUser = client.WithOptions(o => o.CallerObjectId = userObjectId);

var created = await asUser.Entity<Account>().Set(a => a.Name, "Created on behalf of a user").CreateAsync();
```

The record's `createdby` is the impersonated user, and `createdonbehalfby` is the calling user. Reads run with the
impersonated user's security as well, so they return only the records that user can see.

## Batches

A batch built from a client returned by `WithOptions` carries the headers on the batch request itself and in every
operation, because Dataverse reads them from different places:

| Option | Read from |
|---|---|
| `CallerObjectId`, `CallerSystemUserId` | The batch request only, and then applied to every operation. Ignored in an operation. |
| `DetectDuplicates`, `SolutionUniqueName` | Each operation only. Ignored on the batch request. |
| `BypassBusinessLogic`, `BypassPowerAutomateFlows` | Sent in both places. Dataverse reads the flows option in an operation; which copy takes effect has not been observed. |

A batch therefore acts for one user. An operation you add with `Batch().Add(request)` cannot set `CallerObjectId` or
`MSCRMCallerID` itself: `Add` throws `ArgumentException`, since Dataverse would ignore it. Send that operation on its
own, or in a batch from a client that impersonates its user.

Any other header that an operation sets itself takes precedence over the same header from the options:

```csharp
var request = loader.Entity<WebResource>().SetFrom(resource).ToCreateRequest();
request.Headers["MSCRM.SolutionUniqueName"] = "OtherSolution"; // only this operation

await loader.Batch().Add(request).ExecuteAsync();
```

The same holds for a request the client sends inside `$batch` on its own: a query whose URL is too long for a direct
request, or a record addressed by a key containing `&`, `?` or `+`.

### With a transport of your own

The options still reach every operation when you wrap the client's transport in one of your own, such as an auditing
decorator, on either side of `WithOptions`:

```csharp
var asUser = client.WithOptions(o => o.CallerObjectId = userObjectId);
var audited = new DataverseClient(new AuditingTransport(asUser.Transport));

await audited.Batch().AddCreate(account).ExecuteAsync(); // created as the impersonated user
```

For this to work, your transport must pass the `Content` of a request on as it received it. If it replaces the body of
a `$batch` request, for example with the text it read from it, the options are sent on the batch request only.

## Combining options

On a client returned by `WithOptions`, the delegate of `WithOptions(o => ...)` receives a copy of that client's
options. Add to them, change them, or turn them off:

```csharp
var importer = client.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync);
var importAsUser = importer.WithOptions(o => o.CallerObjectId = userObjectId);          // bypass and impersonate
var asUser = importAsUser.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.None); // impersonate only
var plain = asUser.WithOptions(o => o.CallerObjectId = null);                            // no options
```

To turn an option off, set it back to its default: `BusinessLogicBypass.None`, `false`, `null`,
`BypassPluginStepIds.Clear()`, or `Headers.Remove(name)`. A request acts for one user, so setting either impersonation
ID clears the other. The client the delegate's options came from is not changed.

`WithOptions(DataverseRequestOptions)` is different: the returned client sends exactly the options you pass, and an
option you leave unset is not sent, impersonation included.

If you wrap a client's transport in one of your own, the options set beneath it cannot be seen, so a later
`WithOptions` starts from empty options and cannot turn them off; its headers are sent over them, the newer value
winning where both set one.

The options are read once, so changing a `DataverseRequestOptions` instance after the call does not affect the
client. The options are validated when `WithOptions` is called. It throws `ArgumentException` in these cases:

- An ID is `Guid.Empty`.
- A header name is not a valid HTTP token, or a value is not printable ASCII (a line break, another control
  character, or a character such as `é`). This applies to `SolutionUniqueName` too.
- A header in `Headers` is one that a property sets, such as `CallerObjectId`, whether or not the property is set.
- A header in `Headers` is one the client sets for each request itself: `Authorization`, `Accept`, `If-Match`,
  `If-None-Match`, `Content-ID`, a content header such as `Content-Type` or `Content-Length`, or a connection header
  such as `Host` or `Transfer-Encoding`. The message says what to use instead, such as `WithETag` for `If-Match`.

## Dependency injection

A registered `IDataverseClient` can be scoped where it is used:

```csharp
public class AccountImporter(IDataverseClient dataverse)
{
    private readonly IDataverseClient _loader =
        dataverse.WithOptions(o => o.BypassBusinessLogic = BusinessLogicBypass.CustomSync);

    public async Task ImportAsync(IEnumerable<Account> accounts)
    {
        var batch = _loader.Batch();
        foreach (var account in accounts)
            batch.AddCreate(account);

        (await batch.ExecuteAsync()).ThrowIfAnyFailed();
    }
}
```
