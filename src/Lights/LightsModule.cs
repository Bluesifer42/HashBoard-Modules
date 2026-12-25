using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using HashBoard.Kit;
using Microsoft.Win32;

namespace HashBoard.Lights;

// Keyboard lights without the maker's app: colour, brightness, effects and scenes, and dark while the jiggler's night
// mode is on. Nothing is written to the lights until something has been picked, and then only what changed.

public static class LightsInfo
{
    public const string Id = "lights";

    public static readonly ModuleInfo Info = new(Id, "Lights",
        "Keyboard lights without the maker's app: colour, brightness, effects and scenes, and dark while night mode is on.",
        Array.Empty<string>(), Page: Id, PageTitle: "Lights")
    {
        Glyph = "\uE793",
        Commands = "hb lights status             what the lights are showing\n"
                 + "hb lights on | off\n"
                 + "hb lights colour \"NAME\"      red, sky, warm white... or #RRGGBB\n"
                 + "hb lights effect NAME [slow|normal|fast]   steady, breathe, heartbeat, candle, blend, drift, cycle or strobe\n"
                 + "hb lights floor dark|low|medium|high   how far down the effects dim\n"
                 + "hb lights second \"NAME\"      the other colour, for blend\n"
                 + "hb lights level 1-3          brightness\n"
                 + "hb lights scene \"NAME\"       use a saved scene (hb lights scenes lists them)\n"
                 + "hb lights save \"NAME\"        keep the look now as a scene\n"
                 + "hb lights get                fetch OpenRGB, which talks to the lights (once)",
    };
}

public sealed class LightsModule : IHashBoardModule, IModuleCommandAsync, IModuleSetup, IModuleStart, IModuleScreenCheck
{
    LightsPage? _page;
    LightsGuide? _guide;
    bool _started, _dark;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    static OpenRgbProgram? _program;
    /// <summary>OpenRGB, which talks to the lights (the screen check puts a pretend one here; the real one is never started in a check).</summary>
    internal static Func<ILightEngine?> Engine = () => Board.Host.ScreenCheck ? null : _program ??= new OpenRgbProgram(Path.Combine(Board.Host.DataFolder(LightsInfo.Id), "openrgb"));
    /// <summary>Whether night mode is on.</summary>
    internal static Func<bool> Night = () => Board.Host.Jiggler.Night;

    public LightsSettings Settings { get; private set; } = new();
    /// <summary>The light device found on this PC, or null.</summary>
    public LightKeeper? Keeper { get; private set; }
    /// <summary>True while night mode keeps the lights dark.</summary>
    public bool Dark => _dark;
    /// <summary>OpenRGB hasn't been fetched yet: the page and setup offer to.</summary>
    public bool NeedsEngine => Engine() is { Here: false };
    /// <summary>What is going on with OpenRGB ("Getting OpenRGB..."), or "".</summary>
    public string Doing { get; private set; } = "";
    /// <summary>Why the lights couldn't be looked for, or "".</summary>
    public string EngineProblem { get; private set; } = "";
    Task? _finding;
    public event Action? Changed;

    public ModuleInfo Info => LightsInfo.Info;
    public UserControl? CreatePage() => _page ??= new LightsPage(this);
    public bool Busy => false;

    public void Started()
    {
        if (_started) return;
        _started = true;
        Settings = LightsSettings.Load();
        _dark = Settings.DarkAtNight && Night();
        _ = FindAsync();
        _timer.Tick += (_, _) => CheckNight();
        _timer.Start();
        // A laptop can wake with the lights as the maker's app left them.
        if (!Board.Host.ScreenCheck)
            SystemEvents.PowerModeChanged += (_, e) => { if (e.Mode == PowerModes.Resume) System.Windows.Application.Current?.Dispatcher.InvokeAsync(() => ApplyAsync(again: true)); };
    }

    /// <summary>Looks for lights, if none have been found yet, and shows on them what was picked. Looking only reads.</summary>
    public Task FindAsync() => _finding is { IsCompleted: false } ? _finding : _finding = Find();

    async Task Find()
    {
        if (Keeper == null && Engine() is { Here: true } engine)
        {
            Doing = "Looking for lights...";
            Changed?.Invoke();
            string problem = "";
            OpenRgbLight? light = null;
            try { light = await Task.Run(() => OpenRgbLight.Find(engine, TimeSpan.FromSeconds(4))); if (light == null) problem = engine.Problem; }
            catch (IOException ex) { problem = "OpenRGB stopped answering: " + ex.Message; }
            if (problem.Length > 0) Board.Host.Log("lights: " + problem);
            EngineProblem = problem;
            if (light != null)
            {
                var keeper = Keeper = new LightKeeper(light);
                var ui = Dispatcher.CurrentDispatcher;
                keeper.Stopped += () => ui.InvokeAsync(() => { Board.Host.Log("lights: " + keeper.Problem); Changed?.Invoke(); });
            }
            Doing = "";
        }
        await ApplyAsync();
    }

