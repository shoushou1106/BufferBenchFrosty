// AI-Generated helper tool: parses BenchmarkDotNet *-report-full.json artifacts into Obsidian/GitHub REPORT.md.

using System.Globalization;
using System.Text;
using System.Text.Json;

namespace BufferBenchFrosty.Tools;

/// <summary>
///     Generates an Obsidian- and GitHub-ready <c>REPORT.md</c> directly from BenchmarkDotNet's
///     <c>*-report-full.json</c> files—zero external dependencies required.
/// </summary>
/// <remarks>
///     Produces both Markdown comparison tables and Mermaid <c>xychart-beta</c> bar charts (one chart per parameter
///     size so nanoseconds and milliseconds are never mixed on the same linear Y-axis).
/// </remarks>
public static class MermaidReportGenerator
{
    private static readonly Dictionary<string, ScenarioMeta> ScenarioCatalog = new(StringComparer.Ordinal)
    {
        ["SmallTempBufferBenchmarks"] = new(
            Order: 1,
            Title: "Scenario 1: Small Temporary Scratch Buffers (32 B / 256 B)",
            Summary: "Models fixed-size string decoding and header checks. Compares raw `NativeMemory.Alloc+Free`, class-wrapped `NativeBlock<byte>`, Gen0 `new byte[]`, `ArrayPool<byte>.Shared`, `SpanOwner<byte>` (`CommunityToolkit.HighPerformance`), and `stackalloc + Span<byte>`."),
        ["LargeTransientBufferBenchmarks"] = new(
            Order: 2,
            Title: "Scenario 2: Large Transient Buffers (64 KB / 1 MB / 16 MB)",
            Summary: "Models block decompression and memory scanning across the 85 KB LOH threshold and OS virtual-memory thresholds. Compares raw `NativeMemory` against unpooled managed arrays, BCL `ArrayPool`/`MemoryPool`, and `SpanOwner<byte>`."),
        ["OwnedReturnBufferBenchmarks"] = new(
            Order: 3,
            Title: "Scenario 3: Returning an Owned Buffer Across an API Boundary",
            Summary: "Models producer APIs that allocate a payload and return ownership to the caller. Compares `NativeBlock<byte>`, `byte[]`, `GC.AllocateUninitializedArray<byte>`, and `MemoryOwner<byte>` (`CommunityToolkit.HighPerformance`, implements `IMemoryOwner<byte>`)."),
        ["GrowingStreamBenchmarks"] = new(
            Order: 4,
            Title: "Scenario 4: Growing Sequential Writer (Unknown Final Size)",
            Summary: "Models dynamic writing when total output length is unknown upfront. Compares 2x exponential `NativeBlockStream` (`NativeMemory.Realloc`) against `MemoryStream` and `ArrayPoolBufferWriter<byte>` (`CommunityToolkit.HighPerformance`), all initialized at 256 B."),
        ["BatchSmallBuffersBenchmarks"] = new(
            Order: 5,
            Title: "Scenario 5: Holding 500 Small Variable-Sized Buffers Simultaneously",
            Summary: "Models serializers holding 500 small variable-length arrays (16–512 B) alive before emitting them sequentially. Compares `List<NativeBlock<byte>>`, `List<byte[]>`, and a pooled continuous buffer (`ArrayPoolBufferWriter<byte>` + `SpanOwner`).")
    };

