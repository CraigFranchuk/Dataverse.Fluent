# Mapping Your Own Types

Dataverse.Fluent does not ship its own entity code generator, and it reads nothing from the environment: a model is a
plain class, mapped by its attributes. `dataverse-fluent scaffold` writes one from a table if you want a start.

## How a type is mapped

- **The table:** `[DataverseEntity("account", "accounts")]` gives the logical name and the entity set.
  `[EntitySet("accounts")]` gives the entity set alone.
- **A column:** a property maps to its own name in lowercase, so `Name` is the column `name`.
  `[DataverseColumn("new_creditscore")]` or `[JsonPropertyName("new_creditscore")]` names a column whose logical name
  is something else.
- **A lookup:** `[DataverseLookup]`, with `[DataverseLookupTarget]` for one that can point at several tables; see
  [Lookup References](LOOKUP_REFERENCES.md).
- **A column to leave out of writes:** `[DataverseReadOnly]`.

```csharp
[DataverseEntity("account", "accounts")]
public class Account
{
    public string? Name { get; set; }                                            // column "name"
    [DataverseColumn("new_creditscore")] public int? CreditScore { get; set; }
}
```

`DataverseEntityMapping.For<Account>()` returns the mapping the client uses, for a tool or a diagnostic.

## A class you cannot edit

A class from another generator, or from a shared library, has none of the library's attributes. Two things still work:

- **Its columns** are read by `[JsonPropertyName]` when the class has it, and by the property name in lowercase when it
  does not.
- **Its table** is named in the call: `client.Query<T>("accounts")`, `client.Entity<T>(id, "accounts")`,
  `client.Bulk<T>("accounts", "account")`.

```csharp
var accounts = await client.Query<Generated.Account>("accounts")
    .Where(a => a.Revenue > 1_000_000)
    .GetListAsync();
```

What needs the library's attributes cannot be added from outside: a lookup written as a bind, a polymorphic lookup, a
read-only column, and a related record on a navigation property. For those, map a class of your own; it needs only
the columns the code uses (see below).

The class must be a plain class with public properties that System.Text.Json reads and writes. The early-bound
classes of the SOAP SDK (`Microsoft.Xrm.Sdk.Entity`), which hold their values in an attribute collection, are not.

Before 2.0 an `IDataverseNameResolver` could name the table and columns of such a class. It is removed; see
[Migrating to 2.0](MIGRATING_TO_2.0.md).

## Partial POCOs & null handling

You do **not** need to model every Dataverse column. A common problem with generators pointed
at the Dynamics/Dataverse APIs is that they emit huge entity classes with hundreds of
properties you never use. With this library you can define **purpose-built POCOs** containing
only the columns and navigation properties a given use case requires.

This works because the client **omits null-valued properties from write payloads** by default, rather than
sending them as JSON `null`. An explicit `null` would clear the column, and Dataverse rejects it for
required columns. Leaving the property out of the JSON means "not specified", so unset properties
never reach the API.

Null omission applies to all entity-instance write paths:

| API | Behavior for null properties |
|-----|------------------------------|
| `client.Entity<T>().SetFrom(entity)` (and the overloads without `NullValues.Send`) | Omitted from the payload |
| `client.Entity<T>().SetFrom(entity, NullValues.Send)` | Null column sent as `null`; null or `Guid.Empty` lookup sent as a null bind |
| `client.Batch().AddCreate/AddUpdate(entity)` | Omitted from the payload |
| `client.DeepInsert(parent)` | Omitted from the payload |

A non-nullable value type is never `null`, so an unset one holds its default. Where Dataverse could never store that
default, it is treated as unset and left out the same way: `Guid.Empty`, which Dataverse rejects as a key, and the
default `DateTime`, `DateTimeOffset` or `DateOnly` (0001-01-01), which is before Dataverse's 1753-01-01 minimum. A new
record whose `Guid` key is not set can therefore be created with `SetFrom`. Any other default, `false` or `0`, is a value
Dataverse stores: an unset `bool`, number or enum is written, and on an update it replaces the column's value. Model a
column that can be empty as nullable (`bool?`, `int?`, `Guid?`, `DateTime?`): a read of an empty column into a
non-nullable property fails, and the schema validator reports such a property as DVS043. An
explicit `Set(x => x.Property, value)` always sends its value.

