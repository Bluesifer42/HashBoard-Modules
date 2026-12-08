using System.IO;
using System.Windows;
using System.Windows.Controls;
using HashBoard.Kit;

namespace HashBoard.Recorder;

/// <summary>
/// The Recorder: what's recording (or what Record will record), with Record, Stop and Mark; the settings; and the
/// recordings, each with Play, its folder, a clip cut between two times, and Delete.
/// </summary>
public partial class RecorderPage : UserControl, IModulePage
{
    readonly RecorderModule _m;
    string _recSig = "", _listSig = "", _setSig = "", _planSig = "";
    List<WindowInfo> _windows = new();
    /// <summary>Recordings whose clip form is open: the From and To boxes.</summary>
    readonly Dictionary<string, (string From, string To)> _clipForms = new();
    readonly Dictionary<string, string> _clipNotes = new();

    public RecorderPage(RecorderModule module)
    {
        _m = module;
        InitializeComponent();
        _m.Changed += () => Dispatcher.InvokeAsync(Refresh);
        IsVisibleChanged += (_, _) => { if (IsVisible) { _recSig = _listSig = _setSig = _planSig = ""; Refresh(); } };
        FillTargetChips();
    }

    RecorderSettings Cfg => _m.Settings;

    public void Refresh()
    {
        if (_m.Recorder == null) return;
        var screens = string.Join(";", _m.ScreensNow().Select(s => s.Device + s.Bounds));
        if (screens != _chipsSig) { _chipsSig = screens; FillTargetChips(); _planSig = ""; }
        RefreshRecording();
        RefreshSettings();
        RefreshPlan();
        RefreshList();
    }

    string _chipsSig = "";

    // ------------------------------------------------------------------ the recording card

    void RefreshRecording()
    {
        var j = _m.Recorder.Current;
        var sig = j == null ? "idle" : $"{j.Id}|{j.State}|{(int)j.Seconds}|{j.Bytes}|{j.Marks.Count}";
        if (sig == _recSig) return;
        _recSig = sig;
        bool recording = j != null;
        RecordBtn.Visibility = recording ? Visibility.Collapsed : Visibility.Visible;
        StopBtn.Visibility = MarkBtn.Visibility = recording ? Visibility.Visible : Visibility.Collapsed;
        StopBtn.IsEnabled = MarkBtn.IsEnabled = j?.State == RecState.Recording;
        TargetChips.IsEnabled = RegionRow.IsEnabled = WindowRow.IsEnabled = !recording;
        RecDot.Fill = KitUi.Res(j == null ? "Muted" : j.State == RecState.Finishing ? "Warn" : "Danger");
        RecordCard.BorderBrush = KitUi.Res(recording ? "Danger" : "Border");
        if (j == null)
        {
            RecTitle.Text = "Not recording";
            RecDetail.Text = $"Record takes {RecorderModule.TargetWords(Cfg.Target)}" + (Cfg.Hotkeys ? $"; {Cfg.RecordHotkey} starts and stops from any app, {Cfg.MarkHotkey} drops a mark." : ".");
            MarksPanel.Children.Clear();
            return;
        }
        RecTitle.Text = j.State == RecState.Finishing ? $"Finishing {j.Short}..." : $"Recording {j.Short} · {CapturePlan.Clock(j.Length)}";
        RecDetail.Text = $"{j.What} · {j.Width}x{j.Height}, {j.FrameRate} fps, {j.Encoder} · {KitUi.Size(j.Bytes)} · stops by itself at {CapturePlan.Clock(TimeSpan.FromSeconds(j.MaxSeconds))}"
            + (j.Caller.Length > 0 && j.Caller != "page" ? $" · started by {j.Caller}" : "") + $"\n{j.File}";
        MarksPanel.Children.Clear();
        foreach (var (m, i) in j.Marks.Select((m, i) => (m, i)))
            MarksPanel.Children.Add(KitUi.Muted($"Mark {i + 1} at {CapturePlan.Clock(m.At)}" + (m.Label.Length > 0 ? $": {m.Label}" : ""), 2));
    }

