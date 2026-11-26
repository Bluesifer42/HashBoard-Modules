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
    /// <summary>Everything of type T inside an element (its logical tree, so it works before it's drawn).</summary>
    static IEnumerable<T> Descendants<T>(object root) where T : DependencyObject
    {
        if (root is not DependencyObject d) yield break;
        foreach (var ch in LogicalTreeHelper.GetChildren(d))
        {
            if (ch is T t) yield return t;
            foreach (var x in Descendants<T>(ch)) yield return x;
        }
    }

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
        string chosenLoc = "Netherlands";         // typed in an older Archivist: not one of Windscribe's place names
        bool auto = false, dlVpn = true;
        int linger = 10;
        var posts = new List<string>();
        var bodies = new List<string>();
        var sourceRows = new List<string> { """{"id":"archive","name":"Internet Archive","kind":"archive","enabled":true,"vpn":false,"builtin":true,"url":"archive.org","has_key":false,"key_hint":""}""" };
        var cats = new Dictionary<string, (string Dest, string Mode)>(StringComparer.OrdinalIgnoreCase) { ["movies"] = (Path.Combine(root, "Movies"), "movie") };
        string Cats() => "{\"categories\":[" + string.Join(",", cats.OrderBy(k => k.Key).Select(k =>
            $$"""{"name":"{{k.Key}}","dest":"{{J(k.Value.Dest)}}","mode":"{{k.Value.Mode}}"}""")) + "]}";
        const string locations = """
            {"locations":[
              {"country":"US East","cc":"US","city":"New York","value":"New York","pro":false,"tz_hours":-5.0},
              {"country":"Netherlands","cc":"NL","city":"Amsterdam","value":"Amsterdam","pro":false,"tz_hours":1.0},
              {"country":"Romania","cc":"RO","city":"Bucharest","value":"Bucharest","pro":false,"tz_hours":2.0},
              {"country":"Japan","cc":"JP","city":"Tokyo","value":"Tokyo","pro":true,"tz_hours":9.0}],
             "problem":"","chosen":"","free_plan":true,"fetched_at":"2026-11-26T00:30:00"}
            """;
        static string Field(string json, string name)
        {
            using var d = System.Text.Json.JsonDocument.Parse(json);
            return d.RootElement.TryGetProperty(name, out var v) ? v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText() : "";
        }
        // What has finished: two copies of one film (the better one lately, the older one folded away), one waiting for
        // its proper name (stays in sight however old), and one from before Archivist noted finish times.
        int keepDays = 3;
        var gone = new HashSet<string>();
        var finishedRows = new (string Gid, string Name, string Pill, double? DaysAgo, bool Renaming, string Key, long Size)[]
        {
            ("f1", "Night Show S01E05", "1080p WEB", 0.2, false, "night show|s1e5", 1_400_000_000),
            ("f2", "The Long Road (2004)", "2160p BluRay", 1.5, false, "the long road|2004", 58_000_000_000),
            ("f3", "Release.Name.2021.1080p", "", 9, true, "", 2_000_000_000),
            ("f4", "The Long Road (2004)", "720p WEB", 12, false, "the long road|2004", 1_100_000_000),
            ("f5", "Old Film (1950)", "1080p", null, false, "old film|1950", 3_000_000_000),
        };
        bool Recent((string Gid, string Name, string Pill, double? DaysAgo, bool Renaming, string Key, long Size) f) =>
            f.Renaming || keepDays == 0 || f.DaysAgo is double d && d < keepDays;
        string Finished()
        {
            var live = finishedRows.Where(f => !gone.Contains(f.Gid)).ToList();
            return string.Join(",", live.OrderBy(f => Recent(f) ? 0 : 1).ThenBy(f => f.DaysAgo ?? 1e9).Select(f => $$"""
                {"gid":"{{f.Gid}}","name":"{{f.Name}}","pill":"{{f.Pill}}","category":"movies","finished_at":{{(f.DaysAgo is double d ? DateTimeOffset.Now.AddDays(-d).ToUnixTimeSeconds().ToString() : "null")}},
                 "recent":{{(Recent(f) ? "true" : "false")}},"renaming":{{(f.Renaming ? "true" : "false")}},"dupe":{{(f.Key.Length > 0 && live.Count(x => x.Key == f.Key) > 1 ? "true" : "false")}},"dkey":"{{f.Key}}"}
                """));
        }
        string Copies(string key) => "[" + string.Join(",", finishedRows.Where(f => f.Key == key && !gone.Contains(f.Gid)).Select(f => $$"""
            {"gid":"{{f.Gid}}","display":"{{f.Name}}","name":"x","pill":"{{f.Pill}}","state":"moved","size":{{f.Size}},"path":"{{J(Path.Combine(root, "Movies", f.Name + " " + f.Pill))}}"}
            """)) + "]";
        string Status() => $$$"""
            {"app":"Archivist","version":"1.1.0","jobs":{"active":{{{(downloading ? 1 : 0)}}},"queued":0,"done":57,"failed":0,"held_for_vpn":{{{(connected ? 0 : 2)}}},"total":60},
             "downloading":[{"gid":"a1","name":"Night of the Living Dead (1968)","state":"active","progress":0.42,"speed":2400000,"eta_seconds":600,"size":1500000000}],
             "finished":[{{{Finished()}}}],"finished_days":{{{keepDays}}},
             "vpn":{"provider":"windscribe","connected":{{{(connected ? "true" : "false")}}}}}
            """;
        string Vpn() => $$$"""
            {"provider":"windscribe","installed":true,"app_running":true,"logged_in":true,"connected":{{{(connected ? "true" : "false")}}},"connecting":false,
             "auto":{{{(auto ? "true" : "false")}}},"auto_connected":false,"linger_min":{{{linger}}},
             "auto_note":"{{{(auto ? connected ? "Automatic: you connected it, so it stays on until you disconnect it." : "Automatic: off until a search or a download needs it." : "")}}}",
             "location":"{{{(connected ? "Amsterdam" : "")}}}","chosen_location":"{{{chosenLoc}}}","adapter_name_setting":"","bind_guard":false,"adapter":{{{(connected ? "{\"name\":\"Windscribe\",\"ip\":\"10.1.2.3\",\"up\":true}" : "null")}}},
             "firewall":"{{{(firewallOn ? "On" : "Off")}}}","data_used":"1.25 GB","data_limit":"10.00 GB","data_left":"8.75 GB","downloads_through_vpn":{{{(dlVpn ? "true" : "false")}}},
             "protected":{"search":{{{(connected ? "true" : "false")}}},"downloads":{{{(connected ? "true" : "false")}}}},"holding_downloads":{{{(connected ? "false" : "true")}}},
             "proof":{"at":"2026-11-25T19:00:00","ok":{{{(proofOk ? "true" : "false")}}},"archivist_route":{"ip":"x","loc":"{{{(proofOk ? "NL" : "GB")}}}"},"download_route":{"ip":"x","loc":"{{{(proofOk ? "NL" : "GB")}}}"},"home":{"ip":"y","loc":"GB"},
                      "detail":"{{{(proofOk ? "Archivist and its downloads go through the VPN (NL); everything else stays home (GB)." : "The VPN isn't connected, so Archivist is on your home connection (GB).")}}}","current":true},
             "paused_by_vpn":[],"problem":"{{{(connected || auto ? "" : "Windscribe isn't connected")}}}",
             "programs":{"archivist":"{{{J(pyDir + "\\archivist-python.exe")}}}","aria2":"{{{J(aria2)}}}","aria2_real":"{{{J(aria2Real)}}}"}}
            """;
        m.Client.Fake = (call, body) =>
        {
            if (call.StartsWith("POST ")) { posts.Add(call[5..]); bodies.Add(body); }
            switch (call)
            {
                case "GET /api/status": return Status();
                case "GET /api/vpn": return Vpn();
                case "GET /api/sources": return "{\"sources\":[" + string.Join(",", sourceRows) + "]}";
                case "GET /api/categories": return Cats();
                case "GET /api/vpn/locations": case "GET /api/vpn/locations?fresh=1": return locations;
                case "POST /api/vpn/connect": connected = true; return """{"ok":true}""";
                case "POST /api/vpn/check": proofOk = connected; return """{"ok":true,"text":"checked"}""";
                case "POST /api/vpn/firewall": firewallOn = false; return """{"ok":true}""";
                case "POST /api/vpn/settings":
                    if (Field(body, "location") is { Length: > 0 } loc) chosenLoc = loc;
                    if (Field(body, "auto") is "true" or "false") auto = Field(body, "auto") == "true";
                    if (int.TryParse(Field(body, "linger"), out var lg)) linger = lg;
                    return """{"ok":true}""";
                case "POST /api/sources/test": return """{"ok":true,"count":3,"ms":420}""";
                case var dq when dq.StartsWith("GET /api/dupes?key="): return Copies(Uri.UnescapeDataString(dq["GET /api/dupes?key=".Length..]));
                case "POST /api/delfile": gone.Add(Field(body, "gid")); return """{"ok":true,"freed":1100000000}""";
                case "POST /api/downloads/settings":
                    if (!int.TryParse(Field(body, "finished_days"), out var kd)) return """{"ok":false,"error":"the number of days must be a whole number"}""";
                    keepDays = kd;
                    return $$"""{"ok":true,"finished_days":{{kd}}}""";
                case "POST /api/sources" when Field(body, "action") == "add":
                    sourceRows.Add($$"""{"id":"s{{sourceRows.Count}}","name":"{{Field(body, "name")}}","kind":"{{Field(body, "kind")}}","enabled":true,"vpn":{{Field(body, "vpn")}},"builtin":false,"url":"{{Field(body, "url")}}","has_key":true,"key_hint":"{{Field(body, "key")[^4..]}}"}""");
                    return """{"ok":true}""";
                case "POST /api/categories" when Field(body, "action") == "save":
                    cats[Field(body, "name")] = (Field(body, "dest"), Field(body, "mode"));
                    return """{"ok":true}""";
                default: return """{"ok":true}""";
            }
        };

        // A stand-in for HashBoard's Archivist service (never started), and another service on the same Python.
        Board.Host.Services.Save(new ServiceSpec { Name = ArchivistInfo.ServiceName, Group = "Media", Command = $"{python} serve.py", WorkingDir = Path.Combine(root, "torrent-mover") });
        Board.Host.Services.Save(new ServiceSpec { Name = "python-neighbour (test)", Group = "Media", Command = $"\"{python}\" other.py", WorkingDir = root });
        c.ReloadModules(); c.Pump(Task.Delay(200));
        c.Check("archivist: an Archivist service that was already set up brings the module in by itself, and belongs to it",
            c.IsAdded("archivist") && Board.Host.Services.Find(ArchivistInfo.ServiceName)?.Module == "archivist" && c.NavShown("archivist"));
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
            && Board.Host.Services.Find(ArchivistInfo.ServiceName)?.Command.Contains(ArchivistModule.OwnPythonName) == true);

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

        // Settings live here now, not on Archivist's phone page: the VPN (location picked from Windscribe's list),
        // search sources and categories.
        c.Navigate("archivist"); c.Pump(Task.Delay(200));
        var loaded = m.LoadLocationsAsync(); c.Pump(loaded);
        page.Refresh(); c.Pump(Task.Delay(200));
        var chips = page.LocationChips.Children.OfType<System.Windows.Controls.RadioButton>().ToList();
        string[] labels = chips.Select(x => x.Content as string ?? "").ToArray();
        c.Check("archivist settings: the location is picked from Windscribe's list (only what the free plan can use, no typing); one typed before shows as such and stays picked: " + string.Join(" | ", labels),
            labels.Length == 4 && labels[0].StartsWith("Netherlands (typed before") && chips[0].IsChecked == true && labels.Contains("Amsterdam · Netherlands")
            && labels.Contains("New York · US East") && !labels.Any(l => l.Contains("Tokyo")) && page.LocationNote.Text.Contains("UK isn't listed")
            && page.LocationSection.Visibility == Visibility.Visible && page.ProviderChips.Children.Count == 3);
        chips.First(x => (string)x.Content == "Amsterdam · Netherlands").IsChecked = true;
        for (int i = 0; i < 20 && chosenLoc != "Amsterdam"; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        c.Check("archivist settings: picking Amsterdam saves it at once, and Connect goes there",
            chosenLoc == "Amsterdam" && bodies.Last().Contains("\"location\":\"Amsterdam\"") && (string)page.ConnectBtn.Content == "Connect (Amsterdam)"
            && page.SettingsNote.Text.StartsWith("Saved. Location: Amsterdam · Netherlands")
            && page.LocationChips.Children.OfType<System.Windows.Controls.RadioButton>().Single(x => x.IsChecked == true).Content as string == "Amsterdam · Netherlands");
        // Automatic: off until a search or download needs it.
        c.Check("archivist settings: \"When the VPN is on\" offers Automatic or When I connect it; how long it stays on only shows for Automatic",
            page.AutoChips.Children.Count == 2 && page.AutoChips.Children.OfType<System.Windows.Controls.RadioButton>().Last().IsChecked == true
            && page.LingerSection.Visibility == Visibility.Collapsed);
        page.AutoChips.Children.OfType<System.Windows.Controls.RadioButton>().First().IsChecked = true;
        for (int i = 0; i < 20 && !auto; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        page.LingerChips.Children.OfType<System.Windows.Controls.RadioButton>().First(x => (string)x.Content == "30 min").IsChecked = true;
        for (int i = 0; i < 20 && linger != 30; i++) c.Pump(Task.Delay(50));
        connected = false;
        var resting = m.RefreshAsync(all: true); c.Pump(resting); page.Refresh();
        c.Check("archivist settings: switched to Automatic (saved at once), 30 min after the last search or download; while it's off that's shown as normal, not a warning",
            auto && linger == 30 && bodies.Any(b => b.Contains("\"auto\":true")) && page.LingerSection.Visibility == Visibility.Visible
            && page.VpnTitle.Text.StartsWith("Off: Archivist switches it on") && page.VpnCard.BorderBrush == KitUi.Res("Border")
            && page.SettingsNote.Text.Contains("stays on for 30 min"));
        var restGuide = guide.RefreshAsync(); c.Pump(restGuide);
        c.Check("archivist setup: with the VPN off between uses, the last proof still counts (split tunnelling shows as done)",
            guide.Checks().Any(x => x.State == CheckState.Ok && x.Title.StartsWith("Proven")));
        c.Shot("46-archivist-automatic");
        connected = true;
        var back = m.RefreshAsync(all: true); c.Pump(back); page.Refresh();

        void ShotAt(FrameworkElement card, string name)
        {
            page.Scroller.ScrollToVerticalOffset(card.TranslatePoint(new Point(0, 0), (UIElement)page.Scroller.Content).Y - 20);
            c.Pump(Task.Delay(250));
            c.Shot(name);
        }
        ShotAt(page.SettingsCard, "46a-archivist-vpn-settings");

        page.AddSourceBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        page.NewSrcName.Text = "My indexer";
        page.NewSrcUrl.Text = "https://indexer.example/api";
        page.NewSrcKey.Password = "made-up-key-9876";
        page.NewSourcePanel.Children.OfType<System.Windows.Controls.StackPanel>().Last().Children.OfType<System.Windows.Controls.Button>().First()
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        for (int i = 0; i < 20 && sourceRows.Count < 2; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        string added = bodies.LastOrDefault(b => b.Contains("\"action\":\"add\"")) ?? "";
        c.Check("archivist settings: a search source is added here (Torznab, through the VPN, its key sent once and only its end shown)",
            sourceRows.Count == 2 && added.Contains("\"kind\":\"torznab\"") && added.Contains("\"vpn\":true") && added.Contains("made-up-key-9876")
            && page.SourcesPanel.Children.Count == 2 && page.NewSourcePanel.Visibility == Visibility.Collapsed && page.NewSrcKey.Password == ""
            && Descendants<System.Windows.Controls.TextBlock>(page.SourcesPanel).Any(t => t.Text.Contains("key ending 9876"))
            && !Descendants<System.Windows.Controls.TextBlock>(page.SourcesPanel).Any(t => t.Text.Contains("made-up-key")));
        var testBtn = Descendants<System.Windows.Controls.Button>(page.SourcesPanel.Children[1]).First(b => (string)b.Content == "Test");
        testBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        c.Pump(Task.Delay(300));
        c.Check("archivist settings: Test asks the source and says how it answered",
            posts.Contains("/api/sources/test") && Descendants<System.Windows.Controls.TextBlock>(page.SourcesPanel.Children[1]).Any(t => t.Text == "It answered: 3 results in 0.4 s."));
        ShotAt(page.SourcesCard, "46b-archivist-sources");

        var anime = Path.Combine(root, "Anime");
        page.CatName.Text = "anime"; page.CatDest.Text = anime;
        page.CatModeChips.Children.OfType<System.Windows.Controls.RadioButton>().Last().IsChecked = true;
        page.CatSaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        for (int i = 0; i < 20 && !cats.ContainsKey("anime"); i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        c.Check("archivist settings: a category is added with its folder and how its files are put away (shows: Show\\Season NN)",
            cats.TryGetValue("anime", out var an) && an == (anime, "tv") && page.CategoriesPanel.Children.Count == 2 && page.CatName.Text == "" && (string)page.CatSaveBtn.Content == "Add category");
        Descendants<System.Windows.Controls.Button>(page.CategoriesPanel.Children[0]).First(b => (string)b.Content == "Change")
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        bool editing = page.CatName.Text == "anime" && page.CatName.IsReadOnly && page.CatDest.Text == anime && (string)page.CatSaveBtn.Content == "Save category";
        page.CatModeChips.Children.OfType<System.Windows.Controls.RadioButton>().First().IsChecked = true;
        page.CatSaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        for (int i = 0; i < 20 && cats["anime"].Mode != "flat"; i++) c.Pump(Task.Delay(50));
        c.Check("archivist settings: Change fills the form with that category (its name kept) and saves the change",
            editing && cats["anime"].Mode == "flat" && cats.Count == 2);
        page.CatName.Text = "x"; page.CatDest.Text = "relative\\folder";
        page.CatSaveBtn.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        c.Check("archivist settings: a folder that isn't a full path is refused before asking Archivist",
            page.CategoriesError.Visibility == Visibility.Visible && !cats.ContainsKey("x"));
        page.CatName.Text = page.CatDest.Text = "";
        page.CategoriesError.Visibility = Visibility.Collapsed;
        ShotAt(page.CategoriesCard, "46c-archivist-categories");
        page.Scroller.ScrollToTop();

        // The download list: downloading, then what finished in the last 3 days (newest first), older ones folded into
        // "Finished earlier": hidden, not forgotten, so a duplicate still shows every copy, each with its own Delete.
        static RoutedEventArgs Click() => new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
        var listNow = m.RefreshAsync(all: true); c.Pump(listNow); page.Refresh(); c.Pump(Task.Delay(100));
        // the name line is built from runs (name, then its quality in grey), which leaves TextBlock.Text empty
        static string Head(UIElement row) => Descendants<System.Windows.Controls.TextBlock>(row).First() is var t && t.Inlines.Count > 0
            ? string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) : "";
        static string Meta(UIElement row) => string.Join(" | ", Descendants<System.Windows.Controls.TextBlock>(row).Skip(1).Select(t => t.Text));
        static string Btn(System.Windows.Controls.Button b) => b.Content as string ?? "";
        var recentRows = page.FinishedPanel.Children.Cast<UIElement>().ToList();
        string? KeepPicked() => page.KeepChips.Children.OfType<System.Windows.Controls.RadioButton>().SingleOrDefault(x => x.IsChecked == true)?.Content as string;
        c.Check("archivist list: downloading first, then what finished in the last 3 days, newest first (one waiting for its proper name stays in sight); older ones fold into one line: "
                + string.Join(" | ", recentRows.Select(Head)),
            page.DownloadsPanel.Children.Count == 1 && page.FinishedTitle.Text == "FINISHED IN THE LAST 3 DAYS" && recentRows.Count == 3
            && Head(recentRows[0]).StartsWith("Night Show S01E05") && Head(recentRows[1]).StartsWith("The Long Road (2004)") && Head(recentRows[2]).StartsWith("Release.Name")
            && Meta(recentRows[0]).Contains("in your library · finished today") && Meta(recentRows[2]).Contains("until its proper name arrives")
            && page.EarlierBtn.Visibility == Visibility.Visible && Btn(page.EarlierBtn).EndsWith("Finished earlier (2)") && page.EarlierPanel.Visibility == Visibility.Collapsed
            && KeepPicked() == "3 days" && page.KeepChips.Children.Count == 4);
        page.EarlierBtn.RaiseEvent(Click());
        var earlierRows = page.EarlierPanel.Children.Cast<UIElement>().ToList();
        c.Check("archivist list: \"Finished earlier\" opens: the older copy of the film, then one from before finish times were noted (so no time): "
                + string.Join(" | ", earlierRows.Select(Head)),
            page.EarlierPanel.Visibility == Visibility.Visible && earlierRows.Count == 2 && Head(earlierRows[0]).Contains("720p WEB") && Meta(earlierRows[0]).Contains("finished ")
            && Head(earlierRows[1]).StartsWith("Old Film") && !Meta(earlierRows[1]).Contains("finished") && Btn(page.EarlierBtn).StartsWith("▾"));
        ShotAt(page.DownloadsCard, "46d-archivist-list");

        Descendants<System.Windows.Controls.Button>(page.FinishedPanel.Children[1]).First(b => Btn(b) == "Duplicate: see the copies").RaiseEvent(Click());
        for (int i = 0; i < 20 && !(page.OpenCopies.TryGetValue("the long road|2004", out var cp) && cp != null); i++) c.Pump(Task.Delay(50));
        var copies = page.OpenCopies.TryGetValue("the long road|2004", out var opened) && opened != null ? opened : new List<DupeRow>();
        c.Check("archivist list: a duplicate shows every copy, the folded-away one too, best first, each with its own Delete",
            copies.Count == 2 && copies[0].Pill == "2160p BluRay" && copies[1].Gid == "f4" && copies[1].Path?.EndsWith("720p WEB") == true
            && Descendants<System.Windows.Controls.Button>(page.FinishedPanel.Children[1]).Count(b => Btn(b) == "Delete this one") == 2
            && Descendants<System.Windows.Controls.Button>(page.EarlierPanel.Children[0]).Count(b => Btn(b) == "Delete this one") == 2);
        ShotAt(page.DownloadsCard, "46e-archivist-duplicate");
        if (copies.Count == 2)
        {
            var del = page.DeleteCopyAsync(copies[1]); c.Pump(del);
            page.Refresh();
            c.Check("archivist list: deleting the lower-quality copy (after its question) gives Archivist its exact folder; one copy left, so it's no longer a duplicate",
                del.Result && bodies.Last().Contains("\"gid\":\"f4\"") && bodies.Last().Contains("720p WEB") && page.OpenCopies.Count == 0
                && page.EarlierPanel.Children.Count == 1 && Btn(page.EarlierBtn).EndsWith("(1)") && page.ListNote.Text.StartsWith("Deleted ")
                && !Descendants<System.Windows.Controls.Button>(page.FinishedPanel).Any(b => Btn(b).StartsWith("Duplicate")));
        }
        page.KeepChips.Children.OfType<System.Windows.Controls.RadioButton>().First(x => x.Content as string == "1 day").IsChecked = true;
        for (int i = 0; i < 20 && keepDays != 1; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        c.Check("archivist list: how long finished downloads stay is picked here and saved at once; at 1 day, the film from yesterday folds away",
            keepDays == 1 && bodies.Last().Contains("\"finished_days\":1") && page.FinishedTitle.Text == "FINISHED IN THE LAST DAY" && KeepPicked() == "1 day"
            && page.FinishedPanel.Children.Count == 2 && Btn(page.EarlierBtn).EndsWith("(2)") && page.ListNote.Text.StartsWith("Saved. Finished downloads stay in the list for a day"));
        page.KeepChips.Children.OfType<System.Windows.Controls.RadioButton>().First(x => x.Content as string == "Always").IsChecked = true;
        for (int i = 0; i < 20 && keepDays != 0; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        c.Check("archivist list: \"Always\" keeps every finished download in the list, and nothing is folded",
            keepDays == 0 && page.FinishedTitle.Text == "FINISHED" && page.FinishedPanel.Children.Count == 4 && page.EarlierBtn.Visibility == Visibility.Collapsed);
        page.KeepChips.Children.OfType<System.Windows.Controls.RadioButton>().First(x => x.Content as string == "3 days").IsChecked = true;
        for (int i = 0; i < 20 && keepDays != 3; i++) c.Pump(Task.Delay(50));
        page.EarlierBtn.RaiseEvent(Click());
        page.ListNote.Visibility = Visibility.Collapsed;
        page.Scroller.ScrollToTop();

        // Downloads set to the home connection: split tunnelling is Archivist's own Python, plus Jackett when HashBoard
        // runs it (it asks the sites itself), and aria2 stays out.
        var jackettExe = Path.Combine(Directory.CreateDirectory(Path.Combine(root, "jackett")).FullName, "JackettConsole.exe");
        Board.Host.Services.Save(new ServiceSpec { Name = "jackett (test)", Group = "Media", Command = $"\"{jackettExe}\" --ListenPrivate --Port 9117" });
        dlVpn = false;
        var homeDl = m.RefreshAsync(all: true); c.Pump(homeDl);
        var (progs, whyNot) = m.SplitPrograms();
        c.Check("archivist setup: with downloads on the home connection, split tunnelling is Archivist's own Python and Jackett, without aria2: " + string.Join(" | ", progs.Select(Path.GetFileName)),
            whyNot == null && progs.Count == 2 && progs[0].EndsWith(ArchivistModule.OwnPythonName) && progs[1].Equals(jackettExe, StringComparison.OrdinalIgnoreCase));
        dlVpn = true;
        var dlBack = m.RefreshAsync(all: true); c.Pump(dlBack);
        var (progs2, _) = m.SplitPrograms();
        c.Check("archivist setup: with downloads through the VPN, aria2 (both paths) is in it too", progs2.Count == 4 && progs2.Contains(aria2) && progs2.Contains(aria2Real));

        var status = c.Hb(new[] { "archivist", "status" });
        var vpn = c.Hb(new[] { "archivist", "vpn" });
        c.Check("archivist: hb archivist status and vpn say how it's doing: " + status.Text.Split('\n')[0],
            status.Code == 0 && status.Text.Contains("0 downloading") && vpn.Code == 0 && vpn.Text.Contains("searches and downloads protected"));
        m.Client.Fake = null;
    }
}
