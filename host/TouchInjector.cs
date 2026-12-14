using System.Runtime.InteropServices;

namespace DuetHost;

/// <summary>
/// Turns touches from the iPad into real Windows touch input (so scrolling, pinch and
/// long-press work like a touchscreen). Use --mouse to get plain mouse clicks instead.
/// </summary>
public sealed class TouchInjector : IDisposable
{
    readonly DisplayOutput _display;
    readonly bool _mouseMode;
    readonly Dictionary<uint, (int x, int y)> _active = new();
    readonly object _lock = new();
    readonly Timer _keepAlive;
    bool _touchReady;

    public TouchInjector(DisplayOutput display, bool mouseMode)
    {
        _display = display;
        _mouseMode = mouseMode;
        if (!mouseMode)
        {
            _touchReady = InitializeTouchInjection(10, TOUCH_FEEDBACK_DEFAULT);
            if (!_touchReady)
                Console.WriteLine($"Touch-injektion gick inte att starta (fel {Marshal.GetLastWin32Error()}), använder mus.");
        }
        // Windows drops contacts that are not refreshed, so held fingers are re-sent regularly.
        _keepAlive = new Timer(_ => Refresh(), null, 100, 100);
    }

    public void Handle(byte phase, byte id, float nx, float ny)
    {
        int x = _display.Left + (int)Math.Round(Math.Clamp(nx, 0f, 1f) * (_display.Width - 1));
        int y = _display.Top + (int)Math.Round(Math.Clamp(ny, 0f, 1f) * (_display.Height - 1));
        lock (_lock)
        {
            if (_mouseMode || !_touchReady) { Mouse(phase, id, x, y); return; }
            uint pid = (uint)(id % 10);
            switch (phase)
            {
                case 0: _active[pid] = (x, y); Inject(pid, POINTER_FLAG_DOWN | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT); break;
                case 1: if (_active.ContainsKey(pid)) { _active[pid] = (x, y); Inject(null, 0); } break;
                default:
                    if (_active.ContainsKey(pid))
                    {
                        _active[pid] = (x, y);
                        Inject(pid, POINTER_FLAG_UP | (phase == 3 ? POINTER_FLAG_CANCELED : 0));
                        _active.Remove(pid);
                    }
                    break;
            }
        }
    }

    public void ReleaseAll()
    {
        lock (_lock)
        {
            foreach (var pid in _active.Keys.ToList())
            {
                Inject(pid, POINTER_FLAG_UP | POINTER_FLAG_CANCELED);
                _active.Remove(pid);
            }
        }
    }

    void Refresh()
    {
        lock (_lock) { if (_active.Count > 0 && !_mouseMode && _touchReady) Inject(null, 0); }
    }

    /// <summary>Every injection frame must list all active contacts; <paramref name="changed"/> gets <paramref name="flags"/>.</summary>
    void Inject(uint? changed, uint flags)
    {
        var contacts = new POINTER_TOUCH_INFO[_active.Count];
        int i = 0;
        foreach (var (pid, (x, y)) in _active)
        {
            uint f = pid == changed ? flags : POINTER_FLAG_UPDATE | POINTER_FLAG_INRANGE | POINTER_FLAG_INCONTACT;
            contacts[i++] = new POINTER_TOUCH_INFO
            {
                pointerInfo = new POINTER_INFO
                {
                    pointerType = PT_TOUCH,
                    pointerId = pid,
                    pointerFlags = f,
                    ptPixelLocation = new POINT { X = x, Y = y },
                },
                touchMask = TOUCH_MASK_CONTACTAREA,
                rcContact = new RECT { Left = x - 2, Top = y - 2, Right = x + 2, Bottom = y + 2 },
            };
        }
        if (contacts.Length > 0 && !InjectTouchInput((uint)contacts.Length, contacts))
            Console.WriteLine($"InjectTouchInput fel {Marshal.GetLastWin32Error()}");
    }

    void Mouse(byte phase, byte id, int x, int y)
    {
        if (id != 0 && phase != 2 && phase != 3) return; // only the first finger drives the mouse
        SetCursorPos(x, y);
        uint flags = phase switch { 0 => MOUSEEVENTF_LEFTDOWN, 2 or 3 => MOUSEEVENTF_LEFTUP, _ => 0u };
        if (flags == 0) return;
        var input = new INPUT { type = INPUT_MOUSE, mi = new MOUSEINPUT { dwFlags = flags } };
        SendInput(1, new[] { input }, Marshal.SizeOf<INPUT>());
    }

    public void Dispose()
    {
        _keepAlive.Dispose();
        ReleaseAll();
    }

    // ---- Win32 ----
    const uint TOUCH_FEEDBACK_DEFAULT = 1;
    const uint PT_TOUCH = 2;
    const uint POINTER_FLAG_INRANGE = 0x2, POINTER_FLAG_INCONTACT = 0x4, POINTER_FLAG_CANCELED = 0x8000;
    const uint POINTER_FLAG_DOWN = 0x10000, POINTER_FLAG_UPDATE = 0x20000, POINTER_FLAG_UP = 0x40000;
    const uint TOUCH_MASK_CONTACTAREA = 0x1;
    const uint INPUT_MOUSE = 0, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct POINTER_INFO
    {
        public uint pointerType, pointerId, frameId, pointerFlags;
        public IntPtr sourceDevice, hwndTarget;
        public POINT ptPixelLocation, ptHimetricLocation, ptPixelLocationRaw, ptHimetricLocationRaw;
        public uint dwTime, historyCount;
        public int InputData;
        public uint dwKeyStates;
        public ulong PerformanceCount;
        public int ButtonChangeType;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct POINTER_TOUCH_INFO
    {
        public POINTER_INFO pointerInfo;
        public uint touchFlags, touchMask;
        public RECT rcContact, rcContactRaw;
        public uint orientation, pressure;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Explicit)]
    struct INPUT
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(8)] public MOUSEINPUT mi; // 8 = pointer alignment on x64
    }

    [DllImport("user32.dll", SetLastError = true)] static extern bool InitializeTouchInjection(uint maxCount, uint dwMode);
    [DllImport("user32.dll", SetLastError = true)] static extern bool InjectTouchInput(uint count, [In] POINTER_TOUCH_INFO[] contacts);
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll", SetLastError = true)] static extern uint SendInput(uint n, INPUT[] inputs, int size);
}
