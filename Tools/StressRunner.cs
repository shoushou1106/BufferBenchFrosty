// AI-Generated helper harness for attaching JetBrains dotMemory / dotTrace to a single long-running process.

using System.Buffers;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

using BufferBenchFrosty.Benchmarks;
using BufferBenchFrosty.Buffers;

using CommunityToolkit.HighPerformance.Buffers;

namespace BufferBenchFrosty.Tools;

/// <summary>
///     Long-running mixed-workload stress harness designed for attaching JetBrains dotMemory / dotTrace
///     (or collecting quick built-in GC + OS memory telemetry on macOS and Windows).
/// </summary>
/// <remarks>
///     BenchmarkDotNet isolates each microbenchmark in short-lived child processes and only tracks managed heap
///     allocations in <c>[MemoryDiagnoser]</c>. Running <c>--stress</c> keeps a single predictable process alive
///     so you can take dotMemory snapshots (covering both Managed Heap and Unmanaged / Native Heap) or record a
///     dotTrace CPU profile across a realistic mixed Frosty workload.
/// </remarks>
public static class StressRunner
{
    private const int SmallSize = 128;
    private const int MediumSize = 65_536;
    private const int LargeSize = 2_097_152; // 2 MB (> 85 KB LOH & > Windows heap VirtualAlloc threshold)
    private const int StreamSize = 32_768;
    private const int StreamChunkSize = 256;
    private const int DictionarySize = 131_072; // 128 KB long-lived shared cache (models MemoryFS ebx.dict)

