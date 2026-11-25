using System.IO;
using System.Windows;
using HashBoard.Kit;

namespace HashBoard.Discs;

/// <summary>
/// The discs module's part of HashBoard's screen check: a made-up drive and a stand-in for MakeMKV (a script printing
/// MakeMKV's robot output and writing a small file as the "film"), inside the test data folder. No real drive, disc
/// or MakeMKV is touched.
/// </summary>
static class DiscsScreenCheck
{
    public static void Run(ModuleCheck c, DiscsModule m)
    {
        var root = Path.Combine(Board.Host.DataDir, "discs-fake");
        var movies = Directory.CreateDirectory(Path.Combine(root, "Movies")).FullName;
        var fake = Path.Combine(root, "makemkvcon64.cmd");
        File.WriteAllText(fake, string.Join("\r\n",
            "@echo off",
            "echo %* | find \" mkv \" >nul && goto rip",
            "echo %* | find \"disc:9999\" >nul && goto drives",
            "echo CINFO:2,0,\"Terminator 2: Judgment Day\"",
            "echo CINFO:32,0,\"TERMINATOR_2\"",
            "echo TINFO:0,2,0,\"Terminator 2\"",
            "echo TINFO:0,8,0,\"34\"",
            "echo TINFO:0,9,0,\"2:16:51\"",
            "echo TINFO:0,11,0,\"31876243456\"",
            "echo TINFO:0,16,0,\"00800.mpls\"",
            "echo TINFO:1,9,0,\"0:04:10\"",
            "echo TINFO:1,11,0,\"912345678\"",
            "echo TINFO:2,9,0,\"2:16:51\"",
            "echo TINFO:2,11,0,\"29000000000\"",
            "exit /b 0",
            ":drives",
            "echo DRV:0,2,999,12,\"BD-RE TEST DRIVE\",\"TERMINATOR_2\",\"Z:\"",
            "echo DRV:1,256,999,0,\"\",\"\",\"\"",
            "exit /b 0",
            ":rip",
            // the folder is the last argument (cmd also splits arguments at "=", so count from the end)
            "set last=",
            ":next",
            "if \"%~1\"==\"\" goto got",
            "set \"last=%~1\"",
            "shift",
            "goto next",
            ":got",
            "echo PRGV:0,0,65536",
            "echo PRGV:32768,32768,65536",
            "echo the film> \"%last%\\title_t00.mkv\"",
            "echo MSG:5005,0,1,\"Copy complete. 1 titles saved.\",\"Copy complete. %%1 titles saved.\",\"1\"",
            "exit /b 0", ""));
        new DiscSettings { MoviesFolder = movies, WorkFolder = Path.Combine(root, "work"), MakeMkvPath = fake, EjectWhenDone = true }.Save();
        var drivesWas = DiscsModule.PhysicalDrives;
        DiscsModule.PhysicalDrives = () => new() { ("Z:", "TERMINATOR_2") };
        try
        {
            var added = c.IsAdded("discs") ? null : c.AddModule("discs");
            c.Check("discs: the module adds (its page in the sidebar) and starts" + (added != null ? ": " + added : ""), added == null && c.IsAdded("discs") && c.NavShown("discs") && m.Ripper != null);
            c.Navigate("discs"); c.Pump(Task.Delay(300));
            var page = (DiscsPage)c.Page("discs")!;
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Check("discs: the drive and its disc show, with Read this disc", page.DrivesPanel.Children.Count == 1);

            var read = page.ReadDisc("Z:"); c.Pump(read);
            c.Check("discs: reading the disc lists its titles and picks the longest (the film), named from the disc",
                page.DiscCard.Visibility == Visibility.Visible && page.TitlesPanel.Children.Count == 3 && page.NameBox.Text == "Terminator 2: Judgment Day");
            page.YearBox.Text = "1991"; c.Pump(Task.Delay(100));
            c.Check("discs: it says where the film will go, named for Jellyfin: " + page.TargetText.Text,
                page.TargetText.Text.Contains(Path.Combine(movies, "Terminator 2 - Judgment Day (1991)", "Terminator 2 - Judgment Day (1991).mkv")));
            c.Shot("40-discs-read");

            var err = page.StartRip();
            c.Check("discs: ripping starts" + (err != null ? ": " + err : ""), err == null && m.Ripper.Running && m.Busy);
            c.Check("discs: while it rips, the busy guard keeps the PC awake (the screen may sleep)", m.BusySigns(DateTime.Now).Single() is { NeedsScreen: false } s && s.Reason.Contains("Terminator"));
            for (int i = 0; i < 40 && m.Ripper.Running; i++) { c.Pump(Task.Delay(250)); m.Ripper.Poll(m.Settings); }
            var target = Path.Combine(movies, "Terminator 2 - Judgment Day (1991)", "Terminator 2 - Judgment Day (1991).mkv");
            var job = m.Ripper.Jobs.Last();
            c.Check("discs: the film lands in the films folder as \"Title (Year)/Title (Year).mkv\", and the work folder is cleaned up: " + job.Detail,
                job.State == RipState.Done && File.Exists(target) && !Directory.Exists(job.WorkDir));
            var task = m.Tasks(DateTime.Now).Single();
            c.Check("discs: Running now (the phone) says how it ended", task is { Running: false, Failed: false, Fraction: 1.0 } && task.Name.Contains("1991"));
            page.Refresh(); c.Pump(Task.Delay(200));
            c.Check("discs: it shows under Ripped lately", page.RecentPanel.Children.Count == 1);
            c.Shot("41-discs-done");

            var again = page.ReadDisc("Z:"); c.Pump(again);
            var dup = page.StartRip("Terminator 2: Judgment Day", 1991);
            c.Check("discs: a film already in the library isn't ripped again: " + dup, dup?.Contains("in the library already") == true);

            var status = c.Hb(new[] { "discs", "status" });
            c.Check("discs: hb discs status says what the drive and the last rip did: " + status.Text.Split('\n')[0], status.Code == 0 && status.Text.Contains("Z:") && status.Text.Contains("Terminator"));

            var guide = (DiscsGuide)((IModuleSetup)m).SetupGuides().Single();
            var refresh = guide.RefreshAsync(); c.Pump(refresh);
            var checks = guide.Checks();
            c.Check("discs setup: the drive, MakeMKV, the films folder and room to rip are checked (HandBrake is optional)",
                checks.Count >= 5 && checks[0].State == CheckState.Ok && checks[1].State == CheckState.Ok && !guide.NeedsAttention);
            var w = c.OpenSetupPretend(guide); c.Pump(Task.Delay(300));
            if (w.Content is FrameworkElement fe) c.ShotOf(fe, "42-discs-setup");
            w.Close();
        }
        finally { DiscsModule.PhysicalDrives = drivesWas; }
    }
}
