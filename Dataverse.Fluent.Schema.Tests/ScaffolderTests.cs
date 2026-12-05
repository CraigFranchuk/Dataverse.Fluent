using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Schema.Tests;

/// <summary><see cref="DataverseModelScaffolder"/> against a fake environment: what each requested property maps to.</summary>
public class ScaffolderTests
{
    private static FakeEnvironment Environment()
    {
        var environment = FakeEnvironment.WithStandardTables();
        environment.Table("incident", "incidents")
            .Column("incidentid", "Uniqueidentifier", update: false)
            .Required("incidentid", "SystemRequired")
            .Column("title", "String")
            .Column("revenue", "Money")
            .Column("somethingnew", "Mystery")
            .DateTime("duedate", "DateOnly")
            .DateTime("createdon", "UserLocal", create: false, update: false)
            .Choice("prioritycode", "Picklist", 1, 2)
            .Labels("prioritycode", "High", "Normal")
            .MultiSelect("new_colours", 1, 2)
            .Labels("new_colours", "Red", "Blue")
            .Lookup("customerid", "Customer", ("account", "customerid_account"), ("contact", "customerid_contact"))
            .Lookup("primarycontactid", "Lookup", ("contact", "primarycontactid"))
            .Owner()
            .Lookup("new_orphanid", "Lookup", ("new_notinstalled", "new_orphanid"))
            .Column("entityimage", "Virtual", typeName: "ImageType")
            .Column("versionnumber", "BigInt", create: false, update: false)
            .Choice("statecode", "State", 0, 1)
            .Labels("statecode", "Active", "Resolved")
            .Choice("statuscode", "Status", 1, 5)
            .Required("statecode", "SystemRequired")
            .Column("isprivate", "Boolean", read: false)
            .Column("to", "PartyList")
            .Schema("duedate", "DueDate")
            .SchemaName = "Incident";
        return environment;
    }

    private static Task<ScaffoldedModel> ScaffoldAsync(FakeEnvironment environment, ScaffoldRequest request)
        => DataverseModelScaffolder.ScaffoldAsync(environment.Transport, request, TestContext.Current.CancellationToken);

