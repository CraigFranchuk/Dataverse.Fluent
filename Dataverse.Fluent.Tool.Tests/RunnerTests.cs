using System.Net;
using System.Text.Json.Serialization;
using Azure.Identity;
using Dataverse.Fluent.Schema.Tests;
using Dataverse.Fluent.Tool.Projects;

namespace Dataverse.Fluent.Tool.Tests;

// A model in this assembly: the runner tests load the assembly the way the tool loads a project's.
[DataverseEntity("incident", "incidents")]
public class RunnerCase
{
    [JsonPropertyName("ticketnumber")]
    public string? TicketNumber { get; set; }

    [JsonPropertyName("titel")]
    public string? Title { get; set; }
}

// A model in this assembly that no attribute maps: only RunnerCaseResolver makes it one (--resolver).
public class ResolvedRunnerCase
{
    public string? Number { get; set; }

    public string? Titel { get; set; }
}

public sealed class RunnerCaseResolver : IDataverseNameResolver
{
    public string? ResolvePropertyName(System.Reflection.MemberInfo member)
        => member.DeclaringType != typeof(ResolvedRunnerCase) ? null : member.Name == nameof(ResolvedRunnerCase.Number) ? "ticketnumber" : "titel";

    public string? ResolveEntitySetName(Type type) => type == typeof(ResolvedRunnerCase) ? "incidents" : null;

    public string? ResolveEntityLogicalName(Type type) => type == typeof(ResolvedRunnerCase) ? "incident" : null;
}

