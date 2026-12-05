# Dataverse.Fluent.Tool

The `dataverse-fluent` command checks a project's [Dataverse.Fluent](https://www.nuget.org/packages/Dataverse.Fluent)
models against a Dataverse environment's metadata, fixes the mistakes that have one right answer, and fills in a model's
mapping from the environment.

```bash
dotnet tool install --global Dataverse.Fluent.Tool
```

The tool reads a project's models with its own Dataverse.Fluent, so it reads a project built against the same major
version, up to its own. For another major version, or a newer one, it stops and gives the command that installs the
tool of the project's version (the tool and the library share one version). A project built against an older version of
the same major is read, and the run starts by naming both versions.

## Validate

```bash
dataverse-fluent validate src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com
```

The tool builds the project (unless `--no-build`), loads its models, and compares each one with the environment:

```text
Checking 8 models against https://yourorg.crm.dynamics.com/api/data/v9.2...

warning Incident.TicketNumber  DVS040  'ticketnumber' cannot be updated, but SetFrom sends it on update, where Dataverse ignores it.
        fix: mark it [DataverseReadOnly(DataverseOperation.Update)]
error   Quote.CloseDatedon  DVS010  Column 'closedatedon' does not exist on quote.
        Did you mean 'closedon' or 'createdon'?
error   Quote.ExpiresOn  DVS011  'expireson' is a date-only column (Edm.Date); Dataverse rejects a date and time for it on write (HTTP 400).
        Use DateOnly?.

8 models checked: 2 errors, 1 warning, 0 info. 1 can be fixed with 'dataverse-fluent fix'.
```

The exit code is 0 when there are no errors, 1 when there are (or warnings, with `--warnings-as-errors`), and 2 when the
tool could not run. That makes `validate` a CI step. The three codes mean the same for every command, and each code
describes the models as the run leaves them:

| Code | `validate` | `fix` | `fix --dry-run` | `scaffold` |
| --- | --- | --- | --- | --- |
| 0 | No errors | No errors are left | No errors, fixable or not | Every model and property was matched; with `--table`, every column |
| 1 | Errors | Errors are left: the project is rebuilt and checked again after the fixes; with `--no-build`, the findings that were not fixed count | Errors, fixable or not | A model or property matched nothing; with `--table`, a column |
| 2 | The tool could not run | The tool could not run, or a file was held back | The tool could not run, or a file would be held back | The tool could not run, or a file was held back; with `--table`, the file exists or the model would not compile |

With `--warnings-as-errors`, a warning counts as an error in each column. "Could not run" covers arguments that do not
parse (an unknown option, a missing value), a project that cannot be read or built, no access to the environment, and a
run that was cancelled. The reason is written to standard error as `error: ...`; the report goes to standard output,
so it can be piped or saved on its own. An option the command does not have is an error even where a project could
stand: for a project whose name starts with `-`, write `./-name`.

The project is a `.csproj`, or a directory that holds one; `validate` also takes a built `.dll`. A solution (`.sln`,
`.slnx`) is not read: run the tool on each project that has models.

## Fix

```bash
dataverse-fluent fix src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com --dry-run
dataverse-fluent fix src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com
```

`fix` applies the corrections that are mechanical and, when it has written one, rebuilds the project and checks it again:

- the entity set of `[DataverseEntity]` or `[EntitySet]`;
- the target entity set and `NavigationProperty` of `[DataverseLookup]`;
- missing `[DataverseLookupTarget]`s, and targets with the wrong entity set or navigation property;
- `[DataverseReadOnly]` on columns Dataverse sets itself;
- a lookup mapped by its `_x_value` name, which becomes `[DataverseLookup]`, or `[DataverseReadOnly]` when Dataverse
  sets the lookup itself (`createdby`);
- with `--change-types` only: a `string` on an ID, a lookup's value or a date column (DVS018), which is declared as
  `Guid?`, `DateOnly?` or `DateTime?`. A changed type can break code that uses the property, so without the option
  these fixes are listed as not applied.

