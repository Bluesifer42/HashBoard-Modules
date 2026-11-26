using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Threading;
using HashBoard.Kit;

namespace HashBoard.Archivist;

// HashBoard's side of Archivist (the downloader: its own Python program, run by HashBoard's "archivist" service). Archivist does the downloading, searching and VPN guarding itself; this module shows how it is doing,
// sets it up (its service, its own Python for split tunnelling, Windscribe), and answers hb archivist.

public static class ArchivistInfo
{
    public const string ServiceName = "archivist";

    public static readonly ModuleInfo Info = new("archivist", "Archivist",
        "The downloader: its status and downloads, the VPN guard (Windscribe), its search sources, and a setup that walks you through the VPN.",
        new[] { ServiceName }, Page: "archivist", PageTitle: "Archivist")
    {
        Glyph = "\uE896",
        Commands = "hb archivist status          Archivist's downloads and the VPN guard, in a few lines\n"
                 + "hb archivist vpn             the VPN in detail: connected, where to, what's protected, the last proof",
    };
}

public sealed class ArchivistModule : IHashBoardModule, IModuleSetup, IModuleBusySigns, IModuleStart, IModuleScreenCheck
{
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(5) };
    ArchivistPage? _page;
    ArchivistGuide? _guide;
    int _tick, _lastHeld;
    bool _asking, _started;

    public ArchivistClient Client { get; } = new();
    public ArchivistStatus? Status { get; private set; }
    public VpnState? Vpn { get; private set; }
    public List<SourceRow> Sources { get; private set; } = new();
    public List<CategoryRow> Categories { get; private set; } = new();
    /// <summary>Windscribe's locations for the picker: asked for when the page opens (Archivist keeps them a day).</summary>
    public LocationList? Locations { get; private set; }
    public DateTime? LastAnswer { get; private set; }
    public event Action? Changed;

    public ModuleInfo Info => ArchivistInfo.Info;
    public UserControl? CreatePage() => _page ??= new ArchivistPage(this);
    public bool Busy => Status?.Active > 0;

    /// <summary>HashBoard's service that runs Archivist (serve.py in a folder with app\manager.py), or null.</summary>
    public ServiceView? Service => Board.Host.Services.All.FirstOrDefault(s => s.Module == "archivist" || s.Name.Equals(ArchivistInfo.ServiceName, StringComparison.OrdinalIgnoreCase))
        ?? Board.Host.Services.All.FirstOrDefault(s => s.Command.Contains("serve.py") && File.Exists(Path.Combine(s.WorkingDir, "app", "manager.py")));

    /// <summary>Archivist's page on the phone: the tailnet address when Tailscale is on, else this PC only.</summary>
    public string PageUrl => Board.Host.TailnetName is { Length: > 0 } t ? $"https://{t}:8788/" : Service?.OpenUrl is { Length: > 0 } o ? o : Client.BaseUrl + "/";

    public void Started()
    {
        if (_started) return;
        _started = true;
        _timer.Tick += async (_, _) => await RefreshAsync();
        _timer.Start();
        _ = RefreshAsync(all: true);
    }

    /// <summary>
    /// Asks Archivist how it is (its status every time; the VPN and sources every third time, or when asked). A full
    /// ask that comes while the timer's is still out waits for it and then asks again, so a setup check never shows
    /// what Archivist said before a change.
    /// </summary>
    public async Task RefreshAsync(bool all = false)
    {
        if (_asking)
        {
            if (!all) return;
            while (_asking) await Task.Delay(100);
        }
        _asking = true;
        try
        {
            var s = await Client.GetAsync("/api/status");
            Status = s != null ? ArchivistApi.ParseStatus(s) : null;
            if (Status != null) LastAnswer = DateTime.Now;
            if (all || ++_tick % 3 == 0 || Status == null)
            {
                var v = await Client.GetAsync("/api/vpn");
                Vpn = v != null ? ArchivistApi.ParseVpn(v) : null;
                var src = await Client.GetAsync("/api/sources");
                Sources = src != null ? ArchivistApi.ParseSources(src) : new();
                var cats = await Client.GetAsync("/api/categories");
                Categories = cats != null ? ArchivistApi.ParseCategories(cats) : new();
            }
            int held = (Status?.Held ?? 0) + (Vpn?.PausedByVpn ?? 0);
            // Automatic switches the VPN on for them in a moment: that's no news (unless it can't, which Problem says).
            if (held > 0 && _lastHeld == 0 && Vpn is not { Auto: true, Problem: "" })
                Board.Host.Notify("archivist", $"Archivist is holding {held} download{(held == 1 ? "" : "s")} for the VPN",
                    (Vpn?.Problem is { Length: > 0 } p ? p + ". " : "") + "Connect the VPN on the Archivist page, or let one go without it.");
            _lastHeld = held;
        }
        finally { _asking = false; }
        Changed?.Invoke();
    }

    public IEnumerable<ModuleBusySign> BusySigns(DateTime now)
    {
        if (Status is { Active: > 0 } s) yield return new ModuleBusySign($"Archivist is downloading ({s.Active})", false);
    }

    public IEnumerable<SetupGuide> SetupGuides() => new[] { _guide ??= new ArchivistGuide(this) };

    // ------------------------------------------------------------------ hb archivist

    public ModuleReply Command(IReadOnlyList<string> args, string caller)
    {
        switch (args.Count > 1 ? args[1].ToLowerInvariant() : "")
        {
            case "": case "status": return new(true, StatusText());
            case "vpn": return new(true, VpnText());
            default: return new(false, "Use: hb archivist status | hb archivist vpn   (connecting the VPN and downloads are on the Archivist page)");
        }
    }

    public string StatusText()
    {
        if (Status is not { } s) return Service == null ? "HashBoard doesn't run Archivist (Archivist setup)." : "Archivist isn't answering" + (Service is { Up: false } ? " (its service is stopped)." : ".");
        var lines = new List<string> { $"Archivist {s.Version}: {s.Active} downloading, {s.Queued} queued, {s.Done} done, {s.Failed} failed" + (s.Held > 0 ? $", {s.Held} waiting for the VPN" : "") };
        foreach (var d in s.Downloading.Take(8))
            lines.Add($"  {d.Name}  {d.Progress * 100:0}%" + (d.Speed > 0 ? $"  {KitUi.Size(d.Speed)}/s" : "") + (d.EtaSeconds is int e ? "  " + KitUi.Left(TimeSpan.FromSeconds(e)) : ""));
        lines.Add("VPN: " + VpnLine());
        return string.Join("\n", lines);
    }

    public string VpnLine()
    {
        if (Vpn is not { } v) return "not known (Archivist isn't answering)";
        if (v.Provider == "none") return "off: Archivist doesn't use a VPN" + (v.DownloadsThroughVpn ? "" : "");
        var where = v.Connected ? $"connected to {(v.Location.Length > 0 ? v.Location : "a location")}" : v.Connecting ? "connecting" : "not connected";
        var guard = v.ProtectedDownloads && v.ProtectedSearch ? "searches and downloads protected"
            : v.Holding ? "downloads held until it's on" : "not protecting anything";
        return $"{where}; {guard}" + (v.DataLimit.Length > 0 ? $"; {v.DataUsed} of {v.DataLimit} used" : "") + (v.Problem.Length > 0 ? $" ({v.Problem})" : "");
    }

    public string VpnText()
    {
        if (Vpn is not { } v) return "Archivist isn't answering, so the VPN state isn't known.";
        var lines = new List<string>
        {
            $"Provider: {v.Provider}" + (v.Provider == "windscribe" ? $" ({(v.Installed ? "installed" : "not installed")}, app {(v.AppRunning ? "open" : "closed")}, {(v.LoggedIn == true ? "signed in" : v.LoggedIn == false ? "NOT signed in" : "sign-in not known")})" : ""),
            "Now: " + VpnLine(),
            $"Searches through the VPN: {(v.ProtectedSearch ? "yes" : "no")}; downloads through the VPN: {(v.DownloadsThroughVpn ? (v.ProtectedDownloads ? "yes" : "wanted, so they are held") : "no (switched off)")}",
        };
        if (v.ChosenLocation.Length > 0) lines.Add("Chosen location: " + v.ChosenLocation);
        if (v.Firewall != null) lines.Add("Windscribe's firewall: " + v.Firewall);
        if (v.PausedByVpn > 0) lines.Add($"{v.PausedByVpn} download(s) paused by the guard");
        if (v.Proof is { } p) lines.Add($"Last proof{(p.At is DateTime at ? $" ({at:HH:mm})" : "")}: {(p.Ok ? "OK" : "not proven")} - {p.Detail}");
        return string.Join("\n", lines);
    }

    // ------------------------------------------------------------------ fixes the setup offers

    static string? ExeOf(string command)
    {
        command = command.Trim();
        if (command.StartsWith('"')) { int end = command.IndexOf('"', 1); return end > 1 ? command[1..end] : null; }
        var m = Regex.Match(command, @"^(.+?\.exe)(\s|$)", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : null;
    }

    public const string OwnPythonName = "archivist-python.exe";

    /// <summary>The Python program Archivist's service runs, and whether another service runs the same one.</summary>
    public (string? Exe, bool Own, List<string> SharedWith) Python()
    {
        if (Service is not { } svc || ExeOf(svc.Command) is not string exe) return (null, false, new());
        var shared = Board.Host.Services.All.Where(s => s.Name != svc.Name && ExeOf(s.Command) is string e && e.Equals(exe, StringComparison.OrdinalIgnoreCase)).Select(s => s.Name).ToList();
        return (exe, Path.GetFileName(exe).Equals(OwnPythonName, StringComparison.OrdinalIgnoreCase), shared);
    }

    /// <summary>
    /// Gives Archivist its own copy of Python (archivist-python.exe beside python.exe), so Windscribe's split tunnelling
    /// can send Archivist alone through the VPN without dragging the OF hub along. Restarts Archivist's service, so
    /// only while nothing is downloading. Null, or why not.
    /// </summary>
    public async Task<string?> GiveOwnPythonAsync()
    {
        var (exe, own, _) = Python();
        if (Service is not { } svc || exe == null) return "HashBoard doesn't run Archivist with a Python it can see.";
        if (own) return null;
        if (exe.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) return "Archivist runs on the Microsoft Store's Python, which can't be copied. Install Python from python.org first.";
        await RefreshAsync(all: true);
        if (Status is { Active: > 0 } s) return $"Archivist is downloading ({s.Active}) and its service has to restart for this. Try again when it's quiet.";
        var copy = Path.Combine(Path.GetDirectoryName(exe)!, OwnPythonName);
        try { File.Copy(exe, copy, overwrite: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Couldn't copy Python: {ex.Message}"; }
        var newCommand = svc.Command.Contains('"' + exe + '"') ? svc.Command.Replace('"' + exe + '"', '"' + copy + '"') : svc.Command.Replace(exe, '"' + copy + '"');
        if (Board.Host.Services.Save(new ServiceSpec { Name = svc.Name, Command = newCommand }) is string err) return err;
        Board.Host.Log("archivist: its service now runs its own copy of Python (for split tunnelling)");
        if (svc.Up && await Board.Host.Services.Restart(svc.Name) is string rerr) return "The copy is set, but the restart said: " + rerr;
        return await WaitForAnswerAsync() ? null : "The copy is set and Archivist restarted, but it hasn't answered yet. Its log is on the Services page.";
    }

    /// <summary>Starts Archivist's service and waits until Archivist answers. Null, or why not.</summary>
    public async Task<string?> StartAsync()
    {
        if (Service is not { } svc) return "HashBoard doesn't run Archivist.";
        if (Board.Host.Services.Start(svc.Name) is string err) return err;
        return await WaitForAnswerAsync() ? null : "Its service started, but Archivist hasn't answered yet. Its log is on the Services page.";
    }

    /// <summary>
    /// After Archivist's service starts or restarts, asks every second until Archivist answers (it takes a few
    /// seconds to start aria2), up to 45 seconds. True once it answers.
    /// </summary>
    public async Task<bool> WaitForAnswerAsync()
    {
        var until = DateTime.Now.AddSeconds(Board.Host.ScreenCheck ? 2 : 45);
        while (true)
        {
            await RefreshAsync(all: true);
            if (Status != null) return true;
            if (DateTime.Now >= until) return false;
            await Task.Delay(Board.Host.ScreenCheck ? 20 : 1000);
        }
    }

    /// <summary>Asks Archivist for Windscribe's locations (fresh: Archivist asks Windscribe again instead of its day-old copy).</summary>
    public async Task LoadLocationsAsync(bool fresh = false)
    {
        var json = await Client.GetAsync("/api/vpn/locations" + (fresh ? "?fresh=1" : ""));
        Locations = json != null ? ArchivistApi.ParseLocations(json) : null;
        Changed?.Invoke();
    }

    public async Task<string?> PostAsync(string path, object body, string what)
    {
        var answer = await Client.PostAsync(path, body);
        await RefreshAsync(all: true);
        if (answer == null) return $"Archivist didn't answer ({what}).";
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(answer);
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object && doc.RootElement.TryGetProperty("ok", out var ok) && ok.ValueKind == System.Text.Json.JsonValueKind.False)
                return doc.RootElement.TryGetProperty("error", out var e) ? e.GetString() : doc.RootElement.TryGetProperty("text", out var t) ? t.GetString() : $"Archivist said no ({what}).";
        }
        catch (System.Text.Json.JsonException) { }
        return null;
    }

    /// <summary>Opens the Windscribe app (signing in, split tunnelling and its settings are done there, by the owner).</summary>
    public static string? OpenWindscribe()
    {
        var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Windscribe", "Windscribe.exe");
        if (!File.Exists(exe)) return "Windscribe isn't installed.";
        if (Board.Host.ScreenCheck) return null;
        try { Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true }); return null; }
        catch (Exception ex) { return ex.Message; }
    }

    // ------------------------------------------------------------------ Windscribe's split tunnelling, through its own Export and Import

    /// <summary>The copy of Windscribe's preferences HashBoard last prepared (to import in Windscribe), and what it changed.</summary>
    public string? PreparedFile { get; private set; }
    public string PreparedSummary { get; private set; } = "";

    /// <summary>
    /// The programs Windscribe should send through the VPN: Archivist's own Python and aria2 (by its scoop link and
    /// its real folder, as Windows may report either). Empty, and why, when that isn't known yet.
    /// </summary>
    public (List<string> Programs, string? Why) SplitPrograms()
    {
        var (exe, own, _) = Python();
        if (exe == null) return (new(), "HashBoard doesn't run Archivist with a Python it can see.");
        if (!own) return (new(), "Give Archivist its own Python first (the step above), so only Archivist goes through the VPN.");
        var list = new List<string> { exe };
        void Add(string p) { if (p.Length > 0 && !list.Contains(p, StringComparer.OrdinalIgnoreCase)) list.Add(p); }
        // aria2 (the downloader) only when downloads go through the VPN; set to the home connection, it stays out.
        if (Vpn?.DownloadsThroughVpn != false)
        {
            Add(Vpn?.ProgramAria2 ?? "");
            Add(Vpn?.ProgramAria2Real ?? "");
            if (list.Count == 1) return (new(), "Archivist hasn't said where aria2 (its downloader) is yet. Press Check again in a moment.");
        }
        foreach (var p in JackettPrograms()) Add(p);     // Jackett asks the sites itself, so it rides the VPN too
        return (list, null);
    }

    /// <summary>Jackett's program when HashBoard runs it, by its path and (scoop's "current" being a link) its real path.</summary>
    public static List<string> JackettPrograms()
    {
        var list = new List<string>();
        foreach (var s in Board.Host.Services.All)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s.Command, "\"?([^\"]*?JackettConsole\\.exe)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
            if (!m.Success) continue;
            var exe = m.Groups[1].Value.Trim();
            list.Add(exe);
            try
            {
                if (Path.GetDirectoryName(exe) is { Length: > 0 } dir && new DirectoryInfo(dir).ResolveLinkTarget(true) is { } real)
                    list.Add(Path.Combine(real.FullName, Path.GetFileName(exe)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        return list;
    }

    /// <summary>
    /// The owner picks the preferences he exported from Windscribe; HashBoard writes a copy beside it with split
    /// tunnelling on (Inclusive) and only Archivist's programs switched on, and copies its path for Windscribe's Import.
    /// The export itself is never changed: importing it again is the way back. Null, or why not.
    /// </summary>
    public Task<string?> PrepareWindscribeAsync(SetupContext ctx, string? pick = null)
    {
        var (programs, why) = SplitPrograms();
        if (why != null) return Task.FromResult<string?>(why);
        var path = pick ?? ctx.PickFile("The preferences you exported from Windscribe", "Windscribe preferences (*.json)|*.json");
        if (path == null) return Task.FromResult<string?>(null);
        string text;
        try { text = File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult<string?>("Couldn't read it: " + ex.Message); }
        var (json, change, error) = WindscribeSettings.Prepare(text, programs);
        if (error != null) return Task.FromResult<string?>(error);
        // Picking a copy HashBoard made earlier updates that copy; an export is never written over.
        var outPath = Path.GetFileName(path).EndsWith(WindscribeSettings.Suffix, StringComparison.OrdinalIgnoreCase) ? path : WindscribeSettings.OutputPath(path);
        try { File.WriteAllText(outPath, json); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Task.FromResult<string?>("Couldn't write the copy: " + ex.Message); }
        PreparedFile = outPath;
        PreparedSummary = change!.Summary();
        if (!Board.Host.ScreenCheck) KitUi.Copy(outPath);
        Board.Host.Log("archivist: wrote a copy of Windscribe's preferences with split tunnelling for Archivist, for the owner to import");
        return Task.FromResult<string?>(null);
    }

    public void ScreenCheck(ModuleCheck check) => ArchivistScreenCheck.Run(check, this);
}
