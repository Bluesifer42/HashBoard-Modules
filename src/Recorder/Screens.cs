using System.Runtime.InteropServices;
using System.Text;
using HashBoard.Kit;

namespace HashBoard.Recorder;

/// <summary>A rectangle in screen pixels (the virtual desktop's coordinates: the main screen's top left is 0,0).</summary>
public readonly record struct PixelRect(int X, int Y, int Width, int Height)
{
    public int Right => X + Width;
    public int Bottom => Y + Height;
    public bool Contains(PixelRect r) => r.X >= X && r.Y >= Y && r.Right <= Right && r.Bottom <= Bottom;
    public bool Overlaps(PixelRect r) => r.X < Right && r.Right > X && r.Y < Bottom && r.Bottom > Y;
    public PixelRect ClipTo(PixelRect r)
    {
        int x = Math.Max(X, r.X), y = Math.Max(Y, r.Y), right = Math.Min(Right, r.Right), bottom = Math.Min(Bottom, r.Bottom);
        return right <= x || bottom <= y ? new(x, y, 0, 0) : new(x, y, right - x, bottom - y);
    }
    public static PixelRect Union(IEnumerable<PixelRect> rects)
    {
        int x = int.MaxValue, y = int.MaxValue, r = int.MinValue, b = int.MinValue;
        foreach (var q in rects) { x = Math.Min(x, q.X); y = Math.Min(y, q.Y); r = Math.Max(r, q.Right); b = Math.Max(b, q.Bottom); }
        return x == int.MaxValue ? default : new(x, y, r - x, b - y);
    }
    public override string ToString() => $"{Width}x{Height} at {X},{Y}";
    /// <summary>"x,y,w,h" (hb record --region).</summary>
    public string Text => $"{X},{Y},{Width},{Height}";
    public static bool TryParse(string? text, out PixelRect rect)
    {
        rect = default;
        var p = (text ?? "").Split(',', StringSplitOptions.TrimEntries);
        if (p.Length != 4) return false;
        var n = new int[4];
        for (int i = 0; i < 4; i++) if (!int.TryParse(p[i], out n[i])) return false;
        if (n[2] <= 0 || n[3] <= 0) return false;
        rect = new(n[0], n[1], n[2], n[3]);
        return true;
    }
}

/// <summary>
/// One screen. Number = how the Recorder calls it (1 = the main screen, then left to right, top to bottom).
/// Adapter/Output = where ffmpeg's fast capture (ddagrab) finds it, found by the capture probe (null = the fast
/// capture can't take it, so GDI capture is used); Transpose = how its frames have to be turned (a portrait monitor
/// comes off the card sideways: 1 = clockwise, 2 = anticlockwise).
/// </summary>
public sealed record ScreenInfo(int Number, string Device, PixelRect Bounds, bool Primary, int? Adapter = null, int? Output = null, int Transpose = 0)
{
    public bool Portrait => Bounds.Height > Bounds.Width;
    /// <summary>Whether ffmpeg's fast capture (the Desktop Duplication API) can take this screen.</summary>
    public bool FastCapture => Adapter != null && Output != null;
    public string Name => $"Screen {Number}";
    public string Describe() => $"{Name}: {Bounds.Width}x{Bounds.Height}" + (Primary ? ", main" : "") + (Portrait ? ", portrait" : "");
    /// <summary>"card 0 output 1, turned upright" or "not on the card's capture".</summary>
    public string CaptureWhere => FastCapture ? $"card {Adapter} output {Output}" + (Transpose != 0 ? ", turned upright" : "") : "not on the card's capture";
}

/// <summary>Finds the screens: Windows' list (position, size, which is main), with the capture probe's map laid over it.</summary>
public static class Screens
{
    /// <summary>The screens as Windows lists them. The screen check swaps in its own.</summary>
    public static Func<List<ScreenInfo>> Source { get; set; } = Read;

    public static List<ScreenInfo> List()
    {
        try { return Source(); } catch (Exception ex) { Board.Host.Log("record: screens: " + ex.Message); return new(); }
    }

    /// <summary>Numbers the screens: the main one first, then by position. Pure, so the tests can check it.</summary>
    public static List<ScreenInfo> Number(IEnumerable<ScreenInfo> raw)
    {
        var ordered = raw.OrderByDescending(s => s.Primary).ThenBy(s => s.Bounds.X).ThenBy(s => s.Bounds.Y).ToList();
        return ordered.Select((s, i) => s with { Number = i + 1 }).ToList();
    }

