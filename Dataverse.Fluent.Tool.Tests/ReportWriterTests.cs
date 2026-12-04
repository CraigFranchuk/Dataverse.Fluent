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
}
