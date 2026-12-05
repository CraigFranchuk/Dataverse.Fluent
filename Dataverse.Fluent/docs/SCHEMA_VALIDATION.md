# Schema Validation

Check your models against an environment's metadata with `Dataverse.Fluent.Schema` in a test, or with the
`dataverse-fluent` tool from the command line. The tool also fixes the mistakes that have one right answer.

The client itself never reads metadata (see [Design Philosophy](DESIGN_PHILOSOPHY.md)). That keeps it fast to start and
free of a schema cache, but nothing checks a hand-written model either, and Dataverse often does not complain:

- A property mapped to a column that does not exist stays `null` on a retrieve without `$select`.
- A value written to a column Dataverse sets itself (`createdon`, `fullname`, `ticketnumber` after creation) is
  silently ignored.
- A date-only column typed `DateTime` reads correctly, but every write fails with HTTP 400.
- A lookup's navigation property or entity set is only wrong when the first write is sent.

Validation finds these at development or test time. It sends `GET` requests only: `EntityDefinitions` metadata, and
one retrieve of a random ID per model to check that Dataverse accepts every mapped column in a `$select`. It reads no
records and changes nothing.

## In a test

```bash
dotnet add package Dataverse.Fluent.Schema
```

```csharp
[Fact]
public async Task Models_MatchTheEnvironment()
{
    var report = await DataverseSchemaValidator.ValidateAsync(client.Transport, typeof(Account).Assembly);

    report.ThrowIfAny(SchemaSeverity.Warning);
}
```

- `ValidateAsync(transport, assembly)` checks every model in the assembly (see `DataverseSchemaValidator.FindModels`):
  each non-abstract class mapped to a table with `[DataverseEntity]`, `[EntitySet]` or a registered
  `IDataverseNameResolver`, and each class whose mapping attributes are invalid.
- `ValidateAsync(transport, types)` checks the given types.
- `SchemaReport.Findings` lists what was found. `ThrowIfAny(minimum)` throws `SchemaValidationException` with every
  finding in its message, and `ToString()` prints them.

```csharp
var options = new SchemaValidationOptions
{
    CheckSelect = false,        // skip the live $select retrieve
    CheckChoiceEnums = false,   // skip comparing enums with choice options
    MaxDegreeOfParallelism = 8, // tables read at the same time (default 4)
};
options.IgnoreCodes.Add(SchemaCodes.OptionWithoutEnumMember);   // leave a code out everywhere

// Leave a code out for one property, or for one model (property omitted). A base class covers the models derived from it.
options.Ignore(SchemaCodes.MissingLookupTarget, typeof(Incident), nameof(Incident.RegardingObjectId));
```

A code that is not in `SchemaCodes` is rejected with `ArgumentException`, so a mistyped code cannot hide nothing. A check
whose findings are all left out is not run: with DVS014 and DVS015 ignored the options of an enum are not requested, and
with DVS013 and DVS005 ignored for a model its live `$select` retrieve is not sent.

Columns that exist in Dataverse but are not on a model are never reported. A model only needs the columns it uses.

A metadata request that fails is thrown as `DataverseException`, not reported as a finding. A metadata response that
is paged (it carries `@odata.nextLink`) is thrown as `NotSupportedException`: the validator reads one page, and the
rest would otherwise be missing without a sign.

`ValidateAsync(transport, assembly)` throws `ArgumentException` when the assembly has no models: a run that checks
nothing (the models moved, or the name resolver was not registered) would otherwise keep passing.

A property that several models inherit from a base class is reported for each of them, since each can be mapped to a
different table. `SchemaFinding.Model` is the model that was validated, and `SchemaFinding.DeclaringModel` is the class
whose source declares the property, which is where `dataverse-fluent fix` makes the change (once).

## From the command line

```bash
dotnet tool install --global Dataverse.Fluent.Tool

dataverse-fluent validate src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com
dataverse-fluent fix src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com --dry-run
dataverse-fluent fix src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com
```

