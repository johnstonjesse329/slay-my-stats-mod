using System.Reflection;
using System.Text.Json.Serialization;
using MegaCrit.Sts2.Core.Saves;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>How the carry-over treats one saved field (see <see cref="CarryMerge"/>).</summary>
public enum CarryBucket
{
    /// <summary>Copied from the standard profile only when the modded profile is fresh (seeded once), or as part of an
    /// entry that is added whole. Never changed on a profile that has been played.</summary>
    SeedOnly,
    /// <summary>Same as <see cref="SeedOnly"/>, for a field inside a nested record that travels with its parent entry.</summary>
    SeedWhole,
    /// <summary>Entries and members the modded profile lacks are added on every launch; what it already holds is never
    /// summed or overwritten.</summary>
    MonotoneUnion,
    /// <summary>Only ever raised, on every launch: the larger of the two values (or the further state) stands.</summary>
    RaiseOnly,
    /// <summary>Never copied: an id of this install, the file's version, or a value the game derives itself.</summary>
    IgnoredId,
}

/// <summary>
/// The carry-over's rulebook: one row for every saved field of the game's progress file and of each record nested in it.
/// <see cref="Problems"/> reads the game's own types by reflection and names every field that has no row (the game added
/// one) and every row whose field is gone, so a game patch that changes the save fails the probe's carry self-test
/// instead of being carried over, or dropped, by guess. At run time an unclassified field is warned about; the
/// whole-profile copy on a fresh profile still takes it and the played-profile merge leaves it alone.
///
/// Why each field sits where it does: counters and totals a run builds (counts, streaks, playtime, floors, card, encounter
/// and fight records) are seeded once and never summed, because the modded profile's own runs add to them afterwards;
/// the score is spent and wrapped by the game on every unlock (NGameOverScreen), so refilling it would grant unlocks again;
/// a pending character unlock is cleared once the animation has played; choices the player made in menus (preferred_*)
/// are the profile's own once it has been played. Ascension limits, epochs, wongo points and test-subject kills only
/// ever grow (their write sites only add), so they can be raised on every launch.
/// </summary>
public static class CarryFields
{
    private static readonly Dictionary<string, CarryBucket> Table = Build();

    private static readonly Type[] Types =
    [
        typeof(SerializableProgress), typeof(CharacterStats), typeof(CharacterModeStats), typeof(BadgeStats), typeof(CardStats),
        typeof(EncounterStats), typeof(EnemyStats), typeof(AncientStats), typeof(AncientCharacterStats), typeof(FightStats),
        typeof(SerializableEpoch), typeof(SerializableUnlockedAchievement), typeof(PendingDreadWinStreakResult),
    ];

