using System.Globalization;

namespace HashBoard.Recorder;

/// <summary>What to record: every screen, one screen, a region of the desktop, or a window (its place when it starts).</summary>
public enum TargetKind { All, Screen, Region, Window }

/// <summary>The thing to record, worked out from the screens and the choice. Pure, so the tests can check it.</summary>
public sealed record CaptureTarget(TargetKind Kind, PixelRect Area, string Description, ScreenInfo? Screen = null, string WindowTitle = "")
{
    /// <summary>Which screens this covers (for night mode and the setup text).</summary>
    public IEnumerable<ScreenInfo> ScreensCovered(IEnumerable<ScreenInfo> screens) => screens.Where(s => s.Bounds.Overlaps(Area));
}

/// <summary>How the capture runs: the Desktop Duplication API on one screen (fast, on the graphics card) or GDI on any part of the desktop.</summary>
public enum CaptureMethod { Ddagrab, Gdigrab }

/// <summary>
/// The ffmpeg command for a recording: the capture (which method, which screen or area), the encoder, the container
/// (fragmented MP4 while recording, so a crash or a kill leaves a file that plays), and the length cap.
/// </summary>
public sealed record CapturePlan(CaptureMethod Method, CaptureTarget Target, ScreenInfo? Screen, string Encoder, int FrameRate, string Quality, bool Mouse, int MaxSeconds)
{
    /// <summary>The even size that is recorded (H.264 needs even numbers; an odd pixel row or column is dropped).</summary>
    public int Width => Target.Area.Width & ~1;
    public int Height => Target.Area.Height & ~1;

    public string MethodText => Method == CaptureMethod.Ddagrab ? "the graphics card's own capture" : "the desktop's drawing calls (GDI)";

    /// <summary>Picks the target from the choice and the screens as they are now. Null and why when it can't.</summary>
    public static (CaptureTarget? Target, string? Why) ChooseTarget(string choice, IReadOnlyList<ScreenInfo> screens, string region, string windowTitle, IReadOnlyList<WindowInfo> windows)
    {
        if (screens.Count == 0) return (null, "No screen was found.");
        var c = (choice ?? "").Trim().ToLowerInvariant();
        if (c is "" or "all" or "screens")
        {
            if (screens.Count == 1) return (WholeScreen(screens[0]), null);
            var area = PixelRect.Union(screens.Select(s => s.Bounds));
            return (new CaptureTarget(TargetKind.All, area, $"all {screens.Count} screens ({area.Width}x{area.Height})"), null);
        }
        if (c.StartsWith("screen"))
        {
            var num = c.Replace("screen", "").Trim(':', ' ');
            if (num.Length == 0) num = "1";
            if (!int.TryParse(num, out int n)) return (null, $"Which screen? Use screen:1 to screen:{screens.Count}.");
            var s = screens.FirstOrDefault(x => x.Number == n);
            return s == null ? (null, $"There's no screen {n}: " + string.Join("; ", screens.Select(x => x.Describe())) + ".") : (WholeScreen(s), null);
        }
        if (c == "region")
        {
            if (!PixelRect.TryParse(region, out var r)) return (null, "Pick the region first (drag it out on the Recorder page, or give --region x,y,w,h).");
            var desktop = PixelRect.Union(screens.Select(s => s.Bounds));
            var clipped = r.ClipTo(desktop);
            if (clipped.Width < 16 || clipped.Height < 16) return (null, $"The region {r} isn't on the desktop ({desktop}).");
            return (new CaptureTarget(TargetKind.Region, clipped, $"a region ({clipped})"), null);
        }
        if (c == "window")
        {
            if (windowTitle.Trim().Length == 0) return (null, "Which window? Pick one on the Recorder page, or give --window \"part of its title\".");
            var w = DesktopWindows.Find(windows, windowTitle.Trim());
            if (w == null) return (null, $"No window has \"{windowTitle.Trim()}\" in its title. hb record windows lists them.");
            var desktop = PixelRect.Union(screens.Select(s => s.Bounds));
            var clipped = w.Bounds.ClipTo(desktop);
            if (clipped.Width < 16 || clipped.Height < 16) return (null, $"The window \"{w.Title}\" is off the screen.");
            return (new CaptureTarget(TargetKind.Window, clipped, $"the window \"{w.Title}\" ({clipped.Width}x{clipped.Height}, where it is now)", WindowTitle: w.Title), null);
        }
        return (null, $"Record what? all, screen:N, region or window (not \"{choice}\").");
    }

