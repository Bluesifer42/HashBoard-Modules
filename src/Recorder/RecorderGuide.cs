using System.IO;
using HashBoard.Kit;

namespace HashBoard.Recorder;

/// <summary>Recorder setup: ffmpeg, its encoder and capture, the screens as they'll be recorded, the folder, the hotkeys.</summary>
public sealed class RecorderGuide : SetupGuide
{
    readonly RecorderModule _m;
    string? _ffmpeg;
    FfmpegCaps? _caps;
    List<ScreenInfo> _screens = new();
    long? _free;
    string _folder = "";

    public RecorderGuide(RecorderModule m) => _m = m;

    public override string Id => RecorderInfo.Id;
    public override string Title => "Recorder setup";
    public override string Intro => "Screen recording with ffmpeg: a free program that captures the screen and encodes the video, on the graphics card when there is one. "
        + "Nothing here needs admin rights, and nothing leaves this PC: recordings are files in a folder of yours.";

    public override async Task RefreshAsync()
    {
        _m.ReloadSettings();
        var cfg = _m.Settings;
        _ffmpeg = Ffmpeg.Find(cfg.FfmpegPath);
        Ffmpeg.Forget();
        _caps = _ffmpeg != null ? await Task.Run(() => Ffmpeg.Caps(_ffmpeg)) : null;
        await _m.ProbeAsync(force: true);
        _m.ForgetScreens();
        _screens = _m.ScreensNow();
        _folder = cfg.RecordingsFolder;
        try { _free = Directory.Exists(_folder) || Directory.Exists(Path.GetPathRoot(_folder)) ? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(_folder))!).AvailableFreeSpace : null; }
        catch (Exception) { _free = null; }
        CheckedAt = DateTime.Now;
    }

    public override IReadOnlyList<SetupCheck> Checks()
    {
        var list = new List<SetupCheck>();
        if (_ffmpeg == null)
            list.Add(SetupCheck.Bad("ffmpeg isn't installed", "The Recorder is a controller round ffmpeg, which does the capturing and encoding. Put it in C:\\ffmpeg\\bin (or anywhere on the PATH), or pick its path on the Recorder page.")
                .Open("Open the ffmpeg downloads", Ffmpeg.DownloadPage)
                .Walk("Download the \"essentials\" build (a zip) from gyan.dev.", "Unzip it so that ffmpeg.exe is at C:\\ffmpeg\\bin\\ffmpeg.exe.", "Press Check again here."));
        else if (_caps == null)
            list.Add(SetupCheck.Bad("ffmpeg didn't answer", _ffmpeg + " is there but didn't run. Pick another copy on the Recorder page."));
        else
        {
            list.Add(SetupCheck.Ok($"ffmpeg {_caps.Version} is installed", _ffmpeg));
            list.Add(_caps.Encoder switch
            {
                "h264_nvenc" => SetupCheck.Ok("Encoding on the NVIDIA graphics card (NVENC)", "Recording costs almost nothing: the card encodes while you work."),
                "h264_qsv" => SetupCheck.Ok("Encoding on the Intel graphics chip (Quick Sync)"),
                "libx264" => SetupCheck.Warn("Encoding in software (x264)", "It works, but uses the CPU. This ffmpeg has no NVENC or Quick Sync encoder, or the PC has no card for them."),
                _ => SetupCheck.Bad("This ffmpeg has no H.264 encoder", "Get the \"essentials\" build from gyan.dev; it has them all."),
            });
            list.Add(_caps.Ddagrab
                ? SetupCheck.Ok("Fast screen capture (the Desktop Duplication API)", "Each screen is read straight from the graphics card." + (_caps.Gdigrab ? " Turned (portrait) screens and areas across screens use GDI capture instead." : ""))
                : _caps.Gdigrab ? SetupCheck.Warn("Only GDI screen capture", "It works for anything, at a lower frame rate. A newer ffmpeg (gyan.dev) has the fast capture too.")
                : SetupCheck.Bad("This ffmpeg can't capture the screen", "It has neither ddagrab nor gdigrab. Get the \"essentials\" build from gyan.dev."));
        }

        if (_screens.Count == 0) list.Add(SetupCheck.Bad("No screen was found"));
        else list.Add(SetupCheck.Ok($"{_screens.Count} screen{(_screens.Count == 1 ? "" : "s")}: " + string.Join("; ", _screens.Select(s => s.Describe())),
            _caps == null ? "" : string.Join(" ", _screens.Select(s => $"{s.Name}: {RecorderModule.CaptureWord(s, _caps)}."))
            + (_m.Map != null ? " The probe looked at the card's outputs " + RecorderPage.When(_m.Map.At, DateTime.Now) + ": " + string.Join("; ", _m.Map.Notes) + "." : "")));

        list.Add(Directory.Exists(_folder)
            ? SetupCheck.Ok("Recordings go to " + _folder, _free is long f ? $"{KitUi.Size(f)} free. An hour of a 1080p screen is about 2-4 GB at \"better\" quality." : "")
            : SetupCheck.Info("Recordings will go to " + _folder, "The folder is made with the first recording. Pick another on the Recorder page."));
        if (_free is long free && free < 5L << 30) list.Add(SetupCheck.Warn($"Only {KitUi.Size(free)} free on {Path.GetPathRoot(_folder)}", "A recording stops when the drive is nearly full."));

        var cfg = _m.Settings;
        list.Add(!cfg.Hotkeys ? SetupCheck.Info("Hotkeys are off", "Switch them on on the Recorder page to start, stop and mark from any app.")
            : _m.Hotkeys.Problem is string p ? SetupCheck.Warn("A hotkey couldn't be set", p + " Change it on the Recorder page.")
            : SetupCheck.Ok($"Hotkeys: {cfg.RecordHotkey} starts and stops, {cfg.MarkHotkey} drops a mark", "They work from any app."));

        list.Add(SetupCheck.Info("Agents can record too", "hb record start screen:2 --for 10m, then hb record stop, which prints the file's path. hb record help lists the rest."));
        return list;
    }
}
