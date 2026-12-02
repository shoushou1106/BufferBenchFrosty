# BufferBenchFrosty

Benchmark that compare modern managed memory buffers and raw memory buffers in .NET 11 for Frosty use cases. Full
results in [REPORT.md](./REPORT.md)

## Variable Control

- Native baselines use BCL `NativeMemory`. `Marshal` is deprecated.
- In Scenarios 1 & 2, the native baseline calls raw `NativeMemory.Alloc` and try/finally `NativeMemory.Free()` directly
  so it does not have managed allocation.
- Where ownership must escape a method or live in a collection (Scenarios 3 & 5), NativeBlock omits finalizers
  (`~NativeBlock`) and `GC.AddMemoryPressure` so it runs at full speed.
- `NativeBlockStream` starts at 256 bytes and doubles capacity exponentially when growing,
  the [old one](https://github.com/FrostyToolsuite/FrostyToolsuite/blob/ee2a587af394fc784b309bb7990dab051065330f/FrostySdk/IO/BlockStream.cs#L299-L301)
  is 4 KB linear growth.
    - Note: .NET 11 introduce `WritableMemoryStream`, which is a wrapped fixed-capacity `Memory<byte>`, it cannot grow.
- All managed pooled helpers come straight from BCL or CommunityToolkit.HighPerformance.
- Large buffer benchmark copies the full payload into buffer (touching every 4 KB OS page) to prevent lazy virtual
  memory reservation skew and JIT dead-code elimination.
- BenchmarkDotNet's `Allocated` column only tracks GC managed heap allocations. Use `--stress --pause` with dotMemory or
  alternative to measure both Managed and Native heaps.
    - Unpooled `new byte[N]` on large buffers (>= 85 KB LOH) is intentionally included as a control group so LOH/Gen2
      behavior is visible rather than hidden.

## Official References

They are extremely worth reading for C++ developers.

- [Memory\<T\> and Span\<T\> usage guidelines](https://learn.microsoft.com/dotnet/standard/memory-and-spans/memory-t-usage-guidelines)
  (ownership & lifetime stuff)
- [Memory-related and span types](https://learn.microsoft.com/dotnet/standard/memory-and-spans/) (why there is so many
  methods)
- [Work with Buffers in .NET](https://learn.microsoft.com/dotnet/standard/io/buffers)
- [Fundamentals of garbage collection](https://learn.microsoft.com/en-us/dotnet/standard/garbage-collection/fundamentals)
  (why GC Gen0 is not slow anymore)
- [Introduction to the High Performance package](https://learn.microsoft.com/en-us/dotnet/communitytoolkit/high-performance/introduction)
  (official "don't reinvent the wheel" toolkit)

## Repo Structure

| File                                         | Role                                                                              |
|----------------------------------------------|-----------------------------------------------------------------------------------|
| Buffers/NativeBlock.cs                       | Modernized unmanaged buffer                                                       |
| Buffers/NativeBlockStream.cs                 | Exponential growing unmanaged writer (Realloc)                                    |
| Benchmarks/WorkloadHelpers.cs                | Deterministic data generators and shared checksum things                          |
| Benchmarks/SmallTempBufferBenchmarks.cs      | Scenario 1 - 32 B / 256 B scratch small buffers                                   |
| Benchmarks/LargeTransientBufferBenchmarks.cs | Scenario 2 - 64 KB / 1 MB / 16 MB transient buffers (LOH & OS thresholds)         |
| Benchmarks/OwnedReturnBufferBenchmarks.cs    | Scenario 3 - 4 KB / 64 KB / 1 MB buffers returned across API boundary             |
| Benchmarks/GrowingStreamBenchmarks.cs        | Scenario 4 - 4 KB / 256 KB / 4 MB writing unknown length with resize              |
| Benchmarks/BatchSmallBuffersBenchmarks.cs    | Scenario 5 - 500 buffers (16–512 B) together                                      |
| Tools/StressRunner.cs                        | `--stress` single-process harness for dotMemory / dotTrace (AI Generated)         |
| Tools/MermaidReportGenerator.cs              | `--report` exporter producing Obsidian/GitHub `REPORT.md` (AI Generated)          |
| scripts/generate_charts.py                   | `uv run` exporter producing dark-mode PNG charts in `docs/charts/` (AI Generated) |

## How to Run

Requires .NET 11 SDK or any you like. Change version in `global.json`.

### 1. Fast Validation (~30sec)

```bash
dotnet run -c Release -- --job Dry --filter "*"
```

### 2. Run BenchmarkDotNet Suite

```bash
# Full high-confidence BenchmarkDotNet run (~15–20min)
dotnet run -c Release -- --filter "*"

# Faster iteration run (~4–5min)
dotnet run -c Release -- --job Short --filter "*"

# Run one scenario at a time
dotnet run -c Release -- --filter "*LargeTransient*"

# Optional: Enable memory randomization to check cache-set alignment sensitivity on power-of-2 sizes
dotnet run -c Release -- --filter "*LargeTransient*" --memoryRandomization
```

### 3. Generate Report & PNG Charts

After BenchmarkDotNet finishes writing `BenchmarkDotNet.Artifacts/results/*-report-full.json`:

```bash
# Generates REPORT.md with Markdown tables + Mermaid xychart-beta charts
dotnet run -c Release -- --report

# Exports PNG charts to docs/charts/
uv run scripts/generate_charts.py
```

### 4. Profile with Debugger

BenchmarkDotNet runs each case in a short-lived child process and only measures managed allocations. Use `--stress` to
run a sustained mixed workload (small 128 B + medium 64 KB + growing 32 KB stream + 2 MB LOH chunks + persistent 128 KB
shared dictionary) inside one process:

```bash
# Built-in summary comparing native / naive / pooled (verifies bit-identical checksums)
dotnet run -c Release -- --stress

# Multi-threaded concurrency run
dotnet run -c Release -- --stress --threads 4 --rounds 2000

# Pause before & after execution so you can attach
dotnet run -c Release -- --stress --mode pooled --pause
dotnet run -c Release -- --stress --mode native --pause
dotnet run -c Release -- --stress --mode naive --pause
```

## Transparency

The core (`Buffers/` and `Benchmarks/`) are kept small and straightforward for human reading. The surrounding helper
utilities like Mermaid and Python image render tool are AI generated. They are not worth the time to write and design
carefully.