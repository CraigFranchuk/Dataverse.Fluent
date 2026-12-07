using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Dataverse.Fluent.Tool.Projects;

/// <summary>A built project: the assembly that holds its models, and the source files they are declared in.</summary>
/// <param name="AssemblyPath">The assembly that holds the models.</param>
/// <param name="SourceFiles">The project's source files; none for an assembly given on its own.</param>
/// <param name="PackageFolders">The folders the project's NuGet packages are restored to, where the assemblies a class
/// library's output folder does not hold are found; none for an assembly given on its own.</param>
/// <param name="ParseOptions">The preprocessor symbols and language version the source is compiled with, for the
/// framework and configuration that were built: they decide which branch of an <c>#if</c> is the code.</param>
internal sealed record ProjectOutput(string AssemblyPath, IReadOnlyList<string> SourceFiles, IReadOnlyList<string>? PackageFolders = null, CSharpParseOptions? ParseOptions = null);

/// <summary>A project's own source, read without building it.</summary>
/// <param name="SourceFiles">The project's source files.</param>
/// <param name="Nullable">The project's nullable context (its <c>Nullable</c> property), which a file can change with
/// <c>#nullable</c>.</param>
/// <param name="GlobalUsings">The global usings the build adds (the project's <c>Using</c> items, which hold its implicit
/// usings), each as it follows <c>global using</c>: <c>System</c>, <c>static System.Math</c>, <c>Json = System.Text.Json</c>.</param>
/// <param name="Framework">The target framework the project was read for when it has several and none was asked for;
/// otherwise <see langword="null"/>.</param>
/// <param name="ParseOptions">The preprocessor symbols and language version the source is compiled with, for the
/// framework and configuration that were read: they decide which branch of an <c>#if</c> is the code.</param>
/// <param name="PackageFolders">The folders the project's NuGet packages are restored to: a package's source file in one
/// is not edited.</param>
internal sealed record ProjectSources(IReadOnlyList<string> SourceFiles, NullableContextOptions Nullable, IReadOnlyList<string> GlobalUsings, string? Framework = null, CSharpParseOptions? ParseOptions = null, IReadOnlyList<string>? PackageFolders = null);

/// <summary>Builds a project and finds its output, or takes a built assembly as it is.</summary>
internal interface IProjectResolver
{
    Task<ProjectOutput> ResolveAsync(ToolSettings settings, bool build, CancellationToken ct);

    /// <summary>The project's source files, without a build: scaffolding works on models that do not compile yet.</summary>
    Task<ProjectSources> ReadSourcesAsync(ToolSettings settings, CancellationToken ct);
}

/// <summary>Runs <c>dotnet build</c> and asks MSBuild for <c>TargetPath</c> and the <c>Compile</c> items.</summary>
internal sealed class DotnetProjectResolver(TextWriter log) : IProjectResolver
{
    public async Task<ProjectOutput> ResolveAsync(ToolSettings settings, bool build, CancellationToken ct)
    {
        var target = Path.GetFullPath(settings.Target);
        if (target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            if (!File.Exists(target))
                throw new ToolException($"'{settings.Target}' does not exist.");
            return new ProjectOutput(target, []);
        }

        var project = FindProject(target, settings.Target);

        if (build)
        {
            log.WriteLine($"Building {Path.GetFileName(project)}...");
            var args = new List<string> { "build", project, "-c", settings.Configuration, "-nologo", "-v:q" };
            if (settings.Framework is { } tfm)
                args.AddRange(["-f", tfm]);

            var (exit, stdout, stderr) = await RunDotnetAsync(project, args, ct).ConfigureAwait(false);
            if (exit != 0)
                throw new ToolException($"The build failed:{Environment.NewLine}{Tail(stdout + stderr, 40)}");
        }

        // A multi-targeted project has no output of its own: its first framework's is used.
        var (properties, _) = await EvaluateAsync(project, settings.Configuration, settings.Framework, ct).ConfigureAwait(false);
        var targetPath = (string?)properties["Properties"]?["TargetPath"];
        if (string.IsNullOrEmpty(targetPath))
            throw new ToolException($"MSBuild did not report an output for {Path.GetFileName(project)}.");

        if (!File.Exists(targetPath))
        {
            throw new ToolException(build
                ? $"The build did not produce {targetPath}."
                : $"{targetPath} does not exist. Build the project, or leave out --no-build.");
        }

        return new ProjectOutput(targetPath, Sources(project, properties), PackageFolders(properties), ParseOptions(properties));
    }

