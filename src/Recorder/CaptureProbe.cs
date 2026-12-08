using System.Diagnostics;
using System.IO;
using HashBoard.Kit;

namespace HashBoard.Recorder;

/// <summary>Where one screen sits for the card's capture, as the probe found it.</summary>
public sealed class CaptureMapEntry
{
    public string Device { get; set; } = "";
    public int Adapter { get; set; }
    public int Output { get; set; }
    /// <summary>0 as it comes, 1 = turn clockwise, 2 = anticlockwise (a portrait monitor comes off the card sideways).</summary>
    public int Transpose { get; set; }
}

/// <summary>The probe's findings for one layout of screens (kept in the module's folder, so a restart doesn't probe again).</summary>
public sealed class CaptureMap
{
    /// <summary>Which probe made it: a map from an older probe is made again.</summary>
    public int Version { get; set; }
    public string Layout { get; set; } = "";
    public DateTime At { get; set; }
    public List<CaptureMapEntry> Entries { get; set; } = new();
    /// <summary>What the probe tried, a line each (for the setup page and the log).</summary>
    public List<string> Notes { get; set; } = new();

    public static string Path => System.IO.Path.Combine(Board.Host.DataFolder(RecorderInfo.Id), "capture-map.json");
    public static CaptureMap? Load() { var m = KitJson.Load<CaptureMap>(Path); return m.Layout.Length > 0 ? m : null; }
    public void Save() { try { KitJson.Save(Path, this); } catch (Exception ex) { Board.Host.Log("record: capture map save failed: " + ex.Message); } }
}

/// <summary>
/// Finds which of the card's outputs is which screen, by looking: one small grey frame from every output the card's
/// capture (ddagrab) will open, matched against a small grey screenshot of each screen (GDI capture). The card's own
/// list can't be trusted for this: on a laptop with two graphics chips it names outputs the capture then refuses,
/// and a portrait monitor comes off the card sideways, so the match is also tried turned both ways.
/// </summary>
public static class CaptureProbe
{
    /// <summary>Goes up when the matching changes, so maps made by an older probe are made again.</summary>
    public const int Version = 2;
    public const int W = 64, H = 36;          // the little frames: landscape 64x36, portrait 36x64
    // Measured on this laptop: the same screen through two routes differs by under 1 (correlation 0.999); different
    // screens, both dark, differ by about 25 (correlation about -0.1). Both tests have to agree.
    const double Close = 12, Alike = 0.8;
    const double Same = 2;                     // two outputs whose frames differ less than this are one screen listed by both cards
    const int Adapters = 3, Outputs = 4;

    /// <summary>Runs ffmpeg with those arguments and returns what it wrote to stdout (raw grey pixels), or null. The screen check swaps in its own.</summary>
    public static Func<string, List<string>, byte[]?> Grab { get; set; } = RunGrab;

    public static List<string> ScreenshotArgs(ScreenInfo s) => new()
    {
        "-hide_banner", "-loglevel", "error", "-f", "gdigrab", "-framerate", "5", "-draw_mouse", "0",
        "-offset_x", s.Bounds.X.ToString(), "-offset_y", s.Bounds.Y.ToString(), "-video_size", $"{s.Bounds.Width}x{s.Bounds.Height}", "-i", "desktop",
        "-frames:v", "1", "-vf", $"scale={(s.Portrait ? H : W)}:{(s.Portrait ? W : H)},format=gray", "-f", "rawvideo", "-",
    };

    public static List<string> OutputArgs(int adapter, int output) => new()
    {
        "-hide_banner", "-loglevel", "error", "-init_hw_device", $"d3d11va=dx:{adapter}", "-filter_hw_device", "dx",
        "-f", "lavfi", "-i", $"ddagrab=output_idx={output}:draw_mouse=0", "-frames:v", "1", "-vf", $"hwdownload,format=bgra,scale={W}:{H},format=gray", "-f", "rawvideo", "-",
    };