It edits a model's Dataverse.Fluent attributes and, with `--change-types`, a property's type. In an attribute it
rewrites an argument that is a string literal, and lists one given as a constant for you to change; it also writes the
operation of an existing `[DataverseReadOnly]`, whatever its argument was, and replaces a `[JsonPropertyName]` or
`[DataverseColumn]` that maps a lookup by its `_x_value` name with `[DataverseLookup]`. A changed type takes with it an
initializer that only stood for "no value" in the old type (see `scaffold`). Each new attribute goes on its own line
with the indentation of the code around it (or next to the others, when a property's attributes are written on the
property's own line). It keeps each file's encoding and line endings. A finding that needs a decision, such as a column
that does not exist, is listed for you to change by hand.

`--dry-run` prints the changes as a diff and writes nothing. Since the models are left as they were, it exits as
`validate` would on them: with 1 for an error, fixable or not, and for a warning with `--warnings-as-errors`. The diff
is laid out as `git diff` lays it out, with `\ No newline at end of file` where a file has none; like `git diff`, it
shows each line with `\n` and does not show the file's encoding, both of which a real run keeps as they are.

`--no-build` reads the models from the build output as it is. `fix` then refuses to run when a source file has changed
since that build, since the findings would not be those of the source. After writing, it does not rebuild or check
again: the findings it did not fix are listed, and they decide the exit code. Build and run `validate` to check the
result.

`fix` and `scaffold` do not edit a generated file, which the next generation would undo: one named as the compiler names
generated code (`.g.cs`, `.Designer.cs`, `.generated.cs`) or that starts with an `<auto-generated>` comment. Nor do they
edit a file in a NuGet package folder, which a restore puts back. What they would have changed there is listed with
the reason. A linked file outside the project's folder is edited, and the report names it by its full path, since other
projects can share it.

## Scaffold

`scaffold` fills in a model from the environment, for the properties you name. Write the class and the properties you
care about; they do not have to compile yet:

```csharp
[DataverseEntity("incident")]
public partial class Incident
{
    public string Title { get; set; }
    public DateTime DueDate { get; set; }
    public Guid CustomerId { get; set; }
    public DateTime? CreatedOn { get; set; }
}
```

```bash
dataverse-fluent scaffold src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com --dry-run
dataverse-fluent scaffold src/MyApp/MyApp.csproj --url https://yourorg.crm.dynamics.com
```

```csharp
[DataverseEntity("incident", "incidents")]
public partial class Incident
{
    [DataverseColumn("title")]
    public string Title { get; set; }

    [DataverseColumn("duedate")]
    public DateOnly? DueDate { get; set; }

    [DataverseLookup("customerid")]
    [DataverseLookupTarget("account", "accounts", "customerid_account")]
    [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
    public DataverseReference? CustomerId { get; set; }

    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
    [DataverseColumn("createdon")]
    public DateTime? CreatedOn { get; set; }
}
```

For every class with `[DataverseEntity]` or `[EntitySet]` in the project's source:

- **Where the properties are:** a model's properties are read wherever they are written: in every part of a `partial`
  class and in its base classes that are in the project's source. Each is edited in the file that declares it, and is
  listed under the class that declares it. A base class whose models are all mapped to one table is filled in once. One
  that models of different tables inherit is left as it is and listed, since each table can need a different mapping.
  The positional parameters of a record are listed and not filled in: declare them as properties to have them
  scaffolded. Properties in a generated file or a package's file are listed and not filled in (see `fix` above).
- **Matching:** a property without a mapping is matched to a column by name, ignoring case. One that matches no column
  is left alone and listed with the closest names, and the command exits with 1. For a property that is not a column,
  mark it `[JsonIgnore]`, or pass `--skip Incident.Summary` to have scaffold leave it alone. A column the Web API does
  not return as a property, such as an activity party list (`to`) or one that is not valid for read, is not matched
  and is listed with the reason.
- **Mapping:** a column gets `[DataverseColumn]`; a lookup to one table gets `[DataverseLookup]` with its entity set
  and navigation property; a lookup to several tables gets `[DataverseLookup]` and a `[DataverseLookupTarget]` per
  table.
- **Types:** a type that cannot hold its column, or holds it with loss, is replaced: `DateOnly?` for a date-only
  column, `decimal?` for money, `DataverseReference?` for a lookup to several tables, `List<int>?` for a multi-select
  choice. A `string` on an ID or a date column becomes `Guid?`, `DateOnly?` or `DateTime?`: text holds the value, but
  the typed form is the type that follows from the column. Pass `--skip Model.Property` for one that is text on
  purpose. A value type that is not nullable (`int`, `Guid`) is made nullable when its column can be empty, because
  reading a record where it is empty fails; on a column Dataverse always fills, such as the primary key, it is kept. A
  type that already fits is kept as you wrote it, and so is a type of your own, such as an enum. Each change is listed,
  because it can break code that uses the property. An initializer that only stood for "no value" in the old type
  (`= ""`, `= string.Empty`, `= null!`, a literal) is removed with the type, since it would no longer compile. Over
  any other initializer (`= Defaults.Id`) the type is not changed, and the property is listed as left with the reason.
  `fix --change-types` treats an initializer the same way.
- **Read-only markers:** `[DataverseReadOnly]` is added for columns Dataverse sets itself or that cannot be updated.
- **Entity set:** filled in or corrected on `[DataverseEntity]`. One given as a constant is read but not rewritten: a
  wrong value is reported.
- **Mapped properties:** a property that already has `[DataverseColumn]` or `[JsonPropertyName]` keeps its mapping;
  only its type and read-only marker are checked. Lookups that are already mapped are left to `fix`.
- **Left as they are:** some properties are part of the model but not scaffold's to change, and are listed so that
  nothing is passed over in silence: a computed property (the client sends it as a column unless it has
  `[JsonIgnore]`), a property mapped as a column to a name that is a lookup, a name or condition that cannot be
  read, the properties of a base class that models of different tables inherit, and the positional parameters of a
  record. They do not change the exit code; `validate` checks them. Related records (a property whose type is another
  model) and annotations are left too, without being listed.

Running it again changes nothing, so you can add properties to a model later and scaffold again. It reads the project's
source without building or restoring it, and only reads metadata from the environment. `--type` limits the run to the
models you name, and `--enums` writes an enum for each choice column that is an `int`, named after the class and
property, with a member per option. A multi-select choice becomes a list of its enum (`List<IncidentColours>?`).

Scaffold reads the source the way the compiler does, so a name given as a constant, an attribute or type used through
an alias, and a type of your own that shares a name with a framework type are all understood. The source is compiled
against the framework the tool runs on, without the project's packages; where a name does not resolve, because it comes
from a package or the code does not compile yet, scaffold goes by the name as it is written. For a project with several
target frameworks it reads the first, and says so.

Before `scaffold` or `fix` writes anything, each edited file is parsed and compiled again and held to what the edits
were planned to do. The project's packages are not part of that compilation, so a file is not held to errors it
already had, nor to errors in code that uses a property whose type changed: only the code the tool wrote must compile.
If an edit would break a file, or leave an attribute on another declaration, that file is held back: its diff is
printed so you can report it or make the change by hand, the other files are written as usual, and the exit code is 2.
This is a fault in the tool, not in your model. `--force` writes such a file anyway, with a warning.

The files are then written together. If one of them is read-only, open in another program, gone, or changed on disk
since the tool read it, nothing is written and the error names the file (exit code 2); `--dry-run` gives the same
as a warning. Each file is written beside the original and put in its place in one step, with its attributes kept,
so an interrupted run does not leave a file cut short. If putting a file in place still fails, the error lists the
files already written and the ones that were not.

To start without a class, name the table and its columns:

```bash
dataverse-fluent scaffold --table incident --columns title,duedate,customerid \
  --output Models/Incident.cs --namespace MyApp.Models --url https://yourorg.crm.dynamics.com
```

This writes a new file with the same mapping. Property names come from the columns' schema names. It does not overwrite
an existing file. `--class` and `--namespace` must be C# names, with `@` before a keyword (`--class @event`); the model
is compiled before it is written, and one that would not compile is shown and not written.

## Signing in

The tool signs in with `DefaultAzureCredential`, so any of these works without extra options:

- `az login` (Azure CLI), or a Visual Studio or VS Code sign-in;
- a service principal in `AZURE_CLIENT_ID`, `AZURE_CLIENT_SECRET` and `AZURE_TENANT_ID`, for CI;
- a managed identity.

Pass `--interactive` to sign in with a browser, and `--tenant-id` to choose the tenant. The account needs to read
metadata and the tables the models map. The tool only reads; it never writes to the environment.

When signing in fails, the error lists each credential that was tried and why it failed, such as
`AADSTS7000215: Invalid client secret provided` for a wrong secret in CI. `--verbose` prints the whole exception. The
value of `AZURE_CLIENT_SECRET` is never printed.

## Options

`validate` and `fix` take:

| Option | Meaning |
|---|---|
| `--url`, `-u` | The environment URL. Default: the `DATAVERSE_URL` environment variable |
| `--interactive` | Sign in with a browser |
| `--tenant-id` | The Microsoft Entra tenant |
| `--api-version` | The Web API version. Default: `v9.2` |
| `--type`, `-t` | Check only this model (full or simple name); repeat for several |
| `--resolver` | The full name of an `IDataverseNameResolver` in the project to map its models with, for models mapped by a resolver |
| `--ignore` | Leave out findings with this code, e.g. `DVS015`; for one model or property only, `DVS015:Incident` or `DVS015:Incident.PriorityCode` (simple or full model name; a base class covers the models derived from it). Repeat for several. A code, model or property that does not exist is an error |
| `--warnings-as-errors` | Exit with 1 on warnings too |
| `--no-select-check` | Skip the live `$select` check |
| `--configuration`, `-c` | The build configuration. Default: `Debug` |
| `--framework`, `-f` | The target framework of a multi-targeted project. Default: its first |
| `--no-build` | Use the existing build output. `fix` then does not rebuild or check again after writing |
| `--dry-run` | With `fix`: print a diff and write nothing |
| `--force` | With `fix`: write a file even when the check of its planned edit fails |
| `--change-types` | With `fix`: also make the fixes that change a property's type (DVS018), such as `string` to `Guid?` |
| `--verbose` | Print the stack trace of an unexpected error, and the whole exception when signing in fails |

`scaffold` takes `--url`, `--interactive`, `--tenant-id`, `--api-version`, `--type`, `--dry-run`, `--force` and
`--verbose` as `fix` does (with `--table`, `--dry-run` prints the new model). It does not build the project:
`--configuration` and `--framework` choose how its source is read. It also takes:

| Option | Meaning |
|---|---|
| `--enums` | Write an enum for each choice column, in place of `int` |
| `--skip` | Leave this property alone, e.g. `Incident.Summary` (the simple or full name of the model, or of the base class that declares the property); repeat for several. A name that matches no property is an error |
| `--table` | Write a new model for this table (its logical name) instead of filling in the project's models |
| `--columns` | With `--table`: the logical names of the columns the model gets, separated by commas |
| `--output`, `-o` | With `--table`: the file to write |
| `--namespace` | With `--table`: the namespace of the new model. Default: none |
| `--class` | With `--table`: the class name. Default: from the table's schema name |

The same checks run in a test with the
[Dataverse.Fluent.Schema](https://www.nuget.org/packages/Dataverse.Fluent.Schema) package. See
[Schema Validation](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/Dataverse.Fluent/docs/SCHEMA_VALIDATION.md)
for every finding code.

Licensed under the [MIT License](https://github.com/CraigFranchuk/Dataverse.Fluent/blob/main/LICENSE).
