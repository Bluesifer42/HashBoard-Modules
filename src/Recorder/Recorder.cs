using System.Diagnostics;
using System.IO;
using HashBoard.Kit;

namespace HashBoard.Recorder;

public enum RecState { Recording, Finishing, Done, Failed }

/// <summary>A mark the owner (or an agent) dropped while recording: a time in the recording and a word or two.</summary>
public sealed class Mark
{
    public double Seconds { get; set; }
    public string Label { get; set; } = "";
    public TimeSpan At => TimeSpan.FromSeconds(Seconds);
}

/// <summary>One recording, kept on disk (recordings.json) so it is picked up again after a HashBoard restart.</summary>
public sealed class Recording
{
    public string Id { get; set; } = DateTime.Now.ToString("yyyyMMdd-HHmmss");
    /// <summary>The finished file.</summary>
    public string File { get; set; } = "";
    /// <summary>The fragmented file written while recording (turned into File when it stops).</summary>
    public string WorkFile { get; set; } = "";
    public string What { get; set; } = "";
    public string Short { get; set; } = "";
    public string Method { get; set; } = "";
    public string Encoder { get; set; } = "";
    public int Width { get; set; }
    public int Height { get; set; }
    public int FrameRate { get; set; }
    public RecState State { get; set; } = RecState.Recording;
    public DateTime Started { get; set; } = DateTime.Now;
    public DateTime? Ended { get; set; }
    /// <summary>Seconds recorded (ffmpeg's count while it runs; the file's length once it has stopped).</summary>
    public double Seconds { get; set; }
    public long Bytes { get; set; }
    public int MaxSeconds { get; set; }
    public string Error { get; set; } = "";
    public string Caller { get; set; } = "";
    public string Project { get; set; } = "";
    public List<Mark> Marks { get; set; } = new();
    public int Pid { get; set; }
    public DateTime ProcessStarted { get; set; }
    /// <summary>Night mode was switched off for this recording (and goes back on after).</summary>
    public bool NightLifted { get; set; }
    /// <summary>Clips cut from it (their files).</summary>
    public List<string> Clips { get; set; } = new();
    /// <summary>The card's capture refused to open, so it was started again with GDI capture.</summary>
    public bool FellBack { get; set; }

    /// <summary>The plan it runs on (only while it records; not kept on disk).</summary>
    [System.Text.Json.Serialization.JsonIgnore] public CapturePlan? Plan { get; set; }

    public TimeSpan Length => TimeSpan.FromSeconds(Seconds);
    public string Name => Path.GetFileNameWithoutExtension(File);
    public bool Exists => File.Length > 0 && System.IO.File.Exists(File);
}

/// <summary>
/// Runs ffmpeg as a program of its own: it keeps recording if HashBoard restarts (the file is fragmented MP4, so even
/// a crash leaves something that plays), and HashBoard reads its progress from ffmpeg's own progress lines. Stopping
/// sends ffmpeg a 'q', waits for it to finish the file, then turns the fragmented file into a plain MP4.
/// </summary>
public sealed class Recorder
{
    readonly List<Recording> _jobs;
    Process? _proc;
    bool _adopted;              // picked up after a restart: ffmpeg's stdin is gone, so stopping means ending it
    static string JobsPath => Path.Combine(Board.Host.DataFolder(RecorderInfo.Id), "recordings.json");

    /// <summary>How ffmpeg is started (the screen check swaps in its stand-in): the exe and arguments to run.</summary>
    public static Func<string, List<string>, Process?> Launcher { get; set; } = Launch;

    public Recorder() => _jobs = KitJson.Load<List<Recording>>(JobsPath);

    public IReadOnlyList<Recording> Jobs => _jobs;
    public Recording? Current => _jobs.LastOrDefault(j => j.State is RecState.Recording or RecState.Finishing);
    public bool Running => Current != null;
    public event Action? Changed;
    public event Action<Recording>? Finished;

    void Save() { try { KitJson.Save(JobsPath, _jobs.TakeLast(200).ToList()); } catch (Exception ex) { Board.Host.Log("record: save failed: " + ex.Message); } }

    /// <summary>Picks up a recording that was going when HashBoard closed, or notes that it ended meanwhile.</summary>
    public void Resume()
    {
        foreach (var j in _jobs.Where(j => j.State == RecState.Finishing).ToList()) _ = FinishAsync(j);      // it was mid-finish: finish it
        if (Current is not { State: RecState.Recording } job) return;
        try
        {
            var p = Process.GetProcessById(job.Pid);
            if (Math.Abs((p.StartTime - job.ProcessStarted).TotalSeconds) < 2)
            {
                _proc = p; _adopted = true;
                _ = Task.Run(async () => { try { await p.WaitForExitAsync(); } catch (Exception) { } await FinishAsync(job); });
                Board.Host.Log("record: picked up the recording that was going");
                return;
            }
        }
        catch (Exception) { }
        _ = FinishAsync(job);     // ffmpeg ended while HashBoard was closed (its cap, or a crash): finish from what it wrote
    }

