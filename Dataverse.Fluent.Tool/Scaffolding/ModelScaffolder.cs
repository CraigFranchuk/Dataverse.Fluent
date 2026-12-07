using System.Globalization;
using System.Text;
using Dataverse.Fluent.Schema;
using Dataverse.Fluent.Tool.Fixing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Dataverse.Fluent.Tool.Scaffolding;

/// <summary>One property (or model) that scaffolding changed, and how.</summary>
internal sealed record ScaffoldChange(string File, string Location, string Description, bool TypeChanged);

/// <summary>A model or property that scaffolding could not match to the environment.</summary>
internal sealed record ScaffoldMiss(string Location, string Message, string? Suggestion);

/// <summary>A model or property that scaffolding left as it is for <c>validate</c> to check, and why.</summary>
internal sealed record ScaffoldSkip(string Location, string Reason);

/// <summary>What a scaffold run did to a project's models.</summary>
internal sealed record ScaffoldResult(
    IReadOnlyList<SourceFile> Files,
    IReadOnlyList<ScaffoldChange> Changes,
    IReadOnlyList<ScaffoldMiss> Misses,
    IReadOnlyList<ScaffoldSkip> Skipped,
    int Models)
{
    public IEnumerable<SourceFile> Changed => Files.Where(f => f.Changes.Count > 0);
}

