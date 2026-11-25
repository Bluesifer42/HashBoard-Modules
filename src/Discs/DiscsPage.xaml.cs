using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using HashBoard.Kit;

namespace HashBoard.Discs;

public partial class DiscsPage : UserControl, IModulePage
{
    readonly DiscsModule _m;
    DiscDrive? _drive;
    DiscInfo? _info;
    DiscTitle? _picked;
    bool _reading, _filling;
    string _drivesSig = "", _recentSig = "";

    public DiscsPage(DiscsModule module)
    {
        _m = module;
        InitializeComponent();
        _m.Changed += () => Dispatcher.InvokeAsync(Refresh);
        IsVisibleChanged += (_, _) => { if (IsVisible) { FillSettings(); Refresh(); } };
    }

    public void Refresh()
    {
        if (_m.Ripper == null) return;
        FillDrives();
        FillRip();
        FillRecent();
    }

    void Say(string? error)
    {
        ErrorText.Text = error ?? "";
        ErrorText.Visibility = string.IsNullOrEmpty(error) ? Visibility.Collapsed : Visibility.Visible;
    }

    // ------------------------------------------------------------------ drives

    void FillDrives()
    {
        var drives = _m.Drives();
        var sig = string.Join("|", drives.Select(d => d.Letter + d.Label)) + _reading + _m.Ripper.Running;
        if (sig == _drivesSig) return;
        _drivesSig = sig;
        DrivesPanel.Children.Clear();
        if (drives.Count == 0)
        {
            DrivesPanel.Children.Add(KitUi.Muted("No disc drive is plugged in. A USB Blu-ray drive (about £60-£100) reads DVDs and Blu-rays; 4K UHD discs need particular drive models. Disc setup has more.", 8));
            return;
        }
        foreach (var (letter, label) in drives)
        {
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            if (label.Length > 0 && !_m.Ripper.Running)
            {
                var read = KitUi.Primary(_reading ? "Reading..." : "Read this disc", async (_, _) => await ReadDisc(letter));
                read.IsEnabled = !_reading;
                DockPanel.SetDock(read, Dock.Right);
                row.Children.Add(read);
            }
            var dot = KitUi.Dot(label.Length > 0 ? "Accent" : "Muted");
            dot.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = $"{letter}  {(label.Length > 0 ? MakeMkv.CleanName(label) : "no disc in it")}", FontWeight = FontWeights.SemiBold });
            if (label.Length > 0) text.Children.Add(KitUi.Muted("Disc label: " + label));
            row.Children.Add(text);
            DrivesPanel.Children.Add(row);
        }
    }

    /// <summary>Reads the disc in that drive with MakeMKV and shows its titles (public for the screen check).</summary>
    public async Task ReadDisc(string letter)
    {
        Say(null);
        _reading = true;
        _drivesSig = "";
        FillDrives();
        try
        {
            var (drive, info, error) = await _m.ReadDisc(letter);
            if (info == null || drive == null) { Say(error); DiscCard.Visibility = Visibility.Collapsed; return; }
            _drive = drive;
            _info = info;
            ShowDisc();
        }
        finally { _reading = false; _drivesSig = ""; FillDrives(); }
    }

    void ShowDisc()
    {
        if (_info == null || _drive == null) return;
        _picked = MakeMkv.MainTitle(_info.Titles);
        DiscCard.Visibility = Visibility.Visible;
        var name = _info.Name.Length > 0 ? _info.Name : MakeMkv.CleanName(_drive.DiscLabel);
        DiscTitle.Text = name.Length > 0 ? name : _drive.DiscLabel;
        DiscDetail.Text = $"{_info.Titles.Count} title{(_info.Titles.Count == 1 ? "" : "s")} on the disc in {_drive.Letter}. The longest is picked: that is nearly always the film.";
        TitlesPanel.Children.Clear();
        string group = "titles-" + Guid.NewGuid().ToString("N");
        foreach (var t in _info.Titles.OrderByDescending(t => t.Duration).Take(8))
        {
            var rb = new RadioButton
            {
                GroupName = group, IsChecked = t == _picked, Margin = new Thickness(0, 4, 0, 0), Foreground = KitUi.Res("Text"),
                Content = $"{(t.Duration.TotalHours >= 1 ? $"{(int)t.Duration.TotalHours} h {t.Duration.Minutes} min" : $"{t.Duration.Minutes} min")}"
                    + $" · {KitUi.Size(t.Bytes)}" + (t.Chapters > 0 ? $" · {t.Chapters} chapters" : "") + (t.Source.Length > 0 ? $" · {t.Source}" : "") + (t == MakeMkv.MainTitle(_info.Titles) ? "  (the film)" : ""),
            };
            rb.Checked += (_, _) => { _picked = t; ShowTarget(); };
            TitlesPanel.Children.Add(rb);
        }
        _filling = true;
        NameBox.Text = name;
        YearBox.Text = "";
        _filling = false;
        ShowTarget();
    }

    int? Year => int.TryParse(YearBox.Text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var y) && y is > 1880 and < 2200 ? y : null;

    void Name_Changed(object sender, TextChangedEventArgs e) { if (!_filling) ShowTarget(); }

    void ShowTarget()
    {
        var cfg = _m.Settings;
        var lib = MakeMkv.LibraryName(NameBox.Text, Year);
        TargetText.Text = cfg.Movies.Length == 0 ? "Pick the films folder in the settings below first."
            : $"It goes to {Path.Combine(cfg.Movies, lib, lib + ".mkv")}" + (_picked?.Bytes > 0 ? $" (about {KitUi.Size(_picked.Bytes)})" : "")
              + (Year == null ? ". Add the year if you know it: Jellyfin finds the right film more surely." : ".");
        RipBtn.IsEnabled = _picked != null && NameBox.Text.Trim().Length > 0 && cfg.Movies.Length > 0;
    }

    void Rip_Click(object sender, RoutedEventArgs e) => StartRip();

    /// <summary>Starts ripping the picked title under the name in the boxes (public for the screen check).</summary>
    public string? StartRip(string? name = null, int? year = null)
    {
        if (name != null) { _filling = true; NameBox.Text = name; YearBox.Text = year?.ToString(CultureInfo.InvariantCulture) ?? ""; _filling = false; }
        if (_drive == null || _picked == null) return "Read a disc first.";
        var err = _m.Ripper.Start(_m.Settings, _drive, _picked, NameBox.Text, Year);
        Say(err);
        if (err == null) { DiscCard.Visibility = Visibility.Collapsed; _info = null; }
        Refresh();
        return err;
    }

    void Forget_Click(object sender, RoutedEventArgs e) { _info = null; DiscCard.Visibility = Visibility.Collapsed; }

    // ------------------------------------------------------------------ the rip

    void FillRip()
    {
        var j = _m.Ripper.Current;
        RipCard.Visibility = j == null ? Visibility.Collapsed : Visibility.Visible;
        if (j == null) return;
        RipName.Text = j.LibraryName;
        RipBar.Content = KitUi.Bar(j.Fraction, dim: j.Fraction == null);
        RipDetail.Text = (j.State == RipState.Shrinking ? "Making it smaller with HandBrake: " : "MakeMKV is copying the film: ") + j.Detail + $" · started {j.Started:HH:mm}";
    }

    void Stop_Click(object sender, RoutedEventArgs e)
    {
        if (KitUi.Confirm("Stop ripping this disc?\n\nWhat was copied so far is thrown away; you can start again later.")) { _m.Ripper.Stop(); Refresh(); }
    }

    void FillRecent()
    {
        var done = _m.Ripper.Jobs.Where(j => j.State is RipState.Done or RipState.Failed or RipState.Stopped).Reverse().Take(10).ToList();
        var sig = string.Join("|", done.Select(j => j.Id + j.State));
        if (sig == _recentSig) return;
        _recentSig = sig;
        RecentPanel.Children.Clear();
        if (done.Count == 0) RecentPanel.Children.Add(KitUi.Muted("Nothing yet.", 8));
        foreach (var j in done)
        {
            var row = new DockPanel { Margin = new Thickness(0, 10, 0, 0) };
            var dot = KitUi.Dot(j.State == RipState.Done ? "Accent" : j.State == RipState.Failed ? "Danger" : "Muted");
            dot.Margin = new Thickness(0, 0, 12, 0);
            DockPanel.SetDock(dot, Dock.Left);
            row.Children.Add(dot);
            var text = new StackPanel();
            text.Children.Add(new TextBlock { Text = j.LibraryName, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(KitUi.Muted($"{j.Ended:ddd d MMM HH:mm} · " + (j.State == RipState.Done ? j.Detail : j.State == RipState.Stopped ? "stopped" : j.Error)));
            row.Children.Add(text);
            RecentPanel.Children.Add(row);
        }
    }

    // ------------------------------------------------------------------ settings

    void FillSettings()
    {
        _m.ReloadSettings();
        var cfg = _m.Settings;
        _filling = true;
        MoviesBox.Text = cfg.Movies;
        EjectBox.IsChecked = cfg.EjectWhenDone;
        AutoBox.IsChecked = cfg.RipWithoutAsking;
        ShrinkBox.IsChecked = cfg.Shrink;
        ShrinkBox.IsEnabled = cfg.HandBrake != null || cfg.Shrink;
        _filling = false;
        ToolsText.Text = (cfg.MakeMkv is string mk ? $"MakeMKV: {mk}." : "MakeMKV isn't installed yet (Disc setup has the link).")
            + (cfg.HandBrake is string hb ? $" HandBrake: {hb}." : " HandBrake isn't installed (only needed to make films smaller).")
            + $" Rips are made in {cfg.Work} first.";
    }

    void Settings_Changed(object sender, RoutedEventArgs e)
    {
        if (_filling) return;
        var cfg = _m.Settings;
        var movies = MoviesBox.Text.Trim().Trim('"');
        cfg.MoviesFolder = movies == (Directory.Exists(@"F:\Media\Movies") ? @"F:\Media\Movies" : "") ? "" : movies;
        cfg.EjectWhenDone = EjectBox.IsChecked == true;
        cfg.RipWithoutAsking = AutoBox.IsChecked == true;
        cfg.Shrink = ShrinkBox.IsChecked == true;
        cfg.Save();
        Say(movies.Length > 0 && !Directory.Exists(movies) ? $"There's no folder at {movies}." : null);
        ShowTarget();
    }

    void PickMovies_Click(object sender, RoutedEventArgs e)
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Title = "Jellyfin's films folder (its Movies library)" };
        if (d.ShowDialog(Window.GetWindow(this)) != true) return;
        MoviesBox.Text = d.FolderName;
        Settings_Changed(sender, e);
    }

    void Setup_Click(object sender, RoutedEventArgs e) => Board.Host.OpenSetup("discs");
}