    /// <summary>Starts a recording. Null, or why it can't.</summary>
    public string? Start(CapturePlan plan, RecorderSettings cfg, string name, string caller, string project)
    {
        if (Running) return $"A recording is going already ({Current!.Short}, {CapturePlan.Clock(Current.Length)}). Stop it first.";
        var folder = cfg.RecordingsFolder;
        try { Directory.CreateDirectory(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"The recordings folder can't be made ({folder}): {ex.Message}"; }
        if (FreeBytes(folder) is long free && free < 2L << 30) return $"Only {KitUi.Size(free)} free on {Path.GetPathRoot(folder)}: make room first.";
        var at = DateTime.Now;
        var baseName = Naming.For(at, Naming.Short(plan.Target), name, project);
        var file = Unused(Path.Combine(folder, baseName + ".mp4"));
        var work = Path.Combine(folder, Path.GetFileNameWithoutExtension(file) + ".recording.mp4");
        var job = new Recording
        {
            Id = at.ToString("yyyyMMdd-HHmmss-fff"), File = file, WorkFile = work, What = plan.Target.Description, Short = Naming.Short(plan.Target),
            Method = plan.Method.ToString().ToLowerInvariant(), Encoder = plan.Encoder, Width = plan.Width, Height = plan.Height, FrameRate = plan.FrameRate,
            Started = at, MaxSeconds = plan.MaxSeconds, Caller = caller, Project = project,
        };
        job.Plan = plan;
        var exe = cfg.FfmpegPath.Trim().Length > 0 ? cfg.FfmpegPath.Trim() : Ffmpeg.Find("") ?? "ffmpeg";
        if (Launch(job, exe, plan) is string err) return err;
        _jobs.Add(job);
        Save();
        Board.Host.Log($"record: recording {job.Short} ({job.Width}x{job.Height}, {job.Method}, {job.Encoder})" + (caller.Length > 0 ? " for " + caller : ""));
        Changed?.Invoke();
        return null;
    }

    /// <summary>Starts ffmpeg for a job and watches it. Null, or why not. The command line goes in the log, so a failure can be read back.</summary>
    string? Launch(Recording job, string exe, CapturePlan plan)
    {
        var args = plan.Args(job.WorkFile);
        Board.Host.Log("record: ffmpeg " + Ffmpeg.Join(args));
        Process? p;
        try { p = Launcher(exe, args); }
        catch (Exception ex) { return "ffmpeg couldn't be started: " + ex.Message; }
        if (p == null) return "Windows didn't start ffmpeg.";
        _proc = p; _adopted = false;
        job.Pid = p.Id;
        try { job.ProcessStarted = p.StartTime; } catch (Exception) { }
        job.Method = plan.Method.ToString().ToLowerInvariant();
        _ = Task.Run(() => Watch(p, job, exe));
        return null;
    }

    static Process? Launch(string exe, List<string> args)
    {
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return Process.Start(psi);
    }

    /// <summary>Reads ffmpeg's progress lines until it ends, then finishes the file.</summary>
    async Task Watch(Process p, Recording job, string exe)
    {
        var errors = new List<string>();
        var errTask = Task.Run(async () =>
        {
            try { while (await p.StandardError.ReadLineAsync() is string line) { if (line.Trim().Length > 0 && errors.Count < 50) errors.Add(line.Trim()); } }
            catch (Exception) { }
        });
        try
        {
            while (await p.StandardOutput.ReadLineAsync() is string line)
            {
                var (t, bytes) = CapturePlan.ParseProgress(line);
                bool changed = false;
                if (t is TimeSpan ts && Math.Abs(ts.TotalSeconds - job.Seconds) >= 0.5) { job.Seconds = ts.TotalSeconds; changed = true; }
                if (bytes is long b && b != job.Bytes) { job.Bytes = b; changed = true; }
                if (changed) Changed?.Invoke();
            }
        }
        catch (Exception) { }
        try { await p.WaitForExitAsync(); } catch (Exception) { }
        try { await Task.WhenAny(errTask, Task.Delay(2000)); } catch (Exception) { }
        int? code = null;
        try { code = p.ExitCode; } catch (Exception) { }
        if (job.State == RecState.Recording && code is int c && c != 0 && !File.Exists(job.WorkFile))
        {
            var said = errors.LastOrDefault() ?? $"ffmpeg stopped (code {c}) without writing anything.";
            // The card's capture can refuse a screen it lists (the card's and Windows' numbering disagree, or the
            // screen is in use by another capture): GDI capture takes anything, so try that once before giving up.
            if (job.Plan is { Method: CaptureMethod.Ddagrab } plan && !job.FellBack && job.Seconds == 0)
            {
                Board.Host.Log($"record: the card's capture didn't open ({said}); trying GDI capture");
                job.FellBack = true;
                job.Plan = plan with { Method = CaptureMethod.Gdigrab, Screen = null };
                if (Launch(job, exe, job.Plan) == null) { Save(); Changed?.Invoke(); return; }
            }
            Fail(job, said);
            return;
        }
        if (code is int c2 && c2 != 0 && errors.Count > 0) Board.Host.Log("record: ffmpeg said: " + errors.Last());
        await FinishAsync(job);
    }

    /// <summary>Stops the recording and waits for its file: the finished file's path, or what went wrong.</summary>
    public async Task<(Recording? Job, string? Why)> StopAsync()
    {
        if (Current is not { } job) return (null, "Nothing is recording.");
        if (job.State == RecState.Finishing) { await WaitDone(job); return (job, job.State == RecState.Failed ? job.Error : null); }
        var p = _proc;
        if (p != null && !Exited(p))
        {
            bool asked = false;
            if (!_adopted)
            {
                try { await p.StandardInput.WriteLineAsync("q"); await p.StandardInput.FlushAsync(); asked = true; }
                catch (Exception) { }
            }
            var until = DateTime.Now.AddSeconds(asked ? 10 : 0);
            while (!Exited(p) && DateTime.Now < until) await Task.Delay(100);
            if (!Exited(p)) { try { p.Kill(entireProcessTree: true); } catch (Exception) { } }
        }
        await WaitDone(job);
        return (job, job.State == RecState.Failed ? job.Error : null);
    }

    async Task WaitDone(Recording job)
    {
        var until = DateTime.Now.AddSeconds(Board.Host.ScreenCheck ? 10 : 60);
        while (job.State is RecState.Recording or RecState.Finishing && DateTime.Now < until) await Task.Delay(100);
        if (job.State is RecState.Recording or RecState.Finishing) Fail(job, "The file didn't finish in time. What was recorded is in " + (File.Exists(job.File) ? job.File : job.WorkFile) + ".");
    }

    static bool Exited(Process? p) { try { return p == null || p.HasExited; } catch { return true; } }

    readonly SemaphoreSlim _finishing = new(1, 1);

    /// <summary>ffmpeg has ended: turn the fragmented file into a plain MP4 (or keep it as it is if that fails), measure it, tell everyone.</summary>
    async Task FinishAsync(Recording job)
    {
        await _finishing.WaitAsync();
        try
        {
            if (job.State is RecState.Done or RecState.Failed) return;
            job.State = RecState.Finishing;
            Changed?.Invoke();
            _proc = null;
            if (!File.Exists(job.WorkFile) || new FileInfo(job.WorkFile).Length < 1024)
            {
                Fail(job, "Nothing was recorded (ffmpeg wrote no file). Its setup page says whether ffmpeg can capture here.");
                TryDelete(job.WorkFile);
                return;
            }
            var ffmpeg = Ffmpeg.Find(RecorderSettings.Load().FfmpegPath);
            bool remuxed = false;
            if (ffmpeg != null)
            {
                var tmp = job.File + ".tmp";
                var p = await Task.Run(() => Launcher(ffmpeg, CapturePlan.RemuxArgs(job.WorkFile, tmp)));
                if (p != null)
                {
                    try { p.StandardInput.Close(); } catch (Exception) { }
                    var drain = Task.Run(() => { try { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); } catch (Exception) { } });
                    var done = await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(120_000));
                    if (!Exited(p)) { try { p.Kill(true); } catch (Exception) { } }
                    await Task.WhenAny(drain, Task.Delay(1000));
                    if (Exited(p) && p.ExitCode == 0 && File.Exists(tmp) && new FileInfo(tmp).Length > 0)
                    {
                        try { File.Move(tmp, job.File, true); TryDelete(job.WorkFile); remuxed = true; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Board.Host.Log("record: couldn't put the finished file in place: " + ex.Message); }
                    }
                    TryDelete(tmp);
                }
            }
            if (!remuxed)
            {
                // The fragmented file plays as it is; it just keeps its name.
                try { File.Move(job.WorkFile, job.File, true); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { job.File = job.WorkFile; Board.Host.Log("record: kept the fragmented file: " + ex.Message); }
            }
            try { job.Bytes = new FileInfo(job.File).Length; } catch (Exception) { }
            if (ffmpeg != null)
            {
                var (secs, w, h) = await Task.Run(() => Ffmpeg.Probe(ffmpeg, job.File));
                if (secs is double s) job.Seconds = s;
                if (w > 0 && h > 0) { job.Width = w; job.Height = h; }
            }
            job.State = RecState.Done;
            job.Ended = DateTime.Now;
            job.Error = "";
            Save();
            Board.Host.Log($"record: finished {job.Short}, {CapturePlan.Clock(job.Length)}, {KitUi.Size(job.Bytes)}");
        }
        catch (Exception ex) { Fail(job, "Finishing the file went wrong: " + ex.Message); return; }
        finally { _finishing.Release(); }
        Changed?.Invoke();
        Finished?.Invoke(job);
    }