    /// <summary>Fetches OpenRGB, then looks for lights. Null, or why not.</summary>
    public async Task<string?> GetEngineAsync()
    {
        if (Engine() is not { } engine) return "OpenRGB can't be used here.";
        if (Doing.Length > 0) return "It's already busy: " + Doing;
        Doing = "Getting OpenRGB...";
        Changed?.Invoke();
        string? why;
        try { why = await engine.GetAsync(); } finally { Doing = ""; }
        EngineProblem = why ?? "";
        if (why == null) await FindAsync(); else Changed?.Invoke();
        return why;
    }

    /// <summary>What the lights should be doing now, or null while nothing has been picked.</summary>
    public LightTarget? Target => !Settings.Chosen ? null : new(Settings.On && !_dark ? Math.Clamp(Settings.Level, 1, Keeper?.Device.Levels ?? 3) : 0, Settings.Look);

    async Task ApplyAsync(bool again = false)
    {
        if (Keeper is { } k && Target is { } t)
        {
            var was = k.Problem;
            await k.Ask(t, again);
            if (k.Problem.Length > 0 && k.Problem != was) Board.Host.Log("lights: " + k.Problem);
        }
        Changed?.Invoke();
    }

    /// <summary>Changes the settings, keeps them, and tells the lights. Null, or why the lights didn't take it.</summary>
    public async Task<string?> SetAsync(Action<LightsSettings> change, bool light = true)
    {
        change(Settings);
        if (light) Settings.Chosen = true;
        Settings.Save();
        _dark = Settings.DarkAtNight && Night();
        await ApplyAsync();
        return Keeper == null ? StatusText() : Keeper.Problem.Length > 0 ? Keeper.Problem : null;
    }

    internal void CheckNight()
    {
        bool dark = Settings.DarkAtNight && Night();
        if (dark == _dark) return;
        _dark = dark;
        _ = ApplyAsync();
    }

    public IEnumerable<SetupGuide> SetupGuides() => new[] { _guide ??= new LightsGuide(this) };
    public void ScreenCheck(ModuleCheck check) => LightsScreenCheck.Run(check, this);

    // ------------------------------------------------------------------ in words

    public static string EffectWord(LightEffect e) => e switch { LightEffect.Breathe => "Breathe", LightEffect.Cycle => "Colour cycle", LightEffect.Strobe => "Strobe", LightEffect.Heartbeat => "Heartbeat", LightEffect.Candle => "Candle", LightEffect.Blend => "Two colours", LightEffect.Drift => "Drift", _ => "Steady" };
    public static string LevelWord(int level) => level switch { <= 0 => "off", 1 => "low", 2 => "medium", _ => "high" };

    public static string LookWords(LightLook look, int level)
    {
        string colour = look.Colour.Words.ToLowerInvariant();
        string what = look.Effect switch
        {
            LightEffect.Steady => colour,
            LightEffect.Cycle => "every colour in turn",
            LightEffect.Blend => $"{colour} to {look.Second.Words.ToLowerInvariant()} and back",
            LightEffect.Drift => $"shades near {colour}",
            _ => $"{colour}, {EffectWord(look.Effect).ToLowerInvariant()}",
        };
        string how = !LightLook.HasSpeed(look.Effect) ? "" : $" ({look.Speed.ToString().ToLowerInvariant()}{(LightLook.HasFloor(look.Effect) ? ", dims to " + look.Floor.ToString().ToLowerInvariant() : "")})";
        return $"{what}{how}, {LevelWord(level)} brightness";
    }

    public string StatusText()
    {
        if (Doing.Length > 0) return Doing;
        if (NeedsEngine) return "Lights needs OpenRGB, the free program that talks to them, and it isn't here yet." + (EngineProblem.Length > 0 ? " " + EngineProblem : "");
        if (Keeper == null) return EngineProblem.Length > 0 ? EngineProblem : "No lights that this version can control were found on this PC.";
        var name = Keeper.Device.Name;
        if (Keeper.Problem.Length > 0) return $"{name}: {Keeper.Problem}";
        if (!Settings.Chosen) return $"{name}: found, and left as it is until you pick something.";
        var look = LookWords(Settings.Look, Settings.Level);
        return !Settings.On ? $"{name}: off." : _dark ? $"{name}: dark while night mode is on. Then: {look}." : $"{name}: {look}.";
    }

