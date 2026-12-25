// Logic checks for the modules in this repository (no HashBoard, no window):
//   dotnet run --project tests/HashBoard.Modules.Tests -c Release
using HashBoard.Archivist;
using HashBoard.Discs;
using System.IO;
using HashBoard.Lights;
using HashBoard.Recorder;

int passed = 0, failed = 0;
void Check(string label, bool ok)
{
    if (ok) passed++; else failed++;
    Console.WriteLine((ok ? "PASS " : "FAIL ") + label);
}

// ------------------------------------------------------------------ discs: MakeMKV's robot output
var drives = MakeMkv.ParseDrives(new[]
{
    "MSG:1005,0,1,\"MakeMKV v1.17.7 win(x64-release) started\",\"%1 started\",\"MakeMKV v1.17.7 win(x64-release)\"",
    "DRV:0,2,999,12,\"BD-RE HL-DT-ST BD-RE  WH16NS40 1.05\",\"TERMINATOR_2\",\"E:\"",
    "DRV:1,0,999,0,\"DVD-RAM TSSTcorp\",\"\",\"F:\"",
    "DRV:2,256,999,0,\"\",\"\",\"\"",
});
Check("discs: drives are read; an empty slot is left out; a drive without a disc says so",
    drives.Count == 2 && drives[0] is { Index: 0, Letter: "E:", DiscLabel: "TERMINATOR_2", HasDisc: true } && drives[1] is { Letter: "F:", HasDisc: false });
var info = MakeMkv.ParseInfo(new[]
{
    "CINFO:1,6209,\"Blu-ray disc\"",
    "CINFO:2,0,\"Terminator 2: Judgment Day\"",
    "CINFO:32,0,\"TERMINATOR_2\"",
    "TCOUNT:3",
    "TINFO:0,8,0,\"34\"", "TINFO:0,9,0,\"2:16:51\"", "TINFO:0,11,0,\"31876243456\"", "TINFO:0,16,0,\"00800.mpls\"", "TINFO:0,27,0,\"title_t00.mkv\"",
    "TINFO:1,9,0,\"0:04:10\"", "TINFO:1,11,0,\"912345678\"",
    "TINFO:2,9,0,\"2:16:51\"", "TINFO:2,11,0,\"29000000000\"",
    "MSG:3307,0,2,\"File 00800.mpls was added as title #0\",\"File %1 was added as title #%2\",\"00800.mpls\",\"0\"",
});
Check("discs: a disc's name and titles are read", info.Name == "Terminator 2: Judgment Day" && info.Volume == "TERMINATOR_2" && info.Titles.Count == 3
    && info.Titles[0] is { Duration.TotalMinutes: > 136, Bytes: 31876243456, Chapters: 34, Source: "00800.mpls", OutputFile: "title_t00.mkv" });
Check("discs: the main film is the longest title, the bigger one when two are as long", MakeMkv.MainTitle(info.Titles)?.Index == 0);
Check("discs: quoted values keep their commas and escaped quotes", MakeMkv.Values("1,\"a, b\",\"say \\\"hi\\\"\"").SequenceEqual(new[] { "1", "a, b", "say \"hi\"" }));
Check("discs: progress is the whole job's (PRGV total of max)", MakeMkv.Progress("PRGV:100,32768,65536") == 0.5 && MakeMkv.Progress("MSG:1,2,3,\"x\"") == null);
Check("discs: an expired free period is spotted and explained",
    MakeMkv.Blocker(new[] { "Evaluation period has expired. Shareware functionality is now disabled." })?.Contains("beta key") == true && MakeMkv.Blocker(new[] { "Copy complete. 1 titles saved." }) == null);
Check("discs: disc labels become film names (capitals re-cased, disc numbers and format words dropped, Roman numerals kept)",
    MakeMkv.CleanName("TERMINATOR_2_JUDGMENT_DAY") == "Terminator 2 Judgment Day" && MakeMkv.CleanName("THE_LORD_OF_THE_RINGS_DISC_1") == "The Lord of the Rings"
    && MakeMkv.CleanName("ROCKY_IV_BLURAY") == "Rocky IV" && MakeMkv.CleanName("Alien") == "Alien");
Check("discs: library names suit Jellyfin and Windows (a colon becomes \" - \", the year in brackets)",
    MakeMkv.LibraryName("Terminator 2: Judgment Day", 1991) == "Terminator 2 - Judgment Day (1991)" && MakeMkv.LibraryName("What? Why/Not*", null) == "What Why Not"
    && MakeMkv.LibraryName("Alien", 99) == "Alien" && MakeMkv.LibraryName("  ", null) == "Untitled disc");
