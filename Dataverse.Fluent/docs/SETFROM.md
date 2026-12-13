# SetFrom and Read-Only Properties

`SetFrom(entity)` copies a POCO's properties into a create, update or upsert payload. Models usually contain columns
that must not be written, such as the primary key, `createdon` or `statecode`, so there are several ways to leave
properties out.

## What SetFrom writes

| Property | Written as |
|----------|-----------|
| A column with a value | `"column": value` |
| `null` | Left out; with `NullValues.Send`, written as `"column": null` (see [Sending nulls](#sending-nulls)). Use `Set("column", null)` to clear one column. |
| `[DataverseReadOnly]` for the operation | Left out (see below) |
| `[DataverseLookup]` | `"navigation@odata.bind": "/entityset(id)"`, or left out when `null` or `Guid.Empty`; with `NullValues.Send`, written as `"navigation@odata.bind": null`, which clears the lookup |
| A navigation property (a mapped entity, or a collection of one) | Left out, so a record retrieved with `$expand` can be written back |
| `[JsonIgnore]` | Left out |

A lookup mapped only by its read name, `[JsonPropertyName("_x_value")]`, cannot be written. Map it with
`[DataverseLookup]`, or mark it `[DataverseReadOnly(DataverseOperation.CreateAndUpdate)]` and set it with `SetLookup`.

## Marking read-only properties

```csharp
[DataverseEntity("account", "accounts")]
public class Account
{
    [DataverseReadOnly(DataverseOperation.Create)]          // assigned by Dataverse
    public Guid AccountId { get; set; }

    public string? Name { get; set; }

    public decimal? Revenue { get; set; }

    [DataverseReadOnly(DataverseOperation.Create)]          // Dataverse sets the initial state
    public int? StateCode { get; set; }

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)] // system-managed
    public DateTime? CreatedOn { get; set; }

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    public DateTime? ModifiedOn { get; set; }
}

var created = await client.Entity<Account>()
    .SetFrom(new Account { Name = "Contoso Ltd", Revenue = 2_000_000 })
    .CreateAsync();
```

`DataverseOperation` is a flags enum: `Create`, `Update`, and `CreateAndUpdate` (also available as `All`).

### Which properties each operation leaves out

| Operation | Leaves out properties marked |
|-----------|------------------------------|
| `CreateAsync`, `UpsertAsync(PreventUpdate)` | `Create` |
| `UpdateAsync`, `UpsertAsync()` | `Create` or `Update` |

Any operation that can update a record also leaves out properties marked only for `Create`, so a default value such as
`statecode = 0` is never written over an existing record. A value set explicitly with `Set()` is always sent, even for
a read-only property: that is how to change `statecode`.

Batch operations (`AddCreate`, `AddUpdate`, `AddUpsert`) and deep inserts apply the same rules.

## Excluding properties for one call

By expression:

```csharp
await client.Entity<Account>(id)
    .SetFromExcept(account, a => a.Revenue, a => a.Name)
    .UpdateAsync();
```

By logical name, for exclusions decided at run time:

```csharp
await client.Entity<Account>(id)
    .SetFrom(account, "revenue")
    .UpdateAsync();
```

Both also apply the `[DataverseReadOnly]` rules.

## Overriding a copied value

A value given with `Set`, `SetLookup` or `SetLookupByAlternateKey` replaces the copied one, whether it comes before or
after `SetFrom`: `SetFrom` does not copy over a property that was set explicitly. Both of these send `"Override"`:

```csharp
await client.Entity<Account>(id)
    .SetFrom(account)
    .Set(a => a.Name, "Override")
    .UpdateAsync();

await client.Entity<Account>(id)
    .Set(a => a.Name, "Override")
    .SetFrom(account)
    .UpdateAsync();
```

For a polymorphic lookup, the explicit target replaces the copied one, so only one binding of the column is sent.
Between two `SetFrom` calls, the later copy wins.

## Turning the read-only rules off

`SetFrom(entity, excludeReadOnly: false)` copies every non-null property, including those marked `[DataverseReadOnly]`.
Navigation properties and `[JsonIgnore]` members are still left out.

```csharp
await client.Entity<Account>(id)
    .SetFrom(account, excludeReadOnly: false)
    .UpdateAsync();
```

## Sending nulls

`SetFrom` leaves a `null` property out by default, so a partial model never clears a column it did not mean to. A write
whose model holds the whole record, such as a synchronisation from a system of record, wants the opposite: a value the
source no longer has must clear the column. Say so for the call:

```csharp
await client.Entity<Contact>()
    .UsingAlternateKey(x => x.ExternalId, contact.ExternalId)
    .SetFrom(contact, NullValues.Send)
    .UpsertAsync();
```

`SetFromExcept(contact, NullValues.Send, x => x.MiddleName)` and `SetFrom(contact, NullValues.Send, "middlename")` leave
the named properties out entirely, with no null written for them. With `NullValues.Send`:

| Property | Written as |
|----------|-----------|
| A column that is `null` (a reference, a `Nullable<T>`, a multi-select collection) | `"column": null` |
| `[DataverseLookup]` that is `null` or `Guid.Empty` (including a non-nullable `Guid` never filled in) | `"navigation@odata.bind": null`, as `Set(x => x.Lookup, null)` writes it |
| A polymorphic lookup (`DataverseReference`) that is `null` | One null bind, on the first navigation property of the lookup |
| A polymorphic lookup that is set, a column with a value | As `SetFrom` writes it |
| A non-nullable value type at a default Dataverse cannot store (`Guid.Empty` column, default date) | Still left out |
| `[DataverseReadOnly]` for the operation, navigation properties, `[JsonIgnore]`, computed, annotation and `_x_value` properties | Never written, as before; a null is dropped exactly as a value is |
| A property with its own `[JsonIgnore(Condition = WhenWritingNull)]` or `WhenWritingDefault` | Left out, as the model says |

Values given with `Set`, `SetLookup` and the like win over the nulls, whether they come before or after.

Cautions:

- **Every operation sends the nulls.** The client does what the call says and an upsert cannot know whether it creates.
  A null bind on a create is accepted by Dataverse (checked in the `LookupMappingTests` integration test, #143). So is
  `"column": null` on a create, and on an update, which clears the column; and so is a null for a column that is only
  business required, which the forms enforce and the Web API does not (the name of an account is stored empty). A null
  for a column with a default value is stored as null: the default is not applied (all checked 2026-12-10, see the
  contract tests in `SetFromNullValuesContractTests`). Dataverse does not stop a null that was not meant.
- **A partial model clears only what it maps.** A model that maps ten of a table's columns clears only those ten, and a
  model read with `Select` clears every column it did not select. Use `NullValues.Send` only for a model that holds the
  whole record.
- **Keep the primary key out.** A model that maps a nullable key (`Guid? Id`) without `[DataverseReadOnly]` sends
  `"id": null`. Keep the key a non-nullable `Guid`, which is left out while it is `Guid.Empty`, and mark it
  `[DataverseReadOnly]`.
- **A column the request is addressed by.** A null that `NullValues.Send` would write for a column named in
  `UsingAlternateKey` is left out of the body, whichever of the two calls comes first: the key is in the URL, and the
  model may not hold it. Sent, an upsert answers 404 `0x80060891` ("A record with the specified key values does not
  exist") and still creates the record, with a null key (checked 2026-12-10). An explicit `Set(x => x.ExternalId, null)`
  is still sent.
- **Batches.** `AddCreate`, `AddUpdate` and `AddUpsert` take an entity and omit nulls. Build the request with the
  builder instead: `batch.Add(client.Entity<Contact>().UsingAlternateKey(...).SetFrom(contact, NullValues.Send).ToUpsertRequest())`.
