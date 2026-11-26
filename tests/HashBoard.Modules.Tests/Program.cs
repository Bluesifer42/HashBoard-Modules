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
var vpn = ArchivistApi.ParseVpn("""
    {"provider":"windscribe","installed":true,"app_running":true,"logged_in":null,"connected":false,"location":"","chosen_location":"Netherlands",
     "adapter":null,"firewall":null,"data_used":1342177280,"data_limit":"10.00 GB","downloads_through_vpn":true,"protected":{"search":false,"downloads":false},
     "holding_downloads":true,"proof":{"at":"2026-11-25T18:48:38","ok":false,"archivist_route":{"ip":"1.2.3.4","loc":"GB"},"home":{"ip":"1.2.3.4","loc":"GB"},"detail":"not connected","current":false},
     "paused_by_vpn":[{"gid":"x"},{"gid":"y"}],"problem":"Windscribe isn't connected","programs":{"archivist":"C:\\py\\python.exe","aria2":"C:\\a\\aria2c.exe"}}
    """);
Check("archivist: its VPN state is read; unknowns stay unknown (sign-in, firewall), sizes as numbers or words",
    vpn is { Provider: "windscribe", Installed: true, LoggedIn: null, Firewall: null, Holding: true, PausedByVpn: 2, ChosenLocation: "Netherlands", DataLimit: "10.00 GB", ProgramArchivist: @"C:\py\python.exe" }
    && vpn.DataUsed == "1.3 GB" && vpn.Proof is { Ok: false, Archivist.Loc: "GB", Downloads: null });
Check("archivist: an answer that isn't JSON, or isn't the expected shape, gives nothing or blanks (never an error)",
    ArchivistApi.ParseStatus("<html>") == null && ArchivistApi.ParseVpn("[]") is { Provider: "", Installed: false } && ArchivistApi.ParseSources("{}").Count == 0);
Check("archivist: its search sources are listed", ArchivistApi.ParseSources("""{"sources":[{"id":"archive","name":"Internet Archive","kind":"archive","enabled":true,"vpn":false,"builtin":true}]}""").Single() is { Builtin: true, Vpn: false });
Check("archivist: a source's address and whether it has a key are read (the key itself never comes back)",
    ArchivistApi.ParseSources("""{"sources":[{"id":"a1","name":"Mine","kind":"torznab","enabled":true,"vpn":true,"builtin":false,"url":"https://x/api","has_key":true,"key_hint":"4321"}]}""").Single()
        is { Url: "https://x/api", HasKey: true, KeyHint: "4321", Builtin: false });
Check("archivist: the VPN settings come with the state (adapter name, hard guard)",
    ArchivistApi.ParseVpn("""{"provider":"adapter","adapter_name_setting":"WireGuard","bind_guard":true}""") is { AdapterSetting: "WireGuard", BindGuard: true });
Check("archivist: automatic mode is read (on, whose connection, what it's doing, minutes it stays on); an older Archivist means off, 10 min",
    ArchivistApi.ParseVpn("""{"provider":"windscribe","auto":true,"auto_connected":true,"auto_note":"Automatic: on for your downloads","linger_min":30}""")
        is { Auto: true, AutoConnected: true, AutoNote: "Automatic: on for your downloads", LingerMin: 30 }
    && ArchivistApi.ParseVpn("""{"provider":"windscribe"}""") is { Auto: false, LingerMin: 10, AutoNote: "" });

// Windscribe's locations, for the picker
var locs = ArchivistApi.ParseLocations("""
    {"locations":[
      {"country":"US East","cc":"US","city":"New York","value":"New York","pro":false,"tz_hours":-5.0},
      {"country":"Japan","cc":"JP","city":"Tokyo","value":"Tokyo","pro":true,"tz_hours":9.0},
      {"country":"Netherlands","cc":"NL","city":"Amsterdam","value":"Amsterdam","pro":false,"tz_hours":1.0},
      {"country":"Romania","cc":"RO","city":"Bucharest","value":"Bucharest","pro":false,"tz_hours":2.0},
      {"country":"Hong Kong","cc":"HK","city":"Hong Kong","value":"Hong Kong","pro":false},
      {"country":"nowhere","value":""}],
     "problem":"","chosen":"Amsterdam","free_plan":true,"fetched_at":"2026-11-26T00:30:00"}
    """)!;
