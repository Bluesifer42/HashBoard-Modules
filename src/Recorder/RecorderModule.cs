using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using HashBoard.Kit;

namespace HashBoard.Recorder;

// Screen recording with ffmpeg: all screens, one screen, a dragged region or a window, into an MP4 that plays
// anywhere. Started and stopped from the Recorder page, a hotkey or hb record (an agent records while it runs a
// test). Marks while recording; clips cut exactly between two times. Silent video, encoded on the graphics card.

public static class RecorderInfo
{
    public const string Id = "record";

    public static readonly ModuleInfo Info = new(Id, "Recorder",
        "Screen recording: all screens, one screen, a region or a window, into an MP4. Hotkeys, marks, clips; hb record lets an agent record while it tests.",
        Array.Empty<string>(), Page: Id, PageTitle: "Recorder")
    {
        Glyph = "",
        Commands = "hb record start [screen:2|all|region|window] [--window \"title\"] [--region x,y,w,h] [--for 10m] [--name \"...\"]   start recording (what the page has picked, unless told)\n"
                 + "hb record stop               stop, and print the finished file's path\n"
                 + "hb record mark [\"label\"]     drop a mark at this moment of the recording\n"
                 + "hb record status             what's recording, the last recording, where files go\n"
                 + "hb record list               the recordings kept on the list, newest first\n"
                 + "hb record screens            the screens, as the Recorder numbers them\n"
                 + "hb record windows            the windows that can be recorded",
    };
}

public sealed class RecorderModule : IHashBoardModule, IModuleCommandAsync, IModuleSetup, IModuleTasks, IModuleBusySigns, IModuleStart, IModuleScreenCheck
{
    RecorderPage? _page;
    RecorderGuide? _guide;
    bool _started;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public Recorder Recorder { get; private set; } = null!;   // set by Started
    public RecorderSettings Settings { get; private set; } = new();
    public Hotkeys Hotkeys { get; } = new();
    public event Action? Changed;

    public ModuleInfo Info => RecorderInfo.Info;
    public UserControl? CreatePage() => _page ??= new RecorderPage(this);
    public bool Busy => Recorder?.Running == true;

    public void Started()
    {
        if (_started) return;
        _started = true;
        Settings = RecorderSettings.Load();
        Recorder = new Recorder();
        Recorder.Changed += () => Application().InvokeAsync(() => Changed?.Invoke());
        Recorder.Finished += j => Application().InvokeAsync(() => OnFinished(j));
        Recorder.Resume();
        Hotkeys.Pretend = Board.Host.ScreenCheck;
        Hotkeys.Start();
        ApplyHotkeys();
        Map = CaptureMap.Load();
        _timer.Tick += (_, _) => { if (Recorder.Running) Changed?.Invoke(); };
        _timer.Start();
        _ = ProbeAsync();
    }

    // ------------------------------------------------------------------ the capture map: which card output is which screen

    /// <summary>The probe's findings for the screens as they are (null until it has looked).</summary>
    public CaptureMap? Map { get; private set; }
    public bool Probing { get; private set; }

    /// <summary>
    /// Looks at the card's outputs and matches them to the screens (a few seconds, in the background), unless the
    /// map already fits this layout of screens. Force = look again anyway (the setup's Check again).
    /// </summary>
    public async Task ProbeAsync(bool force = false)
    {
        if (_probe is { IsCompleted: false } running) { await running; return; }     // one already looking: that's the answer
        var raw = Screens.List();
        var layout = Screens.Layout(raw);
        if (!force && Map?.Layout == layout && Map.Version == CaptureProbe.Version) return;
        if (FfmpegPath is not string ffmpeg || Caps is not { Ddagrab: true, Gdigrab: true }) return;
        Probing = true;
        Changed?.Invoke();
        try
        {
            _probe = Task.Run(() => CaptureProbe.Probe(ffmpeg, raw));
            var map = await _probe;
            Map = map;
            map.Save();
            ForgetScreens();
            Board.Host.Log("record: capture probe: " + string.Join("; ", map.Notes));
        }
        catch (Exception ex) { Board.Host.Log("record: capture probe failed: " + ex.Message); }
        finally { Probing = false; }
        Changed?.Invoke();
    }
    Task<CaptureMap>? _probe;

