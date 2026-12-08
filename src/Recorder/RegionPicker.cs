using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace HashBoard.Recorder;

/// <summary>
/// Dragging out a region to record, the way a snipping tool does: every screen darkens, the owner drags a rectangle on
/// one of them, and its place in screen pixels comes back. Esc gives up.
/// </summary>
public sealed class RegionPicker : Window
{
    readonly ScreenInfo _screen;
    readonly Action<PixelRect?> _done;
    readonly Canvas _canvas = new();
    readonly Rectangle _box = new() { Stroke = Brushes.White, StrokeThickness = 2, Fill = new SolidColorBrush(Color.FromArgb(0x30, 0xff, 0xff, 0xff)), Visibility = Visibility.Collapsed };
    readonly TextBlock _hint;
    Point? _start;
    PixelRect? _startPixels;

    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    RegionPicker(ScreenInfo screen, Action<PixelRect?> done)
    {
        _screen = screen;
        _done = done;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Background = new SolidColorBrush(Color.FromArgb(0x60, 0, 0, 0));
        Cursor = Cursors.Cross;
        Left = screen.Bounds.X; Top = screen.Bounds.Y; Width = 200; Height = 200;     // put near its screen; the real place is set in pixels once it has a handle
        _hint = new TextBlock
        {
            Text = $"Drag out the part of {screen.Name.ToLowerInvariant()} to record. Esc gives up.",
            Foreground = Brushes.White, FontSize = 18, Margin = new Thickness(24), Background = new SolidColorBrush(Color.FromArgb(0x90, 0, 0, 0)), Padding = new Thickness(10, 6, 10, 6),
        };
        _canvas.Children.Add(_box);
        _canvas.Children.Add(_hint);
        Content = _canvas;
        SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(this).Handle;
            SetWindowPos(h, new IntPtr(-1), screen.Bounds.X, screen.Bounds.Y, screen.Bounds.Width, screen.Bounds.Height, 0x0040);   // HWND_TOPMOST, SWP_SHOWWINDOW
        };
        MouseLeftButtonDown += OnDown;
        MouseMove += OnMove;
        MouseLeftButtonUp += OnUp;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) _done(null); };
    }

    PixelRect PixelsAt(Point p)
    {
        var s = PointToScreen(p);
        return new PixelRect((int)Math.Round(s.X), (int)Math.Round(s.Y), 0, 0);
    }

    void OnDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(_canvas);
        _startPixels = PixelsAt(_start.Value);
        _hint.Visibility = Visibility.Collapsed;
        _box.Visibility = Visibility.Visible;
        CaptureMouse();
        Place(_start.Value, _start.Value);
    }

    void OnMove(object sender, MouseEventArgs e)
    {
        if (_start is Point s) Place(s, e.GetPosition(_canvas));
    }

    void Place(Point a, Point b)
    {
        Canvas.SetLeft(_box, Math.Min(a.X, b.X)); Canvas.SetTop(_box, Math.Min(a.Y, b.Y));
        _box.Width = Math.Abs(a.X - b.X); _box.Height = Math.Abs(a.Y - b.Y);
    }

    void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (_start is not Point || _startPixels is not PixelRect sp) return;
        ReleaseMouseCapture();
        var ep = PixelsAt(e.GetPosition(_canvas));
        int x = Math.Min(sp.X, ep.X), y = Math.Min(sp.Y, ep.Y), w = Math.Abs(sp.X - ep.X), h = Math.Abs(sp.Y - ep.Y);
        var r = new PixelRect(x, y, w, h).ClipTo(_screen.Bounds);
        _start = null;
        if (r.Width < 16 || r.Height < 16) { _box.Visibility = Visibility.Collapsed; _hint.Visibility = Visibility.Visible; return; }   // a click: try again
        _done(r);
    }

    /// <summary>Shows the picker on every screen and waits for a drag (or Esc). The region in screen pixels, or null.</summary>
    public static PixelRect? Pick(IReadOnlyList<ScreenInfo> screens)
    {
        if (screens.Count == 0) return null;
        PixelRect? result = null;
        var frame = new DispatcherFrame();
        bool finished = false;
        var windows = screens.Select(s => new RegionPicker(s, r => { if (finished) return; finished = true; result = r; frame.Continue = false; })).ToList();
        foreach (var w in windows) w.Show();
        windows[0].Activate();
        windows[0].Focus();
        Dispatcher.PushFrame(frame);
        foreach (var w in windows) { try { w.Close(); } catch (Exception) { } }
        return result;
    }
}
