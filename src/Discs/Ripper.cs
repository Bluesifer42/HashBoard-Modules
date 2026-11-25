using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using HashBoard.Kit;

namespace HashBoard.Discs;

/// <summary>The discs module's settings (in HashBoard's data folder, modules\discs\settings.json).</summary>
public sealed class DiscSettings
{
    /// <summary>Jellyfin's films folder. Blank = F:\Media\Movies if it's there.</summary>
    public string MoviesFolder { get; set; } = "";
    /// <summary>Where a rip is made before it goes into the library. Blank = a folder on the films folder's drive.</summary>
    public string WorkFolder { get; set; } = "";
    /// <summary>makemkvcon64.exe. Blank = where MakeMKV installs it.</summary>
    public string MakeMkvPath { get; set; } = "";
    public string HandBrakePath { get; set; } = "";
    /// <summary>Make the film smaller with HandBrake after ripping (slower; the disc's own copy is 20-40 GB).</summary>
    public bool Shrink { get; set; }
    public string ShrinkPreset { get; set; } = "H.265 MKV 1080p30";
    public bool EjectWhenDone { get; set; } = true;
    /// <summary>A new disc is read and ripped by itself, named from the disc (for feeding a collection through).</summary>
    public bool RipWithoutAsking { get; set; }

    public static string Path => System.IO.Path.Combine(Board.Host.DataFolder("discs"), "settings.json");
    public static DiscSettings Load() => KitJson.Load<DiscSettings>(Path);
    public void Save() { try { KitJson.Save(Path, this); } catch (Exception ex) { Board.Host.Log("discs: settings save failed: " + ex.Message); } }

    public string Movies => MoviesFolder.Trim().Length > 0 ? MoviesFolder.Trim() : Directory.Exists(@"F:\Media\Movies") ? @"F:\Media\Movies" : "";
    public string Work => WorkFolder.Trim().Length > 0 ? WorkFolder.Trim()
        : Movies.Length > 0 ? System.IO.Path.Combine(System.IO.Path.GetPathRoot(Movies)!, ".hashboard-rips") : System.IO.Path.Combine(System.IO.Path.GetTempPath(), "hashboard-rips");

    public string? MakeMkv => FirstThere(MakeMkvPath,
        @"C:\Program Files (x86)\MakeMKV\makemkvcon64.exe", @"C:\Program Files\MakeMKV\makemkvcon64.exe", @"C:\Program Files (x86)\MakeMKV\makemkvcon.exe");
    public string? HandBrake => FirstThere(HandBrakePath, @"C:\Program Files\HandBrake\HandBrakeCLI.exe", @"C:\Program Files (x86)\HandBrake\HandBrakeCLI.exe");

    static string? FirstThere(string chosen, params string[] places) =>
        chosen.Trim().Length > 0 ? (File.Exists(chosen.Trim()) ? chosen.Trim() : null) : places.FirstOrDefault(File.Exists);
}

public enum RipState { Ripping, Shrinking, Done, Failed, Stopped }

/// <summary>One disc being (or having been) ripped. Kept on disk so a rip carries on, and is picked up again, across a HashBoard restart.</summary>
public sealed class RipJob
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    public string Letter { get; set; } = "";
    public int DriveIndex { get; set; }
    public string Label { get; set; } = "";
    public int Title { get; set; }
    public string Name { get; set; } = "";
    public int? Year { get; set; }
    public long Bytes { get; set; }
    public RipState State { get; set; } = RipState.Ripping;
    public double? Fraction { get; set; }
    public string Detail { get; set; } = "";
    public DateTime Started { get; set; } = DateTime.Now;
    public DateTime? Ended { get; set; }
    public string Log { get; set; } = "";
    public string WorkDir { get; set; } = "";
    public int Pid { get; set; }
    public DateTime ProcessStarted { get; set; }
    public string Output { get; set; } = "";
    public string Error { get; set; } = "";

    public string LibraryName => MakeMkv.LibraryName(Name, Year);
}

/// <summary>
/// Runs MakeMKV (and HandBrake, when shrinking) as programs of their own with their output in a log file, the same
/// way the OF downloads run: they carry on if HashBoard restarts, and HashBoard reads their progress back from the log.
/// </summary>
public sealed class Ripper
{
    readonly List<RipJob> _jobs;
    Process? _proc;
    static string JobsPath => Path.Combine(Board.Host.DataFolder("discs"), "jobs.json");

    public Ripper() => _jobs = KitJson.Load<List<RipJob>>(JobsPath);

    public IReadOnlyList<RipJob> Jobs => _jobs;
    public RipJob? Current => _jobs.LastOrDefault(j => j.State is RipState.Ripping or RipState.Shrinking);
    public bool Running => Current != null;
    public event Action<RipJob>? Finished;

    void Save() { try { KitJson.Save(JobsPath, _jobs.TakeLast(50).ToList()); } catch (Exception ex) { Board.Host.Log("discs: jobs save failed: " + ex.Message); } }