    void FillTargetChips()
    {
        var items = new List<(string, object?)> { ("All screens", "all") };
        foreach (var s in _m.Recorder == null ? new List<ScreenInfo>() : _m.ScreensNow())
            items.Add(($"{s.Name} ({s.Bounds.Width}x{s.Bounds.Height}{(s.Primary ? ", main" : "")})", $"screen:{s.Number}"));
        items.Add(("A region", "region"));
        items.Add(("A window", "window"));
        var selected = items.Any(i => Equals(i.Item2, Cfg.Target)) ? Cfg.Target : items.Count > 1 ? (string)items[1].Item2! : "all";
        KitUi.FillChips(TargetChips, items, selected, t =>
        {
            Cfg.Target = (string)t!;
            Cfg.Save();
            if (Cfg.Target == "window") _windows = DesktopWindows.List();
            _planSig = ""; _recSig = "";
            Refresh();
        });
        if (Cfg.Target == "window" && _windows.Count == 0) _windows = DesktopWindows.List();
    }

    void RefreshPlan()
    {
        var sig = $"{Cfg.Target}|{Cfg.Region}|{Cfg.WindowTitle}|{Cfg.FrameRate}|{Cfg.Quality}|{Cfg.MaxMinutes}|{Cfg.ShowMouse}|{_windows.Count}|{_m.Recorder.Running}";
        if (sig == _planSig) return;
        _planSig = sig;
        RegionRow.Visibility = Cfg.Target == "region" ? Visibility.Visible : Visibility.Collapsed;
        WindowRow.Visibility = Cfg.Target == "window" ? Visibility.Visible : Visibility.Collapsed;
        RegionText.Text = PixelRect.TryParse(Cfg.Region, out var r) ? r.ToString() : "No region picked yet.";
        if (Cfg.Target == "window")
        {
            var items = _windows.Select(w => ($"{w.Title}" + (w.Program.Length > 0 ? $"  ·  {w.Program}" : ""), (object?)w.Title)).ToList();
            KitUi.FillChips(WindowChips, items, _windows.Any(w => w.Title == Cfg.WindowTitle) ? Cfg.WindowTitle : null, t => { Cfg.WindowTitle = (string)t!; Cfg.Save(); _planSig = ""; RefreshPlan(); });
            if (items.Count == 0) WindowChips.Children.Add(KitUi.Muted("No windows to record right now.", 2));
        }
        if (_m.Recorder.Running) { PlanText.Text = ""; return; }
        var (plan, why) = _m.PlanFor(Cfg.Target, Cfg.Region, Cfg.WindowTitle, null);
        PlanText.Text = plan == null ? why ?? "" : $"Record will take {plan.Target.Description} at {plan.FrameRate} fps with {plan.Encoder} ({plan.MethodText}), into {Cfg.RecordingsFolder}.";
    }

    void Record_Click(object sender, RoutedEventArgs e) => StartFromPage();

    /// <summary>Starts the recording the page is set to. Null, or why not (shown on the page too).</summary>
    internal string? StartFromPage()
    {
        RecordError.Visibility = Visibility.Collapsed;
        var why = _m.Start(Cfg.Target, Cfg.Region, Cfg.WindowTitle, null, "", "page");
        if (why != null) { RecordError.Text = why; RecordError.Visibility = Visibility.Visible; }
        _recSig = ""; Refresh();
        return why;
    }

    async void Stop_Click(object sender, RoutedEventArgs e) => await StopFromPageAsync();

    internal async Task<Recording?> StopFromPageAsync()
    {
        StopBtn.IsEnabled = false;
        var (job, why) = await _m.StopAsync();
        if (why != null) { RecordError.Text = why; RecordError.Visibility = Visibility.Visible; }
        _recSig = _listSig = ""; Refresh();
        return job;
    }