    static CaptureTarget WholeScreen(ScreenInfo s) => new(TargetKind.Screen, s.Bounds, $"{s.Name} ({s.Bounds.Width}x{s.Bounds.Height}{(s.Portrait ? ", portrait" : "")})", s);

    /// <summary>
    /// The plan for a target: the graphics card's capture when the area sits inside one screen that supports it (and
    /// this ffmpeg has it), else GDI. Null and why when ffmpeg can't capture at all.
    /// </summary>
    public static (CapturePlan? Plan, string? Why) Make(CaptureTarget target, IReadOnlyList<ScreenInfo> screens, FfmpegCaps caps, RecorderSettings cfg, int maxSeconds)
    {
        if (caps.Encoder is not string encoder) return (null, "This ffmpeg has no H.264 encoder (no NVENC, Quick Sync or x264).");
        var inside = screens.FirstOrDefault(s => s.Bounds.Contains(target.Area));
        CaptureMethod method;
        // The card's capture: a whole screen it opens, or a part of one that comes off the card the right way up
        // (a part of a turned screen would need its offsets turned too, so that takes the slower way).
        if (inside is { FastCapture: true } && caps.Ddagrab && (inside.Transpose == 0 || target.Area == inside.Bounds)) method = CaptureMethod.Ddagrab;
        else if (caps.Gdigrab) method = CaptureMethod.Gdigrab;
        else if (caps.Ddagrab) return (null, inside == null ? "This ffmpeg can only capture one screen at a time (it has no gdigrab)." : $"{inside.Name} isn't on the card's capture, and this ffmpeg has no gdigrab.");
        else return (null, "This ffmpeg can't capture the screen (it has neither ddagrab nor gdigrab).");
        if (target.Area.Width < 16 || target.Area.Height < 16) return (null, "That's too small to record.");
        return (new CapturePlan(method, target, method == CaptureMethod.Ddagrab ? inside : null, encoder, cfg.FrameRate is 60 ? 60 : 30, cfg.Quality, cfg.ShowMouse, Math.Max(5, maxSeconds)), null);
    }

    /// <summary>The quality number for the encoder: NVENC's cq / x264's crf (lower = better, bigger).</summary>
    public static int QualityLevel(string quality) => quality switch { "good" => 28, "best" => 19, _ => 23 };

    /// <summary>ffmpeg's arguments, the output file last. Progress comes on stdout (-progress pipe:1); 'q' on stdin stops it cleanly.</summary>
    public List<string> Args(string outputFile)
    {
        var a = new List<string> { "-hide_banner", "-loglevel", "warning", "-nostats", "-progress", "pipe:1" };
        string fps = FrameRate.ToString(CultureInfo.InvariantCulture);
        var filters = new List<string>();
        if (Method == CaptureMethod.Ddagrab && Screen != null)
        {
            a.AddRange(new[] { "-init_hw_device", $"d3d11va=dx:{Screen.Adapter}" });
            // NVENC must not inherit the capture's Direct3D device (it may be the other card's): a CUDA device, made
            // last, becomes the encoder's default instead.
            if (Encoder == "h264_nvenc") a.AddRange(new[] { "-init_hw_device", "cuda=cu" });
            a.AddRange(new[] { "-filter_hw_device", "dx" });
            var opts = $"ddagrab=output_idx={Screen.Output}:framerate={fps}:draw_mouse={(Mouse ? 1 : 0)}";
            if (Target.Area != Screen.Bounds)
                opts += $":offset_x={Target.Area.X - Screen.Bounds.X}:offset_y={Target.Area.Y - Screen.Bounds.Y}:video_size={Target.Area.Width}x{Target.Area.Height}";
            a.AddRange(new[] { "-f", "lavfi", "-i", opts });
            filters.Add("hwdownload");
            filters.Add("format=bgra");
            if (Screen.Transpose != 0) filters.Add($"transpose={Screen.Transpose}");     // a portrait monitor comes off the card sideways
        }
        else
        {
            a.AddRange(new[] { "-f", "gdigrab", "-framerate", fps, "-draw_mouse", Mouse ? "1" : "0",
                "-offset_x", Target.Area.X.ToString(CultureInfo.InvariantCulture), "-offset_y", Target.Area.Y.ToString(CultureInfo.InvariantCulture),
                "-video_size", $"{Target.Area.Width}x{Target.Area.Height}", "-i", "desktop" });
        }
        if (Width != Target.Area.Width || Height != Target.Area.Height) filters.Add($"crop={Width}:{Height}:0:0");
        if (filters.Count > 0) a.AddRange(new[] { "-vf", string.Join(",", filters) });
        int q = QualityLevel(Quality);
        switch (Encoder)
        {
            case "h264_nvenc": a.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", q.ToString(), "-b:v", "0", "-maxrate", "40M", "-bufsize", "80M" }); break;
            case "h264_qsv": a.AddRange(new[] { "-c:v", "h264_qsv", "-preset", "medium", "-global_quality", q.ToString() }); break;
            default: a.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", q.ToString() }); break;
        }
        // A keyframe every 2 s and a fragment every second: a recording cut short by a crash still plays up to its last second.
        a.AddRange(new[] { "-g", (FrameRate * 2).ToString(), "-pix_fmt", "yuv420p", "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "-frag_duration", "1000000", "-flush_packets", "1",
            "-t", MaxSeconds.ToString(CultureInfo.InvariantCulture), "-y", outputFile });
        return a;
    }

