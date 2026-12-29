using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the multiplayer chest log (<see cref="ChestLog"/>, <see cref="ChestEntry"/>). The awards are made by the
/// game's own TreasureRoomRelicSynchronizer.AwardRelics with its real Rng; the run state is a stand-in. Needs no game or Steam.</summary>
public static class ChestTest
{
    /// <summary>Answers the few members of IRunState the award reads.</summary>
    public class FakeRun : DispatchProxy
    {
        public List<Player> Seats = [];
        public GameMode Mode;

        protected override object? Invoke(MethodInfo? method, object?[]? args) => method!.Name switch
        {
            "get_Players" => Seats,
            "get_GameMode" => Mode,
            "GetPlayerSlotIndex" => Seats.IndexOf((Player)args![0]!),
            "GetPlayer" => Seats[0],
            _ => throw new NotSupportedException(method.Name),
        };
    }

    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;

    private static void Set(object on, string field, object? value) =>
        (typeof(TreasureRoomRelicSynchronizer).GetField(field, Private) ?? throw new MissingFieldException(field)).SetValue(on, value);

    private static readonly Lazy<RelicModel[]> Shelf = new(() => [new Anchor(), new Lantern(), new Vajra(), new BagOfMarbles(), new OddlySmoothStone(), new Strawberry(), new Pear(), new Mango()]);

    /// <summary>One award by the game. Returns what the game raised and the entry the mod makes of it.</summary>
    private static (List<RelicPickingResult> Results, List<Player> Players) Award(int players, int relics, int?[] votes, uint seed, bool blitz, int round)
    {
        List<Player> seats = Enumerable.Range(0, players).Select(_ => (Player)RuntimeHelpers.GetUninitializedObject(typeof(Player))).ToList();
        IRunState run = DispatchProxy.Create<IRunState, FakeRun>();
        ((FakeRun)(object)run).Seats = seats;
        ((FakeRun)(object)run).Mode = blitz ? GameMode.Blitz : GameMode.Standard;

        var sync = (TreasureRoomRelicSynchronizer)RuntimeHelpers.GetUninitializedObject(typeof(TreasureRoomRelicSynchronizer));
        Set(sync, "_runState", run);
        Set(sync, "_rng", new Rng(seed));
        Set(sync, "_currentRelics", Shelf.Value.Take(relics).ToList());
        Set(sync, "_votes", votes.Select(v => new TreasureRoomRelicSynchronizer.PlayerVote { index = v, voteReceived = true }).ToList());
        Set(sync, "_rounds", blitz ? 2 : 1);
        Set(sync, "_currentRound", round);

        List<RelicPickingResult>? raised = null;
        sync.RelicsAwarded += (results, _) => raised = results;
        typeof(TreasureRoomRelicSynchronizer).GetMethod("AwardRelics", Private)!.Invoke(sync, null);
        return (raised!, seats);
    }

    /// <summary>The site's validity rules on one entry; null when it holds them all.</summary>
    private static string? Broken(JsonObject e, int seats)
    {
        List<string?> relics = e["relics"]!.AsArray().Select(r => (string?)r).ToList();
        int[] votes = e["votes"]!.AsArray().Select(v => (int)v!).ToArray();
        int[] got = e["got"]!.AsArray().Select(v => (int)v!).ToArray();
        JsonArray rolls = e["rolls"]!.AsArray();
        bool blitzFirst = e["blitz"] != null && e["round"] == null;
        if (relics.Count is < 1 or > 12 || got.Length != relics.Count || votes.Length != seats || seats is < 2 or > 6) return "sizes";
        if (votes.Any(v => v < -1 || v >= relics.Count) || got.Any(g => g < -1 || g >= seats)) return "ranges";
        List<int> holders = got.Where(g => g >= 0).ToList();
        if (holders.Distinct().Count() != holders.Count) return "one seat, two places";
        for (int s = 0; s < seats; s++)
            if (votes[s] < 0 && got.Contains(s)) return "a skipper got one";
        for (int place = 0; place < relics.Count; place++)
        {
            int[] voters = Enumerable.Range(0, seats).Where(s => votes[s] == place).ToArray();
            List<JsonNode?> here = rolls.Where(r => (int)r!["relic"]! == place).ToList();
            if (relics[place] == null && !(blitzFirst && voters.Length == 0 && got[place] == -1)) return "a null place";
            if (here.Count != (voters.Length >= 2 ? 1 : 0)) return "roll count";
            if (voters.Length == 1 && got[place] != voters[0]) return "one vote";
            if (voters.Length > 0 && got[place] < 0) return "voted for but given to nobody";
            if (voters.Length < 2) continue;
            int[] who = here[0]!["who"]!.AsArray().Select(v => (int)v!).ToArray();
            if (!who.OrderBy(x => x).SequenceEqual(voters)) return "who";
            string[] rounds = here[0]!["rounds"]!.AsArray().Select(v => (string)v!).ToArray();
            if (rounds.Length is < 1 or > 60) return "rounds";
            bool[] outed = new bool[who.Length];
            foreach (string round in rounds)
            {
                if (outed.Count(o => !o) <= 1) return "a round after the end";
                if (round.Length != who.Length) return "round width";
                for (int i = 0; i < who.Length; i++)
                    if (outed[i] ? round[i] != '-' : !"RPS".Contains(round[i])) return "a throw";
                char[] thrown = round.Where(c => c != '-').Distinct().ToArray();
                if (thrown.Length != 2) continue;
                // S beats P, P beats R, R beats S
                char loser = thrown.Contains('S') && thrown.Contains('P') ? 'P' : thrown.Contains('P') && thrown.Contains('R') ? 'R' : 'S';
                for (int i = 0; i < who.Length; i++) outed[i] |= round[i] == loser;
            }
            if (outed.Count(o => !o) != 1 || who[Array.IndexOf(outed, false)] != got[place]) return "winner";
        }
        return null;
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }
        static string Json(JsonNode? n) => n?.ToJsonString() ?? "null";

