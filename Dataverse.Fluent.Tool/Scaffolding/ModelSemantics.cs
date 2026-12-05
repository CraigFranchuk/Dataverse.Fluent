using Dataverse.Fluent.Tool.Fixing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Dataverse.Fluent.Tool.Scaffolding;

/// <summary>Whether a type name can be given to a new type where a model is declared.</summary>
internal enum TypeNameState
{
    /// <summary>Nothing has the name.</summary>
    Free,

    /// <summary>An enum has the name.</summary>
    Enum,

    /// <summary>Another kind of type has the name.</summary>
    Taken
}

/// <summary>A property of a model, where it is written.</summary>
/// <param name="Property">The property.</param>
/// <param name="Declaring">The declaration that holds it: the model's, another part of it, or a base class's.</param>
/// <param name="Base">The base class that declares it, for an inherited property; otherwise <see langword="null"/>.</param>
internal sealed record ModelProperty(PropertyDeclarationSyntax Property, TypeDeclarationSyntax Declaring, INamedTypeSymbol? Base);

/// <summary>
/// What the compiler knows about a project's source: which attribute a name stands for, the value of a constant, the
/// type behind a type name, and what a name resolves to where a model is declared.
/// </summary>
/// <remarks>
/// The source is compiled against the framework the tool runs on and the tool's own Dataverse.Fluent, so nothing is
/// restored or built, and the project's packages are not there. A name that does not resolve (a package's type, or code
/// that does not compile yet) is answered from the syntax instead, as it is written.
/// </remarks>
internal sealed class ModelSemantics
{
    /// <summary>The namespaces a project with implicit usings imports in every file.</summary>
    public static readonly IReadOnlyList<string> ImplicitUsings =
        ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];

    private const string DataverseNamespace = "Dataverse.Fluent";
    private const string JsonNamespace = "System.Text.Json.Serialization";
    private const string NameNotFound = "CS0246";

    private static readonly Lazy<IReadOnlyList<MetadataReference>> References = new(LoadReferences);

    private readonly CSharpCompilation _compilation;
    private readonly Dictionary<SyntaxTree, SemanticModel> _models = [];

    private ModelSemantics(CSharpCompilation compilation) => _compilation = compilation;

    /// <summary>Compiles the files, with the project's global usings (<c>System</c>, <c>static System.Math</c>, <c>Json = System.Text.Json</c>).</summary>
    public static ModelSemantics Create(IReadOnlyList<SourceFile> files, IReadOnlyList<string> globalUsings, NullableContextOptions nullable)
    {
        var trees = files.Select(f => f.Tree).Distinct().ToList();
        // Parsed as the files are: a compilation takes one language version.
        if (globalUsings.Count > 0)
            trees.Add(CSharpSyntaxTree.ParseText(string.Concat(globalUsings.Select(u => $"global using {u};\n")), (CSharpParseOptions?)trees.FirstOrDefault()?.Options));

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,
            nullableContextOptions: nullable);
        return new ModelSemantics(CSharpCompilation.Create("scaffold", trees, References.Value, options));
    }

    // The framework's assemblies and Dataverse.Fluent, from the assemblies the tool itself runs on.
    private static IReadOnlyList<MetadataReference> LoadReferences()
    {
        var platform = ((string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "")
            .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(p => Path.GetFileNameWithoutExtension(p) is var name
                && (name.StartsWith("System.", StringComparison.Ordinal) || name is "System" or "mscorlib" or "netstandard"));

        return [.. platform
            .Append(typeof(DataverseReference).Assembly.Location)
            .Where(p => p.Length > 0 && File.Exists(p))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => MetadataReference.CreateFromFile(p))];
    }

    private SemanticModel Model(SyntaxNode node)
    {
        if (!_models.TryGetValue(node.SyntaxTree, out var model))
            _models[node.SyntaxTree] = model = _compilation.GetSemanticModel(node.SyntaxTree);
        return model;
    }

    // ───────── The edits, compiled ─────────

    /// <summary>
    /// What the planned edits of <paramref name="file"/> add that does not compile, or <see langword="null"/>: a
    /// second attribute where one is allowed (CS0579), an initializer of the type the property had (CS0029), a
    /// qualified name that does not bind where it was written (CS0234). The check that the edited file parses
    /// accepted all three (#265).
    /// </summary>
    /// <remarks>
    /// The project's packages are not referenced, so the file may have errors as it is: an error counts when the file
    /// did not have it before, and when it is in the code the edits wrote (a property they changed, the attributes of
    /// a class, a new enum). An error elsewhere is in code that uses a property whose type changed, which the
    /// user is told to build for.
    /// </remarks>
    public string? CompileProblem(SourceFile file)
    {
        if (file.Changes.Count == 0 || !_compilation.ContainsSyntaxTree(file.Tree))
            return null;

        var edited = file.EditedTree();
        var root = edited.GetRoot();
        var written = file.Changes.Select(c => Written(root, new TextSpan(file.Mapped(c.Span.Start), c.NewText?.Length ?? 0))).ToList();

        var before = Errors(_compilation, file.Tree).ToList();
        var had = before.Select(Identity).ToHashSet();

        // A name that is not found at all (CS0246) is what a file has when it uses something this compilation does
        // not see: a package's type, or an import the project makes in a way that was not read. Where the file has
        // such names already, one more in the same code says nothing new, and the file is not held back for it.
        var unseen = before.Any(e => e.Id == NameNotFound);
        var added = Errors(_compilation.ReplaceSyntaxTree(file.Tree, edited), edited)
            .FirstOrDefault(e => !had.Contains(Identity(e)) && !(unseen && e.Id == NameNotFound) && written.Any(w => w.IntersectsWith(e.Location.SourceSpan)));
        return added is null
            ? null
            : $"it would not compile (line {added.Location.GetLineSpan().StartLinePosition.Line + 1}: {added.Id}: {added.GetMessage(System.Globalization.CultureInfo.InvariantCulture)})";

        static IEnumerable<Diagnostic> Errors(CSharpCompilation compilation, SyntaxTree tree)
            => compilation.GetSemanticModel(tree).GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error);

        // The same error, wherever the edits moved it to.
        static (string, string) Identity(Diagnostic error) => (error.Id, error.GetMessage(System.Globalization.CultureInfo.InvariantCulture));

        // The code an edit is part of: the property it is in, the attributes of the class it is in, or the type it adds.
        static TextSpan Written(SyntaxNode root, TextSpan edit)
        {
            var node = root.FindNode(edit.Length == 0 ? new TextSpan(Math.Min(edit.Start, root.FullSpan.End), 0) : edit, getInnermostNodeForTie: true);
            return node.AncestorsAndSelf().FirstOrDefault(n => n is PropertyDeclarationSyntax or BaseTypeDeclarationSyntax) switch
            {
                PropertyDeclarationSyntax property => property.Span,
                EnumDeclarationSyntax @enum => @enum.Span,
                BaseTypeDeclarationSyntax { AttributeLists.Count: > 0 } type => type.AttributeLists.Span,
                _ => edit
            };
        }
    }

    /// <summary>
    /// The first error in a new file the tool writes whole, compiled on its own, or <see langword="null"/>. Nothing in
    /// it comes from the project, so every error in it is in what the tool wrote (#270).
    /// </summary>
    public static string? NewFileProblem(string text)
    {
        var tree = CSharpSyntaxTree.ParseText(text);
        var error = CSharpCompilation.Create("scaffold", [tree], References.Value, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
            .GetDiagnostics()
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .OrderBy(d => d.Location.SourceSpan.Start)
            .FirstOrDefault();
        return error is null
            ? null
            : $"line {error.Location.GetLineSpan().StartLinePosition.Line + 1}: {error.Id}: {error.GetMessage(System.Globalization.CultureInfo.InvariantCulture)}";
    }

    // ───────── Attributes and constants ─────────

    /// <summary>
    /// Whether the attribute is the Dataverse.Fluent or System.Text.Json attribute called <paramref name="name"/>
    /// ("DataverseColumn", "JsonIgnore"): by its type when that resolves, by its name as written otherwise.
    /// </summary>
    public bool IsAttribute(AttributeSyntax attribute, string name)
    {
        var model = Model(attribute);
        var symbol = model.GetSymbolInfo(attribute);
        var type = (symbol.Symbol ?? symbol.CandidateSymbols.FirstOrDefault())?.ContainingType ?? model.GetTypeInfo(attribute).Type as INamedTypeSymbol;
        if (type is null || type.TypeKind == TypeKind.Error)
            return SourceFixer.IsNamed(attribute, name);

        var @namespace = name.StartsWith("Json", StringComparison.Ordinal) ? JsonNamespace : DataverseNamespace;
        return type.Name == name + "Attribute" && type.ContainingNamespace.ToDisplayString() == @namespace;
    }

    /// <summary>
    /// Whether the attribute gives a property its own converter: <c>[JsonConverter]</c> or an attribute derived from it,
    /// which the validator counts too (<c>ModelChecker.HasConverter</c>). By its name as written when it does not resolve.
    /// </summary>
    public bool IsConverterAttribute(AttributeSyntax attribute)
    {
        var model = Model(attribute);
        var symbol = model.GetSymbolInfo(attribute);
        var type = (symbol.Symbol ?? symbol.CandidateSymbols.FirstOrDefault())?.ContainingType ?? model.GetTypeInfo(attribute).Type as INamedTypeSymbol;
        if (type is null || type.TypeKind == TypeKind.Error)
            return SourceFixer.IsNamed(attribute, "JsonConverter");

        for (var current = type; current is not null; current = current.BaseType)
        {
            if (current.Name == "JsonConverterAttribute" && current.ContainingNamespace.ToDisplayString() == JsonNamespace)
                return true;
        }

        return false;
    }

    /// <summary>The first attribute that <see cref="IsAttribute"/> called <paramref name="name"/>.</summary>
    public AttributeSyntax? FindAttribute(SyntaxList<AttributeListSyntax> lists, string name)
        => lists.SelectMany(l => l.Attributes).FirstOrDefault(a => IsAttribute(a, name));

    /// <summary>The string an expression stands for: a literal, a constant, or a <c>nameof</c>.</summary>
    public string? String(ExpressionSyntax expression)
        => Model(expression).GetConstantValue(expression) is { HasValue: true, Value: string value } ? value
            : expression is LiteralExpressionSyntax literal && literal.IsKind(SyntaxKind.StringLiteralExpression) ? literal.Token.ValueText
            : null;

    /// <summary>The number an expression stands for, such as an enum member.</summary>
    public int? Int32(ExpressionSyntax expression)
        => Model(expression).GetConstantValue(expression) is { HasValue: true, Value: int value } ? value : null;

    /// <summary>The string given as the attribute's positional argument <paramref name="position"/>.</summary>
    public string? StringArgument(AttributeSyntax attribute, int position)
    {
        var arguments = attribute.ArgumentList?.Arguments.Where(a => a.NameEquals is null && a.NameColon is null).ToList() ?? [];
        return position < arguments.Count ? String(arguments[position].Expression) : null;
    }

    // ───────── Types ─────────

    /// <summary>
    /// The CLR type a property is declared with, when it is one the type rules know; otherwise <see langword="null"/>.
    /// A nullable value type is given as declared (<c>int?</c> as <c>typeof(int?)</c>): whether a column that can be
    /// empty fits depends on it.
    /// </summary>
    public Type? KnownType(TypeSyntax syntax)
    {
        var symbol = Model(syntax).GetTypeInfo(syntax).Type;
        var isNullable = false;
        if (symbol is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullable)
        {
            symbol = nullable.TypeArguments[0];
            isNullable = true;
        }

        if (symbol is IArrayTypeSymbol array)
            return array is { Rank: 1, ElementType.SpecialType: SpecialType.System_Byte } ? typeof(byte[]) : null;

        // Not resolved: the code does not compile yet, or the namespace is not imported. The name is what there is.
        if (symbol is null || symbol.TypeKind == TypeKind.Error)
            return ModelScaffolder.KnownType(syntax);

        var known = symbol.SpecialType switch
        {
            SpecialType.System_String => typeof(string),
            SpecialType.System_Boolean => typeof(bool),
            SpecialType.System_Int32 => typeof(int),
            SpecialType.System_Int64 => typeof(long),
            SpecialType.System_Int16 => typeof(short),
            SpecialType.System_Byte => typeof(byte),
            SpecialType.System_Decimal => typeof(decimal),
            SpecialType.System_Double => typeof(double),
            SpecialType.System_Single => typeof(float),
            SpecialType.System_DateTime => typeof(DateTime),
            _ => symbol.ToDisplayString(SymbolDisplayFormat.CSharpErrorMessageFormat) switch
            {
                "System.Guid" => typeof(Guid),
                "System.DateTimeOffset" => typeof(DateTimeOffset),
                "System.DateOnly" => typeof(DateOnly),
                "Dataverse.Fluent.DataverseReference" => typeof(DataverseReference),
                _ => null
            }
        };

        return isNullable && known is { IsValueType: true } ? typeof(Nullable<>).MakeGenericType(known) : known;
    }

    /// <summary>
    /// Whether a property holds related records: its type, or the element type of its collection, is a class mapped
    /// with <c>[DataverseEntity]</c> or <c>[EntitySet]</c>. A type mapped by a resolver cannot be told from here.
    /// </summary>
    public bool IsNavigation(TypeSyntax syntax)
    {
        var symbol = Model(syntax).GetTypeInfo(syntax).Type;
        var element = symbol switch
        {
            IArrayTypeSymbol array => array.ElementType,
            INamedTypeSymbol { SpecialType: SpecialType.None } named
                when named.AllInterfaces.Append(named).FirstOrDefault(i => i.OriginalDefinition.SpecialType == SpecialType.System_Collections_Generic_IEnumerable_T) is { } enumerable
                => enumerable.TypeArguments[0],
            _ => symbol
        };

        return element is INamedTypeSymbol { TypeKind: TypeKind.Class } record
            && record.GetAttributes().Any(a => a.AttributeClass?.Name is "DataverseEntityAttribute" or "DataverseEntity" or "EntitySetAttribute" or "EntitySet");
    }

    // ───────── The declarations of a model ─────────

    /// <summary>The type a declaration declares: one type for every part of a partial class.</summary>
    public INamedTypeSymbol Symbol(TypeDeclarationSyntax type)
        => Model(type).GetDeclaredSymbol(type) ?? throw new InvalidOperationException($"'{type.Identifier.ValueText}' declares no type.");

    /// <summary>
    /// The type and the base classes it has in the source, the type first, each with its declarations (several for a
    /// partial class). A base class from a package or the framework is not in the source, and is passed over.
    /// </summary>
    public static IEnumerable<(INamedTypeSymbol Type, IReadOnlyList<TypeDeclarationSyntax> Declarations)> Hierarchy(INamedTypeSymbol model)
    {
        for (var type = model; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType?.OriginalDefinition)
        {
            var declarations = type.DeclaringSyntaxReferences.Select(r => r.GetSyntax()).OfType<TypeDeclarationSyntax>().ToList();
            if (declarations.Count > 0)
                yield return (type, declarations);
        }
    }

    /// <summary>
    /// The properties the library reads from the type, wherever they are written: in each part of a partial class and
    /// in its base classes. A public property that a derived class declares again (an override, a <c>new</c>) is given
    /// once, as the derived class has it.
    /// </summary>
    public static IReadOnlyList<ModelProperty> Properties(INamedTypeSymbol model)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var properties = new List<ModelProperty>();
        foreach (var (type, declarations) in Hierarchy(model))
        {
            var inherited = !SymbolEqualityComparer.Default.Equals(type, model);
            foreach (var declaration in declarations)
            {
                foreach (var property in declaration.Members.OfType<PropertyDeclarationSyntax>())
                {
                    if (property.Modifiers.Any(SyntaxKind.PublicKeyword) && !names.Add(property.Identifier.ValueText))
                        continue;

                    properties.Add(new ModelProperty(property, declaration, inherited ? type : null));
                }
            }
        }

        return properties;
    }

    // ───────── Names where a model is declared ─────────

    /// <summary>
    /// Whether a reference type written at <paramref name="at"/> takes <c>?</c>: nullable annotations are on there, by
    /// the project's setting or by a <c>#nullable</c> directive before it. Where they are off, <c>string?</c> is
    /// warning CS8632; where they are on, <c>string</c> on a column that can be empty is a promise the data breaks (#266).
    /// </summary>
    public bool AnnotationsEnabled(SyntaxNode at) => Model(at).GetNullableContext(at.SpanStart).AnnotationsEnabled();

    /// <summary>What to write in front of a Dataverse.Fluent type at <paramref name="at"/>; see <see cref="Qualifier"/>.</summary>
    public string DataverseQualifier(SyntaxNode at) => Qualifier(at, DataverseNamespace, "DataverseColumnAttribute", arity: 0);

    /// <summary>What to write in front of a type of the System namespace at <paramref name="at"/>; see <see cref="Qualifier"/>.</summary>
    public string SystemQualifier(SyntaxNode at, string typeName) => Qualifier(at, "System", typeName, arity: 0);

    /// <summary>What to write in front of <c>List&lt;T&gt;</c> at <paramref name="at"/>; see <see cref="Qualifier"/>.</summary>
    public string ListQualifier(SyntaxNode at) => Qualifier(at, "System.Collections.Generic", "List", arity: 1);

    /// <summary>Whether the attribute is one of Dataverse.Fluent's own, whatever its name is written with.</summary>
    public bool IsDataverseAttribute(AttributeSyntax attribute)
    {
        var model = Model(attribute);
        var symbol = model.GetSymbolInfo(attribute);
        var type = (symbol.Symbol ?? symbol.CandidateSymbols.FirstOrDefault())?.ContainingType ?? model.GetTypeInfo(attribute).Type as INamedTypeSymbol;
        return type is { TypeKind: not TypeKind.Error } && type.ContainingNamespace?.ToDisplayString() == DataverseNamespace;
    }

    // The least that makes a type of the namespace bind at the node, as the compiler looks names up there:
    // nothing when its name alone is that type; the namespace when its first part is the namespace it looks like;
    // and global:: in front when something nearer has that name. Inside namespace Contoso.Dataverse.Models,
    // "Dataverse.Fluent.X" is looked for in Contoso.Dataverse and does not compile (#261).
    private string Qualifier(SyntaxNode at, string @namespace, string typeName, int arity)
    {
        var model = Model(at);
        var named = model.LookupNamespacesAndTypes(at.SpanStart, name: typeName);
        if (named.Length > 0 && named.All(s => s is INamedTypeSymbol type && type.Arity == arity && s.ContainingNamespace?.ToDisplayString() == @namespace))
            return "";

        var root = @namespace[..(@namespace.IndexOf('.') is var dot and >= 0 ? dot : @namespace.Length)];
        var roots = model.LookupNamespacesAndTypes(at.SpanStart, name: root);
        return roots is [INamespaceSymbol { ContainingNamespace.IsGlobalNamespace: true }] ? @namespace + "." : $"global::{@namespace}.";
    }

    /// <summary>What <paramref name="name"/> resolves to at <paramref name="at"/>, in the source or in what it imports.</summary>
    public TypeNameState TypeNameState(SyntaxNode at, string name)
    {
        var symbols = Model(at).LookupNamespacesAndTypes(at.SpanStart, name: name);
        return symbols.IsEmpty ? Scaffolding.TypeNameState.Free
            : symbols.Any(s => s is INamedTypeSymbol { TypeKind: TypeKind.Enum }) ? Scaffolding.TypeNameState.Enum
            : Scaffolding.TypeNameState.Taken;
    }
}

