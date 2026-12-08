using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using HashBoard.Kit;

namespace HashBoard.Archivist;

/// <summary>One line on the VPN card. Warn: something needs a look (shown in the warning colour).</summary>
public sealed record CardLine(string Text, bool Warn = false);

/// <summary>What the VPN card says. Dot and Border are colour names (Accent, Warn, Danger, Muted, Border).</summary>
public sealed record VpnView(string Title, string Dot, string Border, IReadOnlyList<CardLine> Lines);

/// <summary>
/// Archivist in HashBoard: how it's doing, the VPN as Archivist sees it, and its settings (whether downloads go through
/// the VPN, search sources, categories). The VPN itself is HashBoard's: its VPN page. Archivist's own page on the phone
/// is a dashboard without settings.
/// </summary>
public partial class ArchivistPage : UserControl, IModulePage
{
    readonly ArchivistModule _m;
    string _sig = "", _setSig = "", _srcSig = "", _catSig = "", _listSig = "";
    bool _showEarlier;
    /// <summary>Duplicate groups opened on the page, by key: their copies, or null while Archivist is asked.</summary>
    readonly Dictionary<string, List<DupeRow>?> _dupes = new();
    string _newKind = "torznab", _catMode = "flat";
    string? _editing;          // the category being changed; null while adding a new one

    public ArchivistPage(ArchivistModule module)
    {
        _m = module;
        InitializeComponent();
        // the same Open buttons as the Services page has; they open Archivist's page (on the tailnet when it is served there)
        OpenHost.Content = KitUi.OpenButtons(() => _m.Service?.Name, () => _m.PageUrl);
        _m.Changed += () => Dispatcher.InvokeAsync(Refresh);
        IsVisibleChanged += async (_, _) =>
        {
            if (!IsVisible) return;
            _sig = _setSig = _srcSig = _catSig = _listSig = "";
            await _m.RefreshAsync(all: true);
        };
        KitUi.FillChips(NewSrcKindChips, new (string, object?)[] { ("Torznab", "torznab"), ("Torrent RSS feed", "rss") }, _newKind, k => _newKind = (string)k!);
        FillModeChips();
    }

    void FillModeChips() => KitUi.FillChips(CatModeChips, new (string, object?)[]
        { ("As it is", "flat"), ("Films: Title (Year)", "movie"), ("Shows: Show\\Season NN", "tv") }, _catMode, md => _catMode = (string)md!);

    public void Refresh()
    {
        RefreshSettings();
        RefreshSources();
        RefreshCategories();
        RefreshList();

        var st = _m.Status;
        var v = _m.Vpn;
        var sig = $"{st}|{v?.Sig()}";
        if (sig == _sig) return;
        _sig = sig;

        StatusText.Text = st == null
            ? (_m.Service == null ? "HashBoard doesn't run Archivist: Archivist setup explains." : "Archivist isn't answering" + (_m.Service is { Up: false } ? ": its service is stopped (Services page)." : " right now."))
            : $"Archivist {st.Version} · {st.Active} downloading, {st.Queued} queued, {st.Done} done" + (st.Failed > 0 ? $", {st.Failed} failed" : "") + (st.Held > 0 ? $", {st.Held} waiting for the VPN" : "")
              + " · on your phone at " + _m.PageUrl;
        SetupBtn.Style = KitUi.Style(_m.SetupGuides().First() is { CheckedAt.Ticks: > 0 } g && g.NeedsAttention ? "BtnPrimary" : "BtnBase");

        // VPN: what Archivist says of HashBoard's VPN, and what it holds for it
        var card = VpnCardView(v);
        VpnDot.Fill = KitUi.Res(card.Dot);
        VpnCard.BorderBrush = KitUi.Res(card.Border);
        VpnTitle.Text = card.Title;
        VpnLines.Children.Clear();
        foreach (var line in card.Lines)
            VpnLines.Children.Add(line.Warn
                ? new TextBlock { Text = line.Text, Foreground = KitUi.Res("Warn"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) }
                : KitUi.Muted(line.Text, 3));
    }

    // ------------------------------------------------------------------ the VPN card

