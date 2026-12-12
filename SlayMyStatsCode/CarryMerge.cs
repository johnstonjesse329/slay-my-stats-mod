using System.Text.Json;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The carry-over's merge of the standard (unmodded) profile's progress into the modded profile with the same number,
/// on the game's own save objects (<see cref="SerializableProgress"/>) and nothing else, so the probe can test it
/// without the game. ProgressCarryPatch reads the standard file through the game's migration chain, hands both sides
/// here as <c>ProgressState.ToSerializable()</c> copies, and loads the merged copy back through the game.
///
/// Two modes, decided once per launch, before anything is copied (<see cref="PlayedReason"/>):
/// <list type="bullet">
/// <item><b>Fresh</b>: the modded profile has never been played (no run history, no run in progress, no record built by a
/// run, no counts beyond what an earlier carry-over could have put there) and was not seeded before. It takes the whole
/// standard profile: every field the rulebook (<see cref="CarryFields"/>) marks seed-only or seed-whole, plus the
/// monotone merge. The caller then marks the profile seeded (<see cref="CarrySeeded"/>) so this never repeats.</item>
/// <item><b>Played</b>: only things that can never go wrong by doing them again on every launch. Epochs are raised to the
/// further state, ascension limits are raised, discoveries, tutorials and achievements are unioned, character,
/// encounter, enemy and ancient entries the profile lacks entirely are added. No count is ever summed or overwritten,
/// and the score, pending unlocks and menu choices are never touched.</item>
/// </list>
/// Nothing here deletes or lowers a value. Unknown ids (content this game version doesn't have) travel like any other.
/// </summary>
public static class CarryMerge
{
    /// <summary>What was found outside the progress file about the modded profile.</summary>
    public sealed record Evidence(bool SeededMarker, bool HasHistory, bool HasCurrentRun);

    /// <summary>What a merge did: one line per field group that changed, for the log.</summary>
    public sealed class Report
    {
        public List<string> Lines { get; } = [];
        public bool Changed { get; set; }
    }

    private static readonly CharacterModeStats[] NoModes = [];

    /// <summary>A character's six mode records in a fixed order.</summary>
    public static CharacterModeStats[] Modes(CharacterStats s) =>
    [
        s.StandardStats, s.StandardStatsMultiplayer, s.BlitzStats, s.BlitzStatsMultiplayer, s.DreadStats, s.DreadStatsMultiplayer,
    ];

    private static readonly string[] ModeNames = ["standard", "standard multiplayer", "blitz", "blitz multiplayer", "dread", "dread multiplayer"];

    // ---- freshness

    /// <summary>Null when the modded profile <paramref name="dest"/> is fresh (never played by this player in the modded
    /// game); otherwise the reason it counts as played. <paramref name="src"/> is the standard profile it would be seeded
    /// from: counts the modded profile holds that don't exceed the source's are taken to be an earlier carry-over's (the
    /// first version of this feature copied counts into a profile with none), so they don't make it played; a profile that
    /// has run history, a run in progress, fight or card records, totals, playtime, or any count above the source's has
    /// been played.</summary>
    public static string? PlayedReason(SerializableProgress dest, SerializableProgress src, Evidence ev)
    {
        if (ev.SeededMarker) return "it was seeded from the standard profile before";
        if (ev.HasHistory) return "it has run history files of its own";
        if (ev.HasCurrentRun) return "it has a run in progress";
        if (dest.CardStats.Count + dest.EncounterStats.Count + dest.EnemyStats.Count + dest.AncientStats.Count > 0)
            return "it has card, encounter, enemy or ancient records from runs";
        if (dest.FloorsClimbed > 0 || dest.TotalPlaytime > 0 || dest.ArchitectDamage > 0 || dest.CurrentScore > 0)
            return "it has totals from runs (floors, playtime, damage or score)";
        foreach (CharacterStats d in dest.CharStats)
        {
            if (d.Playtime > 0) return $"{d.Id} has playtime";
            CharacterStats? s = src.CharStats.FirstOrDefault(c => c.Id == d.Id);
            CharacterModeStats[] have = Modes(d), from = s == null ? NoModes : Modes(s);
            for (int i = 0; i < have.Length; i++)
            {
                int wins = i < from.Length ? from[i].TotalWins : 0, losses = i < from.Length ? from[i].TotalLosses : 0;
                if (have[i].TotalWins > wins || have[i].TotalLosses > losses || have[i].CurrentWinStreak > 0 || have[i].BestWinStreak > 0)
                    return $"{d.Id} has more {ModeNames[i]} results than the standard profile";
            }
        }
        return null;
    }

    /// <summary>Whether the standard profile has anything a seed would copy: a run, playtime or card records. A source
    /// with none is merged but never marks the profile seeded, so seeding can still happen once it has.</summary>
    public static bool SourceHasRuns(SerializableProgress src) =>
        src.TotalPlaytime > 0 || src.CardStats.Count > 0 || src.EncounterStats.Count > 0 ||
        src.CharStats.Any(c => c.Playtime > 0 || Modes(c).Any(m => m.TotalWins > 0 || m.TotalLosses > 0));

