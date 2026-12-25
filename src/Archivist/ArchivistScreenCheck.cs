using System.IO;
using System.Windows;
using HashBoard.Kit;

namespace HashBoard.Archivist;

/// <summary>
/// The Archivist module's part of HashBoard's screen check: a pretend Archivist (made-up answers to its API), a
/// stand-in service and a stand-in Python inside the test data folder. The real Archivist is never asked, and the VPN
/// is never touched (HashBoard's own screen check has a pretend one).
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
        static string J(string path) => path.Replace("\\", "\\\\");
        static RoutedEventArgs Click() => new(System.Windows.Controls.Primitives.ButtonBase.ClickEvent);
        static string Btn(System.Windows.Controls.Button b) => b.Content as string ?? "";

        // The pretend Archivist 2.0: the VPN is HashBoard's (Archivist passes on what HashBoard says); Archivist's own
        // part is whether downloads go through it and what it holds while it isn't usable.
        bool connected = false, automatic = false, hashboard = true, dlVpn = true, downloading = true;
        int vpnGets = 0;
        var posts = new List<string>();
        var bodies = new List<string>();
        var retired = new List<string>();          // asked of Archivist, but Archivist 2.0 no longer has it
        var sourceRows = new List<string> { """{"id":"archive","name":"Internet Archive","kind":"archive","enabled":true,"vpn":false,"builtin":true,"url":"archive.org","has_key":false,"key_hint":""}""" };
        var cats = new Dictionary<string, (string Dest, string Mode)>(StringComparer.OrdinalIgnoreCase) { ["movies"] = (Path.Combine(root, "Movies"), "movie") };
        string Cats() => "{\"categories\":[" + string.Join(",", cats.OrderBy(k => k.Key).Select(k =>
            $$"""{"name":"{{k.Key}}","dest":"{{J(k.Value.Dest)}}","mode":"{{k.Value.Mode}}"}""")) + "]}";
        static string Field(string json, string name)
        {
            using var d = System.Text.Json.JsonDocument.Parse(json);
            return d.RootElement.TryGetProperty(name, out var v) ? v.ValueKind == System.Text.Json.JsonValueKind.String ? v.GetString() ?? "" : v.GetRawText() : "";
        }
        static string Tf(bool b) => b ? "true" : "false";
        // Two downloads wait while the VPN is off and HashBoard won't switch it on by itself (automatic off).
        int Held() => hashboard && (connected || automatic) || !dlVpn ? 0 : 2;
        string Problem() => !hashboard ? "HashBoard isn't answering." : connected || automatic ? "" : "The VPN is off.";
        string Note() => automatic ? connected ? "On while programs are using it." : "Off until something needs it." : "Only when you connect it.";
        string HeldList() => string.Join(",", Enumerable.Range(0, Held()).Select(i => $$"""
            {"gid":"h{{i}}","name":"{{(i == 0 ? "Big Buck Bunny (2008)" : "Sintel (2010)")}}","since":"2026-11-30T10:0{{i}}:00"}
            """));
        string Vpn() => $$$"""
            {"hashboard":{{{Tf(hashboard)}}},"provider":"windscribe","connected":{{{Tf(connected)}}},"connecting":false,"location":"{{{(connected ? "Amsterdam" : "")}}}",
             "chosen_location":"Amsterdam","automatic":{{{Tf(automatic)}}},"proxy":"socks5h://127.0.0.1:9119","address":{{{(connected ? "\"10.112.4.9\"" : "null")}}},
             "data_used":1342177280,"data_limit":10737418240,"data_left":9395240960,"proven":{{{(connected ? "true" : "null")}}},
             "downloads_through_vpn":{{{Tf(dlVpn)}}},"holding_downloads":{{{Tf(dlVpn && !connected)}}},"paused_by_vpn":[{{{HeldList()}}}],
             "bound_to":{{{(connected && dlVpn ? "\"10.112.4.9\"" : "null")}}},"problem":"{{{Problem()}}}","note":"{{{Note()}}}"}
            """;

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
            {"app":"Archivist","version":"2.0.0","jobs":{"active":{{{(downloading ? 1 : 0)}}},"queued":0,"done":57,"failed":0,"held_for_vpn":{{{Held()}}},"total":60},
             "downloading":[{"gid":"a1","name":"Night of the Living Dead (1968)","state":"active","progress":0.42,"speed":2400000,"eta_seconds":600,"size":1500000000}],
             "finished":[{{{Finished()}}}],"finished_days":{{{keepDays}}},
             "vpn":{"hashboard":{{{Tf(hashboard)}}},"connected":{{{Tf(connected)}}},"location":"{{{(connected ? "Amsterdam" : "")}}}","downloads_through_vpn":{{{Tf(dlVpn)}}},
                    "holding_downloads":{{{Tf(dlVpn && !connected)}}},"paused_by_vpn":{{{Held()}}},"problem":"{{{Problem()}}}","data_used":1342177280,"data_limit":10737418240}}
            """;
        m.Client.Fake = (call, body) =>
        {
            if (call.StartsWith("POST ")) { posts.Add(call[5..]); bodies.Add(body); }
            switch (call)
            {
                case "GET /api/status": return Status();
                case "GET /api/vpn": vpnGets++; return Vpn();
                case "GET /api/sources": return "{\"sources\":[" + string.Join(",", sourceRows) + "]}";
                case "GET /api/categories": return Cats();
                case "POST /api/vpn/settings":
                    using (var d = System.Text.Json.JsonDocument.Parse(body))
                        foreach (var p in d.RootElement.EnumerateObject())
                            if (p.Name == "downloads") dlVpn = p.Value.ValueKind == System.Text.Json.JsonValueKind.True;
                            else retired.Add("the VPN setting " + p.Name);
                    return $$$"""{"ok":true,"settings":{"downloads":{{{Tf(dlVpn)}}}}}""";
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
                // gone in Archivist 2.0 (the VPN is HashBoard's now): connect, disconnect, the route check, the firewall, locations
                case var gone2 when gone2.StartsWith("GET /api/vpn/") || gone2 is "POST /api/vpn/connect" or "POST /api/vpn/disconnect" or "POST /api/vpn/check" or "POST /api/vpn/firewall":
                    retired.Add(gone2);
                    return """{"ok":false,"error":"not found"}""";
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
        string Lines() => string.Join(" | ", page.VpnLines.Children.OfType<System.Windows.Controls.TextBlock>().Select(t => t.Text));
        c.Check("archivist page: its downloads, and the VPN card: off, 2 downloads waiting for it and why: " + Lines(),
            page.DownloadsPanel.Children.Count == 1 && page.VpnTitle.Text == "Off" && page.VpnCard.BorderBrush == KitUi.Res("Warn")
            && Lines().StartsWith("2 downloads are waiting for the VPN. The VPN is off.") && Lines().Contains("Automatic is off: it's on only when you connect it.")
            && Lines().Contains("Used 1.3 GB of 10.0 GB this month") && page.StatusText.Text.Contains("2 waiting for the VPN"));
        c.Check("archivist: holding downloads for the VPN is announced once (Home and the phone)", m.Status?.Held == 2 && m.Vpn?.Held.Count == 2);
        c.Check("archivist: while it downloads, the busy guard keeps the PC awake (the screen may sleep)", m.BusySigns(DateTime.Now).Single() is { NeedsScreen: false });
        c.Shot("43-archivist-held");

        // Setup: the service, its own Python, and HashBoard's VPN (no Windscribe steps: the VPN page owns the VPN).
        var guide = (ArchivistGuide)((IModuleSetup)m).SetupGuides().Single();
        var refresh = guide.RefreshAsync(); c.Pump(refresh);
        var checks = guide.Checks();
        c.Check("archivist setup: its own Python first; HashBoard's VPN is checked with a button to its page; Archivist uses it; no split tunnelling, proof, firewall or location steps: "
                + string.Join(" | ", checks.Select(x => x.Title)),
            checks.Any(x => x.Title.StartsWith("Archivist shares its Python with python-neighbour"))
            && checks.Any(x => x.Title.StartsWith("HashBoard's VPN") && x.Actions.Any(a => a.Label == "Open the VPN page"))
            && checks.Any(x => x is { State: CheckState.Ok, Title: "Archivist uses HashBoard's VPN" }) && checks.Any(x => x.Title == "2 downloads waiting for the VPN")
            && !checks.Any(x => x.Title.Contains("plit tunnelling") || x.Title.Contains("firewall") || x.Title.Contains("location") || x.Title.StartsWith("Windscribe") || x.Title.StartsWith("Proven")));
        var noVpn = ArchivistGuide.VpnChosenCheck(new KitVpnStatus { Provider = "none" });
        if (noVpn.Actions.FirstOrDefault() is { } openVpn) c.Pump(openVpn.Run(null!));
        c.Pump(Task.Delay(200));
        bool ShowingVpnPage() => c.Window.FindName("PageHost") is System.Windows.Controls.ContentControl host && c.Page("vpn") is { } vp && ReferenceEquals(host.Content, vp);
        c.Check("archivist setup: with no VPN chosen in HashBoard it says so, and its fix opens HashBoard's VPN page",
            noVpn is { State: CheckState.Warn, Title: "HashBoard has no VPN chosen" } && noVpn.Actions.Single() is { Label: "Open the VPN page", Primary: true } && ShowingVpnPage());
        c.Navigate("archivist"); c.Pump(Task.Delay(200));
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

        // The card's button goes to HashBoard's VPN page.
        c.Navigate("archivist"); c.Pump(Task.Delay(200));
        page.VpnPageBtn.RaiseEvent(Click()); c.Pump(Task.Delay(200));
        c.Check("archivist page: the VPN card's \"VPN page\" button shows HashBoard's VPN page, and it's the card's only button",
            ShowingVpnPage() && Descendants<System.Windows.Controls.Button>(page.VpnCard).Select(Btn).SequenceEqual(new[] { "VPN page" }));
        c.Navigate("archivist"); c.Pump(Task.Delay(200));

        // Archivist's one VPN setting: downloads through the VPN (switching it off asks first; the check skips the question).
        var off = page.SaveDownloadsAsync(false); c.Pump(off); page.Refresh();
        bool savedOff = off.Result && bodies.LastOrDefault() == """{"downloads":false}""" && !dlVpn && page.DownloadsSwitch.IsChecked == false
            && page.SettingsNote.Text == "Saved. Downloads use your home connection while the VPN is off." && Lines().Contains("Downloads use your home connection")
            && page.VpnTitle.Text == "Off" && !Lines().Contains("waiting for the VPN");
        page.DownloadsSwitch.IsChecked = true;
        page.DownloadsSwitch.RaiseEvent(Click());
        for (int i = 0; i < 20 && !dlVpn; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        c.Check("archivist settings: \"Downloads go through the VPN\" is saved at once ({\"downloads\":false}, then true), and the card follows",
            savedOff && dlVpn && bodies.Last() == """{"downloads":true}""" && page.DownloadsSwitch.IsChecked == true
            && page.SettingsNote.Text == "Saved. Downloads wait for the VPN while it's off." && Lines().StartsWith("2 downloads are waiting"));
        c.Check("archivist settings: that switch is all the VPN settings there are (no VPN, location, automatic, adapter or hard guard choices)",
            Descendants<System.Windows.Controls.CheckBox>(page.SettingsCard).Count() == 1 && !Descendants<System.Windows.Controls.RadioButton>(page.SettingsCard).Any()
            && !Descendants<System.Windows.Controls.TextBox>(page.SettingsCard).Any() && !Descendants<System.Windows.Controls.Button>(page.SettingsCard).Any());

        void ShotAt(FrameworkElement card, string name)
        {
            page.Scroller.ScrollToVerticalOffset(card.TranslatePoint(new Point(0, 0), (UIElement)page.Scroller.Content).Y - 20);
            c.Pump(Task.Delay(250));
            c.Shot(name);
        }
        ShotAt(page.SettingsCard, "46a-archivist-vpn-settings");
        page.SettingsNote.Visibility = Visibility.Collapsed;
        page.Scroller.ScrollToTop();

        // On, then automatic and off between uses, then Archivist unable to reach HashBoard.
        connected = true;
        var on = m.RefreshAsync(all: true); c.Pump(on); page.Refresh(); c.Pump(Task.Delay(100));
        c.Check("archivist page: with the VPN on, the card says where, and that downloads go through it (the downloader tied to it): " + Lines(),
            page.VpnTitle.Text == "On, connected to Amsterdam" && page.VpnCard.BorderBrush == KitUi.Res("Accent")
            && Lines().Contains("Downloads go through it: the downloader is tied to the VPN (10.112.4.9).") && !Lines().Contains("waiting"));
        c.Shot("45-archivist-connected");
        connected = false; automatic = true;
        var rest = m.RefreshAsync(all: true); c.Pump(rest); page.Refresh(); c.Pump(Task.Delay(100));
        c.Check("archivist page: automatic and off between uses is shown as normal, not a warning",
            page.VpnTitle.Text == "Off until something needs it" && page.VpnCard.BorderBrush == KitUi.Res("Border") && page.VpnDot.Fill == KitUi.Res("Muted")
            && !page.StatusText.Text.Contains("waiting for the VPN"));
        c.Shot("46-archivist-automatic");
        hashboard = false;
        var lost = m.RefreshAsync(all: true); c.Pump(lost); page.Refresh();
        c.Check("archivist page: when Archivist can't reach HashBoard's VPN, the card says so, and why",
            page.VpnTitle.Text == "Archivist can't reach HashBoard's VPN" && Lines().StartsWith("2 downloads are waiting for the VPN. HashBoard isn't answering."));
        hashboard = true; automatic = false;

        // The VPN in short comes with every status (every few seconds); when it changes, the full state is asked for at
        // once instead of waiting for every third time. (Pretend answers come back at once, so nothing else runs between.)
        var back = m.RefreshAsync(all: true); c.Pump(back);
        var fetched = new List<int>();
        for (int i = 0; i < 3; i++) { int before = vpnGets; _ = m.RefreshAsync(); fetched.Add(vpnGets - before); }
        if (fetched[0] == 1) _ = m.RefreshAsync();            // that one would be the every-third-time ask: let it pass
        connected = true;
        int beforeChange = vpnGets;
        _ = m.RefreshAsync();
        c.Check("archivist: the full VPN state is asked for every third time, and at once when the short one in the status changes: " + string.Join(",", fetched),
            fetched.Sum() == 1 && vpnGets - beforeChange == 1 && m.Vpn?.Connected == true);
        page.Refresh(); c.Pump(Task.Delay(100));

        page.AddSourceBtn.RaiseEvent(Click());
        page.NewSrcName.Text = "My indexer";
        page.NewSrcUrl.Text = "https://indexer.example/api";
        page.NewSrcKey.Password = "made-up-key-9876";
        page.NewSourcePanel.Children.OfType<System.Windows.Controls.StackPanel>().Last().Children.OfType<System.Windows.Controls.Button>().First().RaiseEvent(Click());
        for (int i = 0; i < 20 && sourceRows.Count < 2; i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        string added = bodies.LastOrDefault(b => b.Contains("\"action\":\"add\"")) ?? "";
        c.Check("archivist settings: a search source is added here (Torznab, through the VPN, its key sent once and only its end shown)",
            sourceRows.Count == 2 && added.Contains("\"kind\":\"torznab\"") && added.Contains("\"vpn\":true") && added.Contains("made-up-key-9876")
            && page.SourcesPanel.Children.Count == 2 && page.NewSourcePanel.Visibility == Visibility.Collapsed && page.NewSrcKey.Password == ""
            && Descendants<System.Windows.Controls.TextBlock>(page.SourcesPanel).Any(t => t.Text.Contains("key ending 9876"))
            && !Descendants<System.Windows.Controls.TextBlock>(page.SourcesPanel).Any(t => t.Text.Contains("made-up-key")));
        var testBtn = Descendants<System.Windows.Controls.Button>(page.SourcesPanel.Children[1]).First(b => Btn(b) == "Test");
        testBtn.RaiseEvent(Click());
        c.Pump(Task.Delay(300));
        c.Check("archivist settings: Test asks the source and says how it answered",
            posts.Contains("/api/sources/test") && Descendants<System.Windows.Controls.TextBlock>(page.SourcesPanel.Children[1]).Any(t => t.Text == "It answered: 3 results in 0.4 s."));
        ShotAt(page.SourcesCard, "46b-archivist-sources");

        var anime = Path.Combine(root, "Anime");
        page.CatName.Text = "anime"; page.CatDest.Text = anime;
        page.CatModeChips.Children.OfType<System.Windows.Controls.RadioButton>().Last().IsChecked = true;
        page.CatSaveBtn.RaiseEvent(Click());
        for (int i = 0; i < 20 && !cats.ContainsKey("anime"); i++) c.Pump(Task.Delay(50));
        c.Pump(Task.Delay(200)); page.Refresh();
        c.Check("archivist settings: a category is added with its folder and how its files are put away (shows: Show\\Season NN)",
            cats.TryGetValue("anime", out var an) && an == (anime, "tv") && page.CategoriesPanel.Children.Count == 2 && page.CatName.Text == "" && (string)page.CatSaveBtn.Content == "Add category");
        Descendants<System.Windows.Controls.Button>(page.CategoriesPanel.Children[0]).First(b => Btn(b) == "Change").RaiseEvent(Click());
        bool editing = page.CatName.Text == "anime" && page.CatName.IsReadOnly && page.CatDest.Text == anime && (string)page.CatSaveBtn.Content == "Save category";
        page.CatModeChips.Children.OfType<System.Windows.Controls.RadioButton>().First().IsChecked = true;
        page.CatSaveBtn.RaiseEvent(Click());
        for (int i = 0; i < 20 && cats["anime"].Mode != "flat"; i++) c.Pump(Task.Delay(50));
        c.Check("archivist settings: Change fills the form with that category (its name kept) and saves the change",
            editing && cats["anime"].Mode == "flat" && cats.Count == 2);
        page.CatName.Text = "x"; page.CatDest.Text = "relative\\folder";
        page.CatSaveBtn.RaiseEvent(Click());
        c.Check("archivist settings: a folder that isn't a full path is refused before asking Archivist",
            page.CategoriesError.Visibility == Visibility.Visible && !cats.ContainsKey("x"));
        page.CatName.Text = page.CatDest.Text = "";
        page.CategoriesError.Visibility = Visibility.Collapsed;
        ShotAt(page.CategoriesCard, "46c-archivist-categories");
        page.Scroller.ScrollToTop();

        // The download list: downloading, then what finished in the last 3 days (newest first), older ones folded into
        // "Finished earlier": hidden, not forgotten, so a duplicate still shows every copy, each with its own Delete.
        var listNow = m.RefreshAsync(all: true); c.Pump(listNow); page.Refresh(); c.Pump(Task.Delay(100));
        // the name line is built from runs (name, then its quality in grey), which leaves TextBlock.Text empty
        static string Head(UIElement row) => Descendants<System.Windows.Controls.TextBlock>(row).First() is var t && t.Inlines.Count > 0
            ? string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) : "";
        static string Meta(UIElement row) => string.Join(" | ", Descendants<System.Windows.Controls.TextBlock>(row).Skip(1).Select(t => t.Text));
        var recentRows = page.FinishedPanel.Children.Cast<UIElement>().ToList();
        string? KeepPicked() => page.KeepChips.Children.OfType<System.Windows.Controls.RadioButton>().SingleOrDefault(x => x.IsChecked == true)?.Content as string;
        c.Check("archivist list: downloading first, then what finished in the last 3 days, newest first (one waiting for its proper name stays in sight); older ones fold into one line: "
                + string.Join(" | ", recentRows.Select(Head)),
            page.DownloadsPanel.Children.Count == 1 && page.FinishedTitle.Text == "FINISHED IN THE LAST 3 DAYS" && recentRows.Count == 3
            && Head(recentRows[0]).StartsWith("Night Show S01E05") && Head(recentRows[1]).StartsWith("The Long Road (2004)") && Head(recentRows[2]).StartsWith("Release.Name")
            && Meta(recentRows[0]).Contains("in your library · finished " + (DateTime.Now.AddDays(-0.2).Date == DateTime.Today ? "today" : "yesterday")) && Meta(recentRows[2]).Contains("until its proper name arrives")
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

        var quiet = m.RefreshAsync(all: true); c.Pump(quiet);
        var status = c.Hb(new[] { "archivist", "status" });
        var vpn = c.Hb(new[] { "archivist", "vpn" });
        c.Check("archivist: hb archivist status and vpn say how it's doing, the VPN as Archivist sees it: " + status.Text.Split('\n')[0] + " / " + vpn.Text.Split('\n')[0],
            status.Code == 0 && status.Text.Contains("0 downloading") && status.Text.Contains("VPN: on, connected to Amsterdam; downloads go through it")
            && vpn.Code == 0 && vpn.Text.Contains("HashBoard's VPN: Windscribe") && vpn.Text.Contains("Downloads through the VPN: yes (the downloader is tied to 10.112.4.9)")
            && vpn.Text.Contains("socks5h://127.0.0.1:9119") && vpn.Text.Contains("HashBoard's VPN page"));
        c.Check("archivist: nothing asks Archivist for what it no longer has (connect, disconnect, the route check, the firewall, locations, VPN settings other than downloads)"
                + (retired.Count > 0 ? ": " + string.Join(", ", retired) : ""),
            retired.Count == 0);
        m.Client.Fake = null;
    }
}
