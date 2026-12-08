using System.Diagnostics;
using System.IO;
using HashBoard.Kit;

namespace HashBoard.Recorder;

/// <summary>What a copy of ffmpeg can do, read once from its own lists (ffmpeg -filters, -devices, -encoders).</summary>
public sealed record FfmpegCaps(string Path, string Version, bool Ddagrab, bool Gdigrab, IReadOnlySet<string> Encoders)
{
    /// <summary>The video encoder to use: the NVIDIA card's, else Intel's, else the software one.</summary>
    public string? Encoder => new[] { "h264_nvenc", "h264_qsv", "libx264" }.FirstOrDefault(Encoders.Contains);
    public string EncoderName => Encoder switch { "h264_nvenc" => "NVIDIA NVENC (the graphics card)", "h264_qsv" => "Intel Quick Sync (the graphics chip)", "libx264" => "software (x264, uses the CPU)", _ => "none" };
    public bool CanCapture => Ddagrab || Gdigrab;

    /// <summary>Reads the lists. Pure apart from the inputs, so the tests feed it text.</summary>
    public static FfmpegCaps Parse(string path, string version, string filters, string devices, string encoders)
    {
        var enc = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in encoders.Split('\n'))
        {
            // " V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)"
            var t = line.Trim();
            if (t.Length < 8 || t[0] != 'V') continue;
            var parts = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2) enc.Add(parts[1]);
        }
        bool HasWord(string text, string word) => text.Split('\n').Any(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(word));
        var first = version.Split('\n').FirstOrDefault(l => l.StartsWith("ffmpeg version", StringComparison.Ordinal))?.Trim() ?? "";
        var ver = first.Length > 0 ? first.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(2).FirstOrDefault() ?? "" : "";
        return new FfmpegCaps(path, ver, HasWord(filters, "ddagrab"), HasWord(devices, "gdigrab"), enc);
    }
}

/// <summary>Finds ffmpeg on this PC and remembers what it can do (asked again when the file changes).</summary>
public static class Ffmpeg
{
    static FfmpegCaps? _caps;
    static string _capsKey = "";

    public const string DownloadPage = "https://www.gyan.dev/ffmpeg/builds/";

    /// <summary>The places ffmpeg usually is, after the one the owner picked.</summary>
    public static IEnumerable<string> Candidates(string chosen)
    {
        if (chosen.Trim().Length > 0) yield return chosen.Trim();
        yield return @"C:\ffmpeg\bin\ffmpeg.exe";
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            string p;
            try { p = Path.Combine(dir.Trim(), "ffmpeg.exe"); } catch (ArgumentException) { continue; }
            yield return p;
        }
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (local.Length > 0) yield return Path.Combine(local, "Microsoft", "WinGet", "Links", "ffmpeg.exe");
        yield return @"C:\Program Files\ffmpeg\bin\ffmpeg.exe";
    }

    /// <summary>The first ffmpeg.exe that is there, or null.</summary>
    public static string? Find(string chosen)
    {
        foreach (var c in Candidates(chosen))
        {
            try { if (File.Exists(c)) return Path.GetFullPath(c); } catch (Exception) { }
        }
        return null;
    }

    /// <summary>ffprobe.exe beside ffmpeg.exe, or null.</summary>
    public static string? Probe(string ffmpeg)
    {
        var p = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        return File.Exists(p) ? p : null;
    }

    /// <summary>What this ffmpeg can do (cached by path and file time). Runs it three times the first time (a second or so).</summary>
    public static FfmpegCaps? Caps(string path)
    {
        string key;
        try { key = path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch (Exception) { return null; }
        if (_caps != null && _capsKey == key) return _caps;
        var version = Run(path, "-hide_banner -version", 10_000) ?? "";
        var filters = Run(path, "-hide_banner -filters", 15_000) ?? "";
        var devices = Run(path, "-hide_banner -devices", 10_000) ?? "";
        var encoders = Run(path, "-hide_banner -encoders", 15_000) ?? "";
        if (version.Length == 0 && filters.Length == 0) return null;
        _caps = FfmpegCaps.Parse(path, version, filters, devices, encoders);
        _capsKey = key;
        return _caps;
    }

    public static void Forget() { _caps = null; _capsKey = ""; }

    /// <summary>Runs ffmpeg (or ffprobe) and waits for it: its output (both streams), or null when it didn't finish in time.</summary>
    public static string? Run(string exe, string args, int timeoutMs)
    {
        try
        {
            using var p = new Process { StartInfo = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true } };
            p.Start();
            var output = p.StandardOutput.ReadToEndAsync();
            var error = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(true); } catch { } return null; }
            return output.Result + "\n" + error.Result;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    /// <summary>A video's length in seconds and its size (ffprobe), or nulls.</summary>
    public static (double? Seconds, int Width, int Height) Probe(string ffmpeg, string file)
    {
        if (Probe(ffmpeg) is not string probe) return (null, 0, 0);
        var text = Run(probe, $"-v error -select_streams v:0 -show_entries stream=width,height:format=duration -of default=noprint_wrappers=1 \"{file}\"", 15_000) ?? "";
        double? seconds = null; int w = 0, h = 0;
        foreach (var line in text.Split('\n'))
        {
            var kv = line.Trim().Split('=', 2);
            if (kv.Length != 2) continue;
            if (kv[0] == "duration" && double.TryParse(kv[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)) seconds = d;
            else if (kv[0] == "width") int.TryParse(kv[1], out w);
            else if (kv[0] == "height") int.TryParse(kv[1], out h);
        }
        return (seconds, w, h);
    }

    /// <summary>Quotes one argument for a Windows command line (ffmpeg reads it back with the usual rules).</summary>
    public static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.All(c => !char.IsWhiteSpace(c) && c != '"')) return arg;
        var sb = new System.Text.StringBuilder("\"");
        int slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            if (c == '"') { sb.Append('\\', slashes * 2 + 1).Append('"'); slashes = 0; continue; }
            sb.Append('\\', slashes).Append(c); slashes = 0;
        }
        return sb.Append('\\', slashes * 2).Append('"').ToString();
    }

    public static string Join(IEnumerable<string> args) => string.Join(" ", args.Select(Quote));
}

