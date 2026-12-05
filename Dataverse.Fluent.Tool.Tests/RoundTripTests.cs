using System.Globalization;
using Dataverse.Fluent.Schema;
using Dataverse.Fluent.Schema.Tests;
using Dataverse.Fluent.Tool.Projects;
using Dataverse.Fluent.Tool.Scaffolding;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Dataverse.Fluent.Tool.Tests;

/// <summary>
/// fix and scaffold end to end. The model's source is compiled and loaded as the tool loads a project, validated
/// against a fake environment, edited by the command, then compiled and validated again. An edit that does not compile,
/// or a fix that does not clear its finding, fails here, where a test of the edited text alone would pass (#276).
/// </summary>
public sealed class RoundTripTests : IDisposable
{
    private readonly string _directory = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"roundtrip-{Guid.NewGuid():N}")).FullName;
    private readonly FakeEnvironment _environment = FakeEnvironment.WithStandardTables();
    private readonly StringWriter _output = new();
    private readonly SourceProject _project;

    public RoundTripTests()
    {
        _project = new SourceProject(_directory);

        // A table found under the model's name in another case, for the fix that corrects the case.
        _environment.MatchesNamesIgnoringCase = true;
        var incident = _environment.Table("incident", "incidents")
            .Column("incidentid", "Uniqueidentifier", update: false)
            .Required("incidentid", "SystemRequired")
            .Column("title", "String")
            .Column("ticketnumber", "String")
            .NotWritable("ticketnumber")
            .Column("productserialnumber", "String")
            .CreateOnly("productserialnumber")
            .Column("new_externalid", "Uniqueidentifier")
            .DateTime("followupby", "UserLocal")
            .Choice("prioritycode", "Picklist", 1, 2, 3)
            .Labels("prioritycode", "High", "Normal", "Low priority")
            .Lookup("customerid", "Customer", ("account", "customerid_account"), ("contact", "customerid_contact"))
            .Lookup("primarycontactid", "Lookup", ("contact", "primarycontactid"))
            .Lookup("new_regionid", "Lookup", ("new_region", "new_RegionId"))
            .Schema("customerid", "CustomerId")
            .Schema("new_regionid", "new_RegionId");
        incident.SchemaName = "Incident";
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
        _output.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ToolSettings Settings() => new()
    {
        Target = Path.Combine(_directory, "Models.csproj"),
        Url = "https://org.crm.dynamics.com",
        // A failure prints its stack trace.
        Verbose = true
    };

    private ToolRunner Runner() => new(_output, _output, _project, _ => _environment.Transport);

    // ───────── fix ─────────

    private const string Entity = "[DataverseEntity(\"incident\", \"incidents\")]";

    private static readonly string[] Title = ["[DataverseColumn(\"title\")]", "public string? Title { get; set; }"];

    private static string Model(string entity, string[] members, bool import = true)
        => (import ? "using System.Text.Json.Serialization;\nusing Dataverse.Fluent;\n\n" : "")
            + $"namespace Models;\n\n{entity}\npublic class Incident\n{{\n{string.Concat(members.Select(m => m.Length == 0 ? "\n" : $"    {m}\n"))}}}\n";

    // One model per fix: each has the finding the fix is for, and nothing else.
    public static TheoryData<SchemaFixKind, string> Fixes => new()
    {
        { SchemaFixKind.SetLogicalName, Model("[DataverseEntity(\"Incident\", \"incidents\")]", Title) },
        { SchemaFixKind.SetEntitySet, Model("[DataverseEntity(\"incident\", \"incident\")]", Title) },
        {
            SchemaFixKind.SetReadOnly, Model(Entity, [
                "[DataverseColumn(\"ticketnumber\")]", "public string? TicketNumber { get; set; }", "",
                "[DataverseColumn(\"productserialnumber\")]", "public string? SerialNumber { get; set; }"])
        },
        // Without the namespace imported: what the fix writes is qualified as the model's own attributes are.
        {
            SchemaFixKind.SetReadOnly, Model("[Dataverse.Fluent.DataverseEntity(\"incident\", \"incidents\")]", [
                "[Dataverse.Fluent.DataverseColumn(\"ticketnumber\")]", "public string? TicketNumber { get; set; }"], import: false)
        },
        {
            SchemaFixKind.SetLookupTargetEntitySet, Model(Entity, [
                "[DataverseLookup(\"primarycontactid\", \"contact\")]", "public Guid? PrimaryContactId { get; set; }"])
        },
        {
            SchemaFixKind.SetLookupNavigationProperty, Model(Entity, [
                "[DataverseLookup(\"primarycontactid\", \"contacts\", NavigationProperty = \"PrimaryContactId\")]", "public Guid? PrimaryContactId { get; set; }"])
        },
        {
            SchemaFixKind.AddLookupTargets, Model(Entity, [
                "[DataverseLookup(\"customerid\")]", "[DataverseLookupTarget(\"account\", \"accounts\", \"customerid_account\")]",
                "public DataverseReference? CustomerId { get; set; }"])
        },
        {
            SchemaFixKind.SetLookupTarget, Model(Entity, [
                "[DataverseLookup(\"customerid\")]", "[DataverseLookupTarget(\"account\", \"account\", \"customerid_Account\")]",
                "[DataverseLookupTarget(\"contact\", \"contacts\", \"customerid_contact\")]", "public DataverseReference? CustomerId { get; set; }"])
        },
        // A lookup read by its value name, and one mapped as a column under its own name.
        {
            SchemaFixKind.MapAsLookup, Model(Entity, [
                "[JsonPropertyName(\"_new_regionid_value\")]", "public Guid? RegionId { get; set; }"])
        },
        {
            SchemaFixKind.MapAsLookup, Model(Entity, [
                "[DataverseColumn(\"primarycontactid\")]", "public Guid? PrimaryContactId { get; set; }"])
        },
        // fix --change-types.
        {
            SchemaFixKind.SetType, Model(Entity, [
                "[DataverseColumn(\"new_externalid\")]", "public string? ExternalId { get; set; }", "",
                "[DataverseColumn(\"followupby\")]", "public string? FollowUpBy { get; set; }"])
        },
    };

    [Theory]
    [MemberData(nameof(Fixes))]
    public async Task AFix_ClearsItsFinding_AndTheModelStillCompiles(SchemaFixKind kind, string source)
    {
        var path = _project.Add("Incident.cs", source);
        Assert.Contains(await FindingsAsync(), f => f.Fix?.Kind == kind);

        var exit = await Runner().FixAsync(Settings() with { ChangeTypes = true }, Ct);

        Assert.True(exit == ExitCodes.Success, _output.ToString());
        Assert.NotEqual(source, await File.ReadAllTextAsync(path, Ct));
        Assert.Empty(Describe(await FindingsAsync()));
    }

    // ───────── scaffold ─────────

    // A file with its own line breaks and indentation, which what scaffold writes into it takes.
    private const string Stub = "using Dataverse.Fluent;\r\n\r\nnamespace Models\r\n{\r\n\t[DataverseEntity(\"incident\")]\r\n\tpublic class Incident\r\n\t{\r\n" +
        "\t\tpublic Guid IncidentId { get; set; }\r\n\r\n" +
        "\t\tpublic string? Title { get; set; }\r\n\r\n" +
        "\t\tpublic string? TicketNumber { get; set; }\r\n\r\n" +
        "\t\tpublic string? ProductSerialNumber { get; set; }\r\n\r\n" +
        "\t\tpublic int PriorityCode { get; set; }\r\n\r\n" +
        "\t\tpublic string? FollowUpBy { get; set; }\r\n\r\n" +
        "\t\tpublic Guid CustomerId { get; set; }\r\n\r\n" +
        "\t\tpublic Guid PrimaryContactId { get; set; }\r\n\r\n" +
        "\t\tpublic Guid New_RegionId { get; set; }\r\n" +
        "\t}\r\n}\r\n";

    [Fact]
    public async Task AScaffoldedModel_Compiles_AndPassesValidate()
    {
        var path = _project.Add("Incident.cs", Stub);

        var exit = await Runner().ScaffoldAsync(Settings() with { Enums = true }, Ct);

        Assert.True(exit == ExitCodes.Success, _output.ToString());
        var text = await File.ReadAllTextAsync(path, Ct);
        Assert.Contains("public enum IncidentPriorityCode", text);
        Assert.Equal(text.ReplaceLineEndings("\r\n"), text);
        Assert.All(text.Split("\r\n"), line => Assert.True(line.TakeWhile(char.IsWhiteSpace).All(c => c == '\t'), $"Indented with spaces: '{line}'"));
        Assert.Empty(Describe(await FindingsAsync()));
    }

    [Fact]
    public async Task AModelScaffoldedForATable_Compiles_AndPassesValidate()
    {
        var exit = await Runner().ScaffoldAsync(Settings() with
        {
            Table = "incident",
            Columns = ["incidentid", "title", "ticketnumber", "productserialnumber", "new_externalid", "followupby", "prioritycode", "customerid", "primarycontactid", "new_regionid"],
            Output = Path.Combine(_directory, "Incident.cs"),
            Namespace = "Models",
            Enums = true
        }, Ct);

        Assert.True(exit == ExitCodes.Success, _output.ToString());
        Assert.Empty(Describe(await FindingsAsync()));
    }

    // ───────── The project ─────────

    // Built and validated as the tool does: the assembly loaded on its own, its models checked against the environment.
    private async Task<IReadOnlyList<SchemaFinding>> FindingsAsync()
    {
        var built = await _project.ResolveAsync(Settings(), build: true, Ct);
        var models = ModelLoader.FindModels(ModelLoader.Load(built.AssemblyPath), []);
        Assert.NotEmpty(models);
        return (await DataverseSchemaValidator.ValidateAsync(_environment.Transport, models, new SchemaValidationOptions(), Ct)).Findings;
    }

    private static IEnumerable<string> Describe(IEnumerable<SchemaFinding> findings)
        => findings.Select(f => $"{f.Code} {f.Location}: {f.Message}");

    /// <summary>
    /// The .cs files of a folder, compiled with the compiler the tool reads source with, as a project with implicit
    /// usings and nullable reference types: a round trip without <c>dotnet build</c>. A build that fails is a
    /// <see cref="ToolException"/>, as it is for a project.
    /// </summary>
    private sealed class SourceProject(string directory) : IProjectResolver
    {
        private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(() =>
        [
            .. ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(p => Path.GetFileNameWithoutExtension(p) is var name && (name.StartsWith("System.", StringComparison.Ordinal) || name is "System" or "netstandard"))
                .Append(typeof(DataverseReference).Assembly.Location)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(p => MetadataReference.CreateFromFile(p))
        ]);

        private int _builds;

        public string Add(string name, string text)
        {
            var path = Path.Combine(directory, name);
            File.WriteAllText(path, text);
            return path;
        }

        private List<string> Sources => [.. Directory.GetFiles(directory, "*.cs").Order(StringComparer.Ordinal)];

        public Task<ProjectOutput> ResolveAsync(ToolSettings settings, bool build, CancellationToken ct)
        {
            var trees = Sources.Select(p => CSharpSyntaxTree.ParseText(File.ReadAllText(p), path: p, cancellationToken: ct)).ToList();
            trees.Add(CSharpSyntaxTree.ParseText(string.Concat(ModelSemantics.ImplicitUsings.Select(u => $"global using {u};\n")), cancellationToken: ct));
            var compilation = CSharpCompilation.Create("Models", trees, References.Value,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));

            // Each build in a folder of its own, as a project's output is replaced by the next build.
            var folder = Directory.CreateDirectory(Path.Combine(directory, "bin", (++_builds).ToString(CultureInfo.InvariantCulture))).FullName;
            var path = Path.Combine(folder, "Models.dll");
            using (var file = File.Create(path))
            {
                var result = compilation.Emit(file, cancellationToken: ct);
                if (!result.Success)
                    throw new ToolException($"The build failed:{Environment.NewLine}{string.Join(Environment.NewLine, result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error))}");
            }

            return Task.FromResult(new ProjectOutput(path, Sources));
        }

        public Task<ProjectSources> ReadSourcesAsync(ToolSettings settings, CancellationToken ct)
            => Task.FromResult(new ProjectSources(Sources, NullableContextOptions.Enable, ModelSemantics.ImplicitUsings));
    }
}