/// <summary>What scaffolding does with a property of a model.</summary>
internal enum PropertyRole
{
    /// <summary>Not part of the model: not public, static, or without a getter.</summary>
    None,

    /// <summary>Excluded with <c>[JsonIgnore]</c>, or a <c>[JsonExtensionData]</c> property: filled on read, never selected or written.</summary>
    Ignored,

    /// <summary>Mapped with <c>[DataverseLookup]</c>: the <c>fix</c> command corrects those.</summary>
    Lookup,

    /// <summary>Not mapped yet: matched to a column by its name.</summary>
    Unmapped,

    /// <summary>Mapped to a plain column name: its type and read-only marker are checked.</summary>
    Mapped,

    /// <summary>Part of the model, but not scaffolding's to change: <c>validate</c> checks it.</summary>
    Left
}

/// <summary>A property and what scaffolding does with it.</summary>
/// <param name="Property">The property.</param>
/// <param name="Role">What scaffolding does with it.</param>
/// <param name="Name">The name to look up, for <see cref="PropertyRole.Unmapped"/> and <see cref="PropertyRole.Mapped"/>.</param>
/// <param name="Type">The property's type when the type rules know it and the property has no converter of its own.</param>
/// <param name="Reason">Why a <see cref="PropertyRole.Left"/> property is worth telling the user about; <see langword="null"/>
/// when leaving it is the ordinary case (a navigation property, an annotation).</param>
internal sealed record ClassifiedProperty(PropertyDeclarationSyntax Property, PropertyRole Role, string? Name = null, Type? Type = null, string? Reason = null);