/// <summary>The Recorder's settings (HashBoard's data folder, modules\record\settings.json).</summary>
public sealed class RecorderSettings
{
    /// <summary>ffmpeg.exe. Blank = found by itself (C:\ffmpeg\bin, PATH, winget).</summary>
    public string FfmpegPath { get; set; } = "";
    /// <summary>Where recordings go. Blank = Videos\HashBoard recordings.</summary>
    public string Folder { get; set; } = "";
    public int FrameRate { get; set; } = 30;
    /// <summary>good, better or best (the encoder's quality level).</summary>
    public string Quality { get; set; } = "better";
    /// <summary>A recording stops by itself after this long, so a forgotten one never fills the drive.</summary>
    public int MaxMinutes { get; set; } = 30;
    public bool ShowMouse { get; set; } = true;
    public string RecordHotkey { get; set; } = "Ctrl+Alt+R";
    public string MarkHotkey { get; set; } = "Ctrl+Alt+M";
    public bool Hotkeys { get; set; } = true;
    /// <summary>What the Record button records: all, screen:N, region, window.</summary>
    public string Target { get; set; } = "screen:1";
    public string Region { get; set; } = "";
    public string WindowTitle { get; set; } = "";
    /// <summary>Switch the jiggler's night mode off while recording a screen it covers, and back on after.</summary>
    public bool LiftNightMode { get; set; } = true;

    public static string Path => System.IO.Path.Combine(Board.Host.DataFolder(RecorderInfo.Id), "settings.json");
    public static RecorderSettings Load() => KitJson.Load<RecorderSettings>(Path);
    public void Save() { try { KitJson.Save(Path, this); } catch (Exception ex) { Board.Host.Log("record: settings save failed: " + ex.Message); } }

    public string RecordingsFolder => Folder.Trim().Length > 0 ? Folder.Trim()
        : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos) is { Length: > 0 } v ? v : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "HashBoard recordings");

    public static readonly int[] FrameRates = { 30, 60 };
    public static readonly int[] MaxMinuteChoices = { 10, 30, 60, 120 };
    public static readonly (string Key, string Label)[] Qualities = { ("good", "Good (smaller files)"), ("better", "Better"), ("best", "Best (biggest files)") };
}