/// <summary>The validate and fix commands, against a fake environment and this assembly as the project.</summary>
public class RunnerTests : IDisposable
{
    private const string Source = """
        using System.Text.Json.Serialization;

        namespace Dataverse.Fluent.Tool.Tests;

        [DataverseEntity("incident", "incidents")]
        public class RunnerCase
        {
            [JsonPropertyName("ticketnumber")]
            public string? TicketNumber { get; set; }

            [JsonPropertyName("titel")]
            public string? Title { get; set; }
        }
        """;

    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"runner-{Guid.NewGuid():N}");
    private readonly string _source;
    private readonly FakeEnvironment _environment = new();
    private readonly StringWriter _output = new();

    public RunnerTests()
    {
        Directory.CreateDirectory(_directory);
        _source = Path.Combine(_directory, "RunnerCase.cs");
        File.WriteAllText(_source, Source.ReplaceLineEndings("\n"));
        AsBuilt();
        _environment.Table("incident", "incidents")
            .Column("incidentid", "Uniqueidentifier", update: false)
            .Column("title", "String")
            .Column("ticketnumber", "String", update: false);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
        _output.Dispose();
    }

    // The source is written by the test, after this assembly was built: fix --no-build refuses a source file newer than
    // the assembly, so the file is dated as the one the assembly was built from.
    private void AsBuilt() => File.SetLastWriteTimeUtc(_source, File.GetLastWriteTimeUtc(typeof(RunnerCase).Assembly.Location).AddMinutes(-1));

    private sealed class ThisAssembly(string source) : IProjectResolver
    {
        public int Builds { get; private set; }

        public Task<ProjectOutput> ResolveAsync(ToolSettings settings, bool build, CancellationToken ct)
        {
            if (build)
                Builds++;
            return Task.FromResult(new ProjectOutput(typeof(RunnerCase).Assembly.Location, [source]));
        }

        public Task<ProjectSources> ReadSourcesAsync(ToolSettings settings, CancellationToken ct)
            => Task.FromResult(new ProjectSources([source], Nullable: Microsoft.CodeAnalysis.NullableContextOptions.Enable, GlobalUsings: []));
    }

    private ToolSettings Settings(bool dryRun = false, params string[] ignore) => new()
    {
        Target = Path.Combine(_directory, "App.csproj"),
        Url = "https://org.crm.dynamics.com",
        Types = [nameof(RunnerCase)],
        Ignore = ignore,
        NoBuild = true,
        DryRun = dryRun
    };

    // One writer for the report and the errors, as a terminal shows them; the test of the two streams gives its own.
    private ToolRunner Runner(Func<ToolSettings, IDataverseTransport>? connect = null, TextWriter? errors = null)
        => new(_output, errors ?? _output, new ThisAssembly(_source), connect ?? (_ => _environment.Transport));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Validate_PrintsTheFindings_AndFailsOnAnError()
    {
        var exit = await Runner().ValidateAsync(Settings(), Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Findings, exit);
        Assert.Contains("Checking 1 model against https://org.crm.dynamics.com/api/data/v9.2...", output);
        Assert.Contains("error   RunnerCase.Title  DVS010  Column 'titel' does not exist on incident.", output);
        Assert.Contains("        Did you mean 'title'?", output);
        Assert.Contains("warning RunnerCase.TicketNumber  DVS040", output);
        Assert.Contains("        fix: mark it [DataverseReadOnly(DataverseOperation.Update)]", output);
        Assert.Contains("1 model checked: 1 error, 1 warning, 0 info. 1 can be fixed with 'dataverse-fluent fix'.", output);
    }

    [Fact]
    public async Task Validate_PassesWithWarnings_UnlessWarningsAreErrors()
    {
        Assert.Equal(ExitCodes.Success, await Runner().ValidateAsync(Settings(ignore: "DVS010"), Ct));
        Assert.Equal(ExitCodes.Findings, await Runner().ValidateAsync(Settings(ignore: "DVS010") with { WarningsAsErrors = true }, Ct));
    }

    [Fact]
    public async Task Fix_EditsTheSource_AndListsWhatIsLeft()
    {
        var exit = await Runner().FixAsync(Settings(), Ct);

        var output = _output.ToString();
        Assert.Contains("[DataverseReadOnly(DataverseOperation.Update)]\n    [JsonPropertyName(\"ticketnumber\")]", await File.ReadAllTextAsync(_source, Ct));
        Assert.Contains("RunnerCase.cs\n  RunnerCase.TicketNumber  DVS040  mark it [DataverseReadOnly(DataverseOperation.Update)]".ReplaceLineEndings(), output);
        Assert.Contains("1 finding fixed in 1 file.", output);
        Assert.Contains("Needs a manual change:", output);
        Assert.Contains("error   RunnerCase.Title  DVS010", output);
        Assert.Equal(ExitCodes.Findings, exit);
    }

    [Fact]
    public async Task Fix_DryRun_PrintsADiff_AndWritesNothing()
    {
        await Runner().FixAsync(Settings(dryRun: true), Ct);

        var output = _output.ToString();
        Assert.Equal(Source.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(_source, Ct));
        Assert.Contains("--- RunnerCase.cs", output);
        Assert.Contains("+    [DataverseReadOnly(DataverseOperation.Update)]", output);
        Assert.Contains("1 finding can be fixed in 1 file. Nothing was written (--dry-run).", output);
    }

    // A dry run writes nothing, so it exits as validate does on the same models. With DVS010 left out, the one
    // finding is a fixable warning: with --warnings-as-errors it fails the models, and the dry run exited with 0, from
    // the findings it could not fix, so a CI step that ran it let them through (#268).
    [Theory]
    [InlineData(false, new string[0])]
    [InlineData(false, new[] { "DVS010" })]
    [InlineData(true, new[] { "DVS010" })]
    [InlineData(true, new[] { "DVS010", "DVS040" })]
    public async Task Fix_DryRun_ExitsAsValidateDoes(bool warningsAsErrors, string[] ignore)
    {
        var settings = Settings(true, ignore) with { WarningsAsErrors = warningsAsErrors };

        var validate = await Runner().ValidateAsync(settings, Ct);
        var dryRun = await Runner().FixAsync(settings, Ct);

        Assert.Equal(validate, dryRun);
        Assert.Equal(Source.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(_source, Ct));
    }

    [Fact]
    public async Task Fix_DryRun_FailsOnAFixableFindingThatFailsTheModels()
    {
        var settings = Settings(true, "DVS010") with { WarningsAsErrors = true };

        Assert.Equal(ExitCodes.Findings, await Runner().FixAsync(settings, Ct));
        Assert.Equal(ExitCodes.Success, await Runner().FixAsync(settings with { WarningsAsErrors = false }, Ct));

        // The real run makes the fix, and what it leaves passes.
        Assert.Equal(ExitCodes.Success, await Runner().FixAsync(settings with { DryRun = false }, Ct));
    }

    [Fact]
    public async Task Fix_HoldsBackAFileWhoseEditIsWrong_UnlessForced()
    {
        ToolRunner Rejecting() => new(_output, _output, new ThisAssembly(_source), _ => _environment.Transport, _ => "[DataverseReadOnly] would not be on RunnerCase.TicketNumber");

        var exit = await Rejecting().FixAsync(Settings(), Ct);

        var output = _output.ToString().ReplaceLineEndings("\n");
        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Equal(Source.ReplaceLineEndings("\n"), await File.ReadAllTextAsync(_source, Ct));
        Assert.Contains("error: the edit planned for RunnerCase.cs is wrong: [DataverseReadOnly] would not be on RunnerCase.TicketNumber. The file is left as it is:\n--- RunnerCase.cs", output);
        Assert.Contains("+    [DataverseReadOnly(DataverseOperation.Update)]", output);
        Assert.Contains("Not fixed:\n  RunnerCase.TicketNumber  DVS040  mark it [DataverseReadOnly(DataverseOperation.Update)]: the edit to its file was held back.", output);
        Assert.Contains("0 findings fixed in 0 files.", output);

        // With --force the file is written, and the run ends as it would have.
        exit = await Rejecting().FixAsync(Settings() with { Force = true }, Ct);

        Assert.Equal(ExitCodes.Findings, exit);
        Assert.Contains("[DataverseReadOnly(DataverseOperation.Update)]\n    [JsonPropertyName(\"ticketnumber\")]", await File.ReadAllTextAsync(_source, Ct));
        Assert.Contains("warning: the edit planned for RunnerCase.cs looks wrong: [DataverseReadOnly] would not be on RunnerCase.TicketNumber. It is kept (--force).", _output.ToString());
        Assert.Contains("1 finding fixed in 1 file.", _output.ToString());
    }

    // The findings come from the assembly. After a fix --no-build wrote the source, a second one read the same findings
    // and added the same attributes again (#256).
    [Fact]
    public async Task Fix_NoBuild_IsRefused_WhenASourceFileIsNewerThanTheAssembly()
    {
        var first = await Runner().FixAsync(Settings(), Ct);
        var written = await File.ReadAllTextAsync(_source, Ct);
        Assert.Equal(ExitCodes.Findings, first);
        Assert.Contains("1 finding fixed in 1 file.", _output.ToString());

        _output.GetStringBuilder().Clear();
        var second = await Runner().FixAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, second);
        Assert.Equal(
            $"error: RunnerCase.cs changed after {Path.GetFileName(typeof(RunnerCase).Assembly.Location)} was built, so the findings would not be those of the source. Build the project, or leave out --no-build.",
            _output.ToString().ReplaceLineEndings("\n").Trim());
        Assert.Equal(written, await File.ReadAllTextAsync(_source, Ct));

        // A dry run would show a diff the source does not need.
        Assert.Equal(ExitCodes.Failure, await Runner().FixAsync(Settings(dryRun: true), Ct));

        // validate reads the assembly only, and is not refused.
        Assert.Equal(ExitCodes.Findings, await Runner().ValidateAsync(Settings(), Ct));
    }

    [Fact]
    public async Task Fix_RebuildsAndChecksAgain_AfterWriting()
    {
        var projects = new ThisAssembly(_source);
        var runner = new ToolRunner(_output, _output, projects, _ => _environment.Transport);

        await runner.FixAsync(Settings() with { NoBuild = false }, Ct);

        // The first build, and the one after writing the fix.
        Assert.Equal(2, projects.Builds);
        Assert.Contains("Still to change by hand:", _output.ToString());
    }

    // Each connection made a credential of its own, so fix --interactive, which validates before and after the
    // rebuild, opened the browser twice (#271).
    [Fact]
    public async Task Fix_WithARebuild_SignsInOnce()
    {
        var signIns = 0;
        var used = new List<Azure.Core.TokenCredential>();
        var connector = new Connector(
            _ => { signIns++; return new NoCredential(); },
            (_, credential) => { used.Add(credential); return _environment.Transport; });
        var runner = new ToolRunner(_output, _output, new ThisAssembly(_source), connector.Connect);

        await runner.FixAsync(Settings() with { NoBuild = false, Interactive = true }, Ct);

        Assert.Equal(1, signIns);
        Assert.Equal(2, used.Count);
        Assert.Same(used[0], used[1]);
    }

    private sealed class NoCredential : Azure.Core.TokenCredential
    {
        public override Azure.Core.AccessToken GetToken(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => new("token", DateTimeOffset.MaxValue);

        public override ValueTask<Azure.Core.AccessToken> GetTokenAsync(Azure.Core.TokenRequestContext requestContext, CancellationToken cancellationToken)
            => ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    [Fact]
    public async Task Fix_NeedsAProject()
    {
        var exit = await Runner().FixAsync(Settings() with { Target = "bin/App.dll" }, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("error: fix edits source, so it needs the project (.csproj), not a built assembly.", _output.ToString());
    }

    [Fact]
    public async Task ADataverseError_IsReported_WithExitCode2()
    {
        var transport = new Testing.FakeDataverseTransport();
        transport.On(_ => true).Respond(_ => throw FakeEnvironment.Error(HttpStatusCode.Unauthorized, "The user is not a member of the organization.", "0x80072560"));

        var exit = await Runner(_ => transport).ValidateAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("error: Dataverse answered 401: The user is not a member of the organization.", _output.ToString());
    }

    [Fact]
    public async Task AnEnvironmentThatCannotBeReached_IsReported_WithExitCode2()
    {
        using var errors = new StringWriter();
        var transport = new Testing.FakeDataverseTransport();
        transport.On(_ => true).Respond(_ => throw new HttpRequestException("No such host is known. (org.crm.dynamics.com:443)"));

        var exit = await Runner(_ => transport, errors).ValidateAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Equal("error: could not reach the environment: No such host is known. (org.crm.dynamics.com:443)", errors.ToString().Trim());
    }

    // A built assembly is read as it is: nothing is built, and there is no source for fix or scaffold to edit.
    [Fact]
    public async Task Validate_ReadsABuiltAssembly_AndTheCommandsThatEditSourceRefuseIt()
    {
        var runner = new ToolRunner(_output, _output, new DotnetProjectResolver(_output), _ => _environment.Transport);
        var assembly = Settings() with { Target = typeof(RunnerCase).Assembly.Location, NoBuild = false };

        var exit = await runner.ValidateAsync(assembly, Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Findings, exit);
        Assert.DoesNotContain("Building", output);
        Assert.Contains("error   RunnerCase.Title  DVS010", output);
        Assert.Contains("1 model checked: 1 error, 1 warning, 0 info.", output);
        Assert.DoesNotContain("dataverse-fluent fix", output);

        _output.GetStringBuilder().Clear();
        Assert.Equal(ExitCodes.Failure, await runner.ScaffoldAsync(assembly, Ct));
        Assert.Equal(ExitCodes.Failure, await runner.ValidateAsync(assembly with { Target = Path.Combine(_directory, "Missing.dll") }, Ct));
        Assert.Equal(
            ["error: scaffold edits source, so it needs the project (.csproj), not a built assembly.", $"error: '{Path.Combine(_directory, "Missing.dll")}' does not exist."],
            _output.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n'));
    }

    // --resolver, through a whole run: the model is found and checked by the project's resolver, and the resolver is
    // not registered for the process.
    [Fact]
    public async Task Validate_WithAResolver_ChecksTheModelsItMaps_WithoutRegisteringIt()
    {
        var settings = Settings() with { Types = [nameof(ResolvedRunnerCase)], Resolver = typeof(RunnerCaseResolver).FullName };

        var exit = await Runner().ValidateAsync(settings, Ct);

        var output = _output.ToString();
        Assert.Equal(ExitCodes.Findings, exit);
        Assert.Contains("error   ResolvedRunnerCase.Titel  DVS010", output);
        // The same findings as RunnerCase, which maps the same columns with attributes.
        Assert.Contains("warning ResolvedRunnerCase.Number", output);
        Assert.Contains("1 model checked: 1 error, 1 warning, 0 info.", output);
        Assert.False(DataverseTypeMapping.Mappings.IsMapped(typeof(ResolvedRunnerCase)));
    }

    [Fact]
    public async Task AnUnexpectedError_IsReported_WithExitCode2_NotAsFindings()
    {
        var exit = await Runner(_ => throw new InvalidDataException("The stream is not text.")).ValidateAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("error: InvalidDataException: The stream is not text.", _output.ToString());
        Assert.Contains("Run again with --verbose for the stack trace.", _output.ToString());
        Assert.DoesNotContain("   at ", _output.ToString());
    }

    [Fact]
    public async Task AnUnexpectedError_PrintsItsStackTrace_WhenVerbose()
    {
        await Runner(_ => throw new InvalidDataException("The stream is not text.")).ValidateAsync(Settings() with { Verbose = true }, Ct);

        Assert.Contains("   at ", _output.ToString());
    }

    [Theory]
    [InlineData("DVS010:RunnerCase.Title")]
    [InlineData("dvs010:Dataverse.Fluent.Tool.Tests.RunnerCase.Title")]
    [InlineData("DVS010:RunnerCase")]
    public async Task ACodeCanBeIgnored_ForOneModelOrProperty(string ignore)
    {
        var exit = await Runner().ValidateAsync(Settings(ignore: ignore), Ct);

        Assert.Equal(ExitCodes.Success, exit);
        Assert.DoesNotContain("DVS010", _output.ToString());
        Assert.Contains("warning RunnerCase.TicketNumber  DVS040", _output.ToString());
    }

    [Fact]
    public async Task ACodeIgnoredForAnotherProperty_IsStillReported()
    {
        var exit = await Runner().ValidateAsync(Settings(ignore: "DVS010:RunnerCase.TicketNumber"), Ct);

        Assert.Equal(ExitCodes.Findings, exit);
        Assert.Contains("error   RunnerCase.Title  DVS010", _output.ToString());
    }

    [Theory]
    [InlineData("DVS010:NoSuchCase.Title", "error: --ignore DVS010:NoSuchCase.Title: no model is named 'NoSuchCase.Title' or 'NoSuchCase'.")]
    [InlineData("DVS010:RunnerCase.Titel", "error: --ignore DVS010:RunnerCase.Titel: RunnerCase has no public property named 'Titel'.")]
    [InlineData("DVS10:RunnerCase.Title", "error: --ignore: 'DVS10' is not a finding code.")]
    public async Task AnIgnoreThatNamesNothing_IsRejected(string ignore, string error)
    {
        var exit = await Runner().ValidateAsync(Settings(ignore: ignore), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains(error, _output.ToString());
        Assert.Empty(_environment.Transport.Requests);
    }

    [Fact]
    public async Task AnUnknownIgnoreCode_IsRejected_BeforeAnythingRuns()
    {
        var projects = new ThisAssembly(_source);
        var runner = new ToolRunner(_output, _output, projects, _ => _environment.Transport);

        var exit = await runner.ValidateAsync(Settings(ignore: ["dvs040", "DVS51"]) with { NoBuild = false }, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("error: --ignore: 'DVS51' is not a finding code. The codes are DVS001, DVS002,", _output.ToString());
        Assert.Equal(0, projects.Builds);
        Assert.Empty(_environment.Transport.Requests);
    }

    [Fact]
    public async Task ACancelledRun_EndsWithOneLine_AndTheCodeForARunThatDidNotHappen()
    {
        // Let through, the command line reported it as an unhandled exception: a stack trace, and exit code 1 (#263).
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();
        using var errors = new StringWriter();
        var runner = Runner(_ => throw new OperationCanceledException(cancelled.Token), errors);

        Assert.Equal(ExitCodes.Failure, await runner.ValidateAsync(Settings(), cancelled.Token));
        Assert.Equal(ExitCodes.Failure, await runner.FixAsync(Settings(), cancelled.Token));
        Assert.Equal(ExitCodes.Failure, await runner.ScaffoldAsync(Settings() with { Table = "incident", Columns = ["title"], Output = Path.Combine(_directory, "New.cs") }, cancelled.Token));
        Assert.Equal(string.Concat(Enumerable.Repeat("error: the run was cancelled." + Environment.NewLine, 3)), errors.ToString());
    }

    // ───────── A sign-in that failed (#267) ─────────

    // As DefaultAzureCredential words it (Azure.Identity 1.21.0, read 2026-12-04 from a failure offline), with the
    // reason a CI run with a wrong secret gets, as the identity platform words it.
    private const string Secret = "s3cr3t~Value.With.Dots";

    private static AuthenticationFailedException SignInFailed() => new(
        "DefaultAzureCredential failed to retrieve a token from the included credentials. See the troubleshooting guide for more information. https://aka.ms/azsdk/net/identity/defaultazurecredential/troubleshoot\n" +
        "\n" +
        "- EnvironmentCredential authentication failed: ClientSecretCredential authentication failed: AADSTS7000215: Invalid client secret provided. Ensure the secret being sent in the request is the client secret value.\r\n" +
        "Trace ID: 0000-trace\r\n" +
        "Correlation ID: 0000-correlation\n" +
        "\n" +
        $"- AzureCliCredential authentication unavailable. Azure CLI not installed. (client secret {Secret})");

    // Only the first line was printed, which is the same for every failure, with or without --verbose.
    [Fact]
    public async Task ASignInFailure_SaysWhyEachCredentialFailed()
    {
        using var errors = new StringWriter();

        var exit = await Runner(_ => throw SignInFailed(), errors).ValidateAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        var lines = errors.ToString().ReplaceLineEndings("\n").TrimEnd('\n').Split('\n');
        Assert.Equal("error: could not sign in to Dataverse: DefaultAzureCredential failed to retrieve a token from the included credentials. See the troubleshooting guide for more information. https://aka.ms/azsdk/net/identity/defaultazurecredential/troubleshoot", lines[0]);
        Assert.Equal("  - EnvironmentCredential authentication failed: ClientSecretCredential authentication failed: AADSTS7000215: Invalid client secret provided. Ensure the secret being sent in the request is the client secret value.", lines[1]);
        Assert.Equal(["    Trace ID: 0000-trace", "    Correlation ID: 0000-correlation"], lines[2..4]);
        Assert.StartsWith("  - AzureCliCredential authentication unavailable.", lines[4], StringComparison.Ordinal);
        Assert.Equal("Sign in with 'az login', set AZURE_CLIENT_ID, AZURE_CLIENT_SECRET and AZURE_TENANT_ID, or pass --interactive.", lines[^1]);
        Assert.Equal(6, lines.Length);
    }

    [Fact]
    public void ASignInFailure_WithVerbose_IsPrintedWhole()
    {
        Exception thrown;
        try
        {
            throw SignInFailed();
        }
        catch (AuthenticationFailedException ex)
        {
            thrown = ex;
        }

        var lines = ToolRunner.SignInFailure((AuthenticationFailedException)thrown, verbose: true, secret: null).ToList();

        Assert.StartsWith("error: could not sign in to Dataverse: DefaultAzureCredential failed", lines[0], StringComparison.Ordinal);
        Assert.Contains(lines, l => l.StartsWith("Azure.Identity.AuthenticationFailedException: DefaultAzureCredential failed", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("AADSTS7000215", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.TrimStart().StartsWith("at Dataverse.Fluent.Tool.Tests.RunnerTests.", StringComparison.Ordinal));
    }

    // A credential's message is not the tool's to vouch for: whatever it holds, the secret is not printed.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ASignInFailure_NeverPrintsTheClientSecret(bool verbose)
    {
        var printed = string.Join("\n", ToolRunner.SignInFailure(SignInFailed(), verbose, Secret));

        Assert.DoesNotContain(Secret, printed, StringComparison.Ordinal);
        Assert.Contains("(client secret ***)", printed, StringComparison.Ordinal);
    }

    // A request that timed out is a cancellation nobody asked for: an error like any other.
    [Fact]
    public async Task ACancellationNobodyAskedFor_IsAnError()
    {
        using var errors = new StringWriter();

        var exit = await Runner(_ => throw new TaskCanceledException("The request timed out."), errors).ValidateAsync(Settings(), Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.StartsWith("error: TaskCanceledException: The request timed out.", errors.ToString(), StringComparison.Ordinal);
    }

    // The report is standard output's, to pipe or save; the reason the tool could not run is standard error's.
    [Fact]
    public async Task AnError_IsWrittenToTheErrorWriter_NotTheReport()
    {
        using var errors = new StringWriter();

        var exit = await Runner(errors: errors).ValidateAsync(Settings() with { Types = ["Nope"] }, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.StartsWith("error: No model named 'Nope'", errors.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain("error:", _output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnUnknownModel_IsReported()
    {
        var exit = await Runner().ValidateAsync(Settings() with { Types = ["Nope"] }, Ct);

        Assert.Equal(ExitCodes.Failure, exit);
        Assert.Contains("error: No model named 'Nope'", _output.ToString());
    }
}

/// <summary>The loader gives a project's models the tool's Dataverse.Fluent, so the validator can read them.</summary>
public class ModelLoaderTests
{
    [Fact]
    public void Load_ReadsTheAssemblyIntoItsOwnContext_SharingDataverseFluent()
    {
        var assembly = ModelLoader.Load(typeof(RunnerCase).Assembly.Location);

        Assert.NotSame(typeof(RunnerCase).Assembly, assembly);
        var model = Assert.Single(ModelLoader.FindModels(assembly, [nameof(RunnerCase)]));
        Assert.NotEqual(typeof(RunnerCase), model);
        // The attributes are the tool's own types, so the model's mapping can be read.
        Assert.Equal("incidents", DataverseTypeMapping.Mappings.For(model).EntitySet);
    }

    [Fact]
    public void FindModels_AcceptsTheFullName()
    {
        var assembly = ModelLoader.Load(typeof(RunnerCase).Assembly.Location);

        Assert.Single(ModelLoader.FindModels(assembly, [typeof(RunnerCase).FullName!]));
    }

    [Fact]
    public void CreateMappings_ExplainsWhatIsWrong()
    {
        var assembly = ModelLoader.Load(typeof(RunnerCase).Assembly.Location);

        Assert.Contains("No type named", Assert.Throws<ToolException>(() => ModelLoader.CreateMappings(assembly, "Missing.Resolver")).Message);
        Assert.Contains("does not implement IDataverseNameResolver",
            Assert.Throws<ToolException>(() => ModelLoader.CreateMappings(assembly, typeof(RunnerCase).FullName!)).Message);
    }

    // --resolver: a model the project maps with its own IDataverseNameResolver has no attribute to be found by. The
    // run reads the project by mappings made from the resolver, which is not registered for the process.
    [Fact]
    public void CreateMappings_MapsTheModelsTheResolverMaps()
    {
        using var project = new CompiledProject();
        var path = project.Compile("Models", """
            using System;
            using System.Reflection;
            using Dataverse.Fluent;

            namespace Models;

            public class Ticket
            {
                public string? Number { get; set; }
            }

            public sealed class TicketResolver : IDataverseNameResolver
            {
                public string? ResolvePropertyName(MemberInfo member)
                    => member.DeclaringType == typeof(Ticket) && member.Name == nameof(Ticket.Number) ? "ticketnumber" : null;

                public string? ResolveEntitySetName(Type type) => type == typeof(Ticket) ? "incidents" : null;

                public string? ResolveEntityLogicalName(Type type) => type == typeof(Ticket) ? "incident" : null;
            }
            """, CompiledProject.Framework.Append(typeof(DataverseClient).Assembly.Location));
        var assembly = ModelLoader.Load(path);
        Assert.Empty(ModelLoader.FindModels(assembly, []));

        var mappings = ModelLoader.CreateMappings(assembly, "Models.TicketResolver");

        var ticket = Assert.Single(ModelLoader.FindModels(assembly, ["Ticket"], mappings));
        var mapping = mappings.For(ticket);
        Assert.Equal(("incident", "incidents"), (mapping.LogicalName, mapping.EntitySet));
        Assert.Equal("ticketnumber", Assert.Single(mapping.Members).Name);
        Assert.False(DataverseTypeMapping.Mappings.IsMapped(ticket));
        Assert.Empty(ModelLoader.FindModels(assembly, []));
    }

    private const string JsonModel = """
        using System.Text.Json.Serialization;

        namespace Models;

        [Dataverse.Fluent.DataverseEntity("incident", "incidents")]
        public class Incident
        {
            [JsonPropertyName("ticketnumber")] public string? Number { get; set; }
            [JsonIgnore] public string? Scratch { get; set; }
        }
        """;

    // A project that references the System.Text.Json package has the assembly in its output folder. Loaded from
    // there, the model's JSON attributes were types of that copy, which the tool's Dataverse.Fluent does not see: the
    // properties mapped to the columns 'number' and 'scratch' (#253).
    [Fact]
    public void Load_ReadsJsonAttributes_OfAProjectWithItsOwnSystemTextJson()
    {
        using var project = new CompiledProject();
        File.Copy(typeof(JsonPropertyNameAttribute).Assembly.Location, Path.Combine(project.Directory, "System.Text.Json.dll"));
        var path = project.Compile("Models", JsonModel, CompiledProject.Framework.Append(typeof(DataverseClient).Assembly.Location));

        var assembly = ModelLoader.Load(path);

        var mapping = DataverseTypeMapping.Mappings.For(Assert.Single(ModelLoader.FindModels(assembly, [])));
        Assert.Equal("ticketnumber", mapping.Members.Single(m => m.Property.Name == "Number").Name);
        Assert.Equal(DataverseMemberKind.Ignored, mapping.Members.Single(m => m.Property.Name == "Scratch").Kind);
        // The folder's copy is never loaded: the model's attributes are the tool's types.
        Assert.Same(typeof(JsonPropertyNameAttribute).Assembly, mapping.Members[0].Property.GetCustomAttributesData()[0].AttributeType.Assembly);
    }

    [Fact]
    public void Load_Stops_WhenTheProjectNeedsANewerSystemTextJsonThanTheRuntimeHas()
    {
        using var project = new CompiledProject();
        // A System.Text.Json of a version no runtime has, with the one attribute the model uses.
        var json = project.Compile("System.Text.Json", """
            [assembly: System.Reflection.AssemblyVersion("99.0.0.0")]

            namespace System.Text.Json.Serialization;

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class JsonPropertyNameAttribute(string name) : Attribute
            {
                public string Name { get; } = name;
            }

            [AttributeUsage(AttributeTargets.Property)]
            public sealed class JsonIgnoreAttribute : Attribute;
            """, CompiledProject.Framework.Where(p => Path.GetFileName(p) != "System.Text.Json.dll"));
        var path = project.Compile("Models", JsonModel,
            CompiledProject.Framework.Where(p => Path.GetFileName(p) != "System.Text.Json.dll").Append(json).Append(typeof(DataverseClient).Assembly.Location));

        var ex = Assert.Throws<ToolException>(() => ModelLoader.Load(path));

        var runtime = typeof(JsonPropertyNameAttribute).Assembly.GetName().Version;
        Assert.StartsWith($"Models.dll needs System.Text.Json 99.0.0.0, and the .NET {Environment.Version} this tool runs on has {runtime}.", ex.Message);
    }

    // A model built against 1.x read with 2.0 fails on what 2.0 removed, with an error that says nothing about
    // versions, or is not seen as a model; only a newer version was refused (#274).
    [Theory]
    [InlineData("1.4.0", "2.0.0", "App.dll is built against Dataverse.Fluent 1.4.0, and this tool reads models with 2.0.0. A model is read differently from one major version to the next, so this tool cannot check it. Install the tool that matches the project: dotnet tool update --global Dataverse.Fluent.Tool --version 1.4.0 --allow-downgrade")]
    [InlineData("3.0.0", "2.1.0", "App.dll is built against Dataverse.Fluent 3.0.0, and this tool reads models with 2.1.0. A model is read differently from one major version to the next, so this tool cannot check it. Install the tool that matches the project: dotnet tool update --global Dataverse.Fluent.Tool --version 3.0.0")]
    [InlineData("2.1.0", "2.0.0", "App.dll is built against Dataverse.Fluent 2.1.0, which is newer than this tool's 2.0.0. Update the tool: dotnet tool update --global Dataverse.Fluent.Tool --version 2.1.0")]
    [InlineData("2.0.3", "2.1.0", null)]
    [InlineData("2.0.0", "2.0.0", null)]
    public void AnotherMajorVersion_OrANewerOne_IsRefused(string built, string tool, string? problem)
        => Assert.Equal(problem, ModelLoader.VersionProblem("App.dll", Version.Parse(built), Version.Parse(tool)));

    [Fact]
    public void AnOlderVersionOfTheSameMajor_IsNamedAtTheStart()
    {
        Assert.Equal("App.dll is built against Dataverse.Fluent 2.0.3; this tool reads it with 2.1.0.", ModelLoader.VersionNote("App.dll", new Version(2, 0, 3, 0), new Version(2, 1, 0, 0)));
        Assert.Null(ModelLoader.VersionNote("App.dll", new Version(2, 1, 0, 0), new Version(2, 1, 0, 0)));
        Assert.Null(ModelLoader.VersionNote("App.dll", null, new Version(2, 1, 0, 0)));
    }

    // Against a Dataverse.Fluent of each version compiled here: the check is made before a type of the model is read,
    // whose attributes would be bound to the tool's copy.
    [Theory]
    [InlineData(-1, 0)]
    [InlineData(1, 0)]
    [InlineData(0, 1)]
    public void Load_Stops_WhenTheProjectIsBuiltAgainstAnotherMajorOrANewerDataverseFluent(int major, int minor)
    {
        var tool = ModelLoader.ToolVersion!;
        var built = new Version(Math.Max(0, tool.Major + major), tool.Minor + minor, 0, 0);
        using var project = new CompiledProject();
        var stub = project.Compile("Dataverse.Fluent", $$"""
            [assembly: System.Reflection.AssemblyVersion("{{built}}")]

            namespace Dataverse.Fluent;

            [System.AttributeUsage(System.AttributeTargets.Class)]
            public sealed class DataverseEntityAttribute(string logicalName, string entitySet) : System.Attribute
            {
                public string LogicalName { get; } = logicalName;
                public string EntitySet { get; } = entitySet;
            }
            """, CompiledProject.Framework, "stub");
        var path = project.Compile("Models", """
            namespace Models;

            [Dataverse.Fluent.DataverseEntity("contact", "contacts")]
            public class Contact
            {
                public string? Name { get; set; }
            }
            """, CompiledProject.Framework.Append(stub));

        var ex = Assert.Throws<ToolException>(() => ModelLoader.Load(path));

        Assert.Equal(ModelLoader.VersionProblem("Models.dll", built, tool), ex.Message);
        Assert.StartsWith($"Models.dll is built against Dataverse.Fluent {built.ToString(3)}", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AFrameworkAssembly_ComesFromTheToolsRuntime_UnlessTheProjectNeedsANewerOne()
    {
        var runtime = typeof(JsonPropertyNameAttribute).Assembly.GetName().Version!;

        Assert.True(ModelLoader.IsSuppliedByTheRuntime(new System.Reflection.AssemblyName("System.Text.Json") { Version = runtime }));
        Assert.True(ModelLoader.IsSuppliedByTheRuntime(new System.Reflection.AssemblyName("System.Text.Json") { Version = new Version(8, 0, 0, 0) }));
        Assert.True(ModelLoader.IsSuppliedByTheRuntime(new System.Reflection.AssemblyName("System.Text.Json")));
        Assert.False(ModelLoader.IsSuppliedByTheRuntime(new System.Reflection.AssemblyName("System.Text.Json") { Version = new Version(99, 0, 0, 0) }));
        // Not part of the runtime: the project's own copy is the one to load.
        Assert.False(ModelLoader.IsSuppliedByTheRuntime(new System.Reflection.AssemblyName("Newtonsoft.Json") { Version = new Version(13, 0, 0, 0) }));
    }

    // A class library's output folder holds the library and its .deps.json, and not the assemblies of its packages:
    // a model that used a package's type could not be read (#254).
    private const string PropertyModel = """
        namespace Models;

        [Dataverse.Fluent.DataverseEntity("contact", "contacts")]
        public class Contact
        {
            [Labels.Label("Full name")] public string? Name { get; set; }
        }
        """;

    private const string ClassModel = """
        namespace Models;

        [Labels.Label("Contact")]
        [Dataverse.Fluent.DataverseEntity("contact", "contacts")]
        public class Contact
        {
            public string? Name { get; set; }
        }
        """;

    // The library in bin, and the package it uses in packages/labels/1.0.0, as a restore lays it out.
    private static string LibraryWithAPackage(CompiledProject project, string model)
    {
        var package = project.Compile("Labels", """
            namespace Labels;

            [System.AttributeUsage(System.AttributeTargets.Class | System.AttributeTargets.Property)]
            public sealed class LabelAttribute(string text) : System.Attribute
            {
                public string Text { get; } = text;
            }
            """, CompiledProject.Framework, Path.Combine("packages", "labels", "1.0.0", "lib", "net10.0"));
        var path = project.Compile("Models", model, CompiledProject.Framework.Append(package).Append(typeof(DataverseClient).Assembly.Location), "bin");
        File.WriteAllText(Path.ChangeExtension(path, ".deps.json"), """
            {
              "runtimeTarget": { "name": ".NETCoreApp,Version=v10.0" },
              "targets": {
                ".NETCoreApp,Version=v10.0": {
                  "Models/1.0.0": { "dependencies": { "Labels": "1.0.0" }, "runtime": { "Models.dll": {} } },
                  "Labels/1.0.0": { "runtime": { "lib/net10.0/Labels.dll": { "assemblyVersion": "0.0.0.0" } } }
                }
              },
              "libraries": {
                "Models/1.0.0": { "type": "project", "serviceable": false, "sha512": "" },
                "Labels/1.0.0": { "type": "package", "serviceable": true, "sha512": "", "path": "labels/1.0.0" }
              }
            }
            """);
        return path;
    }

    [Theory]
    [InlineData(PropertyModel)]
    [InlineData(ClassModel)]
    public void Load_FindsAPackagesAssembly_InTheProjectsPackageFolders(string source)
    {
        using var project = new CompiledProject();
        var path = LibraryWithAPackage(project, source);

        // The first folder does not hold the package: a fallback folder is tried after the global one.
        var assembly = ModelLoader.Load(path, [Path.Combine(project.Directory, "empty"), Path.Combine(project.Directory, "packages")]);

        var model = Assert.Single(ModelLoader.FindModels(assembly, []));
        Assert.Equal("contacts", DataverseTypeMapping.Mappings.For(model).EntitySet);
        var attributes = model.GetCustomAttributes(inherit: false).Concat(model.GetProperty("Name")!.GetCustomAttributes(inherit: false));
        Assert.Contains(attributes, a => a.GetType().FullName == "Labels.LabelAttribute");
    }

    [Fact]
    public void AModelThatUsesAnAssemblyThatIsNotFound_StopsTheRun_AndNamesTheAssembly()
    {
        using var project = new CompiledProject();
        var path = LibraryWithAPackage(project, PropertyModel);

        // The assembly on its own, as 'validate bin/Models.dll' gives it: there is no project to ask for the folders.
        var alone = Assert.Throws<ToolException>(() => ModelLoader.FindModels(ModelLoader.Load(path), []));
        Assert.Equal(
            "Contact cannot be read: Labels 0.0.0.0 could not be loaded. Pass the project (.csproj) in place of the assembly: the tool then finds the assemblies of its NuGet packages.",
            alone.Message);

        // The project, with a package that is not restored.
        var unrestored = Assert.Throws<ToolException>(() => ModelLoader.FindModels(ModelLoader.Load(path, [Path.Combine(project.Directory, "empty")]), []));
        Assert.Equal("Contact cannot be read: Labels 0.0.0.0 could not be loaded. Restore the project's packages and build it, then run again.", unrestored.Message);
    }

    [Fact]
    public void AClassAttributeFromAnAssemblyThatIsNotFound_StopsTheRun_AndNamesTheAssembly()
    {
        using var project = new CompiledProject();
        var assembly = ModelLoader.Load(LibraryWithAPackage(project, ClassModel));

        var ex = Record.Exception(() => ModelLoader.FindModels(assembly, ["Contact"]));

        Assert.Equal(
            "Models.dll cannot be read: Labels 0.0.0.0 could not be loaded. Pass the project (.csproj) in place of the assembly: the tool then finds the assemblies of its NuGet packages.",
            Assert.IsType<ToolException>(ex).Message);
    }

    [Fact]
    public void MissingNote_IsEmpty_WhenEveryAssemblyWasFound()
    {
        var assembly = ModelLoader.Load(typeof(RunnerCase).Assembly.Location);
        ModelLoader.FindModels(assembly, [nameof(RunnerCase)]);

        Assert.Equal("", ModelLoader.MissingNote(assembly));
    }

    /// <summary>A folder of assemblies compiled in the test, as a project's output folder.</summary>
    private sealed class CompiledProject : IDisposable
    {
        /// <summary>The runtime's own assemblies, as references.</summary>
        public static readonly IReadOnlyList<string> Framework =
        [
            .. new[] { "System.Private.CoreLib.dll", "System.Runtime.dll", "System.Text.Json.dll" }
                .Select(f => Path.Combine(Path.GetDirectoryName(typeof(object).Assembly.Location)!, f))
        ];

        public string Directory { get; } = System.IO.Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), $"loader-{Guid.NewGuid():N}")).FullName;

        public string Compile(string name, string source, IEnumerable<string> references, string folder = "")
        {
            var compilation = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create(
                name,
                [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText(source, cancellationToken: TestContext.Current.CancellationToken)],
                references.Select(r => Microsoft.CodeAnalysis.MetadataReference.CreateFromFile(r)),
                new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(
                    Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: Microsoft.CodeAnalysis.NullableContextOptions.Enable));

            var path = Path.Combine(System.IO.Directory.CreateDirectory(Path.Combine(Directory, folder)).FullName, name + ".dll");
            using var file = File.Create(path);
            var result = compilation.Emit(file, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            return path;
        }

        public void Dispose() => System.IO.Directory.Delete(Directory, recursive: true);
    }
}

/// <summary>A real build of a small project, as the tool runs one.</summary>
public class ProjectResolverTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), $"resolver-{Guid.NewGuid():N}");

    public void Dispose()
    {
        try
        {
            Directory.Delete(_directory, recursive: true);
        }
        catch (IOException)
        {
            // The build server can hold a file for a moment; the temp folder is cleaned up eventually.
        }
    }

    // dotnet ran in the tool's working directory, so the SDK came from the global.json found from there, not from the
    // project's folder (#272). An SDK that is not installed shows which global.json was read.
    [Fact]
    public async Task TheSdk_IsTheOneTheProjectsGlobalJsonChooses()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "global.json"), """{ "sdk": { "version": "99.0.100", "rollForward": "disable" } }""", TestContext.Current.CancellationToken);
        var settings = new ToolSettings { Target = Path.Combine(_directory, "Models.csproj"), Url = "https://org.crm.dynamics.com" };

        var read = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ReadSourcesAsync(settings, TestContext.Current.CancellationToken));
        var built = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ResolveAsync(settings, build: true, TestContext.Current.CancellationToken));

        Assert.Contains("99.0.100", read.Message);
        Assert.StartsWith("The build failed:", built.Message, StringComparison.Ordinal);
        Assert.Contains("99.0.100", built.Message);
    }

    // A cancelled run stopped waiting for dotnet but left the build running (#272).
    [Fact]
    public async Task ACancelledRun_StopsTheBuild()
    {
        Directory.CreateDirectory(_directory);
        var started = Path.Combine(_directory, "started.txt");
        var finished = Path.Combine(_directory, "finished.txt");
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
              </PropertyGroup>
              <Target Name="Wait" BeforeTargets="Build">
                <Touch Files="started.txt" AlwaysCreate="true" />
                <Exec Command="ping -n 6 127.0.0.1 &gt; NUL" Condition="'$(OS)' == 'Windows_NT'" />
                <Exec Command="sleep 5" Condition="'$(OS)' != 'Windows_NT'" />
                <Touch Files="finished.txt" AlwaysCreate="true" />
              </Target>
            </Project>
            """, TestContext.Current.CancellationToken);
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        var run = new DotnetProjectResolver(TextWriter.Null).ResolveAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, build: true, cancel.Token);
        for (var waited = 0; !File.Exists(started); waited += 100)
        {
            Assert.True(waited < 120_000 && !run.IsCompleted, "The build did not reach the target.");
            await Task.Delay(100, TestContext.Current.CancellationToken);
        }

        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        // Left running, the build would write the file after five seconds.
        await Task.Delay(TimeSpan.FromSeconds(8), TestContext.Current.CancellationToken);
        Assert.False(File.Exists(finished));
    }

    [Fact]
    public async Task BuildsTheProject_AndFindsItsAssemblyAndSources()
    {
        Directory.CreateDirectory(_directory);
        var core = typeof(DataverseClient).Assembly.Location;
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Dataverse.Fluent" HintPath="{core}" />
              </ItemGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Account.cs"), """
            namespace Models;

            [Dataverse.Fluent.EntitySet("accounts")]
            public class Account
            {
                public string? Name { get; set; }
            }
            """, TestContext.Current.CancellationToken);

        var log = new StringWriter();

        // Before any build: scaffold reads the sources of a project that may not compile yet.
        var sources = await new DotnetProjectResolver(log).ReadSourcesAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, TestContext.Current.CancellationToken);
        Assert.Equal("Account.cs", Path.GetFileName(Assert.Single(sources.SourceFiles)));
        Assert.Equal(Microsoft.CodeAnalysis.NullableContextOptions.Enable, sources.Nullable);
        Assert.Null(sources.Framework);
        Assert.Empty(sources.GlobalUsings);
        Assert.Empty(log.ToString());

        var output = await new DotnetProjectResolver(log).ResolveAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, build: true, TestContext.Current.CancellationToken);

        Assert.Equal("Models.dll", Path.GetFileName(output.AssemblyPath));
        Assert.True(File.Exists(output.AssemblyPath));
        // The project's own source only: generated files under obj are left out.
        Assert.Equal("Account.cs", Path.GetFileName(Assert.Single(output.SourceFiles)));
        Assert.Contains("Building Models.csproj...", log.ToString());

        // The symbols the SDK defines for the framework and the configuration, which an #if in the source can test.
        var symbols = output.ParseOptions!.PreprocessorSymbolNames;
        Assert.Contains("NET10_0", symbols);
        Assert.Contains("NET8_0_OR_GREATER", symbols);
        Assert.Contains("DEBUG", symbols);
        Assert.DoesNotContain("RELEASE", symbols);

        var model = Assert.Single(ModelLoader.FindModels(ModelLoader.Load(output.AssemblyPath), []));
        Assert.Equal("Models.Account", model.FullName);
    }

    [Fact]
    public async Task AClassLibrarysPackages_AreFoundInThePackageFolders()
    {
        Directory.CreateDirectory(_directory);
        var core = typeof(DataverseClient).Assembly.Location;
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup>
                <Reference Include="Dataverse.Fluent" HintPath="{core}" />
                <PackageReference Include="MessagePack.Annotations" Version="2.5.187" />
              </ItemGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Contact.cs"), """
            namespace Models;

            [MessagePack.MessagePackObject]
            [Dataverse.Fluent.EntitySet("contacts")]
            public class Contact
            {
                [MessagePack.Key(0)]
                public string? FullName { get; set; }
            }
            """, TestContext.Current.CancellationToken);

        var output = await new DotnetProjectResolver(TextWriter.Null).ResolveAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, build: true, TestContext.Current.CancellationToken);

        // A class library: the package's assembly is not copied beside it.
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(output.AssemblyPath)!, "MessagePack.Annotations.dll")));
        Assert.NotEmpty(output.PackageFolders!);
        // Not an assembly the test host has itself, which would be found without the folders.
        Assert.DoesNotContain(AppDomain.CurrentDomain.GetAssemblies(), a => a.GetName().Name == "MessagePack.Annotations");

        var model = Assert.Single(ModelLoader.FindModels(ModelLoader.Load(output.AssemblyPath, output.PackageFolders), []));
        Assert.Single(DataverseTypeMapping.Mappings.For(model).Members);
        Assert.Contains(model.GetCustomAttributes(inherit: false), a => a.GetType().FullName == "MessagePack.MessagePackObjectAttribute");
        Assert.Contains(model.GetProperty("FullName")!.GetCustomAttributes(inherit: false), a => a.GetType().FullName == "MessagePack.KeyAttribute");
    }

    [Fact]
    public async Task AMultiTargetedProject_IsReadForItsFirstFramework()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0;net9.0</TargetFrameworks>
                <ImplicitUsings>enable</ImplicitUsings>
              </PropertyGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == 'net10.0'">
                <Nullable>enable</Nullable>
              </PropertyGroup>
              <ItemGroup Condition="'$(TargetFramework)' != 'net10.0'">
                <Compile Remove="Account.cs" />
              </ItemGroup>
              <ItemGroup>
                <Using Remove="System.Net.Http" />
                <Using Include="System.Math" Static="true" />
                <Using Include="System.Text.Json" Alias="Json" />
              </ItemGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Account.cs"), "public class Account { }", TestContext.Current.CancellationToken);

        var sources = await new DotnetProjectResolver(TextWriter.Null).ReadSourcesAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, TestContext.Current.CancellationToken);

        Assert.Equal("Account.cs", Path.GetFileName(Assert.Single(sources.SourceFiles)));
        Assert.Equal(Microsoft.CodeAnalysis.NullableContextOptions.Enable, sources.Nullable);
        Assert.Equal("net10.0", sources.Framework);

        // The implicit usings, less the one removed, and the project's own.
        Assert.Contains("System", sources.GlobalUsings);
        Assert.Contains("System.Linq", sources.GlobalUsings);
        Assert.DoesNotContain("System.Net.Http", sources.GlobalUsings);
        Assert.Contains("static System.Math", sources.GlobalUsings);
        Assert.Contains("Json = System.Text.Json", sources.GlobalUsings);

        // The symbols are the first framework's, and another framework's when it is named.
        Assert.Contains("NET10_0", sources.ParseOptions!.PreprocessorSymbolNames);
        Assert.DoesNotContain("NET9_0", sources.ParseOptions.PreprocessorSymbolNames);

        var older = await new DotnetProjectResolver(TextWriter.Null).ReadSourcesAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com", Framework = "net9.0", Configuration = "Release" }, TestContext.Current.CancellationToken);

        Assert.Null(older.Framework);
        Assert.Contains("NET9_0", older.ParseOptions!.PreprocessorSymbolNames);
        Assert.Contains("NET8_0_OR_GREATER", older.ParseOptions.PreprocessorSymbolNames);
        Assert.Contains("RELEASE", older.ParseOptions.PreprocessorSymbolNames);
        Assert.DoesNotContain("NET10_0", older.ParseOptions.PreprocessorSymbolNames);
        Assert.DoesNotContain("NET10_0_OR_GREATER", older.ParseOptions.PreprocessorSymbolNames);
        // net9.0 compiles as C# 13 unless the project says otherwise.
        Assert.Equal(Microsoft.CodeAnalysis.CSharp.LanguageVersion.CSharp13, older.ParseOptions.LanguageVersion);
    }

    private const string Net10Project = """
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <Nullable>enable</Nullable>
          </PropertyGroup>
        </Project>
        """;

    // What the compiler said, with the file and the error, as the build printed it.
    [Fact]
    public async Task ABuildThatFails_SaysWhy()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), Net10Project, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Account.cs"), "public class Account { public int Count => \"none\"; }", TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ResolveAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, build: true, TestContext.Current.CancellationToken));

        Assert.StartsWith("The build failed:", ex.Message, StringComparison.Ordinal);
        Assert.Contains("Account.cs", ex.Message);
        Assert.Contains("CS0029", ex.Message);
    }

    [Fact]
    public async Task NoBuild_OfAProjectThatWasNeverBuilt_SaysToBuildIt()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), Net10Project, TestContext.Current.CancellationToken);

        var ex = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ResolveAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com", NoBuild = true }, build: false, TestContext.Current.CancellationToken));

        Assert.EndsWith($"{Path.Combine("bin", "Debug", "net10.0", "Models.dll")} does not exist. Build the project, or leave out --no-build.", ex.Message, StringComparison.Ordinal);
    }

    // Built for every framework, and read for the first: the path holds spaces, which reach dotnet as one argument.
    [Fact]
    public async Task AMultiTargetedProject_InAFolderWithSpaces_IsBuilt_AndReadForItsFirstFramework()
    {
        var folder = Directory.CreateDirectory(Path.Combine(_directory, "My Models")).FullName;
        await File.WriteAllTextAsync(Path.Combine(folder, "My Models.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFrameworks>net10.0;net11.0</TargetFrameworks>
              </PropertyGroup>
            </Project>
            """, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(folder, "Account.cs"), "public class Account { }", TestContext.Current.CancellationToken);

        var output = await new DotnetProjectResolver(TextWriter.Null).ResolveAsync(
            new ToolSettings { Target = Path.Combine(folder, "My Models.csproj"), Url = "https://org.crm.dynamics.com" }, build: true, TestContext.Current.CancellationToken);

        Assert.EndsWith(Path.Combine("My Models", "bin", "Debug", "net10.0", "My Models.dll"), output.AssemblyPath, StringComparison.Ordinal);
        Assert.True(File.Exists(output.AssemblyPath));
        Assert.True(File.Exists(Path.Combine(folder, "bin", "Debug", "net11.0", "My Models.dll")));
        Assert.Equal(Path.Combine(folder, "Account.cs"), Assert.Single(output.SourceFiles), ignoreCase: true);
        Assert.Contains("NET10_0", output.ParseOptions!.PreprocessorSymbolNames);
        Assert.DoesNotContain("NET11_0", output.ParseOptions.PreprocessorSymbolNames);
    }

    [Fact]
    public async Task AFolderWithTwoProjects_IsReported()
    {
        Directory.CreateDirectory(_directory);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.csproj"), Net10Project, TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(_directory, "Models.Tests.csproj"), Net10Project, TestContext.Current.CancellationToken);
        var settings = new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" };

        var built = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ResolveAsync(settings, build: true, TestContext.Current.CancellationToken));
        var read = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ReadSourcesAsync(settings, TestContext.Current.CancellationToken));

        Assert.Equal($"'{_directory}' holds more than one .csproj file; name the one to use.", built.Message);
        Assert.Equal(built.Message, read.Message);
    }

    [Theory]
    [InlineData("{\"Properties\":{\"Nullable\":\"enable\"}}")]
    [InlineData("warning {x}: something\n{\"Properties\":{\"Nullable\":\"enable\"}}\nWorkload updates are available. Run {dotnet workload list}.\n")]
    public void TheMSBuildAnswer_IsRead_WhateverIsPrintedAroundIt(string output)
        => Assert.Equal("enable", (string?)DotnetProjectResolver.FirstJsonObject(output)?["Properties"]?["Nullable"]);

    [Fact]
    public void OutputWithoutAnAnswer_IsNotOne()
        => Assert.Null(DotnetProjectResolver.FirstJsonObject("error {MSB1009}: Project file does not exist."));

    [Fact]
    public async Task ADirectoryWithoutAProject_IsReported()
    {
        Directory.CreateDirectory(_directory);

        var ex = await Assert.ThrowsAsync<ToolException>(() => new DotnetProjectResolver(TextWriter.Null).ResolveAsync(
            new ToolSettings { Target = _directory, Url = "https://org.crm.dynamics.com" }, build: false, TestContext.Current.CancellationToken));

        Assert.Contains("holds no .csproj file", ex.Message);
    }
}
