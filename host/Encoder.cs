using System.Diagnostics;

namespace DuetHost;

/// <summary>
/// Captures one monitor with ffmpeg's ddagrab (Desktop Duplication API) and encodes it
/// to low-latency H.264. Emits complete access units (one per video frame).
/// </summary>
public sealed class Encoder : IDisposable
{
    readonly Process _proc;

    public Encoder(string ffmpegPath, DisplayOutput display, string codec, int fps, string bitrate)
    {
        var capture = $"ddagrab=output_idx={display.OutputIndex}:framerate={fps}:draw_mouse=1";
        string filter, codecArgs;
        switch (codec)
        {
            case "h264_nvenc":
                // NVENC can take the GPU texture directly, no copy to RAM.
                filter = capture;
                codecArgs = "-c:v h264_nvenc -preset p1 -tune ull -zerolatency 1 -rc cbr -profile:v main";
                break;
            case "h264_amf":
                // AMF fails on ddagrab's GPU textures (SubmitInput error 18 = DirectX failed),
                // so frames go through system memory as NV12 first. Cheap at desktop resolutions.
                filter = capture + ",hwdownload,format=bgra,format=nv12";
                codecArgs = $"-c:v h264_amf -usage ultralowlatency -quality speed -rc cbr -profile:v main -header_spacing {fps * 2}";
                break;
            case "h264_qsv":
                filter = capture + ",hwdownload,format=bgra,format=nv12";
                codecArgs = "-c:v h264_qsv -preset veryfast -low_delay_brc 1 -profile:v main";
                break;
            default:
                filter = capture + ",hwdownload,format=bgra,format=yuv420p";
                codecArgs = "-c:v libx264 -preset ultrafast -tune zerolatency -profile:v high " +
                            "-x264-params repeat-headers=1:sliced-threads=0:aud=1";
                break;
        }

        var args = string.Join(' ',
            "-hide_banner -loglevel warning -fflags nobuffer",
            $"-init_hw_device d3d11va=dd:{display.AdapterIndex} -filter_hw_device dd",
            $"-filter_complex \"{filter}[v]\" -map \"[v]\"",
            codecArgs,
            $"-bf 0 -g {fps * 2} -b:v {bitrate} -maxrate {bitrate} -bufsize {bitrate}",
            "-flush_packets 1 -f h264 -");

        Console.WriteLine($"[ffmpeg] {ffmpegPath} {args}");
        _proc = Process.Start(new ProcessStartInfo(ffmpegPath, args)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        }) ?? throw new InvalidOperationException("Kunde inte starta ffmpeg");
        _proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Console.WriteLine($"[ffmpeg] {e.Data}"); };
        _proc.BeginErrorReadLine();
    }

    /// <summary>Reads access units until ffmpeg exits or <paramref name="ct"/> is cancelled.</summary>
    public IEnumerable<byte[]> AccessUnits(CancellationToken ct)
    {
        var splitter = new NalSplitter();
        var au = new AccessUnitBuilder();
        var stdout = _proc.StandardOutput.BaseStream;
        var buf = new byte[256 * 1024];
        while (!ct.IsCancellationRequested)
        {
            int n = stdout.Read(buf, 0, buf.Length);
            if (n <= 0) yield break;
            foreach (var nal in splitter.Push(buf.AsSpan(0, n)))
                if (au.Add(nal) is { } done) yield return done;
            // A frame is sent once the next one starts (adds one frame, ~16 ms at 60 fps, of delay).
        }
    }

    public void Dispose()
    {
        try { if (!_proc.HasExited) _proc.Kill(true); } catch { }
        _proc.Dispose();
    }
}

/// <summary>Splits an Annex-B byte stream into NAL units (without start codes).</summary>
public sealed class NalSplitter
{
    readonly List<byte> _buf = new();

    public IEnumerable<byte[]> Push(ReadOnlySpan<byte> data)
    {
        _buf.AddRange(data.ToArray());
        var arr = _buf.ToArray();
        var starts = new List<(int pos, int len)>();
        for (int i = 0; i + 2 < arr.Length; i++)
        {
            if (arr[i] == 0 && arr[i + 1] == 0 && arr[i + 2] == 1)
            {
                bool four = i > 0 && arr[i - 1] == 0;
                starts.Add((four ? i - 1 : i, four ? 4 : 3));
                i += 2;
            }
        }
        var output = new List<byte[]>();
        for (int k = 0; k + 1 < starts.Count; k++)
        {
            int from = starts[k].pos + starts[k].len;
            int to = starts[k + 1].pos;
            if (to > from) output.Add(arr[from..to]);
        }
        _buf.Clear();
        if (starts.Count > 0) _buf.AddRange(arr[starts[^1].pos..]);
        else _buf.AddRange(arr);
        return output;
    }
}

/// <summary>Groups NAL units into one access unit per video frame (Annex-B, 4-byte start codes).</summary>
public sealed class AccessUnitBuilder
{
    readonly MemoryStream _cur = new();
    bool _hasSlice;
    static readonly byte[] StartCode = { 0, 0, 0, 1 };

    public byte[]? Add(byte[] nal)
    {
        int type = nal[0] & 0x1F;
        bool isSlice = type is 1 or 5;
        bool firstSliceOfFrame = isSlice && nal.Length > 1 && (nal[1] & 0x80) != 0; // first_mb_in_slice == 0
        byte[]? done = null;
        if (_hasSlice && (!isSlice || firstSliceOfFrame)) done = Take();
        if (type == 9) return done; // access unit delimiter: only used as a boundary marker
        _cur.Write(StartCode);
        _cur.Write(nal);
        _hasSlice |= isSlice;
        return done;
    }

    byte[] Take()
    {
        var bytes = _cur.ToArray();
        _cur.SetLength(0);
        _hasSlice = false;
        return bytes;
    }
}
