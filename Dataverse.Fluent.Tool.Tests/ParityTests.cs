using System.Reflection;
using System.Text.Json.Serialization;
using Dataverse.Fluent.Tool.Fixing;
using Dataverse.Fluent.Tool.Scaffolding;
using Dataverse.Fluent.Tool.Tests.Fixtures;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dataverse.Fluent.Tool.Tests;

/// <summary>
/// The library decides what each property of a model is from the compiled type; the scaffolder decides again from the
/// source. These tests run both over the same models, in Fixtures/ParityModel.cs, so that one cannot drift from the
/// other: what each property is, the column it is read by, and the type scaffold holds it to.
/// </summary>
public class ParityTests
{
    // A class in two parts with a base class, a record, and a model whose base class is generic.
    public static TheoryData<Type> Models => new() { typeof(ParityModel), typeof(ParityRecord), typeof(ParityGeneric) };

    private static readonly SourceFile Fixture = ReadFixture();

    private static readonly ModelSemantics Semantics = ModelSemantics.Create([Fixture], ModelSemantics.ImplicitUsings, Microsoft.CodeAnalysis.NullableContextOptions.Enable);

    // The fixture's source, embedded next to its compiled types.
    private static SourceFile ReadFixture()
    {
        using var stream = typeof(ParityModel).Assembly.GetManifestResourceStream("Fixtures.ParityModel.cs")
            ?? throw new InvalidOperationException("Fixtures/ParityModel.cs is not embedded in the test assembly.");
        using var reader = new StreamReader(stream);
        return SourceFile.Parse("ParityModel.cs", reader.ReadToEnd());
    }

    private static TypeDeclarationSyntax Declaration(Type model)
        => Fixture.Tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>().First(t => t.Identifier.ValueText == model.Name);

    // Every part of the model and its base classes, classified as scaffold collects them (#259).
    private static Dictionary<string, ClassifiedProperty> Classified(Type model)
    {
        var classifier = new PropertyClassifier(Semantics);
        return ModelSemantics.Properties(Semantics.Symbol(Declaration(model)))
            .ToDictionary(p => p.Property.Identifier.ValueText, p => classifier.Classify(p.Property));
    }

    private static Dictionary<string, DataverseMemberMapping> Library(Type model)
        => DataverseTypeMapping.Mappings.For(model).Members.ToDictionary(m => m.Property.Name);

    // The columns scaffold matches or checks.
    private static List<KeyValuePair<string, ClassifiedProperty>> Columns(Type model)
        => [.. Classified(model).Where(c => c.Value.Role is PropertyRole.Unmapped or PropertyRole.Mapped)];

    // As the validator reads it (ModelChecker.HasConverter): a converter on the property, or on its type.
    private static bool HasConverter(PropertyInfo property)
        => property.IsDefined(typeof(JsonConverterAttribute), inherit: true)
            || (Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType).IsDefined(typeof(JsonConverterAttribute), inherit: false);

    [Theory]
    [MemberData(nameof(Models))]
    public void EveryProperty_IsWhatTheLibrarySaysItIs(Type model)
    {
        var library = Library(model);
        var roles = Classified(model);

        Assert.NotEmpty(roles);
        Assert.All(roles, pair =>
        {
            var (name, role) = (pair.Key, pair.Value.Role);
            PropertyRole[] expected = library.TryGetValue(name, out var member)
                ? member.Kind switch
                {
                    DataverseMemberKind.Ignored => [PropertyRole.Ignored],
                    DataverseMemberKind.Lookup or DataverseMemberKind.PolymorphicLookup => [PropertyRole.Lookup],
                    // Related records are validate's to check.
                    DataverseMemberKind.Navigation => [PropertyRole.Left],
                    // A column is matched, checked, or (an annotation, a computed value) left to validate.
                    _ => [PropertyRole.Unmapped, PropertyRole.Mapped, PropertyRole.Left]
                }
                : [PropertyRole.None];

            Assert.True(expected.Contains(role), $"{name}: the library says {(member is null ? "it is not part of the model" : member.Kind)}, scaffold says {role}.");
        });
    }

    // But for a record's positional parameters, which scaffold lists for the author to map.
    [Theory]
    [MemberData(nameof(Models))]
    public void TheLibrarySeesNoProperty_ThatTheSourceDoesNotDeclare(Type model)
    {
        var parameters = (Declaration(model) as RecordDeclarationSyntax)?.ParameterList?.Parameters.Select(p => p.Identifier.ValueText) ?? [];

        Assert.Equal(parameters.Order(StringComparer.Ordinal), Library(model).Keys.Except(Classified(model).Keys).Order(StringComparer.Ordinal));
    }

