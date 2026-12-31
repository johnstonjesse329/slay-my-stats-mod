using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// A run's checkpoint on disk, so a run that is quit and continued later keeps its log. Two files, named by
/// the run's start time:
///
/// - <c>&lt;start&gt;.ndjson</c>, the event log, one event per line. It only ever grows: a save adds the
///   events since the last one to the end, so saving after a fight costs that fight, not the whole run.
/// - <c>&lt;start&gt;.json</c>, the maps, the help asked for, the multiplayer chests, the shops, the mods, the Steam build the session saving it ran on, which fight came last, and the log's own health block (<see cref="LogHealth"/>). Small, so it is written whole.
///
/// Checkpoints from before the split keep the log inside the .json as "telemetry"; they still read, and the
/// next save moves the log out. No game types here, so the probe can link it.
/// </summary>
public static class CheckpointFile
{
    public sealed record Saved(JsonArray? Maps, JsonObject? Telemetry, string? LastFight, JsonArray? Mods, bool LogInOwnFile,
        JsonArray? Help = null, JsonObject? SteamBuild = null, JsonObject? LogHealth = null,
        JsonArray? Chests = null, JsonArray? Shops = null);

    public static string LogPath(string path) => Path.ChangeExtension(path, ".ndjson");

    public static Saved Read(string path)
    {
        JsonNode? meta = JsonNode.Parse(ModFiles.ReadAllText(path));
        string log = LogPath(path);
        bool own = ModFiles.Exists(log);
        JsonObject? telemetry = own
            ? ReadLog(log, (bool?)meta?["truncated"] ?? false)
            : meta?["telemetry"]?.DeepClone() as JsonObject;
        // Debug only: what the health checks had found, kept in the small file.
        if (telemetry != null && meta?["health"] is JsonObject health) telemetry["health"] = health.DeepClone();
        return new Saved(meta?["maps"]?.DeepClone() as JsonArray, telemetry, (string?)meta?["lastFight"],
            meta?["mods"]?.DeepClone() as JsonArray, own, meta?["help"]?.DeepClone() as JsonArray,
            meta?["steamBuild"]?.DeepClone() as JsonObject, meta?["logHealth"]?.DeepClone() as JsonObject, meta?["chests"]?.DeepClone() as JsonArray,
            meta?["shops"]?.DeepClone() as JsonArray);
    }

    /// <summary>The log in the upload's shape. A line a crash cut short is skipped, as is any line that
    /// doesn't come after the one before it.</summary>
    private static JsonObject? ReadLog(string log, bool truncated)
    {
        JsonArray entries = [];
        long last = long.MinValue;
        foreach (string line in ModFiles.ReadAllLines(log))
        {
            if (line.Length == 0) continue;
            JsonObject? e;
            try { e = JsonNode.Parse(line) as JsonObject; }
            catch (JsonException) { continue; }
            if (e?["q"] is not JsonValue q || !q.TryGetValue(out long seq) || seq <= last) continue;
            last = seq;
            entries.Add(e);
        }
        return entries.Count == 0 ? null : new JsonObject { ["v"] = EventLog.SchemaVersion, ["log"] = entries, ["truncated"] = truncated };
    }

    /// <summary>Adds <paramref name="lines"/> to the end of the log, or replaces it with them when
    /// <paramref name="whole"/>, then writes the small file. An empty log is no file at all.</summary>
    public static void Write(string path, string meta, string lines, bool whole)
    {
        string log = LogPath(path);
        if (whole && lines.Length == 0)
        {
            ModFiles.Delete(log);
        }
        else if (whole)
        {
            ModFiles.WriteAllText(log, lines);
        }
        else if (lines.Length > 0)
        {
            // A write a crash cut short leaves a line with no end; AppendLog starts on a fresh line so it costs only itself.
            ModFiles.AppendLog(log, lines);
        }

        ModFiles.WriteAllText(path, meta);
    }

    /// <summary>Both files, once the run they hold is queued or sent.</summary>
    public static void Delete(string path)
    {
        ModFiles.Delete(path);
        ModFiles.Delete(LogPath(path));
    }
}
