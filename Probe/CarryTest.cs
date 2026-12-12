using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Saves;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of the carry-over's merge (<see cref="CarryMerge"/>) and its rulebook (<see cref="CarryFields"/>), on the
/// game's own save objects built here. The game's migrations and <c>ProgressState</c> need Godot and can't run in the
/// probe, so what is tested is everything the mod does around them: the freshness decision, the seed, the played-profile
/// merge, the seeded marker, the skip decision for an unreadable file, and that every saved field of the game has a rule.
/// <c>carry replay</c> runs the merge on real files, read-only.
/// </summary>
public static class CarryTest
{
    private static ModelId M(string id) => ModelId.Deserialize(id);

    private static SerializableProgress Prog() => new() { SchemaVersion = 27 };

    private static CharacterStats Char(string id, int max = 0, int wins = 0, int losses = 0, long playtime = 0, int won = 0)
    {
        var c = new CharacterStats { Id = M(id), MaxAscension = max, HighestAscensionWon = won, Playtime = playtime };
        c.StandardStats.TotalWins = wins;
        c.StandardStats.TotalLosses = losses;
        return c;
    }

    private static CarryMerge.Evidence None => new(false, false, false);

    private static string Json(object? value, Type type) => JsonSerializer.Serialize(value, type, JsonSerializationUtility.Options);

    /// <summary>A minimal in-memory mod storage for the seeded marker.</summary>
    private sealed class Memory : IModStore
    {
        public readonly Dictionary<string, byte[]> Files = [];
        public byte[]? ReadBytes(string name) => Files.GetValueOrDefault(name);
        public bool WriteBytes(string name, byte[] bytes) { Files[name] = bytes; return true; }
        public bool AppendBytes(string name, byte[] bytes) { Files[name] = [.. Files.GetValueOrDefault(name) ?? [], .. bytes]; return true; }
        public bool Exists(string name) => Files.ContainsKey(name);
        public bool FolderExists(string name) => true;
        public bool CreateFolder(string name) => true;
        public bool Delete(string name) => Files.Remove(name);
        public bool Move(string from, string to) { Files[to] = Files[from]; return Files.Remove(from); }
        public IReadOnlyList<string> List(string folder) => [];
        public string? ReadShippedText(string name) => null;
    }

    // ---- a save with every saved field set to something other than its default (the rulebook's behavioural check)

    private static object Fill(Type type)
    {
        if (type == typeof(ModelId)) return M("CHARACTER.FILLED");
        if (type == typeof(SerializableEpoch)) return new SerializableEpoch("EPOCH.FILLED", EpochState.Revealed) { ObtainDate = 5 };
        object obj = Activator.CreateInstance(type)!;
        foreach ((PropertyInfo prop, string _) in CarryFields.SavedFields(type))
        {
            if (prop.SetMethod == null || prop.Name == "UniqueId") continue;
            prop.SetValue(obj, Different(prop.PropertyType, prop.GetValue(obj)));
        }
        return obj;
    }

    private static object? Different(Type t, object? current)
    {
        Type u = Nullable.GetUnderlyingType(t) ?? t;
        if (u == typeof(bool)) return !(bool)(current ?? false);
        if (u == typeof(int)) return (int)(current ?? 0) + 3;
        if (u == typeof(long)) return (long)(current ?? 0L) + 3;
        if (u == typeof(string)) return "filled";
        if (u.IsEnum) return Enum.GetValues(u).Cast<object>().Last();
        if (u.IsGenericType && u.GetGenericTypeDefinition() == typeof(List<>))
        {
            var list = (IList)Activator.CreateInstance(u)!;
            Type item = u.GetGenericArguments()[0];
            list.Add(item == typeof(string) ? "filled" : Fill(item));
            return list;
        }
        return Fill(u);
    }

    private static SerializableProgress FullSource()
    {
        var s = (SerializableProgress)Fill(typeof(SerializableProgress));
        s.CharStats = [(CharacterStats)Fill(typeof(CharacterStats))];
        return s;
    }

    // ---- the replay's stand-in for the game's migrations

