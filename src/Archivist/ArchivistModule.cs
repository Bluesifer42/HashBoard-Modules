using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Threading;
using HashBoard.Kit;

namespace HashBoard.Archivist;

// HashBoard's side of Archivist (the downloader: its own Python program, run by HashBoard's "archivist" service). Archivist does the downloading and searching itself, through HashBoard's VPN
// (the VPN page owns the VPN); this module shows how it is doing, sets it up (its service, its own Python), and answers hb archivist.

public static class ArchivistInfo
{
    public const string ServiceName = "archivist";

    public static readonly ModuleInfo Info = new("archivist", "Archivist",
        "The downloader: its status and downloads, whether its downloads go through HashBoard's VPN and what it holds for it, its search sources and categories, and its setup.",
        new[] { ServiceName }, Page: "archivist", PageTitle: "Archivist")
    {
        Glyph = "\uE896",
        Commands = "hb archivist status          Archivist's downloads and the VPN, in a few lines\n"
                 + "hb archivist vpn             the VPN as Archivist sees it: on or off and where, whether downloads go through it, what it holds",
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
    /// Asks Archivist how it is (its status every time; the VPN and sources every third time, or when asked; the VPN
    /// also as soon as the short version in the status says it changed). A full ask that comes while the timer's is
    /// still out waits for it and then asks again, so a setup check never shows what Archivist said before a change.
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
            bool every = all || ++_tick % 3 == 0 || Status == null;
            if (every || Moved(Status?.Vpn, Vpn))
            {
                var v = await Client.GetAsync("/api/vpn");
                Vpn = v != null ? ArchivistApi.ParseVpn(v) : null;
            }
            if (every)
            {
                var src = await Client.GetAsync("/api/sources");
                Sources = src != null ? ArchivistApi.ParseSources(src) : new();
                var cats = await Client.GetAsync("/api/categories");
                Categories = cats != null ? ArchivistApi.ParseCategories(cats) : new();
            }
            // The downloads Archivist holds for the VPN: its jobs count them and its VPN part lists them (the same ones).
            int held = Math.Max(Status?.Held ?? 0, Status?.Vpn?.Paused ?? Vpn?.Held.Count ?? 0);
            var problem = Status?.Vpn?.Problem ?? Vpn?.Problem ?? "";
            // HashBoard switches an automatic VPN on for them in a moment: that's no news (unless it can't, which the problem says).
            bool switching = Vpn is { HashBoard: true, Automatic: true, Provider: "windscribe" } && problem.Length == 0;
            if (held > 0 && _lastHeld == 0 && !switching)
                Board.Host.Notify("archivist", $"Archivist is holding {held} download{(held == 1 ? "" : "s")} for the VPN",
                    (problem.Length > 0 ? problem.TrimEnd('.') + ". " : "") + "Switch the VPN on from HashBoard's VPN page, or let one go without it on Archivist's own page.");
            _lastHeld = held;
        }
        finally { _asking = false; }
        Changed?.Invoke();
    }

    /// <summary>Whether the VPN in short (from the status) differs from the last full answer, so it's worth asking again now.</summary>
    static bool Moved(VpnBrief? brief, VpnState? full) => brief != null && full != null
        && (brief.Connected != full.Connected || brief.Holding != full.Holding || brief.Paused != full.Held.Count || brief.Problem != full.Problem
            || brief.DownloadsThroughVpn != full.DownloadsThroughVpn || brief.HashBoard != (full.HashBoard == true));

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
            default: return new(false, "Use: hb archivist status | hb archivist vpn   (the VPN itself is HashBoard's: hb vpn, or its VPN page)");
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
        if (v.HashBoard == null) return "this Archivist doesn't use HashBoard's VPN (it needs Archivist 2.0)";
        var problem = v.Problem.Length > 0 ? $" ({v.Problem.TrimEnd('.')})" : "";
        if (v.HashBoard == false) return "Archivist can't reach HashBoard's VPN" + problem;
        var now = v.Provider == "none" ? "no VPN chosen in HashBoard" : v.Connected ? "on" + (v.Location.Length > 0 ? ", connected to " + v.Location : "") : v.Connecting ? "connecting" : "off";
        var downloads = !v.DownloadsThroughVpn ? "downloads use the home connection"
            : v.Held.Count > 0 ? $"{v.Held.Count} download{(v.Held.Count == 1 ? "" : "s")} waiting for it" : "downloads go through it";
        return $"{now}; {downloads}" + (v.DataLimit.Length > 0 ? $"; {v.DataUsed} of {v.DataLimit} used" : "") + problem;
    }

    public string VpnText()
    {
        if (Vpn is not { } v) return "Archivist isn't answering, so the VPN state isn't known.";
        var lines = new List<string> { "Now: " + VpnLine() };
        if (v.HashBoard == true)
        {
            lines.Add("HashBoard's VPN: " + (v.Provider switch { "windscribe" => "Windscribe", "adapter" => "another VPN (HashBoard watches its adapter)", "none" => "none chosen", var p => p })
                + (v.Provider == "windscribe" ? $"; automatic {(v.Automatic ? "on" : "off")}" + (v.ChosenLocation.Length > 0 ? $"; location {v.ChosenLocation}" : "; no location chosen") : "")
                + (v.Note.Length > 0 ? $" ({v.Note.TrimEnd('.')})" : ""));
            if (v.Proxy.Length > 0) lines.Add($"The VPN route Archivist uses (HashBoard's): {v.Proxy}" + (v.Address != null ? $"; the VPN's address on this PC: {v.Address}" : ""));
            if (v.Proven != null) lines.Add("HashBoard's last check of the route: " + (v.Proven == true ? "it goes through the VPN" : "it was NOT going through the VPN"));
        }
        lines.Add("Downloads through the VPN: " + (v.DownloadsThroughVpn ? "yes" + (v.BoundTo != null ? $" (the downloader is tied to {v.BoundTo})" : v.Holding ? " (held while it isn't usable)" : "")
            : "no (switched off on the Archivist page)"));
        if (v.Held.Count > 0)
        {
            lines.Add($"Waiting for the VPN ({v.Held.Count}):");
            foreach (var h in v.Held.Take(10)) lines.Add($"  {(h.Name.Length > 0 ? h.Name : h.Gid)}" + (h.Since is DateTime at ? $"  since {at:ddd HH:mm}" : ""));
        }
        lines.Add("Where it connects, automatic on/off and Windscribe: HashBoard's VPN page (or hb vpn).");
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
    /// Gives Archivist its own copy of Python (archivist-python.exe beside python.exe), so it can be told apart from
    /// other Python programs on this PC (HashBoard's VPN page names what uses the VPN by its program). Restarts
    /// Archivist's service, so only while nothing is downloading. Null, or why not.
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
        Board.Host.Log("archivist: its service now runs its own copy of Python");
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

    public void ScreenCheck(ModuleCheck check) => ArchivistScreenCheck.Run(check, this);
}
