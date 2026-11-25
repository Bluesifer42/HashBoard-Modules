using System.IO;
using System.Windows;
using HashBoard.Kit;

namespace HashBoard.Archivist;

/// <summary>
/// The Archivist module's part of HashBoard's screen check: a pretend Archivist (made-up answers to its API), a
/// stand-in service and a stand-in Python inside the test data folder. The real Archivist and Windscribe are never asked.
/// </summary>
static class ArchivistScreenCheck
{
    public static void Run(ModuleCheck c, ArchivistModule m)
    {
        var root = Directory.CreateDirectory(Path.Combine(Board.Host.DataDir, "archivist-fake")).FullName;
        var pyDir = Directory.CreateDirectory(Path.Combine(root, "Python314")).FullName;
        var python = Path.Combine(pyDir, "python.exe");
        File.WriteAllText(python, "stands in for python.exe");
        Directory.CreateDirectory(Path.Combine(root, "torrent-mover", "app"));
        File.WriteAllText(Path.Combine(root, "torrent-mover", "app", "manager.py"), "# stand-in");
        // aria2 by its scoop link and its real folder (Windscribe leaves out programs that aren't on the PC).
        var aria2 = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "aria2", "current")).FullName, "aria2c.exe");
        var aria2Real = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "aria2", "1.37.0-1")).FullName, "aria2c.exe");
        File.WriteAllText(aria2, "stands in for aria2c.exe");
        File.WriteAllText(aria2Real, "stands in for aria2c.exe");
        static string J(string path) => path.Replace("\\", "\\\\");

        bool connected = false, proofOk = false, firewallOn = true, downloading = true;
        var posts = new List<string>();
        string Status() => $$$"""
            {"app":"Archivist","version":"1.1.0","jobs":{"active":{{{(downloading ? 1 : 0)}}},"queued":0,"done":57,"failed":0,"held_for_vpn":{{{(connected ? 0 : 2)}}},"total":60},
             "downloading":[{"gid":"a1","name":"Night of the Living Dead (1968)","state":"active","progress":0.42,"speed":2400000,"eta_seconds":600,"size":1500000000}],
             "vpn":{"provider":"windscribe","connected":{{{(connected ? "true" : "false")}}}}}
            """;
        string Vpn() => $$$"""
            {"provider":"windscribe","installed":true,"app_running":true,"logged_in":true,"connected":{{{(connected ? "true" : "false")}}},"connecting":false,
             "location":"{{{(connected ? "Amsterdam" : "")}}}","chosen_location":"Netherlands","adapter":{{{(connected ? "{\"name\":\"Windscribe\",\"ip\":\"10.1.2.3\",\"up\":true}" : "null")}}},
             "firewall":"{{{(firewallOn ? "On" : "Off")}}}","data_used":"1.25 GB","data_limit":"10.00 GB","data_left":"8.75 GB","downloads_through_vpn":true,
             "protected":{"search":{{{(connected ? "true" : "false")}}},"downloads":{{{(connected ? "true" : "false")}}}},"holding_downloads":{{{(connected ? "false" : "true")}}},
             "proof":{"at":"2026-11-25T19:00:00","ok":{{{(proofOk ? "true" : "false")}}},"archivist_route":{"ip":"x","loc":"{{{(proofOk ? "NL" : "GB")}}}"},"download_route":{"ip":"x","loc":"{{{(proofOk ? "NL" : "GB")}}}"},"home":{"ip":"y","loc":"GB"},
                      "detail":"{{{(proofOk ? "Archivist and its downloads go through the VPN (NL); everything else stays home (GB)." : "The VPN isn't connected, so Archivist is on your home connection (GB).")}}}","current":true},
             "paused_by_vpn":[],"problem":"{{{(connected ? "" : "Windscribe isn't connected")}}}",
             "programs":{"archivist":"{{{J(pyDir + "\\archivist-python.exe")}}}","aria2":"{{{J(aria2)}}}","aria2_real":"{{{J(aria2Real)}}}"}}
            """;
        const string sources = """{"sources":[{"id":"archive","name":"Internet Archive","kind":"archive","enabled":true,"vpn":false,"builtin":true}]}""";
        m.Client.Fake = (call, body) =>
        {
            if (call.StartsWith("POST ")) posts.Add(call[5..]);
            switch (call)
            {
                case "GET /api/status": return Status();
                case "GET /api/vpn": return Vpn();
                case "GET /api/sources": return sources;
                case "POST /api/vpn/connect": connected = true; return """{"ok":true}""";
                case "POST /api/vpn/check": proofOk = connected; return """{"ok":true,"text":"checked"}""";
                case "POST /api/vpn/firewall": firewallOn = false; return """{"ok":true}""";
                default: return """{"ok":true}""";
            }
        };

        // A stand-in for HashBoard's Archivist service (never started), and another service on the same Python.
        Board.Host.Services.Save(new ServiceSpec { Name = "torrent-mover-web", Group = "Media", Command = $"{python} serve.py", WorkingDir = Path.Combine(root, "torrent-mover") });
        Board.Host.Services.Save(new ServiceSpec { Name = "python-neighbour (test)", Group = "Media", Command = $"\"{python}\" other.py", WorkingDir = root });
        c.ReloadModules(); c.Pump(Task.Delay(200));
        c.Check("archivist: an Archivist service that was already set up brings the module in by itself, and belongs to it",
            c.IsAdded("archivist") && Board.Host.Services.Find("torrent-mover-web")?.Module == "archivist" && c.NavShown("archivist"));
        if (!c.IsAdded("archivist")) c.AddModule("archivist");
        m.Started();
        var first = m.RefreshAsync(all: true); c.Pump(first);

        c.Navigate("archivist"); c.Pump(Task.Delay(300));
        var page = (ArchivistPage)c.Page("archivist")!;
        page.Refresh(); c.Pump(Task.Delay(200));
        c.Check("archivist page: its downloads, and the VPN guard holding downloads while the VPN is off",
            page.DownloadsPanel.Children.Count == 1 && page.VpnTitle.Text.Contains("Not connected") && page.ConnectBtn.Visibility == Visibility.Visible
            && page.StatusText.Text.Contains("2 waiting for the VPN"));
        c.Check("archivist: holding downloads for the VPN is announced once (Home and the phone)", m.Status?.Held == 2);
        c.Check("archivist: while it downloads, the busy guard keeps the PC awake (the screen may sleep)", m.BusySigns(DateTime.Now).Single() is { NeedsScreen: false });
        c.Shot("43-archivist-held");

        var guide = (ArchivistGuide)((IModuleSetup)m).SetupGuides().Single();
        var refresh = guide.RefreshAsync(); c.Pump(refresh);
        var checks = guide.Checks();
        var split = checks.FirstOrDefault(x => x.Title.StartsWith("Split tunnelling"));
        c.Check("archivist setup: it asks for Archivist's own Python first; split tunnelling waits for it (no export button, no programs that would take python-neighbour along)",
            checks.Any(x => x.Title.StartsWith("Archivist shares its Python with python-neighbour")) && split != null && split.State == CheckState.Warn
            && split.Steps.Count == 5 && split.Steps.Any(s => s.Contains("own Python first")) && !split.Actions.Any(a => a.Label.Contains("export"))
            && !split.Copies.Any(cp => cp.Value.Equals(python, StringComparison.OrdinalIgnoreCase)));
        c.Check("archivist setup: Windscribe's firewall being on is pointed out (it can cut Tailscale), with a button for the owner",
            checks.Any(x => x.Title.Contains("firewall is on") && x.Actions.Count == 1));
        var w = c.OpenSetupPretend(guide); c.Pump(Task.Delay(300));
        if (w.Content is FrameworkElement fe) c.ShotOf(fe, "44-archivist-setup");
        w.Close();

        var busy = m.GiveOwnPythonAsync(); c.Pump(busy);
        c.Check("archivist setup: its own Python isn't set up while it downloads (its service has to restart): " + busy.Result,
            busy.Result?.Contains("downloading") == true && !File.Exists(Path.Combine(pyDir, ArchivistModule.OwnPythonName)));
        downloading = false;
        var own = m.GiveOwnPythonAsync(); c.Pump(own);
        c.Check("archivist setup: Give Archivist its own Python copies it beside python.exe and points the service at the copy" + (own.Result != null ? ": " + own.Result : ""),
            own.Result == null && File.Exists(Path.Combine(pyDir, ArchivistModule.OwnPythonName))
            && Board.Host.Services.Find("torrent-mover-web")?.Command.Contains(ArchivistModule.OwnPythonName) == true);

        // Split tunnelling through Windscribe's own Export and Import: a made-up export in its 2.16 shape.
        var mine = guide.RefreshAsync(); c.Pump(mine);
        split = guide.Checks().First(x => x.Title.StartsWith("Split tunnelling"));
        var ownPython = Path.Combine(pyDir, ArchivistModule.OwnPythonName);
        c.Check("archivist setup: with its own Python, split tunnelling offers \"Use the exported file\" and lists the three programs for doing it by hand",
            split.Actions.FirstOrDefault()?.Label == "Use the exported file" && split.Actions[0].Primary
            && split.Copies.Select(cp => cp.Value).SequenceEqual(new[] { ownPython, aria2, aria2Real }) && split.Steps[0].Contains("Advanced Options > App Preferences > Export"));
        var export = Path.Combine(root, "windscribe-prefs.json");
        const string exported = """
            {
                "engineSettings": { "isAllowLanTraffic": true },
                "guiSettings": { "isLaunchOnStartup": true, "splitTunneling": { "settings": { "active": false, "mode": 0 }, "apps": [], "networkRoutes": [] } },
                "persistentState": { "lastLocation": "NL" }
            }
            """;
        File.WriteAllText(export, exported);
        var prep = m.PrepareWindscribeAsync(null!, export); c.Pump(prep);
        var copy = WindscribeSettings.OutputPath(export);
        var copyText = File.Exists(copy) ? File.ReadAllText(copy) : "";
        c.Check("archivist setup: the export is read and a copy written beside it, split tunnelling Inclusive with the three programs; the export is left as it was" + (prep.Result != null ? ": " + prep.Result : ""),
            prep.Result == null && copyText.Contains("\"mode\": 1") && copyText.Contains(J(ownPython)) && copyText.Contains(J(aria2Real)) && copyText.Contains("\"isLaunchOnStartup\": true")
            && File.ReadAllText(export) == exported && m.PreparedFile == copy);
        var ready = guide.RefreshAsync(); c.Pump(ready);
        split = guide.Checks().First(x => x.Title.StartsWith("Split tunnelling"));
        c.Check("archivist setup: then it says it's ready to import, shows the file to pick in Windscribe, and the traffic check is the next button",
            split.Title.Contains("ready to import") && split.Copies[0] is { Label: "File to import" } && split.Copies[0].Value == copy && split.Detail.Contains("aria2c.exe")
            && split.Actions.Single(a => a.Label == "Check where traffic goes").Primary && split.Steps[0].Contains("Import") && split.Copies.Count == 1);
        var w2 = c.OpenSetupPretend(guide); c.Pump(Task.Delay(300));
        if (w2.Content is FrameworkElement fe2) c.ShotOf(fe2, "44b-archivist-split-import");
        w2.Close();
        var again = m.PrepareWindscribeAsync(null!, copy); c.Pump(again);
        c.Check("archivist setup: picking the copy again updates that copy (no second copy of a copy)",
            again.Result == null && m.PreparedFile == copy && Directory.GetFiles(root, "*.json").Length == 2);

        page.ConnectBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        for (int i = 0; i < 20 && !connected; i++) c.Pump(Task.Delay(100));
        c.Pump(Task.Delay(300));
        page.ProofBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        for (int i = 0; i < 20 && !proofOk; i++) c.Pump(Task.Delay(100));
        c.Pump(Task.Delay(300)); page.Refresh();
        c.Check("archivist page: Connect asks Archivist to connect to the chosen location; the check then proves the route",
            posts.Contains("/api/vpn/connect") && posts.Contains("/api/vpn/check") && page.VpnTitle.Text.Contains("Connected to Amsterdam"));
        var after = guide.RefreshAsync(); c.Pump(after);
        c.Check("archivist setup: with the route proven, split tunnelling shows as done",
            guide.Checks().Any(x => x.State == CheckState.Ok && x.Title.StartsWith("Proven")));
        c.Shot("45-archivist-connected");

        var status = c.Hb(new[] { "archivist", "status" });
        var vpn = c.Hb(new[] { "archivist", "vpn" });
        c.Check("archivist: hb archivist status and vpn say how it's doing: " + status.Text.Split('\n')[0],
            status.Code == 0 && status.Text.Contains("0 downloading") && vpn.Code == 0 && vpn.Text.Contains("searches and downloads protected"));
        m.Client.Fake = null;
    }
}