    // ------------------------------------------------------------------ hb lights

    public ModuleReply Command(IReadOnlyList<string> args, string caller) => new(false, "hb lights needs a newer HashBoard.");

    public async Task<ModuleReply> CommandAsync(IReadOnlyList<string> args, string caller)
    {
        string verb = args.Count > 1 ? args[1].ToLowerInvariant() : "status";
        string rest = string.Join(" ", args.Skip(2)).Trim();
        async Task<ModuleReply> Do(Action<LightsSettings> change) => await SetAsync(change) is string why ? new(false, why) : new(true, StatusText());
        switch (verb)
        {
            case "status": return new(true, StatusText());
            case "get": return await GetEngineAsync() is string no ? new(false, no) : new(true, StatusText());
            case "on": return await Do(s => s.On = true);
            case "off": return await Do(s => s.On = false);
            case "colour": case "color":
                if (!Rgb.TryParse(rest, out var c)) return new(false, "Use a name or #RRGGBB. Names: " + string.Join(", ", Rgb.Named.Select(n => n.Name.ToLowerInvariant())) + ".");
                return await Do(s => { s.Colour = c.Hex; s.On = true; if (s.Effect == LightEffect.Cycle) s.Effect = LightEffect.Steady; });
            case "level":
                if (!int.TryParse(rest, out int level) || level < 1 || level > 3) return new(false, "Use: hb lights level 1, 2 or 3 (hb lights off turns them off).");
                return await Do(s => { s.Level = level; s.On = true; });
            case "effect":
            {
                var effect = args.Count > 2 ? args[2] : "";
                var speed = args.Count > 3 ? args[3] : "";
                if (!TryName<LightEffect>(effect, out var e) || (speed.Length > 0 && !TryName<LightSpeed>(speed, out _))) return new(false, "Use: hb lights effect steady|breathe|heartbeat|candle|blend|drift|cycle|strobe [slow|normal|fast]");
                return await Do(s => { s.Effect = e; if (TryName<LightSpeed>(speed, out var sp)) s.Speed = sp; s.On = true; });
            }
            case "floor":
                if (!TryName<LightFloor>(rest, out var floor)) return new(false, "Use: hb lights floor dark|low|medium|high (how far down breathe, heartbeat, candle and strobe dim).");
                return await Do(s => { s.Floor = floor; s.On = true; });
            case "second":
                if (!Rgb.TryParse(rest, out var other)) return new(false, "Use a name or #RRGGBB. Names: " + string.Join(", ", Rgb.Named.Select(n => n.Name.ToLowerInvariant())) + ".");
                return await Do(s => { s.Second = other.Hex; s.Effect = LightEffect.Blend; s.On = true; });
            case "scenes":
                return new(true, Settings.Scenes.Count == 0 ? "No scenes yet. hb lights save \"NAME\" keeps the look now." : string.Join("\n", Settings.Scenes.Select(s => $"{s.Name}: {SceneWords(s)}")));
            case "scene":
            {
                var scene = Settings.Scenes.FirstOrDefault(s => string.Equals(s.Name, rest, StringComparison.OrdinalIgnoreCase));
                if (scene == null) return new(false, $"There's no scene called \"{rest}\". hb lights scenes lists them.");
                return await Do(s => s.Use(scene));
            }
            case "save":
            {
                if (!Settings.Chosen) return new(false, "Pick a colour first: there's no look to keep yet.");
                if (Settings.Keep(rest) is string why) return new(false, why);
                Settings.Save();
                Changed?.Invoke();
                return new(true, $"Kept as \"{rest}\": {SceneWords(Settings.Scenes.First(s => string.Equals(s.Name, rest, StringComparison.OrdinalIgnoreCase)))}");
            }
            default: return new(false, "Use: hb lights status | get | on | off | colour NAME | effect NAME [speed] | floor NAME | second COLOUR | level 1-3 | scene NAME | scenes | save NAME");
        }
    }

    public static string SceneWords(LightScene s) => LookWords(s.Look, s.Level);

    /// <summary>An enum by its name only (Enum.TryParse would take any number too).</summary>
    static bool TryName<T>(string text, out T value) where T : struct, Enum
    {
        foreach (var v in Enum.GetValues<T>())
            if (string.Equals(v.ToString(), text, StringComparison.OrdinalIgnoreCase)) { value = v; return true; }
        value = default;
        return false;
    }
}
