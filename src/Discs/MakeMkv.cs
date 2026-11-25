using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace HashBoard.Discs;

// Reading MakeMKV's "robot" output (makemkvcon -r): one line per fact, e.g.
//   DRV:0,2,999,12,"BD-RE HL-DT-ST BD-RE WH16NS40","TERMINATOR_2","E:"
//   CINFO:2,0,"Terminator 2: Judgment Day"
//   TINFO:0,9,0,"2:16:51"          (title 0, attribute 9 = duration)
//   PRGV:1234,5678,65536            (progress: current, total, max)
//   MSG:5005,0,1,"Copy complete. 1 titles saved.",...
// Only these parsers look at MakeMKV's words; everything else uses what they return.

public sealed record DiscDrive(int Index, string Letter, string DriveName, string DiscLabel, bool HasDisc);

public sealed record DiscTitle(int Index, string Name, TimeSpan Duration, long Bytes, int Chapters, string Source, string OutputFile);

public sealed record DiscInfo(string Name, string Volume, IReadOnlyList<DiscTitle> Titles, IReadOnlyList<string> Messages);

public static class MakeMkv
{
    // MakeMKV's attribute ids (apdefs.h)
    const int AName = 2, AChapters = 8, ADuration = 9, ABytes = 11, ASource = 16, AOutputFile = 27, AVolume = 32;

