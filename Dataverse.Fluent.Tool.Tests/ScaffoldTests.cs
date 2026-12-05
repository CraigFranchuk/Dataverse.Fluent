using Dataverse.Fluent.Schema.Tests;
using Dataverse.Fluent.Tool.Fixing;
using Dataverse.Fluent.Tool.Projects;
using Dataverse.Fluent.Tool.Scaffolding;

namespace Dataverse.Fluent.Tool.Tests;

/// <summary>The scaffold command: filling in a project's models, and writing a new one, from a fake environment.</summary>
public class ScaffoldTests : IDisposable
{
    private const string Stub = """
        using System.Text.Json.Serialization;
        using Dataverse.Fluent;

        namespace App.Models;

        [DataverseEntity("incident")]
        public partial class Incident
        {
            public Guid IncidentId { get; set; }

            /// <summary>The title.</summary>
            public string Title { get; set; }

            public DateTime DueDate { get; set; }

            public double Revenue { get; set; }

            public int PriorityCode { get; set; }

            public Guid CustomerId { get; set; }

            public Guid? PrimaryContactId { get; set; }

            public Guid New_RegionId { get; set; }

            public DateTime? CreatedOn { get; set; }

            [JsonPropertyName("followupby")]
            public DateOnly? FollowUpBy { get; set; }

            [JsonIgnore]
            public string Scratch { get; set; }

            public string Summary => Title;
        }
        """;

