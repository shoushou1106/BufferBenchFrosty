using BenchmarkDotNet.Running;

using BufferBenchFrosty.Benchmarks;
using BufferBenchFrosty.Tools;

if (args.Length > 0)
{
    switch (args[0])
    {
        case "--stress":
            return StressRunner.Run(args[1..]);
        case "--report":
            return MermaidReportGenerator.Run(args[1..]);
        case "--help":
        case "-h":
            Console.WriteLine("""
                              BufferBenchFrosty

                              Modes:
                                dotnet run -c Release -- --filter "*"           Run all BenchmarkDotNet suites
                                dotnet run -c Release -- --filter "*SmallTemp*" Run one scenario suite
                                dotnet run -c Release -- --job Dry --filter "*" Fast smoke validation (<30s)
                                dotnet run -c Release -- --stress [options]     Long-running mixed workload for dotMemory / dotTrace
                                dotnet run -c Release -- --report               Generate Obsidian/GitHub REPORT.md from BDN JSON results
                              """);
            return 0;
    }
}

BenchmarkSwitcher
    .FromAssembly(typeof(SmallTempBufferBenchmarks).Assembly)
    .Run(args, BenchmarkConfig.Create());

return 0;