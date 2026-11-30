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

/// <summary>Vpn: the VPN in short, as Archivist's status gives it (null from an Archivist before 2.0).</summary>
public sealed record ArchivistStatus(string Version, int Active, int Queued, int Done, int Failed, int Held, int Total, IReadOnlyList<Download> Downloading,
    IReadOnlyList<FinishedRow> Finished, int FinishedDays, VpnBrief? Vpn = null)
{
    /// <summary>What the page shows of the lists, for noticing a change (a record's ToString doesn't look inside a list).</summary>
    public string ListSig => FinishedDays + "#" + string.Join(";", Downloading.Select(d => $"{d.Name}|{d.Progress:0.000}|{d.Speed}|{d.EtaSeconds}|{d.State}"))
        + "#" + string.Join(";", Finished.Select(f => $"{f.Gid}|{f.Name}|{f.Recent}|{f.Renaming}|{f.Dupe}"));
}

/// <summary>
/// The VPN in short, in Archivist's status (asked every few seconds). HashBoard: whether Archivist reached HashBoard's
/// VPN. Paused: how many downloads Archivist holds for the VPN.
/// </summary>
public sealed record VpnBrief(bool HashBoard, bool Connected, string Location, bool DownloadsThroughVpn, bool Holding, int Paused, string Problem,
    string DataUsed, string DataLimit);

/// <summary>A download Archivist holds until the VPN is usable. Since: when it was held (null: not known).</summary>
public sealed record HeldDownload(string Gid, string Name, DateTime? Since);

/// <summary>
/// The VPN as Archivist sees it. The VPN itself is HashBoard's (its VPN page): Archivist only passes on what HashBoard
/// says (HashBoard null: an Archivist from before 2.0, which doesn't ask HashBoard). Archivist's own part is whether
/// downloads go through the VPN, what it holds while the VPN isn't usable, and what its downloader is tied to (BoundTo).
/// </summary>
public sealed record VpnState(
    bool? HashBoard, string Provider, bool Connected, bool Connecting, string Location, string ChosenLocation, bool Automatic,
    string Proxy, string? Address, string DataUsed, string DataLimit, string DataLeft, bool? Proven,
    bool DownloadsThroughVpn, bool Holding, IReadOnlyList<HeldDownload> Held, string? BoundTo, string Problem, string Note)
{
    /// <summary>What the page shows, for noticing a change (a record's ToString doesn't look inside a list). A method, not a
    /// property: ToString writes out every property, so a property calling it would never finish.</summary>
    public string Sig() => this + "#" + string.Join(";", Held.Select(h => h.Gid + "|" + h.Name));
}

/// <summary>A search source; the API key itself never leaves Archivist (only whether there is one, and its last 4).</summary>
public sealed record SourceRow(string Id, string Name, string Kind, bool Enabled, bool Vpn, bool Builtin, string Url = "", bool HasKey = false, string KeyHint = "");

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
            var v = O(r, "vpn");
            var brief = v.ValueKind == JsonValueKind.Object
                ? new VpnBrief(B(v, "hashboard"), B(v, "connected"), S(v, "location"), B(v, "downloads_through_vpn"), B(v, "holding_downloads"),
                    O(v, "paused_by_vpn").ValueKind == JsonValueKind.Array ? O(v, "paused_by_vpn").GetArrayLength() : (int)L(v, "paused_by_vpn"),
                    S(v, "problem"), Amount(v, "data_used"), Amount(v, "data_limit"))
                : null;
            return new ArchivistStatus(S(r, "version"), (int)L(jobs, "active"), (int)L(jobs, "queued"), (int)L(jobs, "done"), (int)L(jobs, "failed"),
                (int)L(jobs, "held_for_vpn"), (int)L(jobs, "total"), list, finished,
                O(r, "finished_days").ValueKind == JsonValueKind.Number ? (int)L(r, "finished_days") : 3, brief);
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

    /// <summary>A time Archivist gives as seconds since 1970 (a number) or as text ("2026-11-30T10:00:00").</summary>
    static DateTime? When(JsonElement e, string name)
    {
        var v = O(e, name);
        if (v.ValueKind == JsonValueKind.Number) return DateTimeOffset.FromUnixTimeSeconds((long)v.GetDouble()).LocalDateTime;
        return v.ValueKind == JsonValueKind.String && DateTime.TryParse(v.GetString(), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeLocal, out var t) ? t : null;
    }

    static string? Text(JsonElement e, string name) => S(e, name) is { Length: > 0 } s ? s : null;

    public static VpnState? ParseVpn(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            var paused = O(r, "paused_by_vpn");
            var held = paused.ValueKind == JsonValueKind.Array
                ? paused.EnumerateArray().Select(h => new HeldDownload(S(h, "gid"), S(h, "name"), When(h, "since"))).ToList()
                : Enumerable.Range(0, (int)Math.Max(0, L(r, "paused_by_vpn"))).Select(_ => new HeldDownload("", "", null)).ToList();
            return new VpnState(NB(r, "hashboard"), S(r, "provider"), B(r, "connected"), B(r, "connecting"), S(r, "location"), S(r, "chosen_location"),
                B(r, "automatic"), S(r, "proxy"), Text(r, "address"), Amount(r, "data_used"), Amount(r, "data_limit"), Amount(r, "data_left"), NB(r, "proven"),
                B(r, "downloads_through_vpn"), B(r, "holding_downloads"), held, Text(r, "bound_to"), S(r, "problem"), S(r, "note"));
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
