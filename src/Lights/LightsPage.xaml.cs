using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using HashBoard.Kit;

namespace HashBoard.Lights;

/// <summary>The Lights page: on or off, brightness, effect, colour, the scenes kept, and night mode. Every pick shows on the lights at once.</summary>
public partial class LightsPage : UserControl, IModulePage
{
    readonly LightsModule _m;
    readonly DispatcherTimer _drag = new() { Interval = TimeSpan.FromMilliseconds(120) };
    Rgb? _dragged;
    string _sig = "", _sceneSig = "";

    public LightsPage(LightsModule module)
    {
        _m = module;
        InitializeComponent();
        _m.Changed += () => Dispatcher.InvokeAsync(Refresh);
        IsVisibleChanged += (_, _) => { if (IsVisible) { _sig = _sceneSig = ""; Refresh(); } };
        _drag.Tick += (_, _) => SendDragged();
        FillSwatches(Swatches, (s, hex) => s.Colour = hex);
        FillSwatches(SecondSwatches, (s, hex) => s.Second = hex);
    }

    void FillSwatches(Panel panel, Action<LightsSettings, string> set)
    {
        foreach (var (name, colour) in Rgb.Named)
        {
            var b = new Border { Width = 34, Height = 34, CornerRadius = new CornerRadius(8), Margin = new Thickness(0, 0, 8, 8), Background = Fill(colour), BorderThickness = new Thickness(2), Cursor = Cursors.Hand, ToolTip = name, Tag = colour };
            b.MouseLeftButtonUp += (_, _) => _ = Pick(s => set(s, colour.Hex));
            panel.Children.Add(b);
        }
    }

    LightsSettings Cfg => _m.Settings;
    static LinearGradientBrush Between(Rgb a, Rgb b) => new(Color.FromRgb(a.R, a.G, a.B), Color.FromRgb(b.R, b.G, b.B), 0);
    static SolidColorBrush Fill(Rgb c) => new(Color.FromRgb(c.R, c.G, c.B));

    internal async Task Pick(Action<LightsSettings> change)
    {
        await _m.SetAsync(s => { change(s); s.On = true; });
        _sig = "";
        Refresh();
    }

    public void Refresh()
    {
        StatusText.Text = _m.StatusText();
        Controls.Visibility = _m.Keeper == null ? Visibility.Collapsed : Visibility.Visible;
        GetCard.Visibility = _m.NeedsEngine ? Visibility.Visible : Visibility.Collapsed;
        GetButton.IsEnabled = _m.Doing.Length == 0;
        if (_m.Keeper is not { } k) return;
        LightError.Text = k.Problem;
        LightError.Visibility = k.Problem.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        RefreshScenes();
        var sig = $"{Cfg.Chosen}|{Cfg.On}|{Cfg.Level}|{Cfg.Colour}|{Cfg.Effect}|{Cfg.Speed}|{Cfg.Floor}|{Cfg.Second}|{Cfg.DarkAtNight}|{_m.Dark}";
        if (sig == _sig) return;
        _sig = sig;
        DeviceName.Text = k.Device.Name;
        OnSwitch.IsChecked = Cfg.Chosen && Cfg.On;
        NightSwitch.IsChecked = Cfg.DarkAtNight;
        // Nothing is marked as picked until something is: the page can't know the colour the lights have now.
        KitUi.FillChips(LevelChips, Enumerable.Range(1, k.Device.Levels).Select(l => (Up(LightsModule.LevelWord(l)), (object?)l)), Cfg.Chosen ? Cfg.Level : null, t => _ = Pick(s => s.Level = (int)t!));
        KitUi.FillChips(EffectChips, k.Device.Effects.Select(e => (LightsModule.EffectWord(e), (object?)e)), Cfg.Chosen ? Cfg.Effect : null, t => _ = Pick(s => s.Effect = (LightEffect)t!));
        KitUi.FillChips(SpeedChips, Enum.GetValues<LightSpeed>().Select(x => (x.ToString(), (object?)x)), Cfg.Speed, t => _ = Pick(s => s.Speed = (LightSpeed)t!));
        KitUi.FillChips(FloorChips, Enum.GetValues<LightFloor>().Select(x => (x == LightFloor.Dark ? "Fully dark" : x.ToString(), (object?)x)), Cfg.Floor, t => _ = Pick(s => s.Floor = (LightFloor)t!));
        LevelLabel.Text = LightLook.HasFloor(Cfg.Effect) ? "MAX BRIGHTNESS" : "BRIGHTNESS";
        FloorRow.Visibility = LightLook.HasFloor(Cfg.Effect) ? Visibility.Visible : Visibility.Collapsed;
        SecondRow.Visibility = Cfg.Effect == LightEffect.Blend ? Visibility.Visible : Visibility.Collapsed;
        foreach (Border b in SecondSwatches.Children) b.BorderBrush = Cfg.Look.Second == (Rgb)b.Tag ? KitUi.Res("Text") : Brushes.Transparent;
        SpeedRow.Visibility = LightLook.HasSpeed(Cfg.Effect) ? Visibility.Visible : Visibility.Collapsed;
        ColourRow.Visibility = Cfg.Effect == LightEffect.Cycle ? Visibility.Collapsed : Visibility.Visible;
        foreach (Border b in Swatches.Children) b.BorderBrush = Cfg.Chosen && Cfg.Look.Colour == (Rgb)b.Tag ? KitUi.Res("Text") : Brushes.Transparent;
        ShowPreview(Cfg.Look.Colour);
    }