    /// <summary>Splits a robot line's values: numbers and "quoted, strings" (with \" escapes).</summary>
    public static List<string> Values(string text)
    {
        var list = new List<string>();
        var sb = new StringBuilder();
        bool quoted = false, wasQuoted = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (quoted)
            {
                if (c == '\\' && i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i++; }
                else if (c == '"') quoted = false;
                else sb.Append(c);
            }
            else if (c == '"') { quoted = true; wasQuoted = true; }
            else if (c == ',') { list.Add(wasQuoted ? sb.ToString() : sb.ToString().Trim()); sb.Clear(); wasQuoted = false; }
            else sb.Append(c);
        }
        list.Add(wasQuoted ? sb.ToString() : sb.ToString().Trim());
        return list;
    }

    static (string Kind, List<string> Values)? Line(string line)
    {
        int colon = line.IndexOf(':');
        if (colon <= 0 || colon > 6) return null;
        return (line[..colon], Values(line[(colon + 1)..]));
    }

    static int Int(string s) => int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;

    /// <summary>The drives MakeMKV sees ("info disc:9999"). A drive slot with no drive in it is left out.</summary>
    public static List<DiscDrive> ParseDrives(IEnumerable<string> lines)
    {
        var list = new List<DiscDrive>();
        foreach (var raw in lines)
        {
            if (Line(raw) is not ("DRV", var v) || v.Count < 7) continue;
            string name = v[4], label = v[5], device = v[6];
            if (name.Length == 0 && device.Length == 0) continue;       // an empty slot
            list.Add(new DiscDrive(Int(v[0]), device.TrimEnd('\\'), name, label, label.Length > 0));
        }
        return list;
    }

    /// <summary>A disc's name and titles ("info disc:N"), and MakeMKV's messages (shown when something is wrong).</summary>
    public static DiscInfo ParseInfo(IEnumerable<string> lines)
    {
        string name = "", volume = "";
        var titles = new SortedDictionary<int, Dictionary<int, string>>();
        var messages = new List<string>();
        foreach (var raw in lines)
        {
            if (Line(raw) is not var (kind, v)) continue;
            switch (kind)
            {
                case "CINFO" when v.Count >= 3:
                    if (Int(v[0]) == AName) name = v[2];
                    else if (Int(v[0]) == AVolume) volume = v[2];
                    break;
                case "TINFO" when v.Count >= 4:
                    int t = Int(v[0]);
                    if (t < 0) break;
                    if (!titles.TryGetValue(t, out var attrs)) titles[t] = attrs = new();
                    attrs[Int(v[1])] = v[3];
                    break;
                case "MSG" when v.Count >= 4:
                    messages.Add(v[3]);
                    break;
            }
        }
        var list = titles.Select(kv =>
        {
            string A(int id) => kv.Value.GetValueOrDefault(id, "");
            TimeSpan.TryParseExact(A(ADuration), new[] { @"h\:mm\:ss", @"hh\:mm\:ss", @"m\:ss" }, CultureInfo.InvariantCulture, out var d);
            long.TryParse(A(ABytes), NumberStyles.Integer, CultureInfo.InvariantCulture, out var bytes);
            int.TryParse(A(AChapters), NumberStyles.Integer, CultureInfo.InvariantCulture, out var ch);
            return new DiscTitle(kv.Key, A(AName), d, bytes, ch, A(ASource), A(AOutputFile));
        }).ToList();
        return new DiscInfo(name, volume, list, messages);
    }

    /// <summary>The main film: the longest title (the biggest when two are as long).</summary>
    public static DiscTitle? MainTitle(IEnumerable<DiscTitle> titles) =>
        titles.OrderByDescending(t => t.Duration).ThenByDescending(t => t.Bytes).FirstOrDefault();

    /// <summary>A progress line (PRGV:current,total,max) as 0..1 of the whole job, or null.</summary>
    public static double? Progress(string line)
    {
        if (Line(line) is not ("PRGV", var v) || v.Count < 3) return null;
        double total = Int(v[1]), max = Int(v[2]);
        return max > 0 && total >= 0 ? Math.Clamp(total / max, 0, 1) : null;
    }

    /// <summary>A message line's text (MSG:code,flags,count,"text",...), or null.</summary>
    public static string? Message(string line) => Line(line) is ("MSG", var v) && v.Count >= 4 ? v[3] : null;

    /// <summary>MakeMKV's words that mean it won't work until the owner does something (registration, an old version).</summary>
    public static string? Blocker(IEnumerable<string> messages)
    {
        foreach (var m in messages)
        {
            var l = m.ToLowerInvariant();
            if (l.Contains("evaluation period") || l.Contains("registration key") || l.Contains("expired"))
                return "MakeMKV says its free period has run out: it needs the current beta key (MakeMKV: Help > Register).";
            if (l.Contains("too old")) return "MakeMKV says this version is too old: get the newest from makemkv.com.";
        }
        return null;
    }

    /// <summary>A film name from a disc label: "TERMINATOR_2_JUDGMENT_DAY" → "Terminator 2 Judgment Day".</summary>
    public static string CleanName(string label)
    {
        var s = Regex.Replace(label.Replace('_', ' ').Replace('.', ' '), @"\s+", " ").Trim();
        s = Regex.Replace(s, @"\b(DISC|DISK|D)\s*\d+\b", "", RegexOptions.IgnoreCase).Trim();
        s = Regex.Replace(s, @"\b(BLU\s*RAY|BLURAY|BD|DVD|UHD|4K)\b", "", RegexOptions.IgnoreCase).Trim();
        if (s.Length == 0) return "";
        // Only labels in capitals are re-cased; a name with its own capitals is kept as it is.
        if (s.Any(char.IsLower)) return s;
        var words = s.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] small = { "a", "an", "the", "and", "of", "in", "on", "at", "to", "for", "vs" };
        for (int i = 0; i < words.Length; i++)
        {
            if (i > 0 && small.Contains(words[i])) continue;
            if (Regex.IsMatch(words[i], "^(i|ii|iii|iv|v|vi|vii|viii|ix|x)$")) { words[i] = words[i].ToUpperInvariant(); continue; }
            words[i] = char.ToUpperInvariant(words[i][0]) + words[i][1..];
        }
        return string.Join(' ', words);
    }

    /// <summary>The library's folder and file name for a film: "Terminator 2: Judgment Day", 1991 → "Terminator 2 - Judgment Day (1991)".</summary>
    public static string LibraryName(string title, int? year)
    {
        var t = title.Replace(": ", " - ").Replace(':', '-');
        t = new string(t.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? ' ' : c).ToArray());
        t = Regex.Replace(t, @"\s+", " ").Trim().TrimEnd('.');
        if (t.Length == 0) t = "Untitled disc";
        return year is int y and > 1880 and < 2200 ? $"{t} ({y})" : t;
    }

    /// <summary>The arguments for reading a disc, or ripping one title of it into a folder.</summary>
    public static string InfoArgs(int drive) => $"-r --cache=1 --noscan info disc:{drive}";
    public static string DrivesArgs => "-r --cache=1 info disc:9999";
    public static string RipArgs(int drive, int title, string folder) => $"-r --progress=-same --noscan mkv disc:{drive} {title} \"{folder.TrimEnd('\\')}\"";
}