    // DefineConstants as the compiler gets it (DEBUG, NET10_0, NET8_0_OR_GREATER, the project's own), and LangVersion.
    private static CSharpParseOptions ParseOptions(JsonObject properties)
    {
        var symbols = ((string?)properties["Properties"]?["DefineConstants"] ?? "").Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var options = CSharpParseOptions.Default.WithPreprocessorSymbols(symbols);

        // A version this tool's compiler does not know is read as the newest it does.
        return (string?)properties["Properties"]?["LangVersion"] is { Length: > 0 } language && LanguageVersionFacts.TryParse(language, out var version)
            ? options.WithLanguageVersion(version)
            : options;
    }

    // Set by the restore (obj/*.nuget.g.props): the global packages folder, then the fallback folders.
    private static List<string> PackageFolders(JsonObject properties)
        => [.. ((string?)properties["Properties"]?["NuGetPackageFolders"] ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)];

    public async Task<ProjectSources> ReadSourcesAsync(ToolSettings settings, CancellationToken ct)
    {
        var target = Path.GetFullPath(settings.Target);
        if (target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
            throw new ToolException("scaffold edits source, so it needs the project (.csproj), not a built assembly.");

        var project = FindProject(target, settings.Target);

        // A multi-targeted project can set these per framework: they are read for its first, like the assembly.
        var (properties, first) = await EvaluateAsync(project, settings.Configuration, settings.Framework, ct).ConfigureAwait(false);

        return new ProjectSources(Sources(project, properties), Nullable((string?)properties["Properties"]?["Nullable"]), GlobalUsings(properties), first, ParseOptions(properties), PackageFolders(properties));
    }

    /// <summary>The <c>Nullable</c> property as the compiler reads it: <c>annotations</c> and <c>warnings</c> are not off (#266).</summary>
    internal static NullableContextOptions Nullable(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        "enable" => NullableContextOptions.Enable,
        "annotations" => NullableContextOptions.Annotations,
        "warnings" => NullableContextOptions.Warnings,
        _ => NullableContextOptions.Disable
    };

    // The project's properties and items for one framework: the one asked for, or else its only one, or else the first
    // of several (which is then returned as well).
    private static async Task<(JsonObject Properties, string? First)> EvaluateAsync(string project, string configuration, string? framework, CancellationToken ct)
    {
        var (properties, failure) = await TryQueryAsync(project, configuration, framework, forOneFramework: true, ct).ConfigureAwait(false);
        if (properties is not null)
            return (properties, null);

        if (framework is null)
        {
            // A multi-targeted project runs the target only once a framework is chosen. Evaluated without it, the
            // project gives its frameworks, or the error that stopped the first query.
            var (outer, outerFailure) = await TryQueryAsync(project, configuration, null, forOneFramework: false, ct).ConfigureAwait(false);
            if (outer is null)
                throw new ToolException(outerFailure!);

            if (FirstFramework(outer) is { } first)
            {
                (properties, failure) = await TryQueryAsync(project, configuration, first, forOneFramework: true, ct).ConfigureAwait(false);
                if (properties is not null)
                    return (properties, first);
            }
        }

        throw new ToolException(failure!);
    }

    // The Using items: the implicit usings the SDK adds, and the project's own, less the ones it removes.
    private static List<string> GlobalUsings(JsonObject properties)
    {
        var usings = new List<string>();
        foreach (var item in properties["Items"]?["Using"]?.AsArray() ?? [])
        {
            if ((string?)item?["Identity"] is not { Length: > 0 } name)
                continue;

            var isStatic = string.Equals((string?)item["Static"], "true", StringComparison.OrdinalIgnoreCase);
            var alias = (string?)item["Alias"];
            usings.Add($"{(isStatic ? "static " : "")}{(string.IsNullOrEmpty(alias) ? "" : alias + " = ")}{name}");
        }

        return usings;
    }

    private static string? FirstFramework(JsonObject properties)
        => ((string?)properties["Properties"]?["TargetFrameworks"])?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();

    // The project's own source only: generated files under obj are left out.
    private static List<string> Sources(string project, JsonObject properties)
    {
        var objDirectory = Path.Combine(Path.GetDirectoryName(project)!, "obj") + Path.DirectorySeparatorChar;
        return properties["Items"]?["Compile"]?.AsArray()
            .Select(i => (string?)i?["FullPath"])
            .OfType<string>()
            .Where(p => !p.StartsWith(objDirectory, StringComparison.OrdinalIgnoreCase) && File.Exists(p))
            .ToList() ?? [];
    }

    private static string FindProject(string target, string given)
    {
        if (Directory.Exists(target))
        {
            var projects = Directory.GetFiles(target, "*.csproj");
            return projects.Length switch
            {
                1 => projects[0],
                0 => throw new ToolException($"'{given}' holds no .csproj file."),
                _ => throw new ToolException($"'{given}' holds more than one .csproj file; name the one to use.")
            };
        }

        if (!File.Exists(target))
            throw new ToolException($"'{given}' does not exist.");
        if (!target.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
            throw new ToolException($"'{given}' is not a .csproj or .dll file.");
        return target;
    }

    private static async Task<(JsonObject? Properties, string? Failure)> TryQueryAsync(string project, string configuration, string? framework, bool forOneFramework, CancellationToken ct)
    {
        var args = new List<string>
        {
            "msbuild", project, "-getProperty:TargetPath", "-getProperty:TargetFrameworks", "-getProperty:Nullable", "-getProperty:NuGetPackageFolders",
            "-getProperty:DefineConstants", "-getProperty:LangVersion", "-getItem:Compile", "-getItem:Using", $"-p:Configuration={configuration}", "-nologo"
        };
        if (framework is not null)
            args.Add($"-p:TargetFramework={framework}");

        // The SDK adds the framework's symbols (NET10_0, NET8_0_OR_GREATER) to DefineConstants in this target, not when
        // the project is evaluated: without it the answer is "TRACE;DEBUG" and the project's own. Checked 2026-12-04
        // with the .NET SDK 11.0.100; ProjectResolverTests holds it to that.
        if (forOneFramework)
            args.Add("-t:AddImplicitDefineConstants");

        // The answer is on standard output; warnings and notices on standard error are not part of it.
        var (exit, stdout, stderr) = await RunDotnetAsync(project, args, ct).ConfigureAwait(false);
        return (exit == 0 ? FirstJsonObject(stdout) : null) is { } properties
            ? (properties, null)
            : (null, $"MSBuild could not evaluate {Path.GetFileName(project)}:{Environment.NewLine}{Tail(stdout + stderr, 20)}");
    }

    /// <summary>The first JSON object in <paramref name="text"/>, whatever is printed before or after it.</summary>
    internal static JsonObject? FirstJsonObject(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        for (var start = Array.IndexOf(bytes, (byte)'{'); start >= 0; start = Array.IndexOf(bytes, (byte)'{', start + 1))
        {
            try
            {
                var reader = new Utf8JsonReader(bytes.AsSpan(start));
                if (JsonNode.Parse(ref reader) is JsonObject found)
                    return found;
            }
            catch (JsonException)
            {
                // Not the start of the answer: a brace in a message printed before it.
            }
        }

        return null;
    }

    // Run in the project's folder (#272): the SDK is the one its global.json chooses, found from the working directory
    // upward, as it is for `dotnet build` run there. Run elsewhere, another folder's global.json, or none, chose it.
    private static async Task<(int ExitCode, string StandardOutput, string StandardError)> RunDotnetAsync(string project, IEnumerable<string> args, CancellationToken ct)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            WorkingDirectory = Path.GetDirectoryName(project)!,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false
        };
        foreach (var arg in args)
            start.ArgumentList.Add(arg);

        // A build that runs in parallel (a project with several frameworks) starts MSBuild worker nodes, which inherit
        // the pipes to dotnet's output. A node kept for reuse lives for minutes after the build, holding them open:
        // the tool waited for the end of the output until it exited, with the build long done (#276).
        start.ArgumentList.Add("-nodeReuse:false");

        using var process = Process.Start(start) ?? throw new ToolException("Could not start 'dotnet'.");
        var stdout = process.StandardOutput.ReadToEndAsync(CancellationToken.None);
        var stderr = process.StandardError.ReadToEndAsync(CancellationToken.None);
        try
        {
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // A cancelled run stops dotnet too, and what it started (MSBuild's nodes, a task's process): left running,
            // a build goes on writing to the project's output after the tool has said it was cancelled (#272).
            Stop(process);
            throw;
        }

        return (process.ExitCode, await stdout.ConfigureAwait(false), await stderr.ConfigureAwait(false));
    }

    private static void Stop(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // It ended on its own, or cannot be stopped; the run is cancelled either way.
        }
    }

    private static string Tail(string text, int lines)
        => string.Join(Environment.NewLine, text.ReplaceLineEndings("\n").Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(lines));
}