    /// <summary>Picks up a rip that was going when HashBoard closed (or notes that it ended meanwhile).</summary>
    public void Resume()
    {
        if (Current is not { } j) return;
        try
        {
            var p = Process.GetProcessById(j.Pid);
            if (Math.Abs((p.StartTime - j.ProcessStarted).TotalSeconds) < 2) { _proc = p; return; }
        }
        catch (Exception) { }
        _proc = null;     // it ended while HashBoard was closed: Poll reads how from its log
    }

    /// <summary>Starts ripping a title. Null, or why it can't.</summary>
    public string? Start(DiscSettings cfg, DiscDrive drive, DiscTitle title, string name, int? year)
    {
        if (Running) return "A disc is being ripped already.";
        if (cfg.MakeMkv is not string mk) return "MakeMKV isn't installed (the setup has the link).";
        if (cfg.Movies.Length == 0 || !Directory.Exists(cfg.Movies)) return "Pick the films folder first (Jellyfin's Movies library).";
        var job = new RipJob { Letter = drive.Letter, DriveIndex = drive.Index, Label = drive.DiscLabel, Title = title.Index, Name = name.Trim(), Year = year, Bytes = title.Bytes };
        if (File.Exists(Target(cfg, job))) return $"{job.LibraryName} is in the library already.";
        job.WorkDir = Path.Combine(cfg.Work, job.Id);
        try { Directory.CreateDirectory(job.WorkDir); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Couldn't make {job.WorkDir}: {ex.Message}"; }
        if (FreeBytes(job.WorkDir) is long free && title.Bytes > 0 && free < title.Bytes + (2L << 30))
            return $"There isn't room: the film is about {KitUi.Size(title.Bytes)} and {Path.GetPathRoot(job.WorkDir)} has {KitUi.Size(free)} free.";
        job.Log = Path.Combine(job.WorkDir, "makemkv.log");
        var err = Launch(job, mk, MakeMkv.RipArgs(drive.Index, title.Index, job.WorkDir));
        if (err != null) return err;
        job.Detail = "starting";
        _jobs.Add(job);
        Save();
        Board.Host.Log($"discs: ripping title {title.Index} of {drive.Letter} as \"{job.LibraryName}\"");
        return null;
    }

    string? Launch(RipJob job, string exe, string args)
    {
        // Everything inside double quotes for cmd; a path holding " or % can't be passed safely.
        if (new[] { exe, job.Log, job.WorkDir }.Any(a => a.Contains('"') || a.Contains('%'))) return "A folder name contains \" or %, which can't be passed safely. Rename it first.";
        var inner = $"\"{exe}\" {args} > \"{job.Log}\" 2>&1";
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/d /s /c \"{inner}\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = job.WorkDir };
        try
        {
            var p = Process.Start(psi);
            if (p == null) return "Windows didn't start it.";
            _proc = p;
            job.Pid = p.Id;
            job.ProcessStarted = p.StartTime;
            return null;
        }
        catch (Exception ex) { return "It couldn't be started: " + ex.Message; }
    }

    public void Stop()
    {
        if (Current is not { } j) return;
        try { _proc?.Kill(entireProcessTree: true); } catch (Exception ex) { Board.Host.Log("discs: stop: " + ex.Message); }
        _proc = null;
        j.State = RipState.Stopped;
        j.Ended = DateTime.Now;
        j.Detail = "stopped";
        Save();
        TryDelete(j.WorkDir);
    }

    static bool Exited(Process? p) { try { return p == null || p.HasExited; } catch { return true; } }

    /// <summary>Reads the progress and moves the job on when its program has ended. Call every few seconds.</summary>
    public void Poll(DiscSettings cfg)
    {
        if (Current is not { } j) return;
        var tail = Tail(j.Log);
        if (j.State == RipState.Ripping)
        {
            var progress = tail.Select(MakeMkv.Progress).LastOrDefault(p => p != null);
            if (progress != null) { j.Fraction = progress; j.Detail = $"{progress * 100:0}% ripped"; }
        }
        else if (Regex.Matches(string.Join("\n", tail.TakeLast(5)), @"(\d+(?:\.\d+)?) %").LastOrDefault() is { } m && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var pct))
        {
            j.Fraction = pct / 100; j.Detail = $"{pct:0}% made smaller";
        }
        if (!Exited(_proc)) return;
        int? code = null;
        try { code = _proc?.ExitCode; } catch (Exception) { }
        _proc = null;

        if (j.State == RipState.Ripping)
        {
            var messages = tail.Select(MakeMkv.Message).OfType<string>().ToList();
            var mkv = Directory.Exists(j.WorkDir) ? new DirectoryInfo(j.WorkDir).EnumerateFiles("*.mkv").OrderByDescending(f => f.Length).FirstOrDefault() : null;
            bool saved = messages.Any(m => Regex.IsMatch(m, @"\b1 titles? saved", RegexOptions.IgnoreCase)) || (code == 0 && mkv != null);
            if (!saved || mkv == null)
            {
                Fail(j, MakeMkv.Blocker(messages) ?? messages.LastOrDefault(m => m.Length > 0) ?? $"MakeMKV stopped (code {code?.ToString() ?? "unknown"}) without saving the film.");
                return;
            }
            if (cfg.Shrink && cfg.HandBrake is string hb)
            {
                j.State = RipState.Shrinking;
                j.Fraction = 0;
                j.Detail = "making it smaller";
                var small = Path.Combine(j.WorkDir, "smaller.mkv");
                j.Log = Path.Combine(j.WorkDir, "handbrake.log");
                var err = Launch(j, hb, $"-i \"{mkv.FullName}\" -o \"{small}\" --preset \"{cfg.ShrinkPreset}\" --all-audio --all-subtitles");
                if (err != null) Fail(j, err); else Save();
                return;
            }
            Finish(cfg, j, mkv.FullName);
            return;
        }
        // Shrinking ended.
        var smaller = Path.Combine(j.WorkDir, "smaller.mkv");
        if (File.Exists(smaller) && new FileInfo(smaller).Length > 0 && code is null or 0) Finish(cfg, j, smaller);
        else Fail(j, "HandBrake stopped without finishing" + (code is int c ? $" (code {c})" : "") + ". The rip is kept in " + j.WorkDir + ".", keepWork: true);
    }

