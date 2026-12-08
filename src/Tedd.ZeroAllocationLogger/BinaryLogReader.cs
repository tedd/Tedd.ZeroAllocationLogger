using System.Buffers.Binary;
using Tedd;

namespace Tedd.ZeroAllocationLogger;

/// <summary>Reads complete binary frames; incomplete input leaves the source unchanged.</summary>
public static class BinaryLogReader
{
    public static bool TryRead(ref ReadOnlySpan<byte> source, out uint eventId, out long utcTicks, out ReadOnlySpan<byte> fields)
    {
        eventId = 0;
        utcTicks = 0;
        fields = default;
        if (source.Length < 4) return false;
        int length = BinaryPrimitives.ReadInt32LittleEndian(source);
        if (length < 12 || length > source.Length - 4) return false;
        ReadOnlySpan<byte> payload = source.Slice(4, length);
        eventId = BinaryPrimitives.ReadUInt32LittleEndian(payload);
        utcTicks = BinaryPrimitives.ReadInt64LittleEndian(payload[4..]);
        fields = payload[12..];
        source = source[(4 + length)..];
        return true;
    }
}
