using System.Net.Http;
using System.Text;
using System.Text.Json;
using HashBoard.Kit;

namespace HashBoard.Archivist;

// What Archivist (the downloader, its own Python program on this PC) says about itself, read from its JSON API on
// 127.0.0.1. Read tolerantly: a field that is missing or a different type is treated as unknown, never an error.

public sealed record Download(string Name, double Progress, long Speed, int? EtaSeconds, long Size, string State);

/// <summary>
/// A download that is in the library. Recent: still in the list (finished within FinishedDays, or waiting for its proper
/// name); otherwise folded into "Finished earlier", never forgotten. At: when it finished (null: before Archivist noted it).
/// DupeKey groups copies of the same film or episode.
/// </summary>
public sealed record FinishedRow(string Gid, string Name, string Pill, string Category, DateTime? At, bool Recent, bool Renaming, bool Dupe, string DupeKey);

/// <summary>One copy in a duplicate group, best quality first. Path: its library folder (null: not found, or not filed yet).</summary>
public sealed record DupeRow(string Gid, string Name, string Pill, string State, long Size, string? Path);

public sealed record ArchivistStatus(string Version, int Active, int Queued, int Done, int Failed, int Held, int Total, IReadOnlyList<Download> Downloading,
    IReadOnlyList<FinishedRow> Finished, int FinishedDays)
{
    /// <summary>What the page shows of the lists, for noticing a change (a record's ToString doesn't look inside a list).</summary>
    public string ListSig => FinishedDays + "#" + string.Join(";", Downloading.Select(d => $"{d.Name}|{d.Progress:0.000}|{d.Speed}|{d.EtaSeconds}|{d.State}"))
        + "#" + string.Join(";", Finished.Select(f => $"{f.Gid}|{f.Name}|{f.Recent}|{f.Renaming}|{f.Dupe}"));
}

public sealed record Route(string Ip, string Loc);

public sealed record VpnProof(DateTime? At, bool Ok, Route? Archivist, Route? Downloads, Route? Home, string Detail, bool Current);

public sealed record VpnState(
    string Provider, bool Installed, bool AppRunning, bool? LoggedIn, bool Connected, bool Connecting, string Location, string ChosenLocation,
    string? AdapterName, string? Firewall, string DataUsed, string DataLimit, string DataLeft, bool DownloadsThroughVpn,
    bool ProtectedSearch, bool ProtectedDownloads, bool Holding, VpnProof? Proof, int PausedByVpn, string Problem,
    string ProgramArchivist, string ProgramAria2, string ProgramAria2Real, string AdapterSetting = "", bool BindGuard = false,
    bool Auto = false, bool AutoConnected = false, string AutoNote = "", int LingerMin = 10);

/// <summary>A search source; the API key itself never leaves Archivist (only whether there is one, and its last 4).</summary>
public sealed record SourceRow(string Id, string Name, string Kind, bool Enabled, bool Vpn, bool Builtin, string Url = "", bool HasKey = false, string KeyHint = "");

/// <summary>A Windscribe city: Value is what Archivist asks Windscribe to connect to. Pro = needs Windscribe Pro.</summary>
public sealed record LocationRow(string Country, string Cc, string City, string Value, bool Pro, double? TzHours);

public sealed record LocationList(IReadOnlyList<LocationRow> Rows, string Problem, string Chosen, bool FreePlan, DateTime? FetchedAt)
{
    /// <summary>The cities the plan can use, nearest first (by hours from UTC), then in Windscribe's own order.</summary>
    public List<LocationRow> Usable(double localHours) => Rows.Select((r, i) => (r, i)).Where(x => !FreePlan || !x.r.Pro)
        .OrderBy(x => x.r.TzHours is double h ? Math.Abs(h - localHours) : 99).ThenBy(x => x.i).Select(x => x.r).ToList();
}

/// <summary>Where a category's finished downloads go. Mode: flat (as it is), movie (Title (Year)\), tv (Show\Season NN\).</summary>
public sealed record CategoryRow(string Name, string Dest, string Mode);

public static class ArchivistApi
{
    static string S(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString() ?? "", JsonValueKind.Number => v.GetRawText(), JsonValueKind.True => "true", JsonValueKind.False => "false", _ => "" } : "";
    static bool B(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;
    static bool? NB(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch { JsonValueKind.True => true, JsonValueKind.False => false, _ => null } : null;
    static long L(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n) ? n
        : e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var d) && d.ValueKind == JsonValueKind.Number ? (long)d.GetDouble() : 0;
    static double D(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    static JsonElement O(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;

    /// <summary>A size Archivist gives as bytes (a number) or already in words ("1.25 GB").</summary>
    static string Amount(JsonElement e, string name)
    {
        var v = O(e, name);
        return v.ValueKind switch { JsonValueKind.Number => KitUi.Size((long)v.GetDouble()), JsonValueKind.String => v.GetString() ?? "", _ => "" };
    }

    public static ArchivistStatus? ParseStatus(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var jobs = O(r, "jobs");
            var list = O(r, "downloading").ValueKind == JsonValueKind.Array
                ? O(r, "downloading").EnumerateArray().Select(d => new Download(S(d, "name"), Math.Clamp(D(d, "progress"), 0, 1), L(d, "speed"),
                    O(d, "eta_seconds").ValueKind == JsonValueKind.Number ? (int)D(d, "eta_seconds") : null, L(d, "size"), S(d, "state"))).ToList()
                : new List<Download>();
            var fin = O(r, "finished");
            var finished = fin.ValueKind == JsonValueKind.Array
                ? fin.EnumerateArray().Where(f => S(f, "gid").Length > 0).Select(f => new FinishedRow(S(f, "gid"), S(f, "name"), S(f, "pill"), S(f, "category"),
                    O(f, "finished_at").ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds(L(f, "finished_at")).LocalDateTime : null,
                    B(f, "recent"), B(f, "renaming"), B(f, "dupe"), S(f, "dkey"))).ToList()
                : new List<FinishedRow>();
            return new ArchivistStatus(S(r, "version"), (int)L(jobs, "active"), (int)L(jobs, "queued"), (int)L(jobs, "done"), (int)L(jobs, "failed"),
                (int)L(jobs, "held_for_vpn"), (int)L(jobs, "total"), list, finished,
                O(r, "finished_days").ValueKind == JsonValueKind.Number ? (int)L(r, "finished_days") : 3);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Archivist's /api/dupes answer: every copy of one film or episode, best quality first.</summary>
    public static List<DupeRow> ParseDupes(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var arr = doc.RootElement;
            return arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Where(d => S(d, "gid").Length > 0).Select(d => new DupeRow(S(d, "gid"), S(d, "display") is { Length: > 0 } n ? n : S(d, "name"),
                    S(d, "pill"), S(d, "state"), L(d, "size"), S(d, "path") is { Length: > 0 } p ? p : null)).ToList()
                : new();
        }
        catch (JsonException) { return new(); }
    }

    static Route? ParseRoute(JsonElement e) => e.ValueKind == JsonValueKind.Object ? new Route(S(e, "ip"), S(e, "loc")) : null;

    public static VpnState? ParseVpn(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var proof = O(r, "proof");
            DateTime? at = DateTime.TryParse(S(proof, "at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t : null;
            var paused = O(r, "paused_by_vpn");
            var programs = O(r, "programs");
            var prot = O(r, "protected");
            return new VpnState(S(r, "provider"), B(r, "installed"), B(r, "app_running"), NB(r, "logged_in"), B(r, "connected"), B(r, "connecting"),
                S(r, "location"), S(r, "chosen_location"), O(r, "adapter") is { ValueKind: JsonValueKind.Object } a ? S(a, "name") : null,
                O(r, "firewall").ValueKind == JsonValueKind.Null || O(r, "firewall").ValueKind == JsonValueKind.Undefined ? null : S(r, "firewall"),
                Amount(r, "data_used"), Amount(r, "data_limit"), Amount(r, "data_left"), B(r, "downloads_through_vpn"),
                B(prot, "search"), B(prot, "downloads"), B(r, "holding_downloads"),
                proof.ValueKind == JsonValueKind.Object ? new VpnProof(at, B(proof, "ok"), ParseRoute(O(proof, "archivist_route")), ParseRoute(O(proof, "download_route")), ParseRoute(O(proof, "home")), S(proof, "detail"), B(proof, "current")) : null,
                paused.ValueKind == JsonValueKind.Array ? paused.GetArrayLength() : (int)L(r, "paused_by_vpn"), S(r, "problem"),
                S(programs, "archivist"), S(programs, "aria2"), S(programs, "aria2_real"), S(r, "adapter_name_setting"), B(r, "bind_guard"),
                B(r, "auto"), B(r, "auto_connected"), S(r, "auto_note"), O(r, "linger_min").ValueKind == JsonValueKind.Number ? (int)L(r, "linger_min") : 10);
        }
        catch (JsonException) { return null; }
    }

    public static List<SourceRow> ParseSources(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var arr = O(doc.RootElement, "sources");
            return arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Select(s => new SourceRow(S(s, "id"), S(s, "name"), S(s, "kind"), B(s, "enabled"), B(s, "vpn"), B(s, "builtin"),
                    S(s, "url"), B(s, "has_key"), S(s, "key_hint"))).ToList()
                : new();
        }
        catch (JsonException) { return new(); }
    }

    public static LocationList? ParseLocations(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var arr = O(r, "locations");
            var rows = arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Where(x => S(x, "value").Length > 0).Select(x => new LocationRow(S(x, "country"), S(x, "cc"), S(x, "city"), S(x, "value"), B(x, "pro"),
                    O(x, "tz_hours").ValueKind == JsonValueKind.Number ? D(x, "tz_hours") : null)).ToList()
                : new List<LocationRow>();
            DateTime? at = DateTime.TryParse(S(r, "fetched_at"), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t : null;
            return new LocationList(rows, S(r, "problem"), S(r, "chosen"), B(r, "free_plan"), at);
        }
        catch (JsonException) { return null; }
    }

    public static List<CategoryRow> ParseCategories(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var arr = O(doc.RootElement, "categories");
            return arr.ValueKind == JsonValueKind.Array
                ? arr.EnumerateArray().Select(c => new CategoryRow(S(c, "name"), S(c, "dest"), S(c, "mode") is { Length: > 0 } md ? md : "flat")).Where(c => c.Name.Length > 0).ToList()
                : new();
        }
        catch (JsonException) { return new(); }
    }
}

/// <summary>Talks to Archivist on this PC. Never throws: no answer is null.</summary>
public sealed class ArchivistClient
{
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(8) };

    public string BaseUrl { get; set; } = "http://127.0.0.1:8788";
    /// <summary>Screen check: answers here (method + path, body) instead of asking Archivist.</summary>
    public Func<string, string, string?>? Fake { get; set; }

    public async Task<string?> GetAsync(string path)
    {
        if (Fake != null) return Fake("GET " + path, "");
        try
        {
            using var res = await Http.GetAsync(BaseUrl.TrimEnd('/') + path);
            return res.IsSuccessStatusCode ? await res.Content.ReadAsStringAsync() : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }

    public async Task<string?> PostAsync(string path, object body)
    {
        var json = JsonSerializer.Serialize(body);
        if (Fake != null) return Fake("POST " + path, json);
        try
        {
            using var res = await Http.PostAsync(BaseUrl.TrimEnd('/') + path, new StringContent(json, Encoding.UTF8, "application/json"));
            return await res.Content.ReadAsStringAsync();
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { return null; }
    }
}
