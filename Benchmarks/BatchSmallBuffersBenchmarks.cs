using System.Buffers;

using BenchmarkDotNet.Attributes;

using BufferBenchFrosty.Buffers;

using CommunityToolkit.HighPerformance.Buffers;

namespace BufferBenchFrosty.Benchmarks;

/// <summary>
///     Scenario 5 - 500 small, variable size buffers
/// </summary>
[BenchmarkCategory("BatchSmall")]
public class BatchSmallBuffersBenchmarks
{
    private byte[][] _payloads = [];
    
    [Params(500)]
    public int ItemCount { get; set; }

    [GlobalSetup]
    public void Setup()
    {
        Random rng = new(114514);
        _payloads = new byte[ItemCount][];
        for (int i = 0; i < ItemCount; i++)
        {
            int length = rng.Next(16, 513);
            byte[] item = new byte[length];
            rng.NextBytes(item);
            _payloads[i] = item;
        }
    }

    [Benchmark(Baseline = true, Description = "List<NativeBlock<byte>> (500 Alloc+Free)")]
    public int ListOfNativeBlocks()
    {
        List<NativeBlock<byte>> items = new(ItemCount);
        try
        {
            for (int i = 0; i < ItemCount; i++)
            {
                byte[] source = _payloads[i];
                NativeBlock<byte> block = NativeBlock<byte>.CreateUninitialized(source.Length);
                items.Add(block);
                source.CopyTo(block.AsSpan());
            }

            HashCode hash = new();
            foreach (NativeBlock<byte> block in items)
            {
                ReadOnlySpan<byte> span = block.AsReadOnlySpan();
                hash.Add(span[0]);
                hash.Add(span[^1]);
            }

            return hash.ToHashCode();
        }
        finally
        {
            foreach (NativeBlock<byte> block in items)
            {
                block.Dispose();
            }
        }
    }

    [Benchmark(Description = "List<byte[]> (per-item MemoryStream)")]
    public int ListOfByteArraysPerItemStream()
    {
        List<byte[]> items = new(ItemCount);
        for (int i = 0; i < ItemCount; i++)
        {
            using MemoryStream stream = new();
            stream.Write(_payloads[i]);
            items.Add(stream.ToArray());
        }

        HashCode hash = new();
        foreach (ReadOnlySpan<byte> span in items)
        {
            hash.Add(span[0]);
            hash.Add(span[^1]);
        }

        return hash.ToHashCode();
    }

    [Benchmark(Description = "List<byte[]> (1 reused MemoryStream)")]
    public int ListOfByteArraysReusableStream()
    {
        List<byte[]> items = new(ItemCount);
        using MemoryStream scratchStream = new();
        for (int i = 0; i < ItemCount; i++)
        {
            scratchStream.SetLength(0);
            scratchStream.Write(_payloads[i]);
            items.Add(scratchStream.ToArray());
        }

        HashCode hash = new();
        foreach (ReadOnlySpan<byte> span in items)
        {
            hash.Add(span[0]);
            hash.Add(span[^1]);
        }

        return hash.ToHashCode();
    }

    [Benchmark(Description = "Pool (ArrayPoolBufferWriter + SpanOwner)")]
    public int SafePoolRanges()
    {
        using ArrayPoolBufferWriter<byte> pool = new(ItemCount * 256);
        using SpanOwner<(int Offset, int Length)> rangesOwner = SpanOwner<(int Offset, int Length)>.Allocate(ItemCount);
        Span<(int Offset, int Length)> ranges = rangesOwner.Span;

        for (int i = 0; i < ItemCount; i++)
        {
            byte[] source = _payloads[i];
            int offset = pool.WrittenCount;
            pool.Write(source);
            ranges[i] = (offset, source.Length);
        }

        ReadOnlySpan<byte> poolBytes = pool.WrittenSpan;
        HashCode hash = new();
        foreach ((int offset, int length) in ranges)
        {
            ReadOnlySpan<byte> span = poolBytes.Slice(offset, length);
            hash.Add(span[0]);
            hash.Add(span[^1]);
        }

        return hash.ToHashCode();
    }
}
