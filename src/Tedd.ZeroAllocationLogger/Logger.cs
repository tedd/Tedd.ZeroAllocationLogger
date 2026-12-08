using System.Buffers;
using System.Buffers.Text;
using System.IO.MemoryMappedFiles;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;

namespace Tedd.ZeroAllocationLogger;

/// <summary>Thread-safe, buffered memory-mapped file logger. Writes are allocation-free in steady state.</summary>
public sealed unsafe class Logger : IDisposable
{
    private readonly Lock _lock = new();
    private readonly int _growthSize;
    private readonly int _flushThreshold;
    private readonly Func<FileStream, long, MemoryMappedFile> _mappingFactory;
    private FileStream? _file;
    private MemoryMappedFile? _mmf;
    private MemoryMappedViewAccessor? _accessor;
    private byte* _basePtr;
    private long _capacity, _position, _unflushedBytes;
    private static readonly byte[] NewLineBytes = Encoding.UTF8.GetBytes(Environment.NewLine);

    public Logger() : this(64 * 1024 * 1024, 6_553_600) { }

    /// <param name="growthSize">Minimum mapping growth in bytes.</param>
    /// <param name="flushThreshold">Bytes between automatic flushes; zero disables automatic flushing.</param>
    public Logger(int growthSize, int flushThreshold = 6_553_600)
        : this(growthSize, flushThreshold, CreateMapping) { }

