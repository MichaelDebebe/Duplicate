using System.Buffers.Binary;
using System.Net.Sockets;
using DuetHost;

// DuetHost: sends one Windows monitor to the DuetPad app on an iPad over USB (or Wi-Fi with --ip).
var opts = Options.Parse(args);
if (opts == null) return 1;

Displays.MakeDpiAware();
var displays = Displays.List();
Console.WriteLine("Skärmar:");
foreach (var d in displays)
    Console.WriteLine($"  [{d.Index}] {d.DeviceName}  {d.Width}x{d.Height} @ ({d.Left},{d.Top})  ({d.Adapter})");
if (opts.ListOnly) return 0;

DisplayOutput? display;
if (opts.DisplayIndex is int idx)
{
    if (idx < 0 || idx >= displays.Count)
    {
        Console.WriteLine($"Skärm [{idx}] finns inte. Är den virtuella skärmen på och står Windows i läget Utöka (Windows+P)?");
        return 1;
    }
    display = displays[idx];
}
else
{
    display = displays.LastOrDefault(); // the virtual display is normally added last
    if (displays.Count == 1)
        Console.WriteLine("Bara en skärm hittades, så iPaden speglar huvudskärmen. Tryck Windows+P och välj Utöka för att få skärm 2.");
}
if (display == null) { Console.WriteLine("Hittade ingen skärm."); return 1; }
Console.WriteLine($"Skickar skärm [{display.Index}] {display.DeviceName} {display.Width}x{display.Height}");
Console.WriteLine("Tryck Ctrl+C för att avsluta.\n");

using var quit = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; quit.Cancel(); };
using var touch = new TouchInjector(display, opts.MouseMode);

while (!quit.IsCancellationRequested)
{
    TcpClient? client = null;
    try
    {
        client = ConnectToIPad(opts);
        if (client == null) { Thread.Sleep(1500); continue; }
        RunSession(client, display, opts, touch, quit.Token);
    }
    catch (Exception ex) when (ex is IOException or SocketException or InvalidOperationException or ObjectDisposedException)
    {
        Console.WriteLine($"Anslutningen bröts: {ex.Message}");
        Thread.Sleep(1000);
    }
    finally
    {
        touch.ReleaseAll();
        client?.Dispose();
    }
}
return 0;

static TcpClient? ConnectToIPad(Options opts)
{
    if (opts.Ip != null)
    {
        var c = new TcpClient();
        c.Connect(opts.Ip, Protocol.IPadPort);
        Console.WriteLine($"Ansluten till {opts.Ip} över nätverket.");
        return c;
    }
    List<Usbmux.Device> devices;
    try { devices = Usbmux.ListDevices(); }
    catch (SocketException)
    {
        Console.WriteLine("Når inte Apple Mobile Device Service. Installera appen \"Apple Devices\" (eller iTunes) från Microsoft Store.");
        return null;
    }
    var usb = devices.Where(d => d.ConnectionType == "USB").ToList();
    if (usb.Count == 0) { Console.Write("\rVäntar på iPad via USB...   "); return null; }
    foreach (var dev in usb)
    {
        try
        {
            var c = Usbmux.Connect(dev.Id, Protocol.IPadPort);
            Console.WriteLine($"\nAnsluten till iPad {dev.Serial} via USB.");
            return c;
        }
        catch (IOException ex) { Console.Write($"\r{ex.Message}   "); }
    }
    return null;
}

