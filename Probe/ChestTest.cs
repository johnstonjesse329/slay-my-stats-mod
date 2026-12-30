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

    /// <summary>A server on this computer that allows <paramref name="maxBytes"/> per upload; returns what the uploader stored there
    /// (null when it stored nothing) and what it logged.</summary>
    internal static (string? Stored, string Log) Upload(string queue, string run, JsonArray? chests, long maxBytes, JsonArray? shops = null)
    {
        using var free = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        free.Start();
        string address = $"http://127.0.0.1:{((System.Net.IPEndPoint)free.LocalEndpoint).Port}/";
        free.Stop();
        using System.Net.HttpListener server = new();
        server.Prefixes.Add(address);
        server.Start();

        byte[]? form = null;
        Task serving = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                System.Net.HttpListenerContext call = await server.GetContextAsync();
                using MemoryStream body = new();
                await call.Request.InputStream.CopyToAsync(body);
                if (call.Request.Url!.AbsolutePath == "/up") form = body.ToArray();
                else
                {
                    byte[] answer = System.Text.Encoding.UTF8.GetBytes($$"""{"url":"/up","fields":{},"uploadId":"test","maxBytes":{{maxBytes}}}""");
                    await call.Response.OutputStream.WriteAsync(answer);
                }
                call.Response.Close();
            }
        });

        List<string> log = [];
        Uploader uploader = new(new Uri(address + "mod"), queue,
            () => Task.FromResult(new Uploader.Ticket("1", "00", () => { })), log.Add, "0.0.0");
        uploader.Enqueue(run, mods: [], chests: chests, shops: shops);
        uploader.DrainAsync().GetAwaiter().GetResult();
        server.Stop();
        if (form == null) return (null, string.Join('\n', log));

        // The gzip file sits between the part's headers and the closing boundary.
        int start = 0;
        while (!(form[start] == 0x1f && form[start + 1] == 0x8b)) start++;
        using var gzip = new System.IO.Compression.GZipStream(new MemoryStream(form, start, form.Length - start), System.IO.Compression.CompressionMode.Decompress);
        using StreamReader reader = new(gzip);
        return (reader.ReadToEnd(), string.Join('\n', log));
    }

    internal static int Gzipped(string text)
    {
        using MemoryStream buffer = new();
        using (var gzip = new System.IO.Compression.GZipStream(buffer, System.IO.Compression.CompressionLevel.Optimal))
            gzip.Write(System.Text.Encoding.UTF8.GetBytes(text));
        return buffer.ToArray().Length;
    }

    public static int SelfTest(string? entriesFile = null)
    {
        using StreamWriter? entries = entriesFile == null ? null : new StreamWriter(entriesFile) { NewLine = "\n" };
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
                entries?.WriteLine(new JsonObject { ["seats"] = players, ["chest"] = entry.DeepClone() }.ToJsonString());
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

        // Quit and continue: the chest is awarded again, and the redo may have nothing to record.
        void Record(int?[] votes, bool blitz, int round)
        {
            var (results, seats) = Award(2, blitz ? 4 : 2, votes, 7, blitz, round);
            ChestEntry.Record(9, blitz, !blitz || round == 1, results, votes, seats);
        }
        ChestLog.Reset();
        ChestLog.Add(fixedAward with { Floor = 4 });
        Record([0, 0], blitz: true, round: 0);
        bool rolled = ChestLog.Take()![1]!["rolls"]!.AsArray().Count == 1;
        Record([0, 1], blitz: true, round: 1);
        Check("redo: Blitz's second award leaves the first", rolled && ChestLog.Take()!.Count == 3);
        var (none, two) = Award(2, 4, [null, null], 7, blitz: true, round: 0);
        Check("redo: Blitz's first award, everybody skips, no results: both rounds of the floor go",
            none.Count == 0 && ChestEntry.Record(9, true, false, none, [], two) && ChestLog.Take()!.Count == 1 && (int)ChestLog.Take()![0]!["floor"]! == 4);
        Check("redo: an empty award with nothing to drop changes nothing", !ChestEntry.Record(9, true, false, none, [], two));
        Record([0, 1], blitz: true, round: 1);
        Check("redo: an empty second award drops only its own round",
            ChestEntry.Record(9, true, true, none, [], two) && ChestLog.Take()!.Count == 1);
        ChestLog.Reset();
        Record([0, 0], blitz: false, round: 0);
        Record([null, null], blitz: false, round: 0);
        Check("redo: not Blitz, everybody skips: the roll is replaced",
            ChestLog.Take()!.Count == 1 && ChestLog.Take()![0]!["rolls"]!.AsArray().Count == 0 && Json(ChestLog.Take()![0]!["votes"]) == "[-1,-1]");
        ChestLog.Reset();
        ChestLog.Add(fixedAward);
        Check("drop: only that floor and round", !ChestLog.Drop(9, 1) && !ChestLog.Drop(8, 0) && ChestLog.Drop(9, 0) && ChestLog.Take() == null);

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

            // A run over the size limit is tried again without the chest log before it is dropped.
            const string big = """{"start_time":1700000000,"win":true}""";
            JsonArray many = new(Enumerable.Range(0, 40).Select(f => (JsonNode?)new JsonObject { ["floor"] = f, ["x"] = Guid.NewGuid().ToString("N") }).ToArray());
            var bare = Upload(Path.Combine(dir, "fits-bare"), big, null, 1_000_000);
            var whole = Upload(Path.Combine(dir, "fits"), big, many, 1_000_000);
            Check("size: under the limit the chests are sent", whole.Stored!.Contains("\"chests\"") && !whole.Log.Contains("Sending it without"));
            var cut = Upload(Path.Combine(dir, "cut"), big, many, Gzipped(bare.Stored!));
            Check("size: over it with chests, sent without, the run as it was before",
                cut.Stored == bare.Stored && cut.Log.Split("Sending it without").Length == 2 && !cut.Log.Contains("Dropping"));
            var dropped = Upload(Path.Combine(dir, "dropped"), big, many, 10);
            Check("size: over it even without, dropped", dropped.Stored == null && dropped.Log.Contains("Dropping it"));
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