    void Mark_Click(object sender, RoutedEventArgs e)
    {
        if (_m.Recorder.Mark("") is string why) { RecordError.Text = why; RecordError.Visibility = Visibility.Visible; }
        _recSig = ""; Refresh();
    }

    void PickRegion_Click(object sender, RoutedEventArgs e)
    {
        if (Board.Host.ScreenCheck) return;
        var picked = RegionPicker.Pick(_m.ScreensNow());
        if (picked is not PixelRect r) return;
        Cfg.Region = r.Text;
        Cfg.Save();
        _planSig = ""; RefreshPlan();
    }

    void WindowsRefresh_Click(object sender, RoutedEventArgs e) { _windows = DesktopWindows.List(); _planSig = ""; RefreshPlan(); }

    // ------------------------------------------------------------------ settings

    void RefreshSettings()
    {
        var c = Cfg;
        var sig = $"{c.FrameRate}|{c.Quality}|{c.MaxMinutes}|{c.ShowMouse}|{c.LiftNightMode}|{c.Hotkeys}|{c.RecordHotkey}|{c.MarkHotkey}|{c.Folder}|{c.FfmpegPath}|{_m.Hotkeys.Problem}";
        if (sig == _setSig) return;
        _setSig = sig;
        KitUi.FillChips(FpsChips, RecorderSettings.FrameRates.Select(f => ($"{f} fps", (object?)f)), c.FrameRate, f => { c.FrameRate = (int)f!; SaveSettings(); });
        KitUi.FillChips(QualityChips, RecorderSettings.Qualities.Select(q => (q.Label, (object?)q.Key)), c.Quality, q => { c.Quality = (string)q!; SaveSettings(); });
        var maxes = RecorderSettings.MaxMinuteChoices.ToList();
        if (!maxes.Contains(c.MaxMinutes)) maxes.Add(c.MaxMinutes);
        KitUi.FillChips(MaxChips, maxes.OrderBy(m => m).Select(m => (m >= 60 ? (m % 60 == 0 ? $"{m / 60} h" : $"{m / 60} h {m % 60} min") : $"{m} min", (object?)m)), c.MaxMinutes, m => { c.MaxMinutes = (int)m!; SaveSettings(); });
        MouseSwitch.IsChecked = c.ShowMouse;
        NightSwitch.IsChecked = c.LiftNightMode;
        HotkeysSwitch.IsChecked = c.Hotkeys;
        HotkeyRow.IsEnabled = c.Hotkeys;
        if (!RecordKeyBox.IsKeyboardFocusWithin) RecordKeyBox.Text = c.RecordHotkey;
        if (!MarkKeyBox.IsKeyboardFocusWithin) MarkKeyBox.Text = c.MarkHotkey;
        HotkeyNote.Text = !c.Hotkeys ? "" : _m.Hotkeys.Problem ?? "Ctrl, Alt, Shift or Win with a letter, digit or F-key, or an F-key alone.";
        HotkeyNote.Foreground = KitUi.Res(_m.Hotkeys.Problem != null && c.Hotkeys ? "Warn" : "Muted");
        if (!FolderBox.IsKeyboardFocusWithin) FolderBox.Text = c.Folder.Length > 0 ? c.Folder : c.RecordingsFolder;
        if (!FfmpegBox.IsKeyboardFocusWithin) FfmpegBox.Text = c.FfmpegPath;
    }

    void SaveSettings()
    {
        Cfg.Save();
        _setSig = _planSig = _recSig = "";
        Refresh();
    }

    void Setting_Click(object sender, RoutedEventArgs e)
    {
        Cfg.ShowMouse = MouseSwitch.IsChecked == true;
        Cfg.LiftNightMode = NightSwitch.IsChecked == true;
        Cfg.Hotkeys = HotkeysSwitch.IsChecked == true;
        Cfg.Save();
        _m.ApplyHotkeys();
        _setSig = ""; Refresh();
    }