`validate` builds the project, loads its models and prints the findings. It exits with 0 when there are no errors, 1
when there are (or warnings, with `--warnings-as-errors`), and 2 when it could not run. `fix` applies every finding's
`SchemaFix` to the source, then rebuilds and checks again; `--dry-run` prints the changes as a diff and writes nothing.
A fix only changes string-literal attribute arguments, puts each new attribute on its own line, and keeps each file's
encoding and line endings.

The tool signs in with `DefaultAzureCredential`, so `az login`, a Visual Studio sign-in, or a service principal in
`AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET` and `AZURE_TENANT_ID` all work. Pass `--interactive` for a browser sign-in.
See the [tool README](../../Dataverse.Fluent.Tool/README.md) for every option.

In CI:

```yaml
- run: dotnet tool install --global Dataverse.Fluent.Tool
- run: dataverse-fluent validate src/MyApp/MyApp.csproj --warnings-as-errors
  env:
    DATAVERSE_URL: ${{ vars.DATAVERSE_URL }}
    AZURE_CLIENT_ID: ${{ vars.AZURE_CLIENT_ID }}
    AZURE_TENANT_ID: ${{ vars.AZURE_TENANT_ID }}
    AZURE_CLIENT_SECRET: ${{ secrets.AZURE_CLIENT_SECRET }}
```

Models mapped by a resolver instead of attributes are checked when the tool can create the resolver:
`--resolver MyApp.Mapping.GeneratedNameResolver` (a public parameterless constructor is needed). The tool fixes only
attributes it finds in the source.

In a test, the validator reads models by `SchemaValidationOptions.Mappings`. The default is what the clients in the
process map with: the attributes and the resolvers registered with `DataverseTypeMapping.RegisterResolver`. To check
models by a resolver without registering it, give the options mappings of their own:

```csharp
var options = new SchemaValidationOptions { Mappings = new DataverseMappings(new GeneratedNameResolver()) };
var report = await DataverseSchemaValidator.ValidateAsync(client.Transport, typeof(Account).Assembly, options);
```

## Scaffolding a model

`dataverse-fluent scaffold` works the other way round: from the environment to the model. Write a class with
`[DataverseEntity("incident")]` and the properties you care about, and it adds each property's mapping attribute and
read-only marker, fills in the entity set, and replaces a type that cannot hold its column. Properties are matched to
columns by name, ignoring case; one that matches nothing is left alone and reported. With `--table` and `--columns` it
writes a new model file instead. See the [tool README](../../Dataverse.Fluent.Tool/README.md#scaffold).

The same description is available in code, for a generator of your own:

```csharp
var model = await DataverseModelScaffolder.ScaffoldAsync(client.Transport, new ScaffoldRequest
{
    LogicalName = "incident",
    Properties = [new ScaffoldProperty("Title"), new ScaffoldProperty("CustomerId", typeof(Guid))]
});

foreach (var property in model.Properties)
    Console.WriteLine($"{property.Name}: {property.Kind} {property.LogicalName} {property.ClrType}");
```

Each `ScaffoldedProperty` gives the column it matched, the type that holds it, whether the column can be empty,
whether the type you passed fits, the lookup targets with their entity sets and navigation properties, and the
operations the column cannot be written by. `TypeFits` says whether the type you declared is the one to keep, judged
the way the validator does: `typeof(int)` does not fit a column that can be empty, `typeof(int?)` does, and a type with
its own `[JsonConverter]` always fits. A `string` on an ID or a date column does not fit either: the validator accepts
it with a hint (DVS018), and the typed form is the one to write. A model written from the answer has no findings.

## Findings

Severity: **error** means a read returns nothing or a write fails; **warning** means data is lost or a value is
silently ignored; **info** is worth knowing. **Fix** marks the findings that `dataverse-fluent fix` corrects.

### Tables

| Code | Severity | Finding | Fix |
|------|----------|---------|-----|
| DVS001 | error | The table does not exist, or no table has the model's entity set. The closest names are suggested. | |
| DVS002 | error | The model's entity set is not its table's (`[DataverseEntity("account", "account")]`). | Yes |
| DVS003 | error | The model's mapping attributes are invalid (for example `[DataverseLookup]` on a `string`, or two properties mapped to one name), the model cannot be read (an attribute rejects its arguments, or a property's type cannot be loaded), or the type is not mapped to a table. | |
| DVS004 | error | The model's logical name is the table's in another case (`[DataverseEntity("Account", "accounts")]`). The client sends the name as written, in `@odata.type`, FetchXML and a `DataverseReference`, where Dataverse compares names with their case. | Yes |
| DVS005 | info | The live `$select` check could not run: the caller cannot read the table (HTTP 401 or 403), or the table answers a retrieve by ID with HTTP 400 whatever it selects. Any other failure of the retrieve, such as 429 or 503, is thrown as a `DataverseException`, as a failed metadata request is. | |