Check("archivist: Windscribe's locations are read (a row without a value is left out)",
    locs.Rows.Count == 5 && locs.Chosen == "Amsterdam" && locs.FreePlan && locs.FetchedAt == new DateTime(2026, 11, 26, 0, 30, 0) && locs.Rows[4].TzHours == null);
Check("archivist: on a free plan the picker shows only what it can use, nearest first (from the UK: Amsterdam, Bucharest, New York; unknown hours last)",
    locs.Usable(0).Select(r => r.City).SequenceEqual(new[] { "Amsterdam", "Bucharest", "New York", "Hong Kong" }));
Check("archivist: on Pro, Pro places are shown too; nearest is from wherever the PC is (here Tokyo's)",
    (locs with { FreePlan = false }).Usable(9).Select(r => r.City).First() == "Tokyo");
Check("archivist: a place reads as city and region, once when they're the same",
    ArchivistPage.LocationLabel(locs.Rows[0]) == "New York · US East" && ArchivistPage.LocationLabel(locs.Rows[4]) == "Hong Kong");
Check("archivist: no answer, or not the expected shape, gives no list or an empty one", ArchivistApi.ParseLocations("<html>") == null && ArchivistApi.ParseLocations("{}")!.Rows.Count == 0);

// categories
var cats = ArchivistApi.ParseCategories("""{"categories":[{"name":"movies","dest":"F:\\Media\\Movies","mode":"movie"},{"name":"misc","dest":"D:\\x"},{"name":"","dest":"D:\\y"}]}""");
Check("archivist: categories are read (no mode = as it is; a nameless one is left out)",
    cats.Count == 2 && cats[0] == new CategoryRow("movies", @"F:\Media\Movies", "movie") && cats[1].Mode == "flat" && ArchivistApi.ParseCategories("nope").Count == 0);
Check("archivist: how a category's files are put away, in words",
    ArchivistPage.ModeText("movie") == "films: Title (Year)" && ArchivistPage.ModeText("tv") == "shows: Show\\Season NN" && ArchivistPage.ModeText("flat") == "as it is");

// ------------------------------------------------------------------ archivist: Windscribe's exported preferences, edited for split tunnelling
// Shaped like Windscribe 2.16's Export (Preferences > Advanced Options > App Preferences), from its open-source app.
const string export = """
    {
        "engineSettings": { "firewallSettings": { "mode": 0, "when": 1 }, "isAllowLanTraffic": true, "language": "en" },
        "guiSettings": {
            "isLaunchOnStartup": true,
            "isMinimizeAndCloseToTray": false,
            "shareProxyGateway": { "isEnabled": false, "proxySharingMode": 0 },
            "splitTunneling": {
                "settings": { "active": false, "mode": 0 },
                "apps": [
                    { "active": true, "name": "chrome.exe", "type": 1, "fullName": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe", "icon": "C:\\Program Files\\Google\\Chrome\\Application\\chrome.exe" },
                    { "active": false, "name": "old.exe", "type": 0, "fullName": "C:\\Old\\old.exe", "icon": "" }
                ],
                "networkRoutes": [ { "type": 0, "name": "192.168.1.0/24" } ]
            },
            "trayIconColour": 0
        },
        "persistentState": { "networkWhitelist": [], "lastLocation": "NL" }
    }
    """;
string[] programs = { @"C:\Py\archivist-python.exe", @"C:\Users\x\scoop\apps\aria2\current\aria2c.exe", @"C:\Users\x\scoop\apps\aria2\1.37.0-1\aria2c.exe" };
var (wsJson, wsChange, wsError) = WindscribeSettings.Prepare(export, programs, _ => true);
var wsOut = wsJson != null ? System.Text.Json.Nodes.JsonNode.Parse(wsJson)!.AsObject() : null;
var wsIn = System.Text.Json.Nodes.JsonNode.Parse(export)!.AsObject();
var wsSt = wsOut?["guiSettings"]?["splitTunneling"];
var wsApps = wsSt?["apps"]?.AsArray().Select(a => a!.AsObject()).ToList() ?? new();
Check("archivist/windscribe: split tunnelling is switched on, Inclusive, with Archivist's three programs on (name, user-added, icon = the program)",
    wsError == null && wsSt?["settings"]?["active"]?.GetValue<bool>() == true && wsSt?["settings"]?["mode"]?.GetValue<int>() == 1
    && programs.All(p => wsApps.Any(a => a["fullName"]!.GetValue<string>() == p && a["active"]!.GetValue<bool>() && a["type"]!.GetValue<int>() == 0 && a["icon"]!.GetValue<string>() == p && a["name"]!.GetValue<string>() == System.IO.Path.GetFileName(p))));
