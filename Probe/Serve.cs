using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// A long-running mode for another program to ask, screen by screen, what the mod would show on a card reward screen. One JSON
/// request per line on stdin, one JSON answer per line on stdout (flushed each), exit on end of input; logs go to stderr. Nothing
/// is kept between requests: every request builds its own run record and judges it from scratch. The judging is the replay's
/// (<see cref="Replay.ReadFights"/>, <see cref="Advice.Run"/>, <see cref="Replay.Marks"/> and so <see cref="PickMarks.Compose"/>,
/// the call CardAdvicePatch makes), so the two cannot drift.
/// </summary>
public static class Serve
{
    private sealed class Bad(string message) : Exception(message);

    private static readonly string[] Screens = ["fight_reward", "event_reward"];

    public static int Run(string solvesFile, string synergyFile, string cardDataFile, string packFile, string picksFile)
    {
        // Anything that writes to stdout by accident goes to stderr; the answers use the real stream.
        TextWriter answers = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };
        Console.SetOut(Console.Error);

        PickModel? model = PickStore.Read(File.ReadAllBytes(picksFile));
        SolveLists? lists = Advice.LoadLists(solvesFile);
        JsonObject table = JsonNode.Parse(File.ReadAllText(synergyFile))!.AsObject();
        JsonObject cardData = JsonNode.Parse(File.ReadAllText(cardDataFile))!.AsObject();
        using GZipStream zip = new(File.OpenRead(packFile), CompressionMode.Decompress);
        RulerData? demand = JsonSerializer.Deserialize<PackData>(zip)?.Ruler;
        if (model == null || lists == null || demand == null)
        {
            Console.Error.WriteLine("serve: the pick model, the solves file or the pack's ruler did not load");
            return 1;
        }
        CardCatalog catalog = new(cardData);
        if (catalog.FromSource == 0)
            Console.Error.WriteLine("serve: note: no decompiled card classes found (set SMST_CARD_SOURCE); GainsBlock and targets are approximated");
        Console.Error.WriteLine("serve: ready");