### Columns

| Code | Severity | Finding | Fix |
|------|----------|---------|-----|
| DVS010 | error | The column does not exist. The closest names are suggested; a name that differs only in case comes first. | |
| DVS011 | error | The property's type cannot hold the column, or Dataverse rejects it on write. See [Types](#types). | |
| DVS012 | warning | The property's type can lose part of the column's values (`double` for money, `int` for a BigInt). | |
| DVS013 | error | Dataverse rejects the column in a `$select` (found by the live check). | |
| DVS014 | warning | An enum member's value is not an option of the choice column it maps, including one outside the `int` range of an enum based on `long`. | |
| DVS015 | info | Options of the choice column that have no enum member. | |
| DVS016 | error | The column is the display value of another one (`createdbyname`, `statecodename`, `customeridtype`). The Web API returns it as an annotation, such as `_createdby_value@OData.Community.Display.V1.FormattedValue`. | |
| DVS017 | error | The property reads an annotation Dataverse does not return, such as a misspelled `prioritycode@OData.Community.Display.V1.FormatedValue`, so it is never filled. Reported for a name close to an annotation Dataverse returns on a column: the formatted value, and a lookup's `lookuplogicalname` and `associatednavigationproperty`. | |
| DVS018 | info | A `string` holds a uniqueidentifier, a lookup's value or a date as its text. It works, but `Guid?`, `DateOnly?` or `DateTime?` holds the value as what it is. Not reported for a property with a `[JsonConverter]`. | With `fix --change-types`: the typed form |

### Lookups

| Code | Severity | Finding | Fix |
|------|----------|---------|-----|
| DVS020 | error | The lookup column does not exist, or is not a lookup. Also an annotation read on `_x_value` of a column that is not a lookup. | |
| DVS021 | error | `NavigationProperty` is not the one Dataverse binds the lookup with. Custom lookups usually bind with the schema name (`new_RegionId`). | Yes |
| DVS022 | error | The target entity set is not the entity set of the table the lookup points at. | Yes, for a single-table lookup |
| DVS023 | warning | A single-table lookup (`Guid`) is mapped on a column that can point at several tables. A record pointing at another table is read without it. | |
| DVS024 | warning | A polymorphic lookup is missing tables the column can point at, so a retrieved record pointing at one of them cannot be written back. One finding per property, naming the tables. | Yes: adds a `[DataverseLookupTarget]` for each |
| DVS025 | error | A polymorphic lookup maps a table the column cannot point at. | |
| DVS026 | error | A polymorphic target's entity set or navigation property is wrong. | Yes |
| DVS027 | error | A lookup is mapped as a plain column under its logical name (`[JsonPropertyName("primarycontactid")]`). Dataverse returns it as `_primarycontactid_value`, so the property is never filled. | Yes: becomes `[DataverseLookup]` with its entity set and navigation property, for a single-table lookup on a `Guid` (with `[DataverseReadOnly]` when it cannot be written) |
| DVS028 | info | A lookup the model could write is mapped by its value name (`[JsonPropertyName("_primarycontactid_value")]`), so it is read-only: the client never writes a lookup under that name, which Dataverse rejects. Not reported for a lookup Dataverse sets itself (`createdby`), or one marked `[DataverseReadOnly(DataverseOperation.CreateAndUpdate)]`. | Yes: becomes `[DataverseLookup]`, for a single-table lookup (with `[DataverseReadOnly(DataverseOperation.Update)]` when it cannot be updated) |