    void Hotkeys_Click(object sender, RoutedEventArgs e) => SetHotkeys(RecordKeyBox.Text, MarkKeyBox.Text);

    internal string? SetHotkeys(string record, string mark)
    {
        SettingsError.Visibility = SettingsNote.Visibility = Visibility.Collapsed;
        bool okR = Hotkey.TryParse(record, out var r), okK = Hotkey.TryParse(mark, out var k);
        string? why = !okR ? $"\"{record}\" can't be a hotkey." : !okK ? $"\"{mark}\" can't be a hotkey." : r == k ? "The two hotkeys have to differ." : null;
        if (why != null) { SettingsError.Text = why; SettingsError.Visibility = Visibility.Visible; return why; }
        Cfg.RecordHotkey = r.Text; Cfg.MarkHotkey = k.Text;
        Cfg.Save();
        _m.ApplyHotkeys();
        _setSig = ""; Refresh();
        if (_m.Hotkeys.Problem is string p) { SettingsError.Text = p; SettingsError.Visibility = Visibility.Visible; return p; }
        SettingsNote.Text = $"Saved: {r.Text} starts and stops, {k.Text} drops a mark."; SettingsNote.Visibility = Visibility.Visible;
        return null;
    }

    void Paths_Changed(object sender, RoutedEventArgs e)
    {
        SettingsError.Visibility = SettingsNote.Visibility = Visibility.Collapsed;
        var folder = FolderBox.Text.Trim();
        if (folder.Length > 0 && !Path.IsPathFullyQualified(folder)) { SettingsError.Text = "The folder needs a full path (e.g. D:\\Videos\\Recordings)."; SettingsError.Visibility = Visibility.Visible; return; }
        var ff = FfmpegBox.Text.Trim();
        if (ff.Length > 0 && !File.Exists(ff)) { SettingsError.Text = "There's no ffmpeg.exe at " + ff; SettingsError.Visibility = Visibility.Visible; return; }
        bool changed = folder != (Cfg.Folder.Length > 0 ? Cfg.Folder : Cfg.RecordingsFolder) || ff != Cfg.FfmpegPath;
        if (!changed) return;
        Cfg.Folder = folder == new RecorderSettings().RecordingsFolder ? "" : folder;
        Cfg.FfmpegPath = ff;
        Ffmpeg.Forget();
        SaveSettings();
    }