```csharp
// A minimal, purpose-built POCO — only what this use case needs.
[EntitySet("accounts")]
public class AccountSummary
{
	[DataverseReadOnly(DataverseOperation.Create)]
	[JsonPropertyName("accountid")]
	public Guid AccountId { get; set; }

	[JsonPropertyName("name")]
	public string? Name { get; set; }

	[JsonPropertyName("revenue")]
	public decimal? Revenue { get; set; }

	[JsonPropertyName("description")]
	public string? Description { get; set; } // left null below
}

var account = new AccountSummary { Name = "Contoso Ltd", Revenue = 5_000_000 };

// Description is null, so it is NOT sent. No "null is not allowed" error.
await client.Entity<AccountSummary>().SetFrom(account).CreateAsync();
// Payload: { "name": "Contoso Ltd", "revenue": 5000000 }
```

On reads, Dataverse returns an empty column as `null`. Model every column that can be empty as nullable (`Guid?`,
`int?`, `bool?`, `DateTime?`, an enum `?`), including an optional lookup. A non-nullable value-type property cannot
hold `null`, so reading an empty column into it throws a `JsonException` that names the property and the column, for
example: *Account.Employees is int, but Dataverse returned null for 'numberofemployees', which it does for an empty
column. Make the property int? to read an empty value.* The read fails rather than using `0`, because `SetFrom` would
then write that `0` back over the empty column. Keep non-nullable types for columns that always have a value, such as
the primary key.

C# `required` members keep their meaning for code that creates a model, but do not limit what a query selects: on a
type mapped to a table, a `required` property left out of a `Select` reads as its default instead of failing the read.
Mark a property `[JsonRequired]` when a response must contain it. Types that are not mapped to a table, such as action
responses, keep System.Text.Json's rule.

### Clearing a field on purpose

Omitting nulls means "this property was not specified" — it does **not** clear an existing
value. When you intentionally want to clear a field on an update, use `Set` with an explicit
null, which deliberately emits a JSON `null` (the Web API contract for clearing a nullable
column):

```csharp
await client.Entity<AccountSummary>()
	.WithId(accountId)
	.Set("description", null) // emits "description": null to clear the field
	.UpdateAsync();
```

This gives you both behaviors without a global "ignore nulls" switch: `SetFrom` for
specify-what-you-set semantics, and `Set(field, null)` for explicit clears. The omission described above is the
default, not a rule: a write whose model holds the whole record can ask for the nulls, as the next section shows.

### Replacing a whole record

An application that synchronises records from a system of record writes the whole record on every call, so a value the
source no longer has must clear the column. `NullValues.Send` says so for one `SetFrom` call:

```csharp
await client.Entity<Account>()
	.UsingAlternateKey(x => x.ExternalId, account.ExternalId)
	.SetFrom(account, NullValues.Send)
	.UpsertAsync();
// Payload: { "name": "Contoso", "description": null, "parentcustomerid_account@odata.bind": null }
```

A null column is written as `"column": null`, and a null or `Guid.Empty` `[DataverseLookup]` property as a null bind,
which clears the lookup. Everything else is as `SetFrom` writes it: `[DataverseReadOnly]` rules for the operation,
navigation properties and `[JsonIgnore]` left out, and values given with `Set` or `SetLookup` win. The choice is made
per call: `NullValues.Omit` stays the default, and `AddCreate` and `AddUpdate` on a batch, `DeepInsert` and the bulk
operations still omit nulls. To send nulls in a batch, build the request with the builder:
`batch.Add(client.Entity<T>().UsingAlternateKey(...).SetFrom(entity, NullValues.Send).ToUpsertRequest())`. See
[SetFrom](SETFROM.md#sending-nulls) for what each kind of property writes and the cautions for a partial model.
