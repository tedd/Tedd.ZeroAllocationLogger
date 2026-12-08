using System.Net;

namespace Tedd.ZeroAllocationLogger;

/// <summary>Process-wide logger facade; use Logger for independent instances.</summary>
public static class Log
{
    private static readonly Logger Instance = new();
    public static bool IsOpen => Instance.IsOpen;
    public static long Length => Instance.Length;
    #pragma warning disable CA1034, CA1815 // Disposable scope token, not a value object.
    public readonly struct ScopedLockToken(Logger.ScopedLockToken token) : IDisposable
    {
        public void Dispose() => token.Dispose();
    }
    #pragma warning restore CA1034, CA1815
    public static ScopedLockToken AcquireScopedLock() => new(Instance.AcquireScopedLock());
    public static void Open(string filePath) => Instance.Open(filePath);
    public static void Close() => Instance.Close();
    public static void Dispose() => Instance.Dispose();
    public static void Flush() => Instance.Flush();
    public static void Write(ReadOnlySpan<byte> data) => Instance.Write(data);
    public static void WriteSpace() => Instance.WriteSpace();
    public static void Write(string? data) => Instance.Write(data);
    public static void Write(ReadOnlySpan<char> data) => Instance.Write(data);
    public static void WriteRecord(in BinaryLogRecord record) => Instance.WriteRecord(in record);
    public static void WriteDateTimeStamp() => Instance.WriteDateTimeStamp();
    public static void Write(byte data) => Instance.Write(data);
    public static void Write(sbyte data) => Instance.Write(data);
    public static void Write(short data) => Instance.Write(data);
    public static void Write(ushort data) => Instance.Write(data);
    public static void Write(int data) => Instance.Write(data);
    public static void Write(uint data) => Instance.Write(data);
    public static void Write(long data) => Instance.Write(data);
    public static void Write(ulong data) => Instance.Write(data);
    public static void Write(float data) => Instance.Write(data);
    public static void Write(double data) => Instance.Write(data);
    public static void Write(decimal data) => Instance.Write(data);
    public static void Write(bool data) => Instance.Write(data);
    public static void Write(char data) => Instance.Write(data);
    public static void Write(EndPoint endPoint) => Instance.Write(endPoint);
    public static void WriteDate(DateTime dt) => Instance.WriteDate(dt);
    public static void WriteTime(DateTime dt) => Instance.WriteTime(dt);
    public static void WriteTimeMs(DateTime dt) => Instance.WriteTimeMs(dt);
    public static void WriteDateTimeStamp(DateTime date) => Instance.WriteDateTimeStamp(date);
    public static void WriteLine() => Instance.WriteLine();
    public static void WriteLine(string? data) => Instance.WriteLine(data);
    public static void WriteLine(ReadOnlySpan<char> data) => Instance.WriteLine(data);
    public static void WriteLine(byte data) => Instance.WriteLine(data);
    public static void WriteLine(sbyte data) => Instance.WriteLine(data);
    public static void WriteLine(short data) => Instance.WriteLine(data);
    public static void WriteLine(ushort data) => Instance.WriteLine(data);
    public static void WriteLine(int data) => Instance.WriteLine(data);
    public static void WriteLine(uint data) => Instance.WriteLine(data);
    public static void WriteLine(long data) => Instance.WriteLine(data);
    public static void WriteLine(ulong data) => Instance.WriteLine(data);
    public static void WriteLine(float data) => Instance.WriteLine(data);
    public static void WriteLine(double data) => Instance.WriteLine(data);
    public static void WriteLine(decimal data) => Instance.WriteLine(data);
    public static void WriteLine(bool data) => Instance.WriteLine(data);
    public static void WriteLine(char data) => Instance.WriteLine(data);
    public static void WriteLine(ReadOnlySpan<byte> data) => Instance.WriteLine(data);
    public static void WriteLine(EndPoint data) => Instance.WriteLine(data);
    public static string ReadCurrentContent() => Instance.ReadCurrentContent();
}
