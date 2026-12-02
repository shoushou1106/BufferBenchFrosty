# .NET 11 NativeMemory vs Managed & Pooled Buffers — Benchmark Report

> Generated directly from BenchmarkDotNet `*-report-full.json` artifacts. Renders natively in **Obsidian (1.5+)** and **GitHub**.

## Test Environment

| Property        | Value                               |
| --------------- | ----------------------------------- |
| OS              | Windows 11 (10.0.26300.10075)       |
| CPU             | AMD Ryzen 7 9800X3D (X64)           |
| RAM             | 2x32GB DDR5-6000 CL26               |
| Runtime         | .NET 11.0.0 (11.0.0, 11.0.26.53018) |
| BenchmarkDotNet | 0.16.0-preview.2                    |

> [!NOTE]
> BenchmarkDotNet's `Managed Allocated` column only tracks GC heap allocations (`NativeMemory` allocates off-heap and shows `0 B`). See the Rider dotMemory and dotTrace captures below for managed allocation breakdown and OS-level kernel/page-fault costs.

## Stress Workload & Profiler Captures (50,000 Rounds)

All three modes execute the same mixed workload (`8x 128 B + 2x 64 KB + 32 KB growing stream + 2 MB / 10 rounds`, single-threaded) on the Windows 11 9800X3D machine above and verify bit-identical checksums (`0x00000065`).

### Unprofiled Timing & GC Telemetry (`dotnet run -c Release -- --stress --rounds 50000`)

| Mode | Elapsed (ms) | Ratio vs Native | Managed Allocated | GC Gen0/1/2 | Live Managed Heap | OS Working Set |
|------|-------------:|----------------:|------------------:|------------:|------------------:|---------------:|
| `native` | 1,448.4 | **1.00x** (baseline) | 1.91 MB (off-heap hidden) | 0 / 0 / 0 | 4.35 MB | 34.42 MB |
| `naive` | 1,078.5 | 0.74x | 20.51 GB | 1894 / 1665 / 1665 | 46.82 MB | 93.99 MB |
| `pooled` | **639.7** | **0.44x (2.26x faster)** | **2.10 MB** (`0 B` `Byte[]`) | **0 / 0 / 0** | **6.67 MB** | 88.55 MB* |

