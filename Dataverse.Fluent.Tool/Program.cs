using Dataverse.Fluent.Tool;
using Dataverse.Fluent.Tool.Projects;

var output = Console.Out;
var runner = new ToolRunner(output, Console.Error, new DotnetProjectResolver(output), new Connector().Connect);
var root = Cli.Build((settings, fix, ct) => fix ? runner.FixAsync(settings, ct) : runner.ValidateAsync(settings, ct), runner.ScaffoldAsync);

return await Cli.InvokeAsync(root, args).ConfigureAwait(false);
