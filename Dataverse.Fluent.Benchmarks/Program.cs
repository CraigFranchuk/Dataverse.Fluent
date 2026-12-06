using System.Globalization;
using BenchmarkDotNet.Running;
using Dataverse.Fluent.Benchmarks.EndToEnd;

namespace Dataverse.Fluent.Benchmarks
{
    internal class Program
    {
        // Arguments are BenchmarkDotNet's (--filter *EndToEnd*, --job short, ...); without any, it asks which benchmarks
        // to run. "bulk-heap" instead prints the heap a bulk create holds, which is not a benchmark (see BulkHeldHeap).
        static async Task Main(string[] args)
        {
            if (args is ["bulk-heap"])
            {
                var megabytes = await BulkHeldHeap.MeasureMegabytesAsync().ConfigureAwait(false);
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"Bulk create of 50,000 records: {megabytes:F1} MB held while the first request is on its way."));
                return;
            }

            BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(args);
        }
    }
}
