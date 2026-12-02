using System.Buffers;

using BenchmarkDotNet.Attributes;

using BufferBenchFrosty.Buffers;

using CommunityToolkit.HighPerformance.Buffers;

namespace BufferBenchFrosty.Benchmarks;

/// <summary>
///     Scenario 4 - Unknown size sequential write into growing buffer
/// </summary>
[BenchmarkCategory("GrowingStream")]
public class GrowingStreamBenchmarks
{
    private const int ChunkSize = 256;
    private const int InitialCapacity = 256;

    private byte[] _chunk = [];
    private int _chunkCount;

    // 4 KB, 256 KB, 4 MB
    [Params(4_096, 262_144, 4_194_304)]
    public int TotalSize { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        _chunk = WorkloadHelpers.CreateDeterministicBytes(ChunkSize, seed: 1106);
        _chunkCount = TotalSize / ChunkSize;
    }

    [Benchmark(Baseline = true, Description = "NativeBlockStream (2x Realloc, no copy)")]
    public int NativeBlockStreamExponential()
    {
        using NativeBlockStream stream = new(InitialCapacity);
        ReadOnlySpan<byte> chunk = _chunk;
        for (int i = 0; i < _chunkCount; i++)
        {
            stream.Write(chunk);
        }

        return WorkloadHelpers.SampleChecksum(stream.WrittenSpan);
    }

    [Benchmark(Description = "MemoryStream.ToArray (copy)")]
    public int MemoryStreamToArray()
    {
        using MemoryStream stream = new(InitialCapacity);
        ReadOnlySpan<byte> chunk = _chunk;
        for (int i = 0; i < _chunkCount; i++)
        {
            stream.Write(chunk);
        }

        return WorkloadHelpers.SampleChecksum(stream.ToArray()); // ToArray() copy the data
    }

    [Benchmark(Description = "MemoryStream.TryGetBuffer (no copy)")]
    public int MemoryStreamTryGetBuffer()
    {
        using MemoryStream stream = new(InitialCapacity);
        ReadOnlySpan<byte> chunk = _chunk;
        for (int i = 0; i < _chunkCount; i++)
        {
            stream.Write(chunk);
        }

        if (!stream.TryGetBuffer(out ArraySegment<byte> segment))
        {
            throw new InvalidOperationException("MemoryStream buffer was not exposable.");
        }

        return WorkloadHelpers.SampleChecksum(segment.AsSpan());
    }

    [Benchmark(Description = "ArrayPoolBufferWriter<byte> (no copy)")]
    public int ArrayPoolBufferWriterDirectly()
    {
        using ArrayPoolBufferWriter<byte> writer = new(InitialCapacity);
        ReadOnlySpan<byte> chunk = _chunk;
        for (int i = 0; i < _chunkCount; i++)
        {
            writer.Write(chunk);
        }

        return WorkloadHelpers.SampleChecksum(writer.WrittenSpan);
    }
}