> \* In `--mode all`, `pooled` runs immediately after `naive` inside the same process, so `OS Working Set` (`88.55 MB`) includes physical pages not yet trimmed from `naive` (`93.99 MB`). `Live Managed Heap` drops straight back to `6.67 MB` (+2.32 MB over `native`'s `4.35 MB` for the warmed `ArrayPool` buffers).

### dotMemory — Managed Allocations (50,000 rounds)

Captured separately per mode (`--stress --mode native/naive/pooled --rounds 50000 --pause`, scoped to `StressRunner.Run*(...)`). For `naive`, `RunNaiveManaged` directly allocates `15.93 GB` of `Byte[]`, while the remaining `4.57 GB` of the `20.51 GB` total is allocated inside `MemoryStream.Write` / `ToArray`.

| Native (`--mode native`) | Naive Managed (`--mode naive`) | Pooled Managed (`--mode pooled`) |
| :---: | :---: | :---: |
| ![dotMemory native](docs/profiler/dotmemory_round50000_native.png) | ![dotMemory naive](docs/profiler/dotmemory_round50000_naive.png) | ![dotMemory pooled](docs/profiler/dotmemory_round50000_pooled.png) |
| `1.91 MB` wrappers (off-heap `NativeMemory` hidden) | `15.93 GB` `Byte[]` + `3.05 MB` `MemoryStream` | `2.10 MB` wrappers only · **`0 B` `Byte[]`** |

### dotTrace Timeline — Flame Graph & Hotspots (50,000 rounds)

> [!NOTE]
> Under dotTrace Timeline, ETW tracing logs every GC event (`naive` triggers 1,665 Gen2 collections), which adds significant observer overhead (`KeExpandKernelStackAndCalloutInternal` / `EtwpTrace`) to `naive` (`2,794 ms` profiled vs `1,078.5 ms` unprofiled). `native` (`1,628 ms` vs `1,448.4 ms`) and `pooled` (`642 ms` vs `639.7 ms`) trigger zero GC collections and are minimally affected. Use the unprofiled table above for wall-clock timing and the flame graphs below to see where time goes (`KiPageFault` / `NtFreeVirtualMemory` vs `[GC Wait]` vs pure `memcpy`).

#### Native (`--mode native`) — 1,628 ms profiled (1,448.4 ms unprofiled)

![dotTrace native](docs/profiler/dottrace_round50000_native.png)

#### Naive Managed (`--mode naive`) — 2,794 ms profiled (1,078.5 ms unprofiled)

![dotTrace naive](docs/profiler/dottrace_round50000_naive.png)

#### Pooled Managed (`--mode pooled`) — 642 ms profiled (639.7 ms unprofiled · 2.26x faster than Native)

![dotTrace pooled](docs/profiler/dottrace_round50000_pooled.png)

## Scenario 1: Small Temporary Scratch Buffers (32 B / 256 B)

Models fixed-size string decoding and header checks. Compares raw `NativeMemory.Alloc+Free`, class-wrapped `NativeBlock<byte>`, Gen0 `new byte[]`, `ArrayPool<byte>.Shared`, `SpanOwner<byte>` (`CommunityToolkit.HighPerformance`), and `stackalloc + Span<byte>`.

### Size = 32 B

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Raw NativeMemory (Alloc+Free) | 35.89 ns | ±0.52 ns | **1.00x** (baseline) | - | - | - | 0 B |
| NativeBlock<byte> (class wrapper) | 36.78 ns | ±0.73 ns | 1.02x | 0.0006 | - | - | 32 B |
| new byte[N] (Gen0) | 11.60 ns | ±0.14 ns | 0.32x | 0.0011 | - | - | 56 B |
| ArrayPool<byte>.Shared | 13.67 ns | ±0.08 ns | 0.38x | - | - | - | 0 B |
| SpanOwner<byte> (CommunityToolkit) | 14.61 ns | ±0.17 ns | 0.41x | - | - | - | 0 B |
| stackalloc + Span<byte> | 8.08 ns | ±0.07 ns | 0.23x | - | - | - | 0 B |

```mermaid
xychart-beta
    title "Small Temp Buffer (Size = 32 B) - Lower is Faster"
    x-axis ["Raw Native", "NativeBlock", "new byte[]", "ArrayPool", "SpanOwner", "stackalloc"]
    y-axis "Mean Time (ns)" 0 --> 50
    bar [35.89, 36.78, 11.60, 13.67, 14.61, 8.08]
```

### Size = 256 B

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Raw NativeMemory (Alloc+Free) | 63.72 ns | ±0.68 ns | **1.00x** (baseline) | - | - | - | 0 B |
| NativeBlock<byte> (class wrapper) | 63.87 ns | ±0.76 ns | 1.00x | 0.0006 | - | - | 32 B |
| new byte[N] (Gen0) | 40.99 ns | ±0.55 ns | 0.64x | 0.0055 | - | - | 280 B |
| ArrayPool<byte>.Shared | 42.00 ns | ±0.46 ns | 0.66x | - | - | - | 0 B |
| SpanOwner<byte> (CommunityToolkit) | 45.66 ns | ±0.48 ns | 0.72x | - | - | - | 0 B |
| stackalloc + Span<byte> | 35.77 ns | ±0.28 ns | 0.56x | - | - | - | 0 B |

```mermaid
xychart-beta
    title "Small Temp Buffer (Size = 256 B) - Lower is Faster"
    x-axis ["Raw Native", "NativeBlock", "new byte[]", "ArrayPool", "SpanOwner", "stackalloc"]
    y-axis "Mean Time (ns)" 0 --> 80
    bar [63.72, 63.87, 40.99, 42.00, 45.66, 35.77]
```

## Scenario 2: Large Transient Buffers (64 KB / 1 MB / 16 MB)

Models block decompression and memory scanning across the 85 KB LOH threshold and OS virtual-memory thresholds. Compares raw `NativeMemory` against unpooled managed arrays, BCL `ArrayPool`/`MemoryPool`, and `SpanOwner<byte>`.

### Size = 64 KB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Raw NativeMemory.Alloc (Uninitialized) | 1.26 us | ±15.94 ns | **1.00x** (baseline) | - | - | - | 0 B |
| Raw NativeMemory.AllocZeroed | 1.55 us | ±23.77 ns | 1.24x | - | - | - | 0 B |
| new byte[N] (unpooled LOH) | 1.78 us | ±26.91 ns | 1.41x | 1.3008 | - | - | 64.02 KB |
| GC.AllocateUninitializedArray<byte> | 1.59 us | ±23.52 ns | 1.27x | 1.3008 | - | - | 64.02 KB |
| ArrayPool<byte>.Shared (BCL) | 1.19 us | ±7.24 ns | 0.94x | - | - | - | 0 B |
| MemoryPool<byte>.Shared (BCL IMemoryOwner) | 1.19 us | ±1.72 ns | 0.94x | - | - | - | 24 B |
| SpanOwner<byte> (CommunityToolkit) | 1.19 us | ±1.14 ns | 0.94x | - | - | - | 0 B |

```mermaid
xychart-beta
    title "Large Transient Buffer (Size = 64 KB) - Lower is Faster"
    x-axis ["Native Alloc", "Native Zeroed", "new byte[]", "GC.AllocUninit", "ArrayPool", "MemoryPool", "SpanOwner"]
    y-axis "Mean Time (us)" 0 --> 2.5
    bar [1.26, 1.55, 1.78, 1.59, 1.19, 1.19, 1.19]
```

### Size = 1 MB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Raw NativeMemory.Alloc (Uninitialized) | 133.16 us | ±1.83 us | **1.00x** (baseline) | - | - | - | 0 B |
| Raw NativeMemory.AllocZeroed | 148.78 us | ±2.87 us | 1.12x | - | - | - | 0 B |
| new byte[N] (unpooled LOH) | 43.08 us | ±658.02 ns | 0.32x | 174.3164 | 174.3164 | 174.3164 | 1.00 MB |
| GC.AllocateUninitializedArray<byte> | 36.73 us | ±521.01 ns | 0.28x | 170.1050 | 170.1050 | 170.1050 | 1.00 MB |
| ArrayPool<byte>.Shared (BCL) | 15.42 us | ±275.80 ns | 0.12x | - | - | - | 0 B |
| MemoryPool<byte>.Shared (BCL IMemoryOwner) | 15.36 us | ±182.88 ns | 0.12x | - | - | - | 24 B |
| SpanOwner<byte> (CommunityToolkit) | 15.43 us | ±34.41 ns | 0.12x | - | - | - | 0 B |

```mermaid
xychart-beta
    title "Large Transient Buffer (Size = 1 MB) - Lower is Faster"
    x-axis ["Native Alloc", "Native Zeroed", "new byte[]", "GC.AllocUninit", "ArrayPool", "MemoryPool", "SpanOwner"]
    y-axis "Mean Time (us)" 0 --> 200
    bar [133.16, 148.78, 43.08, 36.73, 15.42, 15.36, 15.43]
```

### Size = 16 MB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Raw NativeMemory.Alloc (Uninitialized) | 1.79 ms | ±4.57 us | **1.00x** (baseline) | - | - | - | 0 B |
| Raw NativeMemory.AllocZeroed | 1.78 ms | ±21.44 us | 1.00x | - | - | - | 0 B |
| new byte[N] (unpooled LOH) | 922.77 us | ±4.77 us | 0.52x | 398.4375 | 398.4375 | 398.4375 | 16.00 MB |
| GC.AllocateUninitializedArray<byte> | 677.89 us | ±2.79 us | 0.38x | 398.4375 | 398.4375 | 398.4375 | 16.00 MB |
| ArrayPool<byte>.Shared (BCL) | 651.86 us | ±6.83 us | 0.37x | - | - | - | 0 B |
| MemoryPool<byte>.Shared (BCL IMemoryOwner) | 652.48 us | ±7.93 us | 0.37x | - | - | - | 24 B |
| SpanOwner<byte> (CommunityToolkit) | 652.37 us | ±8.79 us | 0.37x | - | - | - | 0 B |

```mermaid
xychart-beta
    title "Large Transient Buffer (Size = 16 MB) - Lower is Faster"
    x-axis ["Native Alloc", "Native Zeroed", "new byte[]", "GC.AllocUninit", "ArrayPool", "MemoryPool", "SpanOwner"]
    y-axis "Mean Time (ms)" 0 --> 2.5
    bar [1.79, 1.78, 0.92, 0.68, 0.65, 0.65, 0.65]
```

## Scenario 3: Returning an Owned Buffer Across an API Boundary

Models producer APIs that allocate a payload and return ownership to the caller. Compares `NativeBlock<byte>`, `byte[]`, `GC.AllocateUninitializedArray<byte>`, and `MemoryOwner<byte>` (`CommunityToolkit.HighPerformance`, implements `IMemoryOwner<byte>`).

### Size = 4 KB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Return NativeBlock<byte> (using) | 67.41 ns | ±1.00 ns | **1.00x** (baseline) | 0.0006 | - | - | 32 B |
| Return byte[] (new byte[n]) | 86.06 ns | ±1.08 ns | 1.28x | 0.0820 | - | - | 4.02 KB |
| Return byte[] (AllocateUninitialized) | 78.89 ns | ±1.16 ns | 1.17x | 0.0818 | - | - | 4.02 KB |
| Return MemoryOwner<byte> (CommunityToolkit) | 46.87 ns | ±0.66 ns | 0.70x | 0.0008 | - | - | 40 B |

```mermaid
xychart-beta
    title "Owned Return Buffer (Size = 4 KB) - Lower is Faster"
    x-axis ["NativeBlock", "new byte[]", "GC.AllocUninit", "MemoryOwner"]
    y-axis "Mean Time (ns)" 0 --> 100
    bar [67.41, 86.06, 78.89, 46.87]
```

### Size = 64 KB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Return NativeBlock<byte> (using) | 664.76 ns | ±9.76 ns | **1.00x** (baseline) | - | - | - | 32 B |
| Return byte[] (new byte[n]) | 1.04 us | ±15.26 ns | 1.57x | 1.3008 | - | - | 64.02 KB |
| Return byte[] (AllocateUninitialized) | 995.16 ns | ±9.49 ns | 1.50x | 1.3008 | - | - | 64.02 KB |
| Return MemoryOwner<byte> (CommunityToolkit) | 600.87 ns | ±7.66 ns | 0.90x | - | - | - | 40 B |

```mermaid
xychart-beta
    title "Owned Return Buffer (Size = 64 KB) - Lower is Faster"
    x-axis ["NativeBlock", "new byte[]", "GC.AllocUninit", "MemoryOwner"]
    y-axis "Mean Time (us)" 0 --> 1.2
    bar [0.66, 1.04, 1.00, 0.60]
```

### Size = 1 MB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| Return NativeBlock<byte> (using) | 131.84 us | ±1.35 us | **1.00x** (baseline) | - | - | - | 32 B |
| Return byte[] (new byte[n]) | 40.34 us | ±442.50 ns | 0.31x | 171.6309 | 171.6309 | 171.6309 | 1.00 MB |
| Return byte[] (AllocateUninitialized) | 35.53 us | ±493.11 ns | 0.27x | 168.6401 | 168.6401 | 168.6401 | 1.00 MB |
| Return MemoryOwner<byte> (CommunityToolkit) | 14.14 us | ±175.60 ns | 0.11x | - | - | - | 40 B |

```mermaid
xychart-beta
    title "Owned Return Buffer (Size = 1 MB) - Lower is Faster"
    x-axis ["NativeBlock", "new byte[]", "GC.AllocUninit", "MemoryOwner"]
    y-axis "Mean Time (us)" 0 --> 200
    bar [131.84, 40.34, 35.53, 14.14]
```

## Scenario 4: Growing Sequential Writer (Unknown Final Size)

Models dynamic writing when total output length is unknown upfront. Compares 2x exponential `NativeBlockStream` (`NativeMemory.Realloc`) against `MemoryStream` and `ArrayPoolBufferWriter<byte>` (`CommunityToolkit.HighPerformance`), all initialized at 256 B.

### TotalSize = 4 KB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| NativeBlockStream (2x Realloc, no copy) | 252.08 ns | ±3.14 ns | **1.00x** (baseline) | 0.0005 | - | - | 40 B |
| MemoryStream.ToArray (copy) | 287.95 ns | ±3.14 ns | 1.14x | 0.2437 | 0.0038 | - | 11.95 KB |
| MemoryStream.TryGetBuffer (no copy) | 202.63 ns | ±2.92 ns | 0.80x | 0.1616 | 0.0026 | - | 7.93 KB |
| ArrayPoolBufferWriter<byte> (no copy) | 129.67 ns | ±1.59 ns | 0.51x | 0.0007 | - | - | 40 B |

```mermaid
xychart-beta
    title "Growing Stream Writer (TotalSize = 4 KB) - Lower is Faster"
    x-axis ["NativeStream", "MemStream.ToArr", "MemStream.Span", "ArrayPoolWriter"]
    y-axis "Mean Time (ns)" 0 --> 400
    bar [252.08, 287.95, 202.63, 129.67]
```

### TotalSize = 256 KB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| NativeBlockStream (2x Realloc, no copy) | 8.09 us | ±876.64 ns | **1.00x** (baseline) | - | - | - | 40 B |
| MemoryStream.ToArray (copy) | 133.69 us | ±1.94 us | 16.52x | 199.9512 | 199.9512 | 199.9512 | 768.22 KB |
| MemoryStream.TryGetBuffer (no copy) | 83.22 us | ±895.36 ns | 10.29x | 124.8779 | 124.8779 | 124.8779 | 512.15 KB |
| ArrayPoolBufferWriter<byte> (no copy) | 6.45 us | ±89.28 ns | 0.80x | - | - | - | 40 B |

```mermaid
xychart-beta
    title "Growing Stream Writer (TotalSize = 256 KB) - Lower is Faster"
    x-axis ["NativeStream", "MemStream.ToArr", "MemStream.Span", "ArrayPoolWriter"]
    y-axis "Mean Time (us)" 0 --> 200
    bar [8.09, 133.69, 83.22, 6.45]
```

### TotalSize = 4 MB

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| NativeBlockStream (2x Realloc, no copy) | 854.95 us | ±13.84 us | **1.00x** (baseline) | - | - | - | 40 B |
| MemoryStream.ToArray (copy) | 1.31 ms | ±20.36 us | 1.53x | 888.6719 | 888.6719 | 888.6719 | 12.00 MB |
| MemoryStream.TryGetBuffer (no copy) | 483.18 us | ±10.63 us | 0.57x | 1002.4414 | 1000.0000 | 1000.0000 | 8.00 MB |
| ArrayPoolBufferWriter<byte> (no copy) | 172.69 us | ±2.39 us | 0.20x | - | - | - | 40 B |

```mermaid
xychart-beta
    title "Growing Stream Writer (TotalSize = 4 MB) - Lower is Faster"
    x-axis ["NativeStream", "MemStream.ToArr", "MemStream.Span", "ArrayPoolWriter"]
    y-axis "Mean Time (ms)" 0 --> 2
    bar [0.85, 1.31, 0.48, 0.17]
```

## Scenario 5: Holding 500 Small Variable-Sized Buffers Simultaneously

Models serializers holding 500 small variable-length arrays (16–512 B) alive before emitting them sequentially. Compares `List<NativeBlock<byte>>`, `List<byte[]>`, and a pooled continuous buffer (`ArrayPoolBufferWriter<byte>` + `SpanOwner`).

### ItemCount = 500

| Method | Mean | Error | Ratio vs Native | Gen0/1k | Gen1/1k | Gen2/1k | Managed Allocated |
|--------|-----:|------:|----------------:|--------:|--------:|--------:|------------------:|
| List<NativeBlock<byte>> (500 Alloc+Free) | 24.18 us | ±227.37 ns | **1.00x** (baseline) | 0.3967 | - | - | 19.59 KB |
| List<byte[]> (per-item MemoryStream) | 14.40 us | ±154.06 ns | 0.60x | 7.0496 | 2.4567 | - | 345.48 KB |
| List<byte[]> (1 reused MemoryStream) | 9.88 us | ±139.66 ns | 0.41x | 2.9755 | 1.0986 | - | 146.02 KB |
| Pool (ArrayPoolBufferWriter + SpanOwner) | 2.94 us | ±35.67 ns | 0.12x | - | - | - | 40 B |

```mermaid
xychart-beta
    title "500 Small Buffers Batch (ItemCount = 500) - Lower is Faster"
    x-axis ["NativeBlock x500", "500x MemStream", "1x MemStream", "Pool+Ranges"]
    y-axis "Mean Time (us)" 0 --> 30
    bar [24.18, 14.40, 9.88, 2.94]
```

