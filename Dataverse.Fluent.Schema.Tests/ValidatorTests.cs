using System.Net;
using System.Text.Json.Serialization;

namespace Dataverse.Fluent.Schema.Tests;

/// <summary>
/// <see cref="DataverseSchemaValidator"/> against a fake environment: each kind of finding, with and without the mistake.
/// </summary>
public class ValidatorTests
{
    // ───────── The environment ─────────

    private static FakeEnvironment Environment()
    {
        var environment = FakeEnvironment.WithStandardTables();
        environment.Table("incident", "incidents")
            .Column("incidentid", "Uniqueidentifier", update: false)
            .Column("title", "String")
            .Column("description", "Memo")
            .Column("ticketnumber", "String", update: false)
            .Column("isescalated", "Boolean")
            .Column("quantity", "Integer")
            .Column("versionnumber", "BigInt", create: false, update: false)
            .Column("revenue", "Money")
            .Column("discount", "Decimal")
            .Column("score", "Double")
            .Column("requestedroles", "Virtual", typeName: "MultiSelectPicklistType")
            .DateTime("createdon", "UserLocal", create: false, update: false)
            .DateTime("followupby", "UserLocal")
            .DateTime("duedate", "DateOnly")
            .Choice("prioritycode", "Picklist", 1, 2, 3)
            .Choice("statecode", "State", 0, 1, 2)
            .Lookup("customerid", "Customer", ("account", "customerid_account"), ("contact", "customerid_contact"))
            .Column("customeridtype", "EntityName", of: "customerid")
            .Lookup("primarycontactid", "Lookup", ("contact", "primarycontactid"))
            .Lookup("new_regionid", "Lookup", ("new_region", "new_RegionId"))
            .Owner()
            .Lookup("createdby", "Lookup", ("systemuser", "createdby"))
            .NotWritable("createdby")
            .Lookup("originid", "Lookup", ("incident", "originid"))
            .CreateOnly("originid")
            .OneToMany("Incident_Tasks", "task")
            .ManyToMany("knowledgearticle_incidents", "knowledgearticle")
            // As Dataverse has them: a primary key and a state are never empty.
            .Required("incidentid", "SystemRequired")
            .Required("statecode", "SystemRequired");

        return environment;
    }

    public enum Priority { High = 1, Normal = 2, Low = 3 }

    public enum PriorityWithExtra { High = 1, Normal = 2, Low = 3, Urgent = 9 }

    public enum PriorityMissingOne { High = 1, Normal = 2 }

