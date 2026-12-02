using System.Buffers;
using System.Runtime.InteropServices;

using BenchmarkDotNet.Attributes;

using BufferBenchFrosty.Buffers;

using CommunityToolkit.HighPerformance.Buffers;

namespace BufferBenchFrosty.Benchmarks;

/// <summary>
///     Scenario 1 - Frequent small temporary scratch buffers
/// </summary>
[BenchmarkCategory("SmallTemp")]
public class SmallTempBufferBenchmarks
{
    private byte[] _source = [];

    // 32 B / 256 B
    [Params(32, 256)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _source = WorkloadHelpers.CreateNullPaddedAscii(Size, seed: 14);
    }

    [Benchmark(Baseline = true, Description = "Raw NativeMemory (Alloc+Free)")]
    public unsafe int RawNativeMemory()
    {
        byte* ptr = (byte*)NativeMemory.Alloc((nuint)Size);
        try
        {
            Span<byte> buffer = new(ptr, Size);
            _source.CopyTo(buffer);
            return WorkloadHelpers.TrimAndHashSmall(buffer);
        }
        finally
        {
            NativeMemory.Free(ptr);
        }
    }

    [Benchmark(Description = "NativeBlock<byte> (class wrapper)")]
    public int NativeBlockClass()
    {
        using NativeBlock<byte> block = NativeBlock<byte>.CreateUninitialized(Size);
        Span<byte> buffer = block.AsSpan();
        _source.CopyTo(buffer);
        return WorkloadHelpers.TrimAndHashSmall(buffer);
    }

    [Benchmark(Description = "new byte[N] (Gen0)")]
    public int ManagedNewArray()
    {
        byte[] buffer = new byte[Size];
        _source.CopyTo(buffer);
        return WorkloadHelpers.TrimAndHashSmall(buffer);
    }

    [Benchmark(Description = "ArrayPool<byte>.Shared")]
    public int ArrayPoolRentReturn()
    {
        byte[] rented = ArrayPool<byte>.Shared.Rent(Size);
        try
        {
            Span<byte> buffer = rented.AsSpan(0, Size);
            _source.CopyTo(buffer);
            return WorkloadHelpers.TrimAndHashSmall(buffer);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    [Benchmark(Description = "SpanOwner<byte> (CommunityToolkit)")]
    public int SpanOwnerAllocate()
    {
        using SpanOwner<byte> owner = SpanOwner<byte>.Allocate(Size);
        Span<byte> buffer = owner.Span;
        _source.CopyTo(buffer);
        return WorkloadHelpers.TrimAndHashSmall(buffer);
    }

    [Benchmark(Description = "stackalloc + Span<byte>")]
    public int StackAllocSpan()
    {
        Span<byte> buffer = stackalloc byte[Size];
        _source.CopyTo(buffer);
        return WorkloadHelpers.TrimAndHashSmall(buffer);
    }
}
