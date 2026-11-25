using System.Windows;
using System.Windows.Controls;
using HashBoard.Kit;

namespace HashBoard.Archivist;

public partial class ArchivistPage : UserControl, IModulePage
{
    readonly ArchivistModule _m;
    string _sig = "";
    bool _busy;

    public ArchivistPage(ArchivistModule module)
    {
        _m = module;
        InitializeComponent();
        _m.Changed += () => Dispatcher.InvokeAsync(Refresh);
        IsVisibleChanged += async (_, _) => { if (IsVisible) { _sig = ""; await _m.RefreshAsync(all: true); } };
    }

    public void Refresh()
    {
        var st = _m.Status;
        var v = _m.Vpn;
        var sig = $"{st}|{v}|{string.Join(",", _m.Sources)}|{_busy}";
        if (sig == _sig) return;
        _sig = sig;

        StatusText.Text = st == null
            ? (_m.Service == null ? "HashBoard doesn't run Archivist: Archivist setup explains." : "Archivist isn't answering" + (_m.Service is { Up: false } ? ": its service is stopped (Services page)." : " right now."))
            : $"Archivist {st.Version} · {st.Active} downloading, {st.Queued} queued, {st.Done} done" + (st.Failed > 0 ? $", {st.Failed} failed" : "") + (st.Held > 0 ? $", {st.Held} waiting for the VPN" : "")
              + " · on your phone at " + _m.PageUrl;
        SetupBtn.Style = KitUi.Style(_m.SetupGuides().First() is { CheckedAt.Ticks: > 0 } g && g.NeedsAttention ? "BtnPrimary" : "BtnBase");

        // VPN
        VpnLines.Children.Clear();
        if (v == null)
        {
            VpnDot.Fill = KitUi.Res("Muted");
            VpnTitle.Text = "Not known: Archivist isn't answering";
            ConnectBtn.Visibility = DisconnectBtn.Visibility = ProofBtn.Visibility = Visibility.Collapsed;
        }
        else
        {
            bool safe = v.ProtectedDownloads && v.ProtectedSearch;
            VpnDot.Fill = KitUi.Res(v.Provider == "none" ? "Muted" : safe ? "Accent" : v.Holding ? "Warn" : "Danger");
            VpnCard.BorderBrush = KitUi.Res(v.Provider == "none" ? "Border" : safe ? "Accent" : "Warn");
            VpnTitle.Text = v.Provider == "none" ? "Archivist uses no VPN"
                : v.Connected ? $"Connected to {(v.Location.Length > 0 ? v.Location : "the VPN")}" + (safe ? ": searches and downloads go through it" : "")
                : v.Connecting ? "Connecting..." : "Not connected" + (v.Holding ? ": downloads wait for it" : "");
            void Line(string text, string brush = "") => VpnLines.Children.Add(brush.Length > 0
                ? new TextBlock { Text = text, Foreground = KitUi.Res(brush), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) }
                : KitUi.Muted(text, 3));
            if (v.Problem.Length > 0) Line(v.Problem, "Warn");
            if (v.Provider == "windscribe") Line($"Windscribe: {(v.Installed ? v.AppRunning ? "open" : "closed" : "not installed")}" + (v.LoggedIn == true ? ", signed in" : v.LoggedIn == false ? ", NOT signed in" : "")
                + (v.ChosenLocation.Length > 0 ? $" · location {v.ChosenLocation}" : " · no location chosen yet") + (v.Firewall != null ? $" · firewall {v.Firewall}" : ""));
            if (v.DataLimit.Length > 0) Line($"Used {v.DataUsed} of {v.DataLimit} this month" + (v.DataLeft.Length > 0 ? $" ({v.DataLeft} left)" : ""));
            Line($"Searches through the VPN: {(v.ProtectedSearch ? "yes" : "not now")} · downloads: {(v.DownloadsThroughVpn ? v.ProtectedDownloads ? "through the VPN" : "held until it's on" : "on the home connection (switched off in Archivist)")}");
            if (v.PausedByVpn > 0) Line($"{v.PausedByVpn} download(s) paused by the guard; they carry on when the VPN is back.");
            if (v.Proof is { } p) Line($"Last check {(p.At is DateTime at ? at.ToString("ddd HH:mm") : "")}: " + (p.Ok ? "proven" : "not proven") + " · " + p.Detail, p.Ok && p.Current ? "" : "Warn");
            bool ws = v.Provider == "windscribe" && v.Installed;
            ConnectBtn.Visibility = ws && !v.Connected && !v.Connecting ? Visibility.Visible : Visibility.Collapsed;
            DisconnectBtn.Visibility = ws && (v.Connected || v.Connecting) ? Visibility.Visible : Visibility.Collapsed;
            ProofBtn.Visibility = v.Provider != "none" ? Visibility.Visible : Visibility.Collapsed;
            ConnectBtn.IsEnabled = DisconnectBtn.IsEnabled = ProofBtn.IsEnabled = !_busy;
            ConnectBtn.Content = v.ChosenLocation.Length > 0 ? $"Connect ({v.ChosenLocation})" : "Connect";
        }

        // downloads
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

        // sources
        SourcesPanel.Children.Clear();
        foreach (var s in _m.Sources)
            SourcesPanel.Children.Add(new TextBlock
            {
                Text = $"{s.Name}  ·  {(s.Kind == "archive" ? "the Internet Archive" : s.Kind)}  ·  {(s.Enabled ? "on" : "off")}{(s.Vpn ? " · through the VPN" : "")}{(s.Builtin ? " · built in" : "")}",
                Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap,
            });
    }

    async Task Do(Func<Task<string?>> act)
    {
        _busy = true; _sig = ""; Refresh();
        string? err;
        try { err = await act(); } catch (Exception ex) { err = ex.Message; }
        _busy = false; _sig = "";
        VpnError.Text = err ?? "";
        VpnError.Visibility = err == null ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    async void Connect_Click(object sender, RoutedEventArgs e)
    {
        var where = _m.Vpn?.ChosenLocation ?? "";
        if (where.Length == 0) { VpnError.Text = "Choose a location first, in Archivist's VPN settings (Search sources & VPN on its page)."; VpnError.Visibility = Visibility.Visible; return; }
        await Do(async () =>
        {
            var err = await _m.PostAsync("/api/vpn/connect", new { location = where }, "connecting");
            if (err == null) { await Task.Delay(Board.Host.ScreenCheck ? 10 : 6000); await _m.RefreshAsync(all: true); }
            return err;
        });
    }

    async void Disconnect_Click(object sender, RoutedEventArgs e)
    {
        if (!KitUi.Confirm("Disconnect the VPN?\n\nArchivist holds its searches and downloads until it's on again; nothing goes over your home connection.")) return;
        await Do(() => _m.PostAsync("/api/vpn/disconnect", new { }, "disconnecting"));
    }

    async void Proof_Click(object sender, RoutedEventArgs e) => await Do(() => _m.PostAsync("/api/vpn/check", new { }, "the traffic check"));

    void Open_Click(object sender, RoutedEventArgs e) => KitUi.Open(_m.PageUrl);
    void Setup_Click(object sender, RoutedEventArgs e) => Board.Host.OpenSetup("archivist");
}
