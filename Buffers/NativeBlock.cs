using System.Runtime.InteropServices;

namespace BufferBenchFrosty.Buffers;

/// <summary>
///     Modernized unmanaged buffer built on <see cref="NativeMemory" />
/// </summary>
public sealed unsafe class NativeBlock<T> : IDisposable where T : unmanaged
{
    private T* _pointer;
    private int _length;
    private bool _disposed;

    private NativeBlock(T* pointer, int length)
    {
        _pointer = pointer;
        _length = length;
    }

    /// <summary>
    ///     Raw pointer to the start of unmanaged alloc
    /// </summary>
    public T* Pointer
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _pointer;
        }
    }

    /// <summary>
    ///     Number of <typeparamref name="T" /> elements in this block
    /// </summary>
    public int Length
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _length;
        }
    }

    public static NativeBlock<T> CreateUninitialized(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        if (length == 0)
        {
            return new NativeBlock<T>(null, 0);
        }

        T* pointer = (T*)NativeMemory.Alloc((nuint)length, (nuint)sizeof(T));
        return new NativeBlock<T>(pointer, length);
    }

    public static NativeBlock<T> CreateZeroed(int length)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(length);

        if (length == 0)
        {
            return new NativeBlock<T>(null, 0);
        }

        T* pointer = (T*)NativeMemory.AllocZeroed((nuint)length, (nuint)sizeof(T));
        return new NativeBlock<T>(pointer, length);
    }

    /// <summary>
    ///     Take ownership of an existing unmanaged pointer
    /// </summary>
    internal static NativeBlock<T> Adopt(T* pointer, int length)
    {
        return new NativeBlock<T>(pointer, length);
    }

    /// <summary>
    ///     Returns a safe <see cref="Span{T}" /> over the unmanaged memory
    /// </summary>
    public Span<T> AsSpan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _length == 0 ? Span<T>.Empty : new Span<T>(_pointer, _length);
    }

    /// <summary>
    ///     Returns a safe <see cref="ReadOnlySpan{T}" /> over the unmanaged memory
    /// </summary>
    public ReadOnlySpan<T> AsReadOnlySpan()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _length == 0 ? ReadOnlySpan<T>.Empty : new ReadOnlySpan<T>(_pointer, _length);
    }

    public void Resize(int newLength)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentOutOfRangeException.ThrowIfNegative(newLength);

        if (newLength == 0)
        {
            NativeMemory.Free(_pointer);
            _pointer = null;
            _length = 0;
            return;
        }

        // Store element count, not byte count (legacy Block<T>.Resize assigned newLength * sizeof(T) to BaseSize).
        _pointer = (T*)NativeMemory.Realloc(_pointer, checked((nuint)newLength * (nuint)sizeof(T)));
        _length = newLength;
    }

    /// <summary>
    ///     Free the unmanaged allocation immediately.
    ///     Memory leak if forgot.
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
        _length = 0;
    }
}
