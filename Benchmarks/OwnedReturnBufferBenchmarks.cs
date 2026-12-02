using System.Runtime.CompilerServices;

using BenchmarkDotNet.Attributes;

using BufferBenchFrosty.Buffers;

using CommunityToolkit.HighPerformance.Buffers;

namespace BufferBenchFrosty.Benchmarks;

/// <summary>
///     Scenario 3 - Returning an owned buffer across a method boundary
/// </summary>
/// <remarks>
///     RyuJIT so smart that we have to fool it by splitting to MethodImpl.
/// </remarks>
[BenchmarkCategory("OwnedReturn")]
public class OwnedReturnBufferBenchmarks
{
    private byte[] _source = [];

    // 4 KB, 64 KB, 1 MB
    [Params(4_096, 65_536, 1_048_576)]
    public int Size { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _source = WorkloadHelpers.CreateDeterministicBytes(Size, seed: 2015);
    }

    [Benchmark(Baseline = true, Description = "Return NativeBlock<byte> (using)")]
    public int ReturnNativeBlock()
    {
        using NativeBlock<byte> data = ProduceNativeBlock();
        return WorkloadHelpers.SampleChecksum(data.AsReadOnlySpan());
    }   

    [MethodImpl(MethodImplOptions.NoInlining)]
    private NativeBlock<byte> ProduceNativeBlock()
    {
        NativeBlock<byte> block = NativeBlock<byte>.CreateUninitialized(Size);
        _source.CopyTo(block.AsSpan());
        return block;
    }
    
    [Benchmark(Description = "Return byte[] (new byte[n])")]
    public int ReturnByteArrayZeroed()
    {
        byte[] data = ProduceZeroedByteArray();
        return WorkloadHelpers.SampleChecksum(data);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private byte[] ProduceZeroedByteArray()
    {
        byte[] buffer = new byte[Size];
        _source.CopyTo(buffer);
        return buffer;
    }
    
    [Benchmark(Description = "Return byte[] (AllocateUninitialized)")]
    public int ReturnByteArrayUninitialized()
    {
        byte[] data = ProduceUninitializedByteArray();
        return WorkloadHelpers.SampleChecksum(data);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private byte[] ProduceUninitializedByteArray()
    {
        byte[] buffer = GC.AllocateUninitializedArray<byte>(Size);
        _source.CopyTo(buffer);
        return buffer;
    }
    
    [Benchmark(Description = "Return MemoryOwner<byte> (CommunityToolkit)")]
    public int ReturnMemoryOwner()
    {
        using MemoryOwner<byte> data = ProduceMemoryOwner();
        return WorkloadHelpers.SampleChecksum(data.Span);
    }
    
    [MethodImpl(MethodImplOptions.NoInlining)]
    private MemoryOwner<byte> ProduceMemoryOwner()
    {
        MemoryOwner<byte> owner = MemoryOwner<byte>.Allocate(Size);
        _source.CopyTo(owner.Span);
        return owner;
    }
}
