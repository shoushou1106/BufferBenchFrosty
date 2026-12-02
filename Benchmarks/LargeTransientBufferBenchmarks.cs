using System.Buffers;
using System.Runtime.InteropServices;

using BenchmarkDotNet.Attributes;

using CommunityToolkit.HighPerformance.Buffers;

namespace BufferBenchFrosty.Benchmarks;

/// <summary>
///     Scenario 2 - Large transient working buffers
/// </summary>
[BenchmarkCategory("LargeTransient")]
public class LargeTransientBufferBenchmarks
{
    private byte[] _source = [];
    private byte[] _xorKey = [];

    // 64 KB, 1 MB, 16 MB
    [Params(65_536, 1_048_576, 16_777_216)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _source = WorkloadHelpers.CreateDeterministicBytes(Size, seed: 46);
        _xorKey = WorkloadHelpers.CreateDeterministicBytes(16, seed: 10086);
    }

    [Benchmark(Baseline = true, Description = "Raw NativeMemory.Alloc (Uninitialized)")]
    public unsafe int RawNativeMemoryAlloc()
    {
        byte* ptr = (byte*)NativeMemory.Alloc((nuint)Size);
        try
        {
            Span<byte> buffer = new(ptr, Size);
            return WorkloadHelpers.CopyTransformAndSampleHash(_source, buffer, _xorKey);
        }
        finally
        {
            NativeMemory.Free(ptr);
        }
    }

    [Benchmark(Description = "Raw NativeMemory.AllocZeroed")]
    public unsafe int RawNativeMemoryAllocZeroed()
    {
        byte* ptr = (byte*)NativeMemory.AllocZeroed((nuint)Size);
        try
        {
            Span<byte> buffer = new(ptr, Size);
            return WorkloadHelpers.CopyTransformAndSampleHash(_source, buffer, _xorKey);
        }
        finally
        {
            NativeMemory.Free(ptr);
        }
    }

    [Benchmark(Description = "new byte[N] (unpooled LOH)")]
    public int ManagedNewArrayNaive()
    {
        byte[] buffer = new byte[Size];
        return WorkloadHelpers.CopyTransformAndSampleHash(_source, buffer, _xorKey);
    }

    [Benchmark(Description = "GC.AllocateUninitializedArray<byte>")]
    public int ManagedUninitializedArray()
    {
        byte[] buffer = GC.AllocateUninitializedArray<byte>(Size);
        return WorkloadHelpers.CopyTransformAndSampleHash(_source, buffer, _xorKey);
    }

    [Benchmark(Description = "ArrayPool<byte>.Shared (BCL)")]
    public int ArrayPoolRentReturn()
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(Size);
        try
        {
            // ArrayPool may return an array larger than requested, slice to the exact logical size.
            Span<byte> buffer = rented.AsSpan(0, Size);
            return WorkloadHelpers.CopyTransformAndSampleHash(_source, buffer, _xorKey);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [Benchmark(Description = "MemoryPool<byte>.Shared (BCL IMemoryOwner)")]
    public int MemoryPoolIMemoryOwner()
    {
        using IMemoryOwner<byte> owner = MemoryPool<byte>.Shared.Rent(Size);
        Span<byte> buffer = owner.Memory.Span[..Size];
        return WorkloadHelpers.CopyTransformAndSampleHash(_source, buffer, _xorKey);
    }

    [Benchmark(Description = "SpanOwner<byte> (CommunityToolkit)")]
    public int SpanOwnerAllocate()
    {
        // That is... actually easy.
        using SpanOwner<byte> owner = SpanOwner<byte>.Allocate(Size);
        return WorkloadHelpers.CopyTransformAndSampleHash(_source, owner.Span, _xorKey);
    }
}