    void Fail(Recording job, string why)
    {
        job.State = RecState.Failed;
        job.Error = why;
        job.Ended = DateTime.Now;
        _proc = null;
        Save();
        Board.Host.Log("record: " + why);
        Changed?.Invoke();
        Finished?.Invoke(job);
    }

    /// <summary>Drops a mark at the time recorded so far. Null, or why not.</summary>
    public string? Mark(string label)
    {
        if (Current is not { State: RecState.Recording } job) return "Nothing is recording.";
        var at = (DateTime.Now - job.Started).TotalSeconds;
        if (job.Seconds > 0) at = Math.Min(at, job.Seconds + 1);
        job.Marks.Add(new Mark { Seconds = Math.Round(at, 1), Label = label.Trim() });
        Save();
        Changed?.Invoke();
        return null;
    }

    /// <summary>Takes a finished recording off the list, and its file (and clips) with it when asked.</summary>
    public string? Remove(Recording job, bool deleteFiles)
    {
        if (job.State is RecState.Recording or RecState.Finishing) return "It's still recording.";
        if (deleteFiles)
        {
            foreach (var f in job.Clips.Append(job.File).Where(f => f.Length > 0))
            {
                try { if (File.Exists(f)) File.Delete(f); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return $"Couldn't delete {Path.GetFileName(f)}: {ex.Message}"; }
            }
        }
        _jobs.Remove(job);
        Save();
        Changed?.Invoke();
        return null;
    }