    static Dispatcher Application() => System.Windows.Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

    public void ReloadSettings() { Settings = RecorderSettings.Load(); ApplyHotkeys(); }

    public void ApplyHotkeys()
    {
        var keys = new List<(string, Action)>();
        if (Settings.Hotkeys)
        {
            keys.Add((Settings.RecordHotkey, () => _ = ToggleAsync("hotkey")));
            keys.Add((Settings.MarkHotkey, () => { if (Recorder.Mark("") == null) Board.Host.Notify("record", "Mark", $"At {CapturePlan.Clock(Recorder.Current!.Length)} of the recording."); }));
        }
        Hotkeys.Apply(keys);
        if (Hotkeys.Problem is string p) Board.Host.Log("record: hotkeys: " + p);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ what can be recorded

    public string? FfmpegPath => Ffmpeg.Find(Settings.FfmpegPath);
    public FfmpegCaps? Caps => FfmpegPath is string p ? Ffmpeg.Caps(p) : null;

    List<ScreenInfo>? _screens;
    DateTime _screensAt;

    /// <summary>Asks for the screens afresh next time (the screen check swaps in its own).</summary>
    public void ForgetScreens() => _screens = null;

    /// <summary>The screens now (asked again every few seconds: monitors come and go).</summary>
    public List<ScreenInfo> ScreensNow()
    {
        if (_screens == null || DateTime.Now - _screensAt > TimeSpan.FromSeconds(5))
        {
            var raw = Screens.List();
            if (Map != null && Map.Layout != Screens.Layout(raw) && !Probing && !Board.Host.ScreenCheck) _ = ProbeAsync();    // a screen came or went: look again
            _screens = Screens.WithMap(raw, Map);
            _screensAt = DateTime.Now;
        }
        return _screens;
    }

    /// <summary>Works out what a choice would record now. Null and why when it can't.</summary>
    public (CapturePlan? Plan, string? Why) PlanFor(string choice, string region, string windowTitle, int? maxSeconds)
    {
        if (Caps is not { } caps) return (null, FfmpegPath == null ? "ffmpeg isn't installed (Recorder setup has the link)." : "ffmpeg didn't answer (Recorder setup).");
        var screens = ScreensNow();
        var (target, why) = CapturePlan.ChooseTarget(choice, screens, region, windowTitle, choice.Trim().ToLowerInvariant() == "window" ? DesktopWindows.List() : Array.Empty<WindowInfo>());
        if (target == null) return (null, why);
        return CapturePlan.Make(target, screens, caps, Settings, maxSeconds ?? Settings.MaxMinutes * 60);
    }

    /// <summary>Starts a recording of a choice. Null, or why not.</summary>
    public string? Start(string choice, string region, string windowTitle, int? maxSeconds, string name, string caller)
    {
        if (Recorder.Running) return $"A recording is going already ({Recorder.Current!.Short}, {CapturePlan.Clock(Recorder.Current.Length)}). Stop it first.";
        var (plan, why) = PlanFor(choice, region, windowTitle, maxSeconds);
        if (plan == null) return why;
        bool lifted = LiftNight(plan);
        var err = Recorder.Start(plan, Settings, name, caller, Naming.ProjectOf(caller));
        if (err != null) { if (lifted) RestoreNight(); return err; }
        if (lifted && Recorder.Current is { } j) j.NightLifted = true;
        Changed?.Invoke();
        return null;
    }

    /// <summary>Stops the recording and waits for its file. The recording, or why not.</summary>
    public async Task<(Recording? Job, string? Why)> StopAsync()
    {
        var (job, why) = await Recorder.StopAsync();
        Changed?.Invoke();
        return (job, why);
    }

    async Task ToggleAsync(string who)
    {
        if (Recorder.Running) { await StopAsync(); return; }
        if (Start(Settings.Target, Settings.Region, Settings.WindowTitle, null, "", who) is string why) Board.Host.Notify("record", "Couldn't start recording", why, toast: true);
    }

    // ------------------------------------------------------------------ night mode

    /// <summary>Switches night mode off for a recording of a screen it covers (when the setting says so). True if it did.</summary>
    bool LiftNight(CapturePlan plan)
    {
        if (!Settings.LiftNightMode) return false;
        var jig = Board.Host.Jiggler;
        if (!jig.Night) return false;
        var covered = plan.Target.ScreensCovered(ScreensNow()).Where(s => !jig.NightSkipScreens.Contains(s.Device, StringComparer.OrdinalIgnoreCase)).ToList();
        if (covered.Count == 0) return false;
        if (jig.SetNight(false) is string why) { Board.Host.Log("record: couldn't lift night mode: " + why); return false; }
        Board.Host.Log("record: night mode lifted for the recording");
        return true;
    }

    void RestoreNight()
    {
        var jig = Board.Host.Jiggler;
        if (jig.Running && !jig.Night && jig.SetNight(true) == null) Board.Host.Log("record: night mode back on");
    }

    void OnFinished(Recording j)
    {
        if (j.NightLifted) RestoreNight();
        if (j.State == RecState.Done)
            Board.Host.Notify("record", $"Recorded: {j.Short}, {CapturePlan.Clock(j.Length)}", $"{Path.GetFileName(j.File)} ({KitUi.Size(j.Bytes)}) in {Path.GetDirectoryName(j.File)}", toast: j.Caller is "hotkey" or "page");
        else if (j.State == RecState.Failed) Board.Host.Notify("record", "The recording didn't finish", j.Error, toast: true);
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ HashBoard's views of it

    public IEnumerable<SetupGuide> SetupGuides() => new[] { _guide ??= new RecorderGuide(this) };

    public IEnumerable<ModuleTask> Tasks(DateTime now)
    {
        if (Recorder == null) yield break;
        if (Recorder.Current is { } j)
        {
            double? fraction = j.MaxSeconds > 0 ? Math.Clamp(j.Seconds / j.MaxSeconds, 0, 1) : null;
            yield return new ModuleTask("Recording", j.Short, j.State == RecState.Finishing ? null : fraction,
                j.State == RecState.Finishing ? "finishing the file" : $"{CapturePlan.Clock(j.Length)} · {KitUi.Size(j.Bytes)}" + (j.Marks.Count > 0 ? $" · {j.Marks.Count} mark{(j.Marks.Count == 1 ? "" : "s")}" : ""), true);
            yield break;
        }
        if (Recorder.Jobs.LastOrDefault() is { Ended: DateTime ended } last && now - ended < TimeSpan.FromHours(6))
            yield return new ModuleTask("Recording", last.Short, last.State == RecState.Done ? 1 : null,
                last.State == RecState.Done ? $"{CapturePlan.Clock(last.Length)} · {KitUi.Size(last.Bytes)} · {Path.GetFileName(last.File)}" : last.Error, false, last.State == RecState.Failed);
    }

    public IEnumerable<ModuleBusySign> BusySigns(DateTime now)
    {
        if (Recorder?.Current is { } j) yield return new ModuleBusySign($"recording {j.Short}", true);
    }

    // ------------------------------------------------------------------ hb record

    /// <summary>For a HashBoard from before kit 1.4 (or a caller that can't wait): the same, run off this thread so a stop can't hang the window.</summary>
    public ModuleReply Command(IReadOnlyList<string> args, string caller) => Task.Run(() => CommandAsync(args, caller)).GetAwaiter().GetResult();

    public async Task<ModuleReply> CommandAsync(IReadOnlyList<string> args, string caller)
    {
        var a = Args.Parse(args.Skip(1));
        switch (a.Word(0))
        {
            case "": case "status": return new(true, StatusText());
            case "start":
            {
                string choice = a.Word(1).Length > 0 ? a.Word(1) : Settings.Target;
                if (a.Has("window")) choice = "window";
                if (a.Has("region")) choice = "region";
                if (a.Has("screen")) choice = "screen:" + a.Get("screen");
                if (a.Has("all")) choice = "all";
                int? max = null;
                if (a.Get("for") is string f)
                {
                    if (!CapturePlan.TryParseDuration(f, out var span)) return new(false, $"Can't read --for \"{f}\". Use 10m, 90s, 1h30m.");
                    max = (int)Math.Min(span.TotalSeconds, 12 * 3600);
                }
                var why = Start(choice, a.Get("region") ?? Settings.Region, a.Get("window") ?? Settings.WindowTitle, max, a.Get("name") ?? "", caller);
                if (why != null) return new(false, why);
                var j = Recorder.Current!;
                return new(true, $"Recording {j.What} with {j.Encoder}, {j.FrameRate} fps, to {j.File}\nIt stops by itself after {CapturePlan.Clock(TimeSpan.FromSeconds(j.MaxSeconds))}. Stop it with: hb record stop   (hb record mark \"label\" drops a mark)");
            }
            case "stop":
            {
                if (!Recorder.Running) return new(false, "Nothing is recording.");
                var (job, why) = await StopAsync();
                if (job == null) return new(false, why ?? "Nothing is recording.");
                if (job.State != RecState.Done) return new(false, "The recording didn't finish: " + job.Error);
                return new(true, $"Stopped. {CapturePlan.Clock(job.Length)}, {KitUi.Size(job.Bytes)}, {job.Width}x{job.Height}:\n{job.File}"
                    + (job.Marks.Count > 0 ? "\nMarks: " + string.Join(", ", job.Marks.Select(m => CapturePlan.Clock(m.At) + (m.Label.Length > 0 ? $" {m.Label}" : ""))) : ""));
            }
            case "mark":
            {
                var label = string.Join(" ", a.Words.Skip(1));
                if (Recorder.Mark(label) is string why) return new(false, why);
                var m = Recorder.Current!.Marks.Last();
                return new(true, $"Mark {Recorder.Current.Marks.Count} at {CapturePlan.Clock(m.At)}" + (m.Label.Length > 0 ? $": {m.Label}" : ""));
            }
            case "list":
            {
                var rows = Recorder.Jobs.Where(j => j.State is RecState.Done or RecState.Failed).Reverse().Take(20)
                    .Select(j => j.State == RecState.Done ? $"{j.Started:ddd d MMM HH:mm}  {CapturePlan.Clock(j.Length),8}  {KitUi.Size(j.Bytes),8}  {j.File}" + (j.Exists ? "" : "  (file gone)")
                        : $"{j.Started:ddd d MMM HH:mm}  failed: {j.Error}").ToList();
                return new(true, rows.Count == 0 ? "No recordings yet." : string.Join("\n", rows));
            }
            case "screens":
            {
                var screens = ScreensNow();
                var caps = Caps;
                return new(true, screens.Count == 0 ? "No screen was found." : string.Join("\n", screens.Select(s => s.Describe() + "  -  " + (caps == null ? "" : CaptureWord(s, caps)) + $"  [{s.Device}; {s.CaptureWhere}]"))
                    + (Probing ? "\n(the probe is still looking at the card's outputs)" : Map == null ? "\n(the card's outputs haven't been probed yet)" : ""));
            }
            case "windows":
            {
                var ws = DesktopWindows.List();
                return new(true, ws.Count == 0 ? "No windows to record." : string.Join("\n", ws.Select(w => $"{w.Title}  ({w.Program}, {w.Bounds.Width}x{w.Bounds.Height} at {w.Bounds.X},{w.Bounds.Y})")));
            }
            default: return new(false, "Use: hb record start [screen:2|all|region|window] [--for 10m] [--name \"...\"] | stop | mark [\"label\"] | status | list | screens | windows");
        }
    }

    public static string CaptureWord(ScreenInfo s, FfmpegCaps caps) =>
        s.FastCapture && caps.Ddagrab ? "the graphics card's capture" + (s.Transpose != 0 ? " (turned upright)" : "") : caps.Gdigrab ? "GDI capture (the card's capture doesn't open it)" : "can't be captured by this ffmpeg";

    public string StatusText()
    {
        var lines = new List<string>();
        if (Recorder.Current is { } j)
            lines.Add($"Recording {j.What}: {CapturePlan.Clock(j.Length)} so far, {KitUi.Size(j.Bytes)}" + (j.Marks.Count > 0 ? $", {j.Marks.Count} mark(s)" : "") + $"; stops by itself at {CapturePlan.Clock(TimeSpan.FromSeconds(j.MaxSeconds))}. File: {j.File}");
        else lines.Add("Nothing is recording.");
        if (Recorder.Jobs.LastOrDefault(x => x.State is RecState.Done or RecState.Failed) is { } last)
            lines.Add(last.State == RecState.Done ? $"Last: {last.Short}, {CapturePlan.Clock(last.Length)}, {KitUi.Size(last.Bytes)}: {last.File}" : $"Last recording failed: {last.Error}");
        lines.Add($"Recordings go to {Settings.RecordingsFolder}. The page records {TargetWords(Settings.Target)} at {Settings.FrameRate} fps, {Settings.Quality} quality; hotkeys {(Settings.Hotkeys ? Settings.RecordHotkey + " (start/stop) and " + Settings.MarkHotkey + " (mark)" : "off")}.");
        if (Caps is { } c) lines.Add($"ffmpeg {c.Version}: {c.EncoderName}; " + (c.Ddagrab ? "graphics-card capture" : "no graphics-card capture") + (c.Gdigrab ? ", GDI capture" : ""));
        else lines.Add(FfmpegPath == null ? "ffmpeg isn't installed: Recorder setup has the link." : "ffmpeg didn't answer.");
        return string.Join("\n", lines);
    }

    public static string TargetWords(string target) => target.ToLowerInvariant() switch
    {
        "all" => "all screens", "region" => "a region", "window" => "a window",
        var t when t.StartsWith("screen") => "screen " + t.Replace("screen", "").Trim(':', ' '),
        _ => target,
    };

    public void ScreenCheck(ModuleCheck check) => RecorderScreenCheck.Run(check, this);
}

/// <summary>hb record's arguments: words, and --name value / --flag switches. Small and plain.</summary>
public sealed class Args
{
    public List<string> Words { get; } = new();
    readonly Dictionary<string, string?> _opts = new(StringComparer.OrdinalIgnoreCase);

    public static Args Parse(IEnumerable<string> args)
    {
        var a = new Args();
        var list = args.ToList();
        for (int i = 0; i < list.Count; i++)
        {
            var s = list[i];
            if (s.StartsWith("--") && s.Length > 2)
            {
                var name = s[2..];
                int eq = name.IndexOf('=');
                if (eq > 0) { a._opts[name[..eq]] = name[(eq + 1)..]; continue; }
                if (name is "for" or "name" or "region" or "window" or "screen" && i + 1 < list.Count && !list[i + 1].StartsWith("--")) { a._opts[name] = list[++i]; continue; }
                a._opts[name] = null;
            }
            else a.Words.Add(s);
        }
        return a;
    }

    public string Word(int i) => i < Words.Count ? Words[i] : "";
    public bool Has(string name) => _opts.ContainsKey(name);
    public string? Get(string name) => _opts.TryGetValue(name, out var v) ? v : null;
}