    /// <summary>A string that changes when a screen is added, removed, moved or turned (the capture map is for one layout).</summary>
    public static string Layout(IEnumerable<ScreenInfo> screens) => string.Join(";", screens.OrderBy(s => s.Device).Select(s => $"{s.Device}={s.Bounds.Text}"));

    /// <summary>Lays a capture map over the screens (by device name). A map for another layout is ignored.</summary>
    public static List<ScreenInfo> WithMap(IEnumerable<ScreenInfo> screens, CaptureMap? map)
    {
        var list = screens.ToList();
        if (map == null || map.Layout != Layout(list)) return list;
        return list.Select(s => map.Entries.FirstOrDefault(e => e.Device.Equals(s.Device, StringComparison.OrdinalIgnoreCase)) is { } e
            ? s with { Adapter = e.Adapter, Output = e.Output, Transpose = e.Transpose } : s).ToList();
    }

    static List<ScreenInfo> Read()
    {
        var raw = new List<ScreenInfo>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr h, IntPtr _, ref RECT _, IntPtr _) =>
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            if (GetMonitorInfo(h, ref mi))
            {
                var r = mi.rcMonitor;
                raw.Add(new ScreenInfo(0, mi.szDevice, new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), (mi.dwFlags & 1) != 0));
            }
            return true;
        }, IntPtr.Zero);
        return Number(raw);
    }

    // ------------------------------------------------------------------ Win32

    delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX info);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor, rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string szDevice;
    }
}

/// <summary>A window on the desktop that can be recorded (its outer bounds, without the shadow).</summary>
public sealed record WindowInfo(IntPtr Handle, string Title, string Program, PixelRect Bounds);

/// <summary>The windows on the desktop, as the Recorder lists them (visible, with a title, not HashBoard's own).</summary>
public static class DesktopWindows
{
    public static Func<List<WindowInfo>> Source { get; set; } = Read;

    public static List<WindowInfo> List()
    {
        try { return Source(); } catch (Exception ex) { Board.Host.Log("record: windows: " + ex.Message); return new(); }
    }

    /// <summary>The window whose title holds <paramref name="text"/> (whole title first, then a part of it, case ignored).</summary>
    public static WindowInfo? Find(IEnumerable<WindowInfo> windows, string text)
    {
        var list = windows.ToList();
        return list.FirstOrDefault(w => w.Title.Equals(text, StringComparison.OrdinalIgnoreCase))
            ?? list.FirstOrDefault(w => w.Title.Contains(text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>A window's bounds now (it may have moved since it was listed), or null when it has gone.</summary>
    public static PixelRect? BoundsOf(IntPtr handle)
    {
        if (!IsWindow(handle) || !IsWindowVisible(handle) || IsIconic(handle)) return null;
        return Bounds(handle);
    }

    static PixelRect? Bounds(IntPtr h)
    {
        if (DwmGetWindowAttribute(h, 9, out var r, Marshal.SizeOf<Screens.RECT>()) != 0 && !GetWindowRect(h, out r)) return null;    // 9 = DWMWA_EXTENDED_FRAME_BOUNDS
        return r.Right > r.Left && r.Bottom > r.Top ? new PixelRect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top) : null;
    }

    static List<WindowInfo> Read()
    {
        var list = new List<WindowInfo>();
        int self = Environment.ProcessId;
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h)) return true;
            if (DwmGetWindowAttributeInt(h, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return true;   // 14 = DWMWA_CLOAKED (another desktop, or hidden by Windows)
            long style = GetWindowLongPtr(h, -20).ToInt64();                                                       // GWL_EXSTYLE
            if ((style & 0x80) != 0) return true;                                                                  // WS_EX_TOOLWINDOW
            int len = GetWindowTextLength(h);
            if (len == 0) return true;
            var sb = new StringBuilder(len + 1);
            GetWindowText(h, sb, sb.Capacity);
            var title = sb.ToString().Trim();
            if (title.Length == 0) return true;
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == self) return true;
            string program = "";
            try { program = System.Diagnostics.Process.GetProcessById((int)pid).ProcessName; } catch (Exception) { }
            if (program is "ApplicationFrameHost" && title is "Settings" or "Microsoft Text Input Application") return true;
            if (Bounds(h) is { Width: >= 32, Height: >= 32 } b) list.Add(new WindowInfo(h, title, program, b));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr data);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder text, int max);
    [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr h);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out Screens.RECT rect);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out Screens.RECT value, int size);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] static extern int DwmGetWindowAttributeInt(IntPtr h, int attr, out int value, int size);
}
