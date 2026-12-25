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
    public int Level { get; set; } = 2;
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
    /// <summary>Dark while the jiggler's night mode covers the screens.</summary>
    public bool DarkAtNight { get; set; } = true;
    public List<LightScene> Scenes { get; set; } = new();

    public LightLook Look => new(Rgb.TryParse(Colour, out var c) ? c : new Rgb(255, 255, 255), Effect, Speed);

    static string FilePath => Path.Combine(Board.Host.DataFolder(LightsInfo.Id), "settings.json");
    public static LightsSettings Load() => KitJson.Load<LightsSettings>(FilePath);
    public void Save() => KitJson.Save(FilePath, this);

    public LightScene ToScene(string name) => new() { Name = name, Colour = Look.Colour.Hex, Effect = Effect, Speed = Speed, Level = Level };

    public void Use(LightScene s)
    {
        Colour = s.Colour; Effect = s.Effect; Speed = s.Speed; Level = Math.Max(1, s.Level); On = true;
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
/// when changes come faster than the device takes them (dragging over the colours), only the latest is sent.
/// </summary>
public sealed class LightKeeper
{
    readonly ILightDevice _device;
    readonly object _gate = new();
    LightTarget? _want;
    bool _again;
    Task _work = Task.CompletedTask;
    bool _working;
    LightTarget? _shown;

    public LightKeeper(ILightDevice device) => _device = device;
    public ILightDevice Device => _device;
    /// <summary>Why the last change didn't take, or "".</summary>
    public string Problem { get; private set; } = "";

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
        // Dark is dark: a look picked meanwhile waits until the lights are on again.
        if (want == _shown || want.Level == 0 && _shown?.Level == 0) return null;
        var why = _device.Show(want);
        _shown = why == null ? want : null;
        return why;
    }
}