    // The column scaffold checks a property against is the one the library reads and writes: a mapped property's
    // exactly, and an unmapped property's by its name, which scaffold matches to a column without its case. With both
    // [JsonPropertyName] and [DataverseColumn], scaffold took the first in the source and the library the second (#257).
    [Theory]
    [MemberData(nameof(Models))]
    public void EveryColumn_HasTheNameTheLibraryGivesIt(Type model)
    {
        var library = Library(model);
        var columns = Columns(model);

        Assert.NotEmpty(columns);
        Assert.All(columns, pair => Assert.True(
            pair.Value.Role == PropertyRole.Mapped
                ? library[pair.Key].Name == pair.Value.Name
                : string.Equals(library[pair.Key].Name, pair.Value.Name, StringComparison.OrdinalIgnoreCase),
            $"{pair.Key}: the library reads it as '{library[pair.Key].Name}', scaffold as '{pair.Value.Name}'."));
    }

    [Fact]
    public void AMappedProperty_IsReadByTheColumnOfDataverseColumn_InEitherOrder()
    {
        var classified = Classified(typeof(ParityModel));

        Assert.Equal("revenue", classified[nameof(ParityModel.MappedByBoth)].Name);
        Assert.Equal("prioritycode", classified[nameof(ParityModel.MappedByBothColumnFirst)].Name);
        Assert.Equal("responseby", classified[nameof(ParityModel.Overridden)].Name);
    }

    // The type scaffold holds a column to is the type the library reads it into.
    [Theory]
    [MemberData(nameof(Models))]
    public void EveryTypeScaffoldJudges_IsThePropertysType(Type model)
    {
        var library = Library(model);
        var typed = Columns(model).Where(c => c.Value.Type is not null).ToList();

        Assert.NotEmpty(typed);
        Assert.All(typed, pair => Assert.True(
            library[pair.Key].Property.PropertyType == pair.Value.Type,
            $"{pair.Key}: the library reads it as {library[pair.Key].Property.PropertyType}, scaffold as {pair.Value.Type}."));
    }

    // The validator does not judge the type of a property with a converter, on the property or on its type; scaffold
    // has no type for it either, so it keeps the one written (#258).
    [Theory]
    [MemberData(nameof(Models))]
    public void APropertyWithAConverter_HasNoTypeToJudge(Type model)
    {
        var library = Library(model);

        Assert.All(Columns(model).Where(c => HasConverter(library[c.Key].Property)), pair => Assert.Null(pair.Value.Type));
    }

    [Fact]
    public void TheModelsConverters_AreOnThePropertyAndOnItsType()
    {
        var library = Library(typeof(ParityModel));
        var classified = Classified(typeof(ParityModel));

        Assert.Equal(
            [nameof(ParityModel.Converted), nameof(ParityModel.ConvertedByItsType)],
            Columns(typeof(ParityModel)).Where(c => HasConverter(library[c.Key].Property)).Select(c => c.Key).Order(StringComparer.Ordinal));
        Assert.Equal((PropertyRole.Mapped, "incidentid", null), (classified[nameof(ParityModel.Converted)].Role, classified[nameof(ParityModel.Converted)].Name, classified[nameof(ParityModel.Converted)].Type));
        Assert.Equal(typeof(string), classified[nameof(ParityModel.MappedByColumn)].Type);
    }

    // Which of the three a column is: the library has one kind for them, so the fixture's own are pinned here.
    [Theory]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Unmapped), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Backed), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.InitOnly), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Virtual), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.PrivateSetter), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.IgnoredWhenNull), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.NeverIgnored), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.IgnoredWhenNullByConstant), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.MappedByJson), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.MappedByColumn), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.MappedByConstant), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.MappedByBoth), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.MappedByBothColumnFirst), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Converted), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.ConvertedByItsType), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.InAnotherPart), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Inherited), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.InheritedMapped), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Overridden), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.LookupValue), nameof(PropertyRole.Left))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Annotation), nameof(PropertyRole.Left))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.MappedComputed), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityRecord), nameof(ParityRecord.JobTitle), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityRecord), nameof(ParityRecord.NumberOfChildren), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityGeneric), nameof(ParityGeneric.Key), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityGeneric), nameof(ParityGeneric.Label), nameof(PropertyRole.Mapped))]
    [InlineData(typeof(ParityGeneric), nameof(ParityGeneric.CreatedOn), nameof(PropertyRole.Unmapped))]
    [InlineData(typeof(ParityGeneric), nameof(ParityGeneric.Revenue), nameof(PropertyRole.Unmapped))]
    public void AColumn_IsMatched_Checked_OrLeft(Type model, string property, string role)
    {
        Assert.Equal(DataverseMemberKind.Column, Library(model)[property].Kind);
        Assert.Equal(role, Classified(model)[property].Role.ToString());
    }

    // No set or init accessor and no mapping: computed, so neither side treats it as a column.
    [Theory]
    [InlineData(typeof(ParityModel), nameof(ParityModel.GetOnly))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.Computed))]
    [InlineData(typeof(ParityModel), nameof(ParityModel.ComputedWithBody))]
    [InlineData(typeof(ParityRecord), nameof(ParityRecord.FullName))]
    public void AComputedProperty_IsIgnored(Type model, string property)
    {
        Assert.Equal(DataverseMemberKind.Ignored, Library(model)[property].Kind);
        Assert.Equal(PropertyRole.Ignored, Classified(model)[property].Role);
    }
}