    private const string Scaffolded = """
        using System.Text.Json.Serialization;
        using Dataverse.Fluent;

        namespace App.Models;

        [DataverseEntity("incident", "incidents")]
        public partial class Incident
        {
            [DataverseReadOnly(DataverseOperation.Update)]
            [DataverseColumn("incidentid")]
            public Guid IncidentId { get; set; }

            /// <summary>The title.</summary>
            [DataverseColumn("title")]
            public string Title { get; set; }

            [DataverseColumn("duedate")]
            public DateOnly? DueDate { get; set; }

            [DataverseColumn("revenue")]
            public decimal? Revenue { get; set; }

            [DataverseColumn("prioritycode")]
            public int? PriorityCode { get; set; }

            [DataverseLookup("customerid")]
            [DataverseLookupTarget("account", "accounts", "customerid_account")]
            [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
            public DataverseReference? CustomerId { get; set; }

            [DataverseLookup("primarycontactid", "contacts")]
            public Guid? PrimaryContactId { get; set; }

            [DataverseLookup("new_regionid", "new_regions", NavigationProperty = "new_RegionId")]
            public Guid? New_RegionId { get; set; }

            [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
            [DataverseColumn("createdon")]
            public DateTime? CreatedOn { get; set; }

            [JsonPropertyName("followupby")]
            public DateTime? FollowUpBy { get; set; }

            [JsonIgnore]
            public string Scratch { get; set; }

            public string Summary => Title;
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"scaffold-{Guid.NewGuid():N}");
    private readonly FakeEnvironment _environment = FakeEnvironment.WithStandardTables();
    private readonly StringWriter _output = new();

    public ScaffoldTests()
    {
        Directory.CreateDirectory(_directory);
        var incident = _environment.Table("incident", "incidents")
            .Column("incidentid", "Uniqueidentifier", update: false)
            .Required("incidentid", "SystemRequired")
            .Column("title", "String")
            .Column("revenue", "Money")
            .Column("entityimage", "Virtual", typeName: "ImageType")
            .Column("somethingnew", "Mystery")
            .DateTime("followupby", "UserLocal")
            .DateTime("duedate", "DateOnly")
            .DateTime("createdon", "UserLocal", create: false, update: false)
            .Choice("prioritycode", "Picklist", 1, 2, 3)
            .Labels("prioritycode", "High", "Normal", "Low priority")
            .MultiSelect("new_colours", 1, 2)
            .Labels("new_colours", "Red", "Blue")
            .Lookup("customerid", "Customer", ("account", "customerid_account"), ("contact", "customerid_contact"))
            .Lookup("primarycontactid", "Lookup", ("contact", "primarycontactid"))
            .Lookup("new_regionid", "Lookup", ("new_region", "new_RegionId"))
            .Schema("followupby", "FollowupBy")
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

    // The properties the next scaffold leaves alone, as --skip names them.
    private string[] Skip { get; set; } = [];

    // Raw strings take the line endings of this file, which depend on the checkout; the tests use LF.
    private static string N(string text) => text.ReplaceLineEndings("\n");

    private Task<(string Text, ScaffoldResult Result)> ScaffoldAsync(string source, bool nullable = true, bool enums = false, params string[] types)
        => ScaffoldAsync(source, nullable, enums, implicitUsings: true, types);

    private async Task<(string Text, ScaffoldResult Result)> ScaffoldAsync(string source, bool nullable, bool enums, bool implicitUsings, params string[] types)
    {
        var file = SourceFile.Parse("Incident.cs", N(source));
        var result = await new ModelScaffolder(_environment.Transport, nullable ? Microsoft.CodeAnalysis.NullableContextOptions.Enable : Microsoft.CodeAnalysis.NullableContextOptions.Disable, enums, implicitUsings ? ModelSemantics.ImplicitUsings : [], Skip).ScaffoldAsync([file], types, Ct);
        Assert.Null(file.Verify());
        return (file.Edited().ToString(), result);
    }

    // Several files of one project, each edited where its properties are.
    private async Task<(Dictionary<string, string> Text, ScaffoldResult Result)> ScaffoldFilesAsync(bool enums, string[] types, params (string Path, string Source)[] sources)
    {
        var files = sources.Select(s => SourceFile.Parse(s.Path, N(s.Source))).ToList();
        var result = await new ModelScaffolder(_environment.Transport, Microsoft.CodeAnalysis.NullableContextOptions.Enable, enums, ModelSemantics.ImplicitUsings, Skip).ScaffoldAsync(files, types, Ct);
        Assert.All(files, f => Assert.Null(f.Verify()));
        return (files.ToDictionary(f => f.Path, f => f.Edited().ToString()), result);
    }

    // ───────── Filling in a model ─────────

    [Fact]
    public async Task AStub_GetsItsEntitySet_Mappings_ReadOnlyMarkers_AndCorrectedTypes()
    {
        var (text, result) = await ScaffoldAsync(Stub);

        Assert.Equal(N(Scaffolded), text);
        Assert.Empty(result.Misses);
        Assert.Equal(1, result.Models);
        Assert.Empty(result.Skipped); // Summary is computed, which the client leaves alone
        // DueDate, Revenue, CustomerId and FollowUpBy; the types that already hold their column are kept as written.
        Assert.Equal(6, result.Changes.Count(c => c.TypeChanged));
        Assert.Contains(result.Changes, c => c is { Location: "Incident.CustomerId", Description: "mapped to the lookup 'customerid' (account, contact); type Guid -> DataverseReference?" });
        Assert.Contains(result.Changes, c => c is { Location: "Incident.IncidentId", Description: "mapped to 'incidentid'; read-only on update" });
        Assert.Contains(result.Changes, c => c is { Location: "Incident.FollowUpBy", Description: "type DateOnly? -> DateTime?" });
        Assert.Contains(result.Changes, c => c is { Location: "Incident", Description: "entity set \"incidents\"" });
    }

    [Fact]
    public async Task AScaffoldedModel_IsLeftAsItIs_WhenScaffoldedAgain()
    {
        var (text, result) = await ScaffoldAsync(Scaffolded);

        Assert.Equal(N(Scaffolded), text);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Misses);
    }

    // Without the project's symbols neither is defined, and the #else copy was the one mapped and retyped (#255).
    [Fact]
    public async Task APropertyUnderAnIf_IsScaffoldedInTheBranchTheCompilerBuilds()
    {
        var source = N("""
            [Dataverse.Fluent.DataverseEntity("incident", "incidents")]
            public class Incident
            {
            #if NET8_0_OR_GREATER
                public DateOnly? DueDate { get; set; }
            #else
                public DateTime? DueDate { get; set; }
            #endif
            }
            """);
        var options = Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default.WithPreprocessorSymbols("NET8_0_OR_GREATER");
        var file = SourceFile.Parse("Incident.cs", source, options);

        var result = await new ModelScaffolder(_environment.Transport, Microsoft.CodeAnalysis.NullableContextOptions.Enable, false, ModelSemantics.ImplicitUsings, Skip).ScaffoldAsync([file], [], Ct);

        Assert.Null(file.Verify());
        var text = file.Edited().ToString();
        var change = Assert.Single(result.Changes, c => c.Location == "Incident.DueDate");
        Assert.False(change.TypeChanged);
        Assert.Contains("\"duedate\")]\n    public DateOnly? DueDate { get; set; }\n#else\n    public DateTime? DueDate { get; set; }\n#endif", text);
    }

    // The library maps Amount to 'revenue'. Read as 'title', the first in the source, it was retyped string? (#257).
    [Theory]
    [InlineData("[JsonPropertyName(\"title\")]\n    [DataverseColumn(\"revenue\")]")]
    [InlineData("[DataverseColumn(\"revenue\")]\n    [JsonPropertyName(\"title\")]")]
    [InlineData("[JsonPropertyName(\"title\"), DataverseColumn(\"revenue\")]")]
    public async Task APropertyWithBothMappingAttributes_IsCheckedAgainstTheColumnOfDataverseColumn(string attributes)
    {
        var source = N($$"""
            using System.Text.Json.Serialization;
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                {{attributes}}
                public decimal? Amount { get; set; }
            }
            """);

        var (text, result) = await ScaffoldAsync(source);

        Assert.Equal(source, text);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Misses);
    }

    // 'incidentid' is a Guid column, but the converter decides what the property holds: retyped Guid?, the
    // JsonConverter<string> would no longer match it. The mapping and the read-only marker are still written (#258).
    [Theory]
    [InlineData("[DataverseColumn(\"incidentid\")]\n    [JsonConverter(typeof(TextIdConverter))]", "mapped")]
    [InlineData("[JsonConverter(typeof(TextIdConverter))]", "unmapped")]
    [InlineData("[TextId]", "derived")]
    public async Task APropertyWithItsOwnConverter_KeepsItsType(string attributes, string layout)
    {
        var source = N($$"""
            using System.Text.Json;
            using System.Text.Json.Serialization;
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                {{attributes}}
                public string IncidentId { get; set; }
            }

            public sealed class TextIdAttribute() : JsonConverterAttribute(typeof(TextIdConverter));

            public sealed class TextIdConverter : JsonConverter<string>
            {
                public override string Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => reader.GetString();

                public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
            }
            """);

        var (text, result) = await ScaffoldAsync(source);

        Assert.Contains("public string IncidentId { get; set; }", text);
        Assert.DoesNotContain("Guid", text);
        Assert.Contains("[DataverseReadOnly(DataverseOperation.Update)]", text);
        var change = Assert.Single(result.Changes);
        Assert.Equal(layout == "mapped" ? "read-only on update" : "mapped to 'incidentid'; read-only on update", change.Description);
        Assert.Empty(result.Misses);
    }

    // ───────── Nullable annotations, where the property is (#266) ─────────

    // Decided by the project's Nullable property alone: string? under #nullable disable is warning CS8632 (an error
    // with warnings as errors), and a plain reference type under #nullable enable promises a value the column may
    // not have. <Nullable>annotations</Nullable> was read as off.
    [Theory]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Enable, "", "DataverseReference?", "List<int>?")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Enable, "#nullable disable", "DataverseReference", "List<int>")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Disable, "", "DataverseReference", "List<int>")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Disable, "#nullable enable", "DataverseReference?", "List<int>?")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Disable, "#nullable enable annotations", "DataverseReference?", "List<int>?")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Enable, "#nullable disable annotations", "DataverseReference", "List<int>")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Annotations, "", "DataverseReference?", "List<int>?")]
    [InlineData(Microsoft.CodeAnalysis.NullableContextOptions.Warnings, "", "DataverseReference", "List<int>")]
    public async Task AReferenceType_IsAnnotated_AsTheNullableContextWhereItIsWritten(Microsoft.CodeAnalysis.NullableContextOptions project, string directive, string lookup, string list)
    {
        var file = SourceFile.Parse("Incident.cs", N($$"""
            {{directive}}
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public Guid CustomerId { get; set; }

                public int New_Colours { get; set; }
            }
            """));

        await new ModelScaffolder(_environment.Transport, project, enums: false, ModelSemantics.ImplicitUsings).ScaffoldAsync([file], [], Ct);

        var text = file.Edited().ToString();
        Assert.Contains($"    public {lookup} CustomerId {{ get; set; }}", text);
        Assert.Contains($"    public {list} New_Colours {{ get; set; }}", text);
    }

    // A directive between two properties: each is written as the context at its own place.
    [Fact]
    public async Task ADirectiveBetweenProperties_DecidesForTheOnesAfterIt()
    {
        var file = SourceFile.Parse("Incident.cs", N("""
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public Guid CustomerId { get; set; }

            #nullable disable
                public int New_Colours { get; set; }
            #nullable restore
            }
            """));

        await new ModelScaffolder(_environment.Transport, Microsoft.CodeAnalysis.NullableContextOptions.Enable, enums: true, ModelSemantics.ImplicitUsings).ScaffoldAsync([file], [], Ct);

        var text = file.Edited().ToString();
        Assert.Contains("    public DataverseReference? CustomerId { get; set; }", text);
        Assert.Contains("    public List<IncidentNew_Colours> New_Colours { get; set; }", text);
    }

    [Theory]
    [InlineData("enable", Microsoft.CodeAnalysis.NullableContextOptions.Enable)]
    [InlineData("Enable", Microsoft.CodeAnalysis.NullableContextOptions.Enable)]
    [InlineData("annotations", Microsoft.CodeAnalysis.NullableContextOptions.Annotations)]
    [InlineData("warnings", Microsoft.CodeAnalysis.NullableContextOptions.Warnings)]
    [InlineData("disable", Microsoft.CodeAnalysis.NullableContextOptions.Disable)]
    [InlineData(null, Microsoft.CodeAnalysis.NullableContextOptions.Disable)]
    public void TheProjectsNullableProperty_IsReadAsTheCompilerReadsIt(string? value, Microsoft.CodeAnalysis.NullableContextOptions expected)
        => Assert.Equal(expected, DotnetProjectResolver.Nullable(value));

    // ───────── A type change and the property's initializer (#260) ─────────

    // = "" is how a non-nullable string is declared with nullable reference types on. Kept under the new type, the
    // declaration itself did not compile: public Guid? IncidentId { get; set; } = "";
    [Theory]
    [InlineData("string IncidentId { get; set; } = \"\";", "Guid? IncidentId { get; set; }", "type string -> Guid? (initializer = \"\" removed)")]
    [InlineData("string IncidentId { get; set; } = string.Empty;", "Guid? IncidentId { get; set; }", "type string -> Guid? (initializer = string.Empty removed)")]
    [InlineData("string IncidentId { get; set; } = null!;", "Guid? IncidentId { get; set; }", "type string -> Guid? (initializer = null! removed)")]
    [InlineData("double Revenue { get; set; } = 0.0; // none yet", "decimal? Revenue { get; set; } // none yet", "type double -> decimal? (initializer = 0.0 removed)")]
    [InlineData("double Revenue { get; set; } = -1;", "decimal? Revenue { get; set; }", "type double -> decimal? (initializer = -1 removed)")]
    // Still what it was, made nullable: the initializer compiles as it is.
    [InlineData("int PriorityCode { get; set; } = 2;", "int? PriorityCode { get; set; } = 2;", "type int -> int?")]
    public async Task ATypeChange_TakesAnInitializerOfTheOldTypeWithIt(string declared, string expected, string note)
    {
        var (text, result) = await ScaffoldAsync($$"""
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public {{declared}}
            }
            """);

        Assert.Contains($"    public {expected}\n", text);
        Assert.EndsWith(note, Assert.Single(result.Changes).Description, StringComparison.Ordinal);
        Assert.Empty(result.Skipped);
    }

    // The tool does not know what Defaults.Id should become: the type is kept and the property listed, and its
    // mapping and read-only marker are still written. No enum is written for a property that does not take it.
    [Fact]
    public async Task ATypeChange_IsNotMade_OverAnInitializerItCannotRewrite()
    {
        var (text, result) = await ScaffoldAsync("""
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public string IncidentId { get; set; } = Defaults.Id;

                public int PriorityCode { get; set; } = Defaults.Priority;
            }
            """, enums: true);

        Assert.Contains("    [DataverseReadOnly(DataverseOperation.Update)]\n    [DataverseColumn(\"incidentid\")]\n    public string IncidentId { get; set; } = Defaults.Id;", text);
        Assert.Contains("    [DataverseColumn(\"prioritycode\")]\n    public int PriorityCode { get; set; } = Defaults.Priority;", text);
        Assert.DoesNotContain("enum", text);
        Assert.All(result.Changes, c => Assert.False(c.TypeChanged));
        Assert.Empty(result.Misses);
        Assert.Equal(
            [
                new ScaffoldSkip("Incident.IncidentId", "its type was not changed to Guid?: its initializer, = Defaults.Id, was written for string and would not compile with Guid?"),
                new ScaffoldSkip("Incident.PriorityCode", "its type was not changed to IncidentPriorityCode?: its initializer, = Defaults.Priority, was written for int and would not compile with IncidentPriorityCode?")
            ],
            result.Skipped);
    }

    // Inside App.System.Models, "System.Guid" is looked for in App.System; and a second part that does not import
    // Dataverse.Fluent, inside Contoso.Dataverse, cannot name it from there either (#261).
    [Fact]
    public async Task ANewTypeOrAttribute_StartsAtTheGlobalNamespace_WhereItsNamespaceIsHidden()
    {
        var (text, result) = await ScaffoldAsync("""
            namespace Contoso.Dataverse.System
            {
                [global::Dataverse.Fluent.DataverseEntity("incident", "incidents")]
                public partial class Incident
                {
                    public string IncidentId { get; set; }
                }

                public partial class Incident
                {
                    public string Title { get; set; }
                }
            }
            """, nullable: true, enums: false, implicitUsings: false);

        Assert.Contains("    public global::System.Guid? IncidentId { get; set; }", text);
        Assert.Contains("        [global::Dataverse.Fluent.DataverseColumn(\"title\")]\n        public string Title", text);
        Assert.Equal(2, result.Changes.Count);
    }

    // ───────── Properties written outside the model's declaration (#259) ─────────

    // The second part was not read at all: Revenue stayed a double, and the misspelled Titel was not reported.
    [Fact]
    public async Task APropertyInAnotherPart_IsScaffoldedInItsOwnFile()
    {
        var (text, result) = await ScaffoldFilesAsync(false, [],
            ("Incident.cs", """
                using Dataverse.Fluent;

                [DataverseEntity("incident", "incidents")]
                public partial class Incident
                {
                    public string Title { get; set; }
                }
                """),
            ("Incident.Money.cs", """
                public partial class Incident
                {
                    public double Revenue { get; set; }

                    public string Titel { get; set; }
                }
                """));

        Assert.Equal(1, result.Models);
        Assert.Contains("[DataverseColumn(\"title\")]", text["Incident.cs"]);
        // The second file does not import the namespace, so the attribute is written in full there.
        Assert.Equal(N("""
            public partial class Incident
            {
                [Dataverse.Fluent.DataverseColumn("revenue")]
                public decimal? Revenue { get; set; }

                public string Titel { get; set; }
            }
            """), text["Incident.Money.cs"]);
        Assert.Contains(result.Changes, c => c is { File: "Incident.Money.cs", Location: "Incident.Revenue", TypeChanged: true });
        Assert.Equal("Incident.Titel", Assert.Single(result.Misses).Location);
    }

    [Fact]
    public async Task APropertyOfABaseClass_IsScaffoldedOnce_WhereItIsDeclared()
    {
        var (text, result) = await ScaffoldFilesAsync(true, [],
            ("Tracked.cs", """
                using Dataverse.Fluent;

                public abstract class Tracked<T>
                {
                    public DateTime DueDate { get; set; }

                    public int? PriorityCode { get; set; }

                    public virtual string Title { get; set; }
                }
                """),
            ("Incident.cs", """
                using Dataverse.Fluent;

                [DataverseEntity("incident", "incidents")]
                public class Incident : Tracked<Incident>
                {
                    [DataverseColumn("title")]
                    public override string Title { get; set; }
                }

                [DataverseEntity("incident", "incidents")]
                public class IncidentSummary : Tracked<IncidentSummary>
                {
                }
                """));

        Assert.Equal(2, result.Models);
        Assert.Equal(N("""
            using Dataverse.Fluent;

            public abstract class Tracked<T>
            {
                [DataverseColumn("duedate")]
                public DateOnly? DueDate { get; set; }

                [DataverseColumn("prioritycode")]
                public TrackedPriorityCode? PriorityCode { get; set; }

                [DataverseColumn("title")]
                public virtual string Title { get; set; }
            }

            public enum TrackedPriorityCode
            {
                High = 1,
                Normal = 2,
                LowPriority = 3
            }

            """).TrimEnd('\n'), text["Tracked.cs"].TrimEnd('\n'));
        Assert.Equal(["Tracked.DueDate", "Tracked.PriorityCode", "Tracked.Title"], result.Changes.Select(c => c.Location));
        Assert.All(result.Changes, c => Assert.Equal("Tracked.cs", c.File));
        Assert.Empty(result.Misses);
        Assert.Empty(result.Skipped);
    }

    // One of the two tables has no 'createdon' here, and a column can be read-only on one table and not on the
    // other: the base class is left, with one line, whichever models the run was asked for.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ABaseClassOfModelsOfDifferentTables_IsLeft_AndListedOnce(bool oneModel)
    {
        const string Source = """
            using Dataverse.Fluent;

            public abstract class Tracked
            {
                public DateTime? CreatedOn { get; set; }

                public string Name { get; set; }

                public string Label => Name;
            }

            [DataverseEntity("incident", "incidents")]
            public class Incident : Tracked
            {
            }

            [DataverseEntity("account", "accounts")]
            public class Account : Tracked
            {
            }
            """;

        var (text, result) = await ScaffoldAsync(Source, types: oneModel ? ["Incident"] : []);

        Assert.Equal(N(Source), text);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Misses);
        Assert.Equal(
            new ScaffoldSkip("Tracked", "CreatedOn, Name: inherited by models of different tables (account, incident), which can need different mappings"),
            Assert.Single(result.Skipped));
    }

    [Fact]
    public async Task ThePositionalParametersOfARecord_AreListed_AndItsPropertiesScaffolded()
    {
        var (text, result) = await ScaffoldAsync("""
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public record IncidentRecord(string Title, double Revenue)
            {
                public DateTime DueDate { get; set; }
            }
            """);

        Assert.Contains("public record IncidentRecord(string Title, double Revenue)", text);
        Assert.Contains("[DataverseColumn(\"duedate\")]", text);
        Assert.Equal("IncidentRecord.DueDate", Assert.Single(result.Changes).Location);
        Assert.Equal(
            new ScaffoldSkip("IncidentRecord", "Title, Revenue: positional parameters of a record are not filled in; declare them as properties to have them scaffolded"),
            Assert.Single(result.Skipped));
    }

    [Theory]
    [InlineData("Tracked.DueDate")]
    [InlineData("Incident.DueDate")]
    [InlineData("IncidentRecord.Revenue")]
    public async Task Skip_NamesAnInheritedPropertyByItsClassOrItsModel_AndARecordParameter(string skip)
    {
        Skip = [skip];
        var (_, result) = await ScaffoldAsync("""
            using Dataverse.Fluent;

            public abstract class Tracked
            {
                public DateTime DueDate { get; set; }
            }

            [DataverseEntity("incident", "incidents")]
            public class Incident : Tracked
            {
            }

            [DataverseEntity("incident", "incidents")]
            public record IncidentRecord(double Revenue);
            """);

        Assert.Equal(skip.EndsWith("DueDate", StringComparison.Ordinal) ? 0 : 1, result.Changes.Count);
        Assert.Equal(skip.EndsWith("Revenue", StringComparison.Ordinal) ? 0 : 1, result.Skipped.Count);
    }

    [Fact]
    public async Task APropertyThatMatchesNoColumn_IsLeftAlone_AndReported()
    {
        var source = """
            [Dataverse.Fluent.DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public string Titel { get; set; }

                public string CustomerIdName { get; set; }

                [System.Text.Json.Serialization.JsonPropertyName("Incident_Tasks")]
                public List<Task> Tasks { get; set; }
            }
            """;

        var (text, result) = await ScaffoldAsync(source);

        Assert.Equal(N(source), text);
        Assert.Equal(2, result.Misses.Count);
        Assert.Equal(("Incident.Titel", "No column 'titel' on incident.", "Did you mean 'title'?"), (result.Misses[0].Location, result.Misses[0].Message, result.Misses[0].Suggestion));
        Assert.Equal("Map 'customerid' instead.", result.Misses[1].Suggestion);
    }

    [Fact]
    public async Task APropertyIgnoredOnlyConditionally_IsStillAColumn()
    {
        var (text, result) = await ScaffoldAsync("""
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                public string Title { get; set; }

                [JsonIgnore(Condition = JsonIgnoreCondition.Always)]
                public double Revenue { get; set; }
            }
            """);

        Assert.Contains(N("""
                [DataverseColumn("title")]
                [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
                public string Title { get; set; }
            """), text);
        Assert.Contains("public double Revenue", text);
        Assert.DoesNotContain("revenue", text);
        Assert.Single(result.Changes);
        Assert.Empty(result.Misses);
    }

    [Fact]
    public async Task APropertyMappedToALookupsName_IsLeftToValidate()
    {
        var source = """
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                [JsonPropertyName("primarycontactid")]
                public Contact PrimaryContact { get; set; }

                [DataverseColumn("customerid")]
                public string CustomerId { get; set; }
            }
            """;

        var (text, result) = await ScaffoldAsync(source);

        Assert.Equal(N(source), text);
        Assert.Empty(result.Changes);
        Assert.Empty(result.Misses);
        Assert.Equal(
            [
                new ScaffoldSkip("Incident.PrimaryContact", "it is mapped to 'primarycontactid' as a column, and that is a lookup on the table"),
                new ScaffoldSkip("Incident.CustomerId", "it is mapped to 'customerid' as a column, and that is a lookup on the table")
            ],
            result.Skipped);
    }

    [Fact]
    public async Task AttributesGoRightBeforeTheProperty_WhenItSharesItsLine()
    {
        var (text, result) = await ScaffoldAsync("""
            [DataverseEntity("incident", "incidents")]
            public class Incident { public Guid IncidentId { get; set; } public int Title { get; set; } }
            """);

        Assert.Equal(N("""
            [DataverseEntity("incident", "incidents")]
            public class Incident { [DataverseReadOnly(DataverseOperation.Update)] [DataverseColumn("incidentid")] public Guid IncidentId { get; set; } [DataverseColumn("title")] public string? Title { get; set; } }
            """), text);
        Assert.Equal(2, result.Changes.Count);
    }

    [Fact]
    public async Task AnEntitySetGivenAsAConstant_IsRead_AndNotRewritten()
    {
        const string source = """
            using Dataverse.Fluent;

            [DataverseEntity(Tables.Incident, Tables.Incidents)]
            public class Incident
            {
                [DataverseColumn(Tables.Title)]
                public int Title { get; set; }
            }

            public static class Tables
            {
                public const string Incident = "incident";
                public const string Incidents = "incid" + "ents";
                public const string Title = nameof(Title);
            }
            """;

        // The constants hold the right names: the table is found by one, and the entity set needs no change.
        var (text, result) = await ScaffoldAsync(source.Replace("nameof(Title)", "\"title\""));
        Assert.Contains("[DataverseEntity(Tables.Incident, Tables.Incidents)]", text);
        Assert.Equal(("Incident.Title", "type int -> string?"), (Assert.Single(result.Changes).Location, result.Changes[0].Description));
        Assert.Empty(result.Misses);
        Assert.Empty(result.Skipped);

        // A wrong one is reported, since scaffolding does not rewrite a constant.
        (text, result) = await ScaffoldAsync(source.Replace("\"incid\" + \"ents\"", "\"incident\""));
        Assert.Contains("public const string Incidents = \"incident\";", text);
        var miss = Assert.Single(result.Misses);
        Assert.Equal(("Incident", "The entity set is \"incidents\", but Tables.Incidents is \"incident\".", "Change the constant, or write the entity set as a string."),
            (miss.Location, miss.Message, miss.Suggestion));
    }

    [Fact]
    public async Task AnEntitySetThatCannotBeRead_IsLeftToValidate()
    {
        var (text, result) = await ScaffoldAsync("""
            [DataverseEntity("incident", EntitySets.Incidents)]
            public class Incident
            {
                public string Title { get; set; }
            }
            """);

        Assert.Contains("[DataverseEntity(\"incident\", EntitySets.Incidents)]", text);
        Assert.Equal("Incident.Title", Assert.Single(result.Changes).Location);
        Assert.Empty(result.Misses);
        Assert.Equal(new ScaffoldSkip("Incident", "its entity set, EntitySets.Incidents, is not a constant the tool can read"), Assert.Single(result.Skipped));
    }

    [Fact]
    public async Task ANavigationProperty_IsNotMatchedToAColumn()
    {
        var source = """
            using System.Collections.Generic;
            using Dataverse.Fluent;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public Contact PrimaryContact { get; set; }

                public List<Contact> Contacts { get; set; }

                public Contact[] More { get; set; }
            }

            [EntitySet("contacts")]
            public class Contact
            {
            }
            """;

        var (text, result) = await ScaffoldAsync(source);

        Assert.Equal(N(source), text);
        Assert.Empty(result.Misses);
        Assert.Empty(result.Skipped);
    }

    [Fact]
    public async Task AnAttributeIsKnownByItsType_NotOnlyItsName()
    {
        var (text, result) = await ScaffoldAsync("""
            using Dataverse.Fluent;
            using Column = Dataverse.Fluent.DataverseColumnAttribute;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                [Column("title")]
                public string Title { get; set; }

                [JsonIgnore]
                public double Revenue { get; set; }
            }

            // Not System.Text.Json's: the property is still a column.
            public sealed class JsonIgnoreAttribute : System.Attribute
            {
            }
            """);

        Assert.DoesNotContain("[DataverseColumn(\"title\")]", text);
        Assert.Contains(N("""
                [DataverseColumn("revenue")]
                [JsonIgnore]
                public decimal? Revenue { get; set; }
            """), text);
        Assert.Equal("Incident.Revenue", Assert.Single(result.Changes).Location);
    }

    [Fact]
    public async Task ATypeIsKnownByWhatItIs_NotOnlyItsName()
    {
        var (text, result) = await ScaffoldAsync("""
            using Dataverse.Fluent;
            using Id = System.Guid;

            namespace App;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public Id IncidentId { get; set; }

                public System.Nullable<System.DateOnly> DueDate { get; set; }

                public Guid PrimaryContactId { get; set; }
            }

            // The model's own type, which happens to be called Guid: it is not replaced.
            public readonly record struct Guid(string Value);
            """);

        // The alias and the long form already hold their columns.
        Assert.Contains("public Id IncidentId", text);
        Assert.Contains("public System.Nullable<System.DateOnly> DueDate", text);
        Assert.Contains("public Guid PrimaryContactId", text);
        Assert.DoesNotContain(result.Changes, c => c.TypeChanged);
    }

    [Fact]
    public async Task ASkippedProperty_IsLeftAlone_AndNotReported()
    {
        const string source = """
            namespace App;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public string Titel { get; set; }
                public string Scratch { get; set; }
                public string Title { get; set; }
            }
            """;

        Skip = ["Incident.Titel", "App.Incident.Scratch"];
        var (text, result) = await ScaffoldAsync(source);

        Assert.Empty(result.Misses);
        Assert.Empty(result.Skipped);
        Assert.Equal("Incident.Title", Assert.Single(result.Changes).Location);
        Assert.Contains("    public string Titel { get; set; }\n    public string Scratch { get; set; }\n    [DataverseColumn", text);

        // A name that matches no property would skip nothing.
        Skip = ["Incident.Tittle"];
        var ex = await Assert.ThrowsAsync<ToolException>(() => ScaffoldAsync(source));
        Assert.Equal("--skip: 'Incident.Tittle' is not a property of a model that was read. Name a property as Model.Property.", ex.Message);
    }

    [Fact]
    public async Task AComputedProperty_IsLeftAlone_ButOneWithABackingFieldIsAColumn()
    {
        var (text, result) = await ScaffoldAsync("""
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                private string _title;

                public string Title
                {
                    get => _title;
                    set => _title = value;
                }

                public string DisplayName { get { return Title + "!"; } }

                public string Shout { get => Title.ToUpperInvariant(); }
            }
            """);

        Assert.Contains("    [DataverseColumn(\"title\")]\n    public string Title\n", text);
        Assert.Equal("Incident.Title", Assert.Single(result.Changes).Location);
        Assert.Empty(result.Misses);
        // No set or init accessor and no mapping: the client neither selects nor writes them, so there is nothing to report.
        Assert.Empty(result.Skipped);
    }

    [Theory]
    [InlineData("", "System.DateOnly?", "System.Guid?")]
    [InlineData("using System;", "DateOnly?", "Guid?")]
    [InlineData("global using System;", "DateOnly?", "Guid?")]
    public async Task ACorrectedType_IsQualified_WhenSystemIsNotImported(string @using, string date, string id)
    {
        var (text, _) = await ScaffoldAsync($$"""
            {{@using}}
            namespace App;

            [Dataverse.Fluent.DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public int DueDate { get; set; }
                public string PrimaryContactId { get; set; }
                public int Title { get; set; }
            }
            """, nullable: true, enums: false, implicitUsings: false);

        Assert.Contains($"public {date} DueDate", text);
        Assert.Contains($"public {id} PrimaryContactId", text);
        Assert.Contains("public string? Title", text);
    }

    // Text holds an ID and a date as the Web API sends them, so the validator accepts it (#227). Scaffold writes the
    // type that holds the value, as database scaffolding does (#241); --skip leaves a property that is text on purpose.
    [Fact]
    public async Task AStringOnAnIdOrADateColumn_BecomesTheTypedForm()
    {
        var (text, result) = await ScaffoldAsync("""
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public string IncidentId { get; set; }
                public string DueDate { get; set; }
                public string FollowUpBy { get; set; }
            }
            """);

        Assert.Contains("public Guid? IncidentId", text);
        Assert.Contains("public DateOnly? DueDate", text);
        Assert.Contains("public DateTime? FollowUpBy", text);
        Assert.Equal(3, result.Changes.Count(c => c.TypeChanged));
        Assert.Contains(result.Changes, c => c.Description.Contains("type string -> Guid?", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ReferenceTypes_AreNotMarkedNullable_WhenTheProjectHasNullableOff()
    {
        var (text, _) = await ScaffoldAsync("""
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public int Title { get; set; }
                public string CustomerId { get; set; }
            }
            """, nullable: false);

        Assert.Contains("public string Title { get; set; }", text);
        Assert.Contains("public DataverseReference CustomerId { get; set; }", text);
    }

    [Fact]
    public async Task AttributesAreWritten_TheWayTheModelWritesItsOwn()
    {
        var (text, _) = await ScaffoldAsync("""
            [Dataverse.Fluent.DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public string CustomerId { get; set; }
                public Guid IncidentId { get; set; }
            }
            """);

        Assert.Contains("[Dataverse.Fluent.DataverseLookupTarget(\"account\", \"accounts\", \"customerid_account\")]", text);
        Assert.Contains("public Dataverse.Fluent.DataverseReference? CustomerId", text);
        Assert.Contains("[Dataverse.Fluent.DataverseReadOnly(Dataverse.Fluent.DataverseOperation.Update)]", text);
    }

    [Fact]
    public async Task AModelWithOnlyAnEntitySet_IsFoundByIt()
    {
        var (text, result) = await ScaffoldAsync("""
            [EntitySet("incidents")]
            public class Incident
            {
                public string Title { get; set; }
            }
            """);

        Assert.Contains("[DataverseColumn(\"title\")]", text);
        Assert.Contains("[EntitySet(\"incidents\")]", text);
        Assert.Single(result.Changes);
    }

    [Fact]
    public async Task ATableThatDoesNotExist_IsReported()
    {
        var (_, result) = await ScaffoldAsync("""
            [DataverseEntity("incidnet")]
            public class Incident
            {
                public string Title { get; set; }
            }
            """);

        var miss = Assert.Single(result.Misses);
        Assert.Equal(("Incident", "Table 'incidnet' does not exist.", "Did you mean 'incident'?"), (miss.Location, miss.Message, miss.Suggestion));
        Assert.Empty(result.Changes);
    }

    [Fact]
    public async Task Enums_AreWrittenForChoiceColumns_WhenAskedFor()
    {
        var source = """
            namespace App;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public int PriorityCode { get; set; }
            }
            """;

        var (text, _) = await ScaffoldAsync(source, enums: true);

        Assert.Equal(N("""
            namespace App;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                [DataverseColumn("prioritycode")]
                public IncidentPriorityCode? PriorityCode { get; set; }
            }

            public enum IncidentPriorityCode
            {
                High = 1,
                Normal = 2,
                LowPriority = 3
            }
            """), text);

        // The enum is the model's type now, so a second run changes nothing.
        var (again, result) = await ScaffoldAsync(text, enums: true);
        Assert.Equal(text, again);
        Assert.Empty(result.Changes);
    }

    // What is written into a file takes its line breaks and its indentation: an enum's members were indented with four
    // spaces in a file indented with tabs (#276).
    [Fact]
    public async Task AFileWithCrlfAndTabs_IsWrittenInItsOwnStyle()
    {
        static string Tabbed(string text)
            => System.Text.RegularExpressions.Regex.Replace(N(text), "(?m)^((?:    )+)", m => new string('\t', m.Length / 4)).Replace("\n", "\r\n", StringComparison.Ordinal);

        var file = SourceFile.Parse("Incident.cs", Tabbed("""
            namespace App
            {
                [DataverseEntity("incident")]
                public class Incident
                {
                    public int PriorityCode { get; set; }

                    public DateTime CreatedOn { get; set; }
                }
            }
            """));

        await new ModelScaffolder(_environment.Transport, Microsoft.CodeAnalysis.NullableContextOptions.Enable, true, ModelSemantics.ImplicitUsings, []).ScaffoldAsync([file], [], Ct);

        Assert.Null(file.Verify());
        Assert.Equal(Tabbed("""
            namespace App
            {
                [DataverseEntity("incident", "incidents")]
                public class Incident
                {
                    [DataverseColumn("prioritycode")]
                    public IncidentPriorityCode? PriorityCode { get; set; }

                    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
                    [DataverseColumn("createdon")]
                    public DateTime CreatedOn { get; set; }
                }

                public enum IncidentPriorityCode
                {
                    High = 1,
                    Normal = 2,
                    LowPriority = 3
                }
            }
            """), file.Edited().ToString());
    }

    [Fact]
    public async Task AnEnum_IsWrittenPerNamespace_AndDoesNotTakeAnotherTypesName()
    {
        var (text, result) = await ScaffoldAsync("""
            namespace A
            {
                [DataverseEntity("incident", "incidents")]
                public class Incident
                {
                    public int PriorityCode { get; set; }
                }
            }

            namespace B
            {
                [DataverseEntity("incident", "incidents")]
                public class Incident
                {
                    public int PriorityCode { get; set; }
                }
            }

            namespace C
            {
                [DataverseEntity("incident", "incidents")]
                public class Incident
                {
                    public int PriorityCode { get; set; }
                }

                public class IncidentPriorityCode { }
            }
            """, enums: true);

        // A and B each get their own enum; in C the name is a class, so the property keeps its int, made nullable
        // because the column can be empty.
        Assert.Null(SourceFile.Parse("Incident.cs", text).Verify());
        Assert.Equal(2, text.Split("public enum IncidentPriorityCode").Length - 1);
        Assert.Equal(2, text.Split("public IncidentPriorityCode? PriorityCode").Length - 1);
        Assert.Contains("public int? PriorityCode", text);
        Assert.Equal(3, result.Changes.Count(c => c.TypeChanged));
    }

    // A value type that is not nullable cannot read an empty column (DVS043), so it is made nullable; one on a column
    // Dataverse always fills is kept (#226).
    [Fact]
    public async Task ANonNullableValueType_IsMadeNullable_WhenItsColumnCanBeEmpty()
    {
        var (text, result) = await ScaffoldAsync("""
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public Guid IncidentId { get; set; }
                public long PriorityCode { get; set; }
                public Guid PrimaryContactId { get; set; }
                public int SomethingNew { get; set; }
                public decimal? Revenue { get; set; }
            }
            """);

        Assert.Contains("public Guid IncidentId", text);
        Assert.Contains("public int? PriorityCode", text);
        Assert.Contains("public Guid? PrimaryContactId", text);
        // A column type the rules do not know keeps its type.
        Assert.Contains("public int? SomethingNew", text);
        Assert.Contains("public decimal? Revenue", text);
        Assert.Equal(3, result.Changes.Count(c => c.TypeChanged));
    }

    [Fact]
    public async Task AMultiSelectChoice_IsAList_OfIntOrOfItsEnum()
    {
        const string Source = """
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public int? New_Colours { get; set; }
            }
            """;

        var (plain, _) = await ScaffoldAsync(Source);
        var (withEnums, _) = await ScaffoldAsync(Source, enums: true);
        var (unqualified, _) = await ScaffoldAsync(Source, nullable: false, enums: false, implicitUsings: false);

        Assert.Contains("public List<int>? New_Colours", plain);
        Assert.Contains("public List<IncidentNew_Colours>? New_Colours", withEnums);
        Assert.Contains("public enum IncidentNew_Colours", withEnums);
        Assert.Contains("Red = 1,", withEnums);
        // Without the namespace in scope the name is written in full, and without nullable annotations no "?".
        Assert.Contains("public System.Collections.Generic.List<int> New_Colours", unqualified);

        // Text holds the column too, and a list is the model's choice: both are kept.
        var (kept, result) = await ScaffoldAsync("""
            using System.Collections.Generic;

            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                [DataverseColumn("new_colours")]
                public string New_Colours { get; set; }
            }

            [DataverseEntity("incident", "incidents")]
            public class Other
            {
                [DataverseColumn("new_colours")]
                public List<int> New_Colours { get; set; }
            }
            """);
        Assert.Empty(result.Changes);
        Assert.Contains("public string New_Colours", kept);
    }

    // The dry run printed the model and exited with 0, where the real run refuses and exits with 2 (#268).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScaffoldTable_OntoAFileThatExists_IsRefused_InADryRunToo(bool dryRun)
    {
        var settings = TableSettings("Existing.cs", "title") with { DryRun = dryRun };
        await File.WriteAllTextAsync(settings.Output!, "// mine", Ct);
        using var errors = new StringWriter();

        var exit = await new ToolRunner(_output, errors, new Sources(), _ => _environment.Transport).ScaffoldAsync(settings, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.StartsWith($"error: '{settings.Output}' exists.", errors.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("public class", _output.ToString(), StringComparison.Ordinal);
        Assert.Equal("// mine", await File.ReadAllTextAsync(settings.Output!, Ct));
    }

    [Fact]
    public async Task ScaffoldTable_WritesAMultiSelectChoice_AsAList()
    {
        var plain = TableSettings("Plain.cs", "new_colours") with { DryRun = true };
        var enums = TableSettings("Enums.cs", "new_colours") with { Enums = true, DryRun = true };

        await Runner().ScaffoldAsync(plain, Ct);
        await Runner().ScaffoldAsync(enums, Ct);

        var output = _output.ToString();
        Assert.Contains("using System.Collections.Generic;", output);
        Assert.Contains("public List<int>? NewColours { get; set; }", output);
        Assert.Contains("public List<IncidentNewColours>? NewColours { get; set; }", output);
        Assert.Contains("public enum IncidentNewColours", output);
    }

    // --class and --namespace were written into the file as given: "namespace 1st.Models; public partial class My
    // Class" was written, and the run reported success (#270). Refused before the environment is read.
    [Theory]
    [InlineData("My Class", null, "--class: 'My Class' is not a C# name.")]
    [InlineData("1st", null, "--class: '1st' is not a C# name.")]
    [InlineData("", null, "--class: '' is not a C# name.")]
    [InlineData("@@Case", null, "--class: '@@Case' is not a C# name.")]
    [InlineData("class", null, "--class: 'class' is a C# keyword: write @class to use it as a name.")]
    [InlineData(null, "1st.Models", "--namespace '1st.Models': '1st' is not a C# name.")]
    [InlineData(null, "App..Models", "--namespace 'App..Models': '' is not a C# name.")]
    [InlineData(null, "App. Models", "--namespace 'App. Models': ' Models' is not a C# name.")]
    [InlineData(null, "App.namespace", "--namespace 'App.namespace': 'namespace' is a C# keyword: write @namespace to use it as a name.")]
    public async Task ScaffoldTable_RefusesAClassOrNamespace_ThatIsNotACSharpName(string? className, string? @namespace, string error)
    {
        var settings = TableSettings("Bad.cs", "title") with { ClassName = className, Namespace = @namespace ?? "App.Models" };
        using var errors = new StringWriter();

        var exit = await new ToolRunner(_output, errors, new Sources(), _ => throw new InvalidOperationException("The environment was read.")).ScaffoldAsync(settings, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Equal($"error: {error}", errors.ToString().TrimEnd());
        Assert.False(File.Exists(settings.Output));
    }

    [Fact]
    public async Task ScaffoldTable_TakesAKeyword_WrittenWithAnAt()
    {
        var settings = TableSettings("Keyword.cs", "prioritycode") with { ClassName = "@class", Namespace = "@namespace.Models", Enums = true };

        var exit = await Runner().ScaffoldAsync(settings, Ct);

        var text = await File.ReadAllTextAsync(settings.Output!, Ct);
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("namespace @namespace.Models;", text);
        Assert.Contains("public partial class @class", text);
        Assert.Contains("public classPrioritycode? Prioritycode { get; set; }", text);
        Assert.Contains("public enum classPrioritycode", text);
    }

    // A name can be an identifier and still not name a class; the model is compiled before it is written (#270).
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ScaffoldTable_ThatWouldNotCompile_IsNotWritten(bool dryRun)
    {
        var settings = TableSettings("Required.cs", "title") with { ClassName = "required", DryRun = dryRun };
        using var errors = new StringWriter();

        var exit = await new ToolRunner(_output, errors, new Sources(), _ => _environment.Transport).ScaffoldAsync(settings, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("public partial class required", _output.ToString());
        Assert.StartsWith("error: The model above would not compile (line 8: CS9029: ", errors.ToString(), StringComparison.Ordinal);
        Assert.Contains("), so it was not written. Unless --class or --namespace is the cause, this is a fault in the tool", errors.ToString());
        Assert.False(File.Exists(settings.Output));
    }

    // A repeated label took its option's value without checking that name was free (#270).
    [Fact]
    public void EnumMembers_AreDistinct_WhenARepeatedLabelMeetsAnotherLabel()
    {
        var text = ModelText.Enum("State", [new(5, "ActiveOption2"), new(1, "Active"), new(2, "Active")], "", "    ", "\n", leadingBlankLine: false);

        Assert.Equal(N("""
            public enum State
            {
                ActiveOption2 = 5,
                Active = 1,
                ActiveOption2Value = 2
            }
            """), N(text));
        Assert.Null(ModelSemantics.NewFileProblem(text));
    }

    [Fact]
    public async Task TypeFilter_NarrowsTheModels_AndRejectsAnUnknownName()
    {
        var source = """
            [DataverseEntity("incident", "incidents")]
            public class Incident { public string Title { get; set; } }

            [DataverseEntity("account", "accounts")]
            public class Account { public string Name { get; set; } }
            """;

        var (text, result) = await ScaffoldAsync(source, types: "Account");

        Assert.Equal(1, result.Models);
        Assert.Contains("[DataverseColumn(\"name\")]", text);
        Assert.DoesNotContain("[DataverseColumn(\"title\")]", text);
        await Assert.ThrowsAsync<ToolException>(() => ScaffoldAsync(source, types: "Nope"));
    }

    [Theory]
    [InlineData("In Progress", "InProgress")]
    [InlineData("new_RegionId", "NewRegionId")]
    [InlineData("3rd party", "_3rdParty")]
    [InlineData("--", null)]
    public void Identifiers_AreMadeFromLabelsAndSchemaNames(string text, string? expected)
        => Assert.Equal(expected, ModelText.Identifier(text));

    // ───────── The command ─────────

    private sealed class Sources(params string[] files) : IProjectResolver
    {
        public string? Framework { get; init; }

        public IReadOnlyList<string>? PackageFolders { get; init; }

        public Task<ProjectOutput> ResolveAsync(ToolSettings settings, bool build, CancellationToken ct)
            => throw new InvalidOperationException("scaffold does not build the project.");

        public Task<ProjectSources> ReadSourcesAsync(ToolSettings settings, CancellationToken ct)
            => Task.FromResult(new ProjectSources(files, Nullable: Microsoft.CodeAnalysis.NullableContextOptions.Enable, ModelSemantics.ImplicitUsings, Framework, PackageFolders: PackageFolders));
    }

    private ToolSettings Settings() => new() { Target = Path.Combine(_directory, "App.csproj"), Url = "https://org.crm.dynamics.com" };

    private ToolRunner Runner(params string[] files) => new(_output, _output, new Sources(files), _ => _environment.Transport);

    private string Write(string name, string source)
    {
        var path = Path.Combine(_directory, name);
        File.WriteAllText(path, N(source));
        return path;
    }

    [Fact]
    public async Task Scaffold_WritesTheModels_AndSaysWhatChanged()
    {
        var path = Write("Incident.cs", Stub);

        var exit = await Runner(path).ScaffoldAsync(Settings(), Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(N(Scaffolded), await File.ReadAllTextAsync(path, Ct));
        Assert.Contains("Incident.cs", output);
        Assert.Contains("  Incident.Revenue  mapped to 'revenue'; type double -> decimal?", output);
        Assert.Contains("1 model read: 11 changes, 6 types changed, 0 not matched, 0 left as they are.", output);
        Assert.Contains("A changed type can break code that uses the property", output);
        // Metadata reads only.
        Assert.All(_environment.Transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    // A generated file was edited, and the next generation undid the edit (#273). The part of a partial class that the
    // user writes is filled in; the generated part is listed.
    [Theory]
    [InlineData("Incident.g.cs", "", "Incident.g.cs is a generated file, as its name says")]
    [InlineData("IncidentGenerated.cs", "// <auto-generated/>\n", "IncidentGenerated.cs is a generated file (it starts with an <auto-generated> comment)")]
    public async Task Scaffold_LeavesAGeneratedFile_AndFillsInTheRest(string name, string header, string reason)
    {
        var model = Write("Incident.cs", """
            [DataverseEntity("incident", "incidents")]
            public partial class Incident
            {
                public string? Title { get; set; }
            }
            """);
        var generated = Write(name, header + """
            public partial class Incident
            {
                public string? Ticketnumber { get; set; }
            }
            """);

        var exit = await Runner(model, generated).ScaffoldAsync(Settings(), Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("[DataverseColumn(\"title\")]", await File.ReadAllTextAsync(model, Ct));
        Assert.Equal(N(header + """
            public partial class Incident
            {
                public string? Ticketnumber { get; set; }
            }
            """), await File.ReadAllTextAsync(generated, Ct));
        Assert.Contains($"  Incident  Ticketnumber: {reason}: the next generation would undo the edit, so change what generates it", output);
        Assert.Contains("1 model read: 1 change, 0 types changed, 0 not matched, 1 left as it is.", output);
    }

    // A package's content file is the package's: a restore puts it back (#273).
    [Fact]
    public async Task Scaffold_LeavesAFileInAPackageFolder()
    {
        var packages = Path.Combine(_directory, "packages");
        Directory.CreateDirectory(Path.Combine(packages, "contoso.models"));
        var path = Write(Path.Combine("packages", "contoso.models", "Incident.cs"), """
            [DataverseEntity("incident")]
            public class Incident
            {
                public string? Title { get; set; }
            }
            """);
        var before = await File.ReadAllTextAsync(path, Ct);

        var exit = await new ToolRunner(_output, _output, new Sources(path) { PackageFolders = [packages] }, _ => _environment.Transport).ScaffoldAsync(Settings(), Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Equal(before, await File.ReadAllTextAsync(path, Ct));
        Assert.Contains($"  Incident  its entity set \"incidents\" was not written: Incident.cs is in the NuGet package folder {packages}: it is the package's, and a restore puts it back as it was", output);
        Assert.Contains($"  Incident  Title: Incident.cs is in the NuGet package folder {packages}", output);
    }

    // A linked file outside the project's folder is edited, and the report names it by its full path (#273).
    [Fact]
    public async Task Scaffold_EditsALinkedFile_AndSaysItIsOutsideTheProject()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Shared"));
        var path = Write(Path.Combine("Shared", "Incident.cs"), """
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                public string? Title { get; set; }
            }
            """);

        var exit = await Runner(path).ScaffoldAsync(Settings() with { Target = Path.Combine(_directory, "App", "App.csproj") }, Ct);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("[DataverseColumn(\"title\")]", await File.ReadAllTextAsync(path, Ct));
        Assert.Contains($"{path}  (outside the project's folder){Environment.NewLine}  Incident.Title  mapped to 'title'", _output.ToString());
    }

    [Fact]
    public async Task Scaffold_DryRun_PrintsADiff_AndWritesNothing()
    {
        var path = Write("Incident.cs", Stub);

        await Runner(path).ScaffoldAsync(Settings() with { DryRun = true }, Ct);

        var output = _output.ToString();
        Assert.Equal(N(Stub), await File.ReadAllTextAsync(path, Ct));
        Assert.Contains("--- Incident.cs", output);
        Assert.Contains("+    [DataverseColumn(\"title\")]", output);
        Assert.Contains("Nothing was written (--dry-run).", output);
    }

    [Fact]
    public async Task Scaffold_ExitsWith1_WhenAPropertyIsNotMatched()
    {
        var path = Write("Incident.cs", """
            [DataverseEntity("incident", "incidents")]
            public class Incident { public string Titel { get; set; } }
            """);

        var exit = await Runner(path).ScaffoldAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Findings, exit);
        Assert.Contains("Not matched:", _output.ToString());
        Assert.Contains("  Incident.Titel  No column 'titel' on incident.", _output.ToString());
        Assert.Contains("        Did you mean 'title'?", _output.ToString());
        Assert.Contains("A property that is not a column: mark it [JsonIgnore], or leave it out with --skip Model.Property.", _output.ToString());
    }

    [Fact]
    public async Task Scaffold_ListsWhatItLeftForValidate_AndStillSucceeds()
    {
        var path = Write("Incident.cs", """
            [DataverseEntity("incident", "incidents")]
            public class Incident
            {
                [DataverseColumn("customerid")]
                public string CustomerId { get; set; }

                public string Summary => CustomerId;
            }
            """);

        var exit = await Runner(path).ScaffoldAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains(N("""
            Left as they are (validate checks them):
              Incident.CustomerId  it is mapped to 'customerid' as a column, and that is a lookup on the table

            1 model read: 0 changes, 0 types changed, 0 not matched, 1 left as it is.
            """), N(_output.ToString()));
    }

    [Fact]
    public async Task Scaffold_SkipsThePropertiesNamed()
    {
        var path = Write("Incident.cs", """
            [DataverseEntity("incident", "incidents")]
            public class Incident { public string Titel { get; set; } }
            """);

        var exit = await Runner(path).ScaffoldAsync(Settings() with { Skip = ["Incident.Titel"] }, Ct);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("1 model read: 0 changes, 0 types changed, 0 not matched, 0 left as they are.", _output.ToString());
    }

    [Fact]
    public async Task Scaffold_SaysWhichFrameworkItRead_WhenTheProjectHasSeveral()
    {
        var path = Write("Incident.cs", Stub);
        var runner = new ToolRunner(_output, _output, new Sources(path) { Framework = "net10.0" }, _ => _environment.Transport);

        await runner.ScaffoldAsync(Settings() with { DryRun = true }, Ct);

        Assert.StartsWith("Reading the project for net10.0, its first target framework.", _output.ToString());
    }

    private const string OneModel = """
        [DataverseEntity("{0}", "{0}s")]
        public class {1}
        {{
            public string {2} {{ get; set; }}
        }}
        """;

    // A runner whose check of the planned edits fails for Incident.cs, as it would for an edit the tool got wrong.
    private (ToolRunner Runner, string Incident, string Account) RunnerThatRejectsIncident()
    {
        var incident = Write("Incident.cs", string.Format(System.Globalization.CultureInfo.InvariantCulture, OneModel, "incident", "Incident", "Title"));
        var account = Write("Account.cs", string.Format(System.Globalization.CultureInfo.InvariantCulture, OneModel, "account", "Account", "Name"));
        var runner = new ToolRunner(_output, _output, new Sources(incident, account), _ => _environment.Transport, f => f.Path == incident ? "it would not parse" : null);
        return (runner, incident, account);
    }

    // ───────── Writing the files: all of them, or none (#264) ─────────

    private (string Incident, string Account) TwoModels()
        => (Write("Incident.cs", string.Format(System.Globalization.CultureInfo.InvariantCulture, OneModel, "incident", "Incident", "Title")),
            Write("Account.cs", string.Format(System.Globalization.CultureInfo.InvariantCulture, OneModel, "account", "Account", "Name")));

    // Incident.cs was written, then the run failed on Account.cs with an UnauthorizedAccessException, and nothing
    // said that one of the two files had been changed.
    [Fact]
    public async Task Scaffold_WritesNothing_WhenOneOfTheFilesIsReadOnly()
    {
        var (incident, account) = TwoModels();
        var before = await File.ReadAllTextAsync(incident, Ct);
        File.SetAttributes(account, FileAttributes.ReadOnly);
        try
        {
            using var errors = new StringWriter();
            var runner = new ToolRunner(_output, errors, new Sources(incident, account), _ => _environment.Transport);

            var exit = await runner.ScaffoldAsync(Settings(), Ct);

            Assert.Equal(ExitCodes.Failure, exit);
            Assert.Equal($"error: Nothing was written. {account} is read-only.{Environment.NewLine}", errors.ToString());
            Assert.Equal(before, await File.ReadAllTextAsync(incident, Ct));
            Assert.Equal(["Account.cs", "Incident.cs"], Directory.GetFiles(_directory).Select(Path.GetFileName).Order());
        }
        finally
        {
            File.SetAttributes(account, FileAttributes.Normal);
        }
    }

    // A dry run writes nothing, and says what would stop the run that does.
    [Fact]
    public async Task Scaffold_DryRun_WarnsOfAFileItCouldNotWrite()
    {
        var (incident, account) = TwoModels();
        File.SetAttributes(account, FileAttributes.ReadOnly);
        try
        {
            var exit = await Runner(incident, account).ScaffoldAsync(Settings() with { DryRun = true }, Ct);

            Assert.Equal(ExitCodes.Success, exit);
            Assert.Contains($"warning: {account} is read-only. Without --dry-run, nothing would be written.", _output.ToString());
        }
        finally
        {
            File.SetAttributes(account, FileAttributes.Normal);
        }
    }

    [Fact]
    public async Task Scaffold_LeavesNoTemporaryFileBehind_AndKeepsTheFilesAttributes()
    {
        var (incident, account) = TwoModels();
        File.SetAttributes(account, FileAttributes.Hidden | FileAttributes.Archive);
        var hidden = File.GetAttributes(account);

        var exit = await Runner(incident, account).ScaffoldAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("[DataverseColumn(\"title\")]", await File.ReadAllTextAsync(incident, Ct));
        Assert.Contains("[DataverseColumn(\"name\")]", await File.ReadAllTextAsync(account, Ct));
        Assert.Equal(hidden, File.GetAttributes(account));
        Assert.Equal(["Account.cs", "Incident.cs"], Directory.GetFiles(_directory).Select(Path.GetFileName).Order());
    }

    // Saved in the editor while the tool was reading metadata: writing what was planned from the old text would
    // undo that change.
    [Fact]
    public void AFileChangedOnDiskSinceItWasRead_IsNotOverwritten_NorIsAnyOtherFile()
    {
        var (incident, account) = TwoModels();
        var files = new[] { incident, account }.Select(p => SourceFile.Read(p)).ToList();
        foreach (var file in files)
            file.Changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(new Microsoft.CodeAnalysis.Text.TextSpan(0, 0), "// scaffolded\n"));
        var before = File.ReadAllText(incident);
        File.AppendAllText(account, "// saved meanwhile\n");

        var ex = Assert.Throws<ToolException>(() => SourceFile.WriteAll(files));

        Assert.Equal($"Nothing was written. {account} has changed on disk since it was read: run again to work from the file as it is now.", ex.Message);
        Assert.Equal(before, File.ReadAllText(incident));
        Assert.EndsWith("// saved meanwhile\n", File.ReadAllText(account), StringComparison.Ordinal);

        File.Delete(account);
        Assert.Equal($"Nothing was written. {account} no longer exists.", Assert.Throws<ToolException>(() => SourceFile.WriteAll(files)).Message);
    }

    // Open in another program that does not share it.
    [Fact]
    public void AFileInUse_StopsTheRunBeforeTheFirstWrite()
    {
        var (incident, account) = TwoModels();
        var files = new[] { incident, account }.Select(p => SourceFile.Read(p)).ToList();
        foreach (var file in files)
            file.Changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(new Microsoft.CodeAnalysis.Text.TextSpan(0, 0), "// scaffolded\n"));
        var before = File.ReadAllText(incident);

        using (File.Open(account, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var ex = Assert.Throws<ToolException>(() => SourceFile.WriteAll(files));
            Assert.StartsWith($"Nothing was written. {account} cannot be written: ", ex.Message, StringComparison.Ordinal);
        }

        Assert.Equal(before, File.ReadAllText(incident));
        SourceFile.WriteAll(files);
        Assert.StartsWith("// scaffolded\n", File.ReadAllText(account), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scaffold_HoldsBackAFileWhoseEditIsWrong_AndWritesTheOthers()
    {
        var (runner, incident, account) = RunnerThatRejectsIncident();
        var before = await File.ReadAllTextAsync(incident, Ct);

        var exit = await runner.ScaffoldAsync(Settings(), Ct);

        var output = N(_output.ToString());
        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Equal(before, await File.ReadAllTextAsync(incident, Ct));
        Assert.Contains("[DataverseColumn(\"name\")]", await File.ReadAllTextAsync(account, Ct));

        // The edit that was held back is shown, so that it can be reported or made by hand.
        Assert.Contains("error: the edit planned for Incident.cs is wrong: it would not parse. The file is left as it is:\n--- Incident.cs", output);
        Assert.Contains("+    [DataverseColumn(\"title\")]", output);
        Assert.Contains("--force writes the file anyway.", output);

        // Only what was written is listed and counted.
        Assert.Contains("  Account.Name  mapped to 'name'", output);
        Assert.DoesNotContain("  Incident.Title  mapped to 'title'", output);
        Assert.Contains("2 models read: 1 change, 0 types changed, 0 not matched, 0 left as they are. 1 file held back.", output);
    }

    [Fact]
    public async Task Scaffold_Force_WritesAFileWhoseEditLooksWrong()
    {
        var (runner, incident, account) = RunnerThatRejectsIncident();

        var exit = await runner.ScaffoldAsync(Settings() with { Force = true }, Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Success, exit);
        Assert.Contains("[DataverseColumn(\"title\")]", await File.ReadAllTextAsync(incident, Ct));
        Assert.Contains("[DataverseColumn(\"name\")]", await File.ReadAllTextAsync(account, Ct));
        Assert.Contains("warning: the edit planned for Incident.cs looks wrong: it would not parse. It is kept (--force).", output);
        Assert.Contains("2 models read: 2 changes, 0 types changed, 0 not matched, 0 left as they are.", output);
        Assert.DoesNotContain("held back", output);
    }

    [Fact]
    public async Task Scaffold_NeedsAModel_OrATable()
    {
        var path = Write("Plain.cs", "public class Plain { public string Name { get; set; } }");

        var exit = await Runner(path).ScaffoldAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("error: The project has no class with [DataverseEntity] or [EntitySet] to fill in. Use --table to write a new model.", _output.ToString());
    }

    // ───────── A new model ─────────

    private ToolSettings TableSettings(string output, params string[] columns) => Settings() with
    {
        Table = "incident",
        Columns = columns,
        Output = Path.Combine(_directory, output),
        Namespace = "App.Models"
    };

    [Fact]
    public async Task ScaffoldTable_WritesANewModel_WithTheColumnsAskedFor()
    {
        var settings = TableSettings("Models/Incident.cs", "incidentid", "title", "followupby", "duedate", "prioritycode", "customerid", "new_regionid", "entityimage", "somethingnew", "nosuch");

        var exit = await Runner().ScaffoldAsync(settings, Ct);

        Assert.Equal(N("""
            #nullable enable
            using System;
            using Dataverse.Fluent;

            namespace App.Models;

            [DataverseEntity("incident", "incidents")]
            public partial class Incident
            {
                [DataverseReadOnly(DataverseOperation.Update)]
                [DataverseColumn("incidentid")]
                public Guid? Incidentid { get; set; }

                [DataverseColumn("title")]
                public string? Title { get; set; }

                [DataverseColumn("followupby")]
                public DateTime? FollowupBy { get; set; }

                [DataverseColumn("duedate")]
                public DateOnly? Duedate { get; set; }

                [DataverseColumn("prioritycode")]
                public int? Prioritycode { get; set; }

                [DataverseLookup("customerid")]
                [DataverseLookupTarget("account", "accounts", "customerid_account")]
                [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
                public DataverseReference? CustomerId { get; set; }

                [DataverseLookup("new_regionid", "new_regions", NavigationProperty = "new_RegionId")]
                public Guid? NewRegionId { get; set; }

                [DataverseColumn("entityimage")]
                public byte[]? Entityimage { get; set; }

                [DataverseColumn("somethingnew")]
                public object? Somethingnew { get; set; }
            }

            """), N(await File.ReadAllTextAsync(settings.Output!, Ct)));

        // A column that does not exist is left out and reported.
        Assert.Equal(ExitCodes.Findings, exit);
        Assert.Contains("  nosuch  No column 'nosuch' on incident.", _output.ToString());
        Assert.Contains("9 properties, 1 not matched.", _output.ToString());
    }

    [Fact]
    public async Task ScaffoldTable_WritesEnums_AndTakesAClassName()
    {
        var settings = TableSettings("Case.cs", "prioritycode") with { Enums = true, ClassName = "Case", Namespace = null, DryRun = true };

        var exit = await Runner().ScaffoldAsync(settings, Ct);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.False(File.Exists(settings.Output));
        Assert.Contains(N("""
            [DataverseEntity("incident", "incidents")]
            public partial class Case
            {
                [DataverseColumn("prioritycode")]
                public CasePrioritycode? Prioritycode { get; set; }
            }

            public enum CasePrioritycode
            {
                High = 1,
                Normal = 2,
                LowPriority = 3
            }
            """), N(_output.ToString()));
        Assert.DoesNotContain("namespace", _output.ToString());
    }

    [Fact]
    public async Task ScaffoldTable_DoesNotOverwriteAFile()
    {
        var existing = Write("Incident.cs", "// mine");

        var exit = await Runner().ScaffoldAsync(TableSettings("Incident.cs", "title"), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Equal("// mine", await File.ReadAllTextAsync(existing, Ct));
        Assert.Contains("exists. To add to that model, add the properties to its class and run scaffold on the project.", _output.ToString());
    }

    [Fact]
    public async Task ScaffoldTable_ReportsWhatIsMissing()
    {
        Assert.Equal(ExitCodes.Failure, await Runner().ScaffoldAsync(TableSettings("A.cs"), Ct));
        Assert.Equal(ExitCodes.Failure, await Runner().ScaffoldAsync(TableSettings("A.cs", "title") with { Output = null }, Ct));
        Assert.Equal(ExitCodes.Failure, await Runner().ScaffoldAsync(TableSettings("A.cs", "title") with { Table = "incidnet" }, Ct));
        Assert.Equal(ExitCodes.Failure, await Runner().ScaffoldAsync(TableSettings("A.cs", "nosuch"), Ct));

        var output = _output.ToString();
        Assert.Contains("error: --table needs --columns", output);
        Assert.Contains("error: --table needs --output", output);
        Assert.Contains("error: Table 'incidnet' does not exist. Did you mean 'incident'?", output);
        Assert.Contains("error: None of the columns exist on incident, so no model was written.", output);
        Assert.False(File.Exists(Path.Combine(_directory, "A.cs")));
    }
}
