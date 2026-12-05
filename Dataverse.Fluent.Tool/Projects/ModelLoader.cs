using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dataverse.Fluent.Schema;

namespace Dataverse.Fluent.Tool.Projects;

/// <summary>
/// Loads a project's assembly, and the dependencies it brings, into a context of its own. <c>Dataverse.Fluent</c> and
/// <c>Dataverse.Fluent.Schema</c> resolve to the tool's copies, so the models' attributes are the types the validator
/// reads. So do the assemblies of the tool's .NET runtime, <c>System.Text.Json</c> among them, whatever copies the
/// project's output folder holds: the mapping reads <c>[JsonPropertyName]</c> and <c>[JsonIgnore]</c> as the runtime's
/// types, and sees none of them on a model bound to another copy. Assemblies are loaded from memory, so the files
/// stay unlocked and the project can be rebuilt after a fix.
/// <para>
/// A class library's output folder does not hold the assemblies of its NuGet packages. They are found through the
/// library's <c>.deps.json</c>, in the package folders MSBuild reports for the project.
/// </para>
/// </summary>
internal sealed class ModelLoader : AssemblyLoadContext
{
    private static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
    {
        "Dataverse.Fluent",
        "Dataverse.Fluent.Schema"
    };

    private static readonly string RuntimeDirectory = Path.GetDirectoryName(typeof(object).Assembly.Location) ?? "";

    private static readonly ConcurrentDictionary<string, Version?> RuntimeVersions = new(StringComparer.OrdinalIgnoreCase);

