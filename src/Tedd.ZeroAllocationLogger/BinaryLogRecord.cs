using Tedd;

namespace Tedd.ZeroAllocationLogger;

/// <summary>Schema-based binary event built in caller-owned memory. Use one buffer per producer.
/// Fields are ordered by the application-defined event ID; no boxing, reflection or field names.</summary>
public ref struct BinaryLogRecord
{
    private SpanStream _writer;

    /// <summary>Starts a record with a 32-bit event ID and UTC ticks (64-bit).</summary>
    public BinaryLogRecord(Span<byte> buffer, uint eventId, long utcTicks)
    {
        _writer = new SpanStream(buffer, 0);
        _writer.WriteLE(eventId);
        _writer.WriteLE(utcTicks);
    }

    public readonly ReadOnlySpan<byte> WrittenSpan => _writer.WrittenSpan;
    public void Write(byte value) => _writer.Write(value);
    public void Write(sbyte value) => _writer.Write(value);
    public void Write(short value) => _writer.WriteLE(value);
    public void Write(ushort value) => _writer.WriteLE(value);
    public void Write(int value) => _writer.WriteLE(value);
    public void Write(uint value) => _writer.WriteLE(value);
    public void Write(long value) => _writer.WriteLE(value);
    public void Write(ulong value) => _writer.WriteLE(value);
    public void Write(float value) => _writer.WriteLE(value);
    public void Write(double value) => _writer.WriteLE(value);
    public void Write(decimal value) => _writer.WriteLE(value);
    public void Write(bool value) => _writer.Write(value);
    public void Write(char value) => _writer.WriteLE(value);
    public void Write(Guid value) => _writer.WriteLE(value);
    public void Write(string value) => _writer.WriteSized(value);
    public void Write(scoped ReadOnlySpan<byte> value) => _writer.WriteSized(value);
    public void WriteVInt(ulong value) => _writer.WriteVInt(value);
}
