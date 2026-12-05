using System.Globalization;
using System.Text;
using Dataverse.Fluent.Schema;
using Dataverse.Fluent.Tool.Scaffolding;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Dataverse.Fluent.Tool.Fixing;

/// <summary>What happened to one finding's fix.</summary>
internal sealed record FixOutcome(SchemaFinding Finding, string? File, string? NotAppliedBecause)
{
    public bool Applied => NotAppliedBecause is null;
}

/// <summary>The edited files and the outcome of each fix.</summary>
internal sealed record FixPlan(IReadOnlyDictionary<string, SourceFile> Files, IReadOnlyList<FixOutcome> Outcomes)
{
    public IEnumerable<SourceFile> Changed => Files.Values.Where(f => f.Changes.Count > 0);
}

/// <summary>An attribute or a type the planned edits are to leave on a property.</summary>
/// <param name="Type">The name of the type that declares the property, as its source writes it.</param>
/// <param name="Property">The property's name.</param>
/// <param name="Position">Where the property's name is in the file as it was read: what identifies the property,
/// since another member or another type can share its name.</param>
/// <param name="Attribute">The attribute's name without its namespace or "Attribute"; or <see langword="null"/>.</param>
/// <param name="PropertyType">The property's type as written; or <see langword="null"/>.</param>
internal sealed record ExpectedEdit(string Type, string Property, int Position, string? Attribute, string? PropertyType);

/// <summary>A source file, as read, and the edits planned for it.</summary>
internal sealed class SourceFile(string path, SourceText text, SyntaxTree tree)
{
    public string Path { get; } = path;

    public SourceText Text { get; } = text;

    public SyntaxTree Tree { get; } = tree;

    /// <summary>The bytes the file had when it was read, to tell before writing whether it has changed since; <see langword="null"/> for text that was not read from a file.</summary>
    public byte[]? Original { get; private init; }

    public List<TextChange> Changes { get; } = [];

    /// <summary>What the planned edits are meant to leave on a property, for <see cref="Verify"/> to hold them to.</summary>
    public List<ExpectedEdit> Expected { get; } = [];

    /// <summary>
    /// Reads and parses the file at <paramref name="path"/>, keeping its encoding. A file is UTF-8, or UTF-16 or UTF-32
    /// when it starts with that byte order mark. One that is not valid UTF-8 is in a code page, which the compiler
    /// reads as well: it is read so that every byte of it comes back as it was when the file is written (#252).
    /// </summary>
    /// <param name="path">The file.</param>
    /// <param name="options">The project's preprocessor symbols and language version. Without them no symbol is
    /// defined, and under an <c>#if</c> the branch that is read is not the one the compiler builds (#255).</param>
    public static SourceFile Read(string path, CSharpParseOptions? options = null)
    {
        var bytes = File.ReadAllBytes(path);
        var text = Decode(bytes);
        return new SourceFile(path, text, CSharpSyntaxTree.ParseText(text, options, path)) { Original = bytes };
    }