    /// <summary>The arguments that turn the fragmented recording into a plain MP4 (no re-encoding; a second or two).</summary>
    public static List<string> RemuxArgs(string workFile, string finalFile) =>
        new() { "-hide_banner", "-loglevel", "error", "-i", workFile, "-c", "copy", "-movflags", "+faststart", "-y", finalFile };

    /// <summary>The arguments for a clip between two times: re-encoded with the same encoder, so the cut is exact (not at the nearest keyframe).</summary>
    public static List<string> ClipArgs(string input, TimeSpan from, TimeSpan to, string encoder, string quality, string output)
    {
        var a = new List<string> { "-hide_banner", "-loglevel", "error", "-ss", Stamp(from), "-to", Stamp(to), "-i", input };
        int q = QualityLevel(quality);
        switch (encoder)
        {
            case "h264_nvenc": a.AddRange(new[] { "-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", q.ToString(), "-b:v", "0" }); break;
            case "h264_qsv": a.AddRange(new[] { "-c:v", "h264_qsv", "-global_quality", q.ToString() }); break;
            default: a.AddRange(new[] { "-c:v", "libx264", "-preset", "veryfast", "-crf", q.ToString() }); break;
        }
        a.AddRange(new[] { "-pix_fmt", "yuv420p", "-an", "-movflags", "+faststart", "-y", output });
        return a;
    }

    /// <summary>hh:mm:ss.fff for ffmpeg.</summary>
    public static string Stamp(TimeSpan t) => $"{(int)t.TotalHours:D2}:{t.Minutes:D2}:{t.Seconds:D2}.{t.Milliseconds:D3}";

    /// <summary>"4:05" or "1:02:03" for people.</summary>
    public static string Clock(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:D2}:{t.Seconds:D2}" : $"{t.Minutes}:{t.Seconds:D2}";