    // The runtime assemblies whose types pass between a model and the tool's Dataverse.Fluent: the ones it references.
    private static readonly string[] Exchanged =
    [
        .. new[] { typeof(DataverseClient).Assembly, typeof(DataverseSchemaValidator).Assembly }
            .SelectMany(a => a.GetReferencedAssemblies())
            .Select(a => a.Name)
            .OfType<string>()
            .Where(n => RuntimeVersion(n) is not null)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase)
    ];

    private readonly AssemblyDependencyResolver _resolver;

    // The assemblies of the project's packages that are not in its output folder, by name.
    private readonly Dictionary<string, string> _packages;

    // Whether the package folders are known: they are for a project, and not for an assembly given on its own.
    private readonly bool _hasPackageFolders;

    // What the model's context was asked for and nothing supplied, in the order asked.
    private readonly List<AssemblyName> _missing = [];

    private ModelLoader(string assemblyPath, IReadOnlyList<string> packageFolders)
        : base($"dataverse-fluent: {Path.GetFileName(assemblyPath)}", isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(assemblyPath);
        _packages = PackageAssemblies(assemblyPath, packageFolders);
        _hasPackageFolders = packageFolders.Count > 0;

        // Raised when neither Load below nor the tool's own context has the assembly. A satellite assembly is asked
        // for by culture and is not a dependency.
        Resolving += (_, name) =>
        {
            if (string.IsNullOrEmpty(name.CultureName))
            {
                lock (_missing)
                {
                    if (!_missing.Exists(m => m.FullName == name.FullName))
                        _missing.Add(name);
                }
            }

            return null;
        };
    }

    /// <summary>Loads the assembly at <paramref name="assemblyPath"/>.</summary>
    /// <param name="assemblyPath">The project's assembly.</param>
    /// <param name="packageFolders">The project's NuGet package folders; none for an assembly given on its own.</param>
    /// <exception cref="ToolException">
    /// It was built against a Dataverse.Fluent of another major version than the tool's, or a newer one; or it needs a
    /// newer version of a runtime assembly than the tool's runtime has.
    /// </exception>
    public static Assembly Load(string assemblyPath, IReadOnlyList<string>? packageFolders = null)
    {
        var context = new ModelLoader(assemblyPath, packageFolders ?? []);
        var assembly = context.LoadFromBytes(assemblyPath);

        // Before a type of it is read: its attributes are bound to the tool's Dataverse.Fluent.
        if (VersionProblem(Path.GetFileName(assemblyPath), BuiltAgainst(assembly), ToolVersion) is { } problem)
            throw new ToolException(problem);

        context.RefuseANewerRuntimeAssembly(assembly, assemblyPath);
        return assembly;
    }

    /// <summary>The Dataverse.Fluent the tool reads models with.</summary>
    internal static Version? ToolVersion => typeof(DataverseClient).Assembly.GetName().Version;

    /// <summary>The Dataverse.Fluent the assembly is built against; <see langword="null"/> when it references none.</summary>
    internal static Version? BuiltAgainst(Assembly assembly)
        => assembly.GetReferencedAssemblies().FirstOrDefault(a => string.Equals(a.Name, "Dataverse.Fluent", StringComparison.OrdinalIgnoreCase))?.Version;

    /// <summary>
    /// Why an assembly built against Dataverse.Fluent <paramref name="built"/> cannot be read with the tool's
    /// <paramref name="tool"/>, or <see langword="null"/>. Another major version changes the attributes and how a model
    /// is read: a model built against 1.x read with 2.0 fails on a constructor or type 2.0 removed, with an error that
    /// says nothing about versions, or is not seen as a model (#274). A newer version can use what the tool does not
    /// have. The packages share one version, so the tool of the version the project is built against reads it.
    /// </summary>
    internal static string? VersionProblem(string file, Version? built, Version? tool)
    {
        if (built is null || tool is null)
            return null;

        var install = $"dotnet tool update --global Dataverse.Fluent.Tool --version {built.ToString(3)}{(built < tool ? " --allow-downgrade" : "")}";
        if (built.Major != tool.Major)
        {
            return $"{file} is built against Dataverse.Fluent {built.ToString(3)}, and this tool reads models with {tool.ToString(3)}. " +
                $"A model is read differently from one major version to the next, so this tool cannot check it. Install the tool that matches the project: {install}";
        }

        return built > tool
            ? $"{file} is built against Dataverse.Fluent {built.ToString(3)}, which is newer than this tool's {tool.ToString(3)}. Update the tool: {install}"
            : null;
    }

    /// <summary>
    /// A line for the start of a run when the assembly is built against another Dataverse.Fluent than the tool's (an
    /// older one of the same major version, which it reads), or <see langword="null"/> when they are the same.
    /// </summary>
    internal static string? VersionNote(string file, Version? built, Version? tool)
        => built is null || tool is null || built == tool
            ? null
            : $"{file} is built against Dataverse.Fluent {built.ToString(3)}; this tool reads it with {tool.ToString(3)}.";

    /// <summary>
    /// Whether the tool's runtime has the assembly at the version asked for, or a later one. Such an assembly is the
    /// runtime's for the model too, and the copy in the project's output folder is not loaded.
    /// </summary>
    internal static bool IsSuppliedByTheRuntime(AssemblyName assemblyName)
        => assemblyName.Name is { } name
            && RuntimeVersion(name) is { } has
            && (assemblyName.Version is not { } wanted || wanted <= has);

    // The version of the runtime's assembly of that name; null when the runtime has none.
    private static Version? RuntimeVersion(string name)
        => RuntimeVersions.GetOrAdd(name, static n =>
        {
            if (n.AsSpan().IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                return null;

            var path = Path.Combine(RuntimeDirectory, n + ".dll");
            try
            {
                return File.Exists(path) ? AssemblyName.GetAssemblyName(path).Version : null;
            }
            catch (BadImageFormatException)
            {
                // A native library of the runtime.
                return null;
            }
        });

    // A model that needs a newer System.Text.Json (or another assembly Dataverse.Fluent reads its types from) than the
    // runtime has would be bound to the project's copy, and its attributes would not be the types the mapping looks
    // for. That gives findings for a correct model, so the run stops here.
    private void RefuseANewerRuntimeAssembly(Assembly assembly, string assemblyPath)
    {
        var references = assembly.GetReferencedAssemblies();
        foreach (var name in Exchanged)
        {
            var has = RuntimeVersion(name)!;
            var needs = references.FirstOrDefault(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))?.Version;

            // The copy in the output folder is the newest any of the project's dependencies asks for.
            if (PathOf(new AssemblyName(name)) is { } local
                && AssemblyName.GetAssemblyName(local).Version is { } shipped
                && (needs is null || shipped > needs))
            {
                needs = shipped;
            }

            if (needs is not null && needs > has)
            {
                throw new ToolException(
                    $"{Path.GetFileName(assemblyPath)} needs {name} {needs}, and the .NET {Environment.Version} this tool runs on has {has}. " +
                    $"The tool reads a model with its runtime's {name}, so it cannot check this project. " +
                    $"Install a .NET runtime that has {name} {needs.Major} or later; the tool runs on the newest runtime installed.");
            }
        }
    }

    /// <summary>The models of <paramref name="assembly"/>, optionally narrowed to the named types.</summary>
    /// <exception cref="ToolException">
    /// No model has one of the names, or a model uses an assembly that could not be loaded. The second is the tool
    /// failing to read the project, and not a mistake in the model to report as a finding.
    /// </exception>
    /// <param name="assembly">The project's assembly.</param>
    /// <param name="names">The names of the models to keep; none keeps them all.</param>
    /// <param name="mappings">The mappings that say what a model is: <see cref="CreateMappings"/>, or the default,
    /// the library's attributes alone.</param>
    public static IReadOnlyList<Type> FindModels(Assembly assembly, IReadOnlyList<string> names, DataverseMappings? mappings = null)
    {
        mappings ??= new DataverseMappings();
        var models = Chosen(assembly, names, mappings);
        foreach (var model in models)
        {
            try
            {
                mappings.For(model);
            }
            catch (Exception ex) when (ex is FileNotFoundException or FileLoadException)
            {
                throw MissingDependency(assembly, model.Name, ex);
            }
            catch (Exception ex) when (ex is InvalidOperationException or TypeLoadException or IOException or BadImageFormatException or ArgumentException or NotSupportedException)
            {
                // A mapping that is wrong in itself: the validator reports it.
            }
        }

        return models;
    }

    /// <summary>
    /// A sentence that names the assemblies the project asked for and nothing supplied, to add to a message about
    /// models that were not found: a class that uses one of them is not read as a model. Empty when there are none.
    /// </summary>
    public static string MissingNote(Assembly assembly)
    {
        var missing = Missing(assembly);
        return missing.Count == 0
            ? ""
            : $" {string.Join(", ", missing.Select(Display))} could not be loaded, so a class that uses {(missing.Count == 1 ? "it" : "them")} was not read. {Advice(assembly)}";
    }

    private static List<AssemblyName> Missing(Assembly assembly)
    {
        if (GetLoadContext(assembly) is not ModelLoader context)
            return [];

        lock (context._missing)
            return [.. context._missing];
    }

    private static string Display(AssemblyName name) => name.Version is { } version ? $"{name.Name} {version}" : name.Name ?? name.FullName;

    private static string Advice(Assembly assembly)
        => GetLoadContext(assembly) is ModelLoader { _hasPackageFolders: false }
            ? "Pass the project (.csproj) in place of the assembly: the tool then finds the assemblies of its NuGet packages."
            : "Restore the project's packages and build it, then run again.";

    private static ToolException MissingDependency(Assembly assembly, string? model, Exception ex)
    {
        var missing = Missing(assembly);
        var named = missing.Count > 0
            ? string.Join(", ", missing.Select(Display))
            : (ex as FileNotFoundException)?.FileName ?? (ex as FileLoadException)?.FileName ?? ex.Message;
        return new ToolException(
            $"{(model is null ? $"{assembly.GetName().Name}.dll" : model)} cannot be read: {named} could not be loaded. {Advice(assembly)}", ex);
    }

    private static IReadOnlyList<Type> Chosen(Assembly assembly, IReadOnlyList<string> names, DataverseMappings mappings)
    {
        IReadOnlyList<Type> models;
        try
        {
            models = DataverseSchemaValidator.FindModels(assembly, mappings);
        }
        catch (Exception ex) when (ex is FileNotFoundException or FileLoadException)
        {
            // An attribute on a class, from an assembly that is not there.
            throw MissingDependency(assembly, null, ex);
        }

        if (names.Count == 0)
            return models;

        var chosen = new List<Type>();
        foreach (var name in names)
        {
            var matches = models.Where(t => string.Equals(t.FullName, name, StringComparison.Ordinal)
                || string.Equals(t.FullName?.Replace('+', '.'), name, StringComparison.Ordinal)
                || string.Equals(t.Name, name, StringComparison.Ordinal)).ToList();
            if (matches.Count == 0)
                throw new ToolException($"No model named '{name}' in {assembly.GetName().Name}.{MissingNote(assembly)}");
            if (matches.Count > 1)
                throw new ToolException($"'{name}' matches {string.Join(", ", matches.Select(m => m.FullName))}; use the full name.");
            chosen.AddRange(matches);
        }

        return chosen.Distinct().ToList();
    }

    /// <summary>
    /// Creates the named <see cref="IDataverseNameResolver"/> from the project and returns the mappings it gives. The
    /// resolver is not registered for the process: the run reads the project's models by these mappings alone.
    /// </summary>
    public static DataverseMappings CreateMappings(Assembly assembly, string typeName)
    {
        var type = assembly.GetType(typeName)
            ?? GetLoadContext(assembly)?.Assemblies.Select(a => a.GetType(typeName)).FirstOrDefault(t => t is not null)
            ?? throw new ToolException($"No type named '{typeName}' in {assembly.GetName().Name} or its dependencies.");

        if (!typeof(IDataverseNameResolver).IsAssignableFrom(type))
            throw new ToolException($"{typeName} does not implement IDataverseNameResolver.");

        IDataverseNameResolver resolver;
        try
        {
            resolver = (IDataverseNameResolver)Activator.CreateInstance(type)!;
        }
        catch (MissingMethodException ex)
        {
            throw new ToolException($"{typeName} needs a public parameterless constructor to be created by the tool.", ex);
        }

        return new DataverseMappings(resolver);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is { } name && Shared.Contains(name))
            return null;

        // The default context supplies it. A newer version than the runtime's is loaded from the project, as before:
        // RefuseANewerRuntimeAssembly has stopped the run if it is one the mapping depends on.
        if (IsSuppliedByTheRuntime(assemblyName))
            return null;

        return PathOf(assemblyName) is { } path ? LoadFromBytes(path) : null;
    }

    // In the output folder, or else in one of the project's package folders.
    private string? PathOf(AssemblyName assemblyName)
        => _resolver.ResolveAssemblyToPath(assemblyName)
            ?? (assemblyName.Name is { } name && string.IsNullOrEmpty(assemblyName.CultureName) && _packages.TryGetValue(name, out var path) ? path : null);

    // The .deps.json beside the assembly lists each package's runtime assemblies by their path in the package, and
    // the package's folder under a package folder: "lib/net6.0/Newtonsoft.Json.dll" in "newtonsoft.json/13.0.3".
    private static Dictionary<string, string> PackageAssemblies(string assemblyPath, IReadOnlyList<string> packageFolders)
    {
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var depsPath = Path.ChangeExtension(assemblyPath, ".deps.json");
        if (packageFolders.Count == 0 || !File.Exists(depsPath))
            return found;

        JsonNode? deps;
        try
        {
            deps = JsonNode.Parse(File.ReadAllBytes(depsPath));
        }
        catch (JsonException)
        {
            return found;
        }

        if (deps?["targets"] is not JsonObject targets || deps["libraries"] is not JsonObject libraries)
            return found;

        var target = (Text(deps["runtimeTarget"]?["name"]) is { } runtimeTarget ? targets[runtimeTarget] : null) ?? targets.FirstOrDefault().Value;
        foreach (var (library, entry) in target as JsonObject ?? [])
        {
            if (libraries[library] is not JsonObject info || Text(info["type"]) != "package" || entry?["runtime"] is not JsonObject assets)
                continue;

            var package = Text(info["path"]) ?? library.ToLowerInvariant();
            foreach (var (asset, _) in assets)
            {
                var path = packageFolders.Select(f => Path.GetFullPath(Path.Combine(f, package, asset))).FirstOrDefault(File.Exists);
                if (path is not null)
                    found.TryAdd(Path.GetFileNameWithoutExtension(asset), path);
            }
        }

        return found;

        static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
    }

    protected override IntPtr LoadUnmanagedDll(string unmanagedDllName)
        => _resolver.ResolveUnmanagedDllToPath(unmanagedDllName) is { } path ? LoadUnmanagedDllFromPath(path) : IntPtr.Zero;

    private Assembly LoadFromBytes(string path)
    {
        using var assembly = new MemoryStream(File.ReadAllBytes(path));
        var pdbPath = Path.ChangeExtension(path, ".pdb");
        if (!File.Exists(pdbPath))
            return LoadFromStream(assembly);

        using var pdb = new MemoryStream(File.ReadAllBytes(pdbPath));
        return LoadFromStream(assembly, pdb);
    }
}
