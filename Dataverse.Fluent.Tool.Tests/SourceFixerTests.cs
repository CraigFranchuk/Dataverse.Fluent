using System.Text;
using Dataverse.Fluent.Schema;
using Dataverse.Fluent.Tool.Fixing;
using Dataverse.Fluent.Tool.Tests.Fixtures;

namespace Dataverse.Fluent.Tool.Tests.Fixtures
{
    // Stand-ins for the models in the source the tests edit: the fixer finds a model's declaration by its full name.
    public class Incident
    {
        public Guid? IncidentId { get; set; }
        public string? TicketNumber { get; set; }
        public DataverseReference? CustomerId { get; set; }
        public Guid? RegionId { get; set; }
        public Guid? PrimaryContactId { get; set; }
        public Guid? SubjectId { get; set; }
        public DateTime? CreatedOn { get; set; }
    }

    // A property two models inherit: its fix is one edit of the class that declares it.
    public abstract class SharedBase
    {
        public string? TicketNumber { get; set; }
    }

    public class SharedOnIncident : SharedBase;

    public class SharedOnTask : SharedBase;

    // Members and types that share a name with the one a fix is for (#262).
    public interface INamed
    {
        string? Name { get; }
    }

    public class Explicit : INamed
    {
        string? INamed.Name => Name;
        public string? Name { get; set; }
    }

    public class Twin<T>
    {
        public string? Name { get; set; }
    }

    public class Twin
    {
        public string? Name { get; set; }
    }

    public abstract class KeyedBase<TKey>
    {
        public string? TicketNumber { get; set; }
    }

    public class KeyedOnGuid : KeyedBase<Guid>;

    public class KeyedOnInt : KeyedBase<int>;

    // Text on an ID and on a date, which a SetType fix declares as the typed form.
    public class TextIds
    {
        public string? ExternalId { get; set; }
        public string? FollowUpBy { get; set; }
    }

    public class Outer
    {
        public class Inner
        {
            public string? Name { get; set; }
        }
    }

    public class Split
    {
        public string? First { get; set; }
        public string? Second { get; set; }
    }

    public class Unmapped
    {
        public string? Name { get; set; }
    }
}

namespace Elsewhere
{
    public class Plain
    {
        public string? Name { get; set; }
    }
}

// A namespace with a part named Dataverse: inside it, "Dataverse.Fluent" is looked for in Contoso.Dataverse first.
namespace Contoso.Dataverse.Models
{
    public class Tracked
    {
        public string? TicketNumber { get; set; }
        public string? ExternalId { get; set; }
    }
}

namespace Dataverse.Fluent.Tool.Tests
{
    /// <summary>The fixer turns each kind of <see cref="SchemaFix"/> into a minimal edit of the model's attributes.</summary>
    public class SourceFixerTests
    {
        private const string Path = "Incident.cs";

        private static SchemaFinding Finding<T>(string? property, SchemaFix fix)
            => new("DVS000", SchemaSeverity.Warning, typeof(T), property is null ? null : typeof(T).GetProperty(property), "m", fix: fix);

        private static (string Text, FixPlan Plan) Fix(string source, params SchemaFinding[] findings)
        {
            var fixer = SourceFixer.FromSource((Path, source));
            var plan = fixer.Plan(findings);
            return (plan.Files[Path].Edited().ToString(), plan);
        }

        // Raw strings take the line endings of this file, which depend on the checkout; the tests use LF.
        private static string N(string text) => text.ReplaceLineEndings("\n");

        private static readonly string Model = N(ModelSource);

        private const string ModelSource = """
            using System.Text.Json.Serialization;
            using Dataverse.Fluent;

            namespace Dataverse.Fluent.Tool.Tests.Fixtures;

            [DataverseEntity("incident", "incident")]
            public class Incident
            {
                /// <summary>The ID.</summary>
                [JsonPropertyName("incidentid")]
                public Guid? IncidentId { get; set; }

                [DataverseReadOnly]
                [JsonPropertyName("ticketnumber")]
                public string? TicketNumber { get; set; }

                [DataverseLookup("customerid")]
                [DataverseLookupTarget("account", "account", "customerid")]
                public DataverseReference? CustomerId { get; set; }

                [DataverseLookup("new_regionid", "new_region")]
                public Guid? RegionId { get; set; }

                [DataverseLookup("primarycontactid", Sets.Contacts, NavigationProperty = "PrimaryContactId")]
                public Guid? PrimaryContactId { get; set; }

                [JsonPropertyName("_subjectid_value")]
                public Guid? SubjectId { get; set; }

                public DateTime? CreatedOn { get; set; }
            }
            """;

        [Fact]
        public void SetReadOnly_AddsTheMarker_AboveTheFirstAttribute_AfterTheDocComment()
        {
            var (text, plan) = Fix(Model, Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.Contains(N("""
                    /// <summary>The ID.</summary>
                    [DataverseReadOnly(DataverseOperation.Update)]
                    [JsonPropertyName("incidentid")]
                    public Guid? IncidentId { get; set; }
                """), text);
            Assert.True(Assert.Single(plan.Outcomes).Applied);
        }

        private static readonly string Shared = N("""
            using System.Text.Json.Serialization;

            namespace Dataverse.Fluent.Tool.Tests.Fixtures;

            public abstract class SharedBase
            {
                [JsonPropertyName("ticketnumber")]
                public string? TicketNumber { get; set; }
            }

            [DataverseEntity("incident", "incidents")]
            public class SharedOnIncident : SharedBase;

            [DataverseEntity("task", "tasks")]
            public class SharedOnTask : SharedBase;
            """);

        [Fact]
        public void AFixOfAnInheritedProperty_IsMadeOnce_WhereThePropertyIsDeclared()
        {
            var (text, plan) = Fix(Shared,
                Finding<SharedOnIncident>(nameof(SharedBase.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)),
                Finding<SharedOnTask>(nameof(SharedBase.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.Contains("public abstract class SharedBase\n{\n    [DataverseReadOnly(DataverseOperation.Update)]\n    [JsonPropertyName(\"ticketnumber\")]", text);
            Assert.Equal(1, text.Split("[DataverseReadOnly").Length - 1);

            // Both findings are corrected by the one edit.
            Assert.Equal(["SharedOnIncident.TicketNumber", "SharedOnTask.TicketNumber"], plan.Outcomes.Select(o => o.Finding.Location));
            Assert.All(plan.Outcomes, o => Assert.True(o.Applied));
            Assert.All(plan.Outcomes, o => Assert.Equal(Path, o.File));
        }

        [Fact]
        public void AnInheritedProperty_WhoseModelsNeedDifferentFixes_GetsTheFirst_AndSaysSoForTheOther()
        {
            var (text, plan) = Fix(Shared,
                Finding<SharedOnIncident>(nameof(SharedBase.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)),
                Finding<SharedOnTask>(nameof(SharedBase.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.CreateAndUpdate)));

            Assert.Contains("[DataverseReadOnly(DataverseOperation.Update)]", text);
            Assert.DoesNotContain("CreateAndUpdate", text);
            Assert.True(plan.Outcomes[0].Applied);
            Assert.Equal("SharedBase.TicketNumber is inherited by SharedOnIncident as well, which needs a different change to it.", plan.Outcomes[1].NotAppliedBecause);
        }

        private static string TextIdsSource(string @using) => N($$"""
            {{@using}}
            namespace Dataverse.Fluent.Tool.Tests.Fixtures;

            [Dataverse.Fluent.DataverseEntity("incident", "incidents")]
            public class TextIds
            {
                [System.Text.Json.Serialization.JsonPropertyName("externalid")]
                public string? ExternalId { get; set; }

                public string FollowUpBy { get; set; }
            }
            """);

        private static SchemaFinding[] TypeFindings =>
        [
            Finding<TextIds>(nameof(TextIds.ExternalId), SchemaFix.SetType("Guid?")),
            Finding<TextIds>(nameof(TextIds.FollowUpBy), SchemaFix.SetType("DateTime?"))
        ];

        // A type change can break code that uses the property, which no attribute change can: it is made on request.
        [Fact]
        public void SetType_IsNotMade_UnlessTypesMayChange()
        {
            var source = TextIdsSource("using System;");
            var (text, plan) = Fix(source, TypeFindings);

            Assert.Equal(source, text);
            Assert.All(plan.Outcomes, o => Assert.Equal("it changes the property's type, which can break code that uses it: run fix with --change-types to make it.", o.NotAppliedBecause));
        }

        [Theory]
        [InlineData("using System;", "Guid?", "DateTime?")]
        [InlineData("", "System.Guid?", "System.DateTime?")]
        public void SetType_DeclaresTheTypedForm_QualifiedWhereSystemIsNotImported(string @using, string id, string date)
        {
            var fixer = SourceFixer.FromSource((Path, TextIdsSource(@using)));
            var plan = fixer.Plan(TypeFindings, changeTypes: true);
            var file = plan.Files[Path];

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied, o.NotAppliedBecause));
            Assert.Null(file.Verify());
            var text = file.Edited().ToString();
            Assert.Contains($"    [System.Text.Json.Serialization.JsonPropertyName(\"externalid\")]\n    public {id} ExternalId {{ get; set; }}", text);
            Assert.Contains($"    public {date} FollowUpBy {{ get; set; }}", text);
        }

        // Left behind, the initializer of the old type does not compile: Guid? ExternalId { get; set; } = ""; (#260)
        [Theory]
        [InlineData("= \"\";")]
        [InlineData("= string.Empty;")]
        [InlineData("= null!;")]
        [InlineData("= default!;")]
        [InlineData("=\n        \"\";")]
        public void SetType_RemovesAnInitializerThatStoodForNoValue(string initializer)
        {
            var source = TextIdsSource("using System;").Replace("ExternalId { get; set; }", "ExternalId { get; set; } " + initializer, StringComparison.Ordinal);
            var fixer = SourceFixer.FromSource((Path, source));
            var plan = fixer.Plan(TypeFindings, changeTypes: true);

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied, o.NotAppliedBecause));
            Assert.Null(plan.Files[Path].Verify());
            Assert.Equal(
                TextIdsSource("using System;").Replace("string? ExternalId", "Guid? ExternalId", StringComparison.Ordinal).Replace("string FollowUpBy", "DateTime? FollowUpBy", StringComparison.Ordinal),
                plan.Files[Path].Edited().ToString());
        }