/// <summary>
/// Sorts a model's properties the way the library does (<c>DataverseEntityMapping</c>), from source. The parity test
/// holds the two together.
/// </summary>
internal sealed class PropertyClassifier(ModelSemantics semantics)
{
    public ClassifiedProperty Classify(PropertyDeclarationSyntax property)
    {
        var accessors = property.AccessorList?.Accessors ?? default;
        var hasGetter = property.AccessorList is null || accessors.Any(a => a.IsKind(SyntaxKind.GetAccessorDeclaration));
        if (!property.Modifiers.Any(SyntaxKind.PublicKeyword) || property.Modifiers.Any(SyntaxKind.StaticKeyword) || !hasGetter)
            return new ClassifiedProperty(property, PropertyRole.None);

        var attributes = property.AttributeLists.SelectMany(l => l.Attributes).ToList();
        foreach (var ignore in attributes.Where(a => semantics.IsAttribute(a, "JsonIgnore")))
        {
            switch (IsAlways(ignore))
            {
                case true:
                    return new ClassifiedProperty(property, PropertyRole.Ignored);
                case null:
                    return new ClassifiedProperty(property, PropertyRole.Left, Reason: "its [JsonIgnore] condition could not be read");
            }
        }

        // Captures what the other properties do not map; the library never selects or writes it.
        if (attributes.Any(a => semantics.IsAttribute(a, "JsonExtensionData")))
            return new ClassifiedProperty(property, PropertyRole.Ignored);

        if (attributes.Any(a => semantics.IsAttribute(a, "DataverseLookup") || semantics.IsAttribute(a, "DataverseLookupTarget")))
            return new ClassifiedProperty(property, PropertyRole.Lookup);

        // No set or init accessor: a computed value the library neither selects nor writes, unless it is mapped
        // explicitly or the constructor fills it. A resolver that maps it cannot be seen from here.
        var hasSetter = accessors.Any(a => a.IsKind(SyntaxKind.SetAccessorDeclaration) || a.IsKind(SyntaxKind.InitAccessorDeclaration));
        var mappedExplicitly = attributes.Any(a => semantics.IsAttribute(a, "JsonPropertyName") || semantics.IsAttribute(a, "DataverseColumn")
            || semantics.IsAttribute(a, "JsonInclude"));
        if (!hasSetter && !mappedExplicitly && !IsFilledByConstructor(property))
            return new ClassifiedProperty(property, PropertyRole.Ignored);

        if (semantics.IsNavigation(property.Type))
            return new ClassifiedProperty(property, PropertyRole.Left);

        // A converter on the property decides what it holds, so the validator does not judge its type
        // (ModelChecker.HasConverter) and scaffold keeps it, like a type of the model's own. Retyped, the converter
        // would no longer match the property (#258).
        var type = attributes.Any(semantics.IsConverterAttribute) ? null : semantics.KnownType(property.Type);
        // In the library's order (AttributeNameResolver): [DataverseColumn] names the column when both are there,
        // whichever is written first. Read the other way, the property was checked against the wrong column (#257).
        var mapping = attributes.FirstOrDefault(a => semantics.IsAttribute(a, "DataverseColumn"))
            ?? attributes.FirstOrDefault(a => semantics.IsAttribute(a, "JsonPropertyName"));
        if (mapping is null)
            return new ClassifiedProperty(property, PropertyRole.Unmapped, property.Identifier.ValueText, type);

        if (semantics.StringArgument(mapping, 0) is not { Length: > 0 } name)
            return new ClassifiedProperty(property, PropertyRole.Left, Reason: $"the name in its [{mapping.Name}] could not be read");

        // Annotations and lookups mapped by their value name are validate's to check.
        return name.Contains('@', StringComparison.Ordinal) || name.StartsWith('_')
            ? new ClassifiedProperty(property, PropertyRole.Left)
            : new ClassifiedProperty(property, PropertyRole.Mapped, name, type);
    }

