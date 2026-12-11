using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// What one character entry of the standard profile's progress.save offers the carry-over (ProgressCarryPatch),
/// read from the JSON with no game types so the probe can test it.
///
/// Game v0.115 split each character's win/loss record by mode (progress schema 27, the migration
/// ProgressSaveV26ToV27): <c>standard_stats</c>, <c>standard_stats_multiplayer</c>, <c>blitz_stats</c>,
/// <c>blitz_stats_multiplayer</c>, <c>dread_stats</c> and <c>dread_stats_multiplayer</c>, each with
/// <c>total_wins</c> and <c>total_losses</c>. The migration moves the old flat <c>total_wins</c>/<c>total_losses</c>
/// (and the other flat record fields) into <c>standard_stats</c>, replacing whatever stood there; the flat keys are
/// ignored at schema 27 and later. This reader follows the same rule, entry by entry, because the standard save on
/// disk stays in the old shape until the unmodded game loads it.
///
/// Nothing is read as 0 by guessing: an entry with an unknown <c>*_stats</c> key, a value of the wrong type or a
/// negative count has its counts skipped (a warning names the character and the field path). A field that is simply
/// absent is 0, as the game's own defaults are.
/// </summary>
public static class CarryCounts
{
    /// <summary>First progress schema version with the per-mode shape.</summary>
    public const int NestedSchema = 27;

    /// <summary>The six modes, in the order every array here uses.</summary>
    public static readonly string[] Modes =
    [
        "standard_stats", "standard_stats_multiplayer", "blitz_stats", "blitz_stats_multiplayer",
        "dread_stats", "dread_stats_multiplayer",
    ];

    private static readonly string[] FlatKeys = ["total_wins", "total_losses", "fastest_win_time", "best_win_streak", "current_streak", "badges"];

    /// <summary>One entry as read. <see cref="Wins"/>/<see cref="Losses"/> are null when the counts are skipped.</summary>
    public sealed class Entry
    {
        public int Max;
        public int Preferred = -1;
        public int[]? Wins;
        public int[]? Losses;
        /// <summary>Which shape the entry was read as: flat, nested, both or none (for the log).</summary>
        public string Shape = "none";
        public bool Has => Max > 0 || (Wins != null && (Wins.Any(w => w > 0) || Losses!.Any(l => l > 0)));
    }

    /// <summary>Read one character entry. <paramref name="schema"/> is the file's schema_version (null when absent or
    /// not a number). <paramref name="warn"/> gets each problem as a finished sentence.</summary>
    public static Entry Read(JsonNode entry, string id, int? schema, Action<string> warn)
    {
        var result = new Entry();
        if (entry is not JsonObject obj)
        {
            warn($"Carry-over: character {id}: entry is not an object, skipped.");
            return result;
        }

        // Ascensions stand on their own fields: a bad one is reported and not raised, the counts go on.
        result.Max = Int(obj, "max_ascension", id, "max_ascension", warn, out bool maxOk) ?? 0;
        if (!maxOk) result.Max = 0;
        int? preferred = Int(obj, "preferred_ascension", id, "preferred_ascension", warn, out bool prefOk);
        result.Preferred = prefOk && preferred != null ? preferred.Value : -1;

        bool ok = true;
        foreach (string key in obj.Select(p => p.Key))
        {
            if ((key.EndsWith("_stats") || key.EndsWith("_stats_multiplayer")) && !Modes.Contains(key))
            {
                warn($"Carry-over: character {id}: unknown field {id}.{key}, counts skipped.");
                ok = false;
            }
        }

        bool nested = Modes.Any(m => obj.ContainsKey(m));
        bool flat = FlatKeys.Any(k => obj.ContainsKey(k));
        bool flatWins = flat;
        result.Shape = nested && flat ? "both" : flat ? "flat" : nested ? "nested" : "none";
        if (nested && flat)
        {
            // The game's migration only runs on a file older than schema 27, and then it replaces
            // standard_stats with the flat fields. At 27 and later the flat fields are ignored.
            if (schema == null)
            {
                warn($"Carry-over: character {id}: both the old flat counts and the per-mode counts are present and the file has no readable schema_version, counts skipped.");
                ok = false;
            }
            else flatWins = schema < NestedSchema;
        }
        else if (flat && schema >= NestedSchema)
        {
            warn($"Carry-over: character {id}: old flat counts in a schema {schema} file, which the game ignores; counts skipped.");
            ok = false;
        }

        int[] wins = new int[Modes.Length], losses = new int[Modes.Length];
        for (int i = 0; i < Modes.Length && ok; i++)
        {
            if (i == 0 && flatWins)
            {
                ok &= Count(obj, "total_wins", id, "total_wins", warn, out wins[0]);
                ok &= Count(obj, "total_losses", id, "total_losses", warn, out losses[0]);
                continue;
            }
            if (!obj.TryGetPropertyValue(Modes[i], out JsonNode? mode) || mode == null)
            {
                if (obj.ContainsKey(Modes[i]))
                {
                    warn($"Carry-over: character {id}: {id}.{Modes[i]} is null, counts skipped.");
                    ok = false;
                }
                continue;
            }
            if (mode is not JsonObject m)
            {
                warn($"Carry-over: character {id}: {id}.{Modes[i]} is not an object, counts skipped.");
                ok = false;
                continue;
            }
            ok &= Count(m, "total_wins", id, $"{Modes[i]}.total_wins", warn, out wins[i]);
            ok &= Count(m, "total_losses", id, $"{Modes[i]}.total_losses", warn, out losses[i]);
        }

        if (ok) { result.Wins = wins; result.Losses = losses; }
        return result;
    }