    // Decoders that fail on a byte they cannot read, and encoders that fail on a character they cannot write, in
    // place of the replacement characters the defaults use: a replaced character is a changed file.
    private static readonly Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    private static readonly Encoding Latin1 = Encoding.GetEncoding("iso-8859-1", EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    internal static SourceText Decode(byte[] bytes)
    {
        // SourceText knows the UTF-8 and UTF-16 byte order marks only, and reads a UTF-32 mark as UTF-16's.
        foreach (var utf32 in new[] { new UTF32Encoding(bigEndian: false, byteOrderMark: true, throwOnInvalidCharacters: true), new UTF32Encoding(bigEndian: true, byteOrderMark: true, throwOnInvalidCharacters: true) })
        {
            var mark = utf32.GetPreamble();
            if (bytes.AsSpan().StartsWith(mark))
                return SourceText.From(utf32.GetString(bytes, mark.Length, bytes.Length - mark.Length), utf32);
        }

        try
        {
            return SourceText.From(bytes, bytes.Length, StrictUtf8, throwIfBinaryDetected: true);
        }
        catch (DecoderFallbackException)
        {
            // Not UTF-8. Windows-1252 is what the compiler falls back to, so the text reads as its author wrote it;
            // where the bytes are not that either, ISO-8859-1 gives every byte a character of its own. Either is
            // used only when it writes the same bytes back.
            foreach (var encoding in new[] { Windows1252(), Latin1 })
            {
                if (encoding is not null && TryDecode(bytes, encoding) is { } text)
                    return text;
            }

            throw;
        }
    }

    private static Encoding? Windows1252()
        => CodePagesEncodingProvider.Instance.GetEncoding(1252, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    private static SourceText? TryDecode(byte[] bytes, Encoding encoding)
    {
        try
        {
            var text = SourceText.From(bytes, bytes.Length, encoding, throwIfBinaryDetected: true);
            return encoding.GetBytes(text.ToString()).AsSpan().SequenceEqual(bytes) ? text : null;
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>Parses <paramref name="source"/> as the file at <paramref name="path"/>.</summary>
    public static SourceFile Parse(string path, string source, CSharpParseOptions? options = null)
    {
        var text = SourceText.From(source, Encoding.UTF8);
        return new SourceFile(path, text, CSharpSyntaxTree.ParseText(text, options, path));
    }

    /// <summary>Writes the file with the planned edits, in the encoding it was read in; see <see cref="WriteAll"/>.</summary>
    /// <exception cref="ToolException">The file cannot be written as planned. It is left as it was.</exception>
    public void Write() => WriteAll([this]);

    /// <summary>
    /// Writes the files with their planned edits, each in the encoding it was read in, so that a run changes all of
    /// them or says exactly which (#264):
    /// <list type="bullet">
    /// <item>nothing is written unless every file can be: one that is read-only, in use, gone, or changed on disk
    /// since it was read stops the run before the first write;</item>
    /// <item>each file is written beside the original and then put in its place, so an interrupted run leaves a
    /// file as it was or as it should be, never cut short;</item>
    /// <item>if putting a file in place still fails, the error lists the files that were written and the ones that
    /// were not.</item>
    /// </list>
    /// </summary>
    /// <exception cref="ToolException">A file cannot be written as planned.</exception>
    public static void WriteAll(IReadOnlyList<SourceFile> files)
    {
        // Encoded before anything is opened: a character the encoding cannot hold leaves every file as it was.
        var contents = files.Select(f => (File: f, Bytes: f.Encode())).ToList();

        var problems = WriteProblems(files);
        if (problems.Count > 0)
            throw new ToolException($"Nothing was written. {string.Join(" ", problems)}");

        // Written in full beside the originals first: a disk that fills up, or a directory that cannot be written
        // to, stops the run while every original is still untouched.
        var written = new List<(SourceFile File, string Temporary)>();
        try
        {
            foreach (var (file, bytes) in contents)
            {
                var temporary = $"{file.Path}.{Guid.NewGuid():N}.tmp";
                written.Add((file, temporary));
                File.WriteAllBytes(temporary, bytes);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Discard(written.Select(w => w.Temporary));
            throw new ToolException($"Nothing was written. {written[^1].File.Path} could not be written beside the original: {ex.Message}", ex);
        }

        for (var i = 0; i < written.Count; i++)
        {
            var (file, temporary) = written[i];
            try
            {
                // The new file takes the original's place in one step, and keeps its attributes and permissions.
                if (!OperatingSystem.IsWindows())
                    File.SetUnixFileMode(temporary, File.GetUnixFileMode(file.Path));
                File.Replace(temporary, file.Path, destinationBackupFileName: null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Discard(written.Skip(i).Select(w => w.Temporary));
                var done = written.Take(i).Select(w => w.File.Path).ToList();
                var left = written.Skip(i).Select(w => w.File.Path);
                throw new ToolException(
                    $"{file.Path} could not be written: {ex.Message} " +
                    $"{(done.Count == 0 ? "No file was changed." : $"Already written: {string.Join(", ", done)}.")} Not written: {string.Join(", ", left)}.", ex);
            }
        }
    }

    /// <summary>
    /// Why each file that cannot be written cannot be, one sentence a file: it is gone, has changed on disk since it
    /// was read (writing would undo that change), is read-only, or cannot be opened for writing. Empty when all can.
    /// </summary>
    public static IReadOnlyList<string> WriteProblems(IEnumerable<SourceFile> files)
    {
        var problems = new List<string>();
        foreach (var file in files)
        {
            try
            {
                if (!File.Exists(file.Path))
                    problems.Add($"{file.Path} no longer exists.");
                else if (file.Original is { } original && !File.ReadAllBytes(file.Path).AsSpan().SequenceEqual(original))
                    problems.Add($"{file.Path} has changed on disk since it was read: run again to work from the file as it is now.");
                else if (File.GetAttributes(file.Path).HasFlag(FileAttributes.ReadOnly))
                    problems.Add($"{file.Path} is read-only.");
                else
                    File.Open(file.Path, FileMode.Open, FileAccess.Write, FileShare.None).Dispose();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problems.Add($"{file.Path} cannot be written: {ex.Message}");
            }
        }

        return problems;
    }

    private static void Discard(IEnumerable<string> temporaries)
    {
        foreach (var temporary in temporaries)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Left behind beside the original; the error being reported is the one that matters.
            }
        }
    }

    private byte[] Encode()
    {
        var encoding = Text.Encoding ?? StrictUtf8;
        try
        {
            return [.. encoding.GetPreamble(), .. encoding.GetBytes(Edited().ToString())];
        }
        catch (EncoderFallbackException)
        {
            throw new ToolException($"{Path} is in {encoding.WebName}, which cannot hold a character the edit adds. Save the file as UTF-8 and run again.");
        }
    }

    // The planned edits add a character the file's encoding cannot hold (an option's label in a file that is not Unicode).
    private string? EncodingProblem()
    {
        if (Text.Encoding is not { } encoding)
            return null;

        try
        {
            encoding.GetByteCount(Edited().ToString());
            return null;
        }
        catch (EncoderFallbackException)
        {
            return $"the file is in {encoding.WebName}, which cannot hold a character the edit adds (save the file as UTF-8)";
        }
    }

    /// <summary>
    /// The planned edits in the order of the file, as one edit a span: insertions at the same position keep the
    /// order they were planned in.
    /// </summary>
    public List<TextChange> PlannedChanges()
        => [.. Changes
            .Select((c, i) => (Change: c, Order: i))
            .GroupBy(c => c.Change.Span)
            .Select(g => new TextChange(g.Key, string.Concat(g.OrderBy(c => c.Order).Select(c => c.Change.NewText))))
            .OrderBy(c => c.Span.Start)
            .ThenBy(c => c.Span.Length)];

    /// <summary>The file with the planned edits; see <see cref="PlannedChanges"/>.</summary>
    public SourceText Edited() => Text.WithChanges(PlannedChanges());

    /// <summary>The planned edits as a diff that names the file <paramref name="name"/>.</summary>
    public string Diff(string name) => UnifiedDiff.Create(name.Replace('\\', '/'), Text, PlannedChanges());

    /// <summary>Records that the planned edits give <paramref name="property"/> an attribute, or a type.</summary>
    public void Expect(PropertyDeclarationSyntax property, string? attribute = null, string? type = null)
    {
        if (property.Parent is TypeDeclarationSyntax declaring)
            Expected.Add(new ExpectedEdit(SourceFixer.SourceName(declaring), property.Identifier.ValueText, property.Identifier.SpanStart, attribute, type));
    }

    /// <summary>Where a position of the file as it was read is in the edited file: moved by every edit that ends at or before it.</summary>
    public int Mapped(int position)
        => position + Changes.Where(c => c.Span.End <= position).Sum(c => (c.NewText?.Length ?? 0) - c.Span.Length);

    /// <summary>The file as the planned edits leave it, parsed as it was read.</summary>
    public SyntaxTree EditedTree() => CSharpSyntaxTree.ParseText(Edited(), (CSharpParseOptions)Tree.Options, Path);

    /// <summary>
    /// Checks the file as the planned edits leave it, before it is written: its encoding must hold every character
    /// of it, it must parse with no more syntax errors than it had, and every attribute and type the edits were to
    /// give a property must be on that property, once. Returns what is wrong, or <see langword="null"/>. Whether the
    /// result compiles is <see cref="ModelSemantics.CompileProblem"/>'s to say: that takes the whole project.
    /// </summary>
    public string? Verify()
    {
        if (EncodingProblem() is { } unwritable)
            return unwritable;

        var edited = EditedTree();
        var before = Tree.GetDiagnostics().Count(d => d.Severity == DiagnosticSeverity.Error);
        var errors = edited.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
        if (errors.Count > before)
        {
            var first = errors.FirstOrDefault(e => !Tree.GetDiagnostics().Any(d => d.Id == e.Id && d.GetMessage(CultureInfo.InvariantCulture) == e.GetMessage(CultureInfo.InvariantCulture))) ?? errors[0];
            return $"it would not parse (line {first.Location.GetLineSpan().StartLinePosition.Line + 1}: {first.GetMessage(CultureInfo.InvariantCulture)})";
        }

        // The property the edit was for is the one at its place, moved by the edits before it. Found by name, as
        // the fixer finds it, the check agreed with the fixer whenever the fixer took the wrong member (#265).
        var root = edited.GetRoot();
        foreach (var expected in Expected)
        {
            var name = $"{expected.Type}.{expected.Property}";
            var token = root.FindToken(Math.Min(Mapped(expected.Position), root.FullSpan.End));
            if (token.Parent is not PropertyDeclarationSyntax property || property.Identifier != token || token.ValueText != expected.Property)
                return $"{name} would not be where it was";

            if (expected.Attribute is { } attribute)
            {
                var count = property.AttributeLists.SelectMany(l => l.Attributes).Count(a => SourceFixer.IsNamed(a, attribute));
                if (count == 0)
                    return $"[{attribute}] would not be on {name}";

                // Every attribute the tool adds is allowed once, but for a lookup's targets: a second does not compile.
                if (count > 1 && attribute != "DataverseLookupTarget")
                    return $"[{attribute}] would be on {name} {count} times";
            }

            if (expected.PropertyType is { } type && property.Type.ToString() != type)
                return $"{name} would not be a {type}";
        }

        return null;
    }

    /// <summary>
    /// Whether an edit of <paramref name="span"/> would collide with one already planned. Insertions at the same position
    /// do not collide (they are applied in order), nor does an insertion at either end of a replacement.
    /// </summary>
    public bool Overlaps(TextSpan span) => Changes.Any(c =>
        c.Span.Length > 0 && span.Length > 0 ? c.Span.OverlapsWith(span)
        : c.Span.Length > 0 ? c.Span.Start < span.Start && span.Start < c.Span.End
        : span.Length > 0 && span.Start < c.Span.Start && c.Span.Start < span.End);
}

/// <summary>
/// Turns <see cref="SchemaFix"/>es into edits of the models' attributes. Only string-literal arguments are changed and
/// new attributes go on their own line with the indentation of the line they follow, so a fix never reformats code.
/// </summary>
internal sealed class SourceFixer
{
    private const string DataverseNamespace = "Dataverse.Fluent";

    // The finding was read from an assembly built before the source was last changed (fix --no-build after an edit):
    // the attribute a fix would add is there, and a second one does not compile (#256).
    private const string AlreadyInSource = "the source already has it: the finding is from a build older than the source. Build the project and run again.";

    private readonly Dictionary<string, SourceFile> _files;
    private readonly IReadOnlyList<string> _globalUsings;
    private ModelSemantics? _semantics;

    private SourceFixer(Dictionary<string, SourceFile> files, IReadOnlyList<string>? globalUsings = null)
    {
        _files = files;
        _globalUsings = globalUsings ?? [];
    }

    // The source as the compiler reads it, with the project's global usings: what a name binds to where a fix writes it.
    private ModelSemantics Semantics => _semantics ??= ModelSemantics.Create([.. _files.Values], _globalUsings, NullableContextOptions.Disable);

    /// <summary>
    /// Reads the files. <paramref name="globalUsings"/> are the project's, which decide whether an attribute or a type
    /// that a fix writes is qualified. <paramref name="options"/> are its preprocessor symbols and
    /// language version, which decide the branch of an <c>#if</c> that is read.
    /// </summary>
    public static SourceFixer Load(IEnumerable<string> paths, IReadOnlyList<string>? globalUsings = null, CSharpParseOptions? options = null)
    {
        var files = new Dictionary<string, SourceFile>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths.Distinct(StringComparer.OrdinalIgnoreCase))
            files[path] = SourceFile.Read(path, options);

        return new SourceFixer(files, globalUsings);
    }

    public static SourceFixer FromSource(params (string Path, string Text)[] sources)
        => FromSource([], sources);

    public static SourceFixer FromSource(IReadOnlyList<string> globalUsings, params (string Path, string Text)[] sources)
        => new(sources.ToDictionary(s => s.Path, s => SourceFile.Parse(s.Path, s.Text), StringComparer.OrdinalIgnoreCase), globalUsings);

    public static SourceFixer FromSource(CSharpParseOptions options, params (string Path, string Text)[] sources)
        => new(sources.ToDictionary(s => s.Path, s => SourceFile.Parse(s.Path, s.Text, options), StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Plans the fix of each finding that has one. A fix that changes a property's type is made only with
    /// <paramref name="changeTypes"/>: it can break code that uses the property, which no attribute change can.
    /// </summary>
    public FixPlan Plan(IEnumerable<SchemaFinding> findings, bool changeTypes = false)
    {
        // A property inherited by several models is reported for each of them, and its fix is one edit of the class
        // that declares it: the edit is made once, and every finding it corrects shares the outcome.
        var outcomes = new List<FixOutcome>();
        var made = new Dictionary<(Type Declaring, string? Property, string Code, string Fix), FixOutcome>();
        var fixedFor = new Dictionary<(Type Declaring, string Property), Type>();
        foreach (var finding in findings.Where(f => f.Fix is not null))
        {
            // Base<Guid> and Base<int> are one declaration, Base<TKey>.
            var declaring = Definition(finding.DeclaringModel);
            var key = (declaring, finding.Property?.Name, finding.Code, finding.Fix!.Description);
            if (made.TryGetValue(key, out var same))
            {
                outcomes.Add(same with { Finding = finding });
                continue;
            }

            if (finding.Property is not null && finding.DeclaringModel != finding.Model)
            {
                // The models that inherit the property are mapped to tables that need different changes to it, and
                // the one declaration can hold only one of them.
                if (fixedFor.TryGetValue((declaring, finding.Property.Name), out var other) && other != finding.Model)
                {
                    outcomes.Add(new FixOutcome(finding, null,
                        $"{SourceName(declaring)}.{finding.Property.Name} is inherited by {SourceName(other)} as well, which needs a different change to it."));
                    continue;
                }

                fixedFor[(declaring, finding.Property.Name)] = finding.Model;
            }

            var (file, reason) = finding.Fix.Kind == SchemaFixKind.SetType && !changeTypes
                ? (null, "it changes the property's type, which can break code that uses it: run fix with --change-types to make it.")
                : Apply(finding);
            outcomes.Add(made[key] = new FixOutcome(finding, file?.Path, reason));
        }

        return new FixPlan(_files, outcomes);
    }

    /// <summary>Writes the edited files, all of them or none; see <see cref="SourceFile.WriteAll"/>.</summary>
    public static void Write(FixPlan plan) => SourceFile.WriteAll([.. plan.Changed]);

    // ───────── Locating the model ─────────

    private (SourceFile? File, string? Reason) Apply(SchemaFinding finding)
    {
        var fix = finding.Fix!;
        // An inherited property is changed where it is declared.
        var declaring = Definition(finding.DeclaringModel);
        var name = SourceName(declaring);
        var declarations = FindType(declaring);
        if (declarations.Count == 0)
        {
            return (null, _files.Values.Any(f => Inactive<BaseTypeDeclarationSyntax>(f.Tree.GetRoot()).Any(t => MetadataName(t) == declaring.Name))
                ? $"{name} is declared in code that is not compiled: an #if leaves it out for the framework and configuration that were read."
                : $"{name} is not declared in the project's source.");
        }

        if (fix.Kind == SchemaFixKind.SetEntitySet)
            return SetEntitySet(declarations, fix);

        if (fix.Kind == SchemaFixKind.SetLogicalName)
            return SetLogicalName(declarations, fix);

        if (finding.Property is null)
            return (null, "the finding names no property.");

        // Not an explicit interface implementation of the same name (string? INamed.Name => Name;): the library maps
        // the class's own property, and an attribute on the other does nothing.
        var found = declarations
            .SelectMany(d => d.Type.Members.OfType<PropertyDeclarationSyntax>().Select(p => (d.File, Property: p)))
            .FirstOrDefault(p => p.Property.ExplicitInterfaceSpecifier is null && p.Property.Identifier.ValueText == finding.Property.Name);
        if (found.Property is null)
        {
            return (null, declarations.Any(d => Inactive<PropertyDeclarationSyntax>(d.Type).Any(p => p.ExplicitInterfaceSpecifier is null && p.Identifier.ValueText == finding.Property.Name))
                ? $"{name}.{finding.Property.Name} is declared in code that is not compiled: an #if leaves it out for the framework and configuration that were read."
                : $"{name}.{finding.Property.Name} is not declared in the project's source.");
        }

        var (file, property) = found;
        var reason = fix.Kind switch
        {
            SchemaFixKind.SetLookupTargetEntitySet => WithAttribute(file, property, "DataverseLookup", a => ReplaceStringArgument(file, a, 1, fix.EntitySet!)),
            SchemaFixKind.SetLookupNavigationProperty => WithAttribute(file, property, "DataverseLookup", a => SetNamedArgument(file, a, "NavigationProperty", fix.NavigationProperty!)),
            SchemaFixKind.AddLookupTargets => AddLookupTargets(file, property, fix),
            SchemaFixKind.SetLookupTarget => SetLookupTarget(file, property, fix),
            SchemaFixKind.SetReadOnly => SetReadOnly(file, property, fix.ReadOnlyFor),
            SchemaFixKind.MapAsLookup => MapAsLookup(file, property, fix),
            SchemaFixKind.SetType => SetType(file, property, fix),
            _ => $"the tool cannot apply a {fix.Kind} fix."
        };

        return (file, reason);
    }

    /// <summary>
    /// Every declaration of the type (several for a partial class), matched by namespace, nesting and the number of
    /// type parameters of the type and of each type around it: <c>A&lt;T&gt;</c> is not <c>A</c>.
    /// </summary>
    private List<(SourceFile File, TypeDeclarationSyntax Type)> FindType(Type type)
    {
        var wanted = (type.FullName ?? type.Name).Replace('+', '.');
        var matches = new List<(SourceFile, TypeDeclarationSyntax)>();
        foreach (var file in _files.Values)
        {
            foreach (var declaration in file.Tree.GetRoot().DescendantNodes().OfType<TypeDeclarationSyntax>())
            {
                if (MetadataName(declaration) == wanted)
                    matches.Add((file, declaration));
            }
        }

        return matches;
    }

    // The type as it is declared: Base<Guid>, which a model inherits from, is declared as Base<TKey>.
    private static Type Definition(Type type) => type.IsGenericType ? type.GetGenericTypeDefinition() : type;

    /// <summary>The type's name as its source writes it: <c>Base&lt;TKey&gt;</c>, where the runtime has <c>Base`1</c>.</summary>
    private static string SourceName(Type type)
    {
        var tick = type.Name.IndexOf('`', StringComparison.Ordinal);
        if (tick < 0)
            return type.Name;

        // A nested type lists the parameters of the types around it first; its own are the last ones.
        var own = int.Parse(type.Name[(tick + 1)..], CultureInfo.InvariantCulture);
        return $"{type.Name[..tick]}<{string.Join(", ", type.GetGenericArguments()[^own..].Select(a => a.Name))}>";
    }

    /// <summary>The declared type's name as its source writes it, with its type parameters.</summary>
    internal static string SourceName(TypeDeclarationSyntax declaration)
        => declaration.Identifier.ValueText + declaration.TypeParameterList?.ToString();

    // The declarations in the text an #if leaves out under the node, read as code. That text is a fragment, without
    // the namespace or class around it, so a declaration in it is known by its own name only.
    private static IEnumerable<T> Inactive<T>(SyntaxNode node)
        where T : SyntaxNode
        => node.DescendantTrivia()
            .Where(t => t.IsKind(SyntaxKind.DisabledTextTrivia))
            .SelectMany(t => CSharpSyntaxTree.ParseText(t.ToString()).GetRoot().DescendantNodes().OfType<T>());

    /// <summary>
    /// The declared type's full name as the runtime gives it, with nested types joined by a dot: each generic type
    /// carries the number of its own type parameters (<c>App.Outer`1.Inner</c>).
    /// </summary>
    internal static string MetadataName(BaseTypeDeclarationSyntax declaration)
    {
        static string Part(BaseTypeDeclarationSyntax type)
            => type is TypeDeclarationSyntax { TypeParameterList.Parameters.Count: > 0 and var arity }
                ? string.Create(CultureInfo.InvariantCulture, $"{type.Identifier.ValueText}`{arity}")
                : type.Identifier.ValueText;

        var parts = new List<string> { Part(declaration) };
        for (var node = declaration.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case TypeDeclarationSyntax parent:
                    parts.Add(Part(parent));
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    parts.Add(ns.Name.ToString());
                    break;
            }
        }

        parts.Reverse();
        return string.Join(".", parts);
    }

    /// <summary>The declared type's full name as its source reads, without type parameters: what the user names it by.</summary>
    internal static string FullName(BaseTypeDeclarationSyntax declaration)
    {
        var parts = new List<string> { declaration.Identifier.ValueText };
        for (var node = declaration.Parent; node is not null; node = node.Parent)
        {
            switch (node)
            {
                case TypeDeclarationSyntax parent:
                    parts.Add(parent.Identifier.ValueText);
                    break;
                case BaseNamespaceDeclarationSyntax ns:
                    parts.Add(ns.Name.ToString());
                    break;
            }
        }

        parts.Reverse();
        return string.Join(".", parts);
    }

    // ───────── Fixes ─────────

    private static (SourceFile? File, string? Reason) SetLogicalName(List<(SourceFile File, TypeDeclarationSyntax Type)> declarations, SchemaFix fix)
    {
        foreach (var (file, type) in declarations)
        {
            if (FindAttribute(type.AttributeLists, "DataverseEntity") is { } entity)
                return (file, ReplaceStringArgument(file, entity, 0, fix.LogicalName!));
        }

        return (declarations[0].File, "the model has no [DataverseEntity] attribute in source (is it mapped by a resolver?).");
    }

    private static (SourceFile? File, string? Reason) SetEntitySet(List<(SourceFile File, TypeDeclarationSyntax Type)> declarations, SchemaFix fix)
    {
        foreach (var (file, type) in declarations)
        {
            if (FindAttribute(type.AttributeLists, "DataverseEntity") is { } entity)
                return (file, ReplaceStringArgument(file, entity, 1, fix.EntitySet!));
            if (FindAttribute(type.AttributeLists, "EntitySet") is { } entitySet)
                return (file, ReplaceStringArgument(file, entitySet, 0, fix.EntitySet!));
        }

        return (declarations[0].File, "the model has no [DataverseEntity] or [EntitySet] attribute in source (is it mapped by a resolver?).");
    }

    private static string? AddLookupTargets(SourceFile file, PropertyDeclarationSyntax property, SchemaFix fix)
    {
        var lookup = FindAttribute(property.AttributeLists, "DataverseLookup");
        if (lookup is null)
            return "the property has no [DataverseLookup] attribute in source.";

        // An override without targets of its own keeps the overridden property's; one added here would replace them all.
        if (property.Modifiers.Any(SyntaxKind.OverrideKeyword) && !property.AttributeLists.Any(l => l.Attributes.Any(a => IsNamed(a, "DataverseLookupTarget"))))
            return "the property overrides one whose [DataverseLookupTarget] attributes it keeps: add the target to the overridden property.";

        // A table the property already names is not added again.
        var named = property.AttributeLists.SelectMany(l => l.Attributes)
            .Where(a => IsNamed(a, "DataverseLookupTarget"))
            .Select(a => StringArgument(a, 0))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var targets = fix.Targets.Where(t => !named.Contains(t.LogicalName)).ToList();
        if (targets.Count == 0)
            return AlreadyInSource;

        // After the last target, or after the lookup when it has none yet.
        var anchor = property.AttributeLists.LastOrDefault(l => l.Attributes.Any(a => IsNamed(a, "DataverseLookupTarget")))
            ?? (AttributeListSyntax)lookup.Parent!;
        foreach (var target in targets)
        {
            var text = $"{Qualifier(lookup)}DataverseLookupTarget({Literal(target.LogicalName)}, {Literal(target.EntitySet)}, {Literal(target.NavigationProperty)})";
            if (InsertLineAfter(file, anchor, $"[{text}]") is { } reason)
                return reason;
        }

        return null;
    }

    private static string? SetLookupTarget(SourceFile file, PropertyDeclarationSyntax property, SchemaFix fix)
    {
        var target = property.AttributeLists.SelectMany(l => l.Attributes)
            .Where(a => IsNamed(a, "DataverseLookupTarget"))
            .FirstOrDefault(a => StringArgument(a, 0) is { } name && string.Equals(name, fix.TargetLogicalName, StringComparison.OrdinalIgnoreCase));
        if (target is null)
            return $"no [DataverseLookupTarget(\"{fix.TargetLogicalName}\", ...)] with a string literal table name was found.";
        if (StringArgument(target, 1) is null || StringArgument(target, 2) is null)
            return $"the entity set and navigation property of [{target.Name}(\"{fix.TargetLogicalName}\", ...)] are not both string literals.";

        // Both arguments are literals, so both edits apply (or neither, when they collide with another fix).
        return ReplaceStringArgument(file, target, 1, fix.EntitySet!) ?? ReplaceStringArgument(file, target, 2, fix.NavigationProperty!);
    }

    private string? SetReadOnly(SourceFile file, PropertyDeclarationSyntax property, DataverseOperation operations)
    {
        if (FindAttribute(property.AttributeLists, "DataverseReadOnly") is { } existing)
        {
            var value = $"{Qualifier(existing)}DataverseOperation.{OperationName(operations)}";
            if (existing.ArgumentList is { } arguments)
                return Change(file, arguments.Span, $"({value})");

            return Change(file, new TextSpan(existing.Span.End, 0), $"({value})");
        }

        var qualifier = QualifierFor(property);
        var attribute = $"[{qualifier}DataverseReadOnly({qualifier}DataverseOperation.{OperationName(operations)})]";
        return InsertLinesBefore(file, property, [attribute]);
    }

    private string? MapAsLookup(SourceFile file, PropertyDeclarationSyntax property, SchemaFix fix)
    {
        // The finding is for a property mapped as a column. One that has the attribute is a lookup in the source.
        if (FindAttribute(property.AttributeLists, "DataverseLookup") is not null)
            return AlreadyInSource;

        // The property reads the lookup by its value name (DVS028), or is mapped as a column under the lookup's own
        // name (DVS027), in an attribute or by its own name.
        var valueName = $"_{fix.LookupLogicalName}_value";
        var mappings = property.AttributeLists.SelectMany(l => l.Attributes)
            .Where(a => IsNamed(a, "JsonPropertyName") || IsNamed(a, "DataverseColumn")).ToList();
        var mapped = mappings.FirstOrDefault(a => StringArgument(a, 0) is { } name && (name == valueName || name == fix.LookupLogicalName));
        if (mapped is null && mappings.Count > 0)
            return $"no [JsonPropertyName] or [DataverseColumn] with the string literal \"{valueName}\" or \"{fix.LookupLogicalName}\" was found.";

        var navigation = fix.NavigationProperty == fix.LookupLogicalName ? "" : $", NavigationProperty = {Literal(fix.NavigationProperty!)}";
        var replacement = $"{QualifierFor(property)}DataverseLookup({Literal(fix.LookupLogicalName!)}, {Literal(fix.EntitySet!)}{navigation})";
        if (mapped is not null)
        {
            if (Change(file, mapped.Span, replacement) is { } conflict)
                return conflict;

            return fix.ReadOnlyFor == DataverseOperation.None ? null : SetReadOnly(file, property, fix.ReadOnlyFor);
        }

        // Mapped by its own name: the attribute is added, after the read-only marker when that is added too.
        if (fix.ReadOnlyFor != DataverseOperation.None && SetReadOnly(file, property, fix.ReadOnlyFor) is { } problem)
            return problem;

        return InsertLinesBefore(file, property, [$"[{replacement}]"]);
    }

    // The type as the fix gives it (Guid?), qualified with System. where the file does not import it.
    private string? SetType(SourceFile file, PropertyDeclarationSyntax property, SchemaFix fix)
    {
        var name = fix.ClrType!.TrimEnd('?');
        var system = name is nameof(Guid) or nameof(DateTime) or nameof(DateOnly) ? Semantics.SystemQualifier(property.Type, name) : "";
        var type = system + fix.ClrType;
        if (InitializerProblem(property, type) is { } initializer)
            return $"{initializer}: change the type and the initializer by hand.";

        if (ChangeType(file, property, type, out _) is { } conflict)
            return conflict;

        file.Expect(property, type: type);
        return null;
    }

    /// <summary>What a type change does with the property's initializer.</summary>
    private enum InitializerFate
    {
        /// <summary>There is none, or it compiles with the new type as it is.</summary>
        Kept,

        /// <summary>It only stood for "no value" in the old type (<c>= ""</c>, <c>= null!</c>): it goes with the type.</summary>
        Removed,

        /// <summary>It gives a value of the old type that the tool cannot rewrite.</summary>
        Blocks
    }

    private static InitializerFate FateOfInitializer(PropertyDeclarationSyntax property, string type)
    {
        if (property.Initializer is not { Value: var value })
            return InitializerFate.Kept;

        // Made nullable (int -> int?): what initialized the type still does.
        if (type == property.Type + "?")
            return InitializerFate.Kept;

        if (value is PostfixUnaryExpressionSyntax suppressed && suppressed.IsKind(SyntaxKind.SuppressNullableWarningExpression))
            value = suppressed.Operand;
        if (value is PrefixUnaryExpressionSyntax signed && (signed.IsKind(SyntaxKind.UnaryMinusExpression) || signed.IsKind(SyntaxKind.UnaryPlusExpression)))
            value = signed.Operand;

        return value is LiteralExpressionSyntax or DefaultExpressionSyntax
            || value is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Empty", Expression: var owner } && owner.ToString() is "string" or "String" or "System.String"
            ? InitializerFate.Removed
            : InitializerFate.Blocks;
    }

    /// <summary>
    /// Why the property's type cannot be changed to <paramref name="type"/>, or <see langword="null"/> when it can: an
    /// initializer that gives a value of the old type (<c>= Defaults.Id</c>) would no longer compile, and the tool does
    /// not know what to write in its place (#260).
    /// </summary>
    internal static string? InitializerProblem(PropertyDeclarationSyntax property, string type)
        => FateOfInitializer(property, type) == InitializerFate.Blocks
            ? $"its initializer, {property.Initializer!.ToString().Trim()}, was written for {property.Type} and would not compile with {type}"
            : null;

    /// <summary>
    /// Changes the property's type, and removes with it an initializer that only stood for "no value" in the old type
    /// (a literal, <c>string.Empty</c>, <c>default</c>, <c>null!</c>): left behind, <c>Guid? Id { get; set; } = "";</c>
    /// does not compile. Both edits are made, or neither. Ask <see cref="InitializerProblem"/> first.
    /// </summary>
    internal static string? ChangeType(SourceFile file, PropertyDeclarationSyntax property, string type, out bool initializerRemoved)
    {
        initializerRemoved = FateOfInitializer(property, type) == InitializerFate.Removed;
        if (!initializerRemoved)
            return Change(file, property.Type.Span, type);

        // From the end of what precedes the '=' to the end of the ';' that closes the initializer.
        var initializer = TextSpan.FromBounds(property.Initializer!.EqualsToken.GetPreviousToken().Span.End, property.SemicolonToken.Span.End);
        if (file.Overlaps(initializer))
            return "it conflicts with another fix to the same code.";

        if (Change(file, property.Type.Span, type) is { } conflict)
            return conflict;

        file.Changes.Add(new TextChange(initializer, ""));
        return null;
    }

    private static string? WithAttribute(SourceFile file, PropertyDeclarationSyntax property, string name, Func<AttributeSyntax, string?> edit)
        => FindAttribute(property.AttributeLists, name) is { } attribute ? edit(attribute) : $"the property has no [{name}] attribute in source.";

    private static string? ReplaceStringArgument(SourceFile file, AttributeSyntax attribute, int position, string value)
    {
        var arguments = attribute.ArgumentList?.Arguments.Where(a => a.NameEquals is null && a.NameColon is null).ToList() ?? [];
        if (position >= arguments.Count)
            return $"[{attribute.Name}] has no argument {position + 1}.";
        if (arguments[position].Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
            return $"argument {position + 1} of [{attribute.Name}] is not a string literal.";

        return Change(file, literal.Span, Literal(value));
    }

    private static string? SetNamedArgument(SourceFile file, AttributeSyntax attribute, string name, string value)
    {
        if (attribute.ArgumentList is not { } arguments)
            return $"[{attribute.Name}] has no argument list.";

        var named = arguments.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == name);
        if (named is null)
            return Change(file, new TextSpan(arguments.CloseParenToken.SpanStart, 0), $"{(arguments.Arguments.Count > 0 ? ", " : "")}{name} = {Literal(value)}");
        if (named.Expression is not LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal)
            return $"{name} of [{attribute.Name}] is not a string literal.";

        return Change(file, literal.Span, Literal(value));
    }

    // ───────── Text edits ─────────

    internal static string? Change(SourceFile file, TextSpan span, string text)
    {
        if (file.Overlaps(span))
            return "it conflicts with another fix to the same code.";

        file.Changes.Add(new TextChange(span, text));
        return null;
    }

    /// <summary>
    /// Inserts <paramref name="code"/> on a new line after the line that holds <paramref name="node"/>, indented like it.
    /// When more code follows the node on its line (attributes written on the property's own line), the new line would
    /// land after that code, so <paramref name="code"/> goes right after the node instead.
    /// </summary>
    private static string? InsertLineAfter(SourceFile file, SyntaxNode node, string code)
    {
        var line = file.Text.Lines.GetLineFromPosition(node.Span.End);
        var next = node.GetLastToken().GetNextToken();
        if (!next.IsKind(SyntaxKind.None) && next.SpanStart < line.End)
            return Change(file, new TextSpan(node.Span.End, 0), " " + code);


        var newline = NewLine(file, line);
        if (line.EndIncludingLineBreak == line.End)
            return Change(file, new TextSpan(line.End, 0), newline + Indentation(file, node) + code);

        return Change(file, new TextSpan(line.EndIncludingLineBreak, 0), Indentation(file, node) + code + newline);
    }

    /// <summary>
    /// Inserts each of <paramref name="code"/> on a new line before the property's first attribute (or its declaration).
    /// When other code precedes the property on its line (a class written on one line), a new line would land before
    /// that code, so <paramref name="code"/> goes right before the property instead.
    /// </summary>
    internal static string? InsertLinesBefore(SourceFile file, PropertyDeclarationSyntax property, IReadOnlyList<string> code)
    {
        var first = property.GetFirstToken();
        var line = file.Text.Lines.GetLineFromPosition(first.SpanStart);
        string? problem;
        if (!string.IsNullOrWhiteSpace(file.Text.ToString(TextSpan.FromBounds(line.Start, first.SpanStart))))
        {
            problem = Change(file, new TextSpan(first.SpanStart, 0), string.Concat(code.Select(c => c + " ")));
        }
        else
        {
            var indentation = Indentation(file, first.Parent!);
            var newline = NewLine(file, line);
            problem = Change(file, new TextSpan(line.Start, 0), string.Concat(code.Select(c => indentation + c + newline)));
        }

        if (problem is null)
        {
            // Each line is one attribute, "[Namespace.Name(arguments)]": the edit must leave it on this property.
            foreach (var attribute in code)
            {
                var name = attribute.TrimStart('[').Split('(', ']')[0];
                file.Expect(property, attribute: name[(name.LastIndexOf('.') + 1)..]);
            }
        }

        return problem;
    }

    internal static string Indentation(SourceFile file, SyntaxNode node)
    {
        var line = file.Text.Lines.GetLineFromPosition(node.SpanStart);
        var text = file.Text.ToString(line.Span);
        return text[..(text.Length - text.TrimStart().Length)];
    }

    // The line break the file uses: the line's own, or the first line's when the line has none.
    internal static string NewLine(SourceFile file, TextLine line)
    {
        if (line.EndIncludingLineBreak > line.End)
            return file.Text.ToString(TextSpan.FromBounds(line.End, line.EndIncludingLineBreak));

        var first = file.Text.Lines[0];
        return first.EndIncludingLineBreak > first.End ? file.Text.ToString(TextSpan.FromBounds(first.End, first.EndIncludingLineBreak)) : Environment.NewLine;
    }

    // ───────── Attributes ─────────

    internal static AttributeSyntax? FindAttribute(SyntaxList<AttributeListSyntax> lists, string name)
        => lists.SelectMany(l => l.Attributes).FirstOrDefault(a => IsNamed(a, name));

    internal static bool IsNamed(AttributeSyntax attribute, string name)
    {
        var simple = attribute.Name switch
        {
            QualifiedNameSyntax q => q.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax a => a.Name.Identifier.ValueText,
            SimpleNameSyntax s => s.Identifier.ValueText,
            _ => attribute.Name.ToString()
        };
        return simple == name || simple == name + "Attribute";
    }

    internal static string? StringArgument(AttributeSyntax attribute, int position)
    {
        var arguments = attribute.ArgumentList?.Arguments.Where(a => a.NameEquals is null && a.NameColon is null).ToList() ?? [];
        return position < arguments.Count && arguments[position].Expression is LiteralExpressionSyntax { RawKind: (int)SyntaxKind.StringLiteralExpression } literal
            ? literal.Token.ValueText
            : null;
    }

    /// <summary>The namespace qualifier an attribute is written with ("Dataverse.Fluent." or ""), to write new code the same way.</summary>
    internal static string Qualifier(AttributeSyntax attribute)
        => attribute.Name is QualifiedNameSyntax q ? q.Left + "." : "";

    /// <summary>
    /// How to write a Dataverse.Fluent type on this property: like a Dataverse.Fluent attribute already on it or on
    /// its class, and otherwise with the least that binds there (nothing where the namespace is imported, in the file
    /// or by the project). An attribute of another namespace is not copied, whatever its name: the qualifier of
    /// [Contoso.Dataverse.Audited] is not ours.
    /// </summary>
    private string QualifierFor(PropertyDeclarationSyntax property)
    {
        var existing = property.AttributeLists.SelectMany(l => l.Attributes)
            .Concat(property.Ancestors().OfType<TypeDeclarationSyntax>().SelectMany(t => t.AttributeLists.SelectMany(l => l.Attributes)))
            .FirstOrDefault(Semantics.IsDataverseAttribute);
        return existing is not null ? Qualifier(existing) : Semantics.DataverseQualifier(property);
    }

    internal static string Literal(string value) => SymbolDisplay.FormatLiteral(value, quote: true);

    // CreateAndUpdate and All share a value, so ToString() may return either; the code base writes CreateAndUpdate.
    private static string OperationName(DataverseOperation operations) => operations switch
    {
        DataverseOperation.Create => nameof(DataverseOperation.Create),
        DataverseOperation.Update => nameof(DataverseOperation.Update),
        _ => nameof(DataverseOperation.CreateAndUpdate)
    };
}
