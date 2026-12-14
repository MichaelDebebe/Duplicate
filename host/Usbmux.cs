using System.Buffers.Binary;
using System.Net.Sockets;
using System.Security;
using System.Text;
using System.Xml.Linq;

namespace DuetHost;

/// <summary>
/// Minimal client for Apple's usbmux daemon. On Windows it is provided by
/// "Apple Mobile Device Service" (installed with the Apple Devices app or iTunes)
/// and listens on 127.0.0.1:27015. It lets us open a TCP connection to a port on
/// an iPad that is plugged in over USB, exactly like Duet/Sidecar-style tools do.
/// </summary>
public static class Usbmux
{
    const int MuxPort = 27015;
    static int _tag = 1;

    public record Device(long Id, string Serial, string ConnectionType);

    public static List<Device> ListDevices()
    {
        using var client = new TcpClient();
        client.Connect("127.0.0.1", MuxPort);
        var s = client.GetStream();
        Send(s, new Dictionary<string, object> { ["MessageType"] = "ListDevices" });
        var reply = Receive(s);
        var result = new List<Device>();
        if (reply.TryGetValue("DeviceList", out var listObj) && listObj is List<object> list)
        {
            foreach (var item in list.OfType<Dictionary<string, object>>())
            {
                if (item.TryGetValue("Properties", out var p) && p is Dictionary<string, object> props)
                {
                    var id = Convert.ToInt64(props.GetValueOrDefault("DeviceID") ?? item.GetValueOrDefault("DeviceID") ?? 0L);
                    var serial = props.GetValueOrDefault("SerialNumber") as string ?? "?";
                    var type = props.GetValueOrDefault("ConnectionType") as string ?? "?";
                    result.Add(new Device(id, serial, type));
                }
            }
        }
        return result;
    }

    /// <summary>Opens a raw TCP tunnel to <paramref name="port"/> on the device.</summary>
    public static TcpClient Connect(long deviceId, int port)
    {
        var client = new TcpClient();
        client.Connect("127.0.0.1", MuxPort);
        var s = client.GetStream();
        // usbmuxd wants the port in network byte order stored in a host-order integer.
        long swapped = ((port & 0xFF) << 8) | ((port >> 8) & 0xFF);
        Send(s, new Dictionary<string, object>
        {
            ["MessageType"] = "Connect",
            ["DeviceID"] = deviceId,
            ["PortNumber"] = swapped,
        });
        var reply = Receive(s);
        var number = Convert.ToInt64(reply.GetValueOrDefault("Number") ?? -1L);
        if (number != 0)
        {
            client.Dispose();
            throw new IOException(number == 3
                ? "iPaden svarade inte, är DuetPad-appen öppen?"
                : $"usbmux Connect misslyckades (kod {number})");
        }
        return client; // from now on the socket is a plain tunnel to the iPad
    }

    static void Send(NetworkStream s, Dictionary<string, object> msg)
    {
        msg.TryAdd("ClientVersionString", "duet-host");
        msg.TryAdd("ProgName", "DuetHost");
        msg.TryAdd("kLibUSBMuxVersion", 3L);
        var body = Encoding.UTF8.GetBytes(ToPlist(msg));
        var header = new byte[16];
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), (uint)(16 + body.Length));
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 1);   // version: plist
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(8), 8);   // message: plist
        BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(12), (uint)Interlocked.Increment(ref _tag));
        s.Write(header);
        s.Write(body);
    }

    static Dictionary<string, object> Receive(NetworkStream s)
    {
        var header = new byte[16];
        s.ReadExactly(header);
        var len = BinaryPrimitives.ReadUInt32LittleEndian(header);
        var body = new byte[len - 16];
        s.ReadExactly(body);
        var doc = XDocument.Parse(Encoding.UTF8.GetString(body));
        var root = doc.Root!.Elements().First();
        return ParseValue(root) as Dictionary<string, object> ?? new();
    }

    static string ToPlist(Dictionary<string, object> dict)
    {
        var sb = new StringBuilder();
        sb.Append("<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n");
        sb.Append("<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n");
        sb.Append("<plist version=\"1.0\"><dict>");
        foreach (var (k, v) in dict)
        {
            sb.Append("<key>").Append(SecurityElement.Escape(k)).Append("</key>");
            sb.Append(v switch
            {
                string str => $"<string>{SecurityElement.Escape(str)}</string>",
                long or int => $"<integer>{v}</integer>",
                bool b => b ? "<true/>" : "<false/>",
                _ => throw new NotSupportedException(v.GetType().Name),
            });
        }
        sb.Append("</dict></plist>");
        return sb.ToString();
    }

    static object ParseValue(XElement e) => e.Name.LocalName switch
    {
        "dict" => ParseDict(e),
        "array" => e.Elements().Select(ParseValue).ToList(),
        "integer" => long.Parse(e.Value),
        "string" => e.Value,
        "true" => true,
        "false" => false,
        "real" => double.Parse(e.Value, System.Globalization.CultureInfo.InvariantCulture),
        _ => e.Value,
    };

    static Dictionary<string, object> ParseDict(XElement e)
    {
        var d = new Dictionary<string, object>();
        var items = e.Elements().ToList();
        for (int i = 0; i + 1 < items.Count; i += 2)
            d[items[i].Value] = ParseValue(items[i + 1]);
        return d;
    }
}