    static string Up(string word) => char.ToUpperInvariant(word[0]) + word[1..];

    void ShowPreview(Rgb colour)
    {
        bool lit = Cfg.Chosen && Cfg.On && !_m.Dark;
        Preview.Background = !lit ? KitUi.Res("Field") : Cfg.Effect == LightEffect.Cycle ? Pad.Background : Cfg.Effect == LightEffect.Blend ? Between(colour, Cfg.Look.Second) : Fill(colour);
        Preview.Opacity = !lit ? 1 : Cfg.Level switch { 1 => 0.45, 2 => 0.7, _ => 1 };
    }

    // ------------------------------------------------------------------ any colour: the pad

    void Pad_Down(object sender, MouseButtonEventArgs e) { Pad.CaptureMouse(); Drag(e.GetPosition(Pad)); }
    void Pad_Move(object sender, MouseEventArgs e) { if (Pad.IsMouseCaptured) Drag(e.GetPosition(Pad)); }
    void Pad_Up(object sender, MouseButtonEventArgs e) { Pad.ReleaseMouseCapture(); SendDragged(); }
    void Drag(Point p) => DragTo(p.X / Math.Max(1, Pad.ActualWidth), p.Y / Math.Max(1, Pad.ActualHeight));

    /// <summary>The colour at a place on the pad (0 to 1 across and down), sent a few times a second while dragging.</summary>
    internal void DragTo(double x, double y)
    {
        _dragged = Rgb.FromHue(x, 1 - y);
        ShowPreview(_dragged.Value);
        if (!_drag.IsEnabled) _drag.Start();
    }

    internal void SendDragged()
    {
        _drag.Stop();
        if (_dragged is not { } c) return;
        _dragged = null;
        _ = Pick(s => s.Colour = c.Hex);
    }

    // ------------------------------------------------------------------ switches and scenes

    async void On_Click(object sender, RoutedEventArgs e) { bool on = OnSwitch.IsChecked == true; await _m.SetAsync(s => s.On = on); }
    async void Night_Click(object sender, RoutedEventArgs e) { bool on = NightSwitch.IsChecked == true; await _m.SetAsync(s => s.DarkAtNight = on, light: false); }
    async void Get_Click(object sender, RoutedEventArgs e) => await _m.GetEngineAsync();
    void Setup_Click(object sender, RoutedEventArgs e) => Board.Host.OpenSetup(LightsInfo.Id);
    void Keep_Click(object sender, RoutedEventArgs e) => KeepScene(SceneName.Text);

    internal string? KeepScene(string name)
    {
        var why = !Cfg.Chosen ? "Pick a colour first: there's no look to keep yet." : Cfg.Keep(name);
        SceneError.Text = why ?? "";
        SceneError.Visibility = why == null ? Visibility.Collapsed : Visibility.Visible;
        if (why != null) return why;
        Cfg.Save();
        SceneName.Text = "";
        Refresh();
        return null;
    }

    void RefreshScenes()
    {
        var sig = string.Join("|", Cfg.Scenes.Select(s => $"{s.Name}{s.Colour}{s.Effect}{s.Speed}{s.Floor}{s.Second}{s.Level}"));
        if (sig == _sceneSig && SceneRows.Children.Count > 0) return;
        _sceneSig = sig;
        SceneRows.Children.Clear();
        if (Cfg.Scenes.Count == 0) SceneRows.Children.Add(KitUi.Muted("None yet. Set the lights how you like them, give the look a name, and keep it."));
        foreach (var scene in Cfg.Scenes)
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            buttons.Children.Add(KitUi.Button("Use", (_, _) => _ = Pick(s => s.Use(scene))));
            buttons.Children.Add(KitUi.Ghost("Remove", (_, _) => { Cfg.Scenes.Remove(scene); Cfg.Save(); Refresh(); }));
            row.Children.Add(buttons);
            var dot = new Border { Width = 18, Height = 18, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center,
                Background = scene.Effect == LightEffect.Cycle ? Pad.Background : scene.Effect == LightEffect.Blend ? Between(scene.Look.Colour, scene.Look.Second) : Fill(scene.Look.Colour) };
            row.Children.Add(dot);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = scene.Name, FontWeight = FontWeights.SemiBold });
            text.Children.Add(KitUi.Muted(LightsModule.SceneWords(scene)));
            row.Children.Add(text);
            SceneRows.Children.Add(row);
        }
    }
}