    // ---- the merge

    /// <summary>Merge <paramref name="src"/> into <paramref name="dest"/> (changed in place). <paramref name="src"/> is not
    /// changed and nothing in it is shared with <paramref name="dest"/> afterwards.</summary>
    public static Report Apply(SerializableProgress src, SerializableProgress dest, bool fresh)
    {
        var report = new Report();
        string before = Canon(dest);
        SerializableProgress from = Clone(src);

        foreach (string f in CarryFields.Unclassified())
            report.Lines.Add($"WARN {f} is not in the carry-over rulebook: {(fresh ? "copied with the whole profile" : "left alone")}.");

        Characters(from, dest, fresh, report);
        Epochs(from, dest, report);
        Union("discovered_cards", from.DiscoveredCards, dest.DiscoveredCards, report);
        Union("discovered_relics", from.DiscoveredRelics, dest.DiscoveredRelics, report);
        Union("discovered_events", from.DiscoveredEvents, dest.DiscoveredEvents, report);
        Union("discovered_potions", from.DiscoveredPotions, dest.DiscoveredPotions, report);
        Union("discovered_acts", from.DiscoveredActs, dest.DiscoveredActs, report);
        Union("ftue_completed", from.FtueCompleted, dest.FtueCompleted, report);
        Achievements(from, dest, report);
        AddMissing("encounter_stats", from.EncounterStats, dest.EncounterStats, e => e.Id.ToString(), report);
        AddMissing("enemy_stats", from.EnemyStats, dest.EnemyStats, e => e.Id.ToString(), report);
        AddMissing("ancient_stats", from.AncientStats, dest.AncientStats, e => e.Id.ToString(), report);

        Raise("max_multiplayer_ascension", from.MaxMultiplayerAscension, dest.MaxMultiplayerAscension, v => dest.MaxMultiplayerAscension = v, report);
        Raise("max_blitz_ascension", from.MaxBlitzAscension, dest.MaxBlitzAscension, v => dest.MaxBlitzAscension = v, report);
        Raise("wongo_points", from.WongoPoints, dest.WongoPoints, v => dest.WongoPoints = v, report);
        Raise("test_subject_kills", from.TestSubjectKills, dest.TestSubjectKills, v => dest.TestSubjectKills = v, report);

        if (fresh) Seed(from, dest, report);

        report.Changed = Canon(dest) != before;
        return report;
    }

    /// <summary>A fresh profile takes every seed-only field of the file as the standard profile has it.</summary>
    private static void Seed(SerializableProgress from, SerializableProgress dest, Report report)
    {
        var copied = new List<string>();
        foreach ((System.Reflection.PropertyInfo prop, string json) in CarryFields.SavedFields(typeof(SerializableProgress)))
        {
            if (CarryFields.Bucket(typeof(SerializableProgress), json) is not (CarryBucket.SeedOnly or null)) continue;
            if (prop.SetMethod == null) continue;
            object? value = prop.GetValue(from);
            if (JsonSerializer.Serialize(value, prop.PropertyType, JsonSerializationUtility.Options) ==
                JsonSerializer.Serialize(prop.GetValue(dest), prop.PropertyType, JsonSerializationUtility.Options)) continue;
            prop.SetValue(dest, value);
            copied.Add(json + (value is System.Collections.ICollection c ? $" ({c.Count})" : value is int or long or bool ? $" = {value}" : ""));
        }
        if (copied.Count > 0) report.Lines.Add("seeded: " + string.Join(", ", copied));
    }

    private static void Characters(SerializableProgress from, SerializableProgress dest, bool fresh, Report report)
    {
        var added = new List<string>();
        var raised = new List<string>();
        var seeded = new List<string>();
        foreach (CharacterStats s in from.CharStats)
        {
            if (s.Id == null) continue;
            CharacterStats? d = dest.CharStats.FirstOrDefault(c => c.Id == s.Id);
            if (d == null)
            {
                // A played profile gets an entry only when there is something to carry (an ascension reached); an empty one,
                // such as a retired character's leftover, adds nothing. A fresh profile takes every entry whole, counts
                // included, so each character is known from the start.
                if (!fresh && s.MaxAscension == 0 && s.HighestAscensionWon == 0) continue;
                CharacterStats entry = fresh ? s : new CharacterStats { Id = s.Id, MaxAscension = s.MaxAscension, HighestAscensionWon = s.HighestAscensionWon };
                dest.CharStats.Add(entry);
                added.Add($"{Short(s.Id)} (max ascension {s.MaxAscension}{(fresh ? $", {Modes(s).Sum(m => m.TotalWins)}W/{Modes(s).Sum(m => m.TotalLosses)}L" : "")})");
                continue;
            }

            if (s.MaxAscension > d.MaxAscension) { raised.Add($"{Short(s.Id)} max ascension {d.MaxAscension}->{s.MaxAscension}"); d.MaxAscension = s.MaxAscension; }
            if (s.HighestAscensionWon > d.HighestAscensionWon) { raised.Add($"{Short(s.Id)} highest won {d.HighestAscensionWon}->{s.HighestAscensionWon}"); d.HighestAscensionWon = s.HighestAscensionWon; }
            if (!fresh) continue;

            bool any = false;
            foreach ((System.Reflection.PropertyInfo prop, string json) in CarryFields.SavedFields(typeof(CharacterStats)))
            {
                if (CarryFields.Bucket(typeof(CharacterStats), json) is not (CarryBucket.SeedWhole or null) || prop.SetMethod == null || prop.GetMethod == null) continue;
                if (prop.SetMethod.IsPublic == false || json == "id") continue;
                string a = JsonSerializer.Serialize(prop.GetValue(s), prop.PropertyType, JsonSerializationUtility.Options);
                string b = JsonSerializer.Serialize(prop.GetValue(d), prop.PropertyType, JsonSerializationUtility.Options);
                if (a == b) continue;
                prop.SetValue(d, prop.GetValue(s));
                any = true;
            }
            if (any) seeded.Add(Short(s.Id));
        }
        if (added.Count > 0) report.Lines.Add($"character_stats: added {string.Join(", ", added)}");
        if (raised.Count > 0) report.Lines.Add($"character_stats: raised {string.Join(", ", raised)}");
        if (seeded.Count > 0) report.Lines.Add($"character_stats: counts, streaks and playtime seeded for {string.Join(", ", seeded)}");
    }