    /// <summary>Whether the destination profile may take the standard counts: none of its six modes has a win or a
    /// loss (no summing across modes: one run in one mode closes the gate).</summary>
    public static bool GateOpen(int[] destWins, int[] destLosses) => destWins.All(w => w == 0) && destLosses.All(l => l == 0);

    /// <summary>The counts to write for one character, or null for none: the entry's counts are valid and non-zero and
    /// the destination has no runs in any mode.</summary>
    public static (int[] Wins, int[] Losses)? Plan(Entry source, int[] destWins, int[] destLosses)
    {
        if (source.Wins == null || source.Losses == null) return null;
        if (source.Wins.All(w => w == 0) && source.Losses.All(l => l == 0)) return null;
        return GateOpen(destWins, destLosses) ? (source.Wins, source.Losses) : null;
    }

    /// <summary>The one log line for a character: what was read, what the modded profile holds and what was decided.
    /// <paramref name="haveWins"/>/<paramref name="haveLosses"/> are the modded profile's six modes (null when it has no
    /// record of the character). Pure, so the probe can test the text.</summary>
    public static string Describe(string id, Entry read, int? schema, int haveMax, int[]? haveWins, int[]? haveLosses, bool takeCounts, bool raiseMax)
    {
        string source;
        if (read.Wins == null || read.Losses == null) source = "counts unreadable";
        else
        {
            var parts = new List<string>();
            for (int i = 0; i < Modes.Length; i++)
                if (read.Wins[i] != 0 || read.Losses[i] != 0) parts.Add($"{Modes[i].Replace("_stats", "")} {read.Wins[i]}W/{read.Losses[i]}L");
            source = parts.Count == 0 ? "counts all 0" : string.Join(", ", parts) + ", others 0";
        }

        string here = haveWins == null || haveLosses == null ? "no record"
            : "modes " + string.Join(",", Enumerable.Range(0, Modes.Length).Select(i => $"{haveWins[i]}/{haveLosses[i]}"));

        string counts;
        if (takeCounts) counts = "take counts";
        else if (read.Wins == null || read.Losses == null) counts = "keep counts (source unreadable, see warning)";
        else if (read.Wins.All(w => w == 0) && read.Losses.All(l => l == 0)) counts = "keep counts (source has none)";
        else counts = "keep counts (this profile has runs)";
        string max = raiseMax ? $"raise max to {read.Max}" : "max unchanged";
        string decision = !read.Has ? "skipped (no ascension and no counts to carry)" : $"{counts}, {max}";

        return $"Carry-over: {id} read {read.Shape} (schema {(schema?.ToString() ?? "unknown")}): max {read.Max}, {source} | here max {haveMax}, {here} -> {decision}";
    }

    private static int? Int(JsonObject obj, string key, string id, string path, Action<string> warn, out bool ok)
    {
        ok = true;
        if (!obj.TryGetPropertyValue(key, out JsonNode? node)) return null;
        if (node is JsonValue v && v.TryGetValue(out int value) && value >= 0) return value;
        warn($"Carry-over: character {id}: {id}.{path} is not a non-negative whole number, ignored.");
        ok = false;
        return null;
    }

    private static bool Count(JsonObject obj, string key, string id, string path, Action<string> warn, out int value)
    {
        value = Int(obj, key, id, path, warn, out bool ok) ?? 0;
        return ok;
    }
}