    private static Dictionary<string, CarryBucket> Build()
    {
        var t = new Dictionary<string, CarryBucket>();
        void Add(string type, CarryBucket bucket, params string[] fields)
        {
            foreach (string f in fields) t[$"{type}.{f}"] = bucket;
        }

        // SerializableProgress (the file)
        Add("SerializableProgress", CarryBucket.IgnoredId, "schema_version", "unique_id", "total_unlocks");
        Add("SerializableProgress", CarryBucket.MonotoneUnion,
            "character_stats", "encounter_stats", "enemy_stats", "ancient_stats", "ftue_completed", "unlocked_achievements",
            "discovered_cards", "discovered_relics", "discovered_events", "discovered_potions", "discovered_acts");
        Add("SerializableProgress", CarryBucket.RaiseOnly,
            "epochs", "max_multiplayer_ascension", "max_blitz_ascension", "wongo_points", "test_subject_kills");
        Add("SerializableProgress", CarryBucket.SeedOnly,
            "card_stats", "enable_ftues", "total_playtime", "current_score", "floors_climbed", "architect_damage",
            "preferred_multiplayer_ascension", "preferred_blitz_ascension", "pending_character_unlock",
            "preferred_standard_character", "preferred_multiplayer_standard_character", "preferred_blitz_character",
            "preferred_multiplayer_blitz_character", "preferred_dread_character", "preferred_multiplayer_dread_character",
            "preferred_dread_rotating_tickbox_on_singleplayer", "preferred_dread_rotating_tickbox_on_multiplayer",
            "current_singleplayer_dread_starting_character_for_rotation", "current_multiplayer_dread_starting_character_for_rotation",
            "pending_singleplayer_dread_win_streak_result", "pending_multiplayer_dread_win_streak_result");

        // One character's record
        Add("CharacterStats", CarryBucket.RaiseOnly, "max_ascension", "highest_ascension_won");
        Add("CharacterStats", CarryBucket.SeedWhole,
            "id", "preferred_ascension", "standard_stats", "standard_stats_multiplayer", "blitz_stats", "blitz_stats_multiplayer",
            "dread_stats", "dread_stats_multiplayer",
            "best_singleplayer_dread_win_streak_this_version", "best_singleplayer_dread_win_streak_this_version_tag",
            "best_singleplayer_dread_win_streak_old_version", "best_singleplayer_dread_win_streak_old_version_tag",
            "current_singleplayer_dread_win_streak",
            "best_multiplayer_dread_win_streak_this_version", "best_multiplayer_dread_win_streak_this_version_tag",
            "best_multiplayer_dread_win_streak_old_version", "best_multiplayer_dread_win_streak_old_version_tag",
            "current_multiplayer_dread_win_streak", "playtime");
        Add("CharacterModeStats", CarryBucket.SeedWhole, "total_wins", "total_losses", "fastest_win_time", "best_win_streak", "current_streak", "badges");
        Add("BadgeStats", CarryBucket.SeedWhole, "id", "count", "rarity");

        // Records added whole when the modded profile lacks the entry, never merged into one it has
        Add("CardStats", CarryBucket.SeedWhole, "id", "times_picked", "times_skipped", "times_won", "times_lost");
        Add("EncounterStats", CarryBucket.SeedWhole, "encounter_id", "fight_stats");
        Add("EnemyStats", CarryBucket.SeedWhole, "enemy_id", "fight_stats");
        Add("AncientStats", CarryBucket.SeedWhole, "ancient_id", "character_stats");
        Add("AncientCharacterStats", CarryBucket.SeedWhole, "character", "wins", "losses");
        Add("FightStats", CarryBucket.SeedWhole, "character", "wins", "losses");
        Add("SerializableUnlockedAchievement", CarryBucket.SeedWhole, "achievement", "unlock_time");
        Add("PendingDreadWinStreakResult", CarryBucket.SeedWhole,
            "character_id", "was_reset", "win_streak_before_reset", "initial_rotating_character_before_reset", "win_streak_increase");

        // An epoch: the further state wins, its date follows
        Add("SerializableEpoch", CarryBucket.SeedWhole, "id");
        Add("SerializableEpoch", CarryBucket.RaiseOnly, "state", "obtain_date");
        return t;
    }

    /// <summary>The bucket of <paramref name="type"/>'s field with the JSON name <paramref name="json"/>, or null when it
    /// has no row.</summary>
    public static CarryBucket? Bucket(Type type, string json) =>
        Table.TryGetValue($"{type.Name}.{json}", out CarryBucket b) ? b : null;

    /// <summary>The saved fields of a type: its properties with a JSON name that the serializer doesn't skip.</summary>
    public static IEnumerable<(PropertyInfo Prop, string Json)> SavedFields(Type type)
    {
        foreach (PropertyInfo p in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (p.GetCustomAttribute<JsonIgnoreAttribute>() != null) continue;
            if (p.GetCustomAttribute<JsonPropertyNameAttribute>() is { } name) yield return (p, name.Name);
        }
    }

    /// <summary>Fields of the game's types (or of <paramref name="types"/>, for the probe's own check) that have no row.</summary>
    public static List<string> Unclassified(IEnumerable<Type>? types = null) =>
        (types ?? Types).SelectMany(t => SavedFields(t).Where(f => Bucket(t, f.Json) == null).Select(f => $"{t.Name}.{f.Json}")).ToList();

    /// <summary>Everything wrong with the table against the game's types: unclassified fields and rows for fields the game
    /// no longer has.</summary>
    public static List<string> Problems()
    {
        List<string> problems = Unclassified().Select(f => $"{f} is a saved field of the game with no carry-over rule").ToList();
        HashSet<string> real = Types.SelectMany(t => SavedFields(t).Select(f => $"{t.Name}.{f.Json}")).ToHashSet();
        foreach (string row in Table.Keys.Where(k => !real.Contains(k))) problems.Add($"{row} has a carry-over rule but the game has no such field");
        return problems;
    }

    /// <summary>The whole table, one line per field, for the log and the report.</summary>
    public static IEnumerable<string> Rows() => Table.OrderBy(r => r.Key, StringComparer.Ordinal).Select(r => $"{r.Key} = {r.Value}");
}
