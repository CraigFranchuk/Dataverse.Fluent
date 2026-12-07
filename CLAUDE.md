## Vision

Dataverse.Fluent is a fluent, strongly typed C# client for the Dataverse Web API. .NET developers work with
Dataverse tables through their own POCOs and explicit fluent calls (`client.Query<T>()`, `client.Entity<T>()`),
without hand-writing OData URLs or JSON. See Dataverse.Fluent/docs/DESIGN_PHILOSOPHY.md.

### The metadata rule

- The client (`Dataverse.Fluent`) never reads environment metadata at runtime: it does not download, cache or parse
  `EntityDefinitions` or `$metadata`. The developer's POCO and explicit method calls are the model.
- Only `Dataverse.Fluent.Schema` and `Dataverse.Fluent.Tool` read metadata, at design time (a test, a CI step, the
  `dataverse-fluent` command), to check and scaffold models.
- A feature that would need metadata at runtime is an explicit call in the client, or a check in Schema/Tool.

### In scope

- Mapping: attributes (`[DataverseEntity]`, `[DataverseColumn]`, `[DataverseLookup]`, `[DataverseLookupTarget]`,
  `[DataverseReadOnly]`). Attributes are the one way to map a model: no name resolvers, no runtime conventions.
- Queries: lambda filters translated to OData query options; unsupported expressions throw `NotSupportedException`
  with a clear message (never silently evaluate client-side). FetchXML for what OData cannot express.
- Writes: explicit create, update, upsert and delete calls; `$batch` changesets for transactions.
- The tool's scaffolding should feel like EF Core database scaffolding: clear, specific CLR types that follow from
  the column types.

### Out of scope (do not build without asking)

- Reading metadata at runtime in the client (see above)
- Migrations / schema changes: Dataverse schema lives in solutions, not code
- Client-side evaluation of untranslatable queries
- Change tracking, a unit-of-work save, lazy loading

### Dataverse realities

- Transactions only through `$batch` changesets; batch size and service-protection limits apply; retries must
  respect Retry-After
- Lookups are a `Guid` mapped with `[DataverseLookup]`, or a `DataverseReference` for a lookup that can point at
  several tables; choices are option-set ints (or enums)
- Upsert and alternate keys are first-class, and explicit (`UsingAlternateKey`); prefer them over read-then-write
- Logical names are lowercase and compared with their case; the model names them explicitly

### Design principles

- Explicit intent over inferred behaviour: the client does what the calls say, nothing it infers
- Escape hatches: FetchXML, and the raw transport (`client.Transport.ExecuteRequestAsync`)
- Async-first; no sync-over-async
- Fail loudly when the request is built, not at runtime on the server
- Every public API gets XML docs and a unit test; translation logic gets tests asserting the generated URL, query
  options and request body

## Build and test

See CONTRIBUTING.md for the commands and conventions; in short:

- Build `Dataverse.Fluent.slnx`. Warnings are errors, with the recommended analyzers (CA1859 and the like): fix them,
  do not suppress them.
- Run the five unit test projects (`Dataverse.Fluent.Tests`, `.Sales.Tests`, `.Testing.Tests`, `.Schema.Tests`,
  `.Tool.Tests`); they run on net10.0 and net11.0. Check that the build has 0 errors first: `dotnet test --no-build`
  after a failed build runs stale binaries.
- Never run the `*.IntegrationTests` projects unless asked: they write to a live environment.
- A change to a package's public API updates `PublicApi/*.approved.txt` (copy the `.received.txt` the test writes;
  the file is in alphabetical order) and gets a CHANGELOG entry under `## Unreleased`, in the package's section.
  Mark a breaking change **Breaking:**. While the library is young, prefer a clean break to an obsolete shim.
- Source files use CRLF line endings; keep them.

## Dataverse behaviour

- A behaviour of Dataverse is confirmed only by an integration test or a dated code comment ("checked 2026-11-20").
  Anything else is labelled "needs live check".
- To record an unconfirmed behaviour, add an opt-in contract test in `Dataverse.Fluent.IntegrationTests/Contracts/`
  that starts with `ContractTest.RequireOptIn()` and a comment saying it has not been run. Do not run it.

## Workflow

- Each change starts from a GitHub issue. Work on a branch named `fix/<issue>-<slug>` (or a feature branch) taken
  from the up-to-date current release branch (`origin/release/2.0.0` now), and move the issue to In progress.
- When the change builds and the unit tests pass, report what changed and what is unverified, then wait. Commit,
  push and open a pull request only when asked; an approval covers that one change.
- Commit title: a short imperative sentence ending in `(#<issue>)`.
- Pull request: against the release branch, with the release milestone. The body starts with `Fixes #<issue>`
  (`Addresses #<issue>` when part of it remains), then `## What changed`, `## Not yet verified against a live
  environment` when there is anything, and `## Tests`. Then move the issue to In review.