    // Mapping is isolated to the cold path, permitting deterministic I/O fault testing.
    internal Logger(int growthSize, int flushThreshold, Func<FileStream, long, MemoryMappedFile> mappingFactory)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(growthSize);
        ArgumentOutOfRangeException.ThrowIfNegative(flushThreshold);
        _growthSize = growthSize;
        _flushThreshold = flushThreshold;
        _mappingFactory = mappingFactory;
    }

    public long Length { get { lock (_lock) return _position; } }
    public bool IsOpen { get { lock (_lock) return _file != null; } }

    /// <summary>Open or append to a file. Closes any previously opened file first.</summary>
    public void Open(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        lock (_lock)
        {
            Close();
            _file = new FileStream(filePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            _position = _file.Length;
            try
            {
                Map(checked(_position + _growthSize));
                AppDomain.CurrentDomain.ProcessExit += OnProcessExit;
            }
            catch
            {
                Close();
                throw;
            }
        }
    }

    private static MemoryMappedFile CreateMapping(FileStream file, long capacity) =>
        MemoryMappedFile.CreateFromFile(file, null, capacity, MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true);

    private void Map(long capacity)
    {
        _mmf = _mappingFactory(_file!, capacity);
        _accessor = _mmf.CreateViewAccessor(0, capacity, MemoryMappedFileAccess.ReadWrite);
        _accessor.SafeMemoryMappedViewHandle.AcquirePointer(ref _basePtr);
        _basePtr += _accessor.PointerOffset;
        _capacity = capacity;
    }

    private void Unmap()
    {
        if (_basePtr != null)
        {
            _accessor!.SafeMemoryMappedViewHandle.ReleasePointer();
            _basePtr = null;
        }
        _accessor?.Dispose();
        _accessor = null;
        _mmf?.Dispose();
        _mmf = null;
        _capacity = 0;
    }

    internal void OnProcessExit(object? sender, EventArgs e) => Close();

    public void Close()
    {
        lock (_lock)
        {
            if (_file == null) return;
            AppDomain.CurrentDomain.ProcessExit -= OnProcessExit;
            try { _accessor?.Flush(); }
            finally
            {
                Unmap();
                try { _file.SetLength(_position); }
                finally { _file.Dispose(); _file = null; _unflushedBytes = 0; }
            }
        }
    }

    public void Dispose()
    {
        Close();
        GC.SuppressFinalize(this);
    }

    public void Flush()
    {
        lock (_lock)
        {
            _accessor?.Flush();
            _unflushedBytes = 0;
        }
    }

    #pragma warning disable CA1034, CA1815 // Disposable scope token, not a value object.
    public readonly struct ScopedLockToken(Lock gate) : IDisposable
    {
        public void Dispose() => gate.Exit();
    }

    #pragma warning restore CA1034, CA1815

    /// <summary>Hold the logger's lock across multiple writes. Dispose on the acquiring thread; do not copy the token.</summary>
    public ScopedLockToken AcquireScopedLock()
    {
        _lock.Enter();
        return new ScopedLockToken(_lock);
    }

    // Only called while holding the gate. Remapping is a cold path and may allocate.
    private Span<byte> Reserve(int length)
    {
        if (_basePtr == null) throw new InvalidOperationException("Logger is not open.");
        long end = checked(_position + length);
        if (end > _capacity)
        {
            long capacity = Math.Max(end, checked(_capacity + _growthSize));
            _accessor!.Flush();
            Unmap();
            try { Map(capacity); }
            catch { Close(); throw; }
        }
        return new Span<byte>(_basePtr + _position, length);
    }

    private void Advance(int length)
    {
        _position += length;
        _unflushedBytes += length;
        if (_flushThreshold != 0 && _unflushedBytes >= _flushThreshold)
        {
            _accessor!.Flush();
            _unflushedBytes = 0;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(ReadOnlySpan<byte> data) => InternalWrite(data);

    public void WriteSpace() => InternalWrite(" "u8);

    private void InternalWrite(ReadOnlySpan<byte> data)
    {
        lock (_lock)
        {
            data.CopyTo(Reserve(data.Length));
            Advance(data.Length);
        }
    }

    public void Write(string? data) => Write(data.AsSpan());

    /// <summary>Encode directly into the mapped file, without a temporary buffer or array pool.</summary>
    public void Write(ReadOnlySpan<char> data)
    {
        lock (_lock)
        {
            int count = Encoding.UTF8.GetByteCount(data);
            int written = Encoding.UTF8.GetBytes(data, Reserve(count));
            Advance(written);
        }
    }

    /// <summary>Append a completed binary record in one atomic write.</summary>
    public void WriteRecord(in BinaryLogRecord record)
    {
        var payload = record.WrittenSpan;
        if (payload.Length < 12) throw new ArgumentException("Record is not initialized.", nameof(record));
        lock (_lock)
        {
            int count = checked(payload.Length + 4);
            var destination = Reserve(count);
            System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(destination, payload.Length);
            payload.CopyTo(destination[4..]);
            Advance(count);
        }
    }

    public void WriteDateTimeStamp() => WriteDateTimeStamp(DateTime.UtcNow);
    // --- Core Data Writing Methods ---

    #region Integral Type Overloads

    public void Write(byte data)
    {
        Span<byte> buffer = stackalloc byte[3]; // Max: "255"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(sbyte data)
    {
        Span<byte> buffer = stackalloc byte[4]; // Max: "-128"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(short data)
    {
        Span<byte> buffer = stackalloc byte[6]; // Max: "-32768"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(ushort data)
    {
        Span<byte> buffer = stackalloc byte[5]; // Max: "65535"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void Write(int data)
    {
        Span<byte> buffer = stackalloc byte[11]; // Max: "-2147483648"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(uint data)
    {
        Span<byte> buffer = stackalloc byte[10]; // Max: "4294967295"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(long data)
    {
        Span<byte> buffer = stackalloc byte[20]; // Max: "-9223372036854775808"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(ulong data)
    {
        Span<byte> buffer = stackalloc byte[20]; // Max: "18446744073709551615"
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    #endregion

    #region Floating-Point Type Overloads

    public void Write(float data)
    {
        // Utf8Formatter for float/double can be verbose. 32 is a safe buffer size.
        Span<byte> buffer = stackalloc byte[32];
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(double data)
    {
        // Utf8Formatter for float/double can be verbose. 32 is a safe buffer size.
        Span<byte> buffer = stackalloc byte[32];
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    public void Write(decimal data)
    {
        // Decimal has the largest string representation.
        Span<byte> buffer = stackalloc byte[32];
        if (Utf8Formatter.TryFormat(data, buffer, out int bytesWritten)) InternalWrite(buffer.Slice(0, bytesWritten));
    }

    #endregion

    #region Other Primitive Types

    public void Write(bool data) => InternalWrite(data ? "True"u8 : "False"u8);
    public void Write(char data)
    {
        Span<char> charSpan = stackalloc char[1];
        charSpan[0] = data;
        Write(charSpan);
    }

    public void Write(EndPoint endPoint)
    {
        Span<byte> buffer = stackalloc byte[1024]; // Allocate a buffer large enough for most endpoints
        int written = EndPointFormatter.WriteEndPointAscii(endPoint, buffer); // exact byte count
        InternalWrite(buffer[..written]); // Write only the used portion
    }

    #endregion

    #region DateTime
    /// <summary>
    /// Writes the date portion of a DateTime to the log in yyyy-MM-dd format.
    /// </summary>
    public void WriteDate(DateTime dt)
    {
        Span<byte> buffer = stackalloc byte[10];
        Utf8Formatter.TryFormat(dt.Year, buffer.Slice(0, 4), out _, new StandardFormat('D', 4));
        buffer[4] = (byte)'-';
        Utf8Formatter.TryFormat(dt.Month, buffer.Slice(5, 2), out _, new StandardFormat('D', 2));
        buffer[7] = (byte)'-';
        Utf8Formatter.TryFormat(dt.Day, buffer.Slice(8, 2), out _, new StandardFormat('D', 2));
        InternalWrite(buffer);
    }

    /// <summary>
    /// Writes the time portion of a DateTime to the log in HH:mm:ss format.
    /// </summary>
    public void WriteTime(DateTime dt)
    {
        Span<byte> buffer = stackalloc byte[8];
        Utf8Formatter.TryFormat(dt.Hour, buffer.Slice(0, 2), out _, new StandardFormat('D', 2));
        buffer[2] = (byte)':';
        Utf8Formatter.TryFormat(dt.Minute, buffer.Slice(3, 2), out _, new StandardFormat('D', 2));
        buffer[5] = (byte)':';
        Utf8Formatter.TryFormat(dt.Second, buffer.Slice(6, 2), out _, new StandardFormat('D', 2));
        InternalWrite(buffer);
    }

    /// <summary>
    /// Writes the time portion of a DateTime to the log in HH:mm:ss.fff format.
    /// </summary>
    public void WriteTimeMs(DateTime dt)
    {
        Span<byte> buffer = stackalloc byte[12];
        Utf8Formatter.TryFormat(dt.Hour, buffer.Slice(0, 2), out _, new StandardFormat('D', 2));
        buffer[2] = (byte)':';
        Utf8Formatter.TryFormat(dt.Minute, buffer.Slice(3, 2), out _, new StandardFormat('D', 2));
        buffer[5] = (byte)':';
        Utf8Formatter.TryFormat(dt.Second, buffer.Slice(6, 2), out _, new StandardFormat('D', 2));
        buffer[8] = (byte)'.';
        Utf8Formatter.TryFormat(dt.Millisecond, buffer.Slice(9, 3), out _, new StandardFormat('D', 3));
        InternalWrite(buffer);
    }

    /// <summary>
    /// Writes a full timestamp of the current local time in [yyyy-MM-dd HH:mm:ss] format, including a trailing space.
    /// </summary>
    public void WriteDateTimeStamp(DateTime date)
    {
        Span<byte> buffer = stackalloc byte[22];


        buffer[0] = (byte)'[';
        Utf8Formatter.TryFormat(date.Year, buffer.Slice(1, 4), out _, new StandardFormat('D', 4));
        buffer[5] = (byte)'-';
        Utf8Formatter.TryFormat(date.Month, buffer.Slice(6, 2), out _, new StandardFormat('D', 2));
        buffer[8] = (byte)'-';
        Utf8Formatter.TryFormat(date.Day, buffer.Slice(9, 2), out _, new StandardFormat('D', 2));
        buffer[11] = (byte)' ';
        Utf8Formatter.TryFormat(date.Hour, buffer.Slice(12, 2), out _, new StandardFormat('D', 2));
        buffer[14] = (byte)':';
        Utf8Formatter.TryFormat(date.Minute, buffer.Slice(15, 2), out _, new StandardFormat('D', 2));
        buffer[17] = (byte)':';
        Utf8Formatter.TryFormat(date.Second, buffer.Slice(18, 2), out _, new StandardFormat('D', 2));
        buffer[20] = (byte)']';
        buffer[21] = (byte)' ';

        InternalWrite(buffer);
    }
    #endregion

    #region WriteLine Overloads

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine() => InternalWrite(NewLineBytes);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(string? data) => WriteLine(data.AsSpan());
    public void WriteLine(ReadOnlySpan<char> data)
    {
        lock (_lock)
        {
            int count = Encoding.UTF8.GetByteCount(data);
            int total = checked(count + NewLineBytes.Length);
            var destination = Reserve(total);
            Encoding.UTF8.GetBytes(data, destination);
            NewLineBytes.CopyTo(destination[count..]);
            Advance(total);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(byte data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(sbyte data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(short data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(ushort data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(int data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(uint data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(long data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(ulong data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(float data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(double data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(decimal data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(bool data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(char data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(ReadOnlySpan<byte> data)
    {
        lock (_lock)
        {
            int total = checked(data.Length + NewLineBytes.Length);
            var destination = Reserve(total);
            data.CopyTo(destination);
            NewLineBytes.CopyTo(destination[data.Length..]);
            Advance(total);
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public void WriteLine(EndPoint data) { using (AcquireScopedLock()) { Write(data); WriteLine(); } }

    #endregion
    /// <summary>
    /// Returns the current content of the log file without closing it.
    /// Useful for testing and monitoring.
    /// </summary>
    public string ReadCurrentContent()
    {
        lock (_lock)
        {
            if (_basePtr == null || _position == 0)
                return string.Empty;


            return Encoding.UTF8.GetString(new ReadOnlySpan<byte>(_basePtr, checked((int)_position)));
        }
    }

}
