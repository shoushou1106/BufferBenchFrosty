using System.Runtime.InteropServices;

namespace BufferBenchFrosty.Buffers;

/// <summary>
///     Modernized growing unmanaged byte writer using Realloc
/// </summary>
/// <remarks>
///     Uses 2x exponential growth starting at 256 bytes,
///     same as BCL <see cref="MemoryStream" /> and <see cref="CommunityToolkit.HighPerformance.Buffers.ArrayPoolBufferWriter{T}" />.
///     <br/>
///     Always do 2x exponential, not Environment.SystemPageSize (which varies by OS, Windows is 4KB)
/// </remarks>
public sealed unsafe class NativeBlockStream : IDisposable
{
    private const int DefaultInitialCapacity = 256;

    private byte* _pointer;
    private int _capacity;
    private int _writtenCount;
    private bool _disposed;

    public NativeBlockStream(int initialCapacity = DefaultInitialCapacity)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(initialCapacity);

        if (initialCapacity > 0)
        {
            _pointer = (byte*)NativeMemory.Alloc((nuint)initialCapacity);
            _capacity = initialCapacity;
        }
    }

    public int WrittenCount
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _writtenCount;
        }
    }

    public ReadOnlySpan<byte> WrittenSpan
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _writtenCount == 0 ? ReadOnlySpan<byte>.Empty : new ReadOnlySpan<byte>(_pointer, _writtenCount);
        }
    }

    public void Write(ReadOnlySpan<byte> data)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        if (data.IsEmpty)
        {
            return;
        }

        EnsureCapacity(_writtenCount + data.Length);
        data.CopyTo(new Span<byte>(_pointer + _writtenCount, data.Length));
        _writtenCount += data.Length;
    }

    public void Reset()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _writtenCount = 0;
    }

    /// <summary>
    ///     Transfers ownership of the unmanaged buffer into a <see cref="NativeBlock{T}" /> without copying
    /// </summary>
    public NativeBlock<byte> DetachToBlock()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        byte* ptr = _pointer;
        int count = _writtenCount;

        _pointer = null;
        _capacity = 0;
        _writtenCount = 0;

        return NativeBlock<byte>.Adopt(ptr, count);
    }

    private void EnsureCapacity(int requiredCapacity)
    {
        if (requiredCapacity <= _capacity)
        {
            return;
        }

        int newCapacity = _capacity == 0 ? DefaultInitialCapacity : _capacity;
        while (newCapacity < requiredCapacity)
        {
            newCapacity = checked(newCapacity * 2);
        }

        _pointer = (byte*)NativeMemory.Realloc(_pointer, (nuint)newCapacity);
        _capacity = newCapacity;
    }

    /// <summary>
    ///     Free the unmanaged allocation immediately.
    ///     Memory leak if forgot to call.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        NativeMemory.Free(_pointer);
        _pointer = null;
        _capacity = 0;
        _writtenCount = 0;
    }
}