        // A value of the old type that the tool cannot rewrite: the type stays, and the outcome says why.
        [Fact]
        public void SetType_IsNotMade_OverAnInitializerItCannotRewrite()
        {
            var source = TextIdsSource("using System;").Replace("ExternalId { get; set; }", "ExternalId { get; set; } = Defaults.Id;", StringComparison.Ordinal);
            var fixer = SourceFixer.FromSource((Path, source));
            var plan = fixer.Plan(TypeFindings, changeTypes: true);

            Assert.Equal(
                "its initializer, = Defaults.Id, was written for string? and would not compile with Guid?: change the type and the initializer by hand.",
                plan.Outcomes[0].NotAppliedBecause);
            Assert.True(plan.Outcomes[1].Applied);
            var text = plan.Files[Path].Edited().ToString();
            Assert.Contains("public string? ExternalId { get; set; } = Defaults.Id;", text);
            Assert.Contains("public DateTime? FollowUpBy", text);
        }

        [Fact]
        public void SetType_UsesTheProjectsGlobalUsings()
        {
            var fixer = SourceFixer.FromSource(["System"], (Path, TextIdsSource("")));

            var text = fixer.Plan(TypeFindings, changeTypes: true).Files[Path].Edited().ToString();

            Assert.Contains("public Guid? ExternalId", text);
        }

        [Fact]
        public void SetReadOnly_ChangesAnExistingMarker()
        {
            var (text, _) = Fix(Model, Finding<Incident>(nameof(Incident.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.CreateAndUpdate)));

            Assert.Contains("    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]\n    [JsonPropertyName(\"ticketnumber\")]", text);
        }

        [Fact]
        public void SetReadOnly_OnAPropertyWithNoAttributes_GoesAboveIt()
        {
            var (text, _) = Fix(Model, Finding<Incident>(nameof(Incident.CreatedOn), SchemaFix.SetReadOnly(DataverseOperation.CreateAndUpdate)));

            Assert.Contains("    [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]\n    public DateTime? CreatedOn", text);
        }

        [Fact]
        public void SetEntitySet_ChangesTheEntityAttribute()
        {
            var (text, _) = Fix(Model, Finding<Incident>(null, SchemaFix.SetEntitySet("incidents")));

            Assert.Contains("[DataverseEntity(\"incident\", \"incidents\")]", text);
        }