    // The constructor System.Text.Json uses takes the property: the one marked [JsonConstructor], or the only public one
    // (a primary constructor counts) when it has parameters. As the library reads it, from the declaration at hand.
    private bool IsFilledByConstructor(PropertyDeclarationSyntax property)
    {
        if (property.Parent is not TypeDeclarationSyntax type)
            return false;

        var constructors = type.Members.OfType<ConstructorDeclarationSyntax>().Where(c => !c.Modifiers.Any(SyntaxKind.StaticKeyword)).ToList();
        var parameters = constructors
            .FirstOrDefault(c => c.AttributeLists.SelectMany(l => l.Attributes).Any(a => semantics.IsAttribute(a, "JsonConstructor")))
            ?.ParameterList;
        if (parameters is null)
        {
            var visible = constructors.Where(c => c.Modifiers.Any(SyntaxKind.PublicKeyword)).Select(c => c.ParameterList).ToList();
            if (type.ParameterList is { } primary)
                visible.Add(primary);
            if (visible.Count == 1 && visible[0].Parameters.Count > 0)
                parameters = visible[0];
        }

        var name = property.Identifier.ValueText;
        return parameters?.Parameters.Any(p => string.Equals(p.Identifier.ValueText, name, StringComparison.OrdinalIgnoreCase)) == true;
    }

    // [JsonIgnore] takes the property out of the model only when it always applies, as the library reads it: a
    // conditional one (WhenWritingNull, ...) is still a column. Null when the condition cannot be read.
    private bool? IsAlways(AttributeSyntax ignore)
    {
        var condition = ignore.ArgumentList?.Arguments.FirstOrDefault(a => a.NameEquals?.Name.Identifier.ValueText == "Condition");
        if (condition is null)
            return true;

        if (semantics.Int32(condition.Expression) is { } value)
            return value == (int)System.Text.Json.Serialization.JsonIgnoreCondition.Always;

        var written = condition.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            _ => null
        };
        return written switch
        {
            "Always" => true,
            "Never" or "WhenWritingDefault" or "WhenWritingNull" or "WhenWriting" or "WhenReading" => false,
            _ => null
        };
    }
}