    void FolderBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (Board.Host.ScreenCheck) return;
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Where recordings go" };
        if (Directory.Exists(Cfg.RecordingsFolder)) dlg.InitialDirectory = Cfg.RecordingsFolder;
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) { FolderBox.Text = dlg.FolderName; Paths_Changed(sender, e); }
    }

    void FfmpegBrowse_Click(object sender, RoutedEventArgs e)
    {
        if (Board.Host.ScreenCheck) return;
        var dlg = new Microsoft.Win32.OpenFileDialog { Title = "ffmpeg.exe", Filter = "ffmpeg.exe|ffmpeg.exe" };
        if (dlg.ShowDialog(Window.GetWindow(this)) == true) { FfmpegBox.Text = dlg.FileName; Paths_Changed(sender, e); }
    }

    void Setup_Click(object sender, RoutedEventArgs e) => Board.Host.OpenSetup(RecorderInfo.Id);

    void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (Board.Host.ScreenCheck) return;
        try { Directory.CreateDirectory(Cfg.RecordingsFolder); } catch (Exception) { }
        KitUi.Open(Cfg.RecordingsFolder);
    }

    // ------------------------------------------------------------------ the recordings

    void RefreshList()
    {
        var jobs = _m.Recorder.Jobs.Where(j => j.State is RecState.Done or RecState.Failed).Reverse().ToList();
        var sig = string.Join(";", jobs.Select(j => $"{j.Id}|{j.State}|{j.Bytes}|{j.Clips.Count}")) + "|" + string.Join(",", _clipForms.Keys) + "|" + string.Join(",", _clipNotes.Select(n => n.Key + n.Value));
        if (sig == _listSig) return;
        _listSig = sig;
        RecordingsPanel.Children.Clear();
        if (jobs.Count == 0) { RecordingsPanel.Children.Add(KitUi.Muted("Nothing yet. Press Record, the hotkey, or hb record start.", 8)); return; }
        foreach (var j in jobs.Take(40)) RecordingsPanel.Children.Add(RowUi(j));
    }

    UIElement RowUi(Recording j)
    {
        var box = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        var head = new DockPanel();
        var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        DockPanel.SetDock(btns, Dock.Right);
        if (j.State == RecState.Done && j.Exists)
        {
            btns.Children.Add(KitUi.Button("Play", (_, _) => { if (!Board.Host.ScreenCheck) KitUi.Open(j.File); }));
            var folder = KitUi.Ghost("Its folder", (_, _) => { if (!Board.Host.ScreenCheck) ShowInFolder(j.File); });
            folder.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(folder);
            var clip = KitUi.Ghost(_clipForms.ContainsKey(j.Id) ? "Close" : "Cut a clip...", (_, _) => ToggleClipForm(j), tip: "A clip between two times of this recording, cut exactly (the marks are filled in)");
            clip.Margin = new Thickness(8, 0, 0, 0);
            btns.Children.Add(clip);
        }
        var del = KitUi.Ghost(j.Exists ? "Delete" : "Take off the list", (_, _) => ConfirmDelete(j));
        del.Foreground = KitUi.Res("Danger");
        del.Margin = new Thickness(8, 0, 0, 0);
        btns.Children.Add(del);
        head.Children.Add(btns);
        head.Children.Add(new TextBlock { Text = j.State == RecState.Done ? j.Name : $"{j.Started:ddd d MMM HH:mm}: didn't finish", FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(head);
        if (j.State == RecState.Done)
        {
            box.Children.Add(KitUi.Muted($"{When(j.Started, DateTime.Now)} · {CapturePlan.Clock(j.Length)} · {KitUi.Size(j.Bytes)} · {j.Width}x{j.Height} · {j.What}"
                + (j.Marks.Count > 0 ? " · marks: " + string.Join(", ", j.Marks.Select(m => CapturePlan.Clock(m.At) + (m.Label.Length > 0 ? $" {m.Label}" : ""))) : "")
                + (j.Exists ? "" : " · the file is gone"), 2));
            foreach (var c in j.Clips.Where(File.Exists)) box.Children.Add(KitUi.Muted("Clip: " + Path.GetFileName(c), 2));
            if (_clipForms.ContainsKey(j.Id)) box.Children.Add(ClipFormUi(j));
            if (_clipNotes.TryGetValue(j.Id, out var note)) box.Children.Add(KitUi.Muted(note, 4));
        }
        else
        {
            var err = KitUi.Muted(j.Error, 2);
            err.Foreground = KitUi.Res("Warn");
            box.Children.Add(err);
        }
        return box;
    }

    static void ShowInFolder(string file)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe") { ArgumentList = { "/select,", file }, UseShellExecute = false }); }
        catch (Exception) { KitUi.Open(Path.GetDirectoryName(file) ?? file); }
    }

    /// <summary>"today 14:05", "yesterday 09:12", "Tuesday 18:40", "12 Nov".</summary>
    public static string When(DateTime at, DateTime now)
    {
        int days = (now.Date - at.Date).Days;
        return days <= 0 ? $"today {at:HH:mm}" : days == 1 ? $"yesterday {at:HH:mm}" : days < 7 ? $"{at:dddd HH:mm}" : at.Year == now.Year ? $"{at:d MMM}" : $"{at:d MMM yyyy}";
    }

    void ToggleClipForm(Recording j)
    {
        if (_clipForms.Remove(j.Id)) { _clipNotes.Remove(j.Id); RefreshList(); return; }
        var from = j.Marks.Count > 0 ? CapturePlan.Clock(j.Marks[0].At) : "0:00";
        var to = j.Marks.Count > 1 ? CapturePlan.Clock(j.Marks[^1].At) : CapturePlan.Clock(j.Length);
        _clipForms[j.Id] = (from, to);
        _listSig = ""; RefreshList();
    }

    UIElement ClipFormUi(Recording j)
    {
        var (from, to) = _clipForms[j.Id];
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        var fromBox = new TextBox { Text = from, Width = 90 };
        var toBox = new TextBox { Text = to, Width = 90 };
        fromBox.TextChanged += (_, _) => _clipForms[j.Id] = (fromBox.Text, toBox.Text);
        toBox.TextChanged += (_, _) => _clipForms[j.Id] = (fromBox.Text, toBox.Text);
        row.Children.Add(new TextBlock { Text = "From", Style = KitUi.Style("Label"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
        row.Children.Add(fromBox);
        row.Children.Add(new TextBlock { Text = "to", Style = KitUi.Style("Label"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0) });
        row.Children.Add(toBox);
        if (j.Marks.Count > 0)
        {
            var marks = new WrapPanel { Margin = new Thickness(12, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            foreach (var m in j.Marks)
            {
                var b = KitUi.Ghost(CapturePlan.Clock(m.At) + (m.Label.Length > 0 ? " " + m.Label : ""), (_, _) =>
                {
                    // a mark fills From, then To (whichever comes next in order)
                    if (!CapturePlan.TryParseTime(fromBox.Text, out var f) || m.At <= f) fromBox.Text = CapturePlan.Clock(m.At); else toBox.Text = CapturePlan.Clock(m.At);
                }, tip: "Puts this mark into From (or To when it comes after From)");
                b.Margin = new Thickness(0, 0, 6, 0);
                marks.Children.Add(b);
            }
            row.Children.Add(marks);
        }
        var cut = KitUi.Primary("Cut the clip", async (b, _) =>
        {
            ((Button)b).IsEnabled = false;
            _clipNotes[j.Id] = "Cutting...";
            _listSig = ""; RefreshList();
            _clipNotes[j.Id] = await CutAsync(j, fromBox.Text, toBox.Text);
            _listSig = ""; RefreshList();
        });
        cut.Margin = new Thickness(12, 0, 0, 0);
        row.Children.Add(cut);
        return row;
    }

    /// <summary>Cuts a clip from the texts in the form. What happened, in words (the screen check calls it straight).</summary>
    internal async Task<string> CutAsync(Recording j, string fromText, string toText)
    {
        if (!CapturePlan.TryParseTime(fromText, out var from)) return $"\"{fromText}\" isn't a time (use 1:23 or 83).";
        if (!CapturePlan.TryParseTime(toText, out var to)) return $"\"{toText}\" isn't a time (use 1:23 or 83).";
        var (file, why) = await _m.Recorder.ClipAsync(j, from, to, Cfg.Quality);
        return file != null ? "Cut: " + Path.GetFileName(file) : why ?? "It didn't work.";
    }

    void ConfirmDelete(Recording j)
    {
        ListError.Visibility = Visibility.Collapsed;
        bool files = j.Exists || j.Clips.Any(File.Exists);
        if (files && !KitUi.Confirm($"Delete this recording{(j.Clips.Count > 0 ? " and its clips" : "")}? It can't be undone.\n\n{j.Name}\n{CapturePlan.Clock(j.Length)}, {KitUi.Size(j.Bytes)}")) return;
        if (_m.Recorder.Remove(j, files) is string why) { ListError.Text = why; ListError.Visibility = Visibility.Visible; }
        _listSig = ""; RefreshList();
    }

    /// <summary>For the screen check: the rows shown.</summary>
    internal int RowsShown => RecordingsPanel.Children.OfType<StackPanel>().Count();
}