        [Fact]
        public void SetLogicalName_ChangesTheEntityAttribute_AndAppliesWithSetEntitySet()
        {
            var source = Model.Replace("[DataverseEntity(\"incident\", ", "[DataverseEntity(\"Incident\", ", StringComparison.Ordinal);
            Assert.NotEqual(Model, source);

            var (text, plan) = Fix(source,
                Finding<Incident>(null, SchemaFix.SetLogicalName("incident")),
                Finding<Incident>(null, SchemaFix.SetEntitySet("incidents")));

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied));
            Assert.Contains("[DataverseEntity(\"incident\", \"incidents\")]", text);
        }

        [Fact]
        public void LookupFixes_ChangeOnlyTheLiterals()
        {
            var (text, _) = Fix(Model,
                Finding<Incident>(nameof(Incident.RegionId), SchemaFix.SetLookupTargetEntitySet("new_regions")),
                Finding<Incident>(nameof(Incident.RegionId), SchemaFix.SetLookupNavigationProperty("new_RegionId")));

            Assert.Contains("[DataverseLookup(\"new_regionid\", \"new_regions\", NavigationProperty = \"new_RegionId\")]", text);
        }

        [Fact]
        public void SetLookupNavigationProperty_ReplacesAnExistingValue()
        {
            var (text, _) = Fix(Model, Finding<Incident>(nameof(Incident.PrimaryContactId), SchemaFix.SetLookupNavigationProperty("primarycontactid")));

            Assert.Contains("NavigationProperty = \"primarycontactid\")]", text);
        }

        [Fact]
        public void AnArgumentThatIsNotALiteral_IsLeftForAManualChange()
        {
            var (text, plan) = Fix(Model, Finding<Incident>(nameof(Incident.PrimaryContactId), SchemaFix.SetLookupTargetEntitySet("contacts")));

            Assert.Equal(Model, text);
            Assert.Equal("argument 2 of [DataverseLookup] is not a string literal.", Assert.Single(plan.Outcomes).NotAppliedBecause);
        }

        [Fact]
        public void AddLookupTargets_GoesAfterTheLastTarget_InTheOrderTheFixesCame()
        {
            var (text, _) = Fix(Model,
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("contact", "contacts", "customerid_contact"))),
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("lead", "leads", "customerid_lead"))));

            Assert.Contains(N("""
                    [DataverseLookupTarget("account", "account", "customerid")]
                    [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
                    [DataverseLookupTarget("lead", "leads", "customerid_lead")]
                    public DataverseReference? CustomerId { get; set; }
                """), text);
        }

        [Fact]
        public void AddLookupTargets_AddsEveryTargetOfTheOneFix_InItsOrder()
        {
            var (text, plan) = Fix(Model, Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(
                new SchemaLookupTarget("contact", "contacts", "customerid_contact"),
                new SchemaLookupTarget("lead", "leads", "customerid_lead"))));

            Assert.True(Assert.Single(plan.Outcomes).Applied);
            Assert.Contains(N("""
                    [DataverseLookupTarget("account", "account", "customerid")]
                    [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
                    [DataverseLookupTarget("lead", "leads", "customerid_lead")]
                    public DataverseReference? CustomerId { get; set; }
                """), text);
        }

        [Fact]
        public void AddLookupTargets_StaysOnTheProperty_WhenItsAttributesShareItsLine()
        {
            var source = Model.Replace(
                "[DataverseLookup(\"customerid\")]\n    [DataverseLookupTarget(\"account\", \"account\", \"customerid\")]\n    public",
                "[DataverseLookup(\"customerid\"), DataverseLookupTarget(\"account\", \"account\", \"customerid\")] public",
                StringComparison.Ordinal);
            Assert.NotEqual(Model, source);

            var (text, plan) = Fix(source,
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("contact", "contacts", "customerid_contact"))),
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("lead", "leads", "customerid_lead"))));

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied));
            Assert.Contains(
                "    [DataverseLookup(\"customerid\"), DataverseLookupTarget(\"account\", \"account\", \"customerid\")]"
                + " [DataverseLookupTarget(\"contact\", \"contacts\", \"customerid_contact\")]"
                + " [DataverseLookupTarget(\"lead\", \"leads\", \"customerid_lead\")]"
                + " public DataverseReference? CustomerId { get; set; }\n\n    [DataverseLookup(\"new_regionid\"",
                text);
        }

        [Fact]
        public void AddLookupTargets_OnAnOverrideThatKeepsTheOverriddenTargets_IsNotApplied()
        {
            // Its own target would replace the inherited list rather than add to it.
            var source = Model.Replace(
                "[DataverseLookupTarget(\"account\", \"account\", \"customerid\")]\n    public DataverseReference? CustomerId",
                "public override DataverseReference? CustomerId",
                StringComparison.Ordinal);
            Assert.NotEqual(Model, source);

            var (text, plan) = Fix(source, Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("contact", "contacts", "customerid_contact"))));

            Assert.Equal("the property overrides one whose [DataverseLookupTarget] attributes it keeps: add the target to the overridden property.",
                Assert.Single(plan.Outcomes).NotAppliedBecause);
            Assert.DoesNotContain("customerid_contact", text, StringComparison.Ordinal);
        }

        [Fact]
        public void SetLookupTarget_ReplacesTheTargetsEntitySetAndNavigationProperty()
        {
            var (text, _) = Fix(Model, Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.SetLookupTarget("account", "accounts", "customerid_account")));

            Assert.Contains("[DataverseLookupTarget(\"account\", \"accounts\", \"customerid_account\")]", text);
        }

        [Fact]
        public void SetLookupTarget_AndAddLookupTargets_OnOneProperty_BothApply()
        {
            var (text, plan) = Fix(Model,
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.SetLookupTarget("account", "accounts", "customerid_account")),
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("contact", "contacts", "customerid_contact"))));

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied));
            Assert.Contains(N("""
                    [DataverseLookupTarget("account", "accounts", "customerid_account")]
                    [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
                """), text);
        }

        [Fact]
        public void MapAsLookup_ReplacesTheValueNameMapping()
        {
            var (text, _) = Fix(Model, Finding<Incident>(nameof(Incident.SubjectId), SchemaFix.MapAsLookup("subjectid", "subjects", "subjectid")));

            Assert.Contains("    [DataverseLookup(\"subjectid\", \"subjects\")]\n    public Guid? SubjectId", text);
            Assert.DoesNotContain("_subjectid_value", text);
        }

        // DVS027: the property is mapped as a column under the lookup's own name, in an attribute or by its own name.
        [Fact]
        public void MapAsLookup_ReplacesAMappingByTheLookupsOwnName_OrAddsOne()
        {
            var byAttribute = Model.Replace("[JsonPropertyName(\"_subjectid_value\")]", "[DataverseColumn(\"subjectid\")]", StringComparison.Ordinal);
            var byName = Model.Replace("    [JsonPropertyName(\"_subjectid_value\")]\n", "", StringComparison.Ordinal);
            var byConstant = Model.Replace("[JsonPropertyName(\"_subjectid_value\")]", "[JsonPropertyName(Sets.Contacts)]", StringComparison.Ordinal);
            Assert.True(byAttribute != Model && byName != Model && byConstant != Model);
            var finding = Finding<Incident>(nameof(Incident.SubjectId), SchemaFix.MapAsLookup("subjectid", "subjects", "new_SubjectId", DataverseOperation.Update));

            const string Expected = "    [DataverseReadOnly(DataverseOperation.Update)]\n    [DataverseLookup(\"subjectid\", \"subjects\", NavigationProperty = \"new_SubjectId\")]\n    public Guid? SubjectId";
            Assert.Contains(Expected, Fix(byAttribute, finding).Text);
            Assert.Contains(Expected, Fix(byName, finding).Text);

            // A name the tool cannot read is not replaced, and no second mapping is added next to it.
            var (text, plan) = Fix(byConstant, finding);
            Assert.Equal(byConstant, text);
            Assert.Equal("no [JsonPropertyName] or [DataverseColumn] with the string literal \"_subjectid_value\" or \"subjectid\" was found.",
                Assert.Single(plan.Outcomes).NotAppliedBecause);
        }

        [Fact]
        public void MapAsLookup_OfALookupThatCannotBeUpdated_AlsoMarksItReadOnly()
        {
            var (text, plan) = Fix(Model, Finding<Incident>(nameof(Incident.SubjectId),
                SchemaFix.MapAsLookup("subjectid", "subjects", "subjectid", DataverseOperation.Update)));

            Assert.True(Assert.Single(plan.Outcomes).Applied);
            Assert.Contains(
                "    [DataverseReadOnly(DataverseOperation.Update)]\n    [DataverseLookup(\"subjectid\", \"subjects\")]\n    public Guid? SubjectId",
                text);
        }

        // The findings of an assembly built before the source was fixed (fix --no-build, twice) ask for the same fixes
        // again. A second [DataverseLookup] or a second target for a table does not compile (#256).
        [Fact]
        public void EveryFix_PlannedAgainOverItsOwnOutput_ChangesNothing()
        {
            var byName = Model.Replace("    [JsonPropertyName(\"_subjectid_value\")]\n", "", StringComparison.Ordinal);
            Assert.NotEqual(Model, byName);

            foreach (var source in new[] { Model, byName })
            {
                SchemaFinding[] findings =
                [
                    Finding<Incident>(null, SchemaFix.SetLogicalName("incident")),
                    Finding<Incident>(null, SchemaFix.SetEntitySet("incidents")),
                    Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update)),
                    Finding<Incident>(nameof(Incident.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Create)),
                    Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.SetLookupTarget("account", "accounts", "customerid_account")),
                    Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(
                        new SchemaLookupTarget("contact", "contacts", "customerid_contact"), new SchemaLookupTarget("lead", "leads", "customerid_lead"))),
                    Finding<Incident>(nameof(Incident.RegionId), SchemaFix.SetLookupTargetEntitySet("new_regions")),
                    Finding<Incident>(nameof(Incident.RegionId), SchemaFix.SetLookupNavigationProperty("new_RegionId")),
                    Finding<Incident>(nameof(Incident.SubjectId), SchemaFix.MapAsLookup("subjectid", "subjects", "new_SubjectId", DataverseOperation.Update)),
                ];

                var (once, first) = Fix(source, findings);
                Assert.All(first.Outcomes, o => Assert.True(o.Applied, o.NotAppliedBecause));
                Assert.NotEqual(source, once);

                var (twice, second) = Fix(once, findings);

                Assert.Equal(once, twice);
                Assert.Null(second.Files[Path].Verify());

                // The two that add an attribute say why they did not.
                const string Already = "the source already has it: the finding is from a build older than the source. Build the project and run again.";
                Assert.Equal(
                    [SchemaFixKind.AddLookupTargets, SchemaFixKind.MapAsLookup],
                    second.Outcomes.Where(o => !o.Applied).Select(o => o.Finding.Fix!.Kind));
                Assert.All(second.Outcomes.Where(o => !o.Applied), o => Assert.Equal(Already, o.NotAppliedBecause));
            }

            // A type change, which needs its own model.
            SchemaFinding[] types = [Finding<TextIds>(nameof(TextIds.ExternalId), SchemaFix.SetType("Guid?")), Finding<TextIds>(nameof(TextIds.FollowUpBy), SchemaFix.SetType("DateTime?"))];
            var retyped = SourceFixer.FromSource((Path, TextIdsSource("using System;"))).Plan(types, changeTypes: true).Files[Path].Edited().ToString();
            Assert.Equal(retyped, SourceFixer.FromSource((Path, retyped)).Plan(types, changeTypes: true).Files[Path].Edited().ToString());
        }

        [Fact]
        public void AddLookupTargets_AddsOnlyTheTablesThePropertyDoesNotName()
        {
            var (text, plan) = Fix(Model, Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(
                new SchemaLookupTarget("account", "accounts", "customerid_account"), new SchemaLookupTarget("contact", "contacts", "customerid_contact"))));

            Assert.True(Assert.Single(plan.Outcomes).Applied);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "DataverseLookupTarget\\(\"account\""));
            Assert.Contains("    [DataverseLookupTarget(\"account\", \"account\", \"customerid\")]\n    [DataverseLookupTarget(\"contact\", \"contacts\", \"customerid_contact\")]\n", text);
        }

        [Fact]
        public void ConflictingFixes_ApplyTheFirst()
        {
            var (text, plan) = Fix(Model,
                Finding<Incident>(nameof(Incident.RegionId), SchemaFix.SetLookupTargetEntitySet("new_regions")),
                Finding<Incident>(nameof(Incident.RegionId), SchemaFix.SetLookupTargetEntitySet("regions")));

            Assert.Contains("\"new_regions\"", text);
            Assert.Equal("it conflicts with another fix to the same code.", plan.Outcomes[1].NotAppliedBecause);
        }

        [Fact]
        public void AModelNotInTheSource_IsReported()
        {
            var (_, plan) = Fix(Model, Finding<Unmapped>(nameof(Unmapped.Name), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.Equal("Unmapped is not declared in the project's source.", Assert.Single(plan.Outcomes).NotAppliedBecause);
        }

        [Fact]
        public void NestedTypes_InBlockNamespaces_AreFound()
        {
            const string source = """
                namespace Dataverse.Fluent.Tool.Tests
                {
                    namespace Fixtures
                    {
                        public class Outer
                        {
                            public class Inner
                            {
                                [System.Text.Json.Serialization.JsonPropertyName("name")]
                                public string? Name { get; set; }
                            }
                        }
                    }
                }
                """;

            var (text, _) = Fix(N(source), Finding<Outer.Inner>(nameof(Outer.Inner.Name), SchemaFix.SetReadOnly(DataverseOperation.Create)));

            // The namespace is inside Dataverse.Fluent, so the attribute resolves unqualified.
            Assert.Contains(N("""
                                [DataverseReadOnly(DataverseOperation.Create)]
                                [System.Text.Json.Serialization.JsonPropertyName("name")]
                """), text);
        }

        [Fact]
        public void OutsideTheNamespace_WithoutAUsing_NewCodeIsFullyQualified()
        {
            const string source = """
                namespace Elsewhere;

                public class Plain
                {
                    [System.Text.Json.Serialization.JsonPropertyName("name")]
                    public string? Name { get; set; }
                }
                """;

            var (text, _) = Fix(N(source), Finding<Elsewhere.Plain>(nameof(Elsewhere.Plain.Name), SchemaFix.SetReadOnly(DataverseOperation.Create)));

            Assert.Contains("    [Dataverse.Fluent.DataverseReadOnly(Dataverse.Fluent.DataverseOperation.Create)]\n    [System.Text.Json", text);
        }

        // ───────── The declaration a fix is for, not one that shares its name (#262) ─────────

        private const string Fixtures = "using Dataverse.Fluent;\nnamespace Dataverse.Fluent.Tool.Tests.Fixtures;\n\n";

        // The first property named Name was taken: the attribute went on the interface implementation, where it does
        // nothing, and the fix was reported as applied.
        [Fact]
        public void AnExplicitInterfaceImplementationOfTheSameName_IsNotTheProperty()
        {
            var source = Fixtures + N("""
                public class Explicit : INamed
                {
                    string? INamed.Name => Name;

                    public string? Name { get; set; }
                }
                """);

            var (text, plan) = Fix(source, Finding<Explicit>(nameof(Explicit.Name), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.True(Assert.Single(plan.Outcomes).Applied);
            Assert.Null(plan.Files[Path].Verify());
            Assert.Contains("    string? INamed.Name => Name;\n\n    [DataverseReadOnly(DataverseOperation.Update)]\n    public string? Name { get; set; }", text);
        }

        [Fact]
        public void WithOnlyAnExplicitInterfaceImplementationInSource_ThePropertyIsNotDeclared()
        {
            var source = Fixtures + "public class Explicit : INamed\n{\n    string? INamed.Name => null;\n}\n";

            var (text, plan) = Fix(source, Finding<Explicit>(nameof(Explicit.Name), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.Equal(source, text);
            Assert.Equal("Explicit.Name is not declared in the project's source.", Assert.Single(plan.Outcomes).NotAppliedBecause);
        }

        // Twin<T> and Twin are two types. By name alone, both fixes went to the first declaration.
        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AGenericTypeOfTheSameName_IsAnotherType(bool generic)
        {
            var source = Fixtures + N("""
                public class Twin<T>
                {
                    public string? Name { get; set; }
                }

                public class Twin
                {
                    public string? Name { get; set; }
                }
                """);
            var finding = generic
                ? Finding<Twin<int>>(nameof(Twin<>.Name), SchemaFix.SetReadOnly(DataverseOperation.Update))
                : Finding<Twin>(nameof(Twin.Name), SchemaFix.SetReadOnly(DataverseOperation.Update));

            var (text, plan) = Fix(source, finding);

            Assert.True(Assert.Single(plan.Outcomes).Applied);
            Assert.Null(plan.Files[Path].Verify());
            Assert.Contains($"public class Twin{(generic ? "<T>" : "")}\n{{\n    [DataverseReadOnly(DataverseOperation.Update)]\n", text);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "DataverseReadOnly"));
        }

        // KeyedBase<Guid> and KeyedBase<int> are one declaration, KeyedBase<TKey>: it was "KeyedBase`1 is not declared".
        [Fact]
        public void APropertyInheritedFromAGenericBaseClass_IsFixedOnceInTheBaseClass()
        {
            var source = Fixtures + N("""
                public abstract class KeyedBase<TKey>
                {
                    public string? TicketNumber { get; set; }
                }

                public class KeyedOnGuid : KeyedBase<System.Guid>;

                public class KeyedOnInt : KeyedBase<int>;
                """);

            var (text, plan) = Fix(source,
                Finding<KeyedOnGuid>(nameof(KeyedOnGuid.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)),
                Finding<KeyedOnInt>(nameof(KeyedOnInt.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied, o.NotAppliedBecause));
            Assert.Null(plan.Files[Path].Verify());
            Assert.Contains("public abstract class KeyedBase<TKey>\n{\n    [DataverseReadOnly(DataverseOperation.Update)]\n    public string? TicketNumber", text);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "DataverseReadOnly"));
        }

        [Fact]
        public void AGenericType_IsNamedAsItsSourceWritesIt()
        {
            var source = Fixtures + "public abstract class KeyedBase<TKey>\n{\n    public string? TicketNumber { get; set; }\n}\n";

            var (_, differing) = Fix(source,
                Finding<KeyedOnGuid>(nameof(KeyedOnGuid.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)),
                Finding<KeyedOnInt>(nameof(KeyedOnInt.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.CreateAndUpdate)));
            var (_, missing) = Fix(Fixtures, Finding<KeyedOnGuid>(nameof(KeyedOnGuid.TicketNumber), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.Equal("KeyedBase<TKey>.TicketNumber is inherited by KeyedOnGuid as well, which needs a different change to it.", differing.Outcomes[1].NotAppliedBecause);
            Assert.Equal("KeyedBase<TKey> is not declared in the project's source.", Assert.Single(missing.Outcomes).NotAppliedBecause);
        }

        // ───────── The qualifier is the least that binds where it is written (#261) ─────────

        private static void AssertCompiles(string source, params string[] globalUsings)
        {
            var platform = System.IO.Path.GetDirectoryName(typeof(object).Assembly.Location)!;
            var references = new[] { typeof(object).Assembly.Location, System.IO.Path.Combine(platform, "System.Runtime.dll"), typeof(System.Text.Json.JsonSerializer).Assembly.Location, typeof(DataverseReference).Assembly.Location }
                .Select(p => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(p));
            var trees = new[] { source, string.Concat(globalUsings.Select(u => $"global using {u};\n")) }
                .Select(t => Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(t, cancellationToken: TestContext.Current.CancellationToken));
            var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("fixed", trees, references,
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));

            Assert.Empty(compilation.GetDiagnostics(TestContext.Current.CancellationToken).Where(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).Select(d => d.ToString()));
        }

        private const string TrackedSource = """
            namespace Contoso.Dataverse.Models;

            public class Tracked
            {
                [System.Text.Json.Serialization.JsonPropertyName("ticketnumber")]
                public string? TicketNumber { get; set; }

                public string? ExternalId { get; set; }
            }
            """;

        private static SchemaFinding[] TrackedFindings =>
        [
            Finding<Contoso.Dataverse.Models.Tracked>("TicketNumber", SchemaFix.SetReadOnly(DataverseOperation.Update)),
            Finding<Contoso.Dataverse.Models.Tracked>("ExternalId", SchemaFix.SetType("Guid?"))
        ];

        // Written as Dataverse.Fluent.DataverseReadOnly, it failed with CS0234: 'Fluent' does not exist in the
        // namespace 'Contoso.Dataverse'.
        [Fact]
        public void InANamespaceWithAPartNamedDataverse_NewCodeStartsAtTheGlobalNamespace()
        {
            var plan = SourceFixer.FromSource((Path, N(TrackedSource))).Plan(TrackedFindings, changeTypes: true);
            var text = plan.Files[Path].Edited().ToString();

            Assert.All(plan.Outcomes, o => Assert.True(o.Applied, o.NotAppliedBecause));
            Assert.Contains("    [global::Dataverse.Fluent.DataverseReadOnly(global::Dataverse.Fluent.DataverseOperation.Update)]\n    [System.Text.Json", text);
            Assert.Contains("public System.Guid? ExternalId", text);
            AssertCompiles(text);
        }

        [Fact]
        public void WhereSomethingNearerIsNamedSystem_ANewTypeStartsAtTheGlobalNamespace()
        {
            // A type named System beside the model: "System.Guid" would be looked for in it.
            var source = N(TrackedSource).Replace("public class Tracked", "public static class System { }\n\npublic class Tracked", StringComparison.Ordinal);
            var plan = SourceFixer.FromSource((Path, source)).Plan(TrackedFindings, changeTypes: true);
            var text = plan.Files[Path].Edited().ToString();

            Assert.Contains("public global::System.Guid? ExternalId", text);
        }

        // <Using Include="Dataverse.Fluent" /> and implicit usings are the project's, not the source's.
        [Fact]
        public void WithAGlobalUsingOfTheProject_NewCodeIsNotQualified()
        {
            var plan = SourceFixer.FromSource(["Dataverse.Fluent", "System"], (Path, N(TrackedSource))).Plan(TrackedFindings, changeTypes: true);
            var text = plan.Files[Path].Edited().ToString();

            Assert.Contains("    [DataverseReadOnly(DataverseOperation.Update)]\n    [System.Text.Json", text);
            Assert.Contains("public Guid? ExternalId", text);
            AssertCompiles(text, "Dataverse.Fluent", "System");
        }

        // "Dataverse" in its name, but not ours: its qualifier gave [Contoso.Dataverse.Models.DataverseReadOnly].
        [Fact]
        public void TheQualifierOfAnAttributeFromAnotherNamespace_IsNotCopied()
        {
            var source = N(TrackedSource).Replace("public class Tracked", "[Contoso.Dataverse.Models.DataverseAudited]\npublic class Tracked", StringComparison.Ordinal)
                + "\npublic sealed class DataverseAuditedAttribute : System.Attribute;\n";
            var plan = SourceFixer.FromSource((Path, source)).Plan(TrackedFindings);
            var text = plan.Files[Path].Edited().ToString();

            Assert.Contains("    [global::Dataverse.Fluent.DataverseReadOnly(global::Dataverse.Fluent.DataverseOperation.Update)]\n", text);
            AssertCompiles(text);
        }

        // One of ours on the class, through an alias: new code is written the same way.
        [Fact]
        public void TheQualifierOfADataverseFluentAttribute_IsCopied_ThroughAnAlias()
        {
            var source = "using DF = Dataverse.Fluent;\n" + N(TrackedSource).Replace("public class Tracked", "[DF.DataverseEntity(\"incident\", \"incidents\")]\npublic class Tracked", StringComparison.Ordinal);
            var plan = SourceFixer.FromSource((Path, source)).Plan(TrackedFindings);
            var text = plan.Files[Path].Edited().ToString();

            Assert.Contains("    [DF.DataverseReadOnly(DF.DataverseOperation.Update)]\n", text);
            AssertCompiles(text);
        }

        [Fact]
        public void SetReadOnly_GoesRightBeforeTheProperty_WhenItSharesItsLine()
        {
            const string source = "namespace Elsewhere;\npublic class Plain { public string? Name { get; set; } }\n";

            var (text, _) = Fix(source, Finding<Elsewhere.Plain>(nameof(Elsewhere.Plain.Name), SchemaFix.SetReadOnly(DataverseOperation.Create)));

            Assert.Contains("public class Plain { [Dataverse.Fluent.DataverseReadOnly(Dataverse.Fluent.DataverseOperation.Create)] public string? Name { get; set; } }", text);
        }

        [Fact]
        public void AnEditThatBreaksTheSource_OrMissesItsProperty_IsCaughtBeforeItIsWritten()
        {
            const string source = "public class Plain\n{\n    public string? Name { get; set; }\n}\n";
            SourceFile File() => SourceFile.Parse("Plain.cs", source);
            static Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax Name(SourceFile file)
                => file.Tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>().Single();

            // The edit the fixer plans holds.
            var good = File();
            Assert.Null(SourceFixer.InsertLinesBefore(good, Name(good), ["[Dataverse.Fluent.DataverseReadOnly]"]));
            Assert.Null(good.Verify());

            // The attribute lands on the class instead of the property.
            var misplaced = File();
            misplaced.Changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(new Microsoft.CodeAnalysis.Text.TextSpan(0, 0), "[DataverseReadOnly]\n"));
            misplaced.Expect(Name(misplaced), attribute: "DataverseReadOnly");
            Assert.Equal("[DataverseReadOnly] would not be on Plain.Name", misplaced.Verify());

            // The type is not the one planned.
            var retyped = File();
            retyped.Expect(Name(retyped), type: "int?");
            Assert.Equal("Plain.Name would not be a int?", retyped.Verify());

            // The edit leaves a file that does not parse.
            var broken = File();
            broken.Changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(Name(broken).Type.Span, "string? ["));
            Assert.StartsWith("it would not parse (line 3: ", broken.Verify());

            // A file that did not parse before is not held to more than it was.
            var unfinished = SourceFile.Parse("Plain.cs", source + "public class");
            Assert.Null(SourceFixer.InsertLinesBefore(unfinished, Name(unfinished), ["[DataverseReadOnly]"]));
            Assert.Null(unfinished.Verify());
        }

        // ───────── The check compiles what the tool wrote (#265) ─────────

        private static Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax Property(SourceFile file, string name)
            => file.Tree.GetRoot().DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.PropertyDeclarationSyntax>().First(p => p.Identifier.ValueText == name);

        private static void Plant(SourceFile file, Microsoft.CodeAnalysis.Text.TextSpan span, string text)
            => file.Changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(span, text));

        private static string? CompileProblem(SourceFile file)
            => Scaffolding.ModelSemantics.Create([file], [], Microsoft.CodeAnalysis.NullableContextOptions.Enable).CompileProblem(file);

        private const string Compiled = """
            namespace Contoso.Dataverse.Models;

            public class Tracked
            {
                [global::Dataverse.Fluent.DataverseLookup("customerid", "accounts")]
                public System.Guid? CustomerId { get; set; }

                public string ExternalId { get; set; } = "";

                public int Length => ExternalId.Length;
            }
            """;

        // Each of these parses, and has its attribute or type on the property: the check let all three through.
        [Fact]
        public void AnEditThatDoesNotCompile_IsCaughtBeforeItIsWritten()
        {
            SourceFile File() => SourceFile.Parse("Tracked.cs", N(Compiled));

            // A second [DataverseLookup], from a finding older than the source (#256).
            var twice = File();
            Plant(twice, new Microsoft.CodeAnalysis.Text.TextSpan(Property(twice, "CustomerId").SpanStart, 0), "[global::Dataverse.Fluent.DataverseLookup(\"customerid\", \"accounts\")]\n    ");
            Assert.Null(twice.Verify());
            Assert.Equal("it would not compile (line 6: CS0579: Duplicate 'global::Dataverse.Fluent.DataverseLookup' attribute)", CompileProblem(twice));

            // A new type over the initializer of the old one (#260).
            var initialized = File();
            Plant(initialized, Property(initialized, "ExternalId").Type.Span, "System.Guid?");
            initialized.Expect(Property(initialized, "ExternalId"), type: "System.Guid?");
            Assert.Null(initialized.Verify());
            Assert.Equal("it would not compile (line 8: CS0029: Cannot implicitly convert type 'string' to 'System.Guid?')", CompileProblem(initialized));

            // A qualifier that is looked for in Contoso.Dataverse (#261).
            var unbound = File();
            Assert.Null(SourceFixer.InsertLinesBefore(unbound, Property(unbound, "ExternalId"), ["[Dataverse.Fluent.DataverseReadOnly]"]));
            Assert.Null(unbound.Verify());
            Assert.Equal("it would not compile (line 8: CS0234: The type or namespace name 'Fluent' does not exist in the namespace 'Contoso.Dataverse' (are you missing an assembly reference?))", CompileProblem(unbound));
        }

        [Fact]
        public void AnEditThatCompiles_IsNotHeldBack()
        {
            var file = SourceFile.Parse("Tracked.cs", N(Compiled));
            var external = Property(file, "ExternalId");
            Assert.Null(SourceFixer.InsertLinesBefore(file, external, ["[global::Dataverse.Fluent.DataverseColumn(\"new_externalid\")]"]));
            Assert.Null(SourceFixer.ChangeType(file, external, "System.Guid?", out var removed));

            Assert.True(removed);
            Assert.Null(file.Verify());

            // ExternalId.Length no longer compiles. That is code that uses the property, which the tool does not
            // rewrite and tells the user to build for: the file is not held back for it.
            Assert.Null(CompileProblem(file));
        }

        // The check looks for errors in the text each edit wrote. An insertion was placed after its own text, so near
        // the end of the file its span was past the end, and the check failed with ArgumentOutOfRangeException (#276).
        [Fact]
        public void AnEditNearTheEndOfTheFile_IsCheckedWhereItIsWritten()
        {
            const string Long = "[global::Dataverse.Fluent.DataverseColumn(\"a_column_whose_name_is_longer_than_the_rest_of_the_file\"{0})]";
            SourceFile Edited(string last)
            {
                var file = SourceFile.Parse("Tracked.cs", N(Compiled));
                Assert.Null(SourceFixer.InsertLinesBefore(file, Property(file, "ExternalId"), ["[global::Dataverse.Fluent.DataverseColumn(\"new_externalid\")]"]));
                Assert.Null(SourceFixer.InsertLinesBefore(file, Property(file, "Length"), [last]));
                Assert.Null(file.Verify());
                return file;
            }

            var file = Edited(string.Format(System.Globalization.CultureInfo.InvariantCulture, Long, ""));
            var text = file.Edited();
            Assert.Equal(file.PlannedChanges().Select(c => c.NewText), file.EditedSpans().Select(s => text.ToString(s)));
            Assert.Null(CompileProblem(file));

            // An error in the last edit is found in it: line 11, one below where the property was, for the line the
            // first edit added.
            Assert.StartsWith("it would not compile (line 11: CS1729", CompileProblem(Edited(string.Format(System.Globalization.CultureInfo.InvariantCulture, Long, ", 42"))), StringComparison.Ordinal);
        }

        // The project's packages are not referenced, so a file can have errors as it is.
        [Fact]
        public void AFileThatDidNotCompileAlready_IsNotHeldBackForTheErrorsItHad()
        {
            var file = SourceFile.Parse("Priced.cs", N("""
                using MessagePack;

                [MessagePackObject]
                public class Priced
                {
                    [Key(0)]
                    public Money? Amount { get; set; }
                }
                """));
            Assert.Null(SourceFixer.InsertLinesBefore(file, Property(file, "Amount"), ["[Dataverse.Fluent.DataverseColumn(\"amount\")]"]));

            Assert.Null(file.Verify());
            Assert.Null(CompileProblem(file));

            // And one more name this compilation does not see, among those the file already has, says nothing new.
            Assert.Null(SourceFixer.InsertLinesBefore(file, Property(file, "Amount"), ["[DataverseReadOnly]"]));
            Assert.Null(CompileProblem(file));
        }

        // The attribute and the property are found where the property was, not by its name.
        [Fact]
        public void AnAttributeAddedTwice_OrAPropertyThatIsNoLongerThere_IsCaught()
        {
            var twice = SourceFile.Parse("Tracked.cs", N(Compiled));
            Assert.Null(SourceFixer.InsertLinesBefore(twice, Property(twice, "CustomerId"), ["[global::Dataverse.Fluent.DataverseLookup(\"customerid\", \"accounts\")]"]));
            Assert.Equal("[DataverseLookup] would be on Tracked.CustomerId 2 times", twice.Verify());

            var targets = SourceFile.Parse("Tracked.cs", N(Compiled));
            Assert.Null(SourceFixer.InsertLinesBefore(targets, Property(targets, "CustomerId"),
                ["[global::Dataverse.Fluent.DataverseLookupTarget(\"account\", \"accounts\", \"a\")]", "[global::Dataverse.Fluent.DataverseLookupTarget(\"contact\", \"contacts\", \"c\")]"]));
            Assert.Null(targets.Verify());

            var gone = SourceFile.Parse("Tracked.cs", N(Compiled));
            gone.Expect(Property(gone, "ExternalId"), type: "string");
            Plant(gone, Property(gone, "ExternalId").Identifier.Span, "Renamed");
            Assert.Equal("Tracked.ExternalId would not be where it was", gone.Verify());
        }

        [Fact]
        public void APartialClass_IsEditedWhereThePropertyIsDeclared()
        {
            var fixer = SourceFixer.FromSource(
                ("A.cs", "using Dataverse.Fluent;\nnamespace Dataverse.Fluent.Tool.Tests.Fixtures;\n[EntitySet(\"splits\")]\npublic partial class Split\n{\n    public string? First { get; set; }\n}\n"),
                ("B.cs", "namespace Dataverse.Fluent.Tool.Tests.Fixtures;\npublic partial class Split\n{\n    public string? Second { get; set; }\n}\n"));

            var plan = fixer.Plan([Finding<Split>(nameof(Split.Second), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

            Assert.Empty(plan.Files["A.cs"].Changes);
            // The class's [EntitySet] is unqualified, so the new attribute is too.
            Assert.Contains("    [DataverseReadOnly(DataverseOperation.Update)]\n    public string? Second", plan.Files["B.cs"].Edited().ToString());
        }

        [Fact]
        public void QualifiedAttributes_AreCopied()
        {
            const string source = """
                namespace Dataverse.Fluent.Tool.Tests.Fixtures;
                public class Incident
                {
                    [global::Dataverse.Fluent.DataverseLookup("customerid")]
                    [global::Dataverse.Fluent.DataverseLookupTarget("account", "accounts", "customerid_account")]
                    public object? CustomerId { get; set; }
                }
                """;

            var (text, _) = Fix(N(source),
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("contact", "contacts", "customerid_contact"))),
                Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.SetReadOnly(DataverseOperation.Update)));

            Assert.Contains("[global::Dataverse.Fluent.DataverseLookupTarget(\"contact\", \"contacts\", \"customerid_contact\")]", text);
            Assert.Contains("[global::Dataverse.Fluent.DataverseReadOnly(global::Dataverse.Fluent.DataverseOperation.Update)]", text);
        }

        [Fact]
        public void InsertedLines_UseTheFilesLineEndings()
        {
            var crlf = Model.ReplaceLineEndings("\r\n");

            var (text, _) = Fix(crlf, Finding<Incident>(nameof(Incident.CustomerId), SchemaFix.AddLookupTargets(new SchemaLookupTarget("contact", "contacts", "customerid_contact"))));

            Assert.Contains("\"customerid\")]\r\n    [DataverseLookupTarget(\"contact\", \"contacts\", \"customerid_contact\")]\r\n    public", text);
            Assert.DoesNotContain("\r\r", text);
            Assert.Equal(text.Split("\r\n").Length - 1, text.Count(c => c == '\n'));
        }

        // A generated file was edited, and the next generation undid the edit (#273). Named as the compiler names
        // generated code.
        [Theory]
        [InlineData("Incident.g.cs")]
        [InlineData("Incident.G.cs")]
        [InlineData("Incident.g.i.cs")]
        [InlineData("Incident.Designer.cs")]
        [InlineData("Incident.generated.cs")]
        [InlineData("TemporaryGeneratedFile_Incident.cs")]
        public void AGeneratedFile_ByItsName_IsNotEdited(string name)
        {
            var plan = SourceFixer.FromSource((name, Model)).Plan([Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

            var outcome = Assert.Single(plan.Outcomes);
            Assert.Equal($"{name} is a generated file, as its name says: the next generation would undo the edit, so change what generates it.", outcome.NotAppliedBecause);
            Assert.Empty(plan.Changed);
        }

        [Theory]
        [InlineData("// <auto-generated/>\n")]
        [InlineData("//------\n// <auto-generated>\n//     This code was generated by a tool.\n// </auto-generated>\n//------\n")]
        [InlineData("/* <autogenerated /> */\n")]
        public void AGeneratedFile_ByTheCommentAtItsStart_IsNotEdited(string header)
        {
            var plan = SourceFixer.FromSource((Path, N(header) + Model)).Plan([Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

            Assert.Equal("Incident.cs is a generated file (it starts with an <auto-generated> comment): the next generation would undo the edit, so change what generates it.",
                Assert.Single(plan.Outcomes).NotAppliedBecause);
            Assert.Empty(plan.Changed);
        }

        // The compiler reads the comment at the start of the file only.
        [Fact]
        public void AnAutoGeneratedComment_LaterInTheFile_DoesNotCount()
        {
            var plan = SourceFixer.FromSource((Path, Model + N("\n// <auto-generated/>\n"))).Plan([Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

            Assert.True(Assert.Single(plan.Outcomes).Applied);
        }

        // A package's content file is the package's: a restore puts it back (#273).
        [Fact]
        public void AFileInAPackageFolder_IsNotEdited()
        {
            var packages = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"packages-{Guid.NewGuid():N}");
            var path = System.IO.Path.Combine(packages, "contoso.models", "1.0.0", "contentFiles", "cs", "any", "Incident.cs");
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
                File.WriteAllText(path, Model);

                var plan = SourceFixer.Load([path], packageFolders: [packages + System.IO.Path.DirectorySeparatorChar])
                    .Plan([Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

                Assert.Equal($"Incident.cs is in the NuGet package folder {packages}{System.IO.Path.DirectorySeparatorChar}: it is the package's, and a restore puts it back as it was.",
                    Assert.Single(plan.Outcomes).NotAppliedBecause);
                Assert.Empty(plan.Changed);
                Assert.Equal(Model, File.ReadAllText(path));

                // Another folder's file is edited.
                Assert.True(Assert.Single(SourceFixer.Load([path], packageFolders: [packages + "-other"])
                    .Plan([Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update))]).Outcomes).Applied);
            }
            finally
            {
                Directory.Delete(packages, recursive: true);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void Write_KeepsTheFilesEncoding(bool bom)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"fixer-{Guid.NewGuid():N}.cs");
            try
            {
                File.WriteAllText(path, Model + "\n// café\n", new UTF8Encoding(bom));
                var fixer = SourceFixer.Load([path]);
                var plan = fixer.Plan([Finding<Incident>(nameof(Incident.IncidentId), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

                SourceFixer.Write(plan);

                var bytes = File.ReadAllBytes(path);
                Assert.Equal(bom, bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }));
                var written = File.ReadAllText(path);
                Assert.Contains("[DataverseReadOnly(DataverseOperation.Update)]", written);
                Assert.Contains("café", written);
            }
            finally
            {
                File.Delete(path);
            }
        }

        // A file that is not UTF-8 builds, because the compiler falls back to a code page. Read as UTF-8 it lost every
        // byte that is not ASCII, and the write put U+FFFD in their place (#252).
        private const string LegacySource = "// Copyright © Contoso\r\nnamespace Elsewhere;\r\npublic class Plain\r\n{\r\n    public string? Name { get; set; } = \"café\";\r\n}\r\n";

        private const string AddedLine = "    [Dataverse.Fluent.DataverseReadOnly(Dataverse.Fluent.DataverseOperation.Update)]\r\n";

        private static readonly byte[] Legacy = Encoding.Latin1.GetBytes(LegacySource);

        private static byte[] FixAndWrite(byte[] source, out SourceFile file)
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"fixer-{Guid.NewGuid():N}.cs");
            try
            {
                File.WriteAllBytes(path, source);
                var plan = SourceFixer.Load([path]).Plan([Finding<Elsewhere.Plain>(nameof(Elsewhere.Plain.Name), SchemaFix.SetReadOnly(DataverseOperation.Update))]);
                file = plan.Files[path];
                Assert.True(Assert.Single(plan.Outcomes).Applied);
                Assert.Null(file.Verify());

                SourceFixer.Write(plan);
                return File.ReadAllBytes(path);
            }
            finally
            {
                File.Delete(path);
            }
        }

        // What was written, less the one line the fix adds (ASCII, so one byte a character in these encodings).
        private static byte[] WithoutAddedLine(byte[] written)
        {
            var added = Encoding.ASCII.GetBytes(AddedLine);
            var at = written.AsSpan().IndexOf(added);
            Assert.True(at >= 0, "The fix was not written.");
            return [.. written[..at], .. written[(at + added.Length)..]];
        }

        [Fact]
        public void Write_LeavesEveryByteOfACodePageFile_OutsideTheEdit()
        {
            var written = FixAndWrite(Legacy, out var file);

            Assert.Equal(Legacy, WithoutAddedLine(written));
            // Read as the compiler reads it, so the diff of a dry run shows the text as it is.
            Assert.Equal("windows-1252", file.Text.Encoding?.WebName);
            Assert.Contains("// Copyright © Contoso", file.Text.ToString());
            Assert.DoesNotContain('�', file.Edited().ToString());
        }

        [Fact]
        public void Write_LeavesEveryByte_OfAFileInNoEncodingTheToolKnows()
        {
            // 0x81 is no character of Windows-1252, and the bytes are not UTF-8: they are still written back as they were.
            byte[] source = [.. Legacy, 0x2F, 0x2F, 0x20, 0x81, 0xE9, 0x0D, 0x0A];

            var written = FixAndWrite(source, out _);

            Assert.Equal(source, WithoutAddedLine(written));
        }

        [Theory]
        [InlineData("utf-16")]
        [InlineData("utf-16BE")]
        [InlineData("utf-32")]
        [InlineData("utf-32BE")]
        public void Write_KeepsAFileWithAByteOrderMark_InItsEncoding(string name)
        {
            var encoding = Encoding.GetEncoding(name);
            var source = LegacySource.Replace(" = \"café\"", "", StringComparison.Ordinal);

            var written = FixAndWrite([.. encoding.GetPreamble(), .. encoding.GetBytes(source)], out _);

            Assert.True(written.AsSpan().StartsWith(encoding.GetPreamble()));
            Assert.Equal(source.Replace("    public", AddedLine + "    public", StringComparison.Ordinal), encoding.GetString(written.AsSpan(encoding.GetPreamble().Length)));
        }

        [Fact]
        public void AnEditTheFilesEncodingCannotHold_IsHeldBack_AndNeverWritten()
        {
            var path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"fixer-{Guid.NewGuid():N}.cs");
            try
            {
                File.WriteAllBytes(path, Legacy);
                var file = SourceFile.Read(path);

                // An option's label, say, in a script Windows-1252 has no characters for.
                file.Changes.Add(new Microsoft.CodeAnalysis.Text.TextChange(new Microsoft.CodeAnalysis.Text.TextSpan(file.Text.Length, 0), "// Δευτέρα\r\n"));

                Assert.Equal("the file is in windows-1252, which cannot hold a character the edit adds (save the file as UTF-8)", file.Verify());
                var ex = Assert.Throws<ToolException>(file.Write);
                Assert.Contains("is in windows-1252, which cannot hold a character the edit adds", ex.Message);
                Assert.Equal(Legacy, File.ReadAllBytes(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        private const string UnderAnIf = "namespace Elsewhere;\npublic class Plain\n{\n#if NET8_0_OR_GREATER\n    public string? Name { get; set; }\n#else\n    public string Name { get; set; } = \"\";\n#endif\n}\n";

        // Read without the project's symbols, the #else copy was the code, and the fix went on the property the
        // compiler does not build (#255).
        [Theory]
        [InlineData("NET8_0_OR_GREATER", "    [Dataverse.Fluent.DataverseReadOnly(Dataverse.Fluent.DataverseOperation.Update)]\n    public string? Name { get; set; }\n#else\n    public string Name { get; set; } = \"\";\n#endif")]
        [InlineData("NET6_0", "#if NET8_0_OR_GREATER\n    public string? Name { get; set; }\n#else\n    [Dataverse.Fluent.DataverseReadOnly(Dataverse.Fluent.DataverseOperation.Update)]\n    public string Name")]
        public void APropertyUnderAnIf_IsFixedInTheBranchTheCompilerBuilds(string symbol, string expected)
        {
            var fixer = SourceFixer.FromSource(Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default.WithPreprocessorSymbols(symbol), (Path, UnderAnIf));

            var plan = fixer.Plan([Finding<Elsewhere.Plain>(nameof(Elsewhere.Plain.Name), SchemaFix.SetReadOnly(DataverseOperation.Update))]);

            Assert.True(Assert.Single(plan.Outcomes).Applied);
            Assert.Null(plan.Files[Path].Verify());
            var text = plan.Files[Path].Edited().ToString();
            Assert.Contains(expected, text);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(text, "DataverseReadOnly"));
        }

        [Fact]
        public void AModelOrPropertyThatAnIfLeavesOut_IsReportedAsThat()
        {
            var options = Microsoft.CodeAnalysis.CSharp.CSharpParseOptions.Default.WithPreprocessorSymbols("NET8_0_OR_GREATER");
            var fix = Finding<Elsewhere.Plain>(nameof(Elsewhere.Plain.Name), SchemaFix.SetReadOnly(DataverseOperation.Update));

            var property = SourceFixer.FromSource(options, (Path, "namespace Elsewhere;\npublic class Plain\n{\n#if LEGACY\n    public string? Name { get; set; }\n#endif\n}\n")).Plan([fix]);
            Assert.Equal(
                "Plain.Name is declared in code that is not compiled: an #if leaves it out for the framework and configuration that were read.",
                Assert.Single(property.Outcomes).NotAppliedBecause);

            var model = SourceFixer.FromSource(options, (Path, "namespace Elsewhere;\n#if !NET8_0_OR_GREATER\npublic class Plain\n{\n    public string? Name { get; set; }\n}\n#endif\n")).Plan([fix]);
            Assert.Equal(
                "Plain is declared in code that is not compiled: an #if leaves it out for the framework and configuration that were read.",
                Assert.Single(model.Outcomes).NotAppliedBecause);

            // Not in the source at all: the message is the one it was.
            var absent = SourceFixer.FromSource(options, (Path, "namespace Elsewhere;\npublic class Other { }\n")).Plan([fix]);
            Assert.Equal("Plain is not declared in the project's source.", Assert.Single(absent.Outcomes).NotAppliedBecause);
        }

        [Fact]
        public void ABinaryFile_IsNotReadAsSource()
            => Assert.Throws<InvalidDataException>(() => SourceFile.Decode([0x2F, 0x2F, 0x00, 0x00, 0x00, 0x00, 0xE9]));
    }
}
