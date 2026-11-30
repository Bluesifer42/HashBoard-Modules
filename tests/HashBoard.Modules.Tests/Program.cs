// Logic checks for the modules in this repository (no HashBoard, no window):
//   dotnet run --project tests/HashBoard.Modules.Tests -c Release
using HashBoard.Archivist;
using HashBoard.Discs;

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

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
