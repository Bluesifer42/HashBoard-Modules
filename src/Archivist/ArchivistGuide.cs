using System.IO;
using HashBoard.Kit;

namespace HashBoard.Archivist;

/// <summary>
/// Archivist setup: HashBoard runs it, it answers, it has its own Python, and the VPN (Windscribe) is installed, signed
/// in, split-tunnelled for Archivist alone, and proven. Signing in and split tunnelling are the owner's, in Windscribe;
/// this walks him through them with the exact program paths to add.
/// </summary>
public sealed class ArchivistGuide : SetupGuide
{
    readonly ArchivistModule _m;
    public const string WindscribeDownload = "https://windscribe.com/download";

    public ArchivistGuide(ArchivistModule m) => _m = m;

    public override string Id => "archivist";
    public override string Title => "Archivist setup";
    public override string Intro => "Archivist downloads into your media library. Its searches and downloads go through your VPN (Windscribe) and only through it: "
        + "if the VPN is off, Archivist holds them instead of using your home connection. HashBoard never sees your VPN password; signing in is yours, in Windscribe.";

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
                ? SetupCheck.Ok("Archivist has its own Python", "So Windscribe can send Archivist alone through the VPN: " + exe)
                : SetupCheck.Warn("Archivist shares its Python" + (shared.Count > 0 ? " with " + string.Join(", ", shared) : ""),
                    "Windscribe's split tunnelling picks programs by their file, so Archivist needs a copy of Python of its own; otherwise the others would go through the VPN too. "
                    + "HashBoard makes the copy (archivist-python.exe, beside python.exe) and restarts Archivist, only while nothing is downloading.")
                    .Do("Give Archivist its own Python", _ => _m.GiveOwnPythonAsync(), primary: true));

        if (v == null) return list;
        if (v.Provider == "none")
        {
            list.Add(SetupCheck.Warn("Archivist is set to use no VPN", "Searches and downloads go over your home connection. Choose Windscribe in Archivist's settings (Search sources & VPN) to protect them."));
            return list;
        }
        if (v.Provider == "windscribe")
        {
            if (!v.Installed)
            {
                list.Add(SetupCheck.Bad("Windscribe isn't installed", "The free plan gives 10 GB a month: plenty for searching; downloads through it need Pro (or switch \"downloads through the VPN\" off in Archivist).")
                    .Open("Get Windscribe", WindscribeDownload).Walk("Download Windscribe for Windows and install it.", "Open it and sign in (or make an account).", "Press Check again here."));
                return list;
            }
            if (!v.AppRunning && v.Auto)
                list.Add(SetupCheck.Info("The Windscribe app is closed", "That's fine while the VPN is automatic: Archivist opens it when a search or download needs the VPN.")
                    .Do("Open Windscribe", _ => Task.FromResult(ArchivistModule.OpenWindscribe()), settleMs: 5000));
            else if (!v.AppRunning)
                list.Add(SetupCheck.Warn("The Windscribe app isn't open", "Archivist only asks Windscribe how it is while the app is open (asking would open it).")
                    .Do("Open Windscribe", _ => Task.FromResult(ArchivistModule.OpenWindscribe()), primary: true, settleMs: 5000));
            else if (v.LoggedIn == false)
                list.Add(SetupCheck.Bad("Windscribe isn't signed in").Walk("In the Windscribe app, sign in with your account. HashBoard never sees your password.", "Press Check again here."));
            else list.Add(SetupCheck.Ok("Windscribe is open" + (v.LoggedIn == true ? " and signed in" : ""), v.DataLimit.Length > 0 ? $"{v.DataUsed} of {v.DataLimit} used this month." : ""));
        }
        else list.Add(SetupCheck.Info($"VPN: any adapter ({v.AdapterName ?? "none up now"})", "Archivist watches the adapter you named and holds downloads while it's down. Connecting is done in your VPN's own app."));

        // Split tunnelling: proven by the traffic check. Windscribe has no command for it, so HashBoard edits a copy of
        // Windscribe's own exported preferences and the owner imports it (Export and Import are Windscribe's own).
        var proof = v.Proof;
        SetupCheck split;
        // While the VPN is off (normal when it's automatic), the last connection's proof stands; a new connection is
        // proven again within seconds of coming up.
        if (proof is { Ok: true } && (proof.Current || !v.Connected)) split = SetupCheck.Ok("Proven: Archivist's searches and downloads go through the VPN, everything else stays home",
            $"Checked {proof.At:ddd HH:mm}: Archivist {proof.Archivist?.Loc}, downloads {proof.Downloads?.Loc}, home {proof.Home?.Loc}.");
        else
        {
            var (programs, notYet) = _m.SplitPrograms();
            var prepared = _m.PreparedFile is string pf && File.Exists(pf) ? pf : null;
            const string where = "Preferences > Advanced Options > App Preferences";
            if (prepared == null)
            {
                split = SetupCheck.Warn("Split tunnelling: only Archivist through the VPN",
                    "So Tailscale, Jellyfin and everything else keep your home connection. Windscribe has no command for this, so HashBoard edits a copy of Windscribe's own settings and you import it.")
                    .Walk($"In Windscribe: {where} > Export. Save it anywhere (Downloads is fine). Keep it: importing it again puts everything back.",
                        notYet == null
                            ? "Press \"Use the exported file\" here and pick it. HashBoard writes a copy beside it with split tunnelling on (Inclusive) and only Archivist's programs switched on; everything else stays as you had it."
                            : "Then come back here: " + notYet,
                        $"In Windscribe, while it's disconnected: {where} > Import, and pick the copy (its path is copied for you).",
                        "Pick a location under VPN settings on the Archivist page (Windscribe's own list, nearest first) and press Connect there.",
                        "Press \"Check where traffic goes\" here.");
                if (notYet == null) split.Do("Use the exported file", ctx => _m.PrepareWindscribeAsync(ctx), primary: true);
                // The same programs, for adding by hand in Windscribe's Split Tunneling list instead (Inclusive).
                foreach (var p in programs) split.Copy("Or by hand: " + (p.EndsWith(ArchivistModule.OwnPythonName, StringComparison.OrdinalIgnoreCase) ? "Archivist"
                    : p.EndsWith("JackettConsole.exe", StringComparison.OrdinalIgnoreCase) ? "Jackett" : "aria2"), p);
            }
            else
            {
                split = SetupCheck.Warn("Split tunnelling: ready to import into Windscribe", _m.PreparedSummary)
                    .Walk($"In Windscribe, while it's disconnected: {where} > Import, and pick the file below (its path is copied: paste it in the file box).",
                        "Pick a location under VPN settings on the Archivist page (Windscribe's own list, nearest first) and press Connect there.",
                        "Press \"Check where traffic goes\" here.")
                    .Copy("File to import", prepared);
                if (notYet == null) split.Do("Use another export", ctx => _m.PrepareWindscribeAsync(ctx));
            }
            if (proof != null && proof.Detail.Length > 0) split = WithDetail(split, "Last check: " + proof.Detail);
        }
        split.Do("Check where traffic goes", _ => _m.PostAsync("/api/vpn/check", new { }, "the traffic check"), primary: proof is not { Ok: true } && _m.PreparedFile != null);
        list.Add(split);

        if (v.Firewall is string fw && fw.Equals("on", StringComparison.OrdinalIgnoreCase))
            list.Add(SetupCheck.Warn("Windscribe's firewall is on", "It blocks everything that isn't going through the VPN, which can cut Tailscale (your phone's way in), and unless \"Allow LAN traffic\" is on, your home network too (the TV's Jellyfin). Archivist's own guard already holds downloads when the VPN is off. In Windscribe, Preferences > Connection > Firewall Mode: Manual stops it coming back on at every connect.")
                .Do("Turn Windscribe's firewall off", _ => _m.PostAsync("/api/vpn/firewall", new { on = false }, "the firewall"), confirm: "Turn Windscribe's firewall off?\n\nArchivist keeps holding its downloads whenever the VPN is off; Tailscale and everything else carry on as normal."));

        if (v.ChosenLocation.Length == 0)
            list.Add(SetupCheck.Warn("No VPN location chosen", "Pick one under VPN settings on the Archivist page: Windscribe's own list, nearest first, only places that allow P2P. Any of them gets past the UK blocks; a nearby one downloads faster.")
                .Do("Show the Archivist page", _ => { Board.Host.ShowPage("archivist"); return Task.FromResult<string?>(null); }));
        else list.Add(SetupCheck.Ok("VPN location: " + v.ChosenLocation));

        if (st is { Held: > 0 } || v.PausedByVpn > 0)
            list.Add(SetupCheck.Info($"{(st?.Held ?? 0) + v.PausedByVpn} download(s) waiting for the VPN", "They start as soon as it's connected, or you can let one go without it on Archivist's page."));
        return list;
    }

    static SetupCheck WithDetail(SetupCheck c, string extra)
    {
        var n = new SetupCheck(c.State, c.Title, (c.Detail + " " + extra).Trim());
        n.Actions.AddRange(c.Actions); n.Steps.AddRange(c.Steps); n.Copies.AddRange(c.Copies);
        return n;
    }
}
