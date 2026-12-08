using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Tedd.ZeroAllocationLogger;

public static class EndPointFormatter
{
    /// <summary>Formats IPv4, IPv6 or DNS endpoints as UTF-8 bytes. Throws on insufficient destination.</summary>
    public static int WriteEndPointAscii(EndPoint endPoint, Span<byte> buffer)
    {
        ArgumentNullException.ThrowIfNull(endPoint);
        int written = 0;
        int port;
        if (endPoint is IPEndPoint ip)
        {
            bool ipv6 = ip.AddressFamily == AddressFamily.InterNetworkV6;
            if (ipv6) Append(buffer, ref written, (byte)'[');
            if (!ip.Address.TryFormat(buffer[written..], out int count))
                throw new ArgumentException("Buffer too small.", nameof(buffer));
            written += count;
            if (ipv6) Append(buffer, ref written, (byte)']');
            port = ip.Port;
        }
        else if (endPoint is DnsEndPoint dns)
        {
            written = Encoding.UTF8.GetBytes(dns.Host.AsSpan(), buffer);
            port = dns.Port;
        }
        else throw new NotSupportedException("Only IPEndPoint and DnsEndPoint are supported.");
        Append(buffer, ref written, (byte)':');
        if (!port.TryFormat(buffer[written..], out int digits, provider: CultureInfo.InvariantCulture))
            throw new ArgumentException("Buffer too small.", nameof(buffer));
        return written + digits;
    }

    private static void Append(Span<byte> buffer, ref int written, byte value)
    {
        if (written == buffer.Length) throw new ArgumentException("Buffer too small.", nameof(buffer));
        buffer[written++] = value;
    }
}
