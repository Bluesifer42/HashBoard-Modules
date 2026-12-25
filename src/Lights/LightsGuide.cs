using System.Diagnostics;
using HashBoard.Kit;

namespace HashBoard.Lights;

/// <summary>Lights setup: OpenRGB, the lights it found, and other apps that set the same ones.</summary>
public sealed class LightsGuide : SetupGuide
{
    readonly LightsModule _m;
    bool _armoury;

    public LightsGuide(LightsModule m) => _m = m;

    public override string Id => LightsInfo.Id;
    public override string Title => "Lights setup";
    public override string Intro => "Which lights this PC has that HashBoard can control. Looking only reads: nothing changes until you pick something on the Lights page. Nothing here needs admin rights.";

    public override async Task RefreshAsync()
    {
        await _m.FindAsync();
        _armoury = !Board.Host.ScreenCheck && Process.GetProcessesByName("ArmouryCrate.Service").Length > 0;
        CheckedAt = DateTime.Now;
    }

    public override IReadOnlyList<SetupCheck> Checks()
    {
        var list = new List<SetupCheck>();
        if (_m.NeedsEngine)
            list.Add(SetupCheck.Warn("OpenRGB isn't here yet", _m.EngineProblem.Length > 0 ? _m.EngineProblem : "The free, open program that talks to the lights (14 MB, from its own site). HashBoard keeps it in its own folder and runs it out of sight; nothing is installed in Windows.")
                .Do("Get OpenRGB", _ => _m.GetEngineAsync(), primary: true));
        else
        {
            list.Add(_m.EngineProblem.Length > 0 ? SetupCheck.Bad("OpenRGB isn't working", _m.EngineProblem)
                : SetupCheck.Ok("OpenRGB is here", $"Version {OpenRgbProgram.Version}, in HashBoard's own folder. It answers on this PC only, looks only for the lights this version knows, and closes with HashBoard."));
            if (_m.Keeper is { } k)
            {
                list.Add(SetupCheck.Ok($"{k.Device.Name} found", $"One colour for all of it, and {k.Device.Levels} brightness steps. Steady and the colour cycle are the keyboard's own. HashBoard runs the other effects, so they pause while it is closed. The keyboard's own brightness keys still work."));
                if (k.Problem.Length > 0) list.Add(SetupCheck.Warn("The last change didn't take", k.Problem));
            }
            else list.Add(SetupCheck.Warn("No lights found that this version can control", "It knows the built-in keyboard of ASUS TUF laptops. Plugged-in keyboards, mice, mats and fans aren't in this version."));
        }
        if (_armoury) list.Add(SetupCheck.Info("ASUS Armoury Crate is running", "It can set the same lights. Whichever changed them last wins, so pick colours in one place."));
        return list;
    }
}