    /// <summary>Reads "1:23", "1:02:03", "83" (seconds) or "1m23s" as a time in a recording.</summary>
    public static bool TryParseTime(string? text, out TimeSpan t)
    {
        t = default;
        var s = (text ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return false;
        if (s.Contains(':'))
        {
            var p = s.Split(':');
            if (p.Length is not (2 or 3)) return false;
            var n = new double[p.Length];
            for (int i = 0; i < p.Length; i++) if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out n[i]) || n[i] < 0) return false;
            t = p.Length == 3 ? TimeSpan.FromHours(n[0]) + TimeSpan.FromMinutes(n[1]) + TimeSpan.FromSeconds(n[2]) : TimeSpan.FromMinutes(n[0]) + TimeSpan.FromSeconds(n[1]);
            return true;
        }
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var secs) && secs >= 0) { t = TimeSpan.FromSeconds(secs); return true; }
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^(?:(\d+)h)?(?:(\d+)m)?(?:(\d+)s)?$");
        if (!m.Success || s == "") return false;
        int G(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        t = new TimeSpan(G(1), G(2), G(3));
        return true;
    }

    /// <summary>"10m", "1h", "90s", "2h30m" or a bare number of minutes, as a cap. Pure.</summary>
    public static bool TryParseDuration(string? text, out TimeSpan span)
    {
        span = default;
        var s = (text ?? "").Trim().ToLowerInvariant();
        if (s.Length == 0) return false;
        if (double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var minutes)) { span = TimeSpan.FromMinutes(minutes); return span > TimeSpan.Zero; }
        var m = System.Text.RegularExpressions.Regex.Match(s, @"^(?:(\d+)h)?(?:(\d+)m)?(?:(\d+)s)?$");
        if (!m.Success) return false;
        int G(int i) => m.Groups[i].Success ? int.Parse(m.Groups[i].Value, CultureInfo.InvariantCulture) : 0;
        span = new TimeSpan(G(1), G(2), G(3));
        return span > TimeSpan.Zero;
    }

    /// <summary>One line of ffmpeg's -progress output: the time recorded so far and the file's size. Null when the line isn't one of those.</summary>
    public static (TimeSpan? Time, long? Bytes) ParseProgress(string line)
    {
        var kv = line.Trim().Split('=', 2);
        if (kv.Length != 2) return (null, null);
        if (kv[0] == "out_time_us" && long.TryParse(kv[1], out var us) && us >= 0) return (TimeSpan.FromMilliseconds(us / 1000.0), null);
        if (kv[0] == "out_time_ms" && long.TryParse(kv[1], out var ms) && ms >= 0) return (TimeSpan.FromMilliseconds(ms / 1000.0), null);    // (ffmpeg's out_time_ms is microseconds too)
        if (kv[0] == "total_size" && long.TryParse(kv[1], out var bytes) && bytes >= 0) return (null, bytes);
        return (null, null);
    }
}

/// <summary>Names for the files: "2026-12-08 21-05 Screen 2 - ScanGo.mp4", safe for Windows.</summary>
public static class Naming
{
    public static string Safe(string text)
    {
        var bad = System.IO.Path.GetInvalidFileNameChars();
        var s = new string(text.Select(c => bad.Contains(c) ? ' ' : c).ToArray());
        while (s.Contains("  ")) s = s.Replace("  ", " ");
        return s.Trim(' ', '.');
    }

    /// <summary>The base name (no extension) for a recording started at <paramref name="at"/>.</summary>
    public static string For(DateTime at, string what, string name, string project)
    {
        var parts = new List<string> { at.ToString("yyyy-MM-dd HH-mm", CultureInfo.InvariantCulture) };
        var label = name.Trim().Length > 0 ? name.Trim() : what;
        if (label.Length > 0) parts.Add(Safe(label));
        if (project.Trim().Length > 0 && !label.Contains(project.Trim(), StringComparison.OrdinalIgnoreCase)) parts.Add(Safe(project.Trim()));
        var s = string.Join(" - ", parts.Where(p => p.Length > 0));
        return s.Length > 120 ? s[..120].TrimEnd(' ', '-') : s;
    }

    /// <summary>The project named in a caller like "agent in ScanGo (1b0fb5e5)", or "".</summary>
    public static string ProjectOf(string caller)
    {
        var m = System.Text.RegularExpressions.Regex.Match(caller ?? "", @"^agent in (.+?)(?: \([0-9a-f]{6,}\))?$");
        return m.Success ? m.Groups[1].Value.Trim() : "";
    }

    /// <summary>A short label for what was recorded: "Screen 2", "All screens", "Region", "Chrome".</summary>
    public static string Short(CaptureTarget t) => t.Kind switch
    {
        TargetKind.All => "All screens",
        TargetKind.Screen => t.Screen?.Name ?? "Screen",
        TargetKind.Region => "Region",
        _ => t.WindowTitle.Length > 0 ? (t.WindowTitle.Length > 40 ? t.WindowTitle[..40] : t.WindowTitle) : "Window",
    };
}