    public static string Target(DiscSettings cfg, RipJob j) => Path.Combine(cfg.Movies, j.LibraryName, j.LibraryName + ".mkv");

    void Finish(DiscSettings cfg, RipJob j, string file)
    {
        var target = Target(cfg, j);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (File.Exists(target)) { Fail(j, $"{target} appeared meanwhile; the rip is kept in {j.WorkDir}.", keepWork: true); return; }
            File.Move(file, target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Fail(j, $"It couldn't go into the library: {ex.Message}. The rip is kept in {j.WorkDir}.", keepWork: true); return; }
        j.State = RipState.Done;
        j.Fraction = 1;
        j.Output = target;
        j.Ended = DateTime.Now;
        j.Detail = $"in the library ({KitUi.Size(new FileInfo(target).Length)})";
        Save();
        TryDelete(j.WorkDir);
        Board.Host.Log($"discs: \"{j.LibraryName}\" is in the library");
        Finished?.Invoke(j);
    }

    void Fail(RipJob j, string why, bool keepWork = false)
    {
        j.State = RipState.Failed;
        j.Error = why;
        j.Detail = why;
        j.Ended = DateTime.Now;
        Save();
        if (!keepWork) TryDelete(j.WorkDir);
        Board.Host.Log($"discs: the rip of \"{j.LibraryName}\" didn't finish");
        Finished?.Invoke(j);
    }

    static void TryDelete(string dir)
    {
        try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch (Exception) { }
    }

    /// <summary>The last lines of a log (the end of the file only: rips write a lot).</summary>
    public static List<string> Tail(string path, int bytes = 16 * 1024)
    {
        try
        {
            if (!File.Exists(path)) return new();
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            fs.Seek(Math.Max(0, fs.Length - bytes), SeekOrigin.Begin);
            var buf = new byte[Math.Min(bytes, fs.Length)];
            int n = fs.Read(buf, 0, buf.Length);
            return Encoding.UTF8.GetString(buf, 0, n).Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToList();
        }
        catch (IOException) { return new(); }
    }

    static long? FreeBytes(string dir)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace; } catch (Exception) { return null; }
    }

    /// <summary>Runs MakeMKV and waits for it (reading a disc, listing drives). Its output lines, or null when it didn't finish in time.</summary>
    public static async Task<List<string>?> RunAsync(string exe, string args, int timeoutMs)
    {
        try
        {
            using var p = new Process { StartInfo = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            p.Start();
            var output = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            var done = await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(timeoutMs));
            if (!p.HasExited) { try { p.Kill(true); } catch { } return null; }
            return (await output).Replace("\r", "").Split('\n').Where(l => l.Length > 0).ToList();
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    // ------------------------------------------------------------------ the drive door

    [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
    static extern int mciSendStringW(string command, StringBuilder? returnValue, int returnLength, IntPtr callback);

    /// <summary>Opens a drive's tray (E:), so the next disc can go in.</summary>
    public static bool Eject(string letter)
    {
        if (Board.Host.ScreenCheck) return true;
        var drive = letter.TrimEnd('\\', ':') + ":";
        try
        {
            if (mciSendStringW($"open {drive} type cdaudio alias hbdisc", null, 0, IntPtr.Zero) != 0) return false;
            int r = mciSendStringW("set hbdisc door open", null, 0, IntPtr.Zero);
            mciSendStringW("close hbdisc", null, 0, IntPtr.Zero);
            return r == 0;
        }
        catch (Exception) { return false; }
    }
}