    /// <summary>Brings an older progress file to the shape of schema 27 for the replay: V25->V26 (highest_ascension_won from
    /// max_ascension) and V26->V27 (the flat counts move into standard_stats), ported from the game's migrations, and the
    /// game's own id renames (V22->V23, V24->V25, plain data). The epoch grants of V23->V24 and the enemy removal of
    /// V21->V22 need the game's model data and are not run.</summary>
    private static SerializableProgress FromFile(string path, out string note)
    {
        JsonNode root = JsonNode.Parse(File.ReadAllText(path))!;
        int version = root["schema_version"]!.GetValue<int>();
        note = $"schema {version}";
        if (version < 27)
        {
            if (version < 23) MegaCrit.Sts2.Core.Saves.Migrations.Shared.SharedMigrationHelper.ReplaceModelIds(root, MegaCrit.Sts2.Core.Saves.Migrations.Shared.SharedMigrationHelper.v110Renames);
            if (version < 25) MegaCrit.Sts2.Core.Saves.Migrations.Shared.SharedMigrationHelper.ReplaceModelIds(root, MegaCrit.Sts2.Core.Saves.Migrations.Shared.SharedMigrationHelper.v114Renames);
            foreach (JsonNode? c in root["character_stats"]?.AsArray() ?? [])
            {
                if (c == null) continue;
                if (version < 26)
                {
                    int max = c["max_ascension"]?.GetValue<int>() ?? 0;
                    c["highest_ascension_won"] = max == 10 ? 10 : Math.Max(max - 1, 0);
                }
                var standard = new JsonObject();
                foreach (string key in new[] { "total_wins", "total_losses", "fastest_win_time", "best_win_streak", "current_streak", "badges" })
                {
                    if (c[key] is { } v) standard[key] = v.DeepClone();
                    c.AsObject().Remove(key);
                }
                c["standard_stats"] = standard;
            }
            root["schema_version"] = 27;
            note += " -> 27 (the game's id renames, plus a probe port of V25->V26 and V26->V27)";
        }
        return JsonSerializer.Deserialize(root.ToJsonString(), JsonSerializationUtility.GetTypeInfo<SerializableProgress>())!;
    }

    private static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static string Summary(SerializableProgress p) =>
        $"{p.CharStats.Count} characters, {p.DiscoveredCards.Count} cards, {p.DiscoveredRelics.Count} relics, {p.DiscoveredEvents.Count} events, " +
        $"{p.DiscoveredPotions.Count} potions, {p.Epochs.Count} epochs, {p.FtueCompleted.Count} tutorials, {p.EncounterStats.Count}/{p.EnemyStats.Count}/{p.AncientStats.Count} encounter/enemy/ancient, " +
        $"{p.CardStats.Count} card stats, score {p.CurrentScore}, playtime {p.TotalPlaytime}, floors {p.FloorsClimbed}, wongo {p.WongoPoints}, test subject {p.TestSubjectKills}";

