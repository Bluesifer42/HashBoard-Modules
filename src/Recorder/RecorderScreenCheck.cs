using System.IO;
using System.Windows;
using HashBoard.Kit;

namespace HashBoard.Recorder;

/// <summary>
/// The Recorder's part of HashBoard's screen check: two pretend screens (one turned, like a portrait monitor) and a
/// stand-in for ffmpeg (a script that answers its lists, writes a small "video" and waits for the 'q' that stops it),
/// inside the test data folder. The real screens are never captured, no hotkey is registered, and night mode is left alone.
/// </summary>
static class RecorderScreenCheck
{
    public static void Run(ModuleCheck c, RecorderModule m)
    {
        var root = Directory.CreateDirectory(Path.Combine(Board.Host.DataDir, "record-fake")).FullName;
        var outDir = Path.Combine(root, "recordings");
        var fake = Path.Combine(root, "ffmpeg.cmd");
        File.WriteAllText(fake, string.Join("\r\n",
            "@echo off",
            "set \"mode=\"",
            "set \"last=\"",
            "set \"input=\"",
            "set \"grab=\"",
            ":next",
            "if \"%~1\"==\"\" goto run",
            "if \"%~1\"==\"-version\" set mode=version",
            "if \"%~1\"==\"-filters\" set mode=filters",
            "if \"%~1\"==\"-devices\" set mode=devices",
            "if \"%~1\"==\"-encoders\" set mode=encoders",
            "if \"%~1\"==\"-progress\" set mode=record",
            "if \"%~1\"==\"copy\" set mode=remux",
            "if \"%~1\"==\"-ss\" set mode=clip",
            "if defined grab (set \"input=%~1\" & set \"grab=\")",
            "if \"%~1\"==\"-i\" set grab=1",
            "set \"last=%~1\"",
            "shift",
            "goto next",
            ":run",
            "if \"%mode%\"==\"version\" (echo ffmpeg version 8.1-pretend Copyright 2000-2026 the FFmpeg developers & exit /b 0)",
            "if \"%mode%\"==\"filters\" (echo  ..FV....... ddagrab           Grab Windows Desktop images using Desktop Duplication API & exit /b 0)",
            "if \"%mode%\"==\"devices\" (echo  D  gdigrab         GDI API Windows frame grabber & exit /b 0)",
            "if \"%mode%\"==\"encoders\" (echo  V....D h264_nvenc           NVIDIA NVENC H.264 encoder & echo  V..... libx264              libx264 H.264 & exit /b 0)",
            "if \"%mode%\"==\"record\" goto record",
            "if \"%mode%\"==\"remux\" (copy /y \"%input%\" \"%last%\" >nul & exit /b 0)",
            "if \"%mode%\"==\"clip\" (copy /y \"%input%\" \"%last%\" >nul & exit /b 0)",
            "exit /b 1",
            ":record",
            "echo out_time_us=1500000",
            "echo total_size=20480",
            "(for /l %%i in (1,1,2000) do @echo pretend video data) > \"%last%\"",
            "set /p q=",
            "echo out_time_us=3000000",
            "exit /b 0", ""));
        new RecorderSettings { FfmpegPath = fake, Folder = outDir, Target = "screen:1", Hotkeys = true, MaxMinutes = 10 }.Save();
        Ffmpeg.Forget();
        var screensWas = Screens.Source;
        var windowsWas = DesktopWindows.Source;
        var grabWas = CaptureProbe.Grab;
        // Two pretend screens, like this laptop's: the card's capture opens only output 1, which is the portrait
        // monitor, sideways. The pretend grabs give each screen its own pattern, and output 1 that pattern turned.
        Screens.Source = () => new()
        {
            new ScreenInfo(1, @"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), true),
            new ScreenInfo(2, @"\\.\DISPLAY5", new PixelRect(1920, -854, 1080, 1920), false),
        };
        static byte[] Pattern(int w, int h, int seed) => Enumerable.Range(0, w * h).Select(i => (byte)((i * 37 + seed * 11 + (i / w) * 5) % 256)).ToArray();
        var portrait = Pattern(CaptureProbe.H, CaptureProbe.W, 2);                       // 36 wide, 64 tall, as the screenshot of screen 2 comes
        CaptureProbe.Grab = (_, args) =>
        {
            var text = string.Join(" ", args);
            if (text.Contains("gdigrab")) return text.Contains("-offset_x 1920") ? portrait : Pattern(CaptureProbe.W, CaptureProbe.H, 1);
            if (text.Contains("ddagrab=output_idx=1") && text.Contains("dx:0")) return CaptureProbe.Rotate(portrait, CaptureProbe.H, CaptureProbe.W, clockwise: false);   // turned back clockwise = upright
            return null;
        };
        if (File.Exists(CaptureMap.Path)) File.Delete(CaptureMap.Path);
        DesktopWindows.Source = () => new() { new WindowInfo(new IntPtr(1234), "Pretend browser - Marketeer", "chrome", new PixelRect(100, 100, 1200, 800)) };
        try
        {
            var added = c.IsAdded(RecorderInfo.Id) ? null : c.AddModule(RecorderInfo.Id);
            c.Check("record: the module adds (its page in the sidebar) and starts" + (added != null ? ": " + added : ""), added == null && c.IsAdded(RecorderInfo.Id) && c.NavShown(RecorderInfo.Id) && m.Recorder != null);
            m.ReloadSettings();
            m.ForgetScreens();
            var probe = m.ProbeAsync(force: true); c.Pump(probe);
            c.Check("record: the probe matches the card's outputs to the screens by looking: screen 2 is output 1 turned, screen 1 isn't on the card" + (m.Map != null ? " (" + string.Join("; ", m.Map.Notes) + ")" : ""),
                m.Map is { Entries.Count: 1 } && m.Map.Entries[0] is { Device: @"\\.\DISPLAY5", Adapter: 0, Output: 1, Transpose: 1 } && File.Exists(CaptureMap.Path));
            c.Navigate(RecorderInfo.Id); c.Pump(Task.Delay(300));
            var page = (RecorderPage)c.Page(RecorderInfo.Id)!;
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Check("record: the page offers all screens, each screen, a region and a window", page.TargetChips.Children.Count == 5);
            c.Check("record: it says what Record will take (screen 1, with GDI capture since the card won't open it): " + page.PlanText.Text,
                page.PlanText.Text.Contains("Screen 1") && page.PlanText.Text.Contains("h264_nvenc") && page.PlanText.Text.Contains("GDI"));
            c.Shot("50-record-idle");

            var (plan2, why2) = m.PlanFor("screen:2", "", "", null);
            c.Check("record: the portrait screen is taken off the card and turned upright" + (why2 != null ? ": " + why2 : ""),
                plan2 is { Method: CaptureMethod.Ddagrab, Width: 1080, Height: 1920 } && plan2.Args("x.mp4").Contains("hwdownload,format=bgra,transpose=1") && plan2.Args("x.mp4").Contains("ddagrab=output_idx=1:framerate=30:draw_mouse=1"));
            var (planR, whyR) = m.PlanFor("region", "100,100,301,201", "", null);
            c.Check("record: a region inside screen 1 uses GDI capture at an even size" + (whyR != null ? ": " + whyR : ""), planR is { Method: CaptureMethod.Gdigrab, Width: 300, Height: 200 }
                && planR.Args("x.mp4").Contains("crop=300:200:0:0"));
            var (planR2, whyR2) = m.PlanFor("region", "2000,0,300,200", "", null);
            c.Check("record: a part of the turned screen takes GDI capture too (its offsets would need turning)" + (whyR2 != null ? ": " + whyR2 : ""), planR2 is { Method: CaptureMethod.Gdigrab });
            var (planW, whyW) = m.PlanFor("window", "", "Marketeer", null);
            c.Check("record: a window is found by part of its title" + (whyW != null ? ": " + whyW : ""), planW is { Target.Kind: TargetKind.Window, Width: 1200, Height: 800 });

            var err = page.StartFromPage();
            c.Pump(Task.Delay(800));
            c.Check("record: Record starts a recording" + (err != null ? ": " + err : ""), err == null && m.Recorder.Running && m.Busy);
            c.Check("record: while it records, the busy guard keeps the screen on", m.BusySigns(DateTime.Now).Single() is { NeedsScreen: true } s && s.Reason.Contains("Screen 1"));
            var task = m.Tasks(DateTime.Now).Single();
            c.Check("record: Running now (the phone) shows it with its time so far: " + task.Detail, task.Running && task.Name == "Screen 1" && task.Detail.Contains("0:01"));
            var mark = c.Hb(new[] { "record", "mark", "the bug" });
            m.Hotkeys.Press(1);
            c.Pump(Task.Delay(200));
            c.Check("record: hb record mark and the mark hotkey drop marks: " + mark.Text, mark.Code == 0 && m.Recorder.Current!.Marks.Count == 2 && m.Recorder.Current.Marks[0].Label == "the bug");
            var status = c.Hb(new[] { "record", "status" });
            c.Check("record: hb record status says what's recording: " + status.Text.Split('\n')[0], status.Code == 0 && status.Text.Contains("Recording Screen 1"));
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Shot("51-record-recording");

            var stop = c.Hb(new[] { "record", "stop" });
            c.Pump(Task.Delay(300));
            var job = m.Recorder.Jobs.Last();
            c.Check("record: hb record stop waits for the file and prints its path: " + stop.Text.Replace("\n", " | "),
                stop.Code == 0 && job.State == RecState.Done && stop.Text.Contains(job.File) && File.Exists(job.File) && !File.Exists(job.WorkFile) && job.Marks.Count == 2);
            c.Check("record: the file is named by date, what and the marks are kept: " + Path.GetFileName(job.File), Path.GetFileName(job.File).Contains("Screen 1") && job.Seconds == 3);
            var done = m.Tasks(DateTime.Now).Single();
            c.Check("record: Running now says how it ended", done is { Running: false, Failed: false, Fraction: 1.0 });
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Check("record: it shows under Recordings", page.RowsShown == 1);

            var agent = c.Hb(new[] { "record", "start", "screen:2", "--for", "2m", "--name", "Checkout test" });
            c.Pump(Task.Delay(600));
            var j2 = m.Recorder.Current;
            c.Check("record: an agent starts a recording of screen 2 with its own cap and name: " + agent.Text.Split('\n')[0],
                agent.Code == 0 && j2 is { MaxSeconds: 120, Method: "ddagrab", Width: 1080, Height: 1920 } && j2.File.Contains("Checkout test"));
            var twice = c.Hb(new[] { "record", "start" });
            c.Check("record: a second start is refused while one is going: " + twice.Text, twice.Code != 0 && twice.Text.Contains("already"));
            var stopped = page.StopFromPageAsync(); c.Pump(stopped);
            c.Check("record: Stop on the page finishes it", stopped.Result is { State: RecState.Done } && File.Exists(stopped.Result.File));

            var cut = page.CutAsync(job, "0:00", "0:02"); c.Pump(cut);
            c.Check("record: a clip is cut between two times: " + cut.Result, cut.Result.StartsWith("Cut:") && job.Clips.Count == 1 && File.Exists(job.Clips[0]));
            var badCut = page.CutAsync(job, "0:02", "0:01"); c.Pump(badCut);
            c.Check("record: an end before the start is refused: " + badCut.Result, badCut.Result.Contains("after the start"));
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Shot("52-record-done");

            var list = c.Hb(new[] { "record", "list" });
            c.Check("record: hb record list shows both, newest first", list.Code == 0 && list.Text.Split('\n').Length == 2 && list.Text.Split('\n')[0].Contains("Checkout test"));
            var screens = c.Hb(new[] { "record", "screens" });
            c.Check("record: hb record screens numbers the screens and says how each is captured: " + screens.Text.Replace("\n", " | "),
                screens.Code == 0 && screens.Text.Contains("Screen 1: 1920x1080, main") && screens.Text.Contains("Screen 2: 1080x1920, portrait") && screens.Text.Contains("GDI") && screens.Text.Contains("card 0 output 1, turned upright"));
            var keys = page.SetHotkeys("Ctrl+Alt+F7", "Ctrl+Alt+F8");
            c.Check("record: hotkeys can be changed on the page" + (keys != null ? ": " + keys : ""), keys == null && m.Settings.RecordHotkey == "Ctrl+Alt+F7");
            var badKeys = page.SetHotkeys("Q", "Ctrl+Alt+F8");
            c.Check("record: a bare letter can't be a hotkey: " + badKeys, badKeys != null && badKeys.Contains("can't be a hotkey"));

            var guide = (RecorderGuide)((IModuleSetup)m).SetupGuides().Single();
            var refresh = guide.RefreshAsync(); c.Pump(refresh);
            var checks = guide.Checks();
            c.Check("record setup: ffmpeg, its encoder and capture, the screens, the folder and the hotkeys are checked",
                checks.Count >= 7 && checks[0].State == CheckState.Ok && checks[1].Title.Contains("NVENC") && checks[2].State == CheckState.Ok && !guide.NeedsAttention);
            var w = c.OpenSetupPretend(guide); c.Pump(Task.Delay(300));
            if (w.Content is FrameworkElement fe) c.ShotOf(fe, "53-record-setup");
            w.Close();
        }
        finally { Screens.Source = screensWas; DesktopWindows.Source = windowsWas; CaptureProbe.Grab = grabWas; m.ForgetScreens(); }
    }
}