/// <summary>
/// Fills in the models of a project from the environment's metadata. A model is a class with
/// <c>[DataverseEntity]</c> or <c>[EntitySet]</c>; it does not have to compile yet. Its properties are read as the
/// library reads them: from every part of a partial class and from its base classes in the source, each edited in the
/// file that declares it. Each property without a mapping
/// is matched to a column by name and gets its mapping attribute, its read-only marker and, when its type cannot hold
/// the column, the type that can. A property that is already mapped only has its type and read-only marker checked.
/// </summary>
/// <param name="transport">The environment to read metadata from.</param>
/// <param name="nullable">The project's nullable context; a file can change it with <c>#nullable</c>, which is read at each property.</param>
/// <param name="enums">Whether to write an enum for each choice column.</param>
/// <param name="globalUsings">The project's global usings that are not in its source, such as its implicit usings.</param>
/// <param name="skip">Properties to leave alone, as <c>Model.Property</c> (the model's simple or full name).</param>
internal sealed class ModelScaffolder(
    IDataverseTransport transport,
    NullableContextOptions nullable,
    bool enums,
    IReadOnlyList<string>? globalUsings = null,
    IReadOnlyCollection<string>? skip = null)
{
    private readonly List<ScaffoldChange> _changes = [];
    private readonly List<ScaffoldMiss> _misses = [];
    private readonly List<ScaffoldSkip> _skipped = [];
    private readonly HashSet<string> _skipUsed = new(StringComparer.Ordinal);

    // The full names of the enums this run writes: a second one must not take the same name.
    private readonly HashSet<string> _newEnums = new(StringComparer.Ordinal);

    // The file of each syntax tree: a property is edited in the file that declares it.
    private readonly Dictionary<SyntaxTree, SourceFile> _files = [];

    // The tables of the models that have each class in their hierarchy. A base class with more than one is shared
    // by models that can need different mappings.
    private readonly Dictionary<ISymbol, SortedSet<string>> _tables = new(SymbolEqualityComparer.Default);

    // The properties already taken, by where they are: one inherited by several models of a table is scaffolded once.
    private readonly HashSet<(SyntaxTree Tree, int Start)> _taken = [];

    private ModelSemantics _semantics = null!;
    private PropertyClassifier _classifier = null!;

    public async Task<ScaffoldResult> ScaffoldAsync(IReadOnlyList<SourceFile> files, IReadOnlyList<string> typeNames, CancellationToken ct)
    {
        _semantics = ModelSemantics.Create(files, globalUsings ?? [], nullable);
        _classifier = new PropertyClassifier(_semantics);

        foreach (var file in files)
            _files.TryAdd(file.Tree, file);

        // A model is a type, not a declaration: the declaration with the attribute stands for every part of it.
        var types = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        var models = files
            .SelectMany(f => f.Tree.GetRoot(ct).DescendantNodes().OfType<TypeDeclarationSyntax>().Select(t => (File: f, Type: t)))
            .Where(m => Table(m.Type) is not null)
            .Select(m => (m.File, m.Type, Symbol: _semantics.Symbol(m.Type)))
            .Where(m => types.Add(m.Symbol))
            .ToList();

        // Of every model, not only the ones named: a base class is shared whether or not this run reads its models.
        foreach (var (_, type, symbol) in models)
        {
            var (_, logicalName, entitySet) = Table(type)!.Value;
            foreach (var (declared, _) in ModelSemantics.Hierarchy(symbol))
            {
                if (!_tables.TryGetValue(declared, out var tables))
                    _tables[declared] = tables = new SortedSet<string>(StringComparer.Ordinal);
                tables.Add(logicalName ?? entitySet!);
            }
        }

        foreach (var name in typeNames)
        {
            if (!models.Any(m => Matches(m.Type, name)))
                throw new ToolException($"No model named '{name}' with [DataverseEntity] or [EntitySet] in the project's source.");
        }

        if (typeNames.Count > 0)
            models = [.. models.Where(m => typeNames.Any(n => Matches(m.Type, n)))];

        foreach (var (file, type, symbol) in models)
            await ScaffoldModelAsync(file, type, symbol, ct).ConfigureAwait(false);

        // A mistyped name would skip nothing, and the property it was meant for would fail the run.
        var unknown = (skip ?? []).Where(s => !_skipUsed.Contains(s)).ToList();
        if (unknown.Count > 0)
        {
            throw new ToolException(
                $"--skip: {string.Join(", ", unknown.Select(s => $"'{s}'"))} {(unknown.Count == 1 ? "is not a property" : "are not properties")} " +
                "of a model that was read. Name a property as Model.Property.");
        }

        return new ScaffoldResult(files, _changes, _misses, _skipped, models.Count);
    }

    private static bool Matches(TypeDeclarationSyntax type, string name)
        => type.Identifier.ValueText == name || SourceFixer.FullName(type) == name;

    // The attribute that maps the type to a table, with the table's logical name or entity set.
    private (AttributeSyntax Attribute, string? LogicalName, string? EntitySet)? Table(TypeDeclarationSyntax type)
    {
        if (_semantics.FindAttribute(type.AttributeLists, "DataverseEntity") is { } entity && _semantics.StringArgument(entity, 0) is { Length: > 0 } logicalName)
            return (entity, logicalName, _semantics.StringArgument(entity, 1));
        if (_semantics.FindAttribute(type.AttributeLists, "EntitySet") is { } set && _semantics.StringArgument(set, 0) is { Length: > 0 } entitySet)
            return (set, null, entitySet);
        return null;
    }

    private async Task ScaffoldModelAsync(SourceFile file, TypeDeclarationSyntax type, INamedTypeSymbol symbol, CancellationToken ct)
    {
        var (attribute, logicalName, entitySet) = Table(type)!.Value;
        var className = type.Identifier.ValueText;

        var candidates = new List<(ModelProperty Declared, ClassifiedProperty Classified)>();
        var left = new List<ScaffoldSkip>();
        var shared = new List<(INamedTypeSymbol Base, List<string> Properties)>();
        var notEditable = new List<(TypeDeclarationSyntax Declaring, string Reason, List<string> Properties)>();
        foreach (var declared in ModelSemantics.Properties(symbol))
        {
            var property = declared.Property;
            var name = property.Identifier.ValueText;
            if (IsSkipped(type, declared.Declaring, name))
                continue;

            var classified = _classifier.Classify(property);
            if (classified.Role is PropertyRole.Unmapped or PropertyRole.Mapped)
            {
                // Models of different tables inherit it: the column, the type and the read-only marker one of them
                // needs can be wrong for another, so it is left and listed, as fix leaves such a property.
                if (declared.Base is { } @base && _tables[@base].Count > 1)
                {
                    if (shared.Count == 0 || !SymbolEqualityComparer.Default.Equals(shared[^1].Base, @base))
                        shared.Add((@base, []));
                    shared[^1].Properties.Add(name);
                }
                else if (_files[property.SyntaxTree].NotEditableBecause is { } reason)
                {
                    // A generated file, or a package's: listed, not filled in (#273).
                    if (notEditable.Count == 0 || notEditable[^1].Declaring != declared.Declaring)
                        notEditable.Add((declared.Declaring, reason, []));
                    notEditable[^1].Properties.Add(name);
                }
                else if (_taken.Add((property.SyntaxTree, property.SpanStart)))
                {
                    candidates.Add((declared, classified));
                }
            }
            else if (classified.Reason is { } reason)
            {
                left.Add(new ScaffoldSkip($"{declared.Declaring.Identifier.ValueText}.{name}", reason));
            }
        }

        foreach (var (@base, properties) in shared)
        {
            left.Add(new ScaffoldSkip(@base.Name,
                $"{string.Join(", ", properties)}: inherited by models of different tables ({string.Join(", ", _tables[@base])}), which can need different mappings"));
        }

        foreach (var (declaring, reason, properties) in notEditable)
            left.Add(new ScaffoldSkip(declaring.Identifier.ValueText, $"{string.Join(", ", properties)}: {reason}"));

        // The positional parameters of a record are properties to the library. Scaffold edits property declarations,
        // so they are listed, not filled in.
        foreach (var record in ModelSemantics.Hierarchy(symbol).SelectMany(h => h.Declarations).OfType<RecordDeclarationSyntax>())
        {
            var parameters = (record.ParameterList?.Parameters ?? default)
                .Select(p => p.Identifier.ValueText)
                .Where(p => !IsSkipped(type, record, p))
                .ToList();
            if (parameters.Count > 0)
            {
                left.Add(new ScaffoldSkip(record.Identifier.ValueText,
                    $"{string.Join(", ", parameters)}: positional parameters of a record are not filled in; declare them as properties to have them scaffolded"));
            }
        }

        var model = await DataverseModelScaffolder.ScaffoldAsync(transport, new ScaffoldRequest
        {
            LogicalName = logicalName,
            EntitySet = logicalName is null ? entitySet : null,
            Properties = [.. candidates.Select(c => new ScaffoldProperty(c.Classified.Name!, c.Classified.Type))],
            IncludeChoiceOptions = enums
        }, ct).ConfigureAwait(false);

        if (!model.TableFound)
        {
            _misses.Add(new ScaffoldMiss(className, model.Message!, model.Suggestion));
            return;
        }

        if (logicalName is not null && !string.Equals(entitySet, model.EntitySet, StringComparison.Ordinal))
        {
            if (file.NotEditableBecause is { } reason)
                left.Add(new ScaffoldSkip(className, $"its entity set \"{model.EntitySet}\" was not written: {reason}"));
            else
                SetEntitySet(file, attribute, className, entitySet, model.EntitySet!);
        }

        // A line about a base class is the same for each model that inherits from it: once is enough.
        _skipped.AddRange(left.Where(l => !_skipped.Contains(l)));

        // Written as the model's attribute is, in its declaration; elsewhere (another file may not import the
        // namespace) as the names resolve there.
        var qualifier = SourceFixer.Qualifier(attribute);
        var newEnums = new List<(TypeDeclarationSyntax Declaring, StringBuilder Text)>();
        for (var i = 0; i < candidates.Count; i++)
        {
            var (declared, classified) = candidates[i];
            var declaring = declared.Declaring;
            var written = newEnums.FirstOrDefault(e => e.Declaring.SyntaxTree == declaring.SyntaxTree && e.Declaring.Span == declaring.Span).Text;
            if (written is null)
                newEnums.Add((declaring, written = new StringBuilder()));

            var inModel = declaring.SyntaxTree == type.SyntaxTree && declaring.Span == type.Span;
            ScaffoldProperty(_files[declaring.SyntaxTree], declaring, classified, model.Properties[i],
                inModel ? qualifier : _semantics.DataverseQualifier(declared.Property), written);
        }

        // An enum is written after the declaration that holds its property.
        foreach (var (declaring, text) in newEnums.Where(e => e.Text.Length > 0))
            SourceFixer.Change(_files[declaring.SyntaxTree], new TextSpan(declaring.Span.End, 0), text.ToString());
    }

    // Whether --skip names the property, by the simple or full name of the model or of the class that declares it.
    private bool IsSkipped(TypeDeclarationSyntax model, TypeDeclarationSyntax declaring, string name)
    {
        if (skip is null || skip.Count == 0)
            return false;

        string[] owners = [model.Identifier.ValueText, SourceFixer.FullName(model), declaring.Identifier.ValueText, SourceFixer.FullName(declaring)];
        var matched = skip.Where(s => owners.Any(o => s == $"{o}.{name}")).ToList();
        _skipUsed.UnionWith(matched);
        return matched.Count > 0;
    }

    // Writes the table's entity set where it is missing or a string that differs. One given as a constant is not
    // rewritten: a wrong value is reported, and one that cannot be read is left to validate.
    private void SetEntitySet(SourceFile file, AttributeSyntax attribute, string className, string? written, string entitySet)
    {
        var arguments = attribute.ArgumentList!.Arguments;
        string? problem;
        if (arguments.Count == 1)
        {
            problem = SourceFixer.Change(file, new TextSpan(arguments[0].Span.End, 0), $", {SourceFixer.Literal(entitySet)}");
        }
        else if (arguments[1].Expression.IsKind(SyntaxKind.StringLiteralExpression))
        {
            problem = SourceFixer.Change(file, arguments[1].Expression.Span, SourceFixer.Literal(entitySet));
        }
        else if (written is null)
        {
            _skipped.Add(new ScaffoldSkip(className, $"its entity set, {arguments[1].Expression}, is not a constant the tool can read"));
            return;
        }
        else
        {
            _misses.Add(new ScaffoldMiss(className, $"The entity set is \"{entitySet}\", but {arguments[1].Expression} is \"{written}\".", "Change the constant, or write the entity set as a string."));
            return;
        }

        if (problem is null)
            _changes.Add(new ScaffoldChange(file.Path, className, $"entity set \"{entitySet}\"", TypeChanged: false));
        else
            _misses.Add(new ScaffoldMiss(className, $"The entity set is \"{entitySet}\", but it could not be written: {problem}.", null));
    }

    private void ScaffoldProperty(SourceFile file, TypeDeclarationSyntax type, ClassifiedProperty candidate, ScaffoldedProperty scaffolded,
        string qualifier, StringBuilder newEnums)
    {
        var property = candidate.Property;
        var mapped = candidate.Role == PropertyRole.Mapped;
        var location = $"{type.Identifier.ValueText}.{property.Identifier.ValueText}";
        if (scaffolded.Kind == ScaffoldedPropertyKind.NotFound)
        {
            // A mapped property that is not a column is a navigation property, or a mistake validate reports.
            if (!mapped)
                _misses.Add(new ScaffoldMiss(location, scaffolded.Message!, scaffolded.Suggestion));
            return;
        }

        // A name mapped as a plain column that is a lookup here is a navigation property named like its lookup, or a
        // mistake: neither is scaffolding's to rewrite, and validate reports the mistake.
        if (mapped && scaffolded.Kind != ScaffoldedPropertyKind.Column)
        {
            _skipped.Add(new ScaffoldSkip(location, $"it is mapped to '{candidate.Name}' as a column, and that is a lookup on the table"));
            return;
        }

        var lines = new List<string>();
        var notes = new List<string>();

        if (scaffolded.ReadOnlyFor != DataverseOperation.None && _semantics.FindAttribute(property.AttributeLists, "DataverseReadOnly") is null)
        {
            var operation = scaffolded.ReadOnlyFor == DataverseOperation.Update ? nameof(DataverseOperation.Update) : nameof(DataverseOperation.CreateAndUpdate);
            lines.Add($"[{qualifier}DataverseReadOnly({qualifier}DataverseOperation.{operation})]");
            notes.Add(scaffolded.ReadOnlyFor == DataverseOperation.Update ? "read-only on update" : "read-only");
        }

        if (!mapped)
        {
            lines.AddRange(ModelText.MappingAttributes(scaffolded, qualifier));
            notes.Insert(0, scaffolded.Kind == ScaffoldedPropertyKind.Column
                ? $"mapped to '{scaffolded.LogicalName}'"
                : $"mapped to the lookup '{scaffolded.LogicalName}' ({string.Join(", ", scaffolded.Targets.Select(t => t.LogicalName))})");
        }

        var enumsBefore = newEnums.Length;
        var newType = NewType(file, type, candidate, scaffolded, qualifier, newEnums);

        // An initializer that gives a value of the old type would not compile with the new one: the type is kept,
        // with the reason, and the rest of the property is still filled in. validate reports the type (#260).
        if (newType is not null && SourceFixer.InitializerProblem(property, newType) is { } initializer)
        {
            _skipped.Add(new ScaffoldSkip(location, $"its type was not changed to {newType}: {initializer}"));
            newEnums.Length = enumsBefore;
            newType = null;
        }

        if (lines.Count == 0 && newType is null)
            return;

        // The edits of one property apply together or not at all.
        var before = (Changes: file.Changes.Count, Expected: file.Expected.Count);
        string? problem = null;
        if (lines.Count > 0)
            problem = SourceFixer.InsertLinesBefore(file, property, lines);

        if (problem is null && newType is not null)
        {
            problem = SourceFixer.ChangeType(file, property, newType, out var initializerRemoved);
            notes.Add($"type {property.Type} -> {newType}{(initializerRemoved ? $" (initializer {property.Initializer!.ToString().Trim()} removed)" : "")}");
        }

        if (problem is not null)
        {
            file.Changes.RemoveRange(before.Changes, file.Changes.Count - before.Changes);
            file.Expected.RemoveRange(before.Expected, file.Expected.Count - before.Expected);
            _misses.Add(new ScaffoldMiss(location, $"It could not be written: {problem}", null));
            return;
        }

        if (newType is not null)
            file.Expect(property, type: newType);

        _changes.Add(new ScaffoldChange(file.Path, location, string.Join("; ", notes), newType is not null));
    }

    // The type to write in place of the property's, or null to keep it.
    private string? NewType(SourceFile file, TypeDeclarationSyntax type, ClassifiedProperty candidate, ScaffoldedProperty scaffolded, string qualifier,
        StringBuilder newEnums)
    {
        // A type the tool does not know (an enum, a strongly typed ID) is the model's choice.
        if (candidate.Type is null)
            return null;

        var property = candidate.Property;

        // A column the rules do not know keeps its type, made nullable when the column can be empty.
        if (scaffolded.ClrType is null)
            return scaffolded.TypeFits == false ? property.Type + "?" : null;
        // A multi-select choice is a list, of the enum or of int.
        var list = scaffolded.IsMultiSelectChoice ? _semantics.ListQualifier(property.Type) + "List" : null;
        var annotated = _semantics.AnnotationsEnabled(property);
        string Declared(string enumName) => list is null ? enumName + "?" : $"{list}<{enumName}>{(annotated ? "?" : "")}";

        if (enums && (scaffolded.IsChoice || scaffolded.IsMultiSelectChoice) && scaffolded.Options.Count > 0)
        {
            // The enum is written next to the model, so its name must be free there: in the source, and in what the
            // source imports.
            var name = type.Identifier.ValueText + property.Identifier.ValueText;
            var modelName = SourceFixer.FullName(type);
            var fullName = modelName[..^type.Identifier.ValueText.Length] + name;
            var state = _newEnums.Contains(fullName) ? TypeNameState.Taken : _semantics.TypeNameState(property.Type, name);
            if (state == TypeNameState.Free)
            {
                _newEnums.Add(fullName);
                // Indented as the file is: its members by what the property is indented by inside the class. Four
                // spaces in a file indented with tabs mixed the two (#276).
                var indentation = SourceFixer.Indentation(file, type);
                var inner = SourceFixer.Indentation(file, property);
                var step = inner.Length > indentation.Length && inner.StartsWith(indentation, StringComparison.Ordinal) ? inner[indentation.Length..] : "    ";
                newEnums.Append(ModelText.Enum(name, scaffolded.Options, indentation, step, SourceFixer.NewLine(file, file.Text.Lines[0]), leadingBlankLine: true));
                return Declared(name);
            }

            // An enum of that name is there already (an earlier run wrote it): the property takes it. Something else
            // has the name, so the property keeps a plain type.
            if (state == TypeNameState.Enum)
                return Declared(name);
        }

        if (scaffolded.TypeFits != false)
            return null;

        if (list is not null)
            return Declared("int");

        var system = scaffolded.ClrType is nameof(Guid) or nameof(DateTime) or nameof(DateOnly) ? _semantics.SystemQualifier(property.Type, scaffolded.ClrType) : "";
        return ModelText.TypeName(scaffolded, qualifier, annotated, system);
    }

    /// <summary>
    /// The CLR type a type name stands for as it is written, when it is one the type rules know; otherwise
    /// <see langword="null"/>. <see cref="ModelSemantics.KnownType"/> asks the compiler first.
    /// </summary>
    internal static Type? KnownType(TypeSyntax syntax)
    {
        var isNullable = syntax is NullableTypeSyntax;
        if (syntax is NullableTypeSyntax nullable)
            syntax = nullable.ElementType;

        if (syntax is ArrayTypeSyntax array)
            return array.ElementType is PredefinedTypeSyntax element && element.Keyword.IsKind(SyntaxKind.ByteKeyword) && array.RankSpecifiers.Count == 1 ? typeof(byte[]) : null;

        var name = syntax switch
        {
            PredefinedTypeSyntax predefined => predefined.Keyword.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            QualifiedNameSyntax { Right: IdentifierNameSyntax right } => right.Identifier.ValueText,
            _ => null
        };

        var known = name switch
        {
            "string" or "String" => typeof(string),
            "bool" or "Boolean" => typeof(bool),
            "int" or "Int32" => typeof(int),
            "long" or "Int64" => typeof(long),
            "short" or "Int16" => typeof(short),
            "byte" or "Byte" => typeof(byte),
            "decimal" or "Decimal" => typeof(decimal),
            "double" or "Double" => typeof(double),
            "float" or "Single" => typeof(float),
            "Guid" => typeof(Guid),
            "DateTime" => typeof(DateTime),
            "DateTimeOffset" => typeof(DateTimeOffset),
            "DateOnly" => typeof(DateOnly),
            "DataverseReference" => typeof(DataverseReference),
            _ => null
        };

        return isNullable && known is { IsValueType: true } ? typeof(Nullable<>).MakeGenericType(known) : known;
    }
}