    /// <summary>What the carry-over would do from a real standard file into a real modded file (or an empty profile for
    /// "-"), read-only. Prints the decision and every line the mod would log, and checks both files are byte-identical
    /// afterwards.</summary>
    public static int Replay(string standardFile, string moddedFile)
    {
        string shaStandard = Sha(standardFile);
        string? shaModded = moddedFile == "-" ? null : Sha(moddedFile);
        SerializableProgress src = FromFile(standardFile, out string note);
        SerializableProgress dest = moddedFile == "-" ? Prog() : FromFile(moddedFile, out _);
        string saves = moddedFile == "-" ? "" : Path.GetDirectoryName(Path.GetFullPath(moddedFile))!;
        string history = Path.Combine(saves, "history");
        bool hasHistory = saves.Length > 0 && Directory.Exists(history) && Directory.EnumerateFiles(history, "*.run").Any();
        bool hasCurrent = saves.Length > 0 && Directory.EnumerateFiles(saves, "current_run*.save").Any();

        Console.WriteLine($"standard: {standardFile} ({note})");
        Console.WriteLine($"  {Summary(src)}");
        Console.WriteLine($"modded:   {(moddedFile == "-" ? "(empty profile)" : moddedFile)}  history files: {hasHistory}, run in progress: {hasCurrent}");
        Console.WriteLine($"  {Summary(dest)}");
        string? played = CarryMerge.PlayedReason(dest, src, new CarryMerge.Evidence(false, hasHistory, hasCurrent));
        Console.WriteLine(played == null ? "decision: FRESH, seeded with the whole standard profile" : $"decision: PLAYED ({played}), additions only");
        CarryMerge.Report report = CarryMerge.Apply(src, dest, played == null);
        foreach (string line in report.Lines) Console.WriteLine("  would log: " + line);
        if (report.Lines.Count == 0) Console.WriteLine("  would add nothing");
        Console.WriteLine($"after: {Summary(dest)}");
        foreach (CharacterStats c in dest.CharStats)
            Console.WriteLine($"  {c.Id}: max {c.MaxAscension}, won {c.HighestAscensionWon}, standard {c.StandardStats.TotalWins}W/{c.StandardStats.TotalLosses}L, multiplayer {c.StandardStatsMultiplayer.TotalWins}W/{c.StandardStatsMultiplayer.TotalLosses}L, playtime {c.Playtime}");

        bool intact = Sha(standardFile) == shaStandard && (moddedFile == "-" || Sha(moddedFile) == shaModded);
        Console.WriteLine(intact ? "source files byte-identical after the replay" : "FAIL: a source file changed");
        return intact ? 0 : 1;
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        // ---- the rulebook against the game's own types
        List<string> problems = CarryFields.Problems();
        foreach (string p in problems) Console.WriteLine("     rulebook: " + p);
        Check($"every saved field of the game's progress types has a rule, and every rule a field ({CarryFields.Rows().Count()} rows)", problems.Count == 0);
        Check("a field the rulebook doesn't know is named (the guard fires on a game that adds one)",
            CarryFields.Unclassified([typeof(Unknown)]).SequenceEqual(["Unknown.brand_new"]));

        // The rulebook is true to the merge: every top-level field, filled in the source, changes (or not) as its bucket says.
        foreach (bool fresh in new[] { false, true })
        {
            SerializableProgress src = FullSource();
            SerializableProgress dest = Prog();
            SerializableProgress before = CarryMerge.Clone(dest);
            string uniqueBefore = dest.UniqueId;
            string srcBefore = CarryMerge.Canon(src);
            CarryMerge.Apply(src, dest, fresh);
            var wrong = new List<string>();
            foreach ((PropertyInfo prop, string json) in CarryFields.SavedFields(typeof(SerializableProgress)))
            {
                bool same = Json(prop.GetValue(dest), prop.PropertyType) == Json(prop.GetValue(before), prop.PropertyType);
                CarryBucket bucket = CarryFields.Bucket(typeof(SerializableProgress), json)!.Value;
                bool shouldChange = bucket is CarryBucket.MonotoneUnion or CarryBucket.RaiseOnly || (fresh && bucket == CarryBucket.SeedOnly);
                if (json == "unique_id") continue;
                if (shouldChange == same) wrong.Add($"{json} ({bucket}, {(same ? "unchanged" : "changed")})");
            }
            foreach (string w in wrong) Console.WriteLine("     " + w);
            string mode = fresh ? "fresh" : "played";
            Check($"{mode}: every top-level field changes exactly as its bucket says", wrong.Count == 0);
            Check($"{mode}: the profile's own unique_id is never replaced", dest.UniqueId == uniqueBefore);
            Check($"{mode}: the source is not changed by the merge", CarryMerge.Canon(src) == srcBefore);
        }

        // One character, every field filled: raise-only fields move on an entry the profile has; seed-whole ones only when fresh.
        foreach (bool fresh in new[] { false, true })
        {
            string mode = fresh ? "fresh" : "played";
            SerializableProgress src = Prog();
            var filled = (CharacterStats)Fill(typeof(CharacterStats));
            src.CharStats.Add(filled);
            var pristine = new CharacterStats { Id = filled.Id };

            SerializableProgress dest = Prog();
            dest.CharStats.Add(new CharacterStats { Id = filled.Id });
            CarryMerge.Apply(src, dest, fresh);
            var wrong = CharacterProblems(dest.CharStats.Single(), pristine, fresh);
            foreach (string w in wrong) Console.WriteLine("     " + w);
            Check($"{mode}: every field of an existing character entry changes exactly as its bucket says", wrong.Count == 0);

            SerializableProgress empty = Prog();
            CarryMerge.Apply(src, empty, fresh);
            var wrongAdded = CharacterProblems(empty.CharStats.Single(), pristine, fresh);
            foreach (string w in wrongAdded) Console.WriteLine("     " + w);
            Check($"{mode}: a missing character entry is added {(fresh ? "whole" : "with its ascension limits and no counts")}", wrongAdded.Count == 0);
        }

        // ---- fresh or played, decided before anything is copied
        SerializableProgress source = Prog();
        source.CharStats.Add(Char("CHARACTER.IRONCLAD", max: 5, wins: 10, losses: 4, playtime: 900));
        source.CharStats.Add(Char("CHARACTER.SILENT", max: 2, wins: 1, losses: 1));
        source.TotalPlaytime = 1000;
        source.CurrentScore = 72;
        source.PendingCharacterUnlock = M("CHARACTER.SILENT");
        source.FloorsClimbed = 17;
        source.CardStats.Add(new CardStats { Id = M("CARD.STRIKE"), TimesPicked = 4 });
        Check("empty profile is fresh", CarryMerge.PlayedReason(Prog(), source, None) == null);

        SerializableProgress oldCarry = Prog();
        oldCarry.CharStats.Add(Char("CHARACTER.IRONCLAD", max: 5, wins: 10, losses: 4));
        Check("a profile holding exactly the counts an earlier carry-over put there is fresh", CarryMerge.PlayedReason(oldCarry, source, None) == null);
        SerializableProgress lessThanSource = Prog();
        lessThanSource.CharStats.Add(Char("CHARACTER.IRONCLAD", wins: 3, losses: 0));
        Check("counts below the source's are fresh too", CarryMerge.PlayedReason(lessThanSource, source, None) == null);

        Check("a seeded marker makes it played", CarryMerge.PlayedReason(Prog(), source, new(true, false, false)) != null);
        Check("run history files make it played", CarryMerge.PlayedReason(Prog(), source, new(false, true, false)) != null);
        Check("a run in progress makes it played", CarryMerge.PlayedReason(Prog(), source, new(false, false, true)) != null);
        SerializableProgress own = Prog();
        own.CharStats.Add(Char("CHARACTER.IRONCLAD", wins: 11, losses: 4));
        Check("one win above the source's makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        own = Prog();
        own.CharStats.Add(Char("CHARACTER.DEFECT", losses: 1));
        Check("a loss with a character the source lacks makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        own = Prog();
        own.CharStats.Add(Char("CHARACTER.IRONCLAD", playtime: 5));
        Check("character playtime makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        own = Prog();
        own.CardStats.Add(new CardStats { Id = M("CARD.STRIKE") });
        Check("a card record makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        own = Prog();
        own.EncounterStats.Add(new EncounterStats { Id = M("ENCOUNTER.X") });
        Check("an encounter record makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        own = Prog();
        own.FloorsClimbed = 1;
        Check("floors climbed makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        own = Prog();
        own.CurrentScore = 1;
        Check("a score makes it played", CarryMerge.PlayedReason(own, source, None) != null);
        Check("a source with runs is worth seeding from, an empty one is not", CarryMerge.SourceHasRuns(source) && !CarryMerge.SourceHasRuns(Prog()));

        // ---- the seeded marker, and the sequence of launches
        var store = new Memory();
        ModFiles.Use(store);
        try
        {
            Check("no marker yet: not seeded", !CarrySeeded.IsSeeded(3, "AAAAAAA"));
            CarrySeeded.Mark(3, "AAAAAAA", "x");
            Check("marker written: seeded", CarrySeeded.IsSeeded(3, "AAAAAAA"));
            Check("the marker is per profile", !CarrySeeded.IsSeeded(1, "AAAAAAA"));
            Check("a profile the game started over (new unique_id) is not seeded", !CarrySeeded.IsSeeded(3, "BBBBBBB"));
            store.Files.Clear();
            store.Files["carry/seeded-profile3.json"] = "{ not json"u8.ToArray();
            Check("an unreadable marker counts as seeded (never seed twice by accident)", CarrySeeded.IsSeeded(3, "AAAAAAA"));
            store.Files.Clear();

            // Launch 1: fresh profile, seeded. Launch 2: the player has spent the score, cleared the unlock and played.
            SerializableProgress dest = Prog();
            string id = dest.UniqueId;
            string? why = CarryMerge.PlayedReason(dest, source, new(CarrySeeded.IsSeeded(3, id), false, false));
            CarryMerge.Report first = CarryMerge.Apply(source, dest, why == null);
            if (why == null && CarryMerge.SourceHasRuns(source)) CarrySeeded.Mark(3, id, "test");
            Check("launch 1: a fresh profile is seeded with counts, score, pending unlock, playtime and floors",
                why == null && first.Changed && dest.CharStats.Count == 2 && dest.CharStats[0].StandardStats.TotalWins == 10 &&
                dest.CurrentScore == 72 && dest.PendingCharacterUnlock == M("CHARACTER.SILENT") && dest.TotalPlaytime == 1000 && dest.FloorsClimbed == 17 &&
                dest.CardStats.Count == 1 && dest.CharStats[0].Playtime == 900);
            Check("launch 1: one line per carried field group", first.Lines.Count >= 2 && first.Lines.Any(l => l.StartsWith("character_stats: added")) && first.Lines.Any(l => l.StartsWith("seeded:")));
            foreach (string line in first.Lines) Console.WriteLine("     " + line);

            dest.CurrentScore = 10;
            dest.PendingCharacterUnlock = ModelId.none;
            dest.CharStats[0].StandardStats.TotalWins = 12;
            dest.CardStats[0].TimesPicked = 9;
            dest.FloorsClimbed = 40;
            string? why2 = CarryMerge.PlayedReason(dest, source, new(CarrySeeded.IsSeeded(3, id), false, false));
            CarryMerge.Report second = CarryMerge.Apply(source, dest, why2 == null);
            Check("launch 2: the seeded marker makes it played", why2 != null);
            Check("launch 2: the score is not refilled and the unlock not set again", dest.CurrentScore == 10 && dest.PendingCharacterUnlock == ModelId.none);
            Check("launch 2: counts, card records and floors the profile built on its own stay as they are",
                dest.CharStats[0].StandardStats.TotalWins == 12 && dest.CardStats[0].TimesPicked == 9 && dest.FloorsClimbed == 40);
            Check("launch 2: nothing to add, nothing changed", !second.Changed && second.Lines.Count == 0);
        }
        finally { ModFiles.Use(null); }

        // ---- the played-profile merge, one rule at a time
        SerializableProgress s1 = Prog(), d1 = Prog();
        s1.DiscoveredCards = [M("CARD.B"), M("CARD.C")];
        d1.DiscoveredCards = [M("CARD.A"), M("CARD.B")];
        s1.FtueCompleted = ["tip2", "tip3"];
        d1.FtueCompleted = ["tip1", "tip2"];
        s1.UnlockedAchievements = [new SerializableUnlockedAchievement { Achievement = "x", UnlockTime = 5 }, new SerializableUnlockedAchievement { Achievement = "y", UnlockTime = 6 }];
        d1.UnlockedAchievements = [new SerializableUnlockedAchievement { Achievement = "x", UnlockTime = 99 }];
        CarryMerge.Apply(s1, d1, false);
        Check("discoveries are unioned, the profile's own order kept", d1.DiscoveredCards.Select(c => c.Entry).SequenceEqual(["A", "B", "C"]));
        Check("tutorials are unioned", d1.FtueCompleted.SequenceEqual(["tip1", "tip2", "tip3"]));
        Check("achievements are unioned, the profile's own unlock time kept", d1.UnlockedAchievements.Count == 2 && d1.UnlockedAchievements.Single(a => a.Achievement == "x").UnlockTime == 99);

        SerializableProgress s2 = Prog(), d2 = Prog();
        var encSrc = new EncounterStats { Id = M("ENCOUNTER.E1") };
        encSrc.FightStats.Add(new FightStats { Character = M("CHARACTER.IRONCLAD"), Wins = 5, Losses = 1 });
        var encHave = new EncounterStats { Id = M("ENCOUNTER.E1") };
        encHave.FightStats.Add(new FightStats { Character = M("CHARACTER.IRONCLAD"), Wins = 2, Losses = 0 });
        s2.EncounterStats = [encSrc, new EncounterStats { Id = M("ENCOUNTER.E2") }];
        d2.EncounterStats = [encHave];
        s2.EnemyStats = [new EnemyStats { Id = M("MONSTER.M1") }];
        var ancHave = new AncientStats { Id = M("ANCIENT.A2") };
        ancHave.CharStats.Add(new AncientCharacterStats { Character = M("CHARACTER.IRONCLAD"), Wins = 3 });
        d2.AncientStats = [ancHave];
        var ancSrc = new AncientStats { Id = M("ANCIENT.A2") };
        ancSrc.CharStats.Add(new AncientCharacterStats { Character = M("CHARACTER.IRONCLAD"), Wins = 9 });
        s2.AncientStats = [new AncientStats { Id = M("ANCIENT.A1") }, ancSrc];
        CarryMerge.Apply(s2, d2, false);
        Check("encounter, enemy and ancient entries the profile lacks are added",
            d2.EncounterStats.Count == 2 && d2.EnemyStats.Count == 1 && d2.AncientStats.Count == 2);
        Check("an entry the profile has is not summed or overwritten",
            d2.EncounterStats.Single(e => e.Id == M("ENCOUNTER.E1")).TotalWins == 2 && d2.AncientStats.Single(a => a.Id == M("ANCIENT.A2")).TotalWins == 3);

        SerializableProgress s3 = Prog(), d3 = Prog();
        s3.Epochs = [new("EPOCH.A", EpochState.Revealed) { ObtainDate = 11 }, new("EPOCH.B", EpochState.Obtained), new("EPOCH.C", EpochState.NotObtained), new("EPOCH.D", EpochState.Obtained), new("EPOCH.GONE_FROM_GAME", EpochState.Obtained)];
        d3.Epochs = [new("EPOCH.A", EpochState.Obtained) { ObtainDate = 50 }, new("EPOCH.B", EpochState.Revealed), new("EPOCH.UNKNOWN_TO_SOURCE", EpochState.Obtained), new("EPOCH.D", EpochState.ObtainedNoSlot)];
        CarryMerge.Apply(s3, d3, false);
        SerializableEpoch Ep(string e) => d3.Epochs.Single(x => x.Id == e);
        Check("an epoch is raised to the further state", Ep("EPOCH.A").State == EpochState.Revealed && Ep("EPOCH.D").State == EpochState.Obtained);
        Check("an epoch the profile has further on is never lowered", Ep("EPOCH.B").State == EpochState.Revealed);
        Check("epochs the profile lacks are added with their state", Ep("EPOCH.C").State == EpochState.NotObtained);
        Check("an epoch id this game doesn't know is kept, not dropped", d3.Epochs.Any(e => e.Id == "EPOCH.UNKNOWN_TO_SOURCE") && d3.Epochs.Any(e => e.Id == "EPOCH.GONE_FROM_GAME"));
        Check("the earliest date an epoch was obtained stands", Ep("EPOCH.A").ObtainDate == 11);

        SerializableProgress s4 = Prog(), d4 = Prog();
        s4.MaxMultiplayerAscension = 6; d4.MaxMultiplayerAscension = 8;
        s4.MaxBlitzAscension = 3; d4.MaxBlitzAscension = 1;
        s4.WongoPoints = 840; d4.WongoPoints = 100;
        s4.TestSubjectKills = 150; d4.TestSubjectKills = 200;
        s4.CharStats = [Char("CHARACTER.IRONCLAD", max: 10, won: 9, wins: 99, losses: 99), Char("CHARACTER.NEW", max: 3, won: 2, wins: 7, losses: 7)];
        d4.CharStats = [Char("CHARACTER.IRONCLAD", max: 4, won: 7, wins: 1, losses: 2)];
        CarryMerge.Apply(s4, d4, false);
        Check("ascension limits, wongo points and test subject kills are raised, never lowered",
            d4.MaxMultiplayerAscension == 8 && d4.MaxBlitzAscension == 3 && d4.WongoPoints == 840 && d4.TestSubjectKills == 200 &&
            d4.CharStats[0].MaxAscension == 10 && d4.CharStats[0].HighestAscensionWon == 9);
        Check("a played profile's counts are never summed or overwritten", d4.CharStats[0].StandardStats.TotalWins == 1 && d4.CharStats[0].StandardStats.TotalLosses == 2);
        CharacterStats added = d4.CharStats.Single(c => c.Id == M("CHARACTER.NEW"));
        SerializableProgress s6 = Prog(), d6 = Prog();
        s6.CharStats = [Char("CHARACTER.RETIRED")];
        CarryMerge.Apply(s6, d6, false);
        Check("a character entry with nothing to carry (no ascension) is not added to a played profile, but is to a fresh one",
            d6.CharStats.Count == 0 && CarryMerge.Apply(s6, d6, true).Changed && d6.CharStats.Count == 1);
        Check("a character the played profile lacks is added with its limits and no counts",
            added.MaxAscension == 3 && added.HighestAscensionWon == 2 && added.StandardStats.TotalWins == 0 && added.StandardStats.TotalLosses == 0);

        // Merging the same source again changes nothing; the result shares nothing with the source.
        foreach (bool fresh in new[] { false, true })
        {
            string mode = fresh ? "fresh" : "played";
            SerializableProgress twice = Prog();
            CarryMerge.Apply(s4, twice, fresh);
            Check($"{mode}: merging the same source again changes nothing", !CarryMerge.Apply(s4, twice, fresh).Changed);
            Check($"{mode}: the result shares nothing with the source", !ReferenceEquals(twice.CharStats[0], s4.CharStats[0]) && !ReferenceEquals(twice.CharStats[1], s4.CharStats[1]));
        }

        // A fresh profile takes the whole standard profile, over what an earlier carry-over left.
        SerializableProgress d5 = Prog();
        d5.CharStats.Add(Char("CHARACTER.IRONCLAD", max: 5, wins: 10, losses: 4));
        d5.DiscoveredCards = [M("CARD.EXTRA")];
        SerializableProgress s5 = CarryMerge.Clone(source);
        s5.DiscoveredCards = [M("CARD.X"), M("CARD.Y")];
        CarryMerge.Apply(s5, d5, true);
        Check("fresh: counts, playtime and totals come from the standard profile; the profile's own extra discovery stays",
            d5.CharStats.Single(c => c.Id == M("CHARACTER.IRONCLAD")).Playtime == 900 && d5.TotalPlaytime == 1000 && d5.DiscoveredCards.Count == 3);

        // ---- the load verdict: anything but a clean read skips the carry-over
        Check("a clean read is used", CarryLoad.SkipReason(ReadSaveStatus.Success, true, null) == null);
        Check("a clean migration is used", CarryLoad.SkipReason(ReadSaveStatus.MigrationRequired, true, null) == null);
        Check("a failed migration skips, naming why", CarryLoad.SkipReason(ReadSaveStatus.MigrationFailed, false, "boom") is { } mf && mf.Contains("migration") && mf.Contains("boom"));
        Check("a future version skips", CarryLoad.SkipReason(ReadSaveStatus.FutureVersion, false, null) is { } fv && fv.Contains("newer"));
        Check("a partly recovered file skips", CarryLoad.SkipReason(ReadSaveStatus.RecoveredWithDataLoss, true, null) != null);
        Check("a repaired file skips (fail closed)", CarryLoad.SkipReason(ReadSaveStatus.JsonRepaired, true, null) != null);
        Check("a read with no data skips", CarryLoad.SkipReason(ReadSaveStatus.Success, false, null) != null);
        Check("every other status skips", Enum.GetValues<ReadSaveStatus>()
            .Where(s => s is not (ReadSaveStatus.Success or ReadSaveStatus.MigrationRequired))
            .All(s => CarryLoad.SkipReason(s, true, null) != null));

        // ---- the save on disk
        string text = JsonSerializer.Serialize(CarryMerge.Clone(d4), JsonSerializationUtility.GetTypeInfo<SerializableProgress>());
        Check("a file holding exactly the merged profile is recognised", CarryMerge.SameContent(text, d4));
        Check("a file that is not the merged profile is not", !CarryMerge.SameContent(text, d3) && !CarryMerge.SameContent("{ broken", d4));

        Console.WriteLine(ok ? "carry self-test passed" : "carry self-test FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>The fields of a character entry that did not change as the rulebook says (raise-only fields always, seed-whole
    /// ones only when fresh), compared with an untouched entry.</summary>
    private static List<string> CharacterProblems(CharacterStats merged, CharacterStats pristine, bool fresh)
    {
        var wrong = new List<string>();
        foreach ((PropertyInfo prop, string json) in CarryFields.SavedFields(typeof(CharacterStats)))
        {
            if (json == "id") continue;
            bool same = Json(prop.GetValue(merged), prop.PropertyType) == Json(prop.GetValue(pristine), prop.PropertyType);
            CarryBucket bucket = CarryFields.Bucket(typeof(CharacterStats), json)!.Value;
            bool shouldChange = bucket == CarryBucket.RaiseOnly || (fresh && bucket == CarryBucket.SeedWhole);
            if (shouldChange == same) wrong.Add($"{json} ({bucket}, {(same ? "unchanged" : "changed")})");
        }
        return wrong;
    }

    private sealed class Unknown
    {
        [JsonPropertyName("brand_new")] public int BrandNew { get; set; }
        [JsonIgnore] public int Skipped { get; set; }
    }
}
