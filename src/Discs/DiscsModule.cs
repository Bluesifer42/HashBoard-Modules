using System.IO;
using System.Windows.Controls;
using System.Windows.Threading;
using HashBoard.Kit;

namespace HashBoard.Discs;

// Your own DVDs and Blu-rays into Jellyfin: put a disc in, HashBoard reads it with MakeMKV, picks the main film (the
// longest title), you confirm its name, and it is copied untouched into the films folder, named the way Jellyfin
// likes ("Title (Year)"). Optionally HandBrake makes it smaller. The tray opens when it's done and the phone pings.

public static class DiscsInfo
{
    public static readonly ModuleInfo Info = new("discs", "Discs",
        "Rip your own DVDs and Blu-rays into Jellyfin with MakeMKV: the main film, named for the library, one disc after another.",
        Array.Empty<string>(), Page: "discs", PageTitle: "Discs")
    {
        Glyph = "\uE958",
        Commands = "hb discs status              what the disc drive and the rip are doing\n"
                 + "hb discs drives              the disc drives HashBoard sees",
    };
}

public sealed class DiscsModule : IHashBoardModule, IModuleSetup, IModuleTasks, IModuleBusySigns, IModuleStart, IModuleScreenCheck
{
    /// <summary>The disc drives Windows sees (letter, disc label or "" when empty). The screen check swaps in its own.</summary>
    public static Func<List<(string Letter, string Label)>> PhysicalDrives { get; set; } = ReadDrives;

