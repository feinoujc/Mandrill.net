using System;
using System.Threading.Tasks;
using BenchmarkDotNet.Running;
using Benchmarks;

// dotnet run -c Release --project perf/Mandrill.net.Benchmarks -- peak [requests] [scenario ...]   fresh server per scenario and flow
// dotnet run -c Release --project perf/Mandrill.net.Benchmarks -- bench [BenchmarkDotNet args]      timing and allocations
// (serve is used internally by peak)
if (args.Length == 0)
{
    Console.Error.WriteLine("usage: peak [requests] [scenario ...] | bench [BenchmarkDotNet args]");
    return 1;
}

switch (args[0])
{
    case "serve":
        await PeakMemory.ServeAsync();
        return 0;
    case "peak":
        var requests = args.Length > 1 && int.TryParse(args[1], out var n) ? n : 20;
        var names = args.Length > 2 ? args[2..] : Scenario.Names;
        await PeakMemory.RunAllAsync(requests, names);
        return 0;
    case "bench":
        BenchmarkSwitcher.FromAssembly(typeof(WebhookBenchmarks).Assembly).Run(args[1..]);
        return 0;
    default:
        Console.Error.WriteLine("unknown command " + args[0]);
        return 1;
}