Check("discs: the rip's arguments name the drive, the title and the folder (quoted)",
    MakeMkv.RipArgs(0, 3, @"F:\.hashboard-rips\x\") == "-r --progress=-same --noscan mkv disc:0 3 \"F:\\.hashboard-rips\\x\"");

// ------------------------------------------------------------------ archivist: its API's answers, read tolerantly
var status = ArchivistApi.ParseStatus("""
    {"app":"Archivist","version":"1.1.0","jobs":{"active":1,"queued":2,"done":57,"failed":0,"held_for_vpn":3,"total":63},
     "downloading":[{"gid":"a","name":"Nosferatu (1922)","state":"active","progress":0.25,"speed":1048576,"eta_seconds":120,"size":734003200}],"vpn":{}}
    """);
Check("archivist: its status is read (counts, downloads with progress, speed and time left)",
    status is { Version: "1.1.0", Active: 1, Queued: 2, Done: 57, Held: 3, Total: 63 } && status.Downloading.Single() is { Name: "Nosferatu (1922)", Progress: 0.25, Speed: 1048576, EtaSeconds: 120 });
Check("archivist: an Archivist from before the tidy list (no finished list) reads as nothing finished, kept 3 days",
    status is { Finished.Count: 0, FinishedDays: 3 });
var tidy = ArchivistApi.ParseStatus("""
    {"version":"1.4.0","jobs":{"done":2},"downloading":[],"finished_days":7,"finished":[
      {"gid":"f1","name":"The Long Road (2004)","pill":"2160p BluRay","category":"movies","finished_at":1764158400,"recent":true,"renaming":false,"dupe":true,"dkey":"the long road|2004"},
      {"gid":"f2","name":"Old Film (1950)","pill":"","category":"movies","finished_at":null,"recent":false,"renaming":false,"dupe":false,"dkey":"old film|1950"},
      {"name":"no gid: skipped"}]}
    """);
Check("archivist: what has finished is read (recent or folded, when, duplicates); a row without an id is skipped",
    tidy is { FinishedDays: 7, Finished.Count: 2 } && tidy.Finished[0] is { Recent: true, Dupe: true, DupeKey: "the long road|2004", Pill: "2160p BluRay" }
    && tidy.Finished[0].At == DateTimeOffset.FromUnixTimeSeconds(1764158400).LocalDateTime && tidy.Finished[1] is { Recent: false, At: null });
var copies = ArchivistApi.ParseDupes("""
    [{"gid":"f1","display":"The Long Road (2004)","name":"x","pill":"2160p BluRay","state":"moved","size":58000000000,"path":"F:\\Media\\Movies\\The Long Road (2004)"},
     {"gid":"f9","display":"","name":"The.Long.Road.2004.720p","pill":"720p","state":"active","size":0,"path":null}]
    """);
Check("archivist: a duplicate's copies are read (its folder, or none while it's downloading)",
    copies.Count == 2 && copies[0] is { Gid: "f1", Path: @"F:\Media\Movies\The Long Road (2004)", Size: 58000000000 } && copies[1] is { Name: "The.Long.Road.2004.720p", Path: null }
    && ArchivistApi.ParseDupes("{}").Count == 0 && ArchivistApi.ParseDupes("nope").Count == 0);
var whenNow = new DateTime(2026, 11, 26, 15, 0, 0);
Check("archivist: when a download finished is said plainly",
    ArchivistPage.When(new DateTime(2026, 11, 26, 9, 5, 0), whenNow) == "today 09:05" && ArchivistPage.When(new DateTime(2026, 11, 25, 23, 0, 0), whenNow) == "yesterday 23:00"
    && ArchivistPage.When(new DateTime(2026, 11, 22, 18, 40, 0), whenNow) == "Sunday 18:40" && ArchivistPage.When(new DateTime(2026, 11, 12, 8, 0, 0), whenNow) == "12 Nov"
    && ArchivistPage.When(new DateTime(2025, 3, 3, 8, 0, 0), whenNow) == "3 Mar 2025" && ArchivistPage.KeepText(0) == "Always" && ArchivistPage.KeepText(1) == "1 day");
// The VPN as Archivist (2.0) sees it: HashBoard's VPN passed on, plus Archivist's own part (downloads, what's held).
var vpn = ArchivistApi.ParseVpn("""
    {"hashboard":true,"provider":"windscribe","connected":false,"connecting":false,"location":"","chosen_location":"Amsterdam","automatic":true,
     "proxy":"socks5h://127.0.0.1:9119","address":null,"data_used":1342177280,"data_limit":10737418240,"data_left":9395240960,"proven":null,
     "downloads_through_vpn":true,"holding_downloads":true,
     "paused_by_vpn":[{"gid":"x","name":"Big Buck Bunny (2008)","since":"2026-11-30T10:00:00"},{"gid":"y","name":"Sintel (2010)","since":1764500000}],
     "bound_to":null,"problem":"Choose a location first.","note":"Choose a location first: automatic never connects without one."}
    """);
Check("archivist: its view of HashBoard's VPN is read (on or off, where, automatic, the route, sizes as numbers, what's held and since when); unknowns stay unknown",
    vpn is { HashBoard: true, Provider: "windscribe", Connected: false, Connecting: false, ChosenLocation: "Amsterdam", Automatic: true, Proxy: "socks5h://127.0.0.1:9119",
             Address: null, Proven: null, DownloadsThroughVpn: true, Holding: true, BoundTo: null, Problem: "Choose a location first.", DataUsed: "1.3 GB", DataLimit: "10.0 GB" }
    && vpn.Held.Count == 2 && vpn.Held[0] is { Gid: "x", Name: "Big Buck Bunny (2008)" } && vpn.Held[0].Since == new DateTime(2026, 11, 30, 10, 0, 0)
    && vpn.Held[1].Since == DateTimeOffset.FromUnixTimeSeconds(1764500000).LocalDateTime && vpn.Note.StartsWith("Choose a location"));
Check("archivist: what the page shows of the VPN changes when what's held changes (names too, not only how many)",
    vpn!.Sig().Contains("Sintel (2010)") && vpn.Sig() != (vpn with { Held = new[] { vpn.Held[0], vpn.Held[0] } }).Sig());
Check("archivist: connected, its address, the downloader's tie and HashBoard's check are read",
    ArchivistApi.ParseVpn("""{"hashboard":true,"connected":true,"location":"Atlanta","address":"10.112.4.9","bound_to":"10.112.4.9","proven":true,"paused_by_vpn":[]}""")
        is { Connected: true, Location: "Atlanta", Address: "10.112.4.9", BoundTo: "10.112.4.9", Proven: true, Held.Count: 0 });
Check("archivist: an Archivist from before 2.0 (no word of HashBoard) reads as such; a held count without a list still counts",
    ArchivistApi.ParseVpn("""{"provider":"windscribe","auto":true,"downloads_through_vpn":true,"paused_by_vpn":3}""") is { HashBoard: null, Automatic: false, DownloadsThroughVpn: true, Held.Count: 3 }
    && ArchivistApi.ParseVpn("""{"hashboard":false,"problem":"HashBoard isn't answering."}""") is { HashBoard: false, Problem: "HashBoard isn't answering." });
Check("archivist: an answer that isn't JSON, or isn't the expected shape, gives nothing or blanks (never an error)",
    ArchivistApi.ParseStatus("<html>") == null && ArchivistApi.ParseVpn("<html>") == null && ArchivistApi.ParseVpn("[]") is { Provider: "", HashBoard: null, Held.Count: 0 }
    && ArchivistApi.ParseSources("{}").Count == 0);

// The VPN in short, in Archivist's status
var withVpn = ArchivistApi.ParseStatus("""
    {"version":"2.0.0","jobs":{"held_for_vpn":2},"vpn":{"hashboard":true,"connected":false,"location":"","downloads_through_vpn":true,"holding_downloads":true,
     "paused_by_vpn":2,"problem":"The VPN is off.","data_used":1342177280,"data_limit":null}}
    """);
Check("archivist: the VPN in short is read from its status (held count, why); without one there's none",
    withVpn?.Vpn is { HashBoard: true, Connected: false, DownloadsThroughVpn: true, Holding: true, Paused: 2, Problem: "The VPN is off.", DataUsed: "1.3 GB", DataLimit: "" }
    && withVpn.Held == 2 && ArchivistApi.ParseStatus("""{"version":"1.0.0"}""")?.Vpn == null);

// What the VPN card says
static VpnState Vs(bool? hashboard = true, string provider = "windscribe", bool connected = false, bool automatic = true, string problem = "", int held = 0,
    bool downloads = true, string location = "", string? bound = null, string note = "") =>
    new(hashboard, provider, connected, false, location, "Amsterdam", automatic, "socks5h://127.0.0.1:9119", null, "1.3 GB", "10.0 GB", "8.7 GB", null, downloads, held > 0,
        Enumerable.Range(0, held).Select(i => new HeldDownload("g" + i, "Film " + i, null)).ToList(), bound, problem, note);
var resting = ArchivistPage.VpnCardView(Vs(note: "Off until something needs it."));
Check("archivist card: automatic and off with nothing waiting is normal (grey, no warning; HashBoard's note isn't said twice): " + resting.Title,
    resting is { Title: "Off until something needs it", Dot: "Muted", Border: "Border" } && !resting.Lines.Any(l => l.Warn)
    && resting.Lines.Count(l => l.Text.StartsWith("Off until")) == 0 && resting.Lines.Any(l => l.Text == "Used 1.3 GB of 10.0 GB this month (8.7 GB left).")
    && resting.Lines.Any(l => l.Text.StartsWith("Downloads go through the VPN: while it's off they wait")));
var heldCard = ArchivistPage.VpnCardView(Vs(automatic: false, problem: "The VPN is off.", held: 2, note: "Only when you connect it."));
Check("archivist card: downloads held say how many and why, in the warning colour: " + heldCard.Lines[0].Text,
    heldCard is { Title: "Off", Dot: "Warn", Border: "Warn" } && heldCard.Lines[0] == new CardLine("2 downloads are waiting for the VPN. The VPN is off.", true)
    && heldCard.Lines.Any(l => l.Text == "Automatic is off: it's on only when you connect it.") && !heldCard.Lines.Any(l => l.Text == "Only when you connect it."));
Check("archivist card: with automatic on and nothing wrong, HashBoard is switching it on for them",
    ArchivistPage.VpnCardView(Vs(held: 1)).Lines[0].Text == "1 download is waiting for the VPN. HashBoard is switching it on for them.");
var onCard = ArchivistPage.VpnCardView(Vs(connected: true, location: "Atlanta", bound: "10.112.4.9"));
Check("archivist card: on says where, and that downloads go through it (tied to the VPN)",
    onCard is { Title: "On, connected to Atlanta", Dot: "Accent", Border: "Accent" } && onCard.Lines.Any(l => l.Text == "Downloads go through it: the downloader is tied to the VPN (10.112.4.9)."));
Check("archivist card: downloads on the home connection are said so",
    ArchivistPage.VpnCardView(Vs(downloads: false)).Lines.Any(l => l.Text.StartsWith("Downloads use your home connection")));
Check("archivist card: no VPN chosen, Archivist unable to reach HashBoard, an Archivist from before 2.0, and no answer each say so",
    ArchivistPage.VpnCardView(Vs(provider: "none")) is { Title: "No VPN is chosen on HashBoard's VPN page", Dot: "Warn" }
    && ArchivistPage.VpnCardView(Vs(hashboard: false, problem: "HashBoard isn't answering.")) is { Title: "Archivist can't reach HashBoard's VPN", Dot: "Danger" } cant
        && cant.Lines.Any(l => l is { Text: "HashBoard isn't answering.", Warn: true })
    && ArchivistPage.VpnCardView(Vs(hashboard: null)) is { Title: "This Archivist doesn't use HashBoard's VPN" } old && old.Lines[0].Text.Contains("Archivist 2.0")
    && ArchivistPage.VpnCardView(null) is { Title: "Not known: Archivist isn't answering", Lines.Count: 0 });

Check("archivist: its search sources are listed", ArchivistApi.ParseSources("""{"sources":[{"id":"archive","name":"Internet Archive","kind":"archive","enabled":true,"vpn":false,"builtin":true}]}""").Single() is { Builtin: true, Vpn: false });
Check("archivist: a source's address and whether it has a key are read (the key itself never comes back)",
    ArchivistApi.ParseSources("""{"sources":[{"id":"a1","name":"Mine","kind":"torznab","enabled":true,"vpn":true,"builtin":false,"url":"https://x/api","has_key":true,"key_hint":"4321"}]}""").Single()
        is { Url: "https://x/api", HasKey: true, KeyHint: "4321", Builtin: false });

// categories
var cats = ArchivistApi.ParseCategories("""{"categories":[{"name":"movies","dest":"F:\\Media\\Movies","mode":"movie"},{"name":"misc","dest":"D:\\x"},{"name":"","dest":"D:\\y"}]}""");
Check("archivist: categories are read (no mode = as it is; a nameless one is left out)",
    cats.Count == 2 && cats[0] == new CategoryRow("movies", @"F:\Media\Movies", "movie") && cats[1].Mode == "flat" && ArchivistApi.ParseCategories("nope").Count == 0);
Check("archivist: how a category's files are put away, in words",
    ArchivistPage.ModeText("movie") == "films: Title (Year)" && ArchivistPage.ModeText("tv") == "shows: Show\\Season NN" && ArchivistPage.ModeText("flat") == "as it is");

// ------------------------------------------------------------------ recorder: screens, plans, ffmpeg's lists, names, times
var s1 = new ScreenInfo(0, @"\\.\DISPLAY1", new PixelRect(0, 0, 1920, 1080), true);
var s2 = new ScreenInfo(0, @"\\.\DISPLAY5", new PixelRect(1920, -854, 1080, 1920), false);
var numbered = Screens.Number(new[] { s2, s1 });
Check("record: the main screen is screen 1, the others follow by position", numbered[0] is { Number: 1, Device: @"\\.\DISPLAY1" } && numbered[1] is { Number: 2, Portrait: true });
var map = new CaptureMap { Layout = Screens.Layout(numbered), Entries = { new CaptureMapEntry { Device = @"\\.\DISPLAY1", Adapter = 1, Output = 1 } } };
var matched = Screens.WithMap(numbered, map);
Check("record: the capture map lays the card's outputs over the screens; a screen not in it takes GDI capture; a map for another layout is ignored",
    matched[0] is { Adapter: 1, Output: 1, Transpose: 0, FastCapture: true } && matched[1] is { Adapter: null, FastCapture: false }
    && Screens.WithMap(numbered, new CaptureMap { Layout = "other", Entries = map.Entries })[0].FastCapture == false && Screens.Layout(numbered).Contains(@"\\.\DISPLAY5=1920,-854,1080,1920"));
var tiny = new byte[] { 1, 2, 3, 4, 5, 6 };      // 3 wide, 2 tall
Check("record: a frame turns clockwise and anticlockwise (3x2 becomes 2x3), and a turn each way comes back",
    CaptureProbe.Rotate(tiny, 3, 2, true).SequenceEqual(new byte[] { 4, 1, 5, 2, 6, 3 }) && CaptureProbe.Rotate(tiny, 3, 2, false).SequenceEqual(new byte[] { 3, 6, 2, 5, 1, 4 })
    && CaptureProbe.Rotate(CaptureProbe.Rotate(tiny, 3, 2, true), 2, 3, false).SequenceEqual(tiny));
Check("record: frames are compared by their mean difference", CaptureProbe.Diff(new byte[] { 0, 10 }, new byte[] { 10, 0 }) == 10 && CaptureProbe.Diff(tiny, tiny) == 0 && CaptureProbe.Diff(tiny, new byte[1]) == 255);
// A pretend laptop like this one: the card opens outputs 0 and 1 only; output 1 is the portrait screen, sideways; output 0 is some other picture.
static byte[] Pat(int w, int h, int seed) => Enumerable.Range(0, w * h).Select(i => (byte)((i * 37 + seed * 11 + (i / w) * 5) % 256)).ToArray();
var portraitShot = Pat(36, 64, 2);
var grabWas = CaptureProbe.Grab;
var asked = new List<string>();
CaptureProbe.Grab = (_, args) =>
{
    var text = string.Join(" ", args); asked.Add(text);
    if (text.Contains("gdigrab")) return text.Contains("-offset_x 1920") ? portraitShot : Pat(64, 36, 1);
    if (text.Contains("output_idx=1") && (text.Contains("dx:0") || text.Contains("dx:1"))) return CaptureProbe.Rotate(portraitShot, 36, 64, false);   // both cards list the portrait screen
    if (text.Contains("output_idx=0") && text.Contains("dx:0")) return Pat(64, 36, 7);
    return null;
};
var probed = CaptureProbe.Probe("ffmpeg", numbered);
CaptureProbe.Grab = grabWas;
Check("record: the probe matches outputs to screens by looking, turning a portrait frame both ways; the same screen listed by both cards counts once; what matches nothing is left out",
    probed.Entries.Count == 1 && probed.Entries[0] is { Device: @"\\.\DISPLAY5", Adapter: 0, Output: 1, Transpose: 1 } && probed.Layout == Screens.Layout(numbered)
    && probed.Notes.Any(n => n.StartsWith("Screen 1: no output matched")) && probed.Notes.Any(n => n.Contains("3 outputs (2 different)"))
    && asked.Count(a => a.Contains("gdigrab")) == 2 && asked.Any(a => a.Contains("dx:1")));
Check("record: likeness tells a screen from another dark one where the mean difference can't",
    CaptureProbe.Correlation(tiny, tiny) == 1 && CaptureProbe.Correlation(tiny, tiny.Reverse().ToArray()) == -1 && Math.Abs(CaptureProbe.Correlation(new byte[] { 1, 2, 1, 2 }, new byte[] { 5, 5, 5, 5 })) == 0);
var caps = FfmpegCaps.Parse(@"C:\ffmpeg\bin\ffmpeg.exe", "ffmpeg version 8.1-essentials_build-www.gyan.dev Copyright (c) 2000-2026\nbuilt with gcc",
    " ..FV....... ddagrab           Grab Windows Desktop images using Desktop Duplication API\n ... crop              Crop the input video.",
    " D  dshow           DirectShow capture\n D  gdigrab         GDI API Windows frame grabber",
    " V....D h264_nvenc           NVIDIA NVENC H.264 encoder (codec h264)\n V..... libx264              libx264 H.264 / AVC\n A....D aac                  AAC (Advanced Audio Coding)");
Check("record: ffmpeg's lists are read (version, the captures, the video encoders; the card's encoder first)",
    caps is { Version: "8.1-essentials_build-www.gyan.dev", Ddagrab: true, Gdigrab: true, Encoder: "h264_nvenc" } && caps.Encoders.Contains("libx264") && !caps.Encoders.Contains("aac"));
var noNv = FfmpegCaps.Parse("x", "", "", " D  gdigrab  x", " V..... libx264  x");
Check("record: without the card's encoders, x264 is used; without captures, nothing can be recorded", noNv is { Encoder: "libx264", Ddagrab: false, CanCapture: true } && FfmpegCaps.Parse("x", "", "", "", "").CanCapture == false);
var cfg = new RecorderSettings { FrameRate = 30, Quality = "better", ShowMouse = true };
var (tScreen1, _) = CapturePlan.ChooseTarget("screen:1", matched, "", "", Array.Empty<WindowInfo>());
var (p1, _) = CapturePlan.Make(tScreen1!, matched, caps, cfg, 1800);
var args1 = p1!.Args(@"D:\out\a.mp4");
Check("record: screen 1 is captured on the card (ddagrab on its adapter and output, a CUDA device for NVENC, hwdownload), fragmented MP4 with a cap",
    p1.Method == CaptureMethod.Ddagrab && args1.SequenceEqual(new[] { "-hide_banner", "-loglevel", "warning", "-nostats", "-progress", "pipe:1", "-init_hw_device", "d3d11va=dx:1", "-init_hw_device", "cuda=cu", "-filter_hw_device", "dx",
        "-f", "lavfi", "-i", "ddagrab=output_idx=1:framerate=30:draw_mouse=1", "-vf", "hwdownload,format=bgra", "-c:v", "h264_nvenc", "-preset", "p4", "-tune", "hq", "-rc", "vbr", "-cq", "23", "-b:v", "0", "-maxrate", "40M", "-bufsize", "80M",
        "-g", "60", "-pix_fmt", "yuv420p", "-movflags", "+frag_keyframe+empty_moov+default_base_moof", "-frag_duration", "1000000", "-flush_packets", "1", "-t", "1800", "-y", @"D:\out\a.mp4" }));
var (tScreen2, _) = CapturePlan.ChooseTarget("screen 2", matched, "", "", Array.Empty<WindowInfo>());
var (p2, _) = CapturePlan.Make(tScreen2!, matched, caps, new RecorderSettings { ShowMouse = false, FrameRate = 60, Quality = "better" }, 600);
var args2 = p2!.Args("b.mp4");
Check("record: the turned screen falls back to gdigrab at its place on the desktop, without the mouse, at 60 fps",
    p2.Method == CaptureMethod.Gdigrab && args2.Skip(6).Take(14).SequenceEqual(new[] { "-f", "gdigrab", "-framerate", "60", "-draw_mouse", "0", "-offset_x", "1920", "-offset_y", "-854", "-video_size", "1080x1920", "-i", "desktop" }) && args2.Contains("-g") && args2[args2.IndexOf("-g") + 1] == "120");
var (tAll, _) = CapturePlan.ChooseTarget("all", matched, "", "", Array.Empty<WindowInfo>());
var (pAll, _) = CapturePlan.Make(tAll!, matched, caps, cfg, 60);
Check("record: all screens is the box round them, with gdigrab", tAll!.Area == new PixelRect(0, -854, 3000, 1934) && pAll!.Method == CaptureMethod.Gdigrab && pAll.Width == 3000 && pAll.Height == 1934);
var (tRegion, _) = CapturePlan.ChooseTarget("region", matched, "10,20,301,201", "", Array.Empty<WindowInfo>());
var (pRegion, _) = CapturePlan.Make(tRegion!, matched, caps, cfg, 60);
Check("record: a region inside one screen uses the card's capture with offsets, and an odd size is cropped even",
    pRegion is { Method: CaptureMethod.Ddagrab, Width: 300, Height: 200 } && pRegion.Args("c.mp4").Contains("ddagrab=output_idx=1:framerate=30:draw_mouse=1:offset_x=10:offset_y=20:video_size=301x201") && pRegion.Args("c.mp4").Contains("hwdownload,format=bgra,crop=300:200:0:0"));
var (tAcross, _) = CapturePlan.ChooseTarget("region", matched, "1800,0,400,300", "", Array.Empty<WindowInfo>());
Check("record: a region across two screens uses gdigrab", CapturePlan.Make(tAcross!, matched, caps, cfg, 60).Plan?.Method == CaptureMethod.Gdigrab);
var turned = Screens.WithMap(numbered, new CaptureMap { Layout = Screens.Layout(numbered), Entries = { new CaptureMapEntry { Device = @"\\.\DISPLAY5", Adapter = 0, Output = 1, Transpose = 1 } } });
var (tTurned, _) = CapturePlan.ChooseTarget("screen:2", turned, "", "", Array.Empty<WindowInfo>());
var pTurned = CapturePlan.Make(tTurned!, turned, caps, cfg, 60).Plan!;
var (tTurnedPart, _) = CapturePlan.ChooseTarget("region", turned, "2000,0,300,200", "", Array.Empty<WindowInfo>());
Check("record: a portrait screen the card opens sideways is taken off the card and turned upright; a part of it takes GDI capture",
    pTurned.Method == CaptureMethod.Ddagrab && pTurned.Args("t.mp4").Contains("hwdownload,format=bgra,transpose=1") && pTurned is { Width: 1080, Height: 1920 }
    && CapturePlan.Make(tTurnedPart!, turned, caps, cfg, 60).Plan!.Method == CaptureMethod.Gdigrab);
Check("record: a region off the desktop, a missing screen and nonsense are refused in words",
    CapturePlan.ChooseTarget("region", matched, "5000,5000,100,100", "", Array.Empty<WindowInfo>()).Why!.Contains("isn't on the desktop")
    && CapturePlan.ChooseTarget("screen:3", matched, "", "", Array.Empty<WindowInfo>()).Why!.Contains("no screen 3") && CapturePlan.ChooseTarget("desk", matched, "", "", Array.Empty<WindowInfo>()).Why!.Contains("Record what?"));
var wins = new[] { new WindowInfo(new IntPtr(1), "Marketeer - Google Chrome", "chrome", new PixelRect(50, 60, 1000, 700)), new WindowInfo(new IntPtr(2), "Backlot", "chrome", new PixelRect(2000, 0, 800, 600)) };
var (tWin, _) = CapturePlan.ChooseTarget("window", matched, "", "marketeer", wins);
Check("record: a window is found by part of its title (case ignored) and recorded where it is",
    tWin is { Kind: TargetKind.Window, Area: { X: 50, Y: 60, Width: 1000, Height: 700 }, WindowTitle: "Marketeer - Google Chrome" } && DesktopWindows.Find(wins, "Backlot")?.Bounds.X == 2000 && DesktopWindows.Find(wins, "nope") == null);
Check("record: no capture at all, and a turned screen on an ffmpeg without gdigrab, are explained",
    CapturePlan.Make(tScreen1!, matched, FfmpegCaps.Parse("x", "", "", "", " V..... libx264  x"), cfg, 60).Why!.Contains("can't capture")
    && CapturePlan.Make(tScreen2!, matched, FfmpegCaps.Parse("x", "", " ..FV....... ddagrab  x", "", " V..... libx264  x"), cfg, 60).Why!.Contains("isn't on the card's capture"));
Check("record: the clip is cut exactly (re-encoded) between the two times, silent, with faststart",
    CapturePlan.ClipArgs("in.mp4", TimeSpan.FromSeconds(3.5), new TimeSpan(0, 1, 2), "h264_nvenc", "best", "out.mp4") is var clip && clip.Take(9).SequenceEqual(new[] { "-hide_banner", "-loglevel", "error", "-ss", "00:00:03.500", "-to", "00:01:02.000", "-i", "in.mp4" })
    && clip.Contains("-cq") && clip[clip.IndexOf("-cq") + 1] == "19" && clip.Contains("-an") && clip.Last() == "out.mp4"
    && CapturePlan.RemuxArgs("w.mp4", "f.mp4").SequenceEqual(new[] { "-hide_banner", "-loglevel", "error", "-i", "w.mp4", "-c", "copy", "-movflags", "+faststart", "-y", "f.mp4" }));
Check("record: ffmpeg's progress lines are read (time so far, size); other lines are ignored",
    CapturePlan.ParseProgress("out_time_us=1500000") == (TimeSpan.FromSeconds(1.5), null) && CapturePlan.ParseProgress("total_size=20480") == (null, 20480L) && CapturePlan.ParseProgress("progress=continue") == (null, null) && CapturePlan.ParseProgress("garbage") == (null, null));
Check("record: times are read as 1:23, 1:02:03, 83 or 1m23s, and shown as 1:23 / 1:02:03",
    CapturePlan.TryParseTime("1:23", out var t1) && t1 == new TimeSpan(0, 1, 23) && CapturePlan.TryParseTime("1:02:03", out var t2) && t2 == new TimeSpan(1, 2, 3) && CapturePlan.TryParseTime("83", out var t3) && t3.TotalSeconds == 83
    && CapturePlan.TryParseTime("1m23s", out var t4) && t4 == new TimeSpan(0, 1, 23) && !CapturePlan.TryParseTime("abc", out _) && CapturePlan.Clock(new TimeSpan(0, 4, 5)) == "4:05" && CapturePlan.Clock(new TimeSpan(1, 2, 3)) == "1:02:03");
Check("record: a cap is read as 10m, 90s, 1h30m or a number of minutes",
    CapturePlan.TryParseDuration("10m", out var d1) && d1.TotalMinutes == 10 && CapturePlan.TryParseDuration("90s", out var d2) && d2.TotalSeconds == 90 && CapturePlan.TryParseDuration("1h30m", out var d3) && d3.TotalMinutes == 90
    && CapturePlan.TryParseDuration("5", out var d4) && d4.TotalMinutes == 5 && !CapturePlan.TryParseDuration("soon", out _) && !CapturePlan.TryParseDuration("0m", out _));
Check("record: files are named by date, what was recorded and the project; bad characters go",
    Naming.For(new DateTime(2026, 12, 8, 21, 5, 0), "Screen 2", "", "ScanGo") == "2026-12-08 21-05 - Screen 2 - ScanGo" && Naming.For(new DateTime(2026, 12, 8, 21, 5, 0), "Screen 2", "Checkout: the bug?", "")
        == "2026-12-08 21-05 - Checkout the bug" && Naming.ProjectOf("agent in ScanGo (1b0fb5e5)") == "ScanGo" && Naming.ProjectOf("agent in D:\\Projects") == "D:\\Projects" && Naming.ProjectOf("hotkey") == "");
Check("record: hotkeys are read (Ctrl+Alt+R, F8, Win+M); a bare letter, an unknown word and nothing are refused",
    Hotkey.TryParse("ctrl + alt + r", out var h1) && h1 is { Modifiers: 3, VirtualKey: 'R', Text: "Ctrl+Alt+R" } && Hotkey.TryParse("F8", out var h2) && h2 is { Modifiers: 0, VirtualKey: 0x77, Text: "F8" }
    && Hotkey.TryParse("Win+M", out var h3) && h3.Modifiers == 8 && !Hotkey.TryParse("R", out _) && !Hotkey.TryParse("Hyper+R", out _) && !Hotkey.TryParse("", out _) && !Hotkey.TryParse("Ctrl+F25", out _));
var ra = HashBoard.Recorder.Args.Parse(new[] { "start", "screen:2", "--for", "10m", "--name", "Checkout test", "--all" });
Check("record: hb record's arguments are read (words, --for and --name with values, bare switches)", ra.Word(0) == "start" && ra.Word(1) == "screen:2" && ra.Get("for") == "10m" && ra.Get("name") == "Checkout test" && ra.Has("all") && !ra.Has("window"));
Check("record: an argument is quoted for ffmpeg only when it needs it", Ffmpeg.Quote("plain") == "plain" && Ffmpeg.Quote(@"D:\My Videos\a.mp4") == "\"D:\\My Videos\\a.mp4\"" && Ffmpeg.Quote("say \"hi\"") == "\"say \\\"hi\\\"\"");
Check("record: when a recording was made is said plainly",
    RecorderPage.When(new DateTime(2026, 12, 8, 9, 5, 0), new DateTime(2026, 12, 8, 15, 0, 0)) == "today 09:05" && RecorderPage.When(new DateTime(2026, 12, 7, 23, 0, 0), new DateTime(2026, 12, 8, 15, 0, 0)) == "yesterday 23:00");

// ------------------------------------------------------------------ lights: colours, and what the keyboard is told
Check("lights: colours are read by name, #RRGGBB and #RGB; nonsense isn't",
    Rgb.TryParse("Warm white", out var ww) && ww.Hex == "#FFAA5A" && Rgb.TryParse("#12ab3F", out var hx) && hx == new Rgb(0x12, 0xAB, 0x3F) && Rgb.TryParse("f0a", out var sh) && sh.Hex == "#FF00AA"
    && !Rgb.TryParse("beige-ish", out _) && !Rgb.TryParse("", out _) && !Rgb.TryParse("#12345", out _));
Check("lights: the colour pad goes red, green, blue and back to red, and white at the bottom",
    Rgb.FromHue(0, 1) == new Rgb(255, 0, 0) && Rgb.FromHue(1 / 3.0, 1) == new Rgb(0, 255, 0) && Rgb.FromHue(2 / 3.0, 1) == new Rgb(0, 0, 255) && Rgb.FromHue(1, 1) == new Rgb(255, 0, 0) && Rgb.FromHue(0.4, 0) == new Rgb(255, 255, 255));
var blue = new LightLook(new Rgb(0, 0, 255), LightEffect.Steady, LightSpeed.Normal);
using (var rgb = new PretendOpenRgb { Keyboard = false })
{
    Check("lights: no keyboard, no light; and OpenRGB that isn't here is said", OpenRgbLight.Find(rgb, TimeSpan.Zero) == null && OpenRgbLight.Find(new PretendOpenRgb { Here = false }, TimeSpan.Zero) == null);
    rgb.Keyboard = true;
    var light = OpenRgbLight.Find(rgb, TimeSpan.Zero);
    Check("lights: the keyboard is found with its eight effects, and looking changes nothing", light is { Name: "Laptop keyboard", Effects.Count: 8 } && rgb.Changes == 0);
    var keeper = new LightKeeper(light!);
    await keeper.Ask(new(2, blue with { Effect = LightEffect.Cycle, Speed = LightSpeed.Fast }));
    Check("lights: OpenRGB is told effect, colour, speed and brightness", keeper.Problem == "" && rgb is { Effect: "Color Cycle", Colour: "#0000FF", Speed: 3, Level: 2 });
    var breathe = blue with { Effect = LightEffect.Breathe, Speed = LightSpeed.Fast };
    await keeper.Ask(new(3, breathe));
    rgb.Watch(); int told = rgb.Changes;
    await Task.Delay(2700);
    Check($"lights: breathing moves by itself, down to its lowest and no lower, and only sends colours ({rgb.Painted} sent, {rgb.Darkest} to {rgb.Lightest})",
        rgb.Painted is > 25 and < 60 && rgb.Darkest is >= 41 and < 60 && rgb.Lightest > 240 && rgb.Changes == told && rgb is { Effect: "Static", Level: 3 });
    await keeper.Ask(new(0, breathe));
    rgb.Watch(); await Task.Delay(300);
    Check("lights: in the dark nothing moves", rgb is { Painted: 0, Level: 0 });
    await keeper.Ask(new(3, breathe));
    rgb.Drop(); await Task.Delay(500); rgb.Watch(); await Task.Delay(300);
    Check("lights: when OpenRGB is closed while a look is moving, it is found again and carries on", keeper.Problem == "" && rgb.Painted > 2 && rgb.Level == 3);
    bool stopped = false; keeper.Stopped += () => stopped = true;
    rgb.Drop(); rgb.Here = false; await Task.Delay(500);
    Check("lights: if it can't be, the movement stops and says why: " + keeper.Problem, stopped && keeper.Problem.Length > 0);
    rgb.Here = true;
    await keeper.Ask(new(9, blue));
    Check("lights: a brightness is held to what the keyboard has", rgb is { Effect: "Static", Level: 3 });
    int sent = rgb.Changes;
    await keeper.Ask(new(9, blue)); await keeper.Ask(new(0, blue)); await keeper.Ask(new(0, blue with { Colour = new(255, 0, 0) }));
    Check("lights: only changes are sent, and a colour picked in the dark waits", rgb.Changes == sent + 1 && rgb is { Level: 0, Colour: "#0000FF" });
    await keeper.Ask(new(0, blue), again: true);
    Check("lights: after a sleep it is told again even though nothing changed", rgb.Changes == sent + 2);
    sent = rgb.Changes;
    Task last = Task.CompletedTask;
    for (int i = 0; i < 50; i++) last = keeper.Ask(new(2, blue with { Colour = new((byte)i, 0, 0) }));
    await last;
    Check("lights: a burst of changes ends on the last one without sending them all", rgb.Changes - sent < 10 && rgb.Colour == "#310000");
    rgb.Drop();
    await keeper.Ask(new(1, blue));
    Check("lights: when OpenRGB was closed meanwhile it is found again", keeper.Problem == "" && rgb is { Colour: "#0000FF", Level: 1 });
    rgb.Refuse = true;
    await keeper.Ask(new(3, blue));
    Check("lights: a change that didn't take is said", keeper.Problem.Contains("didn't take"));
}
using (var settings = System.Text.Json.JsonDocument.Parse(OpenRgbProgram.Settings(4321)))
{
    var on = settings.RootElement.GetProperty("Detectors").GetProperty("detectors").EnumerateObject().ToList();
    Check("lights: OpenRGB is told to look for this keyboard and for nothing else it knows", on.Count > 1900 && on.Where(d => d.Value.GetBoolean()).Select(d => d.Name).SequenceEqual(new[] { "ASUS TUF Laptop" })
        && settings.RootElement.GetProperty("Server").GetProperty("default_host").GetString() == "127.0.0.1");
}
var download = Path.GetTempFileName();
File.WriteAllText(download, "abc");
const string abc = "BA7816BF8F01CFEA414140DE5DAE2223B00361A396177A9CB410FF61F20015AD";
Check("lights: a download is used only when it is exactly the one expected", OpenRgbProgram.Wrong(download, 3, abc) == null && OpenRgbProgram.Wrong(download, 4, abc) != null && OpenRgbProgram.Wrong(download, 3, OpenRgbProgram.Sha256) != null);
File.Delete(download);
var ls = new LightsSettings { Colour = "#FF0000", Effect = LightEffect.Breathe, Level = 3 };
Check("lights: a scene keeps the whole look; the same name replaces it; a blank name is refused",
    ls.Keep("Film") == null && (ls.Colour = "#00FF00") != null && ls.Keep("film") == null && ls.Scenes is [{ Colour: "#00FF00", Level: 3, Effect: LightEffect.Breathe }] && ls.Keep("  ") != null);
// Every effect at every speed and lowest point, twenty times a second for a minute.
IEnumerable<Rgb> Minute(LightLook look) => Enumerable.Range(0, 1200).Select(i => look.At(i / 20.0));
int Light(Rgb c) => Math.Max(c.R, Math.Max(c.G, c.B));
var dimming = Enum.GetValues<LightEffect>().Where(LightLook.HasFloor).SelectMany(e => Enum.GetValues<LightSpeed>().SelectMany(s => Enum.GetValues<LightFloor>().Select(f => blue with { Effect = e, Speed = s, Floor = f }))).ToList();
int Lowest(LightFloor f) => f switch { LightFloor.Dark => 0, LightFloor.Low => 41, LightFloor.Medium => 92, _ => 163 };
var under = dimming.Where(l => Minute(l).Min(Light) < Lowest(l.Floor)).ToList();
Check($"lights: no effect ever goes below its lowest point ({dimming.Count} looks){string.Concat(under.Select(l => "; " + l))}", dimming.Count == 48 && under.Count == 0);
Check("lights: every one of them moves, and reaches near full", dimming.All(l => Minute(l).Max(Light) > 215 && Minute(l).Distinct().Count() > 1));
Check("lights: nothing flashes more than two and a half times a second", dimming.Where(l => l.Effect is LightEffect.Strobe or LightEffect.Heartbeat).All(l =>
{
    var m = Minute(l).Select(Light).ToList();
    double half = (m.Max() + m.Min()) / 2.0;
    return m.Zip(m.Skip(1)).Count(p => p.First < half && p.Second >= half) <= 150;
}));
var two = blue with { Effect = LightEffect.Blend, Second = new Rgb(255, 0, 0) };
Check("lights: two colours goes from one to the other and back", Minute(two).First() == two.Colour && Minute(two).Any(c => c.R > 250 && c.B < 5) && Minute(two).All(c => c.G == 0));
Check("lights: drift stays near its colour, keeps its light, and white goes between warm and cool",
    Minute(blue with { Effect = LightEffect.Drift }).All(c => c.B == 255 && Math.Max(c.R, c.G) < 170) && Minute(new LightLook(new(255, 255, 255), LightEffect.Drift, LightSpeed.Fast)).All(c => Light(c) > 250));
Check("lights: a colour's place on the wheel reads back as the same colour", Rgb.Named.All(n => n.Colour.Hue() is var h && Rgb.FromHue(h.Hue, h.Strength).Times(h.Light) == n.Colour));
Check("lights: what it shows is said plainly", LightsModule.LookWords(blue, 2) == "blue, medium brightness" && LightsModule.LookWords(blue with { Effect = LightEffect.Breathe }, 1) == "blue, breathe (normal, dims to low), low brightness"
    && LightsModule.LookWords(blue with { Effect = LightEffect.Cycle }, 3) == "every colour in turn (normal), high brightness");

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