    /// <summary>Looks at every output and every screen, and matches them. Takes a few seconds (ffmpeg runs several times).</summary>
    public static CaptureMap Probe(string ffmpeg, IReadOnlyList<ScreenInfo> screens)
    {
        var map = new CaptureMap { Version = Version, Layout = Screens.Layout(screens), At = DateTime.Now };
        var refs = new Dictionary<string, byte[]>();
        foreach (var s in screens)
        {
            var f = Grab(ffmpeg, ScreenshotArgs(s));
            if (f != null && f.Length == W * H) refs[s.Device] = f;
            else map.Notes.Add($"{s.Name}: no screenshot (GDI capture didn't answer)");
        }
        var candidates = new List<(int Adapter, int Output, byte[] Frame)>();
        for (int a = 0; a < Adapters; a++)
        {
            bool any = false;
            for (int o = 0; o < Outputs; o++)
            {
                var f = Grab(ffmpeg, OutputArgs(a, o));
                if (f == null || f.Length != W * H) continue;
                any = true;
                candidates.Add((a, o, f));
            }
            if (!any && a > 0) break;      // no card here: the cards come first in the list
        }
        // On a laptop with two graphics chips both cards list the same output: one screen, seen twice. Keep the first.
        var distinct = new List<(int Adapter, int Output, byte[] Frame)>();
        foreach (var c in candidates)
            if (distinct.All(d => Diff(d.Frame, c.Frame) > Same)) distinct.Add(c);
        map.Notes.Add($"the card's capture opened {candidates.Count} output{(candidates.Count == 1 ? "" : "s")}" + (distinct.Count < candidates.Count ? $" ({distinct.Count} different)" : ""));
        // Best matches first; each output and each screen used once.
        var scored = new List<(double Diff, double Corr, string Device, int Adapter, int Output, int Transpose)>();
        foreach (var (device, r) in refs)
            foreach (var (a, o, f) in distinct)
            {
                bool portrait = screens.First(s => s.Device == device).Portrait;
                if (!portrait) scored.Add((Diff(f, r), Correlation(f, r), device, a, o, 0));
                else
                {
                    var cw = Rotate(f, W, H, clockwise: true);
                    var ccw = Rotate(f, W, H, clockwise: false);
                    scored.Add((Diff(cw, r), Correlation(cw, r), device, a, o, 1));
                    scored.Add((Diff(ccw, r), Correlation(ccw, r), device, a, o, 2));
                }
            }
        var usedOut = new HashSet<(int, int)>();
        foreach (var m in scored.OrderBy(x => x.Diff))
        {
            if (m.Diff > Close || m.Corr < Alike || usedOut.Contains((m.Adapter, m.Output)) || map.Entries.Any(e => e.Device == m.Device)) continue;
            usedOut.Add((m.Adapter, m.Output));
            map.Entries.Add(new CaptureMapEntry { Device = m.Device, Adapter = m.Adapter, Output = m.Output, Transpose = m.Transpose });
            map.Notes.Add($"{screens.First(s => s.Device == m.Device).Name} = card {m.Adapter} output {m.Output}" + (m.Transpose != 0 ? " turned " + (m.Transpose == 1 ? "clockwise" : "anticlockwise") : "") + $" (difference {m.Diff:0.0}, likeness {m.Corr:0.00})");
        }
        foreach (var s in screens.Where(s => map.Entries.All(e => e.Device != s.Device)))
            map.Notes.Add($"{s.Name}: no output matched it, so GDI capture is used" + (scored.Where(x => x.Device == s.Device).OrderBy(x => x.Diff).FirstOrDefault() is { Device.Length: > 0 } best ? $" (nearest: card {best.Adapter} output {best.Output}, difference {best.Diff:0.0}, likeness {best.Corr:0.00})" : ""));
        return map;
    }

    /// <summary>How alike two grey frames are in their pattern, whatever their brightness: 1 = the same, 0 = unrelated, -1 = opposite.</summary>
    public static double Correlation(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 0;
        double ma = a.Average(x => (double)x), mb = b.Average(x => (double)x), num = 0, da = 0, db = 0;
        for (int i = 0; i < a.Length; i++) { num += (a[i] - ma) * (b[i] - mb); da += (a[i] - ma) * (a[i] - ma); db += (b[i] - mb) * (b[i] - mb); }
        return da == 0 || db == 0 ? 0 : num / Math.Sqrt(da * db);
    }

    /// <summary>Mean difference between two grey frames of the same size (0 = the same, 255 = opposite).</summary>
    public static double Diff(byte[] a, byte[] b)
    {
        if (a.Length != b.Length || a.Length == 0) return 255;
        long sum = 0;
        for (int i = 0; i < a.Length; i++) sum += Math.Abs(a[i] - b[i]);
        return (double)sum / a.Length;
    }

    /// <summary>Turns a w x h grey frame by 90 degrees (the result is h wide and w tall).</summary>
    public static byte[] Rotate(byte[] f, int w, int h, bool clockwise)
    {
        var o = new byte[f.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                // clockwise: the top row becomes the right column, top to bottom
                int nx = clockwise ? h - 1 - y : y;
                int ny = clockwise ? x : w - 1 - x;
                o[ny * h + nx] = f[y * w + x];
            }
        return o;
    }

    static byte[]? RunGrab(string exe, List<string> args)
    {
        try
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return null;
            using var ms = new MemoryStream();
            var copy = p.StandardOutput.BaseStream.CopyToAsync(ms);
            var err = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15_000)) { try { p.Kill(true); } catch { } return null; }
            copy.Wait(2000);
            return p.ExitCode == 0 && ms.Length > 0 ? ms.ToArray() : null;
        }
        catch (Exception) { return null; }
    }
}