        // The game's own award, every way the players can vote.
        foreach (int players in new[] { 2, 3, 4 })
        foreach (int mode in new[] { 0, 1, 2 })   // not Blitz, Blitz's first award, Blitz's second
        {
            bool blitz = mode > 0;
            int relics = mode == 1 ? players * 2 : players;
            string? bad = null, sample = null;
            int awards = 0, fights = 0, longest = 0;
            int ways = (int)Math.Pow(relics + 1, players);
            for (int n = 0; n < ways && bad == null; n++)
            {
                int?[] votes = new int?[players];
                for (int s = 0, rest = n; s < players; s++, rest /= relics + 1)
                    votes[s] = rest % (relics + 1) == relics ? null : rest % (relics + 1);
                var (results, seats) = Award(players, relics, votes, (uint)(n * 31 + players + mode), blitz, mode == 2 ? 1 : 0);
                if (results.Count == 0) continue;
                ChestLog.Reset();
                ChestLog.Add(ChestEntry.Make(9, blitz, mode != 1, results, votes, seats));
                JsonObject entry = (JsonObject)ChestLog.Take()![0]!;
                awards++;
                fights += entry["rolls"]!.AsArray().Count;
                foreach (JsonNode? roll in entry["rolls"]!.AsArray()) longest = Math.Max(longest, roll!["rounds"]!.AsArray().Count);
                sample ??= entry["rolls"]!.AsArray().Count > 0 && players == 3 && mode == 0 && entry["rolls"]![0]!["rounds"]!.AsArray().Count > 1 ? Json(entry) : null;
                if (Broken(entry, players) is { } why) bad = $"{why}: {Json(entry)}";
                // Every relic the game gave is under the seat the game gave it to.
                foreach (RelicPickingResult r in results)
                    if (bad == null && ((string?)entry["relics"]![r.relicIndex] != r.relic.Id.Entry || (int)entry["got"]![r.relicIndex]! != (r.player == null ? -1 : seats.IndexOf(r.player))))
                        bad = $"not the game's result: {Json(entry)}";
            }
            string name = mode == 0 ? "" : mode == 1 ? ", Blitz first award" : ", Blitz second award";
            Check($"game award, {players} players{name}: {awards} awards, {fights} rolls (longest {longest} rounds) hold the rules{(bad == null ? "" : ": " + bad)}", bad == null && fights > 0);
            if (sample != null) Console.WriteLine($"     example: {sample}");
        }

        ChestAward fixedAward = new(9, 0, false, ["ANCHOR", "LANTERN"], [0, 0], [1, 0], [new ChestRoll(0, [0, 1], ["SS", "RP"])]);
        const string wanted = """{"floor":9,"relics":["ANCHOR","LANTERN"],"votes":[0,0],"got":[1,0],"rolls":[{"relic":0,"who":[0,1],"rounds":["SS","RP"]}]}""";
        ChestLog.Reset();
        Check("empty: nothing to send", ChestLog.Take() == null && ChestLog.Snapshot() == null && ChestLog.ForUpload(new JsonArray()) == null);
        ChestLog.Add(fixedAward);
        Check("exact JSON", Json(ChestLog.Take()) == $"[{wanted}]");
        ChestLog.Reset();
        ChestLog.Add(fixedAward with { Round = 1, Blitz = true, Relics = ["ANCHOR", null], Votes = [0, -1], Got = [0, -1], Rolls = [] });
        Check("exact JSON: Blitz's second award, a null place, a skip, no roll",
            Json(ChestLog.Take()) == """[{"floor":9,"round":1,"blitz":true,"relics":["ANCHOR",null],"votes":[0,-1],"got":[0,-1],"rolls":[]}]""");
        ChestLog.Add(fixedAward with { Blitz = true });
        Check("Blitz: two rounds on one floor both stay", ChestLog.Take()!.Count == 2);