/// <summary>The C# text scaffolding writes: attributes, type names, enums, and a whole new model.</summary>
internal static class ModelText
{
    /// <summary>The attributes that map a property, one per line.</summary>
    public static IEnumerable<string> MappingAttributes(ScaffoldedProperty property, string qualifier)
    {
        var name = SourceFixer.Literal(property.LogicalName!);
        switch (property.Kind)
        {
            case ScaffoldedPropertyKind.Column:
                yield return $"[{qualifier}DataverseColumn({name})]";
                break;

            case ScaffoldedPropertyKind.Lookup:
                var target = property.Targets[0];
                var navigation = target.NavigationProperty == property.LogicalName ? "" : $", NavigationProperty = {SourceFixer.Literal(target.NavigationProperty)}";
                yield return $"[{qualifier}DataverseLookup({name}, {SourceFixer.Literal(target.EntitySet)}{navigation})]";
                break;

            case ScaffoldedPropertyKind.PolymorphicLookup:
                yield return $"[{qualifier}DataverseLookup({name})]";
                foreach (var t in property.Targets)
                    yield return $"[{qualifier}DataverseLookupTarget({SourceFixer.Literal(t.LogicalName)}, {SourceFixer.Literal(t.EntitySet)}, {SourceFixer.Literal(t.NavigationProperty)})]";
                break;
        }
    }

