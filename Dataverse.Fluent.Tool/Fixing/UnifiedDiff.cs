using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis.Text;

namespace Dataverse.Fluent.Tool.Fixing;

/// <summary>
/// A unified diff of a file and the edits planned for it, with three lines of context, as <c>git diff</c> prints it.
/// </summary>
/// <remarks>
/// Built from the edits, not by comparing the two versions of the file: lines are compared only where an edit is, so
/// a diff takes memory and time in proportion to the file and its edits. Comparing the whole of both versions took
/// memory that grew with the square of the distance between the first and the last edit (#269).
/// </remarks>
internal static class UnifiedDiff
{
    private const int Context = 3;

    // Marks the last line of a file that does not end with a line break. Part of the line when lines are compared, so
    // that a last line that gains or loses its line break is a change, as git shows it (#268).
    private const char NoNewline = '\0';

    /// <summary>The diff of <paramref name="before"/> and the file that <paramref name="changes"/> make of it.</summary>
    /// <param name="path">The file's path, as the diff names it.</param>
    /// <param name="before">The file as it was read.</param>
    /// <param name="changes">The edits, which do not overlap, as for <see cref="SourceText.WithChanges(IEnumerable{TextChange})"/>.</param>
    public static string Create(string path, SourceText before, IEnumerable<TextChange> changes)
    {
        var blocks = Blocks(before, [.. changes.OrderBy(c => c.Span.Start).ThenBy(c => c.Span.Length)]);
        var lineCount = Count(before);

        var text = new StringBuilder();
        text.Append("--- ").Append(path).Append('\n');
        text.Append("+++ ").Append(path).Append('\n');

        // Blocks with no more than twice the context between them share a hunk.
        for (var first = 0; first < blocks.Count;)
        {
            var last = first;
            while (last + 1 < blocks.Count && blocks[last + 1].OldStart - blocks[last].OldEnd <= 2 * Context)
                last++;

            var leading = Math.Min(Context, blocks[first].OldStart);
            var trailing = Math.Min(Context, lineCount - blocks[last].OldEnd);
            var oldFirst = blocks[first].OldStart - leading;
            var oldCount = blocks[last].OldEnd + trailing - oldFirst;
            var newFirst = blocks[first].NewStart - leading;
            var newCount = oldCount;
            for (var k = first; k <= last; k++)
                newCount += blocks[k].Added - blocks[k].Removed;

            // A side with no lines in the hunk is numbered from the line before it, as git does (-0,0 for an empty file).
            text.Append(CultureInfo.InvariantCulture, $"@@ -{Range(oldFirst + (oldCount == 0 ? 0 : 1), oldCount)} +{Range(newFirst + (newCount == 0 ? 0 : 1), newCount)} @@\n");

            Unchanged(text, before, oldFirst, blocks[first].OldStart);
            for (var k = first; k <= last; k++)
            {
                foreach (var (kind, line) in blocks[k].Lines)
                    Append(text, kind, line);
                Unchanged(text, before, blocks[k].OldEnd, k < last ? blocks[k + 1].OldStart : blocks[last].OldEnd + trailing);
            }

            first = last + 1;
        }

        return text.ToString();
    }

    // A run of lines that the edits change, in the order the diff shows them: removed and added lines, with no
    // unchanged line between them.
    private sealed class Block(int oldStart, int newStart)
    {
        // The number of lines before the block in the file as it was, and as the edits leave it.
        public int OldStart { get; } = oldStart;

        public int NewStart { get; } = newStart;

        public List<(char Kind, string Line)> Lines { get; } = [];

        public int Removed { get; private set; }

        public int Added { get; private set; }

        public int OldEnd => OldStart + Removed;

        public void Add(char kind, string line)
        {
            Lines.Add((kind, line));
            if (kind == '-')
                Removed++;
            else
                Added++;
        }
    }