static void RunSession(TcpClient client, DisplayOutput display, Options opts, TouchInjector touch, CancellationToken quit)
{
    client.NoDelay = true;
    client.SendBufferSize = 1 << 20;
    var stream = client.GetStream();
    using var session = CancellationTokenSource.CreateLinkedTokenSource(quit);

    // Messages from the iPad: hello + touches.
    var reader = new Thread(() =>
    {
        try
        {
            while (!session.IsCancellationRequested)
            {
                var (type, p) = Protocol.Read(stream);
                if (type == Protocol.Hello && p.Length >= 8)
                {
                    var w = BinaryPrimitives.ReadUInt32BigEndian(p); var h = BinaryPrimitives.ReadUInt32BigEndian(p.AsSpan(4));
                    Console.WriteLine($"iPadens skärm: {w}x{h} pixlar. Ställ in den virtuella skärmen på samma upplösning för skarpast bild.");
                }
                else if (type == Protocol.Touch && p.Length >= 10)
                {
                    var x = BinaryPrimitives.ReadSingleBigEndian(p.AsSpan(2));
                    var y = BinaryPrimitives.ReadSingleBigEndian(p.AsSpan(6));
                    touch.Handle(p[0], p[1], x, y);
                }
            }
        }
        catch { }
        finally
        {
            try { session.Cancel(); }
            catch (ObjectDisposedException) { } // the session already ended
        }
    }) { IsBackground = true, Name = "ipad-reader" };
    reader.Start();

    var config = new byte[8];
    BinaryPrimitives.WriteUInt32BigEndian(config, (uint)display.Width);
    BinaryPrimitives.WriteUInt32BigEndian(config.AsSpan(4), (uint)display.Height);
    lock (stream) Protocol.Write(stream, Protocol.VideoConfig, config);

    using var encoder = new Encoder(opts.Ffmpeg, display, opts.Codec, opts.Fps, opts.Bitrate);
    using var _ = session.Token.Register(encoder.Dispose); // unblocks the pipe read when the iPad disconnects
    long frames = 0, bytes = 0;
    var lastReport = Environment.TickCount64;
    foreach (var au in encoder.AccessUnits(session.Token))
    {
        lock (stream) Protocol.Write(stream, Protocol.VideoFrame, au);
        frames++; bytes += au.Length;
        if (Environment.TickCount64 - lastReport > 5000)
        {
            var secs = (Environment.TickCount64 - lastReport) / 1000.0;
            Console.WriteLine($"{frames / secs:F0} fps, {bytes * 8 / secs / 1e6:F1} Mbit/s");
            frames = bytes = 0; lastReport = Environment.TickCount64;
        }
    }
    if (!session.IsCancellationRequested) throw new IOException("ffmpeg avslutades, se felmeddelandet ovan.");
}

sealed class Options
{
    public int? DisplayIndex;
    public string? Ip;
    public string Codec = "libx264";
    public int Fps = 60;
    public string Bitrate = "15M";
    public string Ffmpeg = "ffmpeg";
    public bool MouseMode, ListOnly;

    public static Options? Parse(string[] args)
    {
        var o = new Options();
        for (int i = 0; i < args.Length; i++)
        {
            string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"{args[i]} saknar värde");
            switch (args[i])
            {
                case "--list": o.ListOnly = true; break;
                case "--display": o.DisplayIndex = int.Parse(Next()); break;
                case "--ip": o.Ip = Next(); break;
                case "--encoder": o.Codec = Next(); break;
                case "--fps": o.Fps = int.Parse(Next()); break;
                case "--bitrate": o.Bitrate = Next(); break;
                case "--ffmpeg": o.Ffmpeg = Next(); break;
                case "--mouse": o.MouseMode = true; break;
                default:
                    Console.WriteLine("""
                        DuetHost - använd iPaden som extra skärm

                          --list                 visa skärmar och avsluta
                          --display N            vilken skärm som ska skickas (standard: sista, oftast den virtuella)
                          --encoder E            libx264 (standard), h264_nvenc (NVIDIA), h264_amf (AMD), h264_qsv (Intel)
                          --fps N                bildfrekvens, standard 60
                          --bitrate B            t.ex. 15M (standard)
                          --mouse                skicka musklick i stället för touch
                          --ip ADRESS            anslut via Wi-Fi i stället för USB
                          --ffmpeg SÖKVÄG        sökväg till ffmpeg.exe om den inte ligger i PATH
                        """);
                    return null;
            }
        }
        return o;
    }
}
