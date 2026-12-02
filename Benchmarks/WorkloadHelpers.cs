namespace BufferBenchFrosty.Benchmarks;

/// <summary>
///     Shared deterministic test data generators and verification kernels
/// </summary>
internal static class WorkloadHelpers
{
    public static byte[] CreateDeterministicBytes(int length, int seed)
    {
        byte[] data = new byte[length];
        Random rng = new(seed);
        rng.NextBytes(data);
        return data;
    }

    public static byte[] CreateNullPaddedAscii(int length, int seed)
    {
        byte[] data = new byte[length];
        Random rng = new(seed);
        int textLength = Math.Max(1, length - (length / 4));
        for (int i = 0; i < textLength; i++)
        {
            data[i] = (byte)rng.Next('A', 'Z' + 1);
        }

        return data;
    }

    /// <summary>
    ///     Trim trailing null bytes and hash the slice
    /// </summary>
    public static int TrimAndHashSmall(ReadOnlySpan<byte> buffer)
    {
        ReadOnlySpan<byte> trimmed = buffer.TrimEnd((byte)0);
        HashCode hash = new();
        hash.AddBytes(trimmed);
        return hash.ToHashCode();
    }

    /// <summary>
    ///     Copies <paramref name="source" /> into <paramref name="dest" />,
    ///     guaranteeing every OS page of the buffer is physically touched,
    ///     applies a lightweight XOR pass across pages, and hash it.
    /// </summary>
    public static int CopyTransformAndSampleHash(
        ReadOnlySpan<byte> source,
        Span<byte> dest,
        ReadOnlySpan<byte> xorKey)
    {
        source.CopyTo(dest);

        // Apply XOR to the header slice, tail slice, and one sample per 4 KB page
        // so it don't waste time XORing the whole buffer
        int keyLength = xorKey.Length;
        int edgeCount = Math.Min(256, dest.Length);
        for (int i = 0; i < edgeCount; i++)
        {
            dest[i] ^= xorKey[i % keyLength];
        }

        int tailStart = dest.Length - edgeCount;
        if (tailStart > edgeCount)
        {
            for (int i = 0; i < edgeCount; i++)
            {
                dest[tailStart + i] ^= xorKey[i % keyLength];
            }
        }

        HashCode hash = new();
        for (int offset = 0; offset < dest.Length; offset += 4096)
        {
            byte mutated = (byte)(dest[offset] ^ xorKey[offset % keyLength]);
            dest[offset] = mutated;
            hash.Add(mutated);
        }

        hash.Add(dest[0]);
        hash.Add(dest[^1]);
        return hash.ToHashCode();
    }

    /// <summary>
    ///     Computes a quick page jumping <see cref="HashCode" /> over a buffer.
    /// </summary>
    public static int SampleChecksum(ReadOnlySpan<byte> data)
    {
        if (data.IsEmpty)
        {
            return 0;
        }

        HashCode hash = new();
        for (int offset = 0; offset < data.Length; offset += 4096)
        {
            hash.Add(data[offset]);
        }

        int head = Math.Min(32, data.Length);
        hash.AddBytes(data[..head]);
        hash.Add(data[^1]);
        return hash.ToHashCode();
    }
}