    public static int Run(string[] args)
    {
        string resultsDir = Path.Combine("BenchmarkDotNet.Artifacts", "results");
        string outputPath = "REPORT.md";

        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--results" when i + 1 < args.Length:
                    resultsDir = args[++i];
                    break;
                case "--output" when i + 1 < args.Length:
                    outputPath = args[++i];
                    break;
            }
        }

        if (!Directory.Exists(resultsDir))
        {
            Console.Error.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"Results directory not found: '{resultsDir}'. Run BenchmarkDotNet first."));
            return 1;
        }

        string[] jsonFiles = Directory.GetFiles(resultsDir, "*-report-full.json", SearchOption.AllDirectories);
        if (jsonFiles.Length == 0)
        {
            Console.Error.WriteLine(string.Create(
                CultureInfo.InvariantCulture,
                $"No '*-report-full.json' files found under '{resultsDir}'."));
            return 1;
        }

        HostMeta? host = null;
        Dictionary<string, List<BenchmarkRow>> byClass = new(StringComparer.Ordinal);

        foreach (string file in jsonFiles.OrderBy(static f => f, StringComparer.Ordinal))
        {
            using FileStream stream = File.OpenRead(file);
            using JsonDocument doc = JsonDocument.Parse(stream);
            JsonElement root = doc.RootElement;

            if (host is null && root.TryGetProperty("HostEnvironmentInfo", out JsonElement hostEl))
            {
                host = ParseHost(hostEl);
            }

            if (!root.TryGetProperty("Benchmarks", out JsonElement benchmarksEl))
            {
                continue;
            }

            foreach (JsonElement bench in benchmarksEl.EnumerateArray())
            {
                BenchmarkRow? row = ParseBenchmark(bench);
                if (row is null)
                {
                    continue;
                }

                if (!byClass.TryGetValue(row.TypeName, out List<BenchmarkRow>? list))
                {
                    list = [];
                    byClass[row.TypeName] = list;
                }

                // Keep the newest entry if duplicate files exist across timestamped folders.
                int existingIndex = list.FindIndex(existing =>
                    string.Equals(existing.MethodName, row.MethodName, StringComparison.Ordinal)
                    && string.Equals(existing.Parameters, row.Parameters, StringComparison.Ordinal));
                if (existingIndex >= 0)
                {
                    list[existingIndex] = row;
                }
                else
                {
                    list.Add(row);
                }
            }
        }

        if (byClass.Count == 0)
        {
            Console.Error.WriteLine("No completed benchmark measurements found in JSON artifacts.");
            return 1;
        }

        string markdown = BuildMarkdown(host, byClass);
        File.WriteAllText(outputPath, markdown, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        Console.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Generated '{outputPath}' from {jsonFiles.Length} JSON report file(s) ({byClass.Count} scenario(s))."));
        return 0;
    }

    private static HostMeta ParseHost(JsonElement el)
    {
        return new HostMeta(
            OsVersion: GetString(el, "OsVersion"),
            ProcessorName: GetString(el, "ProcessorName"),
            Architecture: GetString(el, "Architecture"),
            RuntimeVersion: GetString(el, "RuntimeVersion"),
            BenchmarkDotNetVersion: GetString(el, "BenchmarkDotNetVersion"),
            HasAttachedDebugger: el.TryGetProperty("HasAttachedDebugger", out JsonElement dbg) && dbg.GetBoolean());
    }

    private static BenchmarkRow? ParseBenchmark(JsonElement bench)
    {
        if (!bench.TryGetProperty("Statistics", out JsonElement stats) || stats.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string typeName = GetString(bench, "Type");
        string methodName = GetString(bench, "Method");
        string methodTitle = GetString(bench, "MethodTitle");
        string parameters = GetString(bench, "Parameters");
        double meanNs = GetDoubleOrZero(stats, "Mean");
        double errorNs = GetDoubleOrZero(stats, "StandardError");
        double ciHalfWidthNs = stats.TryGetProperty("ConfidenceInterval", out JsonElement ci)
            && ci.ValueKind == JsonValueKind.Object
            && TryGetFiniteDouble(ci, "Margin", out double margin)
                ? margin
                : errorNs;

        long? allocatedBytes = null;
        double gen0 = 0d;
        double gen1 = 0d;
        double gen2 = 0d;

        if (bench.TryGetProperty("Memory", out JsonElement mem) && mem.ValueKind == JsonValueKind.Object)
        {
            if (mem.TryGetProperty("BytesAllocatedPerOperation", out JsonElement allocEl)
                && allocEl.ValueKind == JsonValueKind.Number)
            {
                allocatedBytes = allocEl.GetInt64();
            }

            long totalOps = mem.TryGetProperty("TotalOperations", out JsonElement opsEl)
                && opsEl.ValueKind == JsonValueKind.Number
                    ? opsEl.GetInt64()
                    : 0L;

            if (totalOps > 0)
            {
                if (mem.TryGetProperty("Gen0Collections", out JsonElement g0) && g0.ValueKind == JsonValueKind.Number)
                {
                    gen0 = g0.GetInt64() * 1000.0 / totalOps;
                }

                if (mem.TryGetProperty("Gen1Collections", out JsonElement g1) && g1.ValueKind == JsonValueKind.Number)
                {
                    gen1 = g1.GetInt64() * 1000.0 / totalOps;
                }

                if (mem.TryGetProperty("Gen2Collections", out JsonElement g2) && g2.ValueKind == JsonValueKind.Number)
                {
                    gen2 = g2.GetInt64() * 1000.0 / totalOps;
                }
            }
        }

        return new BenchmarkRow(
            TypeName: typeName,
            MethodName: methodName,
            DisplayName: string.IsNullOrWhiteSpace(methodTitle) ? methodName : methodTitle.Trim('\''),
            Parameters: parameters,
            MeanNs: meanNs,
            ErrorNs: ciHalfWidthNs,
            AllocatedBytes: allocatedBytes,
            Gen0Per1k: gen0,
            Gen1Per1k: gen1,
            Gen2Per1k: gen2);
    }

    private static string BuildMarkdown(HostMeta? host, Dictionary<string, List<BenchmarkRow>> byClass)
    {
        StringBuilder sb = new();
        sb.AppendLine("# .NET 11 NativeMemory vs Managed & Pooled Buffers — Benchmark Report");
        sb.AppendLine();
        sb.AppendLine("> Generated directly from BenchmarkDotNet `*-report-full.json` artifacts. Renders natively in **Obsidian (1.5+)** and **GitHub**.");
        sb.AppendLine();

        if (host is not null)
        {
            sb.AppendLine("## Test Environment");
            sb.AppendLine();
            sb.AppendLine("| Property | Value |");
            sb.AppendLine("|----------|-------|");
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| OS | `{host.OsVersion}` |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| CPU | `{host.ProcessorName}` (`{host.Architecture}`) |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| Runtime | `{host.RuntimeVersion}` |"));
            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"| BenchmarkDotNet | `{host.BenchmarkDotNetVersion}` |"));
            sb.AppendLine();
        }

        sb.AppendLine("> [!IMPORTANT]");
        sb.AppendLine("> **Honest Memory Note:** BenchmarkDotNet's `Managed Allocated` column tracks **GC-managed heap allocations only**.");
        sb.AppendLine("> `NativeMemory.Alloc` / `NativeMemory.Realloc` allocate off-heap in the C runtime / OS allocator, so they show `0 B` in `Managed Allocated` even though they still allocate and free real OS memory. Use `--stress --pause` with **JetBrains dotMemory** (Unmanaged memory tracking enabled) to inspect both heaps side-by-side.");
        sb.AppendLine();

        sb.AppendLine("## Quick Decision Guide (Replacing `Block<T>`)");
        sb.AppendLine();
        sb.AppendLine("```mermaid");
        sb.AppendLine("flowchart TD");
        sb.AppendLine("    Start[\"Need a byte buffer in .NET\"] --> Q1{\"Does it outlive the current method?\"}");
        sb.AppendLine("    Q1 -- \"No (temporary scratch)\" --> Q2{\"Max size <= 256 B - 1 KB?\"}");
        sb.AppendLine("    Q2 -- \"Yes\" --> Stack[\"stackalloc byte[N] + Span\\n0 GC, 0 malloc, deterministic\"]");
        sb.AppendLine("    Q2 -- \"No (KB to MB)\" --> Pool[\"SpanOwner.Allocate or\\nArrayPool / MemoryPool.Shared\"]");
        sb.AppendLine("    Q1 -- \"Yes (returned or cached)\" --> Q3{\"Long-lived / shared cache?\"}");
        sb.AppendLine("    Q3 -- \"Yes (e.g. MemoryFS dict)\" --> Arr[\"byte[] / ReadOnlyMemory\\nSafe sharing, no accidental Dispose\"]");
        sb.AppendLine("    Q3 -- \"No (short-lived owned return)\" --> Q4{\"Hot path or > 85 KB LOH?\"}");
        sb.AppendLine("    Q4 -- \"Yes\" --> Owner[\"using MemoryOwner.Allocate\\nIMemoryOwner RAII + pooled, 0 unsafe\"]");
        sb.AppendLine("    Q4 -- \"No\" --> Uninit[\"byte[] or GC.AllocateUninitializedArray\"]");
        sb.AppendLine("```");
        sb.AppendLine();

        List<string> orderedTypes = byClass.Keys
            .OrderBy(t => ScenarioCatalog.TryGetValue(t, out ScenarioMeta? m) ? m.Order : 999)
            .ThenBy(static t => t, StringComparer.Ordinal)
            .ToList();

        foreach (string typeName in orderedTypes)
        {
            ScenarioMeta meta = ScenarioCatalog.TryGetValue(typeName, out ScenarioMeta? found)
                ? found
                : new ScenarioMeta(999, typeName, string.Empty);

            sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"## {meta.Title}"));
            sb.AppendLine();
            if (!string.IsNullOrEmpty(meta.Summary))
            {
                sb.AppendLine(meta.Summary);
                sb.AppendLine();
            }

            List<BenchmarkRow> rows = byClass[typeName];
            List<IGrouping<string, BenchmarkRow>> paramGroups = rows
                .GroupBy(static r => r.Parameters, StringComparer.Ordinal)
                .OrderBy(static g => ExtractFirstNumber(g.Key))
                .ToList();

            foreach (IGrouping<string, BenchmarkRow> group in paramGroups)
            {
                string paramLabel = FormatParameterLabel(group.Key);
                List<BenchmarkRow> groupRows = group.ToList();

                // Baseline is always the first native method in each scenario class.
                BenchmarkRow baseline = groupRows.FirstOrDefault(static r =>
                        r.MethodName.Contains("Native", StringComparison.OrdinalIgnoreCase))
                    ?? groupRows[0];

                sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"### {paramLabel}"));
                sb.AppendLine();
                sb.AppendLine("| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |");
                sb.AppendLine("|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|");

                foreach (BenchmarkRow r in groupRows)
                {
                    double ratio = baseline.MeanNs > 0 ? r.MeanNs / baseline.MeanNs : 1.0;
                    string ratioText = ReferenceEquals(r, baseline)
                        ? "**1.00x** (baseline)"
                        : string.Create(CultureInfo.InvariantCulture, $"{ratio:F2}x");
                    string allocText = r.AllocatedBytes.HasValue ? FormatBytes(r.AllocatedBytes.Value) : "N/A";
                    sb.AppendLine(string.Create(
                        CultureInfo.InvariantCulture,
                        $"| {r.DisplayName} | {FormatDuration(r.MeanNs)} | ±{FormatDuration(r.ErrorNs)} | {ratioText} | {FormatGen(r.Gen0Per1k)} | {FormatGen(r.Gen1Per1k)} | {FormatGen(r.Gen2Per1k)} | {allocText} |"));
                }

                sb.AppendLine();
                AppendMermaidChart(sb, typeName, paramLabel, groupRows);
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    private static void AppendMermaidChart(
        StringBuilder sb,
        string typeName,
        string paramLabel,
        List<BenchmarkRow> rows)
    {
        double maxNs = rows.Max(static r => r.MeanNs);
        (double divisor, string unit) = maxNs switch
        {
            >= 1_000_000d => (1_000_000d, "ms"),
            >= 1_000d => (1_000d, "us"),
            _ => (1d, "ns")
        };

        double maxScaled = maxNs / divisor;
        double yMax = ComputeNiceCeiling(maxScaled);

        string xLabels = string.Join(", ", rows.Select(static r => $"\"{ShortChartLabel(r.MethodName)}\""));
        string values = string.Join(", ", rows.Select(r =>
            string.Create(CultureInfo.InvariantCulture, $"{r.MeanNs / divisor:F2}")));

        sb.AppendLine("```mermaid");
        sb.AppendLine("xychart-beta");
        sb.AppendLine(string.Create(
            CultureInfo.InvariantCulture,
            $"    title \"{ShortScenarioTitle(typeName)} ({paramLabel}) - Lower is Faster\""));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    x-axis [{xLabels}]"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    y-axis \"Mean Time ({unit})\" 0 --> {yMax:G}"));
        sb.AppendLine(string.Create(CultureInfo.InvariantCulture, $"    bar [{values}]"));
        sb.AppendLine("```");
    }

    private static string ShortScenarioTitle(string typeName)
    {
        return typeName switch
        {
            "SmallTempBufferBenchmarks" => "Small Temp Buffer",
            "LargeTransientBufferBenchmarks" => "Large Transient Buffer",
            "OwnedReturnBufferBenchmarks" => "Owned Return Buffer",
            "GrowingStreamBenchmarks" => "Growing Stream Writer",
            "BatchSmallBuffersBenchmarks" => "500 Small Buffers Batch",
            _ => typeName
        };
    }

    private static string ShortChartLabel(string methodName)
    {
        return methodName switch
        {
            "RawNativeMemory" => "Raw Native",
            "NativeBlockClass" => "NativeBlock",
            "ManagedNewArray" => "new byte[]",
            "ArrayPoolRentReturn" => "ArrayPool",
            "SpanOwnerAllocate" => "SpanOwner",
            "StackAllocSpan" => "stackalloc",
            "RawNativeMemoryAlloc" => "Native Alloc",
            "RawNativeMemoryAllocZeroed" => "Native Zeroed",
            "ManagedNewArrayNaive" => "new byte[]",
            "ManagedUninitializedArray" => "GC.AllocUninit",
            "MemoryPoolIMemoryOwner" => "MemoryPool",
            "ReturnNativeBlock" => "NativeBlock",
            "ReturnByteArrayZeroed" => "new byte[]",
            "ReturnByteArrayUninitialized" => "GC.AllocUninit",
            "ReturnMemoryOwner" => "MemoryOwner",
            "NativeBlockStreamExponential" => "NativeStream",
            "MemoryStreamToArray" => "MemStream.ToArr",
            "MemoryStreamTryGetBuffer" => "MemStream.Span",
            "ArrayPoolBufferWriterDirectly" => "ArrayPoolWriter",
            "ListOfNativeBlocks" => "NativeBlock x500",
            "ListOfByteArraysPerItemStream" => "500x MemStream",
            "ListOfByteArraysReusableStream" => "1x MemStream",
            "SafePoolRanges" => "Pool+Ranges",
            _ => methodName
        };
    }

    private static double ComputeNiceCeiling(double value)
    {
        if (value <= 0)
        {
            return 10;
        }

        double padded = value * 1.15;
        double magnitude = Math.Pow(10, Math.Floor(Math.Log10(padded)));
        double normalized = padded / magnitude;
        double niceNormalized = normalized switch
        {
            <= 1.2 => 1.2,
            <= 1.5 => 1.5,
            <= 2.0 => 2.0,
            <= 2.5 => 2.5,
            <= 3.0 => 3.0,
            <= 4.0 => 4.0,
            <= 5.0 => 5.0,
            <= 6.0 => 6.0,
            <= 8.0 => 8.0,
            _ => 10.0
        };

        return Math.Round(niceNormalized * magnitude, 4);
    }

    private static long ExtractFirstNumber(string parameters)
    {
        int eq = parameters.IndexOf('=', StringComparison.Ordinal);
        if (eq >= 0 && long.TryParse(parameters[(eq + 1)..].Trim(), CultureInfo.InvariantCulture, out long value))
        {
            return value;
        }

        return 0L;
    }

    private static string FormatParameterLabel(string parameters)
    {
        if (string.IsNullOrWhiteSpace(parameters))
        {
            return "Default";
        }

        int eq = parameters.IndexOf('=', StringComparison.Ordinal);
        if (eq < 0)
        {
            return parameters;
        }

        string name = parameters[..eq].Trim();
        string raw = parameters[(eq + 1)..].Trim();
        if (!long.TryParse(raw, CultureInfo.InvariantCulture, out long value))
        {
            return parameters;
        }

        if (name.Contains("Size", StringComparison.OrdinalIgnoreCase))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{name} = {FormatBytesExact(value)}");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{name} = {value}");
    }

    private static string FormatBytesExact(long bytes)
    {
        return bytes switch
        {
            >= 1024 * 1024 when bytes % (1024 * 1024) == 0 =>
                string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024 * 1024)} MB"),
            >= 1024 when bytes % 1024 == 0 =>
                string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
        };
    }

    private static string FormatDuration(double ns)
    {
        return ns switch
        {
            >= 1_000_000d => string.Create(CultureInfo.InvariantCulture, $"{ns / 1_000_000d:F2} ms"),
            >= 1_000d => string.Create(CultureInfo.InvariantCulture, $"{ns / 1_000d:F2} us"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{ns:F2} ns")
        };
    }

    private static string FormatBytes(long bytes)
    {
        return bytes switch
        {
            >= 1024L * 1024L => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024d * 1024d):F2} MB"),
            >= 1024L => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024d:F2} KB"),
            _ => string.Create(CultureInfo.InvariantCulture, $"{bytes} B")
        };
    }

    private static string FormatGen(double collectionsPer1k)
    {
        return collectionsPer1k <= 0.00005d
            ? "-"
            : string.Create(CultureInfo.InvariantCulture, $"{collectionsPer1k:F4}");
    }

    private static string GetString(JsonElement el, string propertyName)
    {
        return el.TryGetProperty(propertyName, out JsonElement prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;
    }

    private static double GetDoubleOrZero(JsonElement el, string propertyName)
    {
        return TryGetFiniteDouble(el, propertyName, out double value) ? value : 0d;
    }

    private static bool TryGetFiniteDouble(JsonElement el, string propertyName, out double value)
    {
        if (el.TryGetProperty(propertyName, out JsonElement prop)
            && prop.ValueKind == JsonValueKind.Number
            && prop.TryGetDouble(out double parsed)
            && double.IsFinite(parsed))
        {
            value = parsed;
            return true;
        }

        value = 0d;
        return false;
    }

    private sealed record ScenarioMeta(int Order, string Title, string Summary);

    private sealed record HostMeta(
        string OsVersion,
        string ProcessorName,
        string Architecture,
        string RuntimeVersion,
        string BenchmarkDotNetVersion,
        bool HasAttachedDebugger);

    private sealed record BenchmarkRow(
        string TypeName,
        string MethodName,
        string DisplayName,
        string Parameters,
        double MeanNs,
        double ErrorNs,
        long? AllocatedBytes,
        double Gen0Per1k,
        double Gen1Per1k,
        double Gen2Per1k);
}