    /// <summary>The property type as a model declares it: nullable, since any column can be empty.</summary>
    public static string TypeName(ScaffoldedProperty property, string qualifier, bool nullableEnabled, string systemQualifier = "")
    {
        var name = property.ClrType switch
        {
            nameof(DataverseReference) => qualifier + property.ClrType,
            nameof(Guid) or nameof(DateTime) or nameof(DateOnly) => systemQualifier + property.ClrType,
            _ => property.ClrType!
        };
        return property.ClrTypeIsValueType || nullableEnabled ? name + "?" : name;
    }

    /// <summary>
    /// An enum with a member per option, named from the option's label, at <paramref name="indentation"/>; its members
    /// are indented one <paramref name="step"/> further.
    /// </summary>
    public static string Enum(string name, IReadOnlyList<ScaffoldedOption> options, string indentation, string step, string newline, bool leadingBlankLine)
    {
        var text = new StringBuilder();
        if (leadingBlankLine)
            text.Append(newline).Append(newline);

        text.Append(indentation).Append("public enum ").Append(name).Append(newline).Append(indentation).Append('{').Append(newline);
        // Two labels can give the same name. A repeated label takes its option's value; a name that is still taken (a
        // label that reads "ActiveOption2") takes "Value" until it is free, as a property name does (#270).
        var used = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < options.Count; i++)
        {
            var member = Identifier(options[i].Label) ?? Fallback(options[i].Value);
            if (used.Contains(member))
                member += Fallback(options[i].Value);
            while (!used.Add(member))
                member += "Value";

            text.Append(indentation).Append(step).Append(member).Append(" = ").Append(options[i].Value.ToString(CultureInfo.InvariantCulture))
                .Append(i < options.Count - 1 ? "," : "").Append(newline);
        }