    static List<(string, string)> ReadDrives()
    {
        var list = new List<(string, string)>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.CDRom))
        {
            string label = "";
            try { if (d.IsReady) label = d.VolumeLabel.Length > 0 ? d.VolumeLabel : "DISC"; } catch (IOException) { }
            list.Add((d.Name.TrimEnd('\\'), label));
        }
        return list;
    }

    DiscsPage? _page;
    DiscsGuide? _guide;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    Dictionary<string, string> _lastDrives = new();

    public Ripper Ripper { get; private set; } = null!;   // set by Started
    public DiscSettings Settings { get; private set; } = new();
    /// <summary>Raised when the drives or the rip change (the page listens).</summary>
    public event Action? Changed;

    public ModuleInfo Info => DiscsInfo.Info;
    public UserControl? CreatePage() => _page ??= new DiscsPage(this);
    public bool Busy => Ripper?.Running == true;

    public void Started()
    {
        if (Ripper != null) return;
        Settings = DiscSettings.Load();
        Ripper = new Ripper();
        Ripper.Resume();
        Ripper.Finished += OnFinished;
        _lastDrives = Drives().ToDictionary(d => d.Letter, d => d.Label);
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public List<(string Letter, string Label)> Drives()
    {
        try { return PhysicalDrives(); } catch (Exception) { return new(); }
    }

    public void ReloadSettings() => Settings = DiscSettings.Load();

    void Tick()
    {
        Ripper.Poll(Settings);
        var now = Drives().ToDictionary(d => d.Letter, d => d.Label);
        foreach (var (letter, label) in now)
        {
            bool fresh = label.Length > 0 && (!_lastDrives.TryGetValue(letter, out var was) || was != label);
            if (!fresh) continue;
            if (Settings.RipWithoutAsking && !Ripper.Running) _ = AutoRip(letter, label);
            else if (!Ripper.Running) Board.Host.Notify("discs", $"Disc in {letter}: {MakeMkv.CleanName(label)}", "Open HashBoard's Discs page to rip it.");
        }
        _lastDrives = now;
        Changed?.Invoke();
    }

    async Task AutoRip(string letter, string label)
    {
        var (drive, info, error) = await ReadDisc(letter);
        var main = info != null ? MakeMkv.MainTitle(info.Titles) : null;
        if (drive == null || main == null) { Board.Host.Notify("discs", $"Couldn't read the disc in {letter}", error ?? "MakeMKV found no film on it.", toast: true); return; }
        var name = MakeMkv.CleanName(info!.Name.Length > 0 ? info.Name : label);
        if (Ripper.Start(Settings, drive, main, name, null) is string why) Board.Host.Notify("discs", $"Couldn't rip {name}", why, toast: true);
        Changed?.Invoke();
    }

    /// <summary>Reads a disc with MakeMKV: which drive it is to MakeMKV, the disc's name and titles. Takes up to a few minutes.</summary>
    public async Task<(DiscDrive? Drive, DiscInfo? Info, string? Error)> ReadDisc(string letter)
    {
        if (Settings.MakeMkv is not string mk) return (null, null, "MakeMKV isn't installed (the setup has the link).");
        var lines = await Ripper.RunAsync(mk, MakeMkv.DrivesArgs, 90_000);
        if (lines == null) return (null, null, "MakeMKV didn't answer.");
        var blocker = MakeMkv.Blocker(lines.Select(MakeMkv.Message).OfType<string>());
        if (blocker != null) return (null, null, blocker);
        var drive = MakeMkv.ParseDrives(lines).FirstOrDefault(d => d.Letter.TrimEnd(':').Equals(letter.TrimEnd(':', '\\'), StringComparison.OrdinalIgnoreCase));
        if (drive == null) return (null, null, $"MakeMKV doesn't see a disc drive at {letter}.");
        var info = await Ripper.RunAsync(mk, MakeMkv.InfoArgs(drive.Index), 300_000);
        if (info == null) return (drive, null, "Reading the disc took too long.");
        var parsed = MakeMkv.ParseInfo(info);
        if (MakeMkv.Blocker(parsed.Messages) is string b) return (drive, null, b);
        if (parsed.Titles.Count == 0) return (drive, null, "MakeMKV found no titles on the disc" + (parsed.Messages.LastOrDefault() is string m ? $": {m}" : "."));
        return (drive, parsed, null);
    }

    void OnFinished(RipJob j)
    {
        if (j.State == RipState.Done)
        {
            _ = Board.Host.RescanMediaAsync();
            bool ejected = Settings.EjectWhenDone && Ripper.Eject(j.Letter);
            Board.Host.Notify("discs", $"Ripped: {j.LibraryName}", "It's in the films folder; Jellyfin picks it up." + (ejected ? " The tray is open: put the next disc in." : ""), toast: true);
        }
        else if (j.State == RipState.Failed) Board.Host.Notify("discs", $"The rip of {j.LibraryName} didn't finish", j.Error, toast: true);
        Changed?.Invoke();
    }

    public IEnumerable<SetupGuide> SetupGuides() => new[] { _guide ??= new DiscsGuide(this) };

    public IEnumerable<ModuleTask> Tasks(DateTime now)
    {
        if (Ripper == null) yield break;
        if (Ripper.Current is { } j) { yield return new ModuleTask("Disc rip", j.LibraryName, j.Fraction, j.Detail, true); yield break; }
        if (Ripper.Jobs.LastOrDefault() is { Ended: DateTime ended } last && now - ended < TimeSpan.FromHours(12) && last.State is RipState.Done or RipState.Failed)
            yield return new ModuleTask("Disc rip", last.LibraryName, last.State == RipState.Done ? 1 : null, last.Detail, false, last.State == RipState.Failed);
    }

    public IEnumerable<ModuleBusySign> BusySigns(DateTime now)
    {
        if (Ripper?.Current is { } j) yield return new ModuleBusySign($"ripping a disc ({j.LibraryName})", false);
    }

    public ModuleReply Command(IReadOnlyList<string> args, string caller)
    {
        switch (args.Count > 1 ? args[1].ToLowerInvariant() : "")
        {
            case "": case "status":
            {
                var lines = new List<string>();
                var drives = Drives();
                lines.Add(drives.Count == 0 ? "No disc drive." : "Drives: " + string.Join(", ", drives.Select(d => $"{d.Letter} {(d.Label.Length > 0 ? d.Label : "(empty)")}")));
                lines.Add(Board.Host.TasksText(Tasks(DateTime.Now)));
                lines.Add($"Films go to {(Settings.Movies.Length > 0 ? Settings.Movies : "(no films folder set)")}.");
                return new(true, string.Join("\n", lines));
            }
            case "drives":
            {
                var drives = Drives();
                return new(true, drives.Count == 0 ? "No disc drive. Plug in a USB DVD or Blu-ray drive." : string.Join("\n", drives.Select(d => $"{d.Letter}  {(d.Label.Length > 0 ? d.Label : "(empty)")}")));
            }
            default: return new(false, "Use: hb discs status | hb discs drives   (ripping is started on the Discs page)");
        }
    }

    public void ScreenCheck(ModuleCheck check) => DiscsScreenCheck.Run(check, this);
}
