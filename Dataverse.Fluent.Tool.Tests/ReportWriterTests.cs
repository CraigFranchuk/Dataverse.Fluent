using Dataverse.Fluent.Schema;

namespace Dataverse.Fluent.Tool.Tests;

public class ReportWriterTests
{
    public class Model
    {
        public string? Id { get; set; }
        public string? Number { get; set; }
    }

    private static SchemaFinding Finding(string property, SchemaFix fix, SchemaSeverity severity = SchemaSeverity.Info)
        => new("DVS000", severity, typeof(Model), typeof(Model).GetProperty(property), "m", fix: fix);

    // A fix that changes a type is made only with --change-types, so the summary says so.
    [Fact]
    public void TheSummary_CountsFixesThatChangeATypeApart()
    {
        using var output = new StringWriter();

        ReportWriter.WriteSummary(output, 1,
            [Finding(nameof(Model.Id), SchemaFix.SetType("Guid?")), Finding(nameof(Model.Number), SchemaFix.SetReadOnly(DataverseOperation.Update), SchemaSeverity.Warning)],
            mentionFix: true);

        Assert.Equal("1 model checked: 0 errors, 1 warning, 1 info. 1 can be fixed with 'dataverse-fluent fix'. 1 can be fixed with 'dataverse-fluent fix --change-types'.",
            output.ToString().TrimEnd());
    }

    // A linked file outside the project's folder is edited, and other projects can share it: the report names it by
    // its full path and says where it is (#273).
    [Fact]
    public void AFixedFileOutsideTheProjectsFolder_IsNamedByItsFullPath()
    {
        var project = Path.Combine(Path.GetTempPath(), "App");
        var inside = Path.Combine(project, "Models", "Model.cs");
        var outside = Path.Combine(Path.GetTempPath(), "Shared", "Model.cs");
        var finding = Finding(nameof(Model.Id), SchemaFix.SetReadOnly(DataverseOperation.Update));
        using var output = new StringWriter();

        ReportWriter.WriteFixes(output, new Fixing.FixPlan(new Dictionary<string, Fixing.SourceFile>(), [new(finding, inside, null), new(finding, outside, null)]), project);

        Assert.Equal(N($"""
            {Path.Combine("Models", "Model.cs")}
              Model.Id  DVS000  {finding.Fix!.Description}
            {outside}  (outside the project's folder)
              Model.Id  DVS000  {finding.Fix!.Description}

            """), N(output.ToString()));
        Assert.Equal(outside, ReportWriter.Relative(outside, project));
    }

    private static string N(string text) => text.ReplaceLineEndings("\n");
}
