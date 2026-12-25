using System.Diagnostics;
using System.IO;
using HashBoard.Kit;

namespace HashBoard.Lights;

/// <summary>A look kept under a name.</summary>
public sealed class LightScene
{
    public string Name { get; set; } = "";
    public string Colour { get; set; } = "#FFFFFF";
    public LightEffect Effect { get; set; }
    public LightSpeed Speed { get; set; } = LightSpeed.Normal;
    public LightFloor Floor { get; set; } = LightFloor.Low;
    public string Second { get; set; } = "#8200FF";
    public int Level { get; set; } = 2;

    public LightLook Look => LightsSettings.LookOf(Colour, Effect, Speed, Floor, Second);
}

public sealed class LightsSettings
{
    /// <summary>False until something has been picked: until then the lights are left exactly as they are.</summary>
    public bool Chosen { get; set; }
    public bool On { get; set; } = true;
    public int Level { get; set; } = 2;
    public string Colour { get; set; } = "#FFFFFF";
    public LightEffect Effect { get; set; } = LightEffect.Steady;
    public LightSpeed Speed { get; set; } = LightSpeed.Normal;
    /// <summary>How far down the effects take the light.</summary>
    public LightFloor Floor { get; set; } = LightFloor.Low;
    /// <summary>The other colour, for the effect that goes between two.</summary>
    public string Second { get; set; } = "#8200FF";
    /// <summary>Dark while the jiggler's night mode covers the screens.</summary>
    public bool DarkAtNight { get; set; } = true;
    public List<LightScene> Scenes { get; set; } = new();

    public LightLook Look => LookOf(Colour, Effect, Speed, Floor, Second);

    internal static LightLook LookOf(string colour, LightEffect effect, LightSpeed speed, LightFloor floor, string second)
    {
        static Rgb Read(string text) => Rgb.TryParse(text, out var c) ? c : new Rgb(255, 255, 255);
        return new(Read(colour), effect, speed, floor, Read(second));
    }

    static string FilePath => Path.Combine(Board.Host.DataFolder(LightsInfo.Id), "settings.json");
    public static LightsSettings Load() => KitJson.Load<LightsSettings>(FilePath);
    public void Save() => KitJson.Save(FilePath, this);

    public LightScene ToScene(string name) => new() { Name = name, Colour = Look.Colour.Hex, Effect = Effect, Speed = Speed, Floor = Floor, Second = Look.Second.Hex, Level = Level };

    public void Use(LightScene s)
    {
        Colour = s.Colour; Effect = s.Effect; Speed = s.Speed; Floor = s.Floor; Second = s.Second; Level = Math.Max(1, s.Level); On = true;
    }

    /// <summary>Keeps the look now under a name (the same name again replaces it). Null, or why not.</summary>
    public string? Keep(string name)
    {
        name = name.Trim();
        if (name.Length == 0) return "Give the scene a name.";
        if (name.Length > 30) return "That name is too long (30 letters at most).";
        var at = Scenes.FindIndex(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (at >= 0) Scenes[at] = ToScene(name); else Scenes.Add(ToScene(name));
        return null;
    }
}

/// <summary>
/// Keeps a device showing what was asked. It writes only what changed, one write at a time and off the window's thread;
/// when changes come faster than the device takes them (dragging over the colours), only the latest is sent. While a look
/// that moves is showing, it sends the next colour twenty times a second.
/// </summary>
public sealed class LightKeeper
{
    readonly ILightDevice _device;
    readonly object _gate = new();
    /// <summary>Held while the device is being told something.</summary>
    readonly object _lights = new();
    static readonly TimeSpan Beat = TimeSpan.FromMilliseconds(50);
    readonly Stopwatch _clock = Stopwatch.StartNew();
    /// <summary>Goes up when what is moving must stop or changes.</summary>
    int _run;
    DateTime _mended;
    LightTarget? _want;
    bool _again;
    Task _work = Task.CompletedTask;
    bool _working;
    LightTarget? _shown;

    public LightKeeper(ILightDevice device) => _device = device;
    public ILightDevice Device => _device;
    /// <summary>Why the last change didn't take, or "".</summary>
    public string Problem { get; private set; } = "";
    /// <summary>A look that was moving had to stop; Problem says why. Raised off the window's thread.</summary>
    public event Action? Stopped;

    /// <summary>Asks for a target; the task ends when the device has been told. Again = tell it even if nothing changed (after a sleep).</summary>
    public Task Ask(LightTarget target, bool again = false)
    {
        lock (_gate)
        {
            _want = target;
            _again |= again;
            if (!_working) { _working = true; _work = Task.Run(Work); }
            return _work;
        }
    }

    void Work()
    {
        while (true)
        {
            LightTarget want;
            lock (_gate)
            {
                if (_want == null) { _working = false; return; }
                want = _want;
                _want = null;
                if (_again) { _shown = null; _again = false; }
            }
            try { Problem = Send(want) ?? ""; }
            catch (Exception ex) { Problem = "The lights couldn't be reached: " + ex.Message; }
        }
    }

    string? Send(LightTarget want)
    {
        lock (_lights)
        {
            // Dark is dark: a look picked meanwhile waits until the lights are on again.
            if (want == _shown || want.Level == 0 && _shown?.Level == 0) return null;
            int run = ++_run;
            // OpenRGB may still be handing over the last colour, and what comes just then can be lost.
            if (_shown is { Level: > 0 } was && LightLook.Moves(was.Look.Effect)) Thread.Sleep(40);
            // Another colour or lowest point carries on where the movement was; another effect or speed starts it afresh.
            if (_shown is not { Level: > 0 } now || now.Look.Effect != want.Look.Effect || now.Look.Speed != want.Look.Speed) _clock.Restart();
            _shown = null;
            var why = _device.Show(want, want.Look.At(_clock.Elapsed.TotalSeconds));
            if (why != null) return why;
            _shown = want;
            if (want.Level > 0 && LightLook.Moves(want.Look.Effect)) _ = Task.Run(() => MoveAsync(want, run));
            return null;
        }
    }

    async Task MoveAsync(LightTarget target, int run)
    {
        Rgb? last = null;
        while (true)
        {
            await Task.Delay(Beat);
            lock (_lights)
            {
                if (run != _run) return;
                var colour = target.Look.At(_clock.Elapsed.TotalSeconds);
                if (colour == last) continue;
                string? why;
                try
                {
                    why = _device.Paint(colour);
                    // OpenRGB was closed: showing the whole look starts it again. Not over and over, if it keeps closing.
                    if (why != null && DateTime.UtcNow - _mended > TimeSpan.FromSeconds(10)) { _mended = DateTime.UtcNow; why = _device.Show(target, colour); }
                }
                catch (Exception ex) { why = "The lights couldn't be reached: " + ex.Message; }
                last = colour;
                if (why == null) continue;
                Problem = why;
                _shown = null;
                _run++;
            }
            Stopped?.Invoke();
            return;
        }
    }
}
