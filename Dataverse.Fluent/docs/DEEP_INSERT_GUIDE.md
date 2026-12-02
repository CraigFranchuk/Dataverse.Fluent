# Deep Insert

A deep insert creates a record together with related records in one request, as a single transaction: if any record
fails, none is created. Dataverse supports deep insert for creates only; to change existing related records, update
them separately.

## Creating a record with related records

```csharp
var account = new Account { Name = "Contoso", Revenue = 5_000_000 };
var contacts = new List<Contact>
{
    new() { FirstName = "John", LastName = "Doe" },
    new() { FirstName = "Jane", LastName = "Smith" }
};

var result = await client.DeepInsert(account)
    .WithRelated(contacts, "contact_customer_accounts")       // collection-valued navigation property
    .WithRelated(new Contact { LastName = "Wilson" }, "primarycontactid") // single-valued navigation property
    .ExecuteAsync();

Guid accountId = result.Id!.Value;
```

When the parent model has a navigation property for the relationship, pass that property instead of the name:
`.WithRelated(a => a.Contacts, contacts)`. The name sent is the one the property is mapped to.

`WithRelated` takes the navigation property name from the parent's point of view:

- A **collection-valued** navigation property (one-to-many) takes a collection: `contact_customer_accounts` for an
  account's contacts, `opportunity_customer_accounts` for its opportunities.
- A **single-valued** navigation property (many-to-one) takes one record: `primarycontactid` creates the account's
  primary contact.

Find the names in the Power Apps maker portal (table > **Relationships**) or in the Web API `$metadata` document.
They are case-sensitive.

Calling `WithRelated` again for the same collection-valued property adds to the records already given. A
single-valued property takes one record: giving it a second, or giving one property both a record and a collection,
throws `ArgumentException`.

`ExecuteAsync()` returns a `DataverseCreateResult<T>`: the new parent's `Id`, and with `ReturnRepresentation()` the
created parent in `Entity` (Dataverse then omits the ID header, so read the key from the entity).

## Related records held on the models

Related records set on the models' navigation properties are created too, at any depth. A parent can hold its
contacts, and each contact its tasks:

```csharp
var account = new Account
{
    Name = "Contoso",
    Contacts = [new Contact { LastName = "Doe", Tasks = [new TaskRecord { Subject = "Call back" }] }]
};

await client.DeepInsert(account)
    .WithRelated(a => a.Contacts, [new Contact { LastName = "Smith" }])  // added to Doe
    .ExecuteAsync();
// {"name":"Contoso","contact_customer_accounts":[
//   {"lastname":"Doe","Contact_Tasks":[{"subject":"Call back"}]},{"lastname":"Smith"}]}
```

A record read with `$expand` holds the related records it was read with, so deep inserting it creates copies of them.
Only a deep insert writes navigation properties: `SetFrom`, batches and bulk operations leave them out.

Checked against Dataverse on 2026-12-02: records two levels down are created and linked to their own parents.

## What is sent

The parent and every related record are written the way `SetFrom` writes them:

- `null` properties are left out;
- properties marked `[DataverseReadOnly(DataverseOperation.Create)]` are left out;
- `[DataverseLookup]` properties are written as `@odata.bind`;
- navigation properties that hold records are written as nested records, unless they are marked
  `[DataverseReadOnly(DataverseOperation.Create)]` or hold an empty collection.

A navigation property cannot both link an existing record and create a new one: a parent with `PrimaryContactId` set
and a nested primary contact throws `ArgumentException` before anything is sent. Dataverse rejects that payload with
HTTP 400. A record that holds its own parent (such as a contact whose `ParentAccount` is the account being created)
throws too.

An empty collection adds nothing, so related records can be added conditionally:

```csharp
var insert = client.DeepInsert(account);
if (contacts.Count > 0)
    insert.WithRelated(contacts, "contact_customer_accounts");
await insert.ExecuteAsync();
```

## In a batch

`BatchBuilder.AddDeepInsert(parent, navigationProperty, children)` queues the same request in a changeset, with the
records the models hold and `children` added to those the parent holds under `navigationProperty`.

## Many-to-many relationships

Deep insert does not create many-to-many links. Create the records, then link them with `client.Associate()` or
`BatchBuilder.AddAssociate`.

## Troubleshooting

| Error | Cause |
|-------|-------|
| 400 naming the navigation property | The name is wrong, or does not belong to the parent table |
| 400 "StartObject" / "StartArray" | A single record was passed for a collection-valued property, or a collection for a single-valued one |
| `ArgumentException` "given a related record twice" or "both a single related record and a collection" | `WithRelated` and the model gave one navigation property conflicting records |
| `ArgumentException` "already links it to an existing one with its lookup" | The record's lookup is set and its navigation property holds a new record |
| 400 on a system column (`statuscode`, `createdon`) | The POCO sends it; mark it `[DataverseReadOnly]` |
| 403 | The caller cannot create one of the related tables |

See the [Web API documentation on creating related rows](https://learn.microsoft.com/power-apps/developer/data-platform/webapi/create-entity-web-api#create-related-table-rows-in-one-operation).
