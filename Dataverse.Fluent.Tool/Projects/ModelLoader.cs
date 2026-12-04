using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using Dataverse.Fluent.Schema;

namespace Dataverse.Fluent.Tool.Projects;

/// <summary>
/// Loads a project's assembly, and the dependencies it brings, into a context of its own. <c>Dataverse.Fluent</c> and
/// <c>Dataverse.Fluent.Schema</c> resolve to the tool's copies, so the models' attributes are the types the validator
/// reads. So do the assemblies of the tool's .NET runtime, <c>System.Text.Json</c> among them, whatever copies the
/// project's output folder holds: the mapping reads <c>[JsonPropertyName]</c> and <c>[JsonIgnore]</c> as the runtime's
/// types, and sees none of them on a model bound to another copy. Assemblies are loaded from memory, so the files
/// stay unlocked and the project can be rebuilt after a fix.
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

    private ModelLoader(string assemblyPath)
        : base($"dataverse-fluent: {Path.GetFileName(assemblyPath)}", isCollectible: true)
    {
        _resolver = new AssemblyDependencyResolver(assemblyPath);
    }

    /// <summary>Loads the assembly at <paramref name="assemblyPath"/>.</summary>
    /// <exception cref="ToolException">
    /// It was built against a newer Dataverse.Fluent than the tool's, or needs a newer version of a runtime assembly
    /// than the tool's runtime has.
    /// </exception>
    public static Assembly Load(string assemblyPath)
    {
        var context = new ModelLoader(assemblyPath);
        var assembly = context.LoadFromBytes(assemblyPath);

        var tool = typeof(DataverseClient).Assembly.GetName().Version;
        var referenced = assembly.GetReferencedAssemblies().FirstOrDefault(a => string.Equals(a.Name, "Dataverse.Fluent", StringComparison.OrdinalIgnoreCase))?.Version;
        if (referenced is not null && tool is not null && referenced > tool)
        {
            throw new ToolException(
                $"{Path.GetFileName(assemblyPath)} is built against Dataverse.Fluent {referenced.ToString(3)}, which is newer than this tool's " +
                $"{tool.ToString(3)}. Update the tool: dotnet tool update --global Dataverse.Fluent.Tool");
        }

        context.RefuseANewerRuntimeAssembly(assembly, assemblyPath);
        return assembly;
    }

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
            if (_resolver.ResolveAssemblyToPath(new AssemblyName(name)) is { } local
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
    public static IReadOnlyList<Type> FindModels(Assembly assembly, IReadOnlyList<string> names)
    {
        var models = DataverseSchemaValidator.FindModels(assembly);
        if (names.Count == 0)
            return models;

        var chosen = new List<Type>();
        foreach (var name in names)
        {
            var matches = models.Where(t => string.Equals(t.FullName, name, StringComparison.Ordinal)
                || string.Equals(t.FullName?.Replace('+', '.'), name, StringComparison.Ordinal)
                || string.Equals(t.Name, name, StringComparison.Ordinal)).ToList();
            if (matches.Count == 0)
                throw new ToolException($"No model named '{name}' in {assembly.GetName().Name}.");
            if (matches.Count > 1)
                throw new ToolException($"'{name}' matches {string.Join(", ", matches.Select(m => m.FullName))}; use the full name.");
            chosen.AddRange(matches);
        }

        return chosen.Distinct().ToList();
    }

    /// <summary>Creates the named <see cref="IDataverseNameResolver"/> from the project and registers it.</summary>
    public static void RegisterResolver(Assembly assembly, string typeName)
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

        DataverseTypeMapping.RegisterResolver(resolver);
    }

    protected override Assembly? Load(AssemblyName assemblyName)
    {
        if (assemblyName.Name is { } name && Shared.Contains(name))
            return null;

        // The default context supplies it. A newer version than the runtime's is loaded from the project, as before:
        // RefuseANewerRuntimeAssembly has stopped the run if it is one the mapping depends on.
        if (IsSuppliedByTheRuntime(assemblyName))
            return null;

        return _resolver.ResolveAssemblyToPath(assemblyName) is { } path ? LoadFromBytes(path) : null;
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
