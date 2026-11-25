using System.IO;
using HashBoard.Kit;

namespace HashBoard.Discs;

/// <summary>Disc setup: a drive, MakeMKV (and its free beta key), the films folder and room to rip into, HandBrake if wanted.</summary>
public sealed class DiscsGuide : SetupGuide
{
    readonly DiscsModule _m;
    List<(string Letter, string Label)> _drives = new();
    string? _makemkv, _handbrake, _blocker;
    bool _makemkvAnswered;
    string _movies = "";
    long? _free;

    public const string MakeMkvDownload = "https://www.makemkv.com/download/";
    public const string BetaKeyPage = "https://forum.makemkv.com/forum/viewtopic.php?f=5&t=1053";
    public const string HandBrakeDownload = "https://handbrake.fr/downloads.php";

    public DiscsGuide(DiscsModule m) => _m = m;

    public override string Id => "discs";
    public override string Title => "Disc setup";
    public override string Intro => "Ripping your own DVDs and Blu-rays into Jellyfin: a disc drive, MakeMKV to copy the film off the disc, and the films folder it goes into. "
        + "Nothing here needs admin rights. Ripping a disc you own is for your own use: nothing is shared.";

    public override async Task RefreshAsync()
    {
        _m.ReloadSettings();
        var cfg = _m.Settings;
        _drives = _m.Drives();
        _makemkv = cfg.MakeMkv;
        _handbrake = cfg.HandBrake;
        _movies = cfg.Movies;
        _blocker = null;
        _makemkvAnswered = false;
        if (_makemkv != null)
        {
            var lines = await Ripper.RunAsync(_makemkv, MakeMkv.DrivesArgs, 60_000);
            _makemkvAnswered = lines != null;
            if (lines != null) _blocker = MakeMkv.Blocker(lines.Select(MakeMkv.Message).OfType<string>());
        }
        try { _free = Directory.Exists(cfg.Work) || Directory.Exists(Path.GetPathRoot(cfg.Work)) ? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(cfg.Work))!).AvailableFreeSpace : null; }
        catch (Exception) { _free = null; }
        CheckedAt = DateTime.Now;
    }

    public override IReadOnlyList<SetupCheck> Checks()
    {
        var list = new List<SetupCheck>();
        list.Add(_drives.Count > 0
            ? SetupCheck.Ok("Disc drive: " + string.Join(", ", _drives.Select(d => d.Letter)), _drives.Any(d => d.Label.Length > 0) ? "A disc is in: " + string.Join(", ", _drives.Where(d => d.Label.Length > 0).Select(d => d.Label)) : "No disc in it right now.")
            : SetupCheck.Bad("No disc drive is plugged in", "A USB Blu-ray drive (about £60-£100) reads DVDs and Blu-rays. 4K UHD discs need particular drive models that MakeMKV can read: check before buying if any of your discs are 4K."));

        if (_makemkv == null)
            list.Add(SetupCheck.Bad("MakeMKV isn't installed", "It copies the film off the disc untouched (free while it is in beta, as it has been for years).")
                .Open("Open makemkv.com", MakeMkvDownload)
                .Walk("Download MakeMKV for Windows from makemkv.com and install it.", "Press Check again here."));
        else if (_blocker != null)
            list.Add(SetupCheck.Bad("MakeMKV needs its beta key", _blocker)
                .Open("Open the beta key page", BetaKeyPage)
                .Walk("Open the beta key page (the button) and copy the key in the first post.", "Open MakeMKV, then Help > Register.", "Paste the key and press OK.", "Press Check again here."));
        else list.Add(SetupCheck.Ok("MakeMKV is installed" + (_makemkvAnswered ? " and answers" : ""), _makemkv));

        if (_movies.Length == 0 || !Directory.Exists(_movies))
            list.Add(SetupCheck.Bad("Pick the films folder", "The folder Jellyfin's Movies library reads; each film goes in its own \"Title (Year)\" folder there.")
                .Do("Pick it...", _ =>
                {
                    var d = new Microsoft.Win32.OpenFolderDialog { Title = "Jellyfin's films folder (its Movies library)" };
                    if (d.ShowDialog() != true) return Task.FromResult<string?>(null);
                    var cfg = _m.Settings;
                    cfg.MoviesFolder = d.FolderName;
                    cfg.Save();
                    return Task.FromResult<string?>(null);
                }, primary: true));
        else list.Add(SetupCheck.Ok("Films go to " + _movies, "Rips are made in " + _m.Settings.Work + " first, then moved in."));

        if (_free is long free)
            list.Add(free < 60L << 30
                ? SetupCheck.Warn($"Only {KitUi.Size(free)} free on {Path.GetPathRoot(_m.Settings.Work)}", "A Blu-ray rip is 20-40 GB, and it is made before it moves into the library.")
                : SetupCheck.Ok($"{KitUi.Size(free)} free for rips"));

        list.Add(SetupCheck.Info("Jellyfin is asked to look for each new film", "That needs the Jellyfin key on HashBoard's Media page; Jellyfin also notices new files by itself."));

        list.Add(_handbrake != null
            ? SetupCheck.Ok("HandBrake is installed", "Turn on \"make each film smaller\" on the Discs page if you want rips of a few GB instead of 20-40 GB.")
            : SetupCheck.Info("HandBrake isn't installed (optional)", "Only needed to make films smaller after ripping.").Open("Get HandBrake", HandBrakeDownload));
        return list;
    }
}