    // The blocks the edits make. Each edit stands for the whole lines it touches; edits whose lines touch or overlap
    // are taken together, and only those lines, before and after, are compared.
    private static List<Block> Blocks(SourceText before, List<TextChange> changes)
    {
        var lines = before.Lines;
        var blocks = new List<Block>();
        var shift = 0; // the edited file's line number less the original's, past the lines compared so far
        for (var i = 0; i < changes.Count;)
        {
            // The line an edit ends on is the one after it when the edit takes a line break away: the two lines join.
            var first = lines.GetLineFromPosition(changes[i].Span.Start).LineNumber;
            var last = lines.GetLineFromPosition(changes[i].Span.End).LineNumber;
            var next = i + 1;
            while (next < changes.Count && lines.GetLineFromPosition(changes[next].Span.Start).LineNumber <= last + 1)
                last = Math.Max(last, lines.GetLineFromPosition(changes[next++].Span.End).LineNumber);

            var start = lines[first].Start;
            var end = lines[last].EndIncludingLineBreak;
            var edited = new StringBuilder();
            var position = start;
            for (var k = i; k < next; k++)
            {
                edited.Append(before.ToString(TextSpan.FromBounds(position, changes[k].Span.Start))).Append(changes[k].NewText);
                position = changes[k].Span.End;
            }

            edited.Append(before.ToString(TextSpan.FromBounds(position, end)));

            var oldLine = first;
            var newLine = first + shift;
            Block? block = null;
            foreach (var (kind, line) in Diff(Lines(before.GetSubText(TextSpan.FromBounds(start, end))), Lines(SourceText.From(edited.ToString()))))
            {
                if (kind == ' ')
                {
                    block = null;
                    oldLine++;
                    newLine++;
                    continue;
                }

                if (block is null)
                {
                    block = new Block(oldLine, newLine);
                    blocks.Add(block);
                }

                block.Add(kind, line);
                if (kind == '-')
                    oldLine++;
                else
                    newLine++;
            }

            shift = newLine - oldLine;
            i = next;
        }

        return blocks;
    }

    // The lines from..to (exclusive) of the file as it was, which no edit changes.
    private static void Unchanged(StringBuilder text, SourceText before, int from, int to)
    {
        for (var i = from; i < to; i++)
            Append(text, ' ', Line(before, i));
    }

    private static void Append(StringBuilder text, char kind, string line)
    {
        if (line.EndsWith(NoNewline))
            text.Append(kind).Append(line, 0, line.Length - 1).Append("\n\\ No newline at end of file\n");
        else
            text.Append(kind).Append(line).Append('\n');
    }

    // A side of a hunk header, as git writes it: the count is left out when it is 1.
    private static string Range(int start, int count)
        => count == 1 ? start.ToString(CultureInfo.InvariantCulture) : string.Create(CultureInfo.InvariantCulture, $"{start},{count}");

    // The number of lines in the text: a line break ends a line, so the empty line after a final line break is none.
    private static int Count(SourceText text)
        => text.Lines[^1].Span.Length == 0 ? text.Lines.Count - 1 : text.Lines.Count;

    // A line without its line break; marked when it is the last and has none.
    private static string Line(SourceText text, int index)
    {
        var line = text.Lines[index];
        var content = text.ToString(line.Span);
        return line.EndIncludingLineBreak == line.End ? content + NoNewline : content;
    }

    private static string[] Lines(SourceText text)
    {
        var lines = new string[Count(text)];
        for (var i = 0; i < lines.Length; i++)
            lines[i] = Line(text, i);
        return lines;
    }

    // The longest common subsequence of lines, walked into ' ', '-' and '+' edits (removals before additions).
    private static List<(char Kind, string Line)> Diff(string[] a, string[] b)
    {
        // Common lines at either end need no table.
        var prefix = 0;
        while (prefix < a.Length && prefix < b.Length && a[prefix] == b[prefix])
            prefix++;
        var suffix = 0;
        while (suffix < a.Length - prefix && suffix < b.Length - prefix && a[^(suffix + 1)] == b[^(suffix + 1)])
            suffix++;

        var x = a[prefix..(a.Length - suffix)];
        var y = b[prefix..(b.Length - suffix)];
        var lengths = new int[x.Length + 1, y.Length + 1];
        for (var i = x.Length - 1; i >= 0; i--)
        {
            for (var j = y.Length - 1; j >= 0; j--)
                lengths[i, j] = x[i] == y[j] ? lengths[i + 1, j + 1] + 1 : Math.Max(lengths[i + 1, j], lengths[i, j + 1]);
        }

        var edits = new List<(char, string)>(a.Length + y.Length);
        edits.AddRange(a[..prefix].Select(l => (' ', l)));
        int p = 0, q = 0;
        while (p < x.Length || q < y.Length)
        {
            if (p < x.Length && q < y.Length && x[p] == y[q])
            {
                edits.Add((' ', x[p++]));
                q++;
            }
            else if (p < x.Length && (q == y.Length || lengths[p + 1, q] >= lengths[p, q + 1]))
            {
                edits.Add(('-', x[p++]));
            }
            else
            {
                edits.Add(('+', y[q++]));
            }
        }

        edits.AddRange(a[(a.Length - suffix)..].Select(l => (' ', l)));
        return edits;
    }
}
