using Azure.Core;
using Azure.Identity;
using Dataverse.Fluent.Models;
using Dataverse.Fluent.Schema;
using Dataverse.Fluent.Tool.Fixing;
using Dataverse.Fluent.Tool.Projects;
using Dataverse.Fluent.Tool.Scaffolding;

namespace Dataverse.Fluent.Tool;

/// <summary>Runs the <c>validate</c> and <c>fix</c> commands.</summary>
/// <param name="output">Where the report is written.</param>
/// <param name="errors">Where the reason is written when the tool could not run: standard error, so that the report
/// on standard output can be piped or saved on its own.</param>
/// <param name="projects">Finds a project's assembly and source.</param>
/// <param name="connect">Connects to the environment.</param>
/// <param name="verify">The check of a file's planned edits, which returns what is wrong with them or
/// <see langword="null"/>. Default: <see cref="SourceFile.Verify"/>.</param>
internal sealed class ToolRunner(
    TextWriter output,
    TextWriter errors,
    IProjectResolver projects,
    Func<ToolSettings, IDataverseTransport> connect,
    Func<SourceFile, string?>? verify = null)
{
    /// <summary>Connects with <c>DefaultAzureCredential</c>, or a browser sign-in with <c>--interactive</c>.</summary>
    public static IDataverseTransport Connect(ToolSettings settings)
    {
        TokenCredential credential = settings.Interactive
            ? new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions { TenantId = settings.TenantId })
            : new DefaultAzureCredential(new DefaultAzureCredentialOptions { TenantId = settings.TenantId });

        return new DataverseHttpTransport(new DataverseClientOptions { BaseUrl = settings.WebApiUrl, Credential = credential });
    }

    public Task<int> ValidateAsync(ToolSettings settings, CancellationToken ct)
        => GuardAsync(settings, async () =>
        {
            var project = await projects.ResolveAsync(settings, build: !settings.NoBuild, ct).ConfigureAwait(false);
            var (report, models) = await ValidateProjectAsync(settings, project, ct).ConfigureAwait(false);

            output.WriteLine();
            ReportWriter.WriteFindings(output, report.Findings);
            if (report.Findings.Count > 0)
                output.WriteLine();
            ReportWriter.WriteSummary(output, models, report.Findings, mentionFix: project.SourceFiles.Count > 0);
            return ExitCode(report.Findings, settings);
        }, ct);

    public Task<int> FixAsync(ToolSettings settings, CancellationToken ct)
        => GuardAsync(settings, async () =>
        {
            if (settings.Target.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                throw new ToolException("fix edits source, so it needs the project (.csproj), not a built assembly.");

            var project = await projects.ResolveAsync(settings, build: !settings.NoBuild, ct).ConfigureAwait(false);
            if (settings.NoBuild)
                RefuseAnAssemblyOlderThanItsSource(project, BaseDirectory(settings));

            var (report, models) = await ValidateProjectAsync(settings, project, ct).ConfigureAwait(false);

            // An attribute or a type that a fix writes is qualified unless its namespace is imported, perhaps by the
            // project (<Using Include="Dataverse.Fluent" />, implicit usings), which is not in the source.
            var sources = await projects.ReadSourcesAsync(settings, ct).ConfigureAwait(false);
            var fixer = SourceFixer.Load(project.SourceFiles, sources.GlobalUsings, project.ParseOptions);
            var plan = fixer.Plan(report.Findings, settings.ChangeTypes);
            var baseDirectory = BaseDirectory(settings);

            // A fix whose file is held back was not applied.
            var held = HoldBackWrongEdits(plan.Changed, () => ModelSemantics.Create([.. plan.Files.Values], sources.GlobalUsings, sources.Nullable), settings, baseDirectory);
            if (held.Count > 0)
            {
                plan = plan with
                {
                    Outcomes = [.. plan.Outcomes.Select(o => o.Applied && held.Contains(o.File!) ? o with { NotAppliedBecause = "the edit to its file was held back." } : o)]
                };
            }

            var applied = plan.Outcomes.Where(o => o.Applied).Select(o => o.Finding).ToHashSet();
            output.WriteLine();

            if (settings.DryRun)
            {
                foreach (var file in plan.Changed)
                    output.Write(file.Diff(ReportWriter.Relative(file.Path, baseDirectory)));
                if (plan.Changed.Any())
                    output.WriteLine();
                WarnOfFilesThatCannotBeWritten(plan.Changed);
            }
            else
            {
                SourceFixer.Write(plan);
            }

            ReportWriter.WriteFixes(output, plan, baseDirectory);
            if (!settings.DryRun && plan.Outcomes.Any(o => o.Applied && o.Finding.Fix!.Kind == SchemaFixKind.SetType))
                output.WriteLine("A changed type can break code that uses the property: build the project to find it.");

            var manual = report.Findings.Where(f => !applied.Contains(f)).ToList();
            var verb = settings.DryRun ? "can be fixed" : "fixed";
            output.WriteLine();
            output.WriteLine($"{applied.Count} finding{(applied.Count == 1 ? "" : "s")} {verb} in {plan.Changed.Count()} file{(plan.Changed.Count() == 1 ? "" : "s")}.{(settings.DryRun ? " Nothing was written (--dry-run)." : "")}");

            if (!settings.DryRun && applied.Count > 0 && !settings.NoBuild)
            {
                // Check the result: rebuild and validate again.
                output.WriteLine();
                project = await projects.ResolveAsync(settings, build: true, ct).ConfigureAwait(false);
                (report, models) = await ValidateProjectAsync(settings, project, ct).ConfigureAwait(false);
                manual = [.. report.Findings];
            }

            if (manual.Count > 0)
            {
                output.WriteLine();
                output.WriteLine(settings.DryRun || applied.Count == 0 || settings.NoBuild ? "Needs a manual change:" : "Still to change by hand:");
                ReportWriter.WriteFindings(output, manual);
            }

            output.WriteLine();
            ReportWriter.WriteSummary(output, models, manual, mentionFix: false);

            // The exit code describes the models as the run leaves them. A dry run leaves them as they were, so it
            // exits as validate would on them; read from the findings it could not fix, it passed whenever every
            // error could be fixed, and a CI step that ran it let broken models through (#268).
            return held.Count > 0 ? ExitCodes.Failure
                : ExitCode(settings.DryRun ? report.Findings : manual, settings);
        }, ct);

    // The findings are read from the assembly and the fixes are made to the source. When the source has changed since
    // the build (by hand, or by an earlier fix --no-build, which does not rebuild), the findings are not the source's:
    // a fix can be made a second time, or to code that no longer has the mistake.
    private static void RefuseAnAssemblyOlderThanItsSource(ProjectOutput project, string? baseDirectory)
    {
        var built = File.GetLastWriteTimeUtc(project.AssemblyPath);
        var newer = project.SourceFiles.Where(f => File.GetLastWriteTimeUtc(f) > built).ToList();
        if (newer.Count == 0)
            return;

        throw new ToolException(
            $"{ReportWriter.Relative(newer[0], baseDirectory).Replace('\\', '/')}{(newer.Count > 1 ? $" and {newer.Count - 1} more" : "")} changed after {Path.GetFileName(project.AssemblyPath)} was built, " +
            "so the findings would not be those of the source. Build the project, or leave out --no-build.");
    }

    /// <summary>
    /// Fills in the project's models from the environment, or with <c>--table</c> writes a new model for a table.
    /// Exits with 1 when a model or property could not be matched.
    /// </summary>
    public Task<int> ScaffoldAsync(ToolSettings settings, CancellationToken ct)
        => GuardAsync(settings, () => settings.Table is null ? ScaffoldProjectAsync(settings, ct) : ScaffoldTableAsync(settings, ct), ct);

    private async Task<int> ScaffoldProjectAsync(ToolSettings settings, CancellationToken ct)
    {
        var sources = await projects.ReadSourcesAsync(settings, ct).ConfigureAwait(false);
        var files = sources.SourceFiles.Select(f => SourceFile.Read(f, sources.ParseOptions)).ToList();
        if (sources.Framework is { } framework)
            output.WriteLine($"Reading the project for {framework}, its first target framework. Source that only another framework compiles is not read: name it with --framework.");
        output.WriteLine($"Scaffolding from {settings.WebApiUrl}...");

        ScaffoldResult result;
        var transport = connect(settings);
        try
        {
            result = await new ModelScaffolder(transport, sources.Nullable, settings.Enums, sources.GlobalUsings, settings.Skip).ScaffoldAsync(files, settings.Types, ct).ConfigureAwait(false);
        }
        finally
        {
            (transport as IDisposable)?.Dispose();
        }

        if (result.Models == 0)
            throw new ToolException("The project has no class with [DataverseEntity] or [EntitySet] to fill in. Use --table to write a new model.");

        var baseDirectory = BaseDirectory(settings);
        var held = HoldBackWrongEdits(result.Changed, () => ModelSemantics.Create(files, sources.GlobalUsings, sources.Nullable), settings, baseDirectory);
        var changes = result.Changes.Where(c => !held.Contains(c.File)).ToList();
        output.WriteLine();
        if (settings.DryRun)
        {
            foreach (var file in result.Changed)
                output.Write(file.Diff(ReportWriter.Relative(file.Path, baseDirectory)));
            if (result.Changed.Any())
                output.WriteLine();
            WarnOfFilesThatCannotBeWritten(result.Changed);
        }
        else
        {
            SourceFile.WriteAll([.. result.Changed]);
        }

        foreach (var group in changes.GroupBy(c => c.File))
        {
            output.WriteLine(ReportWriter.Relative(group.Key, baseDirectory));
            foreach (var change in group)
                output.WriteLine($"  {change.Location}  {change.Description}");
        }

        WriteMisses(result.Misses, "A property that is not a column: mark it [JsonIgnore], or leave it out with --skip Model.Property.");

        if (result.Skipped.Count > 0)
        {
            output.WriteLine();
            output.WriteLine("Left as they are (validate checks them):");
            foreach (var skipped in result.Skipped)
                output.WriteLine($"  {skipped.Location}  {skipped.Reason}");
        }

        var types = changes.Count(c => c.TypeChanged);
        var changed = changes.Count;
        output.WriteLine();
        output.WriteLine($"{result.Models} model{Plural(result.Models)} read: {changed} change{Plural(changed)}{(settings.DryRun ? " to make" : "")}, " +
            $"{types} type{Plural(types)} changed, {result.Misses.Count} not matched, {result.Skipped.Count} left as {(result.Skipped.Count == 1 ? "it is" : "they are")}." +
            $"{(held.Count > 0 ? $" {held.Count} file{Plural(held.Count)} held back." : "")}" +
            $"{(settings.DryRun ? " Nothing was written (--dry-run)." : "")}");
        if (types > 0 && !settings.DryRun)
            output.WriteLine("A changed type can break code that uses the property: build the project to find it.");

        return held.Count > 0 ? ExitCodes.Failure
            : result.Misses.Count > 0 ? ExitCodes.Findings
            : ExitCodes.Success;
    }

    private async Task<int> ScaffoldTableAsync(ToolSettings settings, CancellationToken ct)
    {
        if (settings.Columns.Count == 0)
            throw new ToolException("--table needs --columns: the logical names of the columns the model gets, e.g. --columns title,customerid.");
        if (string.IsNullOrWhiteSpace(settings.Output))
            throw new ToolException("--table needs --output: the file to write.");

        // Written into the file as they are given: checked before the environment is read (#270).
        if (settings.ClassName is { } givenClass && ModelText.NameProblem(givenClass) is { } classProblem)
            throw new ToolException($"--class: {classProblem}.");
        if (settings.Namespace is { } givenNamespace && givenNamespace.Split('.').Select(ModelText.NameProblem).FirstOrDefault(p => p is not null) is { } namespaceProblem)
            throw new ToolException($"--namespace '{givenNamespace}': {namespaceProblem}.");

        // Refused in a dry run too: it ends as the real run would (#268).
        var path = Path.GetFullPath(settings.Output);
        if (File.Exists(path))
            throw new ToolException($"'{settings.Output}' exists. To add to that model, add the properties to its class and run scaffold on the project.");

        output.WriteLine($"Scaffolding {settings.Table} from {settings.WebApiUrl}...");

        ScaffoldedModel model;
        var transport = connect(settings);
        try
        {
            model = await DataverseModelScaffolder.ScaffoldAsync(transport, new ScaffoldRequest
            {
                LogicalName = settings.Table,
                Properties = [.. settings.Columns.Distinct(StringComparer.OrdinalIgnoreCase).Select(c => new ScaffoldProperty(c))],
                IncludeChoiceOptions = settings.Enums
            }, ct).ConfigureAwait(false);
        }
        finally
        {
            (transport as IDisposable)?.Dispose();
        }

        if (!model.TableFound)
            throw new ToolException(model.Message + (model.Suggestion is null ? "" : " " + model.Suggestion));

        var className = settings.ClassName ?? ModelText.Identifier(model.SchemaName ?? model.LogicalName) ?? "Model";
        var names = new HashSet<string>(StringComparer.Ordinal) { className.TrimStart('@') };
        var properties = new List<(ScaffoldedProperty, string)>();
        foreach (var property in model.Properties.Where(p => p.Kind != ScaffoldedPropertyKind.NotFound))
        {
            // A property cannot have its class's name, and two columns can give the same name.
            var name = ModelText.Identifier(property.SchemaName ?? property.LogicalName) ?? "Column";
            while (!names.Add(name))
                name += "Value";
            properties.Add((property, name));
        }

        var misses = model.Properties.Where(p => p.Kind == ScaffoldedPropertyKind.NotFound)
            .Select(p => new ScaffoldMiss(p.Name, p.Message!, p.Suggestion)).ToList();
        if (properties.Count == 0)
        {
            WriteMisses(misses);
            throw new ToolException($"None of the columns exist on {model.LogicalName}, so no model was written.");
        }

        var text = ModelText.NewModel(model, className, settings.Namespace, properties, settings.Enums);

        // Every line of the model is the tool's, so it must compile on its own: what --class and --namespace name
        // that the checks above let through (a class called "required"), or a fault in the tool (#270).
        if (ModelSemantics.NewFileProblem(text) is { } problem)
        {
            output.WriteLine();
            output.Write(text);
            throw new ToolException($"The model above would not compile ({problem}), so it was not written. Unless --class or --namespace is the cause, this is a fault in the tool: please report it with the model.");
        }

        output.WriteLine();
        if (settings.DryRun)
        {
            output.Write(text);
        }
        else
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, text.ReplaceLineEndings(), ct).ConfigureAwait(false);
        }

        WriteMisses(misses);
        var count = $"{properties.Count} propert{(properties.Count == 1 ? "y" : "ies")}, {misses.Count} not matched";
        output.WriteLine();
        output.WriteLine(settings.DryRun
            ? $"{className}: {count}. Nothing was written (--dry-run)."
            : $"Wrote {className} to {settings.Output}: {count}.");

        return misses.Count > 0 ? ExitCodes.Findings : ExitCodes.Success;
    }

    // --dry-run writes nothing, but says now what would stop the real run: a file that is read-only or in use.
    private void WarnOfFilesThatCannotBeWritten(IEnumerable<SourceFile> changed)
    {
        var problems = SourceFile.WriteProblems(changed);
        foreach (var problem in problems)
            output.WriteLine($"warning: {problem} Without --dry-run, nothing would be written.");
        if (problems.Count > 0)
            output.WriteLine();
    }

    // Holds every edited file to what its edits were planned to do, before any file is written or shown. An edit that
    // breaks the source, or lands an attribute on the wrong declaration, is the tool's mistake: that file's edits are
    // dropped and its diff printed, and the other files go ahead. With --force the file is kept, with a warning.
    // Returns the paths of the files held back.
    private HashSet<string> HoldBackWrongEdits(IEnumerable<SourceFile> changed, Func<ModelSemantics> compile, ToolSettings settings, string? baseDirectory)
    {
        // The edited file must hold what was planned, and must not have an error in the code the tool wrote that the
        // file did not have: it is compiled as the project's source is read, without its packages.
        ModelSemantics? semantics = null;
        var check = verify ?? (f => f.Verify() ?? (semantics ??= compile()).CompileProblem(f));

        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in changed.ToList())
        {
            if (check(file) is not { } problem)
                continue;

            var name = ReportWriter.Relative(file.Path, baseDirectory);
            output.WriteLine();
            if (settings.Force)
            {
                output.WriteLine($"warning: the edit planned for {name} looks wrong: {problem}. It is kept (--force).");
                continue;
            }

            output.WriteLine($"error: the edit planned for {name} is wrong: {problem}. The file is left as it is:");
            output.Write(file.Diff(name));
            output.WriteLine("This is a fault in the tool, not in the model: please report it with the diff above. --force writes the file anyway.");

            file.Changes.Clear();
            file.Expected.Clear();
            held.Add(file.Path);
        }

        return held;
    }

    private void WriteMisses(IReadOnlyCollection<ScaffoldMiss> misses, string? hint = null)
    {
        if (misses.Count == 0)
            return;

        output.WriteLine();
        output.WriteLine("Not matched:");
        foreach (var miss in misses)
        {
            output.WriteLine($"  {miss.Location}  {miss.Message}");
            if (miss.Suggestion is not null)
                output.WriteLine($"        {miss.Suggestion}");
        }

        if (hint is not null)
            output.WriteLine(hint);
    }

    private static string Plural(int count) => count == 1 ? "" : "s";

    // The project's directory, which the report gives file paths relative to.
    private static string? BaseDirectory(ToolSettings settings)
        => Path.GetDirectoryName(Path.GetFullPath(settings.Target.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) ? settings.Target : Path.Combine(settings.Target, "x")));

    private async Task<(SchemaReport Report, int Models)> ValidateProjectAsync(ToolSettings settings, ProjectOutput project, CancellationToken ct)
    {
        var assembly = ModelLoader.Load(project.AssemblyPath, project.PackageFolders);
        if (settings.Resolver is { } resolver)
            ModelLoader.RegisterResolver(assembly, resolver);

        var models = ModelLoader.FindModels(assembly, settings.Types);
        if (models.Count == 0)
            throw new ToolException($"{assembly.GetName().Name} has no models: no class is mapped with [DataverseEntity] or [EntitySet]{(settings.Resolver is null ? " (use --resolver for models mapped by a resolver)" : "")}.{ModelLoader.MissingNote(assembly)}");

        var options = new SchemaValidationOptions { CheckSelect = !settings.NoSelectCheck };
        foreach (var ignore in settings.Ignore)
            Ignore(options, ignore, models);

        output.WriteLine($"Checking {models.Count} model{(models.Count == 1 ? "" : "s")} against {settings.WebApiUrl}...");

        var transport = connect(settings);
        try
        {
            return (await DataverseSchemaValidator.ValidateAsync(transport, models, options, ct).ConfigureAwait(false), models.Count);
        }
        finally
        {
            (transport as IDisposable)?.Dispose();
        }
    }

    private static int ExitCode(IReadOnlyCollection<SchemaFinding> findings, ToolSettings settings)
        => findings.Any(f => f.Severity == SchemaSeverity.Error || (settings.WarningsAsErrors && f.Severity == SchemaSeverity.Warning))
            ? ExitCodes.Findings
            : ExitCodes.Success;

    // The finding codes, read from SchemaCodes so a new code needs no change here.
    private static readonly string[] KnownCodes = [.. typeof(SchemaCodes)
        .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)
        .Where(f => f.IsLiteral && f.FieldType == typeof(string))
        .Select(f => (string)f.GetRawConstantValue()!)
        .Order(StringComparer.Ordinal)];

    // "DVS015" leaves the code out everywhere; "DVS015:Incident" for one model (and the models derived from it), and
    // "DVS015:Incident.PriorityCode" for one property. The model is named by its simple or full name.
    private static void Ignore(SchemaValidationOptions options, string ignore, IReadOnlyList<Type> models)
    {
        var colon = ignore.IndexOf(':');
        if (colon < 0)
        {
            options.IgnoreCodes.Add(ignore);
            return;
        }

        var (code, where) = (ignore[..colon], ignore[(colon + 1)..]);

        // A base class can be named as well: it stands for each model that inherits from it.
        var candidates = models.SelectMany(BaseTypes).Distinct().ToList();
        var types = candidates.Where(t => Named(t, where)).ToList();
        string? property = null;
        if (types.Count == 0 && where.LastIndexOf('.') is > 0 and var dot)
        {
            property = where[(dot + 1)..];
            types = [.. candidates.Where(t => Named(t, where[..dot]))];
        }

        if (types.Count == 0)
            throw new ToolException($"--ignore {ignore}: no model is named '{where}'{(property is null ? "" : $" or '{where[..where.LastIndexOf('.')]}'")}. Write the code alone, or CODE:Model or CODE:Model.Property.");

        foreach (var type in types)
        {
            if (property is not null && type.GetProperty(property, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance) is null)
                throw new ToolException($"--ignore {ignore}: {type.Name} has no public property named '{property}'.");
            options.Ignore(code, type, property);
        }

        static bool Named(Type type, string name)
            => type.Name == name || (type.FullName ?? type.Name).Replace('+', '.') == name;

        static IEnumerable<Type> BaseTypes(Type type)
        {
            for (var t = type; t is not null && t != typeof(object); t = t.BaseType)
                yield return t;
        }
    }

    // A mistyped code would be ignored itself, and the findings it was meant to leave out would fail the run.
    private static void CheckIgnoredCodes(ToolSettings settings)
    {
        var unknown = settings.Ignore.Select(i => i.Split(':')[0]).Where(c => !KnownCodes.Contains(c, StringComparer.OrdinalIgnoreCase)).Distinct().ToList();
        if (unknown.Count > 0)
        {
            throw new ToolException(
                $"--ignore: {string.Join(", ", unknown.Select(c => $"'{c}'"))} {(unknown.Count == 1 ? "is not a finding code" : "are not finding codes")}. " +
                $"The codes are {string.Join(", ", KnownCodes)}.");
        }
    }

    // Every way the tool can fail to run ends here, with its reason on the error writer and exit code 2: exit code 1
    // is kept for findings, so that a CI step can tell a model that failed its check from a run that did not happen.
    private async Task<int> GuardAsync(ToolSettings settings, Func<Task<int>> run, CancellationToken ct)
    {
        try
        {
            CheckIgnoredCodes(settings);
            return await run().ConfigureAwait(false);
        }
        catch (ToolException ex)
        {
            errors.WriteLine($"error: {ex.Message}");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Ctrl+C, or the host stopping the run. Let through, the command line reported it as an unhandled
            // exception, with a stack trace and exit code 1 (#263).
            errors.WriteLine("error: the run was cancelled.");
        }
        catch (AuthenticationFailedException ex)
        {
            foreach (var line in SignInFailure(ex, settings.Verbose, Environment.GetEnvironmentVariable("AZURE_CLIENT_SECRET")))
                errors.WriteLine(line);
        }
        catch (DataverseException ex)
        {
            errors.WriteLine($"error: Dataverse answered {(int)ex.StatusCode}: {ex.Message}");
        }
        catch (HttpRequestException ex)
        {
            errors.WriteLine($"error: could not reach the environment: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Anything else is the tool failing, not the models. A cancellation nobody asked for (a request that
            // timed out) is one of them.
            errors.WriteLine($"error: {ex.GetType().Name}: {ex.Message}");
            errors.WriteLine(settings.Verbose ? ex.ToString() : "Run again with --verbose for the stack trace.");
        }

        return ExitCodes.Failure;
    }

    /// <summary>
    /// What to print when signing in failed. The first line of the message is the same for every failure of
    /// <c>DefaultAzureCredential</c> ("failed to retrieve a token from the included credentials"); why each credential
    /// failed (AADSTS7000215: Invalid client secret provided) is on the lines after it, and a CI log needs them (#267).
    /// With <paramref name="verbose"/>, the whole exception. <paramref name="secret"/>, the value of
    /// <c>AZURE_CLIENT_SECRET</c>, never appears in what is printed.
    /// </summary>
    internal static IEnumerable<string> SignInFailure(AuthenticationFailedException ex, bool verbose, string? secret)
    {
        var lines = ex.Message.ReplaceLineEndings("\n").Split('\n');
        yield return Redact($"error: could not sign in to Dataverse: {lines[0].Trim()}");

        if (verbose)
        {
            foreach (var line in ex.ToString().ReplaceLineEndings("\n").Split('\n'))
                yield return Redact(line);
        }
        else
        {
            // One line a credential ("- ClientSecretCredential authentication failed: ..."), and what follows it on
            // lines of its own (the trace and correlation IDs of a sign-in the identity platform refused).
            foreach (var line in lines.Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0))
                yield return Redact(line.StartsWith("- ", StringComparison.Ordinal) ? "  " + line : "    " + line);
        }

        yield return "Sign in with 'az login', set AZURE_CLIENT_ID, AZURE_CLIENT_SECRET and AZURE_TENANT_ID, or pass --interactive.";

        string Redact(string line) => string.IsNullOrEmpty(secret) ? line : line.Replace(secret, "***", StringComparison.Ordinal);
    }
}