Check("archivist/windscribe: another program that was on is kept but switched off (Inclusive would send it through the VPN); one already off stays off",
    wsApps.Single(a => a["name"]!.GetValue<string>() == "chrome.exe")["active"]!.GetValue<bool>() == false && wsApps.Any(a => a["name"]!.GetValue<string>() == "old.exe")
    && wsChange!.SwitchedOff.SequenceEqual(new[] { "chrome.exe" }));
Check("archivist/windscribe: Exclude-mode addresses are taken out when it turns Inclusive (they'd flip to going through the VPN), and said so",
    wsSt?["networkRoutes"]?.AsArray().Count == 0 && wsChange!.RoutesRemoved.SequenceEqual(new[] { "192.168.1.0/24" }) && wsChange.Summary().Contains("192.168.1.0/24"));
Check("archivist/windscribe: everything else in the file is exactly as exported (Import replaces all of Windscribe's settings)",
    wsOut != null && System.Text.Json.Nodes.JsonNode.DeepEquals(wsOut["engineSettings"], wsIn["engineSettings"]) && System.Text.Json.Nodes.JsonNode.DeepEquals(wsOut["persistentState"], wsIn["persistentState"])
    && wsOut["guiSettings"]!["isLaunchOnStartup"]!.GetValue<bool>() && System.Text.Json.Nodes.JsonNode.DeepEquals(wsOut["guiSettings"]!["shareProxyGateway"], wsIn["guiSettings"]!["shareProxyGateway"])
    && wsOut["guiSettings"]!.AsObject().Select(kv => kv.Key).SequenceEqual(wsIn["guiSettings"]!.AsObject().Select(kv => kv.Key)));
Check("archivist/windscribe: paths keep their backslashes in the file (not escaped into \\u sequences)", wsJson?.Contains(@"C:\\Py\\archivist-python.exe") == true);

var (again, againChange, againError) = WindscribeSettings.Prepare(wsJson ?? "", programs, _ => true);
var againApps = System.Text.Json.Nodes.JsonNode.Parse(again ?? "{}")?["guiSettings"]?["splitTunneling"]?["apps"]?.AsArray();
Check("archivist/windscribe: done twice, nothing is listed twice and nothing more changes",
    againError == null && againApps?.Count == 5 && againChange!.Added.Count == 0 && againChange.SwitchedOff.Count == 0 && againChange is { WasOn: true, WasInclusive: true } && againChange.Summary().StartsWith("Split tunnelling stays on"));

var inclusive = export.Replace("\"active\": false, \"mode\": 0", "\"active\": true, \"mode\": 1").Replace(@"C:\\Old\\old.exe", @"C:/Py/archivist-python.exe");
var (_, incChange, _) = WindscribeSettings.Prepare(inclusive, programs, _ => true);
Check("archivist/windscribe: already Inclusive, its addresses stay; Archivist listed with forward slashes counts as listed",
    incChange is { RoutesKept: 1, RoutesRemoved.Count: 0, Added.Count: 2 });
Check("archivist/windscribe: not Windscribe's file, not JSON, or a program missing from this PC: refused with the reason",
    WindscribeSettings.Prepare("""{"a":{"b":1}}""", programs, _ => true).Error?.Contains("Export") == true
    && WindscribeSettings.Prepare("not json", programs, _ => true).Error?.Contains("JSON") == true
    && WindscribeSettings.Prepare(export, programs, p => !p.Contains("1.37")).Error?.Contains("1.37.0-1") == true
    && WindscribeSettings.Prepare(export, Array.Empty<string>(), _ => true).Error != null);
Check("archivist/windscribe: the edited copy goes beside the export, which stays as it was",
    WindscribeSettings.OutputPath(@"C:\Users\x\Downloads\ws.json") == @"C:\Users\x\Downloads\ws - Archivist split tunnelling.json");

Console.WriteLine($"\n{passed} passed, {failed} failed");
return failed == 0 ? 0 : 1;
