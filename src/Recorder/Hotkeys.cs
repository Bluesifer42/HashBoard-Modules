using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace HashBoard.Recorder;

/// <summary>A key with modifiers, as Windows' RegisterHotKey wants it: "Ctrl+Alt+R", "F8", "Ctrl+Shift+F9", "Win+M".</summary>
public readonly record struct Hotkey(uint Modifiers, uint VirtualKey, string Text)
{
    public static bool TryParse(string? text, out Hotkey key)
    {
        key = default;
        var parts = (text ?? "").Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        uint mods = 0;
        var names = new List<string>();
        for (int i = 0; i < parts.Length - 1; i++)
        {
            switch (parts[i].ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= 2; names.Add("Ctrl"); break;
                case "alt": mods |= 1; names.Add("Alt"); break;
                case "shift": mods |= 4; names.Add("Shift"); break;
                case "win": case "windows": mods |= 8; names.Add("Win"); break;
                default: return false;
            }
        }
        var last = parts[^1].ToUpperInvariant();
        uint vk;
        if (last.Length == 1 && (char.IsAsciiLetterUpper(last[0]) || char.IsAsciiDigit(last[0]))) vk = last[0];
        else if (last.Length is 2 or 3 && last[0] == 'F' && int.TryParse(last[1..], out int f) && f is >= 1 and <= 24) vk = (uint)(0x6F + f);
        else return false;
        // A bare letter or digit would fire while typing: those need a modifier. F-keys may stand alone.
        if (mods == 0 && vk < 0x70) return false;
        names.Add(last);
        key = new Hotkey(mods, vk, string.Join("+", names));
        return true;
    }
}

/// <summary>The Recorder's global hotkeys (a message-only window, as HashBoard's voice notes use), each with what it does.</summary>
public sealed class Hotkeys : IDisposable
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    const int WmHotkey = 0x0312;
    const uint ModNoRepeat = 0x4000;
    const int BaseId = 0x5EC0;

    HwndSource? _window;
    readonly Dictionary<int, Action> _actions = new();
    readonly List<int> _registered = new();

    /// <summary>True in the screen check: nothing is registered with Windows, so the owner's own hotkeys are untouched.</summary>
    public bool Pretend { get; set; }
    /// <summary>What's wrong with the hotkeys, in words, or null.</summary>
    public string? Problem { get; private set; }

    public void Start()
    {
        if (_window != null) return;
        var p = new HwndSourceParameters("HashBoard recorder hotkeys") { ParentWindow = new IntPtr(-3), WindowStyle = 0 };   // message-only window
        _window = new HwndSource(p);
        _window.AddHook(WndProc);
    }

    /// <summary>Registers the keys to match the settings (the old ones are released first). Problem says what couldn't be.</summary>
    public void Apply(IEnumerable<(string Key, Action Do)> keys)
    {
        if (_window == null) return;
        foreach (var id in _registered) UnregisterHotKey(_window.Handle, id);
        _registered.Clear();
        _actions.Clear();
        Problem = null;
        var problems = new List<string>();
        int n = 0;
        foreach (var (text, action) in keys)
        {
            int id = BaseId + n++;
            if (!Hotkey.TryParse(text, out var key)) { problems.Add($"\"{text}\" can't be a hotkey (use Ctrl, Alt, Shift or Win with a letter, digit or F-key, or an F-key alone)"); continue; }
            if (Pretend) { _actions[id] = action; continue; }
            if (!RegisterHotKey(_window.Handle, id, key.Modifiers | ModNoRepeat, key.VirtualKey)) { problems.Add($"{key.Text} is taken by another app"); continue; }
            _registered.Add(id);
            _actions[id] = action;
        }
        if (problems.Count > 0) Problem = string.Join("; ", problems) + ".";
    }

    /// <summary>The screen check presses a hotkey without Windows.</summary>
    public void Press(int index) { if (_actions.TryGetValue(BaseId + index, out var a)) a(); }

    IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && _actions.TryGetValue(wParam.ToInt32(), out var action)) { handled = true; action(); }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        if (_window == null) return;
        foreach (var id in _registered) UnregisterHotKey(_window.Handle, id);
        _registered.Clear();
        _window.Dispose();
        _window = null;
    }
}