    public static int Run(string[] args)
    {
        string mode = "all";
        int rounds = 1_500;
        int threads = 1;
        bool pauseForProfiler = false;

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--mode" when i + 1 < args.Length:
                    mode = args[++i].ToLowerInvariant();
                    break;
                case "--rounds" when i + 1 < args.Length:
                    rounds = int.Parse(args[++i], CultureInfo.InvariantCulture);
                    break;
                case "--threads" when i + 1 < args.Length:
                    threads = Math.Max(1, int.Parse(args[++i], CultureInfo.InvariantCulture));
                    break;
                case "--pause":
                    pauseForProfiler = true;
                    break;
                case "--help":
                case "-h":
                    PrintHelp();
                    return 0;
            }
        }

        byte[] smallSource = WorkloadHelpers.CreateNullPaddedAscii(SmallSize, seed: 11);
        byte[] mediumSource = WorkloadHelpers.CreateDeterministicBytes(MediumSize, seed: 22);
        byte[] largeSource = WorkloadHelpers.CreateDeterministicBytes(LargeSize, seed: 33);
        byte[] streamChunk = WorkloadHelpers.CreateDeterministicBytes(StreamChunkSize, seed: 44);
        byte[] xorKey = WorkloadHelpers.CreateDeterministicBytes(16, seed: 55);
        byte[] sharedDictionary = WorkloadHelpers.CreateDeterministicBytes(DictionarySize, seed: 66);

        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"BufferBenchFrosty Stress Runner | PID={Environment.ProcessId} | .NET {Environment.Version} | {RuntimeInformation.OSDescription}"));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Workload: {rounds} rounds/thread x {threads} thread(s) | each round = 8x{SmallSize}B + 2x{MediumSize / 1024}KB + 1x{StreamSize / 1024}KB stream + 1x{LargeSize / (1024 * 1024)}MB every 10 rounds"));
        Console.WriteLine();

        string[] modesToRun = mode switch
        {
            "all" => ["native", "naive", "pooled"],
            "native" or "naive" or "pooled" => [mode],
            _ => throw new ArgumentException(
                string.Create(CultureInfo.InvariantCulture, $"Unknown --mode '{mode}'. Expected: all, native, naive, pooled."))
        };

        int? referenceChecksum = null;
        List<StressResult> results = [];

        foreach (string currentMode in modesToRun)
        {
            // Short warmup so JIT Tier 1 / Dynamic PGO settles before profiling or timing.
            _ = ExecuteWorkload(
                currentMode,
                rounds: 40,
                threads: 1,
                smallSource,
                mediumSource,
                largeSource,
                streamChunk,
                xorKey,
                sharedDictionary);

            ForceFullGc();

            if (pauseForProfiler)
            {
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[Profiler Pause] Mode '{currentMode}' warmed up (PID {Environment.ProcessId})."));
                Console.WriteLine("  -> Attach dotMemory / dotTrace and take Snapshot #1 (Baseline), then press ENTER...");
                Console.ReadLine();
            }

            StressResult result = MeasureMode(
                currentMode,
                rounds,
                threads,
                smallSource,
                mediumSource,
                largeSource,
                streamChunk,
                xorKey,
                sharedDictionary);

            if (referenceChecksum is null)
            {
                referenceChecksum = result.Checksum;
            }
            else if (referenceChecksum.Value != result.Checksum)
            {
                throw new InvalidOperationException(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Checksum mismatch in mode '{currentMode}': expected 0x{referenceChecksum.Value:X8}, got 0x{result.Checksum:X8}."));
            }

            results.Add(result);
            PrintSingleResult(result);

            if (pauseForProfiler)
            {
                Console.WriteLine(string.Create(
                    CultureInfo.InvariantCulture,
                    $"[Profiler Pause] Mode '{currentMode}' finished."));
                Console.WriteLine("  -> Take Snapshot #2 (Post-Run) in dotMemory, then press ENTER to continue...");
                Console.ReadLine();
            }
        }

        if (results.Count > 1)
        {
            Console.WriteLine();
            PrintSummaryTable(results);
        }

        // Keep shared dictionary alive until the end so it models a persistent MemoryFS cache.
        GC.KeepAlive(sharedDictionary);
        return 0;
    }

    private static StressResult MeasureMode(
        string mode,
        int rounds,
        int threads,
        byte[] smallSource,
        byte[] mediumSource,
        byte[] largeSource,
        byte[] streamChunk,
        byte[] xorKey,
        byte[] sharedDictionary)
    {
        using Process process = Process.GetCurrentProcess();
        process.Refresh();

        int gen0Before = GC.CollectionCount(0);
        int gen1Before = GC.CollectionCount(1);
        int gen2Before = GC.CollectionCount(2);
        long allocBefore = GC.GetTotalAllocatedBytes(precise: true);
        long workingSetBefore = process.WorkingSet64;

        long startTimestamp = Stopwatch.GetTimestamp();
        int checksum = ExecuteWorkload(
            mode,
            rounds,
            threads,
            smallSource,
            mediumSource,
            largeSource,
            streamChunk,
            xorKey,
            sharedDictionary);
        TimeSpan elapsed = Stopwatch.GetElapsedTime(startTimestamp);

        process.Refresh();
        int gen0 = GC.CollectionCount(0) - gen0Before;
        int gen1 = GC.CollectionCount(1) - gen1Before;
        int gen2 = GC.CollectionCount(2) - gen2Before;
        long managedAllocated = GC.GetTotalAllocatedBytes(precise: true) - allocBefore;
        long workingSetAfter = process.WorkingSet64;
        long privateBytesAfter = process.PrivateMemorySize64;
        long managedHeapLive = GC.GetTotalMemory(forceFullCollection: false);

        return new StressResult(
            Mode: mode,
            ElapsedMs: elapsed.TotalMilliseconds,
            ManagedAllocatedBytes: managedAllocated,
            Gen0: gen0,
            Gen1: gen1,
            Gen2: gen2,
            ManagedHeapLiveBytes: managedHeapLive,
            WorkingSetDeltaBytes: workingSetAfter - workingSetBefore,
            WorkingSetBytes: workingSetAfter,
            PrivateBytes: privateBytesAfter,
            Checksum: checksum);
    }

    private static int ExecuteWorkload(
        string mode,
        int rounds,
        int threads,
        byte[] smallSource,
        byte[] mediumSource,
        byte[] largeSource,
        byte[] streamChunk,
        byte[] xorKey,
        byte[] sharedDictionary)
    {
        if (threads == 1)
        {
            return RunSingleThread(mode, rounds, smallSource, mediumSource, largeSource, streamChunk, xorKey, sharedDictionary);
        }

        int[] perThread = new int[threads];
        Parallel.For(0, threads, threadIndex =>
        {
            perThread[threadIndex] = RunSingleThread(
                mode,
                rounds,
                smallSource,
                mediumSource,
                largeSource,
                streamChunk,
                xorKey,
                sharedDictionary);
        });

        int combined = 0;
        foreach (int t in perThread)
        {
            combined ^= t;
        }

        return combined;
    }

    private static int RunSingleThread(
        string mode,
        int rounds,
        byte[] smallSource,
        byte[] mediumSource,
        byte[] largeSource,
        byte[] streamChunk,
        byte[] xorKey,
        byte[] sharedDictionary)
    {
        return mode switch
        {
            "native" => RunNative(rounds, smallSource, mediumSource, largeSource, streamChunk, xorKey, sharedDictionary),
            "naive" => RunNaiveManaged(rounds, smallSource, mediumSource, largeSource, streamChunk, xorKey, sharedDictionary),
            "pooled" => RunPooledManaged(rounds, smallSource, mediumSource, largeSource, streamChunk, xorKey, sharedDictionary),
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };
    }

    private static unsafe int RunNative(
        int rounds,
        byte[] smallSource,
        byte[] mediumSource,
        byte[] largeSource,
        byte[] streamChunk,
        byte[] xorKey,
        byte[] sharedDictionary)
    {
        int total = 0;
        int streamChunks = StreamSize / StreamChunkSize;

        for (int r = 0; r < rounds; r++)
        {
            for (int s = 0; s < 8; s++)
            {
                byte* ptr = (byte*)NativeMemory.Alloc(SmallSize);
                try
                {
                    Span<byte> buf = new(ptr, SmallSize);
                    smallSource.CopyTo(buf);
                    total ^= WorkloadHelpers.TrimAndHashSmall(buf);
                }
                finally
                {
                    NativeMemory.Free(ptr);
                }
            }

            for (int m = 0; m < 2; m++)
            {
                byte* ptr = (byte*)NativeMemory.Alloc(MediumSize);
                try
                {
                    Span<byte> buf = new(ptr, MediumSize);
                    total ^= WorkloadHelpers.CopyTransformAndSampleHash(mediumSource, buf, xorKey);
                }
                finally
                {
                    NativeMemory.Free(ptr);
                }
            }

            using (NativeBlockStream stream = new())
            {
                for (int c = 0; c < streamChunks; c++)
                {
                    stream.Write(streamChunk);
                }

                total ^= WorkloadHelpers.SampleChecksum(stream.WrittenSpan);
            }

            if (r % 10 == 0)
            {
                byte* ptr = (byte*)NativeMemory.Alloc(LargeSize);
                try
                {
                    Span<byte> buf = new(ptr, LargeSize);
                    total ^= WorkloadHelpers.CopyTransformAndSampleHash(largeSource, buf, xorKey);
                }
                finally
                {
                    NativeMemory.Free(ptr);
                }
            }

            total ^= sharedDictionary[r % sharedDictionary.Length];
        }

        return total;
    }

    private static int RunNaiveManaged(
        int rounds,
        byte[] smallSource,
        byte[] mediumSource,
        byte[] largeSource,
        byte[] streamChunk,
        byte[] xorKey,
        byte[] sharedDictionary)
    {
        int total = 0;
        int streamChunks = StreamSize / StreamChunkSize;

        for (int r = 0; r < rounds; r++)
        {
            for (int s = 0; s < 8; s++)
            {
                byte[] buf = new byte[SmallSize];
                smallSource.CopyTo(buf);
                total ^= WorkloadHelpers.TrimAndHashSmall(buf);
            }

            for (int m = 0; m < 2; m++)
            {
                byte[] buf = new byte[MediumSize];
                total ^= WorkloadHelpers.CopyTransformAndSampleHash(mediumSource, buf, xorKey);
            }

            using (MemoryStream stream = new())
            {
                for (int c = 0; c < streamChunks; c++)
                {
                    stream.Write(streamChunk);
                }

                byte[] result = stream.ToArray();
                total ^= WorkloadHelpers.SampleChecksum(result);
            }

            if (r % 10 == 0)
            {
                byte[] buf = new byte[LargeSize];
                total ^= WorkloadHelpers.CopyTransformAndSampleHash(largeSource, buf, xorKey);
            }

            total ^= sharedDictionary[r % sharedDictionary.Length];
        }

        return total;
    }

    private static int RunPooledManaged(
        int rounds,
        byte[] smallSource,
        byte[] mediumSource,
        byte[] largeSource,
        byte[] streamChunk,
        byte[] xorKey,
        byte[] sharedDictionary)
    {
        int total = 0;
        int streamChunks = StreamSize / StreamChunkSize;

        for (int r = 0; r < rounds; r++)
        {
            for (int s = 0; s < 8; s++)
            {
                total ^= ProcessSmallOnStack(smallSource);
            }

            for (int m = 0; m < 2; m++)
            {
                using SpanOwner<byte> owner = SpanOwner<byte>.Allocate(MediumSize);
                total ^= WorkloadHelpers.CopyTransformAndSampleHash(mediumSource, owner.Span, xorKey);
            }

            using (ArrayPoolBufferWriter<byte> writer = new(256))
            {
                for (int c = 0; c < streamChunks; c++)
                {
                    writer.Write(streamChunk);
                }

                total ^= WorkloadHelpers.SampleChecksum(writer.WrittenSpan);
            }

            if (r % 10 == 0)
            {
                using MemoryOwner<byte> owner = MemoryOwner<byte>.Allocate(LargeSize);
                total ^= WorkloadHelpers.CopyTransformAndSampleHash(largeSource, owner.Span, xorKey);
            }

            total ^= sharedDictionary[r % sharedDictionary.Length];
        }

        return total;
    }

    // Separate frame so each stackalloc is reclaimed on return (avoids CA2014 stack overflow in loops
    // and faithfully models per-call scratch buffers like DataAccessor.ReadFixedSizedString).
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ProcessSmallOnStack(ReadOnlySpan<byte> smallSource)
    {
        Span<byte> buf = stackalloc byte[SmallSize];
        smallSource.CopyTo(buf);
        return WorkloadHelpers.TrimAndHashSmall(buf);
    }

    private static void ForceFullGc()
    {
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }

    private static void PrintSingleResult(StressResult r)
    {
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"[{r.Mode,-6}] Elapsed={r.ElapsedMs,8:F1} ms | ManagedAlloc={FormatBytes(r.ManagedAllocatedBytes),10} | GC(0/1/2)={r.Gen0}/{r.Gen1}/{r.Gen2} | LiveHeap={FormatBytes(r.ManagedHeapLiveBytes),9} | WorkingSet={FormatBytes(r.WorkingSetBytes),9} | Checksum=0x{r.Checksum:X8}"));
    }

    private static void PrintSummaryTable(List<StressResult> results)
    {
        double baselineMs = results[0].ElapsedMs;
        Console.WriteLine("| Mode | Elapsed (ms) | Ratio vs Native | Managed Allocated | GC Gen0/1/2 | Live Managed Heap | OS Working Set |");
        Console.WriteLine("|------|-------------:|----------------:|------------------:|------------:|------------------:|---------------:|");
        foreach (StressResult r in results)
        {
            double ratio = r.ElapsedMs / baselineMs;
            Console.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"| {r.Mode} | {r.ElapsedMs:F1} | {ratio:F2}x | {FormatBytes(r.ManagedAllocatedBytes)} | {r.Gen0}/{r.Gen1}/{r.Gen2} | {FormatBytes(r.ManagedHeapLiveBytes)} | {FormatBytes(r.WorkingSetBytes)} |"));
        }
    }

    private static string FormatBytes(long bytes)
    {
        double abs = Math.Abs((double)bytes);
        return abs switch
        {
            >= 1024d * 1024d * 1024d => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024d * 1024d):F2} GB"),
            >= 1024d * 1024d => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024d):F2} MB"),
            >= 1024d => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:F1} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
        };
    }

    private static void PrintHelp()
    {
        Console.WriteLine("""
            Usage: dotnet run -c Release -- --stress [options]

            Options:
              --mode <all|native|naive|pooled>   Which memory strategy to run (default: all)
              --rounds <N>                       Mixed-workload rounds per thread (default: 1500)
              --threads <N>                      Worker threads for concurrency testing (default: 1)
              --pause                            Pause before and after each mode so you can attach
                                                 JetBrains dotMemory / dotTrace and capture snapshots.
            """);
    }

    private sealed record StressResult(
        string Mode,
        double ElapsedMs,
        long ManagedAllocatedBytes,
        int Gen0,
        int Gen1,
        int Gen2,
        long ManagedHeapLiveBytes,
        long WorkingSetDeltaBytes,
        long WorkingSetBytes,
        long PrivateBytes,
        int Checksum);
}