    [DataverseEntity("incident", "incidents")]
    public class Case
    {
        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("incidentid")]
        public Guid IncidentId { get; set; }

        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("description")]
        public string? Description { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [JsonPropertyName("ticketnumber")]
        public string? TicketNumber { get; set; }

        [JsonPropertyName("isescalated")]
        public bool? IsEscalated { get; set; }

        [JsonPropertyName("quantity")]
        public int? Quantity { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("versionnumber")]
        public long? VersionNumber { get; set; }

        [JsonPropertyName("revenue")]
        public decimal? Revenue { get; set; }

        [JsonPropertyName("discount")]
        public decimal? Discount { get; set; }

        [JsonPropertyName("score")]
        public double? Score { get; set; }

        [JsonPropertyName("requestedroles")]
        public string? RequestedRoles { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("createdon@OData.Community.Display.V1.FormattedValue")]
        public string? CreatedOnText { get; set; }

        [JsonPropertyName("followupby")]
        public DateTimeOffset? FollowUpBy { get; set; }

        [JsonPropertyName("duedate")]
        public DateOnly? DueDate { get; set; }

        [JsonPropertyName("prioritycode")]
        public Priority? Priority { get; set; }

        [DataverseReadOnly(DataverseOperation.Create)]
        [JsonPropertyName("statecode")]
        public int StateCode { get; set; }

        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        public DataverseReference? CustomerId { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [DataverseLookup("new_regionid", "new_regions", NavigationProperty = "new_RegionId")]
        public Guid? RegionId { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [DataverseLookup("ownerid")]
        [DataverseLookupTarget("systemuser", "systemusers", "ownerid")]
        [DataverseLookupTarget("team", "teams", "ownerid")]
        public DataverseReference? OwnerId { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("_createdby_value")]
        public Guid? CreatedBy { get; set; }

        [JsonPropertyName("_createdby_value@OData.Community.Display.V1.FormattedValue")]
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        public string? CreatedByName { get; set; }

        [JsonPropertyName("primarycontactid")]
        public Person? PrimaryContact { get; set; }

        [JsonPropertyName("customerid_account")]
        public Company? Account { get; set; }

        [JsonPropertyName("ownerid")]
        public User? Owner { get; set; }

        [JsonPropertyName("Incident_Tasks")]
        public List<TaskActivity>? Tasks { get; set; }

        [JsonPropertyName("knowledgearticle_incidents")]
        public List<Article>? Articles { get; set; }

        [JsonIgnore]
        public string? Scratch { get; set; }
    }

    [DataverseEntity("contact", "contacts")]
    public class Person
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    [EntitySet("accounts")]
    public class Company
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    [DataverseEntity("systemuser", "systemusers")]
    public class User
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    [DataverseEntity("task", "tasks")]
    public class TaskActivity
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    [DataverseEntity("knowledgearticle", "knowledgearticles")]
    public class Article
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }
    }

    private static SchemaFinding Single(SchemaReport report, string code, string? property = null)
    {
        var matches = report.Findings.Where(f => f.Code == code && (property is null || f.Property?.Name == property)).ToList();
        Assert.True(matches.Count == 1, $"Expected one {code}{(property is null ? "" : " on " + property)}; the report was:{System.Environment.NewLine}{report}");
        return matches[0];
    }

    private static void None(SchemaReport report) => Assert.True(report.Findings.Count == 0, report.ToString());

    [Fact]
    public async Task ACorrectModel_HasNoFindings()
    {
        var environment = Environment();

        var report = await environment.ValidateAsync(typeof(Case), typeof(Person), typeof(Company), typeof(User), typeof(TaskActivity), typeof(Article));

        None(report);
        Assert.Equal(6, report.Models.Count);
        Assert.False(report.HasErrors);
    }

    [Fact]
    public async Task Validation_SendsOnlyGetRequests()
    {
        var environment = Environment();

        await environment.ValidateAsync(typeof(Case));

        Assert.NotEmpty(environment.Transport.Requests);
        Assert.All(environment.Transport.Requests, r => Assert.Equal(HttpMethod.Get, r.Method));
    }

    [Fact]
    public async Task EachTable_IsReadOnce()
    {
        var environment = Environment();

        await environment.ValidateAsync(typeof(Case), typeof(Case2));

        Assert.Single(environment.Transport.Requests, r => r.Path == "EntityDefinitions(LogicalName='incident')");
    }

    [DataverseEntity("incident", "incidents")]
    public class Case2
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }
    }

    // ───────── Mappings ─────────

    // Mapped by no attribute: a model only by ResolverOnlyResolver.
    public class ResolverOnlyCase
    {
        public string? Title { get; set; }
        public string? Summary { get; set; }
    }

    private sealed class ResolverOnlyResolver : IDataverseNameResolver
    {
        public string? ResolvePropertyName(System.Reflection.MemberInfo member)
            => member.DeclaringType != typeof(ResolverOnlyCase) ? null : member.Name == nameof(ResolverOnlyCase.Summary) ? "sumary" : "title";

        public string? ResolveEntitySetName(Type type) => type == typeof(ResolverOnlyCase) ? "incidents" : null;

        public string? ResolveEntityLogicalName(Type type) => type == typeof(ResolverOnlyCase) ? "incident" : null;
    }

    [Fact]
    public async Task Mappings_OfTheirOwn_ReadTheModelsByTheirResolver_WithoutRegisteringIt()
    {
        var options = new SchemaValidationOptions { Mappings = new DataverseMappings(new ResolverOnlyResolver()) };

        var report = await Environment().ValidateAsync(options, typeof(ResolverOnlyCase));

        var finding = Single(report, SchemaCodes.ColumnNotFound);
        Assert.Equal(nameof(ResolverOnlyCase.Summary), finding.Property?.Name);
        Assert.Contains("'sumary'", finding.Message);
        Assert.False(DataverseTypeMapping.Mappings.IsMapped(typeof(ResolverOnlyCase)));
    }

    [Fact]
    public void FindModels_WithMappings_FindsTheModelsTheyMap()
    {
        var mappings = new DataverseMappings(new ResolverOnlyResolver());

        Assert.Contains(typeof(ResolverOnlyCase), DataverseSchemaValidator.FindModels(typeof(ValidatorTests).Assembly, mappings));
        Assert.DoesNotContain(typeof(ResolverOnlyCase), DataverseSchemaValidator.FindModels(typeof(ValidatorTests).Assembly));
    }

    [Fact]
    public void Options_Mappings_DefaultToTheProcessWideMappings_AndRefuseNull()
    {
        var options = new SchemaValidationOptions();

        Assert.Same(DataverseTypeMapping.Mappings, options.Mappings);
        Assert.Throws<ArgumentNullException>(() => options.Mappings = null!);
    }

    // ───────── Tables ─────────

    [DataverseEntity("incidnet", "incidnets")]
    public class MisspelledTable
    {
        public string? Title { get; set; }
    }

    [EntitySet("incidnets")]
    public class MisspelledEntitySet
    {
        public string? Title { get; set; }
    }

    [DataverseEntity("incident", "incident")]
    public class WrongEntitySet
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }
    }

    [EntitySet("incidents")]
    public class EntitySetOnly
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }
    }

    [Fact]
    public async Task TableNotFound_SuggestsTheClosestTable()
    {
        var finding = Single(await Environment().ValidateAsync(typeof(MisspelledTable)), SchemaCodes.TableNotFound);

        Assert.Equal("Table 'incidnet' does not exist.", finding.Message);
        Assert.Equal("Did you mean 'incident'?", finding.Suggestion);
        Assert.Equal("MisspelledTable: DVS001 Table 'incidnet' does not exist. Did you mean 'incident'?", finding.ToString());
    }

    [Fact]
    public async Task TableNotFound_ByEntitySet_SuggestsTheClosestEntitySet()
    {
        var finding = Single(await Environment().ValidateAsync(typeof(MisspelledEntitySet)), SchemaCodes.TableNotFound);

        Assert.Equal("No table has the entity set 'incidnets'.", finding.Message);
        Assert.Equal("Did you mean 'incidents'?", finding.Suggestion);
        Assert.Equal(SchemaSeverity.Error, finding.Severity);
    }

    [DataverseEntity("Incident", "incident")]
    public class LogicalNameInAnotherCase
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("nosuchcolumn")]
        public string? Missing { get; set; }
    }

    // The metadata lookup may find the table whatever the case of the name, but the client sends the name as the model
    // writes it (#228). The table is still checked: its entity set and its columns.
    [Fact]
    public async Task ALogicalNameInAnotherCase_IsReported_WithTheTablesName()
    {
        var environment = Environment();
        environment.MatchesNamesIgnoringCase = true;

        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(LogicalNameInAnotherCase));

        var finding = Single(report, SchemaCodes.LogicalNameCaseMismatch);
        Assert.Equal(SchemaSeverity.Error, finding.Severity);
        Assert.Null(finding.Property);
        Assert.Equal("The table's logical name is 'incident', not 'Incident': names are compared with their case.", finding.Message);
        Assert.Equal((SchemaFixKind.SetLogicalName, "incident"), (finding.Fix!.Kind, finding.Fix.LogicalName));

        Assert.Equal("The entity set of 'incident' is 'incidents', not 'incident'.", Single(report, SchemaCodes.EntitySetMismatch).Message);
        Single(report, SchemaCodes.ColumnNotFound, nameof(LogicalNameInAnotherCase.Missing));
    }

    // An environment that compares names with their case does not find the table at all.
    [Fact]
    public async Task ALogicalNameInAnotherCase_IsNotFound_WhereNamesAreMatchedWithTheirCase()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(LogicalNameInAnotherCase));

        var finding = Assert.Single(report.Findings);
        Assert.Equal((SchemaCodes.TableNotFound, "Table 'Incident' does not exist.", "Did you mean 'incident'?"), (finding.Code, finding.Message, finding.Suggestion));
    }

    [Fact]
    public async Task EntitySetMismatch_IsFixable()
    {
        var finding = Single(await Environment().ValidateAsync(typeof(WrongEntitySet)), SchemaCodes.EntitySetMismatch);

        Assert.Null(finding.Property);
        Assert.Equal(SchemaFixKind.SetEntitySet, finding.Fix!.Kind);
        Assert.Equal("incidents", finding.Fix.EntitySet);
    }

    [Fact]
    public async Task AModelWithOnlyAnEntitySet_IsResolvedToItsTable()
        => None(await Environment().ValidateAsync(typeof(EntitySetOnly)));

    public class BadLookupType
    {
        [DataverseLookup("primarycontactid", "contacts")]
        public string? PrimaryContactId { get; set; }
    }

    public class NotAModel
    {
        public string? Title { get; set; }
    }

    [Fact]
    public async Task InvalidMapping_IsReported()
    {
        var report = await Environment().ValidateAsync(typeof(BadLookupType), typeof(NotAModel));

        Assert.Equal(2, report.Findings.Count);
        Assert.All(report.Findings, f => Assert.Equal((SchemaCodes.InvalidMapping, SchemaSeverity.Error), (f.Code, f.Severity)));
        Assert.Contains("requires a Guid", report.Findings.Single(f => f.Model == typeof(BadLookupType)).Message);
        Assert.Contains("is not mapped to a table", report.Findings.Single(f => f.Model == typeof(NotAModel)).Message);
    }

    [DataverseEntity("incident", "incidents")]
    public class TwoPropertiesWithOneName
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("title")]
        public string? Subject { get; set; }

        [JsonPropertyName("nosuchcolumn")]
        public string? Missing { get; set; }
    }

    // The client cannot read or write such a model (#224), so it is reported once, against the model, and its
    // properties are not checked: the live $select check used to keep the first of the two and pass.
    [Fact]
    public async Task TwoPropertiesWithOneName_AreReportedOnce_AgainstTheModel()
    {
        var environment = Environment();

        var finding = Assert.Single((await environment.ValidateAsync(typeof(TwoPropertiesWithOneName))).Findings);

        Assert.Equal((SchemaCodes.InvalidMapping, SchemaSeverity.Error), (finding.Code, finding.Severity));
        Assert.Equal(typeof(TwoPropertiesWithOneName), finding.Model);
        Assert.Null(finding.Property);
        Assert.Equal("TwoPropertiesWithOneName.Title and TwoPropertiesWithOneName.Subject are both mapped to 'title'. " +
            "A name can be mapped by one property: remove one of them, or exclude it with [JsonIgnore].", finding.Message);
    }

    [DataverseEntity("incident", "incidents")]
    public class RejectedAttributeArgument
    {
        [DataverseLookup(" ", "contacts")]
        public Guid? PrimaryContactId { get; set; }
    }

    [Fact]
    public async Task AModelThatCannotBeRead_IsReported_AndTheOthersAreStillChecked()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(RejectedAttributeArgument), typeof(ColumnMistakes));

        var finding = Single(report, SchemaCodes.InvalidMapping);
        Assert.Equal(typeof(RejectedAttributeArgument), finding.Model);
        Assert.StartsWith("RejectedAttributeArgument cannot be read (ArgumentException):", finding.Message);
        Assert.Contains(report.Findings, f => f.Model == typeof(ColumnMistakes));
    }

    // ───────── Columns ─────────

    [DataverseEntity("incident", "incidents")]
    public class ColumnMistakes
    {
        [JsonPropertyName("titel")]
        public string? Title { get; set; }

        [JsonPropertyName("Description")]
        public string? Description { get; set; }

        [JsonPropertyName("nothinglikeit")]
        public string? Other { get; set; }
    }

    [Fact]
    public async Task ColumnNotFound_SuggestsTheClosestColumn()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(ColumnMistakes));

        var finding = Single(report, SchemaCodes.ColumnNotFound, nameof(ColumnMistakes.Title));
        Assert.Equal("Column 'titel' does not exist on incident.", finding.Message);
        Assert.Equal("Did you mean 'title'?", finding.Suggestion);
        Assert.Equal("Did you mean 'description'?", Single(report, SchemaCodes.ColumnNotFound, nameof(ColumnMistakes.Description)).Suggestion);
        Assert.Null(Single(report, SchemaCodes.ColumnNotFound, nameof(ColumnMistakes.Other)).Suggestion);
    }

    [DataverseEntity("incident", "incidents")]
    public class TypeMistakes
    {
        [JsonPropertyName("duedate")]
        public DateTime? DueDate { get; set; }

        [JsonPropertyName("followupby")]
        public DateOnly? FollowUpBy { get; set; }

        [JsonPropertyName("revenue")]
        public int? Revenue { get; set; }

        [JsonPropertyName("discount")]
        public double? Discount { get; set; }

        [JsonPropertyName("quantity")]
        public string? Quantity { get; set; }

        [JsonPropertyName("isescalated")]
        public int? IsEscalated { get; set; }

        [JsonPropertyName("requestedroles")]
        public List<string>? RequestedRoles { get; set; }

        [JsonPropertyName("title")]
        [JsonConverter(typeof(JsonStringEnumConverter))]
        public Priority? ConvertedTitle { get; set; }
    }

    [Fact]
    public async Task TypeMismatches_AreReported_WithTheTypeToUse()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(TypeMistakes));

        var dateOnly = Single(report, SchemaCodes.IncompatibleType, nameof(TypeMistakes.DueDate));
        Assert.Contains("date-only", dateOnly.Message);
        Assert.Equal("Use DateOnly?.", dateOnly.Suggestion);
        Assert.Equal("Use DateTime?.", Single(report, SchemaCodes.IncompatibleType, nameof(TypeMistakes.FollowUpBy)).Suggestion);
        Assert.Equal("Use decimal?.", Single(report, SchemaCodes.IncompatibleType, nameof(TypeMistakes.Revenue)).Suggestion);
        Assert.Equal("Use int?.", Single(report, SchemaCodes.IncompatibleType, nameof(TypeMistakes.Quantity)).Suggestion);
        Assert.Equal("Use bool?.", Single(report, SchemaCodes.IncompatibleType, nameof(TypeMistakes.IsEscalated)).Suggestion);
        Assert.Equal("Use List<int>? or a list of an enum.", Single(report, SchemaCodes.IncompatibleType, nameof(TypeMistakes.RequestedRoles)).Suggestion);

        var lossy = Single(report, SchemaCodes.LossyType, nameof(TypeMistakes.Discount));
        Assert.Equal(SchemaSeverity.Warning, lossy.Severity);

        // A property with its own converter is not type-checked.
        Assert.DoesNotContain(report.Findings, f => f.Property?.Name == nameof(TypeMistakes.ConvertedTitle));
    }

    [JsonConverter(typeof(CaseIdConverter))]
    public readonly record struct CaseId(Guid Value);

    public sealed class CaseIdConverter : JsonConverter<CaseId>
    {
        public override CaseId Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options)
            => new(reader.GetGuid());

        public override void Write(System.Text.Json.Utf8JsonWriter writer, CaseId value, System.Text.Json.JsonSerializerOptions options)
            => writer.WriteStringValue(value.Value);
    }

    [DataverseEntity("incident", "incidents")]
    public class ConvertedTypes
    {
        [DataverseReadOnly(DataverseOperation.Update)]
        [JsonPropertyName("incidentid")]
        public CaseId? Id { get; set; }

        [JsonPropertyName("title")]
        public System.Text.Json.JsonElement? Title { get; set; }

        [JsonPropertyName("quantity")]
        public object? Quantity { get; set; }
    }

    [Fact]
    public async Task ATypeWithItsOwnConverter_OrThatHoldsAnyJson_IsNotTypeChecked()
        => None(await Environment().ValidateAsync(typeof(ConvertedTypes)));

    [DataverseEntity("incident", "incidents")]
    public class LookupAsColumnSelected
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("new_regionid")]
        public Guid? RegionId { get; set; }
    }

    [Fact]
    public async Task ALookupMappedAsAColumn_IsReportedOnce_AndLeftOutOfTheSelectCheck()
    {
        var environment = Environment();
        environment["incident"].RejectedInSelect.Add("new_regionid");

        var report = await environment.ValidateAsync(typeof(LookupAsColumnSelected));

        Assert.Equal(SchemaCodes.LookupMappedAsColumn, Assert.Single(report.Findings).Code);
        var retrieve = Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal));
        Assert.Equal("title", retrieve.GetQueryOption("$select"));
    }

    [DataverseEntity("incident", "incidents")]
    public class Companions
    {
        [JsonPropertyName("createdbyname")]
        public string? CreatedByName { get; set; }

        [JsonPropertyName("prioritycodename")]
        public string? PriorityName { get; set; }

        [JsonPropertyName("customeridtype")]
        public string? CustomerTable { get; set; }
    }

    [Fact]
    public async Task CompanionColumns_PointAtTheAnnotation()
    {
        var environment = Environment();
        var report = await environment.ValidateAsync(typeof(Companions));

        Assert.Equal("Read '_createdby_value@OData.Community.Display.V1.FormattedValue' instead.",
            Single(report, SchemaCodes.CompanionColumn, nameof(Companions.CreatedByName)).Suggestion);
        Assert.Equal("Read 'prioritycode@OData.Community.Display.V1.FormattedValue' instead.",
            Single(report, SchemaCodes.CompanionColumn, nameof(Companions.PriorityName)).Suggestion);
        Assert.Contains("DataverseReference", Single(report, SchemaCodes.CompanionColumn, nameof(Companions.CustomerTable)).Suggestion);

        // Already reported, so the live $select check leaves them out.
        Assert.DoesNotContain(environment.Transport.Requests, r => r.GetQueryOption("$select")?.Contains("name", StringComparison.Ordinal) == true);
    }

    // ───────── Choices ─────────

    [DataverseEntity("incident", "incidents")]
    public class ExtraEnumMember
    {
        [JsonPropertyName("prioritycode")]
        public PriorityWithExtra? Priority { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class MissingEnumMember
    {
        [JsonPropertyName("prioritycode")]
        public PriorityMissingOne Priority { get; set; }
    }

    [Fact]
    public async Task EnumMembers_AreComparedWithTheOptions()
    {
        var report = await Environment().ValidateAsync(typeof(ExtraEnumMember), typeof(MissingEnumMember));

        Assert.Equal("PriorityWithExtra has members that are not options of 'prioritycode': Urgent = 9.",
            Single(report, SchemaCodes.EnumValueNotAnOption).Message);
        var info = Single(report, SchemaCodes.OptionWithoutEnumMember);
        Assert.Equal(SchemaSeverity.Info, info.Severity);
        Assert.Equal("1 option of 'prioritycode' has no PriorityMissingOne member: 3.", info.Message);
    }

    [Fact]
    public async Task EnumCheck_CanBeTurnedOff()
    {
        var environment = Environment();

        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckChoiceEnums = false }, typeof(ExtraEnumMember));

        None(report);
        Assert.DoesNotContain(environment.Transport.Requests, r => r.Path.EndsWith("PicklistAttributeMetadata", StringComparison.Ordinal));
    }

    // ───────── Lookups ─────────

    [DataverseEntity("incident", "incidents")]
    public class LookupMistakes
    {
        [DataverseLookup("primarycontact", "contacts")]
        public Guid? Missing { get; set; }

        [DataverseLookup("title", "contacts")]
        public Guid? NotALookup { get; set; }

        [DataverseLookup("new_regionid", "new_regions")]
        public Guid? DefaultNavigation { get; set; }

        [DataverseLookup("primarycontactid", "contact")]
        public Guid? WrongSet { get; set; }

        [DataverseLookup("customerid", "accounts", NavigationProperty = "customerid_account")]
        public Guid? CustomerAsAccount { get; set; }

        [JsonPropertyName("_titel_value")]
        public Guid? ValueOfMissing { get; set; }
    }

    [Fact]
    public async Task LookupMistakes_AreReported_AndTheMechanicalOnesFixable()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(LookupMistakes));

        Assert.Equal("Did you mean 'primarycontactid'?", Single(report, SchemaCodes.LookupNotFound, nameof(LookupMistakes.Missing)).Suggestion);
        Assert.Equal("'title' is a String column, not a lookup.", Single(report, SchemaCodes.LookupNotFound, nameof(LookupMistakes.NotALookup)).Message);
        Single(report, SchemaCodes.LookupNotFound, nameof(LookupMistakes.ValueOfMissing));

        var navigation = Single(report, SchemaCodes.LookupNavigationPropertyMismatch, nameof(LookupMistakes.DefaultNavigation));
        Assert.Equal((SchemaFixKind.SetLookupNavigationProperty, "new_RegionId"), (navigation.Fix!.Kind, navigation.Fix.NavigationProperty));

        var set = Single(report, SchemaCodes.LookupTargetEntitySetMismatch, nameof(LookupMistakes.WrongSet));
        Assert.Equal((SchemaFixKind.SetLookupTargetEntitySet, "contacts"), (set.Fix!.Kind, set.Fix.EntitySet));

        var polymorphic = Single(report, SchemaCodes.PolymorphicColumnMappedAsSingleTable, nameof(LookupMistakes.CustomerAsAccount));
        Assert.Equal(SchemaSeverity.Warning, polymorphic.Severity);
        Assert.Null(polymorphic.Fix);
        Assert.DoesNotContain(report.Findings, f => f.Property?.Name == nameof(LookupMistakes.CustomerAsAccount) && f.Code != SchemaCodes.PolymorphicColumnMappedAsSingleTable);
    }

    [DataverseEntity("incident", "incidents")]
    public class PolymorphicMistakes
    {
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "accounts", "customerid_account")]
        public DataverseReference? MissingContact { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class PolymorphicWrongTargets
    {
        [DataverseLookup("customerid")]
        [DataverseLookupTarget("account", "account", "customerid")]
        [DataverseLookupTarget("contact", "contacts", "customerid_contact")]
        [DataverseLookupTarget("lead", "leads", "customerid_lead")]
        public DataverseReference? WrongTargets { get; set; }
    }

    [Fact]
    public async Task PolymorphicLookupMistakes_AreReported()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(PolymorphicMistakes), typeof(PolymorphicWrongTargets));

        var missing = Single(report, SchemaCodes.MissingLookupTarget, nameof(PolymorphicMistakes.MissingContact));
        Assert.Equal("'customerid' can also point at contact; a retrieved record pointing at it cannot be written back.", missing.Message);
        Assert.Equal(SchemaFixKind.AddLookupTargets, missing.Fix!.Kind);
        Assert.Equal([new SchemaLookupTarget("contact", "contacts", "customerid_contact")], missing.Fix.Targets);

        var wrong = Single(report, SchemaCodes.LookupTargetMismatch, nameof(PolymorphicWrongTargets.WrongTargets));
        Assert.Equal("Target account of 'customerid': its entity set is 'accounts', not 'account', and it is written through 'customerid_account', not 'customerid'.", wrong.Message);
        Assert.Equal((SchemaFixKind.SetLookupTarget, "account", "accounts", "customerid_account"),
            (wrong.Fix!.Kind, wrong.Fix.TargetLogicalName, wrong.Fix.EntitySet, wrong.Fix.NavigationProperty));

        Assert.Equal("'customerid' cannot point at lead; it can point at account, contact.",
            Single(report, SchemaCodes.UnknownLookupTarget, nameof(PolymorphicWrongTargets.WrongTargets)).Message);
    }

    [DataverseEntity("incident", "incidents")]
    public class IdsAndDatesAsText
    {
        [DataverseReadOnly(DataverseOperation.Update)]
        [JsonPropertyName("incidentid")]
        public string? Id { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("_ownerid_value")]
        public string? OwnerId { get; set; }

        [JsonPropertyName("followupby")]
        public string? FollowUpBy { get; set; }

        [JsonPropertyName("duedate")]
        public string? DueDate { get; set; }
    }

    // Dataverse sends an ID, a lookup's value and a date as JSON strings, and the client reads each into a string
    // (#227): a mapping that works is not an error or a warning. It is a hint, with the type that holds the value (#241).
    [Fact]
    public async Task AStringOnAnId_ALookupValue_OrADate_IsAHint_ToDeclareTheTypedForm()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(IdsAndDatesAsText));

        Assert.All(report.Findings, f => Assert.Equal((SchemaCodes.StringOnTypedColumn, SchemaSeverity.Info), (f.Code, f.Severity)));
        Assert.Equal(
            [(nameof(IdsAndDatesAsText.Id), "Guid?"), (nameof(IdsAndDatesAsText.OwnerId), "Guid?"), (nameof(IdsAndDatesAsText.FollowUpBy), "DateTime?"), (nameof(IdsAndDatesAsText.DueDate), "DateOnly?")],
            report.Findings.Select(f => (f.Property!.Name, f.Fix!.ClrType)));
        Assert.All(report.Findings, f => Assert.Equal(SchemaFixKind.SetType, f.Fix!.Kind));

        var id = Single(report, SchemaCodes.StringOnTypedColumn, nameof(IdsAndDatesAsText.Id));
        Assert.Equal("'incidentid' is a uniqueidentifier column: string holds its text, Guid? holds its value.", id.Message);
        Assert.Equal("declare it as Guid?", id.Fix!.Description);
        Assert.Equal("'ownerid' is a lookup, read as an ID: string holds its text, Guid? holds its value.",
            Single(report, SchemaCodes.StringOnTypedColumn, nameof(IdsAndDatesAsText.OwnerId)).Message);

        // A hint never fails the run.
        report.ThrowIfAny(SchemaSeverity.Warning);
    }

    [DataverseEntity("incident", "incidents")]
    public class TextOnTextAndConverted
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("requestedroles")]
        public string? Roles { get; set; }

        [JsonPropertyName("followupby")]
        [JsonConverter(typeof(DateTextConverter))]
        public string? FollowUpBy { get; set; }
    }

    public sealed class DateTextConverter : JsonConverter<string>
    {
        public override string? Read(ref System.Text.Json.Utf8JsonReader reader, Type typeToConvert, System.Text.Json.JsonSerializerOptions options) => reader.GetString();

        public override void Write(System.Text.Json.Utf8JsonWriter writer, string value, System.Text.Json.JsonSerializerOptions options) => writer.WriteStringValue(value);
    }

    // Text on a text column, on a multi-select choice, or behind a converter the model chose: nothing to hint at.
    [Fact]
    public async Task AStringOnText_OrWithAConverter_IsNoHint()
        => None(await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(TextOnTextAndConverted)));

    [DataverseEntity("incident", "incidents")]
    public class Regarding
    {
        [DataverseLookup("regardingobjectid")]
        [DataverseLookupTarget("account", "accounts", "regardingobjectid_account")]
        public DataverseReference? RegardingObjectId { get; set; }
    }

    private static readonly string[] Regardable = ["account", "contact", "task", "knowledgearticle", "new_region", "lead", "queue", "team"];

    private static FakeEnvironment RegardingEnvironment(int targets)
    {
        var environment = new FakeEnvironment();
        var incident = environment.Table("incident", "incidents").Column("incidentid", "Uniqueidentifier");
        incident.Lookup("regardingobjectid", "Lookup", [.. Regardable.Take(targets).Select(t => (t, $"regardingobjectid_{t}"))]);
        foreach (var table in Regardable.Take(targets))
            environment.Table(table, table + "s").Column(table + "id", "Uniqueidentifier");
        return environment;
    }

    // One mapping decision is one warning, however many tables the environment lets the lookup point at (#225).
    [Fact]
    public async Task ALookupMissingSeveralTargets_IsOneFinding_ThatNamesThemAndAddsThemAll()
    {
        var options = new SchemaValidationOptions { CheckSelect = false };

        var finding = Assert.Single((await RegardingEnvironment(5).ValidateAsync(options, typeof(Regarding))).Findings);

        Assert.Equal((SchemaCodes.MissingLookupTarget, SchemaSeverity.Warning), (finding.Code, finding.Severity));
        Assert.Equal("'regardingobjectid' can also point at contact, task, knowledgearticle and new_region; " +
            "a retrieved record pointing at one of them cannot be written back.", finding.Message);
        Assert.Equal(
            [
                new SchemaLookupTarget("contact", "contacts", "regardingobjectid_contact"),
                new SchemaLookupTarget("task", "tasks", "regardingobjectid_task"),
                new SchemaLookupTarget("knowledgearticle", "knowledgearticles", "regardingobjectid_knowledgearticle"),
                new SchemaLookupTarget("new_region", "new_regions", "regardingobjectid_new_region")
            ],
            finding.Fix!.Targets);
        Assert.StartsWith("add [DataverseLookupTarget(\"contact\", \"contacts\", \"regardingobjectid_contact\")], [DataverseLookupTarget(\"task\",", finding.Fix.Description);

        // Past five names the message counts the rest; the fix still carries every target.
        var many = Assert.Single((await RegardingEnvironment(8).ValidateAsync(options, typeof(Regarding))).Findings);
        Assert.StartsWith("'regardingobjectid' can also point at contact, task, knowledgearticle, new_region and 3 more;", many.Message);
        Assert.Equal(7, many.Fix!.Targets.Count);
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupsAsColumns
    {
        [JsonPropertyName("primarycontactid")]
        public Guid? PrimaryContactId { get; set; }

        [JsonPropertyName("_primarycontactid_value")]
        public Guid? PrimaryContactValue { get; set; }

        [JsonPropertyName("_new_regionid_value")]
        public Guid? RegionValue { get; set; }

        [JsonPropertyName("_customerid_value")]
        public Guid? CustomerValue { get; set; }

        [JsonPropertyName("primarycontactid@OData.Community.Display.V1.FormattedValue")]
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        public string? PrimaryContactName { get; set; }

        [JsonPropertyName("_createdby_value")]
        public Guid? CreatedByValue { get; set; }

        [JsonPropertyName("_originid_value")]
        public Guid? OriginValue { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupValueMarkedReadOnly
    {
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("_customerid_value")]
        public Guid? CustomerValueReadOnly { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupsUnderTheirOwnNames
    {
        [JsonPropertyName("new_regionid")]
        public Guid? RegionId { get; set; }

        [JsonPropertyName("originid")]
        public Guid? OriginId { get; set; }

        [JsonPropertyName("createdby")]
        public Guid? CreatedBy { get; set; }

        [JsonPropertyName("primarycontactid")]
        public string? PrimaryContactId { get; set; }

        [JsonPropertyName("customerid")]
        public Guid? CustomerId { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupUnderItsOwnName_MarkedReadOnly
    {
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("originid")]
        public Guid? OriginId { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class LookupsUnderTheirOwnNames_Fixed
    {
        [DataverseLookup("new_regionid", "new_regions", NavigationProperty = "new_RegionId")]
        public Guid? RegionId { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [DataverseLookup("originid", "incidents")]
        public Guid? OriginId { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [DataverseLookup("createdby", "systemusers")]
        public Guid? CreatedBy { get; set; }
    }

    // The fix is the mapping DVS028 gives, navigation property included: following the old suggestion gave DVS021 on
    // the next run (#229).
    [Fact]
    public async Task ALookupMappedAsAColumn_CarriesTheFixThatMapsIt_AndTheFixedModelHasNoFindings()
    {
        var options = new SchemaValidationOptions { CheckSelect = false };
        var report = await Environment().ValidateAsync(options, typeof(LookupsUnderTheirOwnNames), typeof(LookupUnderItsOwnName_MarkedReadOnly));
        SchemaFinding Of(string property)
            => Assert.Single(report.Findings, f => f.Code == SchemaCodes.LookupMappedAsColumn && f.Model == typeof(LookupsUnderTheirOwnNames) && f.Property?.Name == property);

        var region = Of(nameof(LookupsUnderTheirOwnNames.RegionId));
        Assert.Null(region.Suggestion);
        Assert.Equal((SchemaFixKind.MapAsLookup, "new_regionid", "new_regions", "new_RegionId", DataverseOperation.None),
            (region.Fix!.Kind, region.Fix.LookupLogicalName, region.Fix.EntitySet, region.Fix.NavigationProperty, region.Fix.ReadOnlyFor));
        Assert.Equal("map it with [DataverseLookup(\"new_regionid\", \"new_regions\", NavigationProperty = \"new_RegionId\")]", region.Fix.Description);

        // A lookup that an operation cannot write is kept out of it, unless the property is marked already.
        Assert.Equal(DataverseOperation.Update, Of(nameof(LookupsUnderTheirOwnNames.OriginId)).Fix!.ReadOnlyFor);
        Assert.Equal(DataverseOperation.CreateAndUpdate, Of(nameof(LookupsUnderTheirOwnNames.CreatedBy)).Fix!.ReadOnlyFor);
        Assert.Equal(DataverseOperation.None,
            Assert.Single(report.Findings, f => f.Model == typeof(LookupUnderItsOwnName_MarkedReadOnly)).Fix!.ReadOnlyFor);

        // [DataverseLookup] with an entity set maps a Guid, so on another type the mapping is advice.
        var text = Of(nameof(LookupsUnderTheirOwnNames.PrimaryContactId));
        Assert.Null(text.Fix);
        Assert.Equal("Declare it as Guid? and map it with [DataverseLookup(\"primarycontactid\", \"contacts\")].", text.Suggestion);

        // A lookup to several tables needs a decision: which tables to map.
        var customer = Of(nameof(LookupsUnderTheirOwnNames.CustomerId));
        Assert.Null(customer.Fix);
        Assert.Equal("Map it as a DataverseReference with [DataverseLookup(\"customerid\")] and a [DataverseLookupTarget] for each of account, contact.", customer.Suggestion);

        None(await Environment().ValidateAsync(options, typeof(LookupsUnderTheirOwnNames_Fixed)));
    }

    [Fact]
    public async Task LookupsMappedAsColumns_AreReported()
    {
        var report = await Environment().ValidateAsync(
            new SchemaValidationOptions { CheckSelect = false }, typeof(LookupsAsColumns), typeof(LookupValueMarkedReadOnly));

        var asColumn = Single(report, SchemaCodes.LookupMappedAsColumn, nameof(LookupsAsColumns.PrimaryContactId));
        Assert.Null(asColumn.Suggestion);
        Assert.Equal("map it with [DataverseLookup(\"primarycontactid\", \"contacts\")]", asColumn.Fix!.Description);
        Assert.Equal("Use '_primarycontactid_value@OData.Community.Display.V1.FormattedValue'.",
            Single(report, SchemaCodes.LookupMappedAsColumn, nameof(LookupsAsColumns.PrimaryContactName)).Suggestion);

        // Read-only by its value name: a hint, with the fix that maps it so it can be written.
        var hint = Single(report, SchemaCodes.LookupReadByValueName, nameof(LookupsAsColumns.PrimaryContactValue));
        Assert.Equal(SchemaSeverity.Info, hint.Severity);
        var contact = hint.Fix!;
        Assert.Equal((SchemaFixKind.MapAsLookup, "primarycontactid", "contacts", "primarycontactid"),
            (contact.Kind, contact.LookupLogicalName, contact.EntitySet, contact.NavigationProperty));
        Assert.Equal("map it with [DataverseLookup(\"new_regionid\", \"new_regions\", NavigationProperty = \"new_RegionId\")]",
            Single(report, SchemaCodes.LookupReadByValueName, nameof(LookupsAsColumns.RegionValue)).Fix!.Description);

        // A lookup Dataverse sets itself is read by its value name on purpose: no hint.
        Assert.DoesNotContain(report.Findings, f => f.Property?.Name == nameof(LookupsAsColumns.CreatedByValue));

        // A lookup that can only be set on create is mapped and kept out of updates by the one fix.
        var origin = Single(report, SchemaCodes.LookupReadByValueName, nameof(LookupsAsColumns.OriginValue)).Fix!;
        Assert.Equal((SchemaFixKind.MapAsLookup, DataverseOperation.Update), (origin.Kind, origin.ReadOnlyFor));
        Assert.Equal("map it with [DataverseLookup(\"originid\", \"incidents\")] and [DataverseReadOnly(DataverseOperation.Update)]", origin.Description);
        Assert.Equal(DataverseOperation.None, contact.ReadOnlyFor);

        // A polymorphic lookup has no single bind to switch to.
        var customer = Single(report, SchemaCodes.LookupReadByValueName, nameof(LookupsAsColumns.CustomerValue));
        Assert.Null(customer.Fix);
        Assert.Equal("Map it as a DataverseReference with [DataverseLookup(\"customerid\")] and a [DataverseLookupTarget] per table.", customer.Suggestion);
        Assert.DoesNotContain(report.Findings, f => f.Model == typeof(LookupValueMarkedReadOnly));
    }

    // ───────── Navigation properties ─────────

    [DataverseEntity("incident", "incidents")]
    public class NavigationMistakes
    {
        [JsonPropertyName("incident_tasks")]
        public List<TaskActivity>? Tasks { get; set; }

        [JsonPropertyName("primarycontact")]
        public Person? PrimaryContact { get; set; }

        [JsonPropertyName("customerid_contact")]
        public Company? CustomerAsCompany { get; set; }

        [JsonPropertyName("parentaccount@odata.bind")]
        public string? ParentBind { get; set; }

        [JsonPropertyName("customerid_account@odata.bind")]
        public string? CustomerBind { get; set; }
    }

    [Fact]
    public async Task NavigationMistakes_AreReported()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(NavigationMistakes));

        Assert.Equal("Did you mean 'Incident_Tasks'?", Single(report, SchemaCodes.CollectionNavigationNotFound, nameof(NavigationMistakes.Tasks)).Suggestion);
        Assert.Equal("Did you mean 'primarycontactid'?", Single(report, SchemaCodes.NavigationNotFound, nameof(NavigationMistakes.PrimaryContact)).Suggestion);
        Assert.Equal("'customerid_contact' leads to contact, but Company maps account.",
            Single(report, SchemaCodes.RelatedTypeMismatch, nameof(NavigationMistakes.CustomerAsCompany)).Message);
        Single(report, SchemaCodes.NavigationNotFound, nameof(NavigationMistakes.ParentBind));
        Assert.DoesNotContain(report.Findings, f => f.Property?.Name == nameof(NavigationMistakes.CustomerBind));
    }

    [DataverseEntity("incident", "incidents")]
    public class RelatedCannotBeRead
    {
        [JsonPropertyName("customerid_contact")]
        public RejectedAttributeArgument? Customer { get; set; }
    }

    [Fact]
    public async Task ARelatedModelThatCannotBeRead_DoesNotStopTheModelsThatLeadToIt()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(RelatedCannotBeRead), typeof(RejectedAttributeArgument));

        // The related model is reported once, as itself.
        Assert.Equal(typeof(RejectedAttributeArgument), Single(report, SchemaCodes.InvalidMapping).Model);
        Assert.DoesNotContain(report.Findings, f => f.Model == typeof(RelatedCannotBeRead));
    }

    // ───────── Writes ─────────

    [DataverseEntity("incident", "incidents")]
    public class UnmarkedSystemColumns
    {
        [JsonPropertyName("incidentid")]
        public Guid? IncidentId { get; set; }

        [JsonPropertyName("ticketnumber")]
        public string? TicketNumber { get; set; }

        [JsonPropertyName("createdon")]
        public DateTime? CreatedOn { get; set; }

        [DataverseReadOnly(DataverseOperation.Update)]
        [JsonPropertyName("versionnumber")]
        public long? VersionNumber { get; set; }

        [DataverseLookup("createdby", "systemusers")]
        public Guid? CreatedBy { get; set; }

        [JsonPropertyName("createdon@OData.Community.Display.V1.FormattedValue")]
        public string? CreatedOnText { get; set; }

        [JsonPropertyName("@odata.etag")]
        public string? ETag { get; set; }
    }

    public enum CaseCategory
    {
        Billing = 100000000,
        Shipping = 100000001,
        Retired = 100000009
    }

    [DataverseEntity("incident", "incidents")]
    public class MultiSelectCase
    {
        [JsonPropertyName("categories")]
        public List<CaseCategory>? Categories { get; set; }

        [JsonPropertyName("tags")]
        public int[]? Tags { get; set; }
    }

    [Fact]
    public async Task AMultiSelectColumn_MapsAsAList_AndItsEnumMembersAreChecked()
    {
        var environment = Environment();
        environment["incident"].MultiSelect("categories", 100000000, 100000001).MultiSelect("tags", 1, 2);

        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(MultiSelectCase));

        var finding = Assert.Single(report.Findings);
        Assert.Equal((SchemaCodes.EnumValueNotAnOption, nameof(MultiSelectCase.Categories)), (finding.Code, finding.Property!.Name));
        Assert.Contains("Retired = 100000009", finding.Message, StringComparison.Ordinal);
    }

    public enum CasePriority
    {
        High = 1
    }

    public enum CaseState
    {
        Active = 0
    }

    [DataverseEntity("incident", "incidents")]
    public class NonNullableValues
    {
        // A column that can be empty: reading a record where it is empty fails. A bool, number or choice that SetFrom
        // sends is also written as false or 0 when it is not set.
        [JsonPropertyName("isescalated")]
        public bool IsEscalated { get; set; }

        [JsonPropertyName("quantity")]
        public int Quantity { get; set; }

        [JsonPropertyName("prioritycode")]
        public CasePriority Priority { get; set; }

        // Never sent, so only the read is reported.
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("score")]
        public double Score { get; set; }

        // SetFrom leaves an unset date or Guid out, so only the read is reported.
        [JsonPropertyName("followupby")]
        public DateTime FollowUpBy { get; set; }

        [JsonPropertyName("duedate")]
        public DateOnly DueDate { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid PrimaryContactId { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("_createdby_value")]
        public Guid CreatedBy { get; set; }

        // A JsonElement holds a JSON null, but the client fails the read of one into a non-nullable property all the same.
        [JsonPropertyName("title")]
        public System.Text.Json.JsonElement Title { get; set; }

        // Not reported: nullable, a column that is never empty, or a property with its own converter.
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("createdon")]
        public DateTime CreatedOn { get; set; }

        [JsonPropertyName("discount")]
        public decimal? Discount { get; set; }

        [JsonPropertyName("statecode")]
        public CaseState State { get; set; }

        [JsonPropertyName("incidentid")]
        [DataverseReadOnly(DataverseOperation.Update)]
        public Guid IncidentId { get; set; }

        [JsonPropertyName("revenue")]
        public decimal Revenue { get; set; }

        [JsonPropertyName("description")]
        [JsonConverter(typeof(CaseIdConverter))]
        public CaseId Description { get; set; }
    }

    [Fact]
    public async Task ANonNullableValueType_OnAColumnThatCanBeEmpty_IsReported()
    {
        var environment = Environment();
        environment["incident"].Required("revenue").Required("quantity", "Recommended");

        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(NonNullableValues));

        var escalated = Single(report, SchemaCodes.NotNullable, nameof(NonNullableValues.IsEscalated));
        Assert.Equal(SchemaSeverity.Error, escalated.Severity);
        Assert.Equal("'isescalated' can be empty, but bool cannot: reading a record where it is empty fails. When the property is not set, SetFrom also writes false over the column's value.", escalated.Message);
        Assert.Equal("Declare it as bool?.", escalated.Suggestion);
        Assert.Contains("writes 0", Single(report, SchemaCodes.NotNullable, nameof(NonNullableValues.Quantity)).Message);
        Assert.Contains("CasePriority cannot", Single(report, SchemaCodes.NotNullable, nameof(NonNullableValues.Priority)).Message);

        // Only the read fails: the property is never sent, or SetFrom leaves its default out.
        Assert.Equal("'score' can be empty, but double cannot: reading a record where it is empty fails.",
            Single(report, SchemaCodes.NotNullable, nameof(NonNullableValues.Score)).Message);
        Assert.Equal("'followupby' can be empty, but DateTime cannot: reading a record where it is empty fails.",
            Single(report, SchemaCodes.NotNullable, nameof(NonNullableValues.FollowUpBy)).Message);
        Assert.Equal("Declare it as Guid?.", Single(report, SchemaCodes.NotNullable, nameof(NonNullableValues.PrimaryContactId)).Suggestion);

        Assert.Equal(
            [
                nameof(NonNullableValues.IsEscalated), nameof(NonNullableValues.Quantity), nameof(NonNullableValues.Priority), nameof(NonNullableValues.Score),
                nameof(NonNullableValues.FollowUpBy), nameof(NonNullableValues.DueDate), nameof(NonNullableValues.PrimaryContactId), nameof(NonNullableValues.CreatedBy),
                nameof(NonNullableValues.Title)
            ],
            report.Findings.Where(f => f.Code == SchemaCodes.NotNullable).Select(f => f.Property!.Name));
        Assert.All(report.AtLeast(SchemaSeverity.Warning), f => Assert.Equal(SchemaCodes.NotNullable, f.Code));
    }

    [Fact]
    public async Task ColumnsDataverseIgnores_AreReported_WithTheMarkerToAdd()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(UnmarkedSystemColumns));

        Assert.Equal(DataverseOperation.Update, Single(report, SchemaCodes.SentOnUpdate, nameof(UnmarkedSystemColumns.IncidentId)).Fix!.ReadOnlyFor);
        Assert.Equal(DataverseOperation.Update, Single(report, SchemaCodes.SentOnUpdate, nameof(UnmarkedSystemColumns.TicketNumber)).Fix!.ReadOnlyFor);
        Assert.Equal(DataverseOperation.CreateAndUpdate, Single(report, SchemaCodes.NotWritable, nameof(UnmarkedSystemColumns.CreatedOn)).Fix!.ReadOnlyFor);
        Assert.Contains("on create", Single(report, SchemaCodes.NotWritable, nameof(UnmarkedSystemColumns.VersionNumber)).Message);
        Assert.Equal(DataverseOperation.CreateAndUpdate, Single(report, SchemaCodes.NotWritable, nameof(UnmarkedSystemColumns.CreatedBy)).Fix!.ReadOnlyFor);

        // Annotations are never written, so there is nothing to mark.
        Assert.DoesNotContain(report.Findings, f => f.Property?.Name is nameof(UnmarkedSystemColumns.CreatedOnText) or nameof(UnmarkedSystemColumns.ETag));
    }

    [DataverseEntity("incident", "incidents")]
    public class States
    {
        [JsonPropertyName("statecode")]
        public int StateCode { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class StatesReadOnly
    {
        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("statecode")]
        public int StateCode { get; set; }
    }

    // Dataverse ignores a column that cannot be set on create when a create sends it (checked 2026-12-03,
    // CreateOnlyColumnContractTests). No marker leaves it out of creates only, so the hint has no fix.
    [Fact]
    public async Task AColumnThatCannotBeSetOnCreate_SentOnCreate_IsAHintWithoutAFix()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(States), typeof(StatesReadOnly));

        var finding = Assert.Single(report.Findings);
        Assert.Equal((SchemaCodes.NotSetOnCreate, SchemaSeverity.Info, typeof(States)), (finding.Code, finding.Severity, finding.Model));
        Assert.Equal("'statecode' cannot be set on create, but SetFrom sends it on create, where Dataverse ignores it without an error.", finding.Message);
        Assert.Equal("To create a record with another value, update it after the create.", finding.Suggestion);
        Assert.Null(finding.Fix);
    }

    // ───────── The live $select check ─────────

    [DataverseEntity("incident", "incidents")]
    public class Selected
    {
        [JsonPropertyName("title")]
        public string? Title { get; set; }

        [JsonPropertyName("quantity")]
        public int? Quantity { get; set; }

        [JsonPropertyName("score")]
        public double? Score { get; set; }

        [DataverseLookup("primarycontactid", "contacts")]
        public Guid? PrimaryContactId { get; set; }

        [DataverseReadOnly(DataverseOperation.CreateAndUpdate)]
        [JsonPropertyName("title@OData.Community.Display.V1.FormattedValue")]
        public string? TitleText { get; set; }
    }

    [Fact]
    public async Task SelectCheck_SelectsEveryMappedColumn_ForARandomId()
    {
        var environment = Environment();

        None(await environment.ValidateAsync(typeof(Selected)));

        var retrieve = Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal));
        Assert.Equal("title,quantity,score,_primarycontactid_value", retrieve.GetQueryOption("$select"));
    }

    [Fact]
    public async Task SelectCheck_ReportsEachColumnDataverseRejects()
    {
        var environment = Environment();
        environment["incident"].RejectedInSelect.UnionWith(["quantity", "score"]);

        var report = await environment.ValidateAsync(typeof(Selected));

        Assert.Equal("Dataverse rejects 'quantity' in a $select: Could not find a property named 'quantity' on type 'Microsoft.Dynamics.CRM.incident'.",
            Single(report, SchemaCodes.RejectedBySelect, nameof(Selected.Quantity)).Message);
        Single(report, SchemaCodes.RejectedBySelect, nameof(Selected.Score));
        Assert.Equal(3, environment.Transport.Requests.Count(r => r.Path.StartsWith("incidents(", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SelectCheck_NarrowsDownARejectionThatNamesNoColumn()
    {
        var environment = Environment();
        environment.RetrieveOverride = r => throw (r.GetQueryOption("$select")?.Split(',').Contains("score") == true
            ? FakeEnvironment.Error(HttpStatusCode.BadRequest, "Term 'score' is not valid in a $select or $expand expression.")
            : FakeEnvironment.Error(HttpStatusCode.NotFound, "Does Not Exist"));

        var report = await environment.ValidateAsync(typeof(Selected));

        Assert.Equal(nameof(Selected.Score), Single(report, SchemaCodes.RejectedBySelect).Property!.Name);

        // The retrieve itself is proved once, without a $select, before a column is blamed.
        Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal) && r.GetQueryOption("$select") is null);
    }

    // A 400 that names no column, for every column: the retrieve is proved once, the list is halved down to single
    // columns, and each of them is reported.
    [Fact]
    public async Task SelectCheck_ReportsEveryColumn_WhenEachIsRejectedWithoutBeingNamed()
    {
        var environment = Environment();
        environment.RetrieveOverride = r => throw (r.GetQueryOption("$select") is null
            ? FakeEnvironment.Error(HttpStatusCode.NotFound, "Does Not Exist")
            : FakeEnvironment.Error(HttpStatusCode.BadRequest, "The query is not valid."));

        var report = await environment.ValidateAsync(typeof(Selected));

        Assert.Equal(
            [nameof(Selected.PrimaryContactId), nameof(Selected.Quantity), nameof(Selected.Score), nameof(Selected.Title)],
            report.Findings.Select(f => f.Property?.Name).Order(StringComparer.Ordinal));
        Assert.All(report.Findings, f => Assert.Equal(SchemaCodes.RejectedBySelect, f.Code));
        Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal) && r.GetQueryOption("$select") is null);
    }

    private const string Fifty = "abcdefghijklmnopqrstuvwxyabcdefghijklmnopqrstuvwxy";
    private const string Long = Fifty + Fifty + Fifty + Fifty + Fifty + Fifty + Fifty + Fifty + Fifty + Fifty;

    // Thirteen columns of 501 characters: more than one $select holds (SelectCheck.MaxSelectLength), so eleven go in
    // the first request and two in the second.
    [DataverseEntity("new_wide", "new_wides")]
    public class Wide
    {
        [JsonPropertyName("a" + Long)]
        public string? A { get; set; }

        [JsonPropertyName("b" + Long)]
        public string? B { get; set; }

        [JsonPropertyName("c" + Long)]
        public string? C { get; set; }

        [JsonPropertyName("d" + Long)]
        public string? D { get; set; }

        [JsonPropertyName("e" + Long)]
        public string? E { get; set; }

        [JsonPropertyName("f" + Long)]
        public string? F { get; set; }

        [JsonPropertyName("g" + Long)]
        public string? G { get; set; }

        [JsonPropertyName("h" + Long)]
        public string? H { get; set; }

        [JsonPropertyName("i" + Long)]
        public string? I { get; set; }

        [JsonPropertyName("j" + Long)]
        public string? J { get; set; }

        [JsonPropertyName("k" + Long)]
        public string? K { get; set; }

        [JsonPropertyName("l" + Long)]
        public string? L { get; set; }

        [JsonPropertyName("m" + Long)]
        public string? M { get; set; }
    }

    private static FakeEnvironment WideEnvironment()
    {
        var environment = Environment();
        var table = environment.Table("new_wide", "new_wides");
        foreach (var member in DataverseTypeMapping.Mappings.For<Wide>().Members)
            table.Column(member.Name, "String");
        return environment;
    }

    private static List<string[]> WideSelects(FakeEnvironment environment)
        => [.. environment.Transport.Requests.Where(r => r.Path.StartsWith("new_wides(", StringComparison.Ordinal)).Select(r => r.GetQueryOption("$select")!.Split(','))];

    [Fact]
    public async Task SelectCheck_SplitsColumnsThatDoNotFitOneRequest()
    {
        var environment = WideEnvironment();

        None(await environment.ValidateAsync(typeof(Wide)));

        var selects = WideSelects(environment);
        Assert.Equal([11, 2], selects.Select(s => s.Length));
        Assert.Equal(13, selects.SelectMany(s => s).Distinct().Count());
        Assert.All(selects, s => Assert.True(string.Join(",", s).Length <= 6000));
    }

    [Fact]
    public async Task SelectCheck_ReportsARejectedColumn_InALaterRequest()
    {
        var environment = WideEnvironment();
        environment["new_wide"].RejectedInSelect.Add("m" + Long);

        var report = await environment.ValidateAsync(typeof(Wide));

        Assert.Equal(nameof(Wide.M), Single(report, SchemaCodes.RejectedBySelect).Property!.Name);
        Assert.Equal([11, 2, 1], WideSelects(environment).Select(s => s.Length));
    }

    // A check that cannot run stops: the columns of the next request are not tried, and it is reported once.
    [Fact]
    public async Task SelectCheck_ThatStopsInOneRequest_DoesNotSendTheNext()
    {
        var environment = WideEnvironment();
        environment.RetrieveOverride = _ => throw FakeEnvironment.Error(HttpStatusCode.Forbidden, "Principal user is missing prvReadnew_wide privilege.");

        var report = await environment.ValidateAsync(typeof(Wide));

        Assert.Equal(SchemaCodes.SelectCheckSkipped, Assert.Single(report.Findings).Code);
        Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("new_wides(", StringComparison.Ordinal));
    }

    // Fails the lookups request of a table read at once, and holds its date behaviours request until released.
    private sealed class FailingLookupsTransport(IDataverseTransport inner) : IDataverseTransport
    {
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _running;

        public int Running => _running;

        public bool DatesFinished { get; private set; }

        public string BaseUrl => inner.BaseUrl;

        public void Release() => _release.SetResult();

        public async Task<DataverseResponse> SendAsync(DataverseRequest request, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _running);
            try
            {
                if (request.Url.Contains("LookupAttributeMetadata", StringComparison.Ordinal))
                    throw FakeEnvironment.Error(HttpStatusCode.ServiceUnavailable, "Lookups failed.");

                if (request.Url.Contains("DateTimeAttributeMetadata", StringComparison.Ordinal))
                {
                    await _release.Task.WaitAsync(ct);
                    DatesFinished = true;
                }

                return await inner.SendAsync(request, ct);
            }
            finally
            {
                Interlocked.Decrement(ref _running);
            }
        }
    }

    // The two requests run together. When one fails, the other has finished before the failure leaves, so nothing is
    // still running when the validator disposes its reader (#230).
    [Fact]
    public async Task AFailedTableRead_LeavesNoRequestRunning()
    {
        var transport = new FailingLookupsTransport(Environment().Transport);

        var validation = DataverseSchemaValidator.ValidateAsync(transport, [typeof(Case)], new SchemaValidationOptions { CheckSelect = false }, TestContext.Current.CancellationToken);

        // The failure waits for the request that is still running.
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.False(validation.IsCompleted);

        transport.Release();
        var ex = await Assert.ThrowsAsync<Dataverse.Fluent.Models.DataverseException>(() => validation);

        Assert.Contains("Lookups failed.", ex.Message);
        Assert.True(transport.DatesFinished);
        Assert.Equal(0, transport.Running);
    }

    [Fact]
    public async Task SelectCheck_DoesNotBlameTheColumns_ForATableThatRejectsEveryRetrieve()
    {
        var environment = Environment();
        environment.RetrieveOverride = _ => throw FakeEnvironment.Error(HttpStatusCode.BadRequest,
            "The 'Retrieve' method does not support entities of type 'incident'.", "0x80040800");

        var report = await environment.ValidateAsync(typeof(Selected));

        var finding = Assert.Single(report.Findings);
        Assert.Equal((SchemaCodes.SelectCheckSkipped, SchemaSeverity.Info), (finding.Code, finding.Severity));
        Assert.Equal("The live $select check could not run: a retrieve from 'incidents' answers 400 whatever it selects: " +
            "The 'Retrieve' method does not support entities of type 'incident'.", finding.Message);

        // The retrieve with the columns, then the one without: no column is tried on its own.
        Assert.Equal(2, environment.Transport.Requests.Count(r => r.Path.StartsWith("incidents(", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task SelectCheck_ThatCannotRun_IsReportedAsInfo()
    {
        var environment = Environment();
        environment.RetrieveOverride = _ => throw FakeEnvironment.Error(HttpStatusCode.Forbidden, "Principal user is missing prvReadIncident privilege.", "0x80040220");

        var finding = Single(await environment.ValidateAsync(typeof(Selected)), SchemaCodes.SelectCheckSkipped);

        Assert.Equal(SchemaSeverity.Info, finding.Severity);
        Assert.Contains("prvReadIncident", finding.Message);
    }

    // A check skipped because the environment was busy would make the result depend on chance, so the failure is
    // thrown, as one from a metadata request is (#231).
    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task SelectCheck_ThatFailsOnTheServer_Throws(HttpStatusCode status)
    {
        var environment = Environment();
        environment.RetrieveOverride = _ => throw FakeEnvironment.Error(status, "Service unavailable.");

        var ex = await Assert.ThrowsAsync<Dataverse.Fluent.Models.DataverseException>(() => environment.ValidateAsync(typeof(Selected)));

        Assert.Equal(status, ex.StatusCode);
    }

    [Fact]
    public async Task SelectCheck_ThatIsNotAuthorized_IsReportedAsInfo()
    {
        var environment = Environment();
        environment.RetrieveOverride = _ => throw FakeEnvironment.Error(HttpStatusCode.Unauthorized, "The user is not a member of the organization.");

        Assert.Equal(SchemaSeverity.Info, Single(await environment.ValidateAsync(typeof(Selected)), SchemaCodes.SelectCheckSkipped).Severity);
    }

    // ───────── Smaller defects (#232) ─────────

    [DataverseEntity("incident", "incidents")]
    public class LookupsWithoutTargets
    {
        [DataverseLookup("objectid", "accounts")]
        public Guid? ObjectId { get; set; }

        [DataverseLookup("regardingid")]
        [DataverseLookupTarget("account", "accounts", "regardingid_account")]
        public DataverseReference? RegardingId { get; set; }
    }

    // The metadata names no table for the lookup, so there is nothing to hold the mapped table against: no
    // "'accounts' is not the entity set of a table 'objectid' can point at ()".
    [Fact]
    public async Task ALookupWhoseMetadataNamesNoTargets_IsNotHeldAgainstThem()
    {
        var environment = Environment();
        environment["incident"].Lookup("objectid", "Lookup").Lookup("regardingid", "Lookup");

        None(await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(LookupsWithoutTargets)));
    }

    [DataverseEntity("incident", "incidents")]
    public class CollectionBinds
    {
        [JsonPropertyName("Incident_Tasks@odata.bind")]
        public List<string>? Tasks { get; set; }

        [JsonPropertyName("knowledgearticle_incidents@odata.bind")]
        public List<string>? Articles { get; set; }

        [JsonPropertyName("Incident_Task@odata.bind")]
        public List<string>? Misspelled { get; set; }
    }

    [Fact]
    public async Task ABindOnACollectionNavigationProperty_IsFound()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(CollectionBinds));

        var finding = Assert.Single(report.Findings);
        Assert.Equal((SchemaCodes.NavigationNotFound, nameof(CollectionBinds.Misspelled), "Did you mean 'Incident_Tasks'?"),
            (finding.Code, finding.Property!.Name, finding.Suggestion));
    }

    [DataverseEntity("incident", "incidents")]
    public class MisspelledBind
    {
        [JsonPropertyName("primarycontactd@odata.bind")]
        public string? Contact { get; set; }

        [JsonPropertyName("Incident_Task")]
        public List<Person>? Tasks { get; set; }
    }

    // Validation used to end in a NullReferenceException while it looked for a similar name.
    [Fact]
    public async Task ARelationshipWithoutANavigationPropertyName_IsLeftOut()
    {
        var environment = Environment();
        environment["incident"].ManyToOne("new_hiddenid", "account", null!).OneToMany(null!, "annotation").ManyToMany(null!, "queue");

        var report = await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(MisspelledBind), typeof(Case));

        Assert.Equal("Did you mean 'primarycontactid'?", Single(report, SchemaCodes.NavigationNotFound, nameof(MisspelledBind.Contact)).Suggestion);
        Assert.DoesNotContain(report.Findings, f => f.Model == typeof(Case));
    }

    public enum WidePriority : long { High = 1, Normal = 2, Low = 3, Wrapped = 4294967297 }

    public enum HugePriority : ulong { High = 1, Normal = 2, Low = 3, Huge = ulong.MaxValue }

    [DataverseEntity("incident", "incidents")]
    public class EnumsOutsideInt
    {
        [JsonPropertyName("prioritycode")]
        public WidePriority? Priority { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class EnumAboveLong
    {
        [JsonPropertyName("prioritycode")]
        public HugePriority? Priority { get; set; }
    }

    // 4294967297 is 1 when cut to an int: it was taken for the option 1. ulong.MaxValue threw OverflowException.
    [Fact]
    public async Task AnEnumMemberOutsideTheIntRange_IsNotAnOption()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(EnumsOutsideInt), typeof(EnumAboveLong));

        Assert.Equal("WidePriority has members that are not options of 'prioritycode': Wrapped = 4294967297.",
            Assert.Single(report.Findings, f => f.Code == SchemaCodes.EnumValueNotAnOption && f.Model == typeof(EnumsOutsideInt)).Message);
        Assert.Equal("HugePriority has members that are not options of 'prioritycode': Huge = 18446744073709551615.",
            Assert.Single(report.Findings, f => f.Code == SchemaCodes.EnumValueNotAnOption && f.Model == typeof(EnumAboveLong)).Message);
        Assert.DoesNotContain(report.Findings, f => f.Code == SchemaCodes.OptionWithoutEnumMember);
    }

    [DataverseEntity("incident", "incidents")]
    public class AnnotationMistakes
    {
        [JsonPropertyName("prioritycode@OData.Community.Display.V1.FormatedValue")]
        public string? Misspelled { get; set; }

        [JsonPropertyName("_title_value@OData.Community.Display.V1.FormattedValue")]
        public string? ValueOfAColumn { get; set; }

        [JsonPropertyName("prioritycodename@OData.Community.Display.V1.FormattedValue")]
        public string? OfACompanion { get; set; }

        // Right: any case is read, and an annotation the validator does not know is not taken for a misspelling.
        [JsonPropertyName("prioritycode@odata.community.display.v1.formattedvalue")]
        public string? AnotherCase { get; set; }

        [JsonPropertyName("prioritycode@Some.Other.annotation")]
        public string? Unknown { get; set; }

        [JsonPropertyName("_primarycontactid_value@Microsoft.Dynamics.CRM.associatednavigationproperty")]
        public string? ContactNavigation { get; set; }
    }

    // Only the annotated column was checked, so each of these passed and was never filled.
    [Fact]
    public async Task AnAnnotationDataverseDoesNotReturn_IsReported()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(AnnotationMistakes));

        Assert.Equal(3, report.Findings.Count);
        Assert.All(report.Findings, f => Assert.Equal(SchemaSeverity.Error, f.Severity));

        var misspelled = Single(report, SchemaCodes.AnnotationNotReturned, nameof(AnnotationMistakes.Misspelled));
        Assert.Equal("Dataverse returns no annotation 'OData.Community.Display.V1.FormatedValue' on 'prioritycode', so the property is never filled.", misspelled.Message);
        Assert.Equal("Did you mean 'prioritycode@OData.Community.Display.V1.FormattedValue'?", misspelled.Suggestion);

        var value = Single(report, SchemaCodes.LookupNotFound, nameof(AnnotationMistakes.ValueOfAColumn));
        Assert.Equal("'_title_value@OData.Community.Display.V1.FormattedValue' annotates the value of a lookup, but 'title' is a String column, so the property is never filled.", value.Message);
        Assert.Equal("Use 'title@OData.Community.Display.V1.FormattedValue'.", value.Suggestion);

        Assert.Equal("Read 'prioritycode@OData.Community.Display.V1.FormattedValue' instead.",
            Single(report, SchemaCodes.CompanionColumn, nameof(AnnotationMistakes.OfACompanion)).Suggestion);
    }

    [Fact]
    public async Task SelectCheck_CanBeTurnedOff()
    {
        var environment = Environment();

        await environment.ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(Selected));

        Assert.DoesNotContain(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal));
    }

    // ───────── Options and inheritance ─────────

    [Fact]
    public async Task IgnoredCodes_AreLeftOut()
    {
        var options = new SchemaValidationOptions { CheckSelect = false };
        options.IgnoreCodes.Add("dvs010");

        None(await Environment().ValidateAsync(options, typeof(ColumnMistakes)));
    }

    // A column the model names wrongly is already reported (or ignored) as DVS010, so it is left out of the live
    // check: it does not come back as DVS013.
    [Fact]
    public async Task AnIgnoredColumnNotFound_DoesNotComeBack_FromTheSelectCheck()
    {
        var environment = Environment();
        environment["incident"].RejectedInSelect.Add("titel");
        var options = new SchemaValidationOptions();
        options.IgnoreCodes.Add(SchemaCodes.ColumnNotFound);

        None(await environment.ValidateAsync(options, typeof(DerivedCaseA)));

        var retrieve = Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal));
        Assert.Equal("description", retrieve.GetQueryOption("$select"));
    }

    [DataverseEntity("incident", "incidents")]
    public class BaseCase
    {
        [JsonPropertyName("titel")]
        public string? Title { get; set; }
    }

    public class DerivedCaseA : BaseCase
    {
        [JsonPropertyName("description")]
        public string? Description { get; set; }
    }

    public class DerivedCaseB : BaseCase
    {
        [JsonPropertyName("nosuch")]
        public string? Extra { get; set; }
    }

    [Fact]
    public async Task AnInheritedProperty_IsReportedForEachModel_AndNamesTheClassThatDeclaresIt()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(DerivedCaseA), typeof(DerivedCaseB));

        var inherited = report.Findings.Where(f => f.Code == SchemaCodes.ColumnNotFound && f.Property?.Name == nameof(BaseCase.Title)).ToList();
        Assert.Equal([typeof(DerivedCaseA), typeof(DerivedCaseB)], inherited.Select(f => f.Model));
        Assert.All(inherited, f => Assert.Equal(typeof(BaseCase), f.DeclaringModel));
        Assert.Equal(["DerivedCaseA.Title", "DerivedCaseB.Title"], inherited.Select(f => f.Location));

        var own = Single(report, SchemaCodes.ColumnNotFound, nameof(DerivedCaseB.Extra));
        Assert.Equal(typeof(DerivedCaseB), own.Model);
        Assert.Equal(typeof(DerivedCaseB), own.DeclaringModel);
    }

    // One base class, two tables: the finding is about the table of the model that was validated.
    public abstract class SharedName
    {
        [JsonPropertyName("title")]
        public int? Name { get; set; }
    }

    [DataverseEntity("incident", "incidents")]
    public class SharedOnIncident : SharedName;

    [DataverseEntity("task", "tasks")]
    public class SharedOnTask : SharedName;

    [Fact]
    public async Task AnInheritedProperty_IsCheckedAgainstTheTableOfEachModel()
    {
        var report = await Environment().ValidateAsync(new SchemaValidationOptions { CheckSelect = false }, typeof(SharedOnIncident), typeof(SharedOnTask));

        var incident = Assert.Single(report.Findings, f => f.Model == typeof(SharedOnIncident));
        Assert.Equal(SchemaCodes.IncompatibleType, incident.Code);
        Assert.Equal("SharedOnIncident.Name", incident.Location);

        var task = Assert.Single(report.Findings, f => f.Model == typeof(SharedOnTask));
        Assert.Equal(SchemaCodes.ColumnNotFound, task.Code);
        Assert.Equal("Column 'title' does not exist on task.", task.Message);
    }

    [Fact]
    public async Task AnAssemblyWithoutModels_IsRejected_RatherThanPassing()
    {
        var environment = Environment();

        var ex = await Assert.ThrowsAsync<ArgumentException>(
            () => DataverseSchemaValidator.ValidateAsync(environment.Transport, typeof(DataverseSchemaValidator).Assembly, ct: TestContext.Current.CancellationToken));

        Assert.Equal("assembly", ex.ParamName);
        Assert.StartsWith("Dataverse.Fluent.Schema has no models: no class is mapped with [DataverseEntity] or [EntitySet], or by a registered IDataverseNameResolver.", ex.Message);
        Assert.Empty(environment.Transport.Requests);
    }

    [Fact]
    public async Task AnUnknownIgnoredCode_IsRejected_BeforeAnythingIsRead()
    {
        var environment = Environment();
        var options = new SchemaValidationOptions();
        options.IgnoreCodes.Add("DVS10");
        options.IgnoreCodes.Add("dvs011");

        var ex = await Assert.ThrowsAsync<ArgumentException>(() => environment.ValidateAsync(options, typeof(ColumnMistakes)));

        Assert.Equal("options", ex.ParamName);
        Assert.StartsWith("IgnoreCodes: 'DVS10' is not a finding code.", ex.Message);
        Assert.Empty(environment.Transport.Requests);
    }

    [Fact]
    public void Ignore_RejectsACodeOrAPropertyThatDoesNotExist()
    {
        var options = new SchemaValidationOptions();

        Assert.Equal("code", Assert.Throws<ArgumentException>(() => options.Ignore("DVS10", typeof(ColumnMistakes))).ParamName);
        var ex = Assert.Throws<ArgumentException>(() => options.Ignore(SchemaCodes.ColumnNotFound, typeof(ColumnMistakes), "Titel"));
        Assert.Equal("property", ex.ParamName);
        Assert.StartsWith("ColumnMistakes has no public property named 'Titel'.", ex.Message);
    }

    [Fact]
    public async Task Ignore_LeavesACodeOut_ForOnePropertyOnly()
    {
        var options = new SchemaValidationOptions { CheckSelect = false }
            .Ignore("dvs010", typeof(ColumnMistakes), nameof(ColumnMistakes.Other));

        var report = await Environment().ValidateAsync(options, typeof(ColumnMistakes), typeof(DerivedCaseB));

        Assert.Equal(
            ["ColumnMistakes.Description", "ColumnMistakes.Title", "DerivedCaseB.Extra", "DerivedCaseB.Title"],
            report.Findings.Where(f => f.Code == SchemaCodes.ColumnNotFound).Select(f => f.Location).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Ignore_ForAModel_CoversItsPropertiesAndTheModelsDerivedFromIt()
    {
        var options = new SchemaValidationOptions { CheckSelect = false }
            .Ignore(SchemaCodes.ColumnNotFound, typeof(BaseCase));

        var report = await Environment().ValidateAsync(options, typeof(ColumnMistakes), typeof(DerivedCaseA), typeof(DerivedCaseB));

        Assert.Equal(3, report.Findings.Count);
        Assert.All(report.Findings, f => Assert.Equal(typeof(ColumnMistakes), f.Model));
    }

    [Fact]
    public async Task Ignore_OfAnInheritedProperty_AppliesToTheNamedModelOnly()
    {
        var options = new SchemaValidationOptions { CheckSelect = false }
            .Ignore(SchemaCodes.ColumnNotFound, typeof(DerivedCaseA), nameof(BaseCase.Title));

        var report = await Environment().ValidateAsync(options, typeof(DerivedCaseA), typeof(DerivedCaseB));

        Assert.Equal(["DerivedCaseB.Extra", "DerivedCaseB.Title"], report.Findings.Select(f => f.Location).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task TheOptionsOfAnEnum_AreNotRequested_WhenBothOfItsCodesAreIgnored()
    {
        var environment = Environment();
        var options = new SchemaValidationOptions();
        options.IgnoreCodes.Add(SchemaCodes.EnumValueNotAnOption);
        options.IgnoreCodes.Add(SchemaCodes.OptionWithoutEnumMember);

        None(await environment.ValidateAsync(options, typeof(ExtraEnumMember)));

        Assert.DoesNotContain(environment.Transport.Requests, r => r.Path.EndsWith("PicklistAttributeMetadata", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheOptionsOfAnEnum_AreRequested_WhenOneOfItsCodesIsStillReported()
    {
        var environment = Environment();
        var options = new SchemaValidationOptions()
            .Ignore(SchemaCodes.EnumValueNotAnOption, typeof(ExtraEnumMember), nameof(ExtraEnumMember.Priority))
            .Ignore(SchemaCodes.OptionWithoutEnumMember, typeof(ExtraEnumMember), nameof(ExtraEnumMember.Priority))
            .Ignore(SchemaCodes.EnumValueNotAnOption, typeof(MissingEnumMember));

        var report = await environment.ValidateAsync(options, typeof(ExtraEnumMember), typeof(MissingEnumMember));

        Assert.Equal(typeof(MissingEnumMember), Single(report, SchemaCodes.OptionWithoutEnumMember).Model);
        Assert.DoesNotContain(report.Findings, f => f.Code == SchemaCodes.EnumValueNotAnOption || f.Model == typeof(ExtraEnumMember));
        Assert.Single(environment.Transport.Requests, r => r.Path.EndsWith("PicklistAttributeMetadata", StringComparison.Ordinal));
    }

    [Fact]
    public async Task TheSelectCheck_IsNotSent_WhenBothOfItsCodesAreIgnoredForTheModel()
    {
        var environment = Environment();
        var options = new SchemaValidationOptions()
            .Ignore(SchemaCodes.RejectedBySelect, typeof(Selected))
            .Ignore(SchemaCodes.SelectCheckSkipped, typeof(Selected));

        await environment.ValidateAsync(options, typeof(Selected), typeof(Case));

        // One retrieve, for the model whose check still runs.
        var retrieve = Assert.Single(environment.Transport.Requests, r => r.Path.StartsWith("incidents(", StringComparison.Ordinal));
        Assert.Contains("description", retrieve.GetQueryOption("$select"), StringComparison.Ordinal);
    }
}