        return text.Append(indentation).Append('}').ToString();

        static string Fallback(int value) => value < 0 ? $"OptionMinus{-(long)value}" : $"Option{value}";
    }

    /// <summary>
    /// A name in PascalCase from a label, schema name or logical name: letters and digits kept, each word capitalised
    /// ("In Progress" → InProgress, "new_RegionId" → NewRegionId). <see langword="null"/> when nothing usable is left.
    /// </summary>
    public static string? Identifier(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var name = new StringBuilder();
        var startOfWord = true;
        foreach (var c in text)
        {
            if (!char.IsLetterOrDigit(c))
            {
                startOfWord = true;
                continue;
            }

            name.Append(startOfWord ? char.ToUpperInvariant(c) : c);
            startOfWord = false;
        }

        if (name.Length == 0)
            return null;
        return char.IsDigit(name[0]) ? "_" + name : name.ToString();
    }

    /// <summary>
    /// Why <paramref name="name"/>, given for a class or for one part of a namespace, cannot be written into C# as it
    /// is, or <see langword="null"/>: it must be an identifier, and a keyword must be written with <c>@</c> (#270).
    /// </summary>
    public static string? NameProblem(string name)
    {
        var identifier = name.StartsWith('@') ? name[1..] : name;
        if (!SyntaxFacts.IsValidIdentifier(identifier))
            return $"'{name}' is not a C# name";
        if (identifier.Length == name.Length && SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None)
            return $"'{name}' is a C# keyword: write @{name} to use it as a name";
        return null;
    }

    /// <summary>A new model file for a table and the columns asked for.</summary>
    /// <param name="model">The table.</param>
    /// <param name="className">The class's name as it is written, which may start with <c>@</c>.</param>
    /// <param name="namespace">The namespace, or <see langword="null"/>.</param>
    /// <param name="properties">The columns and their property names.</param>
    /// <param name="enums">Whether a choice gets an enum, named from the class and the property.</param>
    public static string NewModel(ScaffoldedModel model, string className, string? @namespace, IReadOnlyList<(ScaffoldedProperty Property, string Name)> properties, bool enums)
    {
        var lines = new List<string> { "#nullable enable", "using System;" };
        if (properties.Any(p => p.Property.IsMultiSelectChoice))
            lines.Add("using System.Collections.Generic;");
        lines.AddRange(["using Dataverse.Fluent;", ""]);
        if (@namespace is not null)
            lines.AddRange([$"namespace {@namespace};", ""]);

        lines.Add($"[DataverseEntity({SourceFixer.Literal(model.LogicalName!)}, {SourceFixer.Literal(model.EntitySet!)})]");
        lines.Add($"public partial class {className}");
        lines.Add("{");

        var newEnums = new List<string>();
        for (var i = 0; i < properties.Count; i++)
        {
            var (property, name) = properties[i];
            if (i > 0)
                lines.Add("");

            if (property.ReadOnlyFor != DataverseOperation.None)
            {
                var operation = property.ReadOnlyFor == DataverseOperation.Update ? nameof(DataverseOperation.Update) : nameof(DataverseOperation.CreateAndUpdate);
                lines.Add($"    [DataverseReadOnly(DataverseOperation.{operation})]");
            }

            lines.AddRange(MappingAttributes(property, "").Select(a => "    " + a));

            string type;
            if (enums && (property.IsChoice || property.IsMultiSelectChoice) && property.Options.Count > 0)
            {
                // Named without the class's @: "@class" and "StatusCode" make classStatusCode.
                var @enum = className.TrimStart('@') + name;
                type = property.IsMultiSelectChoice ? $"List<{@enum}>?" : @enum + "?";
                newEnums.Add(Enum(@enum, property.Options, "", "    ", "\n", leadingBlankLine: false));
            }
            else
            {
                // A column type the rules do not know is left for the author to type.
                type = property.ClrType is null ? "object?" : TypeName(property, "", nullableEnabled: true);
            }

            lines.Add($"    public {type} {name} {{ get; set; }}");
        }

        lines.Add("}");
        foreach (var @enum in newEnums)
            lines.AddRange(["", @enum]);

        return string.Join("\n", lines) + "\n";
    }
}