    /// <summary>Cuts a clip from a finished recording, exactly between two times. The clip's path, or what went wrong.</summary>
    public async Task<(string? File, string? Why)> ClipAsync(Recording job, TimeSpan from, TimeSpan to, string quality)
    {
        if (!job.Exists) return (null, "The recording's file isn't there any more.");
        if (to <= from) return (null, "The end has to be after the start.");
        if (job.Seconds > 0 && from.TotalSeconds >= job.Seconds) return (null, $"The recording is only {CapturePlan.Clock(job.Length)} long.");
        if (Ffmpeg.Find(RecorderSettings.Load().FfmpegPath) is not string ffmpeg) return (null, "ffmpeg wasn't found.");
        var output = Unused(Path.Combine(Path.GetDirectoryName(job.File)!, $"{job.Name} - clip {CapturePlan.Clock(from).Replace(':', '.')} to {CapturePlan.Clock(to).Replace(':', '.')}.mp4"));
        var p = await Task.Run(() => Launcher(ffmpeg, CapturePlan.ClipArgs(job.File, from, to, job.Encoder.Length > 0 ? job.Encoder : "libx264", quality, output)));
        if (p == null) return (null, "ffmpeg didn't start.");
        try { p.StandardInput.Close(); } catch (Exception) { }
        string err = "";
        var drain = Task.Run(() => { try { p.StandardOutput.ReadToEnd(); err = p.StandardError.ReadToEnd(); } catch (Exception) { } });
        await Task.WhenAny(p.WaitForExitAsync(), Task.Delay(600_000));
        if (!Exited(p)) { try { p.Kill(true); } catch (Exception) { } return (null, "Cutting the clip took more than 10 minutes and was stopped."); }
        await Task.WhenAny(drain, Task.Delay(1000));
        if (p.ExitCode != 0 || !File.Exists(output)) { TryDelete(output); return (null, "ffmpeg couldn't cut it: " + (err.Trim().Split('\n').LastOrDefault() ?? $"code {p.ExitCode}")); }
        job.Clips.Add(output);
        Save();
        Changed?.Invoke();
        return (output, null);
    }

    static string Unused(string path)
    {
        if (!File.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!; var name = Path.GetFileNameWithoutExtension(path); var ext = Path.GetExtension(path);
        for (int i = 2; ; i++) { var p = Path.Combine(dir, $"{name} ({i}){ext}"); if (!File.Exists(p)) return p; }
    }

    static void TryDelete(string file) { try { if (file.Length > 0 && File.Exists(file)) File.Delete(file); } catch (Exception) { } }

    static long? FreeBytes(string dir)
    {
        try { return new DriveInfo(Path.GetPathRoot(Path.GetFullPath(dir))!).AvailableFreeSpace; } catch (Exception) { return null; }
    }
}
