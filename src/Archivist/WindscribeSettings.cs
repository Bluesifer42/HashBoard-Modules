using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HashBoard.Archivist;

/// <summary>What <see cref="WindscribeSettings.Prepare"/> changed, to tell the owner before he imports it.</summary>
public sealed class SplitTunnelChange
{
    public bool WasOn { get; init; }
    public bool WasInclusive { get; init; }
    /// <summary>Archivist's programs that weren't in Windscribe's list yet.</summary>
    public List<string> Added { get; } = new();
    /// <summary>Other programs that were switched on in the list: kept, but switched off (Inclusive would send them through the VPN).</summary>
    public List<string> SwitchedOff { get; } = new();
    /// <summary>Addresses taken out of the list because the mode changed (with Inclusive they'd go through the VPN).</summary>
    public List<string> RoutesRemoved { get; } = new();
    /// <summary>Addresses left in the list (it was already Inclusive, so they already went through the VPN).</summary>
    public int RoutesKept { get; init; }

    public string Summary()
    {
        var parts = new List<string> { WasOn && WasInclusive ? "Split tunnelling stays on (Inclusive)" : "Split tunnelling switched on (Inclusive: only the listed programs use the VPN)" };
        parts.Add(Added.Count > 0 ? "added " + string.Join(", ", Added) : "Archivist's programs were already listed");
        if (SwitchedOff.Count > 0) parts.Add("switched off (kept in the list): " + string.Join(", ", SwitchedOff));
        if (RoutesRemoved.Count > 0) parts.Add("addresses taken out (with Inclusive they'd have gone through the VPN): " + string.Join(", ", RoutesRemoved));
        if (RoutesKept > 0) parts.Add($"{RoutesKept} address{(RoutesKept == 1 ? "" : "es")} left as they were");
        return string.Join("; ", parts) + ".";
    }
}

/// <summary>
/// Windscribe's own preferences file (Preferences > Advanced Options > App Preferences > Export), edited so that split
/// tunnelling is on, Inclusive, with Archivist's programs as the only ones switched on. Everything else in the file is
/// kept exactly as exported, because Windscribe's Import replaces its settings with what the file holds.
///
/// The format is Windscribe's (2.16 and later, from its open-source app): the GUI settings object holds
/// "splitTunneling": { "settings": { "active", "mode" (0 Exclude, 1 Include) }, "apps": [ { "active", "name", "type"
/// (0 added by hand), "fullName", "icon" } ], "networkRoutes": [ { "type", "name" } ] }. Windscribe skips an app whose
/// fullName isn't on this PC, so every program has to exist.
/// </summary>
public static class WindscribeSettings
{
    const int ModeInclude = 1;

    static readonly JsonSerializerOptions Write = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>
    /// Takes the exported file's text and Archivist's programs; gives back the text to import and what changed, or
    /// why it can't. Never touches the file itself.
    /// </summary>
    public static (string? Json, SplitTunnelChange? Change, string? Error) Prepare(string exported, IReadOnlyList<string> programs, Func<string, bool>? exists = null)
    {
        exists ??= File.Exists;
        if (programs.Count == 0) return (null, null, "There are no Archivist programs to add.");
        foreach (var p in programs)
            if (!exists(p)) return (null, null, $"{p} isn't on this PC, and Windscribe leaves out programs it can't find.");

        JsonNode? root;
        try { root = JsonNode.Parse(exported); }
        catch (JsonException) { return (null, null, "That file isn't Windscribe's exported preferences (it isn't JSON)."); }
        if (root is not JsonObject top) return (null, null, "That file isn't Windscribe's exported preferences.");

        // The GUI settings object is the one holding "splitTunneling" (its own name is Windscribe's to change).
        var gui = top.Select(kv => kv.Value).OfType<JsonObject>().FirstOrDefault(o => o["splitTunneling"] is JsonObject);
        if (gui == null) return (null, null, "That file isn't Windscribe's exported preferences (there's no split tunnelling in it). Export it from Windscribe: Preferences > Advanced Options > App Preferences > Export.");
        var st = (JsonObject)gui["splitTunneling"]!;

        if (st["settings"] is not JsonObject settings) st["settings"] = settings = new JsonObject();
        bool wasOn = settings["active"] is JsonValue a && a.TryGetValue(out bool on) && on;
        bool wasInclusive = settings["mode"] is JsonValue m && m.TryGetValue(out int mode) && mode == ModeInclude;

        if (st["apps"] is not JsonArray apps) st["apps"] = apps = new JsonArray();
        if (st["networkRoutes"] is not JsonArray routes) st["networkRoutes"] = routes = new JsonArray();

        var change = new SplitTunnelChange { WasOn = wasOn, WasInclusive = wasInclusive, RoutesKept = wasInclusive ? routes.Count : 0 };
        var wanted = programs.Select(Normal).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in apps.OfType<JsonObject>())
        {
            string full = app["fullName"]?.GetValueKind() == JsonValueKind.String ? app["fullName"]!.GetValue<string>() : "";
            bool active = app["active"] is JsonValue av && av.TryGetValue(out bool act) && act;
            if (full.Length > 0 && wanted.Contains(Normal(full)))
            {
                found.Add(Normal(full));
                app["active"] = true;
            }
            else if (active)
            {
                app["active"] = false;
                change.SwitchedOff.Add(app["name"]?.GetValueKind() == JsonValueKind.String ? app["name"]!.GetValue<string>() : Path.GetFileName(full));
            }
        }
        foreach (var p in programs)
        {
            if (!found.Add(Normal(p))) continue;
            apps.Add(new JsonObject
            {
                ["active"] = true,
                ["name"] = Path.GetFileName(p),
                ["type"] = 0,
                ["fullName"] = p,
                ["icon"] = p,
            });
            change.Added.Add(Path.GetFileName(p) == "aria2c.exe" ? "aria2c.exe (" + Path.GetFileName(Path.GetDirectoryName(p)) + ")" : Path.GetFileName(p));
        }

        // Exclude-mode addresses mean "keep these off the VPN"; with Inclusive they'd mean the opposite.
        if (!wasInclusive && routes.Count > 0)
        {
            foreach (var r in routes.OfType<JsonObject>())
                change.RoutesRemoved.Add(r["name"]?.GetValueKind() == JsonValueKind.String ? r["name"]!.GetValue<string>() : "?");
            routes.Clear();
        }

        settings["active"] = true;
        settings["mode"] = ModeInclude;
        return (top.ToJsonString(Write), change, null);
    }

    public const string Suffix = " - Archivist split tunnelling.json";

    /// <summary>Where the edited copy goes: beside the export, which stays as it was (it's the way back).</summary>
    public static string OutputPath(string exportPath) =>
        Path.Combine(Path.GetDirectoryName(exportPath)!, Path.GetFileNameWithoutExtension(exportPath) + Suffix);

    static string Normal(string path) => path.Replace('/', '\\').TrimEnd('\\');
}
