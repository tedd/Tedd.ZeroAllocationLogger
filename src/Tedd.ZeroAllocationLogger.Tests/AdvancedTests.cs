using System.Net;
using System.Text;
using Tedd;

namespace Tedd.ZeroAllocationLogger.Tests;

public class AdvancedTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".log");
    private readonly Logger _logger = new(128, 64);

    public void Dispose()
    {
        _logger.Dispose();
        File.Delete(_path);
    }

    [Fact]
    public void LifecycleAndGrowth()
    {
        Assert.False(_logger.IsOpen);
        Assert.Equal("", _logger.ReadCurrentContent());
        Assert.Throws<InvalidOperationException>(() => _logger.Write(1));
        Assert.Throws<ArgumentException>(() => _logger.Open(" "));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Logger(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Logger(10, -1));
        _logger.Flush();
        _logger.Open(_path);
        Assert.True(_logger.IsOpen);
        Assert.Equal("", _logger.ReadCurrentContent());
        var large = new string('é', 5000) + "😀";
        _logger.Write(large);
        _logger.WriteLine("last".AsSpan());
        var expected = large + "last" + Environment.NewLine;
        Assert.Equal(Encoding.UTF8.GetByteCount(expected), _logger.Length);
        Assert.Equal(expected, _logger.ReadCurrentContent());
        _logger.Open(_path);
        _logger.WriteLine("next"u8);
        _logger.Close();
        _logger.Close();
        Assert.Equal(expected + "next" + Environment.NewLine, File.ReadAllText(_path));
    }

    [Fact]
    public void ReopenDifferentPath()
    {
        string second = _path + ".second";
        try
        {
            _logger.Open(_path);
            _logger.Write("first");
            _logger.Open(second);
            _logger.Write("second");
            _logger.Dispose();
            Assert.Equal("first", File.ReadAllText(_path));
            Assert.Equal("second", File.ReadAllText(second));
        }
        finally { _logger.Close(); File.Delete(second); }
    }

    [Fact]
    public void ConcurrentDirectWritesAndLines()
    {
        _logger.Open(_path);
        Parallel.For(0, 2000, _ => _logger.Write("ABCD"u8));
        Assert.Equal(string.Concat(Enumerable.Repeat("ABCD", 2000)), _logger.ReadCurrentContent());
        Parallel.For(0, 1500, i => _logger.WriteLine(i));
        _logger.Close();
        var lines = File.ReadAllText(_path)[8000..].Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(Enumerable.Range(0, 1500), lines.Select(int.Parse).Order());
    }

    [Fact]
    public void AllTextTypes()
    {
        _logger.Open(_path);
        _logger.WriteLine(sbyte.MinValue);
        _logger.WriteLine(short.MinValue);
        _logger.WriteLine(ushort.MaxValue);
        _logger.WriteLine(uint.MaxValue);
        _logger.WriteLine(long.MinValue);
        _logger.WriteLine(ulong.MaxValue);
        _logger.WriteLine(double.MaxValue);
        _logger.WriteLine(decimal.MinValue);
        _logger.WriteLine(false);
        _logger.WriteLine('é');
        _logger.WriteSpace();
        _logger.WriteLine(new DnsEndPoint("example.org", 443));
        _logger.Close();
        Assert.Equal(new[] {"-128", "-32768", "65535", "4294967295", "-9223372036854775808", "18446744073709551615",
            "1.7976931348623157E+308", "-79228162514264337593543950335", "False", "é", " example.org:443"}, File.ReadAllLines(_path));
    }

    [Fact]
    public void BinaryRoundTrip()
    {
        _logger.Open(_path);
        Span<byte> buffer = stackalloc byte[512];
        var record = new BinaryLogRecord(buffer, 42, 12345);
        var guid = Guid.Parse("01234567-89ab-cdef-0123-456789abcdef");
        record.Write((byte)1);
        record.Write((sbyte)-2);
        record.Write((short)-3);
        record.Write((ushort)4);
        record.Write(-5);
        record.Write(6u);
        record.Write(-7L);
        record.Write(8UL);
        record.Write(1.5f);
        record.Write(-2.5);
        record.Write(3.25m);
        record.Write(true);
        record.Write('é');
        record.Write(guid);
        record.Write("hé😀");
        record.Write("abc"u8);
        record.WriteVInt(123456);
        _logger.WriteRecord(in record);
        _logger.WriteRecord(in record);
        _logger.Close();
        ReadOnlySpan<byte> bytes = File.ReadAllBytes(_path);
        for (int i = 0; i < 2; i++)
        {
            Assert.True(BinaryLogReader.TryRead(ref bytes, out uint id, out long ticks, out var fields));
            Assert.Equal(42u, id);
            Assert.Equal(12345L, ticks);
            var read = new ReadOnlySpanStream(fields);
            Assert.Equal((byte)1, read.ReadByte());
            Assert.Equal((sbyte)-2, read.ReadSByte());
            Assert.Equal((short)-3, read.ReadInt16LE());
            Assert.Equal((ushort)4, read.ReadUInt16LE());
            Assert.Equal(-5, read.ReadInt32LE());
            Assert.Equal(6u, read.ReadUInt32LE());
            Assert.Equal(-7L, read.ReadInt64LE());
            Assert.Equal(8UL, read.ReadUInt64LE());
            Assert.Equal(1.5f, read.ReadSingleLE());
            Assert.Equal(-2.5, read.ReadDoubleLE());
            Assert.Equal(3.25m, read.ReadDecimalLE());
            Assert.True(read.ReadBoolean());
            Assert.Equal('é', read.ReadCharLE());
            Assert.Equal(guid, read.ReadGuidLE());
            Assert.Equal("hé😀", read.ReadSizedString());
            Assert.True(read.ReadSizedReadOnlySpan().SequenceEqual("abc"u8));
            Assert.Equal(123456UL, read.ReadVInt().Value);
        }
        Assert.True(bytes.IsEmpty);
    }

    [Fact]
    public void InvalidFramesDoNotAdvance()
    {
        foreach (byte[] input in new byte[][] { [], [1], [0,0,0,0], [255,255,255,255], [12,0,0,0,1,2,3] })
        {
            ReadOnlySpan<byte> bytes = input;
            Assert.False(BinaryLogReader.TryRead(ref bytes, out _, out _, out _));
            Assert.Equal(input.Length, bytes.Length);
        }
    }

    [Fact]
    public void AllocationFreeSteadyState()
    {
        using var logger = new Logger(1024 * 1024, 0);
        logger.Open(_path);
        Span<byte> buffer = stackalloc byte[256];
        for (int pass = 0; pass < 2; pass++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++)
            {
                logger.WriteLine("hello😀");
                logger.WriteLine(i);
                var record = new BinaryLogRecord(buffer, 1, 42);
                record.Write(i);
                record.Write("hello😀");
                logger.WriteRecord(in record);
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            if (pass == 1) Assert.Equal(0, allocated);
        }
    }
    [Fact]
    public void EndpointFailuresAndExactCapacity()
    {
        var ip = new IPEndPoint(IPAddress.Loopback, 1234);
        Assert.Throws<ArgumentException>(() => EndPointFormatter.WriteEndPointAscii(ip, new byte[1]));
        Assert.Throws<ArgumentException>(() => EndPointFormatter.WriteEndPointAscii(ip, new byte[9]));
        Assert.Throws<ArgumentException>(() => EndPointFormatter.WriteEndPointAscii(ip, new byte[10]));
        Assert.Throws<NotSupportedException>(() => EndPointFormatter.WriteEndPointAscii(new System.Net.Sockets.UnixDomainSocketEndPoint("socket"), new byte[256]));
        Assert.Throws<ArgumentNullException>(() => EndPointFormatter.WriteEndPointAscii(null!, new byte[32]));
        Span<byte> buf = stackalloc byte[14];
        Assert.Equal(14, EndPointFormatter.WriteEndPointAscii(ip, buf));
        Assert.True(buf.SequenceEqual("127.0.0.1:1234"u8));
        Span<byte> dns = stackalloc byte[64];
        var endpoint = new DnsEndPoint("tést.example", 80);
        int n = EndPointFormatter.WriteEndPointAscii(endpoint, dns);
        Assert.Equal("tést.example:80", Encoding.UTF8.GetString(dns[..n]));
    }

    [Fact]
    public void DefaultBinaryRecordIsRejected()
    {
        _logger.Open(_path);
        Assert.Throws<ArgumentException>(() => _logger.WriteRecord(default));
        Assert.Equal(0, _logger.Length);
    }

    [Fact]
    public void RejectTinyRecordWithoutCorruptingFile()
    {
        _logger.Open(_path);
        Assert.ThrowsAny<ArgumentException>(CreateTinyRecord);
        Assert.Equal(0, _logger.Length);
        static void CreateTinyRecord()
        {
            Span<byte> bytes = stackalloc byte[1];
            _ = new BinaryLogRecord(bytes, 1, 42);
        }
    }

    [Fact]
    public void FailedOpenDoesNotLeakOrCorrupt()
    {
        _logger.Open(_path);
        _logger.Write("saved");
        Assert.ThrowsAny<IOException>(() => _logger.Open(Path.Combine(_path, "not-a-directory")));
        Assert.False(_logger.IsOpen);
        Assert.Equal("saved", File.ReadAllText(_path));
        _logger.Open(_path);
        _logger.Write("!");
        _logger.Close();
        Assert.Equal("saved!", File.ReadAllText(_path));
    }
    [Fact]
    public void MappingFailureDuringOpenClosesFile()
    {
        using var logger = new Logger(16, 0, (_, _) => throw new IOException("Injected map failure"));
        File.WriteAllText(_path, "existing");
        Assert.Throws<IOException>(() => logger.Open(_path));
        Assert.False(logger.IsOpen);
        Assert.Equal("existing", File.ReadAllText(_path));
        using var exclusive = File.Open(_path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public void MappingFailureDuringGrowthRetainsCommittedPrefix()
    {
        int maps = 0;
        using var logger = new Logger(16, 0, (file, capacity) =>
        {
            if (++maps == 2) throw new IOException("Injected remap failure");
            return System.IO.MemoryMappedFiles.MemoryMappedFile.CreateFromFile(file, null, capacity,
                System.IO.MemoryMappedFiles.MemoryMappedFileAccess.ReadWrite, HandleInheritability.None, true);
        });
        logger.Open(_path);
        logger.Write("before");
        Assert.Throws<IOException>(() => logger.Write(new string('x', 16)));
        Assert.False(logger.IsOpen);
        Assert.Equal("before", File.ReadAllText(_path));
        logger.Open(_path);
        logger.Write("after");
        logger.OnProcessExit(null, EventArgs.Empty);
        Assert.False(logger.IsOpen);
        Assert.Equal("beforeafter", File.ReadAllText(_path));
    }
}