        ChestLog.Reset();
        ChestLog.Add(fixedAward);
        ChestLog.Add(fixedAward with { Got = [0, 1] });
        Check("the same floor again replaces", ChestLog.Take()!.Count == 1 && Json(ChestLog.Take()![0]!["got"]) == "[0,1]");
        JsonArray saved = ChestLog.Snapshot()!;
        ChestLog.Reset();
        ChestLog.Restore(saved);
        Check("restore: the entries come back as saved", Json(ChestLog.Take()) == Json(saved));
        ChestLog.Add(fixedAward);
        Check("restore: the replayed chest replaces the saved one", ChestLog.Take()!.Count == 1 && Json(ChestLog.Take()) == $"[{wanted}]");
        for (int f = 0; f < 60; f++) ChestLog.Add(fixedAward with { Floor = 100 + f });
        Check("cap: at most 40", ChestLog.Take()!.Count == 40);

        // The help log's "taken" becomes the final vote.
        HelpLog.Reset();
        HelpLog.Room("treasure", 9, ["ANCHOR", "LANTERN"], null, null, asked: false);
        HelpLog.RoomTaken("treasure", 9, "ANCHOR");
        string Taken() => (string?)HelpLog.Snapshot()![0]!["taken"] ?? "null";
        Check("final vote: a changed vote overwrites taken", HelpLog.RoomFinal("treasure", 9, "LANTERN") && Taken() == "LANTERN");
        Check("final vote: skipped", HelpLog.RoomFinal("treasure", 9, "SKIP") && Taken() == "SKIP");
        Check("final vote: no entry on the floor, or one that did not offer it, is a no-op",
            !HelpLog.RoomFinal("treasure", 10, "ANCHOR") && !HelpLog.RoomFinal("treasure", 9, "VAJRA") && Taken() == "SKIP" && HelpLog.Snapshot()!.Count == 1);
        HelpLog.Reset();
        Check("final vote: an empty log stays empty", !HelpLog.RoomFinal("treasure", 9, "SKIP") && HelpLog.Snapshot() == null);

        // Through the checkpoint file and the uploader.
        ChestLog.Reset();
        ChestLog.Add(fixedAward);
        string dir = Directory.CreateTempSubdirectory("smst-chests").FullName;
        try
        {
            string file = Path.Combine(dir, "1700000000.json");
            CheckpointFile.Write(file, new JsonObject { ["chests"] = ChestLog.Snapshot() }.ToJsonString(), "", whole: false);
            Check("checkpoint: chests are read back", Json(CheckpointFile.Read(file).Chests) == $"[{wanted}]");
            CheckpointFile.Write(file, "{\"maps\":null}", "", whole: false);
            Check("checkpoint: an older one has none", CheckpointFile.Read(file).Chests == null);

            string Sent(string name, JsonArray? chests, bool pass)
            {
                string queue = Path.Combine(dir, name);
                Uploader uploader = new(new Uri("https://example.invalid/mod"), queue, () => throw new InvalidOperationException("no network"), _ => { }, "0.0.0");
                const string run = """{"start_time":1700000000,"win":true}""";
                if (pass) uploader.Enqueue(run, mods: [], chests: chests);
                else uploader.Enqueue(run, mods: []);
                return File.ReadAllText(Directory.GetFiles(queue, "*.json").Single());
            }
            string without = Sent("without", null, false);
            Check("upload: chests are in the mod's note", Json(JsonNode.Parse(Sent("with", ChestLog.Take(), true))!["slay_my_stats_mod"]!["chests"]) == $"[{wanted}]");
            Check("upload: with no chests it is byte for byte what it was",
                !without.Contains("chests") && Sent("null", null, true) == without && Sent("none", new JsonArray(), true) == without);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
            ChestLog.Reset();
        }

        Console.WriteLine(ok ? "chests: all ok" : "chests: FAILED");
        return ok ? 0 : 1;
    }
}
