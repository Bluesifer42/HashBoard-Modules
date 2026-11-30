using HashBoard.Kit;

namespace HashBoard.Archivist;

/// <summary>
/// Archivist setup: HashBoard runs it, it answers, it has its own Python, HashBoard has a VPN chosen, and Archivist uses
/// it. The VPN itself (which one, where, automatic on and off, Windscribe) is HashBoard's own VPN page; Archivist's part
/// is whether downloads go through it, and holding them while it isn't usable.
/// </summary>
public sealed class ArchivistGuide : SetupGuide
{
    readonly ArchivistModule _m;

    public ArchivistGuide(ArchivistModule m) => _m = m;

    public override string Id => "archivist";
    public override string Title => "Archivist setup";
    public override string Intro => "Archivist downloads into your media library. Its downloads go through HashBoard's VPN (the VPN page) and only through it: "
        + "while the VPN isn't usable, Archivist holds them instead of using your home connection.";

    public override async Task RefreshAsync()
    {
        await _m.RefreshAsync(all: true);
        CheckedAt = DateTime.Now;
    }

    public override IReadOnlyList<SetupCheck> Checks()
    {
        var list = new List<SetupCheck>();
        var svc = _m.Service;
        var st = _m.Status;
        var v = _m.Vpn;

        if (svc == null)
        {
            list.Add(SetupCheck.Bad("HashBoard doesn't run Archivist", "Archivist is a separate program (Python). Install it, then add it on the Services page as a service running serve.py in its folder, on port 8788."));
            return list;
        }
        list.Add(svc.Up
            ? SetupCheck.Ok($"HashBoard runs Archivist (\"{svc.Name}\")", svc.WorkingDir)
            : SetupCheck.Warn($"HashBoard's \"{svc.Name}\" service is stopped").Do("Start it", _ => _m.StartAsync(), primary: true));
        list.Add(st != null
            ? SetupCheck.Ok($"Archivist {st.Version} answers", $"{st.Total} downloads on its list, {st.Active} running now.")
            : SetupCheck.Bad("Archivist doesn't answer on port 8788", svc.Up ? "It may still be starting: check again in a moment. Its log is on the Services page." : "Its service isn't running."));
        list.Add(Board.Host.TailnetName.Length > 0
            ? SetupCheck.Ok("Your phone reaches it over Tailscale", _m.PageUrl).Copy("", _m.PageUrl)
            : SetupCheck.Info("Tailscale isn't on here", "Archivist's page is on this PC only until it is (Media setup covers Tailscale)."));

        var (exe, own, shared) = _m.Python();
        if (exe != null)
            list.Add(own
                ? SetupCheck.Ok("Archivist has its own Python", "So it can be told apart from other Python programs on this PC: " + exe)
                : SetupCheck.Warn("Archivist shares its Python" + (shared.Count > 0 ? " with " + string.Join(", ", shared) : ""),
                    "With a copy of Python of its own, Archivist can be told apart from other Python programs on this PC: HashBoard's VPN page names what uses the VPN by its program. "
                    + "HashBoard makes the copy (archivist-python.exe, beside python.exe) and restarts Archivist, only while nothing is downloading.")
                    .Do("Give Archivist its own Python", _ => _m.GiveOwnPythonAsync(), primary: true));

        list.Add(VpnChosenCheck(Board.Host.Vpn.Status()));

        if (v == null) return list;
        if (v.HashBoard == null)
            list.Add(SetupCheck.Warn($"Archivist {st?.Version} is from before HashBoard's VPN",
                "Update Archivist to 2.0 or later. Until then it keeps its own VPN settings, which HashBoard no longer shows."));
        else if (v.HashBoard == false)
            list.Add(SetupCheck.Bad("Archivist can't reach HashBoard's VPN", (v.Problem.Length > 0 ? v.Problem.TrimEnd('.') + ". " : "") + "Its downloads wait until it can. Its log is on the Services page."));
        else
            list.Add(SetupCheck.Ok("Archivist uses HashBoard's VPN", v.DownloadsThroughVpn
                ? "Its downloads go through it, and wait while it isn't usable."
                : "Its downloads use your home connection: \"Downloads go through the VPN\" is off on the Archivist page."));

        int held = Math.Max(st?.Held ?? 0, v.Held.Count);
        if (held > 0)
            list.Add(SetupCheck.Info($"{held} download{(held == 1 ? "" : "s")} waiting for the VPN",
                "They start once it's usable." + (v.Problem.Length > 0 ? $" {v.Problem.TrimEnd('.')}." : "") + " Archivist's own page can let one go without it."));
        return list;
    }

    /// <summary>
    /// Whether HashBoard has a VPN chosen (its VPN page). Without one, Archivist's downloads wait and anything it sends
    /// through the VPN is refused.
    /// </summary>
    internal static SetupCheck VpnChosenCheck(KitVpnStatus s)
    {
        if (s.Provider == "none")
            return SetupCheck.Warn("HashBoard has no VPN chosen", "Archivist's downloads wait, and its searches through the VPN are refused, until one is chosen on HashBoard's VPN page.")
                .Do("Open the VPN page", _ => ShowVpnPage(), primary: true);
        var name = s.Provider switch { "windscribe" => "Windscribe", "adapter" => "another VPN", var p => p };
        var now = s.On ? "On now." : s.Connecting ? "Connecting." : s.Automatic ? "Off until something needs it." : "Off: on when you connect it.";
        return new SetupCheck(s.Problem.Length > 0 ? CheckState.Warn : CheckState.Ok, $"HashBoard's VPN: {name}" + (s.Location.Length > 0 ? $", {s.Location}" : ""),
                now + (s.Problem.Length > 0 ? " " + s.Problem : ""))
            .Do("Open the VPN page", _ => ShowVpnPage(), primary: s.Problem.Length > 0);
    }

    static Task<string?> ShowVpnPage()
    {
        Board.Host.ShowPage("vpn");
        return Task.FromResult<string?>(null);
    }
}
