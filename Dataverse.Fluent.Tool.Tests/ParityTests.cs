using Dataverse.Fluent.Tool.Fixing;
using Dataverse.Fluent.Tool.Scaffolding;
using Dataverse.Fluent.Tool.Tests.Fixtures;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Dataverse.Fluent.Tool.Tests;

/// <summary>
/// The library decides what each property of a model is from the compiled type; the scaffolder decides again from the
/// source. These tests run both over the same class, <see cref="ParityModel"/>, so that one cannot drift from the other.
/// </summary>
public class ParityTests
{
    private static readonly Dictionary<string, ClassifiedProperty> Classified = ClassifySource();

    private static readonly Dictionary<string, PropertyRole> Roles = Classified.ToDictionary(c => c.Key, c => c.Value.Role);

    private static readonly Dictionary<string, DataverseMemberKind> Kinds =
        DataverseEntityMapping.For<ParityModel>().Members.ToDictionary(m => m.Property.Name, m => m.Kind);

    // The model's source, embedded next to its compiled type, classified the way scaffold does.
    private static Dictionary<string, ClassifiedProperty> ClassifySource()
    {
        using var stream = typeof(ParityModel).Assembly.GetManifestResourceStream("Fixtures.ParityModel.cs")
            ?? throw new InvalidOperationException("Fixtures/ParityModel.cs is not embedded in the test assembly.");
        using var reader = new StreamReader(stream);
        var file = SourceFile.Parse("ParityModel.cs", reader.ReadToEnd());

        var semantics = ModelSemantics.Create([file], ModelSemantics.ImplicitUsings, Microsoft.CodeAnalysis.NullableContextOptions.Enable);
        var classifier = new PropertyClassifier(semantics);

        // Every part of the model and its base class, as scaffold collects them (#259).
        var model = file.Tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>().First(c => c.Identifier.ValueText == nameof(ParityModel));
        return ModelSemantics.Properties(semantics.Symbol(model))
            .ToDictionary(p => p.Property.Identifier.ValueText, p => classifier.Classify(p.Property));
    }

    [Fact]
    public void EveryProperty_IsWhatTheLibrarySaysItIs()
    {
        Assert.NotEmpty(Roles);
        Assert.All(Roles, pair =>
        {
            var (name, role) = pair;
            PropertyRole[] expected = Kinds.TryGetValue(name, out var kind)
                ? kind switch
                {
                    DataverseMemberKind.Ignored => [PropertyRole.Ignored],
                    DataverseMemberKind.Lookup or DataverseMemberKind.PolymorphicLookup => [PropertyRole.Lookup],
                    // Related records are validate's to check.
                    DataverseMemberKind.Navigation => [PropertyRole.Left],
                    // A column is matched, checked, or (an annotation, a computed value) left to validate.
                    _ => [PropertyRole.Unmapped, PropertyRole.Mapped, PropertyRole.Left]
                }
                : [PropertyRole.None];

            Assert.True(expected.Contains(role), $"{name}: the library says {(Kinds.ContainsKey(name) ? kind : "it is not part of the model")}, scaffold says {role}.");
        });
    }

    // The column scaffold checks a mapped property against is the one the library reads and writes. With both
    // [JsonPropertyName] and [DataverseColumn], scaffold took the first in the source and the library the second (#257).
    [Fact]
    public void AMappedProperty_HasTheNameTheLibraryGivesIt()
    {
        var names = DataverseEntityMapping.For<ParityModel>().Members.ToDictionary(m => m.Property.Name, m => m.Name);
        var mapped = Classified.Where(c => c.Value.Role == PropertyRole.Mapped).ToList();

        Assert.NotEmpty(mapped);
        Assert.All(mapped, pair => Assert.True(
            names[pair.Key] == pair.Value.Name,
            $"{pair.Key}: the library maps it to '{names[pair.Key]}', scaffold reads '{pair.Value.Name}'."));
        Assert.Equal("revenue", Classified[nameof(ParityModel.MappedByBoth)].Name);
        Assert.Equal("prioritycode", Classified[nameof(ParityModel.MappedByBothColumnFirst)].Name);
        Assert.Equal("responseby", Classified[nameof(ParityModel.Overridden)].Name);
    }

    // The validator does not judge the type of a property with its own converter; scaffold has no type for it, so it
    // keeps the one written (#258).
    [Fact]
    public void APropertyWithItsOwnConverter_HasNoTypeToJudge()
    {
        Assert.Equal(typeof(string), Classified[nameof(ParityModel.MappedByColumn)].Type);
        Assert.Equal((PropertyRole.Mapped, "incidentid", null), (Classified[nameof(ParityModel.Converted)].Role, Classified[nameof(ParityModel.Converted)].Name, Classified[nameof(ParityModel.Converted)].Type));
    }

    [Fact]
    public void TheLibrarySeesNoProperty_ThatTheSourceDoesNotDeclare()
        => Assert.Empty(Kinds.Keys.Except(Roles.Keys));

    // Which of the three a column is: the library has one kind for them, so the fixture's own are pinned here.
    [Theory]
    [InlineData(nameof(ParityModel.Unmapped), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.Backed), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.InitOnly), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.Virtual), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.PrivateSetter), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.IgnoredWhenNull), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.NeverIgnored), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.IgnoredWhenNullByConstant), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.MappedByJson), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.MappedByColumn), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.MappedByConstant), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.MappedByBoth), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.MappedByBothColumnFirst), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.Converted), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.InAnotherPart), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.Inherited), nameof(PropertyRole.Unmapped))]
    [InlineData(nameof(ParityModel.InheritedMapped), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.Overridden), nameof(PropertyRole.Mapped))]
    [InlineData(nameof(ParityModel.LookupValue), nameof(PropertyRole.Left))]
    [InlineData(nameof(ParityModel.Annotation), nameof(PropertyRole.Left))]
    [InlineData(nameof(ParityModel.MappedComputed), nameof(PropertyRole.Mapped))]
    public void AColumn_IsMatched_Checked_OrLeft(string property, string role)
    {
        Assert.Equal(DataverseMemberKind.Column, Kinds[property]);
        Assert.Equal(role, Roles[property].ToString());
    }

    // No set or init accessor and no mapping: computed, so neither side treats it as a column.
    [Theory]
    [InlineData(nameof(ParityModel.GetOnly))]
    [InlineData(nameof(ParityModel.Computed))]
    [InlineData(nameof(ParityModel.ComputedWithBody))]
    public void AComputedProperty_IsIgnored(string property)
    {
        Assert.Equal(DataverseMemberKind.Ignored, Kinds[property]);
        Assert.Equal(PropertyRole.Ignored, Roles[property]);
    }
}