    [Fact]
    public async Task EachProperty_IsMatchedToItsColumn_IgnoringCase()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties =
            [
                new("IncidentId", typeof(Guid)), new("Title", typeof(string)), new("DueDate", typeof(DateTime?)), new("Revenue", typeof(double)),
                new("CreatedOn"), new("SomethingNew", typeof(int?))
            ]
        });

        Assert.True(model.TableFound);
        Assert.Equal(("incident", "incidents", "Incident"), (model.LogicalName, model.EntitySet, model.SchemaName));
        Assert.All(model.Properties, p => Assert.Equal(ScaffoldedPropertyKind.Column, p.Kind));

        var id = model.Properties[0];
        Assert.Equal(("incidentid", "Guid", true, true, DataverseOperation.Update), (id.LogicalName, id.ClrType, id.ClrTypeIsValueType, id.TypeFits, id.ReadOnlyFor));
        Assert.Equal(("string", false, true), (model.Properties[1].ClrType, model.Properties[1].ClrTypeIsValueType, model.Properties[1].TypeFits));

        // A type that cannot hold the column, or holds it with loss, does not fit.
        Assert.Equal(("DateOnly", false, "DueDate"), (model.Properties[2].ClrType, model.Properties[2].TypeFits, model.Properties[2].SchemaName));
        Assert.Equal(("decimal", false), (model.Properties[3].ClrType, model.Properties[3].TypeFits));

        // No type was given, so there is nothing to judge.
        Assert.Equal(("DateTime", null, DataverseOperation.CreateAndUpdate), (model.Properties[4].ClrType, model.Properties[4].TypeFits, model.Properties[4].ReadOnlyFor));

        // A column type without a rule recommends nothing, and whatever the model has is kept.
        Assert.Equal((null, true), (model.Properties[5].ClrType, model.Properties[5].TypeFits));
    }

    [Fact]
    public async Task Lookups_CarryTheirTargets()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties = [new("CustomerId", typeof(Guid)), new("PrimaryContactId", typeof(Guid?)), new("primarycontactid", typeof(DataverseReference))]
        });

        var customer = model.Properties[0];
        Assert.Equal((ScaffoldedPropertyKind.PolymorphicLookup, "DataverseReference", false), (customer.Kind, customer.ClrType, customer.TypeFits));
        Assert.Equal(
            [new SchemaLookupTarget("account", "accounts", "customerid_account"), new SchemaLookupTarget("contact", "contacts", "customerid_contact")],
            customer.Targets);

        var contact = model.Properties[1];
        Assert.Equal((ScaffoldedPropertyKind.Lookup, "Guid", true), (contact.Kind, contact.ClrType, contact.TypeFits));
        Assert.Equal(new SchemaLookupTarget("contact", "contacts", "primarycontactid"), Assert.Single(contact.Targets));

        // A property that is already a DataverseReference stays one, with its single target.
        Assert.Equal((ScaffoldedPropertyKind.PolymorphicLookup, true), (model.Properties[2].Kind, model.Properties[2].TypeFits));
    }

    // Dataverse rejects both in a $select (checked 2026-12-03, UnreadableColumnContractTests), so a model mapped from a
    // Column answer would fail: they are not offered, nor suggested for a name that matches nothing.
    [Fact]
    public async Task AColumnTheWebApiDoesNotReturn_IsNotFound_WithTheReason()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties = [new("To"), new("IsPrivate", typeof(bool?)), new("IsPrivat")]
        });

        var (to, isPrivate, misspelled) = (model.Properties[0], model.Properties[1], model.Properties[2]);
        Assert.Equal((ScaffoldedPropertyKind.NotFound, "'to' is an activity party list, which the Web API does not return as a column.",
            "Read the activity's parties through its activity party relationship."), (to.Kind, to.Message, to.Suggestion));
        Assert.Equal((ScaffoldedPropertyKind.NotFound, "'isprivate' cannot be read: its metadata says it is not valid for read, and the Web API does not return it.", (string?)null),
            (isPrivate.Kind, isPrivate.Message, isPrivate.Suggestion));
        Assert.Equal(ScaffoldedPropertyKind.NotFound, misspelled.Kind);
        Assert.Null(misspelled.Suggestion);
    }

    [Fact]
    public async Task APropertyWithoutAColumn_IsNotFound_WithASuggestion()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            EntitySet = "incidents",
            Properties = [new("Titel"), new("PrimaryContactIdName")]
        });

        Assert.Equal("incident", model.LogicalName);
        Assert.Equal((ScaffoldedPropertyKind.NotFound, "No column 'titel' on incident.", "Did you mean 'title'?"),
            (model.Properties[0].Kind, model.Properties[0].Message, model.Properties[0].Suggestion));
        Assert.Contains("is the display value of 'primarycontactid'", model.Properties[1].Message);
    }

    [Fact]
    public async Task ChoiceOptions_AreReadOnlyWhenAskedFor()
    {
        var environment = Environment();

        var without = await ScaffoldAsync(environment, new ScaffoldRequest { LogicalName = "incident", Properties = [new("PriorityCode")] });
        var with = await ScaffoldAsync(environment, new ScaffoldRequest { LogicalName = "incident", Properties = [new("PriorityCode")], IncludeChoiceOptions = true });

        Assert.True(without.Properties[0].IsChoice);
        Assert.Empty(without.Properties[0].Options);
        Assert.Equal([new ScaffoldedOption(1, "High"), new ScaffoldedOption(2, "Normal")], with.Properties[0].Options);
    }

    // The validator reports a value type that is not nullable on a column that can be empty (DVS043), so it does not
    // fit, and the answer says the column can be empty (#226).
    [Fact]
    public async Task ATypeIsJudgedAsDeclared_WithItsNullability()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties =
            [
                new("Revenue", typeof(decimal)), new("Revenue", typeof(decimal?)), new("IncidentId", typeof(Guid)),
                new("PrimaryContactId", typeof(Guid)), new("CustomerId", typeof(DataverseReference)), new("SomethingNew", typeof(int)),
                new("Title", typeof(string))
            ]
        });

        Assert.Equal(
            [(true, false), (true, true), (false, true), (true, false), (true, true), (true, false), (true, true)],
            model.Properties.Select(p => (p.CanBeEmpty, p.TypeFits!.Value)));
    }

    [JsonConverter(typeof(CaseIdConverter))]
    public readonly record struct CaseId(Guid Value);

    public sealed class CaseIdConverter : JsonConverter<CaseId>
    {
        public override CaseId Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(reader.GetGuid());

        public override void Write(Utf8JsonWriter writer, CaseId value, JsonSerializerOptions options) => writer.WriteStringValue(value.Value);
    }

    // The validator does not judge a type with its own converter, so the scaffolder does not either.
    [Fact]
    public async Task ATypeWithItsOwnConverter_Fits()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties = [new("IncidentId", typeof(CaseId)), new("PrimaryContactId", typeof(CaseId)), new("Title", typeof(CaseId?))]
        });

        Assert.All(model.Properties, p => Assert.True(p.TypeFits));
    }

    [Fact]
    public async Task AMultiSelectChoice_IsAList_WithItsOptions()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties = [new("New_Colours", typeof(List<int>)), new("new_colours", typeof(string)), new("new_colours", typeof(int?))],
            IncludeChoiceOptions = true
        });

        var colours = model.Properties[0];
        Assert.Equal((ScaffoldedPropertyKind.Column, "List<int>", false, true, false, true),
            (colours.Kind, colours.ClrType, colours.ClrTypeIsValueType, colours.IsMultiSelectChoice, colours.IsChoice, colours.TypeFits));
        Assert.Equal([new ScaffoldedOption(1, "Red"), new ScaffoldedOption(2, "Blue")], colours.Options);
        Assert.True(model.Properties[1].TypeFits);
        Assert.False(model.Properties[2].TypeFits);
    }

    [DataverseEntity("incident", "incidents")]
    public class AsScaffolded
    {
        [DataverseReadOnly(DataverseOperation.Update)]
        [DataverseColumn("incidentid")]
        public Guid IncidentId { get; set; }

        [DataverseColumn("title")]
        public string? Title { get; set; }

        [DataverseColumn("revenue")]
        public decimal? Revenue { get; set; }

        [DataverseColumn("duedate")]
        public DateOnly? DueDate { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [DataverseColumn("createdon")]
        public DateTime? CreatedOn { get; set; }

        [DataverseColumn("prioritycode")]
        public int? PriorityCode { get; set; }

        [DataverseColumn("new_colours")]
        public List<int>? New_Colours { get; set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public DataverseReference? CustomerId { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [DataverseLookup("ownerid")]
        [DataverseLookupTarget("systemuser", "systemusers", "ownerid")]
        [DataverseLookupTarget("team", "teams", "ownerid")]
        public DataverseReference? OwnerId { get; set; }

        [DataverseColumn("entityimage")]
        public byte[]? EntityImage { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [DataverseColumn("versionnumber")]
        public long? VersionNumber { get; set; }

        [DataverseColumn("statecode")]
        public int StateCode { get; set; }

        [DataverseColumn("statuscode")]
        public int StatusCode { get; set; }
    }

    [Fact]
    public async Task TheOwnerLookup_IsAReference_ToAUserOrATeam_ThroughOneNavigationProperty()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest { LogicalName = "incident", Properties = [new("OwnerId", typeof(Guid?))] });

        var owner = Assert.Single(model.Properties);
        Assert.Equal((ScaffoldedPropertyKind.PolymorphicLookup, "ownerid", "DataverseReference", false, false), (owner.Kind, owner.LogicalName, owner.ClrType, owner.ClrTypeIsValueType, owner.TypeFits));
        Assert.Equal([new SchemaLookupTarget("systemuser", "systemusers", "ownerid"), new SchemaLookupTarget("team", "teams", "ownerid")], owner.Targets);
    }

    // The table the lookup points at is not in the environment (its solution is not installed, say), so there is no
    // entity set to bind to.
    [Fact]
    public async Task ALookupWhoseTargetHasNoEntitySet_IsNotMapped()
    {
        var model = await ScaffoldAsync(Environment(), new ScaffoldRequest { LogicalName = "incident", Properties = [new("New_OrphanId", typeof(Guid?))] });

        var orphan = Assert.Single(model.Properties);
        Assert.Equal(ScaffoldedPropertyKind.NotFound, orphan.Kind);
        Assert.Equal("'new_orphanid' is a lookup, but the metadata names no table it can be bound to.", orphan.Message);
    }

    [Fact]
    public async Task ImageBigIntStateAndStatusColumns_GetTheTypeThatHoldsThem()
    {
        var environment = Environment();

        var model = await ScaffoldAsync(environment, new ScaffoldRequest
        {
            LogicalName = "incident",
            IncludeChoiceOptions = true,
            Properties = [new("EntityImage", typeof(string)), new("VersionNumber", typeof(int?)), new("StateCode", typeof(int)), new("StatusCode", typeof(int)), new("StateCodeName")]
        });

        var (image, version, state, status) = (model.Properties[0], model.Properties[1], model.Properties[2], model.Properties[3]);
        Assert.All(model.Properties.Take(4), p => Assert.Equal(ScaffoldedPropertyKind.Column, p.Kind));

        // Base64 data: a byte array, and a string holds it as well.
        Assert.Equal(("byte[]", false, true), (image.ClrType, image.ClrTypeIsValueType, image.TypeFits));

        // An int cannot hold every 64-bit value. Dataverse sets the column itself.
        Assert.Equal(("long", true, false, DataverseOperation.CreateAndUpdate), (version.ClrType, version.ClrTypeIsValueType, version.TypeFits, version.ReadOnlyFor));

        // A state is required and Dataverse fills a status on every record, so neither is empty and a plain int fits.
        Assert.Equal(("int", true, false, true), (state.ClrType, state.IsChoice, state.CanBeEmpty, state.TypeFits));
        Assert.Equal(("int", true, false, true), (status.ClrType, status.IsChoice, status.CanBeEmpty, status.TypeFits));

        // Each kind of choice has its own metadata type to read the options from.
        Assert.Equal([new ScaffoldedOption(0, "Active"), new ScaffoldedOption(1, "Resolved")], state.Options);
        Assert.Equal([1, 5], status.Options.Select(o => o.Value));
        Assert.Single(environment.Transport.Requests, r => r.Path.EndsWith("/Microsoft.Dynamics.CRM.StateAttributeMetadata", StringComparison.Ordinal));
        Assert.Single(environment.Transport.Requests, r => r.Path.EndsWith("/Microsoft.Dynamics.CRM.StatusAttributeMetadata", StringComparison.Ordinal));

        // The name of a state is its display value, not a column.
        Assert.Equal((ScaffoldedPropertyKind.NotFound, "Map 'statecode' instead."), (model.Properties[4].Kind, model.Properties[4].Suggestion));
    }

    // The round trip: AsScaffolded is written from the scaffolder's answer, property by property, and the validator
    // has nothing to say about it. A column kind added to the scaffolder gets a property here.
    [Fact]
    public async Task AModelWrittenFromTheAnswer_HasNoFindings()
    {
        var environment = Environment();
        var mapping = DataverseTypeMapping.Mappings.For<AsScaffolded>();
        var declared = typeof(AsScaffolded).GetProperties();

        var model = await ScaffoldAsync(environment, new ScaffoldRequest
        {
            LogicalName = "incident",
            Properties = [.. declared.Select(p => new ScaffoldProperty(p.Name, p.PropertyType))]
        });

        Assert.Equal("incidents", model.EntitySet);
        for (var i = 0; i < declared.Length; i++)
        {
            var (property, answer, member) = (declared[i], model.Properties[i], mapping.Members.Single(m => m.Property == declared[i]));
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;

            Assert.True(answer.TypeFits, property.Name);
            Assert.Equal(type == typeof(List<int>) ? "List<int>" : type == typeof(string) ? "string" : type == typeof(decimal) ? "decimal" : type == typeof(int) ? "int"
                : type == typeof(long) ? "long" : type == typeof(byte[]) ? "byte[]" : type.Name, answer.ClrType);
            Assert.Equal(member.Kind switch
            {
                DataverseMemberKind.Lookup => ScaffoldedPropertyKind.Lookup,
                DataverseMemberKind.PolymorphicLookup => ScaffoldedPropertyKind.PolymorphicLookup,
                _ => ScaffoldedPropertyKind.Column
            }, answer.Kind);
            Assert.Equal(member.ReadOnlyFor, answer.ReadOnlyFor);
            Assert.Equal(property.GetCustomAttributes<DataverseLookupTargetAttribute>().Select(t => new SchemaLookupTarget(t.LogicalName, t.EntitySet, t.NavigationProperty)),
                answer.Kind == ScaffoldedPropertyKind.PolymorphicLookup ? answer.Targets : []);

            // A value type is declared nullable exactly where the answer says the column can be empty.
            if (type.IsValueType && answer.LogicalName is not ("createdon" or "versionnumber"))
                Assert.Equal(answer.CanBeEmpty, type != property.PropertyType);
        }

        // The one finding is the hint that statecode is ignored on create (DVS042): no marker can leave it out of
        // creates only, so the scaffolder writes none.
        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(AsScaffolded));
        var finding = Assert.Single(report.Findings);
        Assert.Equal((SchemaCodes.NotSetOnCreate, nameof(AsScaffolded.StateCode)), (finding.Code, finding.Property?.Name));
    }

    [Fact]
    public async Task ATableThatDoesNotExist_IsReported_NotThrown()
    {
        var byName = await ScaffoldAsync(Environment(), new ScaffoldRequest { LogicalName = "incidnet", Properties = [new("Title")] });
        var bySet = await ScaffoldAsync(Environment(), new ScaffoldRequest { EntitySet = "incidnets" });

        Assert.False(byName.TableFound);
        Assert.Empty(byName.Properties);
        Assert.Equal(("Table 'incidnet' does not exist.", "Did you mean 'incident'?"), (byName.Message, byName.Suggestion));
        Assert.Equal(("No table has the entity set 'incidnets'.", "Did you mean 'incidents'?"), (bySet.Message, bySet.Suggestion));
    }

    [Fact]
    public async Task ARequestWithoutATable_IsRejected()
        => await Assert.ThrowsAsync<ArgumentException>(() => ScaffoldAsync(Environment(), new ScaffoldRequest()));
}
