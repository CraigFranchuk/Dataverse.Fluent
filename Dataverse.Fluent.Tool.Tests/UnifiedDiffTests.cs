using Dataverse.Fluent.Tool.Fixing;
using Microsoft.CodeAnalysis.Text;

namespace Dataverse.Fluent.Tool.Tests;

// The expected texts are what git diff --no-index prints for the same files, from the first @@ line on (git 2.56,
// checked 2026-12-04).
public class UnifiedDiffTests
{
    [Fact]
    public void AnInsertedLine_IsOneHunkWithContext()
    {
        var before = string.Join("\n", Enumerable.Range(1, 10).Select(i => $"line {i}")) + "\n";

        var diff = Diff(before, Insert(before, "line 6\n", "inserted\n"));

        Assert.Equal("""
            --- a
            +++ a
            @@ -3,6 +3,7 @@
             line 3
             line 4
             line 5
            +inserted
             line 6
             line 7
             line 8

            """.ReplaceLineEndings("\n"), diff);
    }

    [Fact]
    public void DistantChanges_AreSeparateHunks()
    {
        var before = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line {i}."));

        var diff = Diff(before, Replace(before, "line 2.", "changed 2."), Replace(before, "line 19.", "changed 19."));

        Assert.Equal(2, diff.Split('\n').Count(l => l.StartsWith("@@", StringComparison.Ordinal)));
        Assert.Contains("@@ -1,5 +1,5 @@\n line 1.\n-line 2.\n+changed 2.\n line 3.\n", diff);
        // Line 19 with three lines of context before it and the one line after it.
        Assert.Contains("@@ -16,5 +16,5 @@", diff);
    }

    [Fact]
    public void ChangesWithNoMoreThanSixLinesBetween_ShareAHunk()
    {
        var before = string.Join("\n", Enumerable.Range(1, 20).Select(i => $"line {i}.")) + "\n";

        Assert.Contains("@@ -1,12 +1,12 @@", Diff(before, Replace(before, "line 2.", "two"), Replace(before, "line 9.", "nine")));
        Assert.Equal(2, Diff(before, Replace(before, "line 2.", "two"), Replace(before, "line 10.", "ten")).Split('\n').Count(l => l.StartsWith("@@", StringComparison.Ordinal)));
    }

    [Fact]
    public void LineEndings_DoNotCountAsChanges()
        => Assert.Equal("--- a\n+++ a\n", Diff("x\r\ny\r\n", new TextChange(new TextSpan(1, 2), "\n"), new TextChange(new TextSpan(4, 2), "\n")));

    [Fact]
    public void ChangedLinesNextToEachOther_ShowTheirRemovalsFirst()
        => Assert.Equal("--- a\n+++ a\n@@ -1,4 +1,4 @@\n a\n-b\n-c\n+B\n+C\n d\n", Diff("a\nb\nc\nd\n", Replace("a\nb\nc\nd\n", "b", "B"), Replace("a\nb\nc\nd\n", "c", "C")));

    [Fact]
    public void TwoChangesOnOneLine_ChangeItOnce()
        => Assert.Equal("--- a\n+++ a\n@@ -1,3 +1,3 @@\n a\n-b c\n+B C\n d\n", Diff("a\nb c\nd\n", Replace("a\nb c\nd\n", "b", "B"), Replace("a\nb c\nd\n", "c", "C")));

    [Fact]
    public void ARemovedLine_IsRemoved()
        => Assert.Equal("--- a\n+++ a\n@@ -1,3 +1,2 @@\n a\n-b\n c\n", Diff("a\nb\nc\n", Replace("a\nb\nc\n", "b\n", "")));

    [Fact]
    public void ARemovedLineBreak_JoinsTwoLines()
        => Assert.Equal("--- a\n+++ a\n@@ -1,3 +1,2 @@\n a\n-b\n-c\n+bc\n", Diff("a\nb\nc\n", Replace("a\nb\nc\n", "b\n", "b")));

    // Without the marker, a file with no final line break looked as if the edit added one (#268).
    [Fact]
    public void AFileWithoutAFinalLineBreak_IsMarked_WhereItsLastLineIsShown()
        => Assert.Equal("--- a\n+++ a\n@@ -1,3 +1,4 @@\n x\n+new\n y\n }\n\\ No newline at end of file\n", Diff("x\ny\n}", Insert("x\ny\n}", "y", "new\n")));

    [Fact]
    public void AFinalLineBreakThatIsAddedOrRemoved_IsAChange()
    {
        Assert.Equal("--- a\n+++ a\n@@ -1,2 +1,2 @@\n x\n-y\n\\ No newline at end of file\n+y\n", Diff("x\ny", new TextChange(new TextSpan(3, 0), "\n")));
        Assert.Equal("--- a\n+++ a\n@@ -1,2 +1,2 @@\n x\n-y\n+y\n\\ No newline at end of file\n", Diff("x\ny\n", new TextChange(new TextSpan(3, 1), "")));
    }

    [Fact]
    public void AnEmptyFile_HasNoLines()
        => Assert.Equal("--- a\n+++ a\n@@ -0,0 +1 @@\n+x\n", Diff("", new TextChange(new TextSpan(0, 0), "x\n")));

    // Comparing the whole of both files took memory that grew with the square of the distance between the first and
    // the last edit: 138 MB for 6,000 lines (#269).
    [Fact]
    public void ALongFileWithAnEditAtEachEnd_TakesLittleMemory()
    {
        var before = SourceText.From(string.Concat(Enumerable.Range(1, 50_000).Select(i => $"line {i}\n")));
        TextChange[] changes = [new(new TextSpan(0, 0), "first\n"), new(new TextSpan(before.Length, 0), "last\n")];

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var diff = UnifiedDiff.Create("a", before, changes);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Equal("""
            --- a
            +++ a
            @@ -1,3 +1,4 @@
            +first
             line 1
             line 2
             line 3
            @@ -49998,3 +49999,4 @@
             line 49998
             line 49999
             line 50000
            +last

            """.ReplaceLineEndings("\n"), diff);
        Assert.True(allocated < 1_000_000, $"{allocated:N0} bytes allocated.");
    }

    private static string Diff(string before, params TextChange[] changes) => UnifiedDiff.Create("a", SourceText.From(before), changes);

    private static TextChange Insert(string text, string before, string inserted)
        => new(new TextSpan(text.IndexOf(before, StringComparison.Ordinal), 0), inserted);

    private static TextChange Replace(string text, string old, string replacement)
        => new(new TextSpan(text.IndexOf(old, StringComparison.Ordinal), old.Length), replacement);
}
