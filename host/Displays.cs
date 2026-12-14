using System.Runtime.InteropServices;
using Vortice.DXGI;

namespace DuetHost;

public record DisplayOutput(int Index, int AdapterIndex, int OutputIndex, string Adapter, string DeviceName,
    int Left, int Top, int Width, int Height);

public static class Displays
{
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    /// <summary>We need real pixel coordinates for both capture and touch injection.</summary>
    public static void MakeDpiAware()
    {
        try { SetProcessDpiAwarenessContext(new IntPtr(-4)); } catch { /* older Windows */ }
    }

    /// <summary>Lists every monitor as DXGI sees it (same numbering that ffmpeg's ddagrab uses).</summary>
    public static List<DisplayOutput> List()
    {
        var result = new List<DisplayOutput>();
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        for (uint a = 0; factory.EnumAdapters1(a, out var adapter).Success; a++)
        {
            using (adapter)
            {
                var adapterName = adapter.Description1.Description;
                for (uint o = 0; adapter.EnumOutputs(o, out var output).Success; o++)
                {
                    using (output)
                    {
                        var d = output.Description;
                        if (!d.AttachedToDesktop) continue;
                        var r = d.DesktopCoordinates;
                        result.Add(new DisplayOutput(result.Count, (int)a, (int)o, adapterName, d.DeviceName,
                            r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top));
                    }
                }
            }
        }
        return result;
    }
}