### Navigation properties

| Code | Severity | Finding | Fix |
|------|----------|---------|-----|
| DVS030 | error | The collection navigation property does not exist. Names are case-sensitive (`Incident_Tasks`). | |
| DVS031 | error | The single-valued navigation property does not exist. Also the navigation property a `...@odata.bind` property names, single-valued or collection-valued. | |
| DVS032 | warning | The related record's type maps a different table than the relationship leads to. | |

### Writes

| Code | Severity | Finding | Fix |
|------|----------|---------|-----|
| DVS040 | warning | The column cannot be updated (`ticketnumber`, a primary key), but `SetFrom` sends it on update, where Dataverse ignores it. | Yes: `[DataverseReadOnly(DataverseOperation.Update)]` |
| DVS041 | warning | The column cannot be written at all (`createdon`, `fullname`, `versionnumber`), but `SetFrom` sends it. | Yes: `[DataverseReadOnly(DataverseOperation.CreateAndUpdate)]` |
| DVS042 | info | The column can be updated but not set on create (`statecode`), and `SetFrom` sends it on create. Dataverse accepts it and ignores it without an error: a contact created with `statecode = 1` is active. No marker leaves a property out of creates only (`[DataverseReadOnly(DataverseOperation.Create)]` also leaves it out of updates), so to create a record in another state, update it after the create. | |
| DVS043 | error | A non-nullable value type (`int`, `bool`, `Guid`, `DateTime`, an enum) is mapped to a column or lookup that can be empty (requirement level `None` or `Recommended`). Dataverse returns an empty column as `null`, so reading a record where it is empty fails. An unset `bool`, number or enum is also written by `SetFrom` as `false` or `0` over the column's value, which Dataverse stores without an error. Declare the property as nullable (`int?`). Not reported: a property with a `[JsonConverter]`, and `createdon`, `modifiedon`, `statuscode` and `versionnumber`, which Dataverse fills on every record. | |

### Types

The Web API types follow from the column types. Each row was checked against an environment's `$metadata`.

| Column | Web API | Map as |
|--------|---------|--------|
| Single line of text, multiple lines, entity name | `Edm.String` | `string` |
| Whole number | `Edm.Int32` | `int?` (`long`, `decimal` and `double` also fit) |
| Choice, status, status reason | `Edm.Int32` | `int?` or an enum based on `int` |
| Choices (multi-select) | `Edm.String` such as `"1,3"` | A list of an enum or an integer type (`List<Colour>?`, `int[]?`), or `string` |
| BigInt | `Edm.Int64` | `long?` (`decimal` also fits) |
| Decimal, currency | `Edm.Decimal` | `decimal?` |
| Floating point | `Edm.Double` | `double?` (`decimal` also fits) |
| Yes/no | `Edm.Boolean` | `bool?` |
| Unique identifier | `Edm.Guid` | `Guid?` (`string` also fits) |
| Lookup | `Edm.Guid` | `Guid?`, or `DataverseReference` for a polymorphic lookup (`string` also fits one read by its value name, `_ownerid_value`) |
| Date and time, Date Only behaviour | `Edm.Date` | `DateOnly?` (`string` also fits) |
| Date and time, any other behaviour (including User Local with the date-only format) | `Edm.DateTimeOffset` | `DateTime?` or `DateTimeOffset?` (`string` also fits) |
| Image | `Edm.Binary` | `byte[]` or `string` |

`string` fits every column the Web API sends as a JSON string: an ID, a lookup's value and a date are read as their
text, and written back in the same form. On an ID or a date it gets a hint (DVS018) towards the typed form, which
`scaffold` writes and `fix --change-types` makes. A property with a `[JsonConverter]` is not type-checked. Column types not in the table (file columns, for example) are
not checked.

## What it does not check

- Whether a mapping means what its name says. `Lead.EstimatedRevenue` mapped to `revenue` (the company's annual
  revenue, not the lead's value) is a valid mapping with the wrong meaning.
- Values: required columns, string lengths, number ranges.
- Columns a model leaves out.
- Behaviour that depends on data, such as plug-ins that reject a write.
