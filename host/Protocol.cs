using System.Buffers.Binary;
using System.Net.Sockets;

namespace DuetHost;

/// <summary>
/// Wire format shared with the iPad app. Every message is
/// [u8 type][u32 big-endian payload length][payload].
/// </summary>
public static class Protocol
{
    public const int IPadPort = 47800;

    // Host -> iPad
    public const byte VideoConfig = 0x01; // u32 width, u32 height (pixels of the captured display)
    public const byte VideoFrame = 0x02;  // one H.264 access unit, Annex-B (start codes)

    // iPad -> Host
    public const byte Hello = 0x10;       // u32 width px, u32 height px (iPad view in landscape/portrait as now)
    public const byte Touch = 0x11;       // u8 phase (0 down,1 move,2 up,3 cancel), u8 id, f32 x, f32 y (0..1, BE)

    public static void Write(NetworkStream s, byte type, ReadOnlySpan<byte> payload)
    {
        Span<byte> header = stackalloc byte[5];
        header[0] = type;
        BinaryPrimitives.WriteUInt32BigEndian(header[1..], (uint)payload.Length);
        s.Write(header);
        if (payload.Length > 0) s.Write(payload);
    }

    public static (byte type, byte[] payload) Read(NetworkStream s)
    {
        var header = new byte[5];
        s.ReadExactly(header);
        var len = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(1));
        if (len > 16 * 1024 * 1024) throw new IOException($"Orimlig meddelandelängd {len}");
        var payload = new byte[len];
        if (len > 0) s.ReadExactly(payload);
        return (header[0], payload);
    }
}