    /// <summary>
    /// What the VPN card says: whether the VPN is on and where (HashBoard's, as Archivist passes it on), whether
    /// downloads go through it, and how many Archivist holds for it, and why.
    /// </summary>
    public static VpnView VpnCardView(VpnState? v)
    {
        if (v == null) return new("Not known: Archivist isn't answering", "Muted", "Border", Array.Empty<CardLine>());
        var lines = new List<CardLine>();
        bool none = v.Provider == "none";
        bool drives = v.HashBoard == true && v.Provider == "windscribe";     // HashBoard switches Windscribe on and off; another VPN is its own app's
        int held = v.Held.Count;
        string where = v.Location.Length > 0 ? v.Location : v.ChosenLocation;
        bool resting = drives && !v.Connected && !v.Connecting && v.Automatic && v.Problem.Length == 0 && held == 0;
        string title, dot;
        if (v.HashBoard == null) { title = "This Archivist doesn't use HashBoard's VPN"; dot = "Warn"; }
        else if (v.HashBoard == false) { title = "Archivist can't reach HashBoard's VPN"; dot = "Danger"; }
        else if (none) { title = "No VPN is chosen on HashBoard's VPN page"; dot = v.DownloadsThroughVpn ? "Warn" : "Muted"; }
        else if (v.Connected) { title = "On" + (v.Location.Length > 0 ? $", connected to {v.Location}" : ""); dot = "Accent"; }
        else if (v.Connecting) { title = "Connecting" + (where.Length > 0 ? $" to {where}" : "") + "..."; dot = "Warn"; }
        else if (resting) { title = "Off until something needs it"; dot = "Muted"; }
        else { title = "Off"; dot = held > 0 || v.Problem.Length > 0 ? "Warn" : "Muted"; }

        if (v.HashBoard == null)
            lines.Add(new("It needs Archivist 2.0 or later. Until it's updated, it uses its own VPN settings, which HashBoard no longer shows.", true));
        if (held > 0)
            lines.Add(new($"{held} download{(held == 1 ? " is" : "s are")} waiting for the VPN. " + (v.Problem.Length > 0 ? v.Problem
                : drives && v.Automatic ? "HashBoard is switching it on for them." : "They start once it's on."), true));
        else if (v.Problem.Length > 0) lines.Add(new(v.Problem, true));
        lines.Add(new(!v.DownloadsThroughVpn ? "Downloads use your home connection: \"Downloads go through the VPN\" is off, under VPN settings below."
            : v.Connected ? "Downloads go through it" + (v.BoundTo != null ? $": the downloader is tied to the VPN ({v.BoundTo})." : ".")
            : "Downloads go through the VPN: while it's off they wait, and never use your home connection."));
        // On and off: HashBoard's own words while it's automatic ("On while programs are using it."), unless the title says it already
        if (drives && !v.Automatic)
            lines.Add(new(v.Connected ? "Automatic is off, so it stays on until you disconnect it." : "Automatic is off: it's on only when you connect it."));
        else if (drives && v.Note.Length > 0 && !title.Equals(v.Note.TrimEnd('.'), StringComparison.OrdinalIgnoreCase)) lines.Add(new(v.Note));
        if (v.DataLimit.Length > 0) lines.Add(new($"Used {v.DataUsed} of {v.DataLimit} this month" + (v.DataLeft.Length > 0 ? $" ({v.DataLeft} left)." : ".")));
        string border = dot is "Warn" or "Danger" ? "Warn" : v.Connected && v.HashBoard == true ? "Accent" : "Border";
        return new(title, dot, border, lines);
    }

    void VpnPage_Click(object sender, RoutedEventArgs e) => Board.Host.ShowPage("vpn");

    // ------------------------------------------------------------------ the download list

    /// <summary>"today 14:05", "yesterday 09:12", "Tuesday 18:40", "12 Nov", "3 Mar 2025".</summary>
    public static string When(DateTime at, DateTime now)
    {
        int days = (now.Date - at.Date).Days;
        return days <= 0 ? $"today {at:HH:mm}" : days == 1 ? $"yesterday {at:HH:mm}" : days < 7 ? $"{at:dddd HH:mm}"
            : at.Year == now.Year ? $"{at:d MMM}" : $"{at:d MMM yyyy}";
    }

