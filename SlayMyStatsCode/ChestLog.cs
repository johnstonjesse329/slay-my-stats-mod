using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One rock paper scissors roll: the shelf place it was over, the seats that rolled in the game's order, and one string per
/// round with a letter per player in that order ("R", "P", "S", or "-" for one already out).</summary>
public sealed record ChestRoll(int Relic, int[] Who, string[] Rounds);

/// <summary>
/// One award of a multiplayer chest. A seat is an index in the run's player list; no player ids or names.
/// <paramref name="Round"/> is 1 on Blitz's second award of a chest and 0 (left out of the JSON) otherwise.
/// <paramref name="Relics"/> is the id entry by shelf place in this award, null for a place with no result (Blitz's first award only);
/// <paramref name="Votes"/> the shelf place each seat voted for, -1 = skipped; <paramref name="Got"/> the seat that got each place, -1 = nobody.
/// </summary>
public sealed record ChestAward(int Floor, int Round, bool Blitz, string?[] Relics, int[] Votes, int[] Got, ChestRoll[] Rolls);

/// <summary>
/// What happened at each multiplayer treasure chest, sent with the run as "chests" (left out when there is none) and kept in the
/// checkpoint like "help". An award first drops what it supersedes (quit and continue: see <see cref="ChestEntry.Record"/>). At most
/// <see cref="MaxEntries"/> in a run. No Godot or game types, so the probe can link it.
/// </summary>
public static class ChestLog
{
    public const int MaxEntries = 40;

    private static readonly List<JsonObject> Entries = [];

    public static void Reset() => Entries.Clear();

    /// <summary>The entries as they are sent, or null when there are none.</summary>
    public static JsonArray? Take() => Snapshot();

    /// <summary>A copy of the entries for the checkpoint, or null when there are none.</summary>
    public static JsonArray? Snapshot() => Entries.Count == 0 ? null : new JsonArray(Entries.Select(e => e.DeepClone()).ToArray());

    /// <summary>A saved copy of <paramref name="chests"/> made fit to send, or null when it holds nothing.</summary>
    public static JsonArray? ForUpload(JsonArray? chests) => chests is { Count: > 0 } ? (JsonArray)chests.DeepClone() : null;

    public static void Restore(JsonArray? chests)
    {
        if (chests == null) return;
        foreach (JsonObject e in chests.OfType<JsonObject>()) Put((JsonObject)e.DeepClone());
    }

    public static void Add(ChestAward award)
    {
        JsonObject entry = new() { ["floor"] = award.Floor };
        if (award.Round > 0) entry["round"] = award.Round;
        if (award.Blitz) entry["blitz"] = true;
        entry["relics"] = new JsonArray(award.Relics.Select(r => (JsonNode?)r).ToArray());
        entry["votes"] = Numbers(award.Votes);
        entry["got"] = Numbers(award.Got);
        entry["rolls"] = new JsonArray(award.Rolls.Select(r => (JsonNode?)new JsonObject
        {
            ["relic"] = r.Relic,
            ["who"] = Numbers(r.Who),
            ["rounds"] = new JsonArray(r.Rounds.Select(s => (JsonNode?)s).ToArray()),
        }).ToArray());
        Put(entry);
    }

    /// <summary>Removes the entry of that floor and round; false when there is none.</summary>
    public static bool Drop(int floor, int round) => Entries.RemoveAll(e => Number(e, "floor") == floor && Number(e, "round") == round) > 0;

    private static JsonArray Numbers(int[] values) => new(values.Select(v => (JsonNode?)v).ToArray());

    private static void Put(JsonObject entry)
    {
        int at = Entries.FindIndex(e => Number(e, "floor") == Number(entry, "floor") && Number(e, "round") == Number(entry, "round"));
        if (at >= 0) Entries[at] = entry;
        else if (Entries.Count < MaxEntries) Entries.Add(entry);
    }

    private static int Number(JsonObject e, string key) => e[key] is JsonValue v && v.TryGetValue(out int n) ? n : 0;
}
