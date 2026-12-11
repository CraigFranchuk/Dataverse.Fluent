# Dataverse.Fluent.Sales

Typed helpers for Dynamics 365 Sales, and Customer Service cases, built on
[Dataverse.Fluent](https://github.com/CraigFranchuk/Dataverse.Fluent).

- **Entity models** for accounts, contacts, leads, opportunities, quotes, orders, invoices, their line items,
  products, price lists and cases, with the Dataverse logical names already mapped. The properties are virtual, so
  you can inherit from a model to add your organisation's custom columns.
- **`SalesClient`**, which builds the actions: `QualifyLead`, `WinOpportunity`, `LoseOpportunity`, `WinQuote`,
  `CloseQuote`, `ConvertQuoteToSalesOrder`, `FulfillSalesOrder`, `CancelSalesOrder`, `ConvertSalesOrderToInvoice`,
  `CloseIncident` (to resolve a case) and the price calculations (`CalculatePrice`, `CalculateOpportunityPrice`,
  `CalculateQuotePrice`). Each one is sent with `ExecuteAsync()`, or queued in a batch with `ToRequestAsync()`.

## Usage

```csharp
services.AddDataverseClient("https://yourorg.api.crm.dynamics.com/api/data/v9.2", new DefaultAzureCredential());
services.AddDynamicsSalesClient();

public class LeadService(SalesClient sales)
{
    public Task QualifyAsync(Guid leadId, CancellationToken ct = default) => sales.QualifyLead(leadId).ExecuteAsync(ct);
}
```

A `SalesClient` method builds its action and sends nothing: `ExecuteAsync` sends it. A call without it, such as
`sales.QualifyLead(leadId);`, compiles and does nothing, as with every builder of the client.

An action is used once. After `ExecuteAsync`, including one that failed, or `ToRequestAsync`, a second call on the same
action throws `InvalidOperationException`. Call the `SalesClient` method again for another request, and for a retry:
`() => sales.QualifyLead(leadId).ExecuteAsync(ct)`.

`QualifyLead` returns the records it created:

```csharp
QualifyLeadResponse qualified = await sales.QualifyLead(leadId, createAccount: false).ExecuteAsync();

foreach (DataverseReference created in qualified.CreatedEntities)
    Console.WriteLine($"{created.LogicalName} {created.Id}");
```

### Quote to invoice

```csharp
await sales.WinQuote(quoteId).ExecuteAsync();                         // the quote must be active
SalesOrder order = await sales.ConvertQuoteToSalesOrder(quoteId).ExecuteAsync();
Invoice invoice = await sales.ConvertSalesOrderToInvoice(order.SalesOrderId).ExecuteAsync();
await sales.FulfillSalesOrder(order.SalesOrderId, status: SalesOrderStatus.Partial).ExecuteAsync();
```

The conversions return the created record as a model, and throw `JsonException` when the response holds no record.
Pass `columns` to return only the columns you need. Invoicing an order leaves it active, so it can be fulfilled
afterwards, as here.

### Cases

`CloseIncident` resolves a Customer Service case. It writes the resolution record and sets the case's status:

```csharp
await sales.CloseIncident(caseId, "Fixed by restart", timeSpent: 30).ExecuteAsync();
```

`subject` defaults to "Case Resolved" and `status` to `IncidentStatus.ProblemSolved`. The request form,
`CloseIncident(CloseIncidentRequest)`, takes an `IncidentResolutionRecord` and the status as its number.

### Parameters the short forms do not offer

Each action also has an overload that takes its request object, which carries the parameters the short form leaves
out. The short form calls it, so both send the same request:

```csharp
// Qualify a lead for an account that already exists
await sales.QualifyLead(leadId, new QualifyLeadRequest
{
    CreateOpportunity = true,
    Status = (int)LeadStatus.Qualified,
    OpportunityCustomerId = DataverseReference.To<Account>(accountId)
}).ExecuteAsync();

// Convert an active quote and close it as won in the same call
await sales.ConvertQuoteToSalesOrder(new ConvertQuoteToSalesOrderRequest
{
    QuoteId = quoteId,
    ColumnSet = new ColumnSetPayload { AllColumns = true },
    QuoteCloseDate = DateTimeOffset.UtcNow,
    QuoteCloseStatus = (int)QuoteStatus.Won
}).ExecuteAsync();
```

The request classes keep `Status` as an `int`, because that is what the actions take; cast the enum. A record parameter
is a `DataverseReference`, and a close record names the record it closes by its ID (`OpportunityId`, `QuoteId`,
`SalesOrderId`, `IncidentId`). The parameters an action needs (`Status`, the close record and the record it closes, the
ID of the quote or order to convert) are `required`, so a request that leaves one out does not compile. A null
request throws `ArgumentNullException`, and a `DataverseReference` without its table `ArgumentException`, from the
`SalesClient` call itself, before anything is sent.

### In a batch

`ToRequestAsync()` builds the request `ExecuteAsync()` would send, without sending it, so any action can join a
batch's changeset. To update a case and then resolve it, atomically:

```csharp
await client.Batch()
    .Add(client.Entity<Incident>(caseId).Set(i => i.Description, "Restarted the service").ToUpdateRequest())
    .Add(await sales.CloseIncident(caseId, "Fixed by restart").ToRequestAsync())
    .ExecuteOrThrowAsync();
```

An action's response is read from its operation, with `GetEntity<T>()`:

```csharp
var result = await client.Batch()
    .Add(await sales.QualifyLead(leadId).ToRequestAsync(), out var qualify)
    .Add(await sales.ConvertQuoteToSalesOrder(quoteId).ToRequestAsync(), out var convert)
    .ExecuteAsync();
result.ThrowIfAnyFailed();

QualifyLeadResponse? created = result[qualify].GetEntity<QualifyLeadResponse>();
SalesOrder? order = result[convert].GetEntity<SalesOrder>();
```

- The action is not sent until the batch's `ExecuteAsync`. Building its request sends nothing, except the metadata read
  below.
- The case must already exist: `CloseIncident` names it by its ID, so it cannot resolve a case that an earlier
  operation of the same batch creates.
- `ToRequestAsync` is awaited because a record parameter (the `Target` of a price calculation, the optional references
  of `QualifyLead`, the `ProcessInstanceId` of a conversion) may need one metadata read, for its table's primary key.
  `CloseIncident` and the other actions without one read nothing.
- A response read from a batch is nullable: `GetEntity<T>()` returns `null` for an operation without a body, or with an
  empty object (`{}`), as a direct call reads them. A direct conversion throws `JsonException` for such a response; a
  batched one leaves you `null` to handle, such as `result[convert].GetEntity<SalesOrder>() ?? throw ...`.
- The record a close action names can be one an earlier operation of the same changeset creates: set the `...Reference`
  property of its record (`IncidentResolutionRecord.IncidentReference`, `OpportunityCloseRecord.OpportunityReference`,
  `QuoteCloseRecord.QuoteReference`, `OrderCloseRecord.SalesOrderReference`) to the `BatchReference` the batch returned, and
  leave its `...Id` empty. Naming the record both ways, or neither, throws when the request is built. The request cannot be
  sent on its own, and `Add` refuses it unless that operation is in the current changeset. Checked 2026-12-10: a case
  created and resolved by `CloseIncident` in one changeset.
- Checked against a live environment (2026-12-10): `CloseIncident` after an update in one changeset applies both, and
  the update is rolled back when the action fails; `QualifyLead` and `FulfillSalesOrder` run in a changeset; a batched
  `QualifyLead` answers with its created records, and a batched conversion with the order or invoice it created, with
  the table of its customer.

### Changing an action everywhere

The methods are virtual. To change an action everywhere, derive from `SalesClient` and override the overload that
takes the request:

```csharp
public class MySalesClient(IDataverseClient dataverse) : SalesClient(dataverse)
{
    public override SalesAction<QualifyLeadResponse> QualifyLead(Guid leadId, QualifyLeadRequest request)
    {
        request.SourceCampaignId = new DataverseReference("campaign", CampaignId);
        return base.QualifyLead(leadId, request);
    }
}
```

The short form calls that overload, and the action it returns is the one sent or queued, so the override applies to
`ExecuteAsync()` and to the request `ToRequestAsync()` builds for a batch. An override can change the request; it
cannot wrap the send or replace the response, because a `SalesAction` is created only by `SalesClient`.

Register it in place of the default: `services.AddScoped<SalesClient>(sp => new MySalesClient(sp.GetRequiredService<IDataverseClient>()))`.
`AddDynamicsSalesClient` adds its registration only when there is none, so the order of the two calls does not matter.

### Testing

Test code that uses `SalesClient` with the fake transport of
[Dataverse.Fluent.Testing](https://www.nuget.org/packages/Dataverse.Fluent.Testing):
`new SalesClient(fake.CreateClient())`. A mocking library cannot stand in for it, because a mock cannot construct the
`SalesAction` a method returns.

### Everything else

Anything the helpers do not cover is available through `SalesClient.Dataverse`, the underlying
`IDataverseClient`. The models carry their table mapping, so `sales.Dataverse.Query<Account>()` and
`FetchBuilder<OpportunityProduct>()` need no entity set or logical name.

Single-table lookups (`Account.PrimaryContactId`, `Opportunity.ParentAccountId`, ...) are mapped with
`[DataverseLookup]`, so `SetFrom` writes them as `@odata.bind`. The polymorphic customer and owner lookups
(`CustomerId`, `Contact.ParentCustomerId`, `OwnerId`) are `DataverseReference` properties: a read returns the table
and the ID, and a write binds to whichever table the reference points at. Filter them by ID with
`x.CustomerId!.Id == id`.

```csharp
await sales.Dataverse.Entity<Incident>()
    .SetFrom(new Incident { Title = "Printer jam", CustomerId = DataverseReference.To<Account>(accountId) })
    .CreateAsync();
```

`SetFrom` sends `OwnerId` when it creates a record but not when it updates one, so writing back a retrieved record never
reassigns it. Reassign a record explicitly with `Set(x => x.OwnerId, new DataverseReference("team", teamId))`.

State, status reason and the other standard choice columns are enums with the values Dynamics 365 Sales ships:
`LeadState` and `LeadStatus`, `OpportunityState`, `OpportunityStatus` and `OpportunityRating`, `QuoteState`,
`SalesOrderStatus`, `InvoiceState`, `ProductState`, `PaymentTerms`, `ShippingMethod`, `IncidentStatus`,
`IncidentPriority`, `CaseOrigin`, `LeadSource`, `Industry` and so on. They are read and written as
the option's number, and filters send the number:

```csharp
var open = await sales.Dataverse.Query<Opportunity>()
    .Where(o => o.StateCode == OpportunityState.Open && o.RatingCode == OpportunityRating.Hot)
    .GetAllAsync();

await sales.LoseOpportunity(opportunityId, status: OpportunityStatus.OutSold).ExecuteAsync();
```

An option your organisation added has no enum member. It is still read, as its number, and you write it with a cast:
`(LeadStatus)100000001`. `Incident.CaseTypeCode`, `Incident.SeverityCode`, `Opportunity.PriorityCode` and
`Opportunity.SalesStageCode` stay `int?`, because their options are placeholders that each organisation defines.

`StateCode` and `StatusCode` are nullable, so a record read without them has neither. `SetFrom` writes a status reason
that is set: on a create, one of the state a new record starts in, such as `LeadStatus.Contacted`. It never writes the
state, which Dataverse sets on a new record and changes through the table's action (`WinOpportunity`, `CloseIncident`
and the other `SalesClient` methods). Where Dataverse allows a plain update to change it, set both explicitly:
`Set(q => q.StateCode, QuoteState.Active).Set(q => q.StatusCode, QuoteStatus.InProgressActive)`.

Date-only columns (`Opportunity.EstimatedCloseDate` and `ActualCloseDate`, `Quote.ExpiresOn` and `ClosedOn`,
`Invoice.DueDate`, `Product.ValidFromDate` and `ValidToDate`) are
`DateOnly?`, the only form Dataverse accepts for them. Columns Dataverse sets itself, such as `FullName`, the quote's
revision number and the case and quote numbers after creation, are marked `[DataverseReadOnly]`, so `SetFrom` on a
retrieved record does not send values Dataverse would silently ignore. The models are checked against a live
environment with [Dataverse.Fluent.Schema](https://www.nuget.org/packages/Dataverse.Fluent.Schema); run it on a model
you derive from them to check your custom columns too.

Other environments are registered with `AddKeyedDataverseClient(name, ...)` followed by
`AddKeyedDynamicsSalesClient(name)`, and resolved with `[FromKeyedServices(name)] SalesClient`.
