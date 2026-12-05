# Custom Type Mapping (Bring Your Own Generated Types)

Dataverse.Fluent does not ship its own entity code generator. Instead, name
resolution is **pluggable**: you can teach the client how to read the conventions of POCOs
produced by *any* source generator (or hand-written types), without applying the library's
own `[DataverseColumn]` / `[EntitySet]` attributes.

This is the recommended way to reuse types you already generate elsewhere instead of
maintaining a separate set of attributed POCOs.

## How resolution works

For every property and entity type, the client asks a chain of resolvers for the Dataverse
**logical name** (column) and **entity set name**:

1. Each custom `IDataverseNameResolver` you register, **in registration order**.
2. The built-in `AttributeNameResolver` (reads `[DataverseLookup]` → `[DataverseColumn]` →
   `[JsonPropertyName]` for properties, and `[DataverseEntity]` / `[EntitySet]` for types).
3. Fallback conventions:
   - Property name → the lowercased member name (Dataverse logical-name convention).
   - Entity set name → **no fallback**; an `InvalidOperationException` is thrown if nothing
	 resolves it.
   - Table logical name (FetchXML, bulk operations, a note's `Regarding<T>`) → the lowercased type name.

A resolver returns `null` for any member or type it does not understand, deferring to the
next resolver in the chain. This means a custom resolver can handle only your generated types
and let everything else fall through to the defaults.

Results are cached for performance. Registering or clearing resolvers automatically
invalidates the cache.

## The contract

```csharp
public interface IDataverseNameResolver
{
	// Return the Dataverse logical (column) name, or null to defer.
	string? ResolvePropertyName(MemberInfo member);

	// Return the OData entity set name (e.g., "accounts"), or null to defer.
	string? ResolveEntitySetName(Type type);

	// Return the table's logical name (e.g., "account") for FetchXML, or null to defer.
	// Optional: the default implementation defers.
	string? ResolveEntityLogicalName(Type type) => null;
}
```

Implementations must be thread-safe and should return stable values for a given input.

Resolvers are registered process-wide (`DataverseTypeMapping` is static), so every client in the process maps a
given type the same way. Two clients cannot use different resolvers for the same type.

A resolver names a property; it does not make it a lookup. To get `@odata.bind` writes, use
`[DataverseLookup]` (see [Lookup References](LOOKUP_REFERENCES.md)). A resolver that returns a `_x_value` name
still gets the right FetchXML attribute name (`x`).

## Registering a resolver

Registration is startup-only. Register every resolver once, before the first query, write or
`client.Mappings.For<T>()`, and do not register while the client is in use:

```csharp
DataverseTypeMapping.RegisterResolver(new MyGeneratedTypeResolver());
```

A resolver registered later applies to requests built after it, but a request already built, or a
`DataverseEntityMapping` already read, keeps the names it was built with, and a request built on another thread while
the resolver is registered can use either.

Resolvers will move to per-client options in a later version, and `RegisterResolver` and `ClearResolvers` will go.
Registering at startup now means that move only changes where the registration is written. Code that reads a
mapping reads it from the client, `client.Mappings.For<T>()`, and does not change then.

To read models by a resolver without registering it, as a tool or a schema test does, create mappings of their own.
The clients in the process do not use them:

```csharp
var mappings = new DataverseMappings(new MyGeneratedTypeResolver());
var mapping = mappings.For<Account>();
```

## Example: mapping early-bound–style generated types

Many Dataverse generators emit types decorated with attributes such as
`AttributeLogicalName` (per property) and `EntityLogicalName` / `EntitySetName` (per class).
You can map those without referencing the generator's assembly by matching the attribute
**by name** via reflection:

```csharp
using System.Reflection;
using Dataverse.Fluent;

public sealed class EarlyBoundNameResolver : IDataverseNameResolver
{
	public string? ResolvePropertyName(MemberInfo member)
		=> GetAttributeStringArg(member, "AttributeLogicalNameAttribute");

	public string? ResolveEntitySetName(Type type)
		// Prefer an explicit set name; otherwise pluralize the logical name.
		=> GetAttributeStringArg(type, "EntitySetNameAttribute")
		   ?? Pluralize(GetAttributeStringArg(type, "EntityLogicalNameAttribute"));

	private static string? GetAttributeStringArg(MemberInfo member, string attributeTypeName)
	{
		foreach (var attr in member.GetCustomAttributes())
		{
			if (attr.GetType().Name != attributeTypeName)
			{
				continue;
			}

			// Assumes the logical name is the first string property on the attribute.
			var prop = attr.GetType()
				.GetProperties()
				.FirstOrDefault(p => p.PropertyType == typeof(string));

			return prop?.GetValue(attr) as string;
		}

		return null;
	}

	private static string? Pluralize(string? logicalName)
	{
		if (string.IsNullOrEmpty(logicalName))
		{
			return null;
		}

		// Minimal Dataverse-style pluralization; adjust to your schema conventions.
		if (logicalName.EndsWith("y", StringComparison.Ordinal))
		{
			return string.Concat(logicalName.AsSpan(0, logicalName.Length - 1), "ies");
		}

		if (logicalName.EndsWith("s", StringComparison.Ordinal))
		{
			return logicalName + "es";
		}

		return logicalName + "s";
	}
}
```

Register it:

```csharp
DataverseTypeMapping.RegisterResolver(new EarlyBoundNameResolver());

// Now generated types work without [DataverseColumn]/[EntitySet]:
var accounts = await client.Query<MyGenerated.Account>()
	.Where(a => a.Revenue > 1_000_000)
	.GetListAsync();
```

> **Note on serialization vs. naming.** This resolver maps *names*. The client still
> serializes/deserializes via `System.Text.Json`, so generated types must be plain POCOs with
> public, JSON-serializable properties. Types that store data in an attribute bag (e.g., the
> SOAP `Microsoft.Xrm.Sdk.Entity` early-bound model) will resolve names correctly but will not
> serialize to clean Web API payloads — use plain POCO generators (for example, OpenAPI/Kiota
> output generated from the Dataverse `$metadata`) for full read/write support.

## Convention-only mapping

If your generated types use property names that already match Dataverse logical names (e.g.,
all-lowercase), you may not need a resolver for properties at all — the lowercase fallback
handles them. You typically still need a resolver (or `[EntitySet]`) to supply entity set
names, since there is no entity-set fallback.

```csharp
public sealed class EntitySetConventionResolver : IDataverseNameResolver
{
	public string? ResolvePropertyName(MemberInfo member) => null; // use default fallback

	public string? ResolveEntitySetName(Type type)
		=> type.Name.ToLowerInvariant() + "s"; // simple convention
}
```

## Partial POCOs & null handling

You do **not** need to model every Dataverse column. A common problem with generators pointed
at the Dynamics/Dataverse APIs is that they emit huge entity classes with hundreds of
properties you never use. With this library you can define **purpose-built POCOs** containing
only the columns and navigation properties a given use case requires.

This works because the client **omits null-valued properties from write payloads** rather than
sending them as JSON `null`. An explicit `null` would clear the column, and Dataverse rejects it for
required columns. Leaving the property out of the JSON means "not specified", so unset properties
never reach the API.

Null omission applies to all entity-instance write paths:

| API | Behavior for null properties |
|-----|------------------------------|
| `client.Entity<T>().SetFrom(entity)` (all overloads) | Omitted from the payload |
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
specify-what-you-set semantics, and `Set(field, null)` for explicit clears.

## Test isolation

Resolvers are registered process-wide, and test frameworks run tests in parallel. The simplest isolation is a resolver
that answers only for the test's own types, registered once and never cleared, so it cannot change how other tests map
theirs:

```csharp
private static readonly Lazy<bool> ResolverRegistered = new(() =>
{
    DataverseTypeMapping.RegisterResolver(new TestTypesResolver()); // returns null for any other type
    return true;
});

[Fact]
public void MapsTheGeneratedType()
{
    Assert.True(ResolverRegistered.Value);
    // ...
}
```

Tests that need different resolvers for the same type can clear them between tests instead, in a test collection that
does not run in parallel with tests that use the client. `ClearResolvers` is for tests; an application does not call
it:

```csharp
DataverseTypeMapping.ClearResolvers();
```