        string? line;
        while ((line = Console.In.ReadLine()) != null)
        {
            if (line.Trim().Length == 0) continue;
            answers.WriteLine(Answer(line, lists, table, cardData, catalog, demand, model).ToJsonString());
        }
        return 0;
    }

    /// <summary>One request line to one answer; any failure is an ok:false answer with the reason, never a "none".</summary>
    internal static JsonObject Answer(string line, SolveLists lists, JsonObject table, JsonObject cardData, CardCatalog catalog,
        RulerData demand, PickModel model)
    {
        JsonNode? id = null;
        try
        {
            JsonObject req = JsonNode.Parse(line) as JsonObject ?? throw new Bad("the request is not a JSON object");
            id = req["id"]?.DeepClone();
            JsonObject answer = Judge(req, lists, table, cardData, catalog, demand, model);
            answer["id"] = id;
            return Reorder(answer);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"serve: request failed: {e.GetType().Name}: {e.Message}");
            return Reorder(new JsonObject { ["id"] = id, ["ok"] = false, ["error"] = e is Bad or JsonException ? e.Message : $"{e.GetType().Name}: {e.Message}" });
        }
    }

    private static JsonObject Reorder(JsonObject a)
    {
        JsonObject o = new() { ["id"] = a["id"]?.DeepClone() };
        foreach (var (k, v) in a) if (k != "id") o[k] = v?.DeepClone();
        return o;
    }

    private static T Need<T>(JsonObject o, string key, Func<JsonNode, T> read)
    {
        if (o[key] is not { } node) throw new Bad($"missing \"{key}\"");
        try { return read(node); }
        catch (Exception e) when (e is not Bad) { throw new Bad($"\"{key}\" is the wrong shape"); }
    }

    private static Held CardOf(JsonNode? n, JsonObject cardData, string where)
    {
        if (n is not JsonArray { Count: >= 1 } a || a[0] is not JsonValue idv || !idv.TryGetValue(out string? cid))
            throw new Bad($"{where}: a card is [id, level]");
        int level = a.Count > 1 ? (int)a[1]! : 0;
        if (!cardData.ContainsKey(cid)) throw new Bad($"{where}: unknown card id {cid}");
        if (level < 0 || level > 9) throw new Bad($"{where}: bad level {level} for {cid}");
        return new Held(cid, level);
    }

    private static JsonObject Judge(JsonObject req, SolveLists lists, JsonObject table, JsonObject cardData, CardCatalog catalog,
        RulerData demand, PickModel model)
    {
        string character = Need(req, "character", n => (string)n!).Split('.')[^1].ToUpperInvariant();
        int ascension = Need(req, "ascension", n => (int)n!), act = Need(req, "act", n => (int)n!), floor = Need(req, "floor", n => (int)n!);
        string screen = req["screen"] is { } sn ? (string)sn! : "fight_reward";
        if (!Screens.Contains(screen)) throw new Bad($"screen \"{screen}\" is not served (fight_reward or event_reward)");
        if (act is < 1 or > 4) throw new Bad($"act {act} out of range");
        if (ascension is < 0 or > 20) throw new Bad($"ascension {ascension} out of range");
        if (floor < 1) throw new Bad($"floor {floor} out of range");

        List<Held> deck = Need(req, "deck", n => n.AsArray()).Select((c, i) => CardOf(c, cardData, $"deck[{i}]")).ToList();
        List<Held> offered = Need(req, "offered", n => n.AsArray()).Select((c, i) => CardOf(c, cardData, $"offered[{i}]")).ToList();
        if (offered.Count == 0) throw new Bad("offered is empty");

        // Relics: an id, or [id, floor it was added at] (the floor only matters for Fur Coat, which makes 1-turn fights unreadable).
        List<(string Id, int Floor)> relics = [];
        foreach (JsonNode? r in req["relics"] as JsonArray ?? [])
        {
            (string rid, int rf) = r is JsonArray ra ? ((string)ra[0]!, ra.Count > 1 ? (int)ra[1]! : 0) : ((string)r!, 0);
            if (!rid.StartsWith("RELIC.")) throw new Bad($"relics: unknown relic id {rid}");
            relics.Add((rid, rf));
        }

        RunRecord sofar = new()
        {
            InProgress = true,
            GameMode = "standard",
            Ascension = ascension,
            Players = [new RunPlayer { Relics = relics.Select(r => new RunRelic { Id = r.Id, Floor = r.Floor }).ToList() }],
            Acts = ActsOf(req["fights"] as JsonArray ?? []),
        };
        Replay.FightReading read = Replay.ReadFights(sofar, demand, act);
        bool encounterFought = read.Fights.Any(f => f.Encounter == PickReasons.AllEnemyUntilEncounter);

        List<SynergyItem> have = deck.Select(c => Replay.Item(c)).Concat(relics
            .Select(r => new SynergyItem(r.Id, r.Id[(r.Id.IndexOf('.') + 1)..], Relic: true))).ToList();
        RunFacts runFacts = Advice.Run(lists, table, catalog, character, have, act, ascension, floor, read.Recent, read.ActDamage, encounterFought);
        List<CardFacts> offeredFacts = offered.Select(c => catalog.Facts(Replay.Item(c), 1)).ToList();
        List<CardReasons> raw = Advice.Judge(lists, table, catalog, character, have, offered.Select(c => (Replay.Item(c), 1)).ToList(),
            act, ascension, floor, read.Recent, read.ActDamage, encounterFought);

        // How far through the act's map rows the floor is (LateBar.Stage): needs the act's first floor and its length; without them an
        // Act 2 reading is stage 0 and Act 3 is stage 2.
        bool fightReward = screen == "fight_reward";
        bool stageKnown = req["actStartFloor"] != null && req["actLength"] != null;
        int stage = !fightReward ? 0 : LateBar.Stage(act, stageKnown ? floor - 1 - (int)req["actStartFloor"]! : 0, stageKnown ? (int)req["actLength"]! : 0);

        var (barredWhy, barred, judged, composed) = Replay.Marks(model, fightReward, character, ascension, act, floor, deck, offered, raw,
            true, runFacts, offeredFacts, catalog, stage);
        Marked marked = composed!;
        string? recentWhy = read.Recent != null ? null : Cover.WhyNoRecent(sofar, read.Fights, demand);
        JsonObject inputs = Replay.InputsJson(read, recentWhy, Replay.ActWhy(read), encounterFought, runFacts);
        inputs["stage"] = stage;
        inputs["stageKnown"] = stageKnown;

        // What the card screen shows: the suggestion (PickMarks.Compose) and each card's outline (PickMarks.OutlineName, as Shown does).
        Suggestion? s = marked.Suggestion;
        string?[] outlines = Enumerable.Range(0, offered.Count).Select(i => PickMarks.OutlineName(
            PickReasons.NeverSuggested.Contains(offered[i].Id), PickReasons.LateAllEnemy(marked.Cards[i]), marked.Cards[i].State, s, i, true,
            PickMarks.RedOnNoBarRewards)).ToArray();
        JsonArray cards = [], sure = [], bars = [];
        string show;
        JsonObject? skip = null;
        if (s is { Card: >= 0 })
        {
            show = "card";
            cards.Add(s.Card); sure.Add(s.Bars >= 3); bars.Add(s.Bars);
        }
        else if (s != null)
        {
            show = "skip";
            skip = new JsonObject { ["bars"] = s.Bars, ["sure"] = s.Bars >= 3, ["glows"] = PickMarks.SkipGlows(s) };
        }
        else if (marked.Cards.Any(c => c.Green))
        {
            // No suggestion: the tip lists the cards the rules favour, but a pick-one screen outlines none.
            show = "rules";
            for (int i = 0; i < marked.Cards.Count; i++)
                if (marked.Cards[i].Green) { cards.Add(i); sure.Add(false); bars.Add(0); }
        }
        else show = "none";

        JsonObject answer = new()
        {
            ["ok"] = true, ["show"] = show, ["cards"] = cards, ["sure"] = sure, ["bars"] = bars,
            ["skip"] = skip,
            ["glows"] = new JsonArray(Enumerable.Range(0, offered.Count).Select(i => (JsonNode)(outlines[i] == "green")).ToArray()),
            ["outlines"] = new JsonArray(outlines.Select(o => (JsonNode?)o).ToArray()),
            ["states"] = new JsonArray(marked.Cards.Select(c => (JsonNode)c.State.ToString()).ToArray()),
            ["rulesStates"] = new JsonArray(judged.Select(c => (JsonNode)c.State.ToString()).ToArray()),
            ["rulesSolves"] = new JsonArray(judged.Select(c => (JsonNode)new JsonArray(c.Solves.Select(x => (JsonNode)x).ToArray())).ToArray()),
            ["barred"] = new JsonArray(barred.Order().Select(i => (JsonNode)i).ToArray()),
            ["composedSkip"] = marked.Skip,
            ["suggestion"] = s == null ? null : new JsonObject
            {
                ["card"] = s.Card, ["bars"] = s.Bars, ["confidence"] = s.Confidence, ["rule"] = s.Rule, ["path"] = SourcePath(s),
                ["fallback"] = s.Fallback, ["fallbackFrom"] = s.FallbackFrom,
            },
            ["rulesLed"] = s?.RulesLed ?? false,
            ["ruleReason"] = RuleReason(s, judged),
            ["take"] = s == null ? null : new JsonArray(s.Take.Select(t => (JsonNode)t).ToArray()),
            ["skipChance"] = s?.Skip,
            ["inputs"] = inputs,
        };
        return answer;
    }

    /// <summary>The real source of the suggestion: the compose path (owner rule, barred fallback), else the rules' green card that led
    /// ("rules-green"), the deck-size Skip, the rising bar, or the model.</summary>
    private static string SourcePath(Suggestion s) =>
        s.Fallback != null ? "fallback-" + s.Fallback : s.Path == PickMarks.PathOwnerRule ? s.Path : s.RulesLed ? (s.Path == PickMarks.PathBarredFallback ? "barred-fallback+rules-green" : "rules-green") : s.Path != PickMarks.PathModel ? s.Path
        : s.Rule == PickMarks.SizeSkipRule ? "size-skip" : s.Rule == PickMarks.LateBarRule ? "late-bar" : PickMarks.PathModel;

    /// <summary>What decided the screen, null with no suggestion: for a rules-led card "&lt;branch&gt;:&lt;state of the card&gt;"
    /// (branch from <see cref="Suggestion.LedBy"/>, state from the rules' own row), for the other rules "size-skip" or "late-bar", a
    /// barred fallback "barred-fallback", else "model".</summary>
    private static string? RuleReason(Suggestion? s, IReadOnlyList<CardReasons> judged)
    {
        if (s == null) return null;
        if (s.RulesLed && s.Card >= 0)
            return $"{s.LedBy}:{judged[s.Card].State}" + (s.LedBy == PickMarks.OwnerRule ? $":{judged[s.Card].RelicPair}" : "");
        return s.Path == PickMarks.PathBarredFallback ? PickMarks.PathBarredFallback
            : s.Rule is PickMarks.SizeSkipRule or PickMarks.LateBarRule ? s.Rule : "model";
    }

    /// <summary>The run's map points as the fights so far make them: an act per act number, a point per fight (or per floor, when the
    /// fights say which), stats with the damage taken. Fur Coat's floor test is the only reader of floors.</summary>
    private static List<List<RunPoint>> ActsOf(JsonArray fights)
    {
        List<List<RunPoint>> acts = [];
        int floor = 0, lastFloor = -1;
        RunPoint? last = null;
        foreach (JsonNode? f in fights)
        {
            if (f is not JsonObject fo) throw new Bad("fights: each fight is an object");
            string encounter = Need(fo, "encounter", n => (string)n!);
            int fact = Need(fo, "act", n => (int)n!), turns = Need(fo, "turns", n => (int)n!);
            double taken = Need(fo, "damageTaken", n => (double)n!);
            if (fact is < 1 or > 4) throw new Bad($"fights: act {fact} out of range");
            if (turns < 0) throw new Bad("fights: turns below 0");
            int at = fo["floor"] is { } fl ? (int)fl : 0;
            RunRoom room = new() { ModelId = encounter, MonsterIds = ["MONSTER.X"], Turns = turns };
            while (acts.Count < fact) acts.Add([]);
            if (at > 0 && at == lastFloor && last != null)
            {
                last.Rooms!.Add(room);
                continue;
            }
            // A floor given puts empty points ahead of it, so the floor counter reads as the game's.
            if (at > floor + 1) for (; floor + 1 < at; floor++) acts[fact - 1].Add(new RunPoint { Type = "unknown" });
            last = new RunPoint
            {
                Type = fo["kind"] is { } k ? (string)k! : "monster",
                Rooms = [room],
                Stats = [new PointStats { DamageTaken = (int)Math.Round(taken), HpHealed = 0 }],
            };
            acts[fact - 1].Add(last);
            floor++;
            lastFloor = at > 0 ? at : -1;
        }
        return acts;
    }
}