    public static string KeepText(int days) => days == 0 ? "Always" : days == 1 ? "1 day" : $"{days} days";

    /// <summary>
    /// What's downloading, then what finished in the last few days (newest first), then a folded "Finished earlier".
    /// Folded ones are hidden, never forgotten: a duplicate still shows every copy, each with its own Delete.
    /// </summary>
    void RefreshList()
    {
        var st = _m.Status;
        var sig = $"{st == null}|{st?.Held}|{st?.ListSig}|{_showEarlier}|" + string.Join(",", _dupes.Select(d => d.Key + ":" + string.Join("/", d.Value?.Select(c => c.Gid) ?? new[] { "..." })));
        if (sig == _listSig) return;
        _listSig = sig;

        DownloadsPanel.Children.Clear();
        if (st == null || st.Downloading.Count == 0) DownloadsPanel.Children.Add(KitUi.Muted(st == null ? "" : "Nothing downloading." + (st.Held > 0 ? $" {st.Held} waiting for the VPN." : ""), 8));
        foreach (var d in st?.Downloading ?? Array.Empty<Download>())
        {
            var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
            box.Children.Add(new TextBlock { Text = d.Name, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var bar = KitUi.Bar(d.Progress, height: 5); bar.Margin = new Thickness(0, 6, 0, 0); box.Children.Add(bar);
            box.Children.Add(KitUi.Muted($"{d.Progress * 100:0}%" + (d.Size > 0 ? $" of {KitUi.Size(d.Size)}" : "") + (d.Speed > 0 ? $" · {KitUi.Size(d.Speed)}/s" : "")
                + (d.EtaSeconds is int e ? " · " + KitUi.Left(TimeSpan.FromSeconds(e)) : "") + (d.State.Length > 0 && d.State != "active" ? $" · {d.State}" : ""), 3));
            DownloadsPanel.Children.Add(box);
        }

        var finished = st?.Finished ?? Array.Empty<FinishedRow>();
        var recent = finished.Where(f => f.Recent).ToList();
        var earlier = finished.Where(f => !f.Recent).ToList();
        int days = st?.FinishedDays ?? 3;
        FinishedTitle.Visibility = st == null ? Visibility.Collapsed : Visibility.Visible;
        FinishedTitle.Text = days > 0 ? $"FINISHED IN THE LAST {(days == 1 ? "DAY" : days + " DAYS")}" : "FINISHED";
        FinishedPanel.Children.Clear();
        if (st != null && recent.Count == 0) FinishedPanel.Children.Add(KitUi.Muted(earlier.Count > 0 ? "Nothing lately." : "Nothing yet.", 6));
        foreach (var f in recent) FinishedPanel.Children.Add(FinishedRowUi(f));

        EarlierBtn.Visibility = earlier.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EarlierBtn.Content = $"{(_showEarlier ? "▾" : "▸")}  Finished earlier ({earlier.Count})";
        EarlierPanel.Children.Clear();
        EarlierPanel.Visibility = _showEarlier && earlier.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_showEarlier) foreach (var f in earlier) EarlierPanel.Children.Add(FinishedRowUi(f));

        var choices = new[] { 1, 3, 7, 0 };
        var items = choices.Select(n => (KeepText(n), (object?)n)).ToList();
        if (st != null && !choices.Contains(days)) items.Insert(items.Count - 1, (KeepText(days), days));
        KeepChips.IsEnabled = st != null;
        KitUi.FillChips(KeepChips, items, st == null ? null : days, n => _ = SaveKeepAsync((int)n!));
    }

    UIElement FinishedRowUi(FinishedRow f)
    {
        var box = new StackPanel { Margin = new Thickness(0, 10, 0, 0) };
        var head = new DockPanel();
        if (f.Dupe && f.DupeKey.Length > 0)
        {
            var b = KitUi.Ghost(_dupes.ContainsKey(f.DupeKey) ? "Hide the copies" : "Duplicate: see the copies", async (_, _) => await ToggleDupesAsync(f.DupeKey),
                tip: "Every copy of this in Archivist's list, best quality first, each with its own Delete");
            b.Foreground = KitUi.Res("Warn");
            b.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(b, Dock.Right);
            head.Children.Add(b);
        }
        var name = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        name.Inlines.Add(new System.Windows.Documents.Run(f.Name));
        if (f.Pill.Length > 0) name.Inlines.Add(new System.Windows.Documents.Run("   " + f.Pill) { Foreground = KitUi.Res("Muted"), FontWeight = FontWeights.Normal });
        head.Children.Add(name);
        box.Children.Add(head);
        box.Children.Add(KitUi.Muted((f.Category.Length > 0 ? f.Category + " · " : "") + "in your library"
            + (f.At is DateTime at ? " · finished " + When(at, DateTime.Now) : "")
            + (f.Renaming ? " · under its release name until its proper name arrives" : ""), 2));
        if (_dupes.TryGetValue(f.DupeKey, out var copies)) box.Children.Add(CopiesUi(copies));
        return box;
    }

    UIElement CopiesUi(List<DupeRow>? copies)
    {
        var panel = new StackPanel { Margin = new Thickness(18, 4, 0, 2) };
        if (copies == null) { panel.Children.Add(KitUi.Muted("Asking Archivist...", 4)); return panel; }
        foreach (var d in copies)
        {
            var row = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var del = KitUi.Ghost(d.Path != null || d.State != "moved" ? "Delete this one" : "Take it off the list", async (b, _) => await ConfirmDeleteAsync(d, (Button)b));
            del.Foreground = KitUi.Res("Danger");
            del.VerticalAlignment = VerticalAlignment.Top;
            DockPanel.SetDock(del, Dock.Right);
            row.Children.Add(del);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = d.Name + (d.Pill.Length > 0 ? "   " + d.Pill : ""), TextWrapping = TextWrapping.Wrap });
            text.Children.Add(KitUi.Muted((d.Size > 0 ? KitUi.Size(d.Size) : "size not known") + " · "
                + (d.Path ?? (d.State == "moved" ? "its folder isn't found" : "still downloading")), 1));
            row.Children.Add(text);
            panel.Children.Add(row);
        }
        return panel;
    }

    async Task ToggleDupesAsync(string key)
    {
        if (_dupes.Remove(key)) { RefreshList(); return; }
        _dupes[key] = null;
        RefreshList();
        await LoadDupesAsync(key);
    }

    async Task LoadDupesAsync(string key)
    {
        var json = await _m.Client.GetAsync("/api/dupes?key=" + Uri.EscapeDataString(key));
        if (!_dupes.ContainsKey(key)) return;                       // closed while it was asked
        var copies = json != null ? ArchivistApi.ParseDupes(json) : new();
        if (copies.Count <= 1) _dupes.Remove(key);                  // one copy left: not a duplicate any more
        else _dupes[key] = copies;
        RefreshList();
    }

    async Task ConfirmDeleteAsync(DupeRow d, Button b)
    {
        var what = d.Name + (d.Pill.Length > 0 ? "   " + d.Pill : "");
        var question = d.Path != null ? $"Delete this copy and free the space? It can't be undone.\n\n{what}\n{(d.Size > 0 ? KitUi.Size(d.Size) : "size not known")}\n{d.Path}"
            : d.State == "moved" ? $"Take this copy off Archivist's list?\n\n{what}\n\nIts folder wasn't found, so nothing is deleted."
            : $"Stop this download and delete what it has so far?\n\n{what}";
        if (!KitUi.Confirm(question)) return;
        b.IsEnabled = false;
        if (!await DeleteCopyAsync(d)) b.IsEnabled = true;
    }

    /// <summary>The duplicate groups open on the page (for the screen check).</summary>
    internal IReadOnlyDictionary<string, List<DupeRow>?> OpenCopies => _dupes;

    /// <summary>
    /// Deletes one copy, after the question (Archivist only deletes a folder sitting directly in a category's folder).
    /// The screen check calls it without the question. True when it's done.
    /// </summary>
    internal async Task<bool> DeleteCopyAsync(DupeRow d)
    {
        ListError.Visibility = ListNote.Visibility = Visibility.Collapsed;
        var err = await _m.PostAsync("/api/delfile", new { gid = d.Gid, path = d.Path ?? "" }, "deleting a copy");
        if (err != null) { ListError.Text = err; ListError.Visibility = Visibility.Visible; return false; }
        ListNote.Text = d.Path != null ? $"Deleted {d.Path}" : $"Taken off the list: {d.Name}";
        ListNote.Visibility = Visibility.Visible;
        foreach (var key in _dupes.Keys.ToList()) await LoadDupesAsync(key);
        RefreshList();
        return true;
    }

    async Task SaveKeepAsync(int days)
    {
        ListError.Visibility = ListNote.Visibility = Visibility.Collapsed;
        var err = await _m.PostAsync("/api/downloads/settings", new { finished_days = days }, "saving how long finished downloads stay");
        if (err != null) { ListError.Text = err; ListError.Visibility = Visibility.Visible; _listSig = ""; RefreshList(); return; }
        ListNote.Text = "Saved. " + (days == 0 ? "Finished downloads stay in the list."
            : $"Finished downloads stay in the list for {(days == 1 ? "a day" : days + " days")}, then fold into \"Finished earlier\".");
        ListNote.Visibility = Visibility.Visible;
    }

    void Earlier_Click(object sender, RoutedEventArgs e)
    {
        _showEarlier = !_showEarlier;
        RefreshList();
    }

    // ------------------------------------------------------------------ VPN settings: Archivist's one, downloads through the VPN

    void RefreshSettings()
    {
        var v = _m.Vpn;
        var sig = $"{v == null}|{v?.DownloadsThroughVpn}";
        if (sig == _setSig) return;
        _setSig = sig;
        DownloadsSwitch.IsEnabled = v != null;
        DownloadsSwitch.IsChecked = v?.DownloadsThroughVpn == true;
    }

    async void DownloadsSwitch_Click(object sender, RoutedEventArgs e)
    {
        bool on = DownloadsSwitch.IsChecked == true;
        if (!on && !KitUi.Confirm("Let downloads use your home connection?\n\nWhile the VPN is off, Archivist would download over your own connection instead of waiting for it."))
        { DownloadsSwitch.IsChecked = true; return; }
        await SaveDownloadsAsync(on);
    }

    /// <summary>
    /// Saves whether downloads go through the VPN (after the question, when it's switched off; the screen check calls it
    /// without the question). True when Archivist took it.
    /// </summary>
    internal async Task<bool> SaveDownloadsAsync(bool on)
    {
        SettingsError.Visibility = SettingsNote.Visibility = Visibility.Collapsed;
        var err = await _m.PostAsync("/api/vpn/settings", new { downloads = on }, "saving whether downloads go through the VPN");
        _setSig = ""; RefreshSettings();          // the switch shows what Archivist has, whatever happened
        if (err != null) { SettingsError.Text = err; SettingsError.Visibility = Visibility.Visible; return false; }
        SettingsNote.Text = "Saved. " + (on ? "Downloads wait for the VPN while it's off." : "Downloads use your home connection while the VPN is off.");
        SettingsNote.Visibility = Visibility.Visible;
        return true;
    }

    // ------------------------------------------------------------------ search sources

    static string KindText(string kind) => kind switch { "archive" => "built in", "torznab" => "Torznab", "rss" => "torrent RSS", _ => kind };

    void RefreshSources()
    {
        var sig = string.Join(";", _m.Sources);
        if (sig == _srcSig) return;
        _srcSig = sig;
        SourcesPanel.Children.Clear();
        foreach (var s in _m.Sources) SourcesPanel.Children.Add(SourceRowUi(s));
    }

    UIElement SourceRowUi(SourceRow s)
    {
        var box = new StackPanel { Margin = new Thickness(0, 14, 0, 0) };
        var head = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal };
        DockPanel.SetDock(btns, Dock.Right);
        var result = KitUi.Muted("", 4);
        result.Visibility = Visibility.Collapsed;
        btns.Children.Add(KitUi.Button("Test", async (b, _) =>
        {
            ((Button)b).IsEnabled = false;
            result.Text = "Asking it..."; result.Visibility = Visibility.Visible;
            result.Text = await TestSourceAsync(s.Id);
            ((Button)b).IsEnabled = true;
        }, tip: "Asks this source for a few results"));
        if (!s.Builtin)
        {
            var rm = KitUi.Ghost("Remove", async (_, _) =>
            {
                if (!KitUi.Confirm($"Remove the search source \"{s.Name}\"?\n\nIts saved key goes with it.")) return;
                await SourceAsync(new { action = "remove", id = s.Id });
            });
            rm.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(rm);
        }
        head.Children.Add(btns);
        head.Children.Add(new TextBlock { Text = $"{s.Name}  ·  {KindText(s.Kind)}", FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap });
        box.Children.Add(head);
        if (s.Url.Length > 0 || s.HasKey) box.Children.Add(KitUi.Muted(s.Url + (s.HasKey ? $"{(s.Url.Length > 0 ? " · " : "")}key ending {s.KeyHint}" : ""), 2));
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var on = new CheckBox { Style = KitUi.Style("Switch"), Content = "On", IsChecked = s.Enabled };
        on.Click += async (_, _) => await SourceAsync(new { action = "update", id = s.Id, enabled = on.IsChecked == true });
        var vpn = new CheckBox { Style = KitUi.Style("Switch"), Content = "Through the VPN", IsChecked = s.Vpn, Margin = new Thickness(24, 0, 0, 0) };
        vpn.Click += async (_, _) => await SourceAsync(new { action = "update", id = s.Id, vpn = vpn.IsChecked == true });
        row.Children.Add(on);
        row.Children.Add(vpn);
        box.Children.Add(row);
        box.Children.Add(result);
        return box;
    }

    async Task<bool> SourceAsync(object body)
    {
        SourcesError.Visibility = Visibility.Collapsed;
        var err = await _m.PostAsync("/api/sources", body, "changing the search sources");
        _srcSig = ""; RefreshSources();
        if (err == null) return true;
        SourcesError.Text = err; SourcesError.Visibility = Visibility.Visible;
        return false;
    }

    async Task<string> TestSourceAsync(string id)
    {
        var json = await _m.Client.PostAsync("/api/sources/test", new { id, q = "" });
        if (json == null) return "Archivist didn't answer.";
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                long n = r.TryGetProperty("count", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetInt64() : 0;
                double ms = r.TryGetProperty("ms", out var t) && t.ValueKind == JsonValueKind.Number ? t.GetDouble() : 0;
                return $"It answered: {n} result{(n == 1 ? "" : "s")} in {ms / 1000:0.0} s.";
            }
            return "It didn't answer properly: " + (r.TryGetProperty("error", out var e) ? e.GetString() : "no reason given");
        }
        catch (JsonException) { return "Archivist's answer couldn't be read."; }
    }

    void AddSourceToggle_Click(object sender, RoutedEventArgs e)
    {
        bool show = NewSourcePanel.Visibility != Visibility.Visible;
        NewSourcePanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        AddSourceBtn.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        SourcesError.Visibility = Visibility.Collapsed;
        if (!show) { NewSrcName.Text = NewSrcUrl.Text = ""; NewSrcKey.Clear(); }
    }

    async void AddSource_Click(object sender, RoutedEventArgs e)
    {
        if (NewSrcUrl.Text.Trim().Length == 0) { SourcesError.Text = "Give its address (https://...)."; SourcesError.Visibility = Visibility.Visible; return; }
        if (await SourceAsync(new { action = "add", name = NewSrcName.Text.Trim(), kind = _newKind, url = NewSrcUrl.Text.Trim(), key = NewSrcKey.Password, vpn = NewSrcVpn.IsChecked == true }))
            AddSourceToggle_Click(sender, e);
    }

    // ------------------------------------------------------------------ categories

    public static string ModeText(string mode) => mode switch { "movie" => "films: Title (Year)", "tv" => "shows: Show\\Season NN", _ => "as it is" };

    void RefreshCategories()
    {
        var sig = string.Join(";", _m.Categories) + "|" + (_m.Vpn != null);
        if (sig == _catSig) return;
        _catSig = sig;
        CategoriesPanel.Children.Clear();
        if (_m.Categories.Count == 0 && _m.Vpn != null) CategoriesPanel.Children.Add(KitUi.Muted("None yet. Add one below; Archivist's phone page offers them when you add a download.", 10));
        foreach (var c in _m.Categories)
        {
            var row = new DockPanel { Margin = new Thickness(0, 12, 0, 0) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            DockPanel.SetDock(btns, Dock.Right);
            btns.Children.Add(KitUi.Ghost("Change", (_, _) => EditCategory(c)));
            var rm = KitUi.Ghost("Remove", async (_, _) =>
            {
                if (!KitUi.Confirm($"Remove the category \"{c.Name}\"?\n\nIts folder and what's in it stay as they are; new downloads just can't be filed under it.")) return;
                await CategoryAsync(new { action = "remove", name = c.Name });
            });
            rm.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(rm);
            row.Children.Add(btns);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold });
            text.Children.Add(KitUi.Muted($"{c.Dest} · {ModeText(c.Mode)}", 2));
            row.Children.Add(text);
            CategoriesPanel.Children.Add(row);
        }
    }

    void EditCategory(CategoryRow c)
    {
        _editing = c.Name;
        CatName.Text = c.Name; CatName.IsReadOnly = true;
        CatDest.Text = c.Dest;
        _catMode = c.Mode; FillModeChips();
        CatFormTitle.Text = $"CHANGE \"{c.Name}\"";
        CatSaveBtn.Content = "Save category";
        CatCancelBtn.Visibility = Visibility.Visible;
        CategoriesError.Visibility = Visibility.Collapsed;
        CatDest.Focus();
    }

    void ResetCategoryForm()
    {
        _editing = null;
        CatName.Text = CatDest.Text = ""; CatName.IsReadOnly = false;
        _catMode = "flat"; FillModeChips();
        CatFormTitle.Text = "ADD A CATEGORY";
        CatSaveBtn.Content = "Add category";
        CatCancelBtn.Visibility = Visibility.Collapsed;
    }

    void CatCancel_Click(object sender, RoutedEventArgs e) { ResetCategoryForm(); CategoriesError.Visibility = Visibility.Collapsed; }

    void CatBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (Board.Host.ScreenCheck) return;
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where this category's finished downloads go" };
        if (Directory.Exists(CatDest.Text)) dlg.InitialDirectory = CatDest.Text;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) CatDest.Text = dlg.FolderName;
    }

    async void CatSave_Click(object sender, RoutedEventArgs e)
    {
        string name = CatName.Text.Trim(), dest = CatDest.Text.Trim();
        string? why = name.Length == 0 ? "Give the category a name (e.g. anime)."
            : dest.Length == 0 || !System.IO.Path.IsPathFullyQualified(dest) ? "Choose its folder (a full path, e.g. F:\\Media\\Anime)." : null;
        if (why != null) { CategoriesError.Text = why; CategoriesError.Visibility = Visibility.Visible; return; }
        if (_editing == null && _m.Categories.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            && !KitUi.Confirm($"There's already a category called \"{name}\". Change it to this folder?")) return;
        if (await CategoryAsync(new { action = "save", name, dest, mode = _catMode })) ResetCategoryForm();
    }

    async Task<bool> CategoryAsync(object body)
    {
        CategoriesError.Visibility = Visibility.Collapsed;
        var err = await _m.PostAsync("/api/categories", body, "changing the categories");
        _catSig = ""; RefreshCategories();
        if (err == null) return true;
        CategoriesError.Text = err; CategoriesError.Visibility = Visibility.Visible;
        return false;
    }

    void Setup_Click(object sender, RoutedEventArgs e) => Board.Host.OpenSetup("archivist");
}