    private static void Epochs(SerializableProgress from, SerializableProgress dest, Report report)
    {
        int added = 0, raised = 0;
        foreach (SerializableEpoch s in from.Epochs)
        {
            // None and NoSlot are states the game itself skips when it loads a save.
            if (s.State < EpochState.NotObtained) continue;
            SerializableEpoch? d = dest.Epochs.FirstOrDefault(e => e.Id == s.Id);
            if (d == null)
            {
                var entry = new SerializableEpoch(s.Id, s.State);
                if (s.ObtainDate > 0) entry.ObtainDate = s.ObtainDate;
                dest.Epochs.Add(entry);
                added++;
            }
            else if (d.State < s.State)
            {
                d.State = s.State;
                if (s.State >= EpochState.ObtainedNoSlot && s.ObtainDate > 0 && (d.ObtainDate == 0 || s.ObtainDate < d.ObtainDate)) d.ObtainDate = s.ObtainDate;
                raised++;
            }
        }
        if (added + raised > 0) report.Lines.Add($"epochs: {added} added, {raised} raised to a further state");
    }

    private static void Union<T>(string name, List<T> from, List<T> dest, Report report)
    {
        int added = 0;
        HashSet<T> have = [.. dest];
        foreach (T item in from)
            if (have.Add(item)) { dest.Add(item); added++; }
        if (added > 0) report.Lines.Add($"{name}: +{added} (now {dest.Count})");
    }

    private static void Achievements(SerializableProgress from, SerializableProgress dest, Report report)
    {
        dest.UnlockedAchievements ??= [];
        int added = 0;
        foreach (SerializableUnlockedAchievement a in from.UnlockedAchievements ?? [])
            if (dest.UnlockedAchievements.All(d => d.Achievement != a.Achievement)) { dest.UnlockedAchievements.Add(a); added++; }
        if (added > 0) report.Lines.Add($"unlocked_achievements: +{added}");
    }

    private static void AddMissing<T>(string name, List<T> from, List<T> dest, Func<T, string> key, Report report)
    {
        HashSet<string> have = dest.Select(key).ToHashSet();
        int added = 0;
        foreach (T item in from)
            if (have.Add(key(item))) { dest.Add(item); added++; }
        if (added > 0) report.Lines.Add($"{name}: +{added} entries the profile lacked (existing entries untouched)");
    }

    private static void Raise(string name, int from, int have, Action<int> set, Report report)
    {
        if (from <= have) return;
        set(from);
        report.Lines.Add($"{name}: {have}->{from}");
    }

    private static string Short(ModelId id) => id.Entry;

    // ---- helpers

    /// <summary>A deep copy, through the game's own serializer so every field travels.</summary>
    public static SerializableProgress Clone(SerializableProgress p) =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(p, JsonSerializationUtility.GetTypeInfo<SerializableProgress>()),
            JsonSerializationUtility.GetTypeInfo<SerializableProgress>())!;

    /// <summary>The save as the game would write it; two saves are the same content when this is.</summary>
    public static string Canon(SerializableProgress p) =>
        JsonSerializer.Serialize(p, JsonSerializationUtility.GetTypeInfo<SerializableProgress>());

    /// <summary>Whether a progress file on disk holds exactly <paramref name="expected"/> (its schema version aside).</summary>
    public static bool SameContent(string fileText, SerializableProgress expected)
    {
        try
        {
            SerializableProgress? onDisk = JsonSerializer.Deserialize(fileText, JsonSerializationUtility.GetTypeInfo<SerializableProgress>());
            if (onDisk == null) return false;
            SerializableProgress copy = Clone(expected);
            copy.SchemaVersion = onDisk.SchemaVersion;
            return Canon(onDisk) == Canon(copy);
        }
        catch (JsonException) { return false; }
    }
}
