using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the help log (<see cref="HelpLog"/>) on made-up asks. Needs no game or Steam.</summary>
public static class HelpTest
{
    private static HelpOption O(string id, int up = 0, string? mark = null) => new(id, up, mark);

    private static Func<string, int> Deck(Dictionary<string, int> counts) => id => counts.GetValueOrDefault(id);

    private static string Json(JsonNode? n) => n?.ToJsonString() ?? "null";

    private static JsonNode? CleanProbe()
    {
        HelpLog.Reset();
        HelpLog.Card("grid", 1, [O("CARD.A")], false, _ => 0, null, 1, asked: false, error: "a b/c");
        return HelpLog.Take()?[0];
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        // Every entry says which advice file the suggestions came from.
        Rules.Use(null);
        string rules = Rules.Rules;
        Check("build: every entry carries the advice fingerprint, as a short safe string", AdviceIdentity.Build.Length == 12 && AdviceIdentity.Build.All(Uri.IsHexDigit));
        Check("rules: the built-in file reads built-in.<rev>", rules == $"built-in.{Rules.Builtin.Rev}" && rules.StartsWith("built-in."));

        Dictionary<string, int> deck = new() { ["CARD.A"] = 1 };

        HelpLog.Reset();
        Check("empty: nothing to send", HelpLog.Take() == null && HelpLog.Snapshot() == null);

        // Shape: plain string, or an object with upgrade (only when > 0) and mark (only when marked).
        Check("card: first ask is added",
            HelpLog.Card("card", 12, [O("CARD.A"), O("CARD.B", 1, "green"), O("CARD.C", 0, "yellow")], true, Deck(deck)));
        JsonArray? sent = HelpLog.Take();
        string first = Json(sent);
        Check("card: option shape and skip flag",
            first == """[{"kind":"card","floor":12,"options":["CARD.A",{"id":"CARD.B","upgrade":1,"mark":"green"},{"id":"CARD.C","mark":"yellow"}],"rules":"RULES","build":"BUILD","commit":"COMMIT","party":1,"asked":true,"skip":true}]""".Replace("RULES", rules).Replace("BUILD", AdviceIdentity.Build).Replace("COMMIT", BuildCommit.Value));
        Check("card: _had is kept in the checkpoint form and stripped from the upload",
            Json(HelpLog.Snapshot()).Contains("_had") && !first.Contains("_had"));

        // Party size: recorded as given, one by default; no suggestion changes with it.
        HelpLog.Reset();
        HelpLog.Card("shop", 7, [O("CARD.A")], false, Deck(deck), null, 3);
        Check("party: the party size is in the entry", Json(HelpLog.Take()?[0]).Contains("\"party\":3"));
        HelpLog.Reset();
        HelpLog.Card("card", 12, [O("CARD.A"), O("CARD.B", 1, "green"), O("CARD.C", 0, "yellow")], true, Deck(deck));

        // Dedupe.
        Check("card: same options on the same floor add nothing",
            !HelpLog.Card("card", 12, [O("CARD.A"), O("CARD.B", 1, "green"), O("CARD.C", 0, "yellow")], true, Deck(deck)));
        Check("card: same ids with another kind are a new entry",
            HelpLog.Card("grid", 12, [O("CARD.A"), O("CARD.B"), O("CARD.C")], true, Deck(deck)));
        Check("card: skip is kept for kind card only", Json(HelpLog.Take()?[1]).Contains("skip") == false);
        // A reward that gained nothing is not called skipped while the player is still on the floor.
        Check("resolve: a reward with nothing gained waits for the move",
            !Json(HelpLog.Take()?[0]).Contains("taken") && Json(HelpLog.Snapshot()?[0]).Contains("_had"));

        // A reroll (different options) is a new entry; the deck gained B in the meantime.
        deck["CARD.B"] = 1;
        Check("card: different options are a new entry", HelpLog.Card("card", 12, [O("CARD.D"), O("CARD.E")], false, Deck(deck)));
        Check("resolve: the grid entry took B and its _had is gone",
            Json(HelpLog.Take()?[1]).Contains("\"taken\":[\"CARD.B\"]") && !Json(HelpLog.Snapshot()?[1]).Contains("_had"));
        Check("card: no skip key when skipping was not the suggestion", !Json(HelpLog.Take()?[2]).Contains("skip"));
        Check("resolve: an entry not yet worked out is sent without taken",
            !Json(HelpLog.Take()?[2]).Contains("taken") && !Json(HelpLog.Take()?[2]).Contains("_had"));

        // Moving on: the last reward asked about on a floor is SKIP when nothing was gained; one before it
        // (rerolled away) gets no taken. Opening the map alone settles nothing.
        HelpLog.Reset();
        HelpLog.Card("card", 5, [O("CARD.X"), O("CARD.Y")], false, Deck(deck));
        HelpLog.Map(5, 0, [(1, 1)], null, null, []);
        Check("resolve: opening the map does not settle a reward", !Json(HelpLog.Take()?[0]).Contains("taken"));
        HelpLog.Card("card", 5, [O("CARD.Z"), O("CARD.W")], false, Deck(deck));
        HelpLog.Resolve(Deck(deck), moved: true);
        Check("resolve: a rerolled reward has no taken and no _had",
            !Json(HelpLog.Take()?[0]).Contains("taken") && !Json(HelpLog.Snapshot()?[0]).Contains("_had"));
        Check("resolve: the last reward of the floor with nothing gained is SKIP",
            Json(HelpLog.Take()?[2]).Contains("\"taken\":[\"SKIP\"]") && !Json(HelpLog.Snapshot()?[2]).Contains("_had"));

        // Shop: [] when nothing was bought, the cards gained otherwise.
        HelpLog.Reset();
        HelpLog.Card("shop", 20, [O("CARD.A"), O("CARD.B")], true, Deck(deck));
        deck["CARD.A"] = 2;
        HelpLog.ShopBought(20, "CARD.A");
        Check("shop: asking again after a purchase is a new entry", HelpLog.Card("shop", 20, [O("CARD.B")], false, Deck(deck)));
        Check("shop: a card bought is taken, skip is never sent",
            Json(HelpLog.Take()?[0]) == """{"kind":"shop","floor":20,"options":["CARD.A","CARD.B"],"rules":"RULES","build":"BUILD","commit":"COMMIT","party":1,"asked":true,"asks":[0],"taken":["CARD.A"]}""".Replace("RULES", rules).Replace("BUILD", AdviceIdentity.Build).Replace("COMMIT", BuildCommit.Value));
        HelpLog.Resolve(Deck(deck));
        Check("shop: nothing bought is [], not SKIP", Json(HelpLog.Take()?[1]).Contains("\"taken\":[]"));

        // The elite checks: health, band and one row per reachable elite are recorded when given, and left out when not.
        HelpLog.Reset();
        HelpLog.Map(16, 1, [(1, 4)], null, null, [(6, 3, "yellow")], null, 45, 100, "risky",
            [(6, 3, true, false, "yellow"), (9, 1, false, true, "none")]);
        string checks = Json(HelpLog.Take());
        Check("map: health, band and the elite checks are noted",
            checks.Contains("\"warned\":[[6,3,\"yellow\"]],\"hp\":45,\"maxHp\":100,\"band\":\"risky\"," +
                            "\"eliteChecks\":[[6,3,true,false,\"yellow\"],[9,1,false,true,\"none\"]]"));
        Check("map: one check row per elite, outlined or not",
            (HelpLog.Take()?[0]?["eliteChecks"] as System.Text.Json.Nodes.JsonArray)?.Count == 2);
        HelpLog.Reset();
        HelpLog.Map(16, 1, [(1, 4)], null, null, []);
        Check("map: without them the keys are absent",
            !Json(HelpLog.Take()).Contains("eliteChecks") && !Json(HelpLog.Take()).Contains("\"hp\""));

        // A move to a point that is not one of the options (the act's opening point, visited before the first real
        // move) fills nothing; the real move after it does.
        HelpLog.Reset();
        HelpLog.Map(16, 1, [(1, 0), (1, 4), (1, 6), (1, 3)], null, null, []);
        Check("moved: the act's opening point is not an answer", !HelpLog.Moved(1, 0, 3) &&
            !Json(HelpLog.Take()?[0]).Contains("taken"));
        Check("moved: the real move after it is", HelpLog.Moved(1, 1, 4) &&
            Json(HelpLog.Take()?[0]).Contains("\"taken\":[1,4]"));
        HelpLog.Reset();
        HelpLog.Map(5, 0, [(5, 2), (5, 4)], null, null, []);
        Check("moved: a point that is no option fills nothing", !HelpLog.Moved(0, 7, 7) && HelpLog.Moved(0, 5, 4));

        // Map: once per floor and act.
        HelpLog.Reset();
        Check("map: first ask is added",
            HelpLog.Map(12, 0, [(5, 2), (5, 4)], (5, 4), (5, 2), [(7, 3, "red")]));
        Check("map: shape",
            Json(HelpLog.Take()) == """[{"kind":"map","floor":12,"act":0,"options":[[5,2],[5,4]],"rules":"RULES","build":"BUILD","commit":"COMMIT","elites":[5,4],"safe":[5,2],"warned":[[7,3,"red"]]}]""".Replace("RULES", rules).Replace("BUILD", AdviceIdentity.Build).Replace("COMMIT", BuildCommit.Value));
        Check("map: a second ask on the same floor and act adds nothing",
            !HelpLog.Map(12, 0, [(5, 2)], null, null, []));
        Check("map: the same floor in another act is new", HelpLog.Map(12, 1, [(1, 1)], null, null, []));
        HelpLog.Reset();
        HelpLog.Map(3, 0, [(5, 2)], null, null, [], (5, 2));
        Check("map: the first step to the shop is noted", Json(HelpLog.Take()).Contains("\"shop\":[5,2],\"warned\":[]"));
        HelpLog.Reset();
        HelpLog.Map(12, 0, [(5, 2)], null, null, []);
        HelpLog.Map(12, 1, [(1, 1)], null, null, []);
        Check("map: elites and safe are left out when there is no step",
            !Json(HelpLog.Take()?[1]).Contains("elites") && !Json(HelpLog.Take()?[1]).Contains("safe"));

        // Moved fills the latest map entry of that act only, once.
        Check("moved: another act fills nothing", !HelpLog.Moved(0, 5, 4));
        Check("moved: the latest map entry of this act is filled", HelpLog.Moved(1, 1, 1));
        Check("moved: it is filled once", !HelpLog.Moved(1, 2, 2));
        Check("moved: the older entry stays empty", !Json(HelpLog.Take()?[0]).Contains("taken") &&
                                                      Json(HelpLog.Take()?[1]).Contains("\"taken\":[1,1]"));

        // Checkpoint round trip.
        JsonArray? saved = HelpLog.Snapshot();
        HelpLog.Reset();
        HelpLog.Card("card", 3, [O("CARD.A")], false, Deck(deck));
        string withHad = Json(HelpLog.Snapshot());
        JsonArray? cardSaved = HelpLog.Snapshot();
        HelpLog.Reset();
        HelpLog.Restore(cardSaved);
        Check("restore: _had survives a save and a restore", Json(HelpLog.Snapshot()) == withHad);
        HelpLog.Restore(saved);
        Check("restore: entries add up", HelpLog.Take()?.Count == 3);
        deck["CARD.A"] = 5;
        HelpLog.Resolve(Deck(deck));
        Check("restore: a restored entry resolves", Json(HelpLog.Take()?[0]).Contains("\"taken\":[\"CARD.A\"]"));
        Check("upload: ForUpload strips a saved copy", !Json(HelpLog.ForUpload(cardSaved)).Contains("_had") &&
                                                       HelpLog.ForUpload(null) == null);

        // Rules: the file in use is named on the entry, and is no part of what makes two entries the same.
        HelpLog.Reset();
        Rules.Use(AdviceFile.Parse("""{"v":1,"rev":9}"""u8.ToArray(), "advice.0123456789.json"));
        HelpLog.Card("card", 7, [O("CARD.A")], false, Deck(deck));
        HelpLog.Map(7, 0, [(1, 1)], null, null, []);
        Rules.Use(null);
        Check("rules: a downloaded file is named by its file name",
            Json(HelpLog.Take()).Split("\"rules\":\"advice.0123456789.json\"").Length == 3);
        Check("rules: asking the same cards under other rules adds no duplicate",
            !HelpLog.Card("card", 7, [O("CARD.A")], false, Deck(deck)) && !HelpLog.Map(7, 0, [(1, 1)], null, null, []));
        // The suggestion's call.
        HelpLog.Reset();
        Suggestion call = new(-1, 2, 0.51234, [0.1, 0.20055], 0.51234, 1700000000, 0.15);
        HelpLog.Card("card", 8, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call);
        HelpLog.Card("shop", 8, [O("CARD.A")], false, Deck(deck), call);
        string wantCall = "\"call\":{\"model\":1700000000,\"pick\":-1,\"bars\":2,\"conf\":0.512,\"take\":[0.1,0.201],\"skip\":0.512,\"path\":\"model\",\"model_pick\":-1,\"model_bars\":2,\"barred\":[],\"margin\":0.15}";
        Check("call: a card entry records the suggestion; a shop entry does not; no 3-bar skip flag",
            Json(HelpLog.Take()?[0]).Contains(wantCall) && !Json(HelpLog.Take()?[1]).Contains("call") &&
            !Json(HelpLog.Take()?[0]).Contains("\"skip\":true"));
        HelpLog.Reset();
        HelpLog.Card("card", 8, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call with { Rule = PickMarks.SizeSkipRule });
        Check("call: a suggestion from the deck-size Skip records its rule", Json(HelpLog.Take()?[0]).Contains("\"barred\":[],\"margin\":0.15,\"rule\":\"size-skip\"}"));
        HelpLog.Reset();
        HelpLog.Card("card", 8, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call with { Card = 0, Bars = 1, Rule = PickMarks.LateBarRule });
        Check("call: a card the rising bar dropped to 1 bar records pick, bars and its rule",
            Json(HelpLog.Take()?[0]).Contains("\"pick\":0,\"bars\":1,") && Json(HelpLog.Take()?[0]).Contains("\"rule\":\"late-bar\"}"));
        HelpLog.Reset();
        HelpLog.Card("card", 8, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call);
        JsonArray? callSaved = HelpLog.Snapshot();
        HelpLog.Reset();
        HelpLog.Restore(callSaved);
        Check("call: kept through Snapshot, Restore and ForUpload", Json(HelpLog.Take()?[0]).Contains(wantCall) &&
            Json(HelpLog.ForUpload(callSaved)?[0]).Contains(wantCall));

        // What chose the suggestion: every call carries path, the model's own pick and bars, and the barred cards with a reason each. A call
        // missing any of them fails here (a Suggestion with the defaults still writes them: path model, the model's pick is the pick).
        string[] callKeys = ["path", "model_pick", "model_bars", "barred"];
        HelpLog.Reset();
        HelpLog.Card("card", 8, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call);
        HelpLog.Card("card", 9, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call with
        {
            Card = 1, Bars = 2, RulesLed = true, Rule = PickMarks.OwnerRule, Path = PickMarks.PathOwnerRule, ModelCard = -1, ModelBars = 2,
            Trigger = "relic-pair.RELIC.ICE_CREAM",
        });
        HelpLog.Card("card", 10, [O("CARD.A"), O("CARD.B")], false, Deck(deck), call with
        {
            Card = 1, Bars = 1, Path = PickMarks.PathBarredFallback, ModelCard = 0, ModelBars = 3, Trigger = "barred.copies",
            BarredWhy = [(0, "copies"), (2, "unfed")],
        });
        JsonArray? paths = HelpLog.Take();
        Check("call: every call has path, model_pick, model_bars and barred",
            paths != null && paths.All(e => callKeys.All(k => e?["call"]?[k] != null)));
        Check("call: the default is path model with the model's own pick and bars and nothing barred, no trigger",
            Json(paths?[0]?["call"]?["path"]) == "\"model\"" && (int?)paths?[0]?["call"]?["model_pick"] == -1 && Json(paths?[0]?["call"]?["barred"]) == "[]" &&
            paths?[0]?["call"]?["trigger"] == null);
        Check("call: an owner-rule call records its path, the rule, the model's pick (Skip, 2 bars) and the relic pairing that triggered it",
            Json(paths?[1]?["call"]).Contains("\"pick\":1,\"bars\":2,") && Json(paths?[1]?["call"]).Contains("\"path\":\"owner-rule\",\"model_pick\":-1,\"model_bars\":2,") &&
            Json(paths?[1]?["call"]).Contains("\"rule\":\"owner-rule\",\"trigger\":\"relic-pair.RELIC.ICE_CREAM\"}"));
        Check("call: a barred fallback records the model's barred pick and bars, each barred index with its reason, and what triggered it",
            Json(paths?[2]?["call"]).Contains("\"path\":\"barred-fallback\",\"model_pick\":0,\"model_bars\":3,\"barred\":[[0,\"copies\"],[2,\"unfed\"]]") &&
            Json(paths?[2]?["call"]).Contains("\"trigger\":\"barred.copies\"}"));
        Check("call: the new keys survive Snapshot, Restore and ForUpload",
            Json(HelpLog.ForUpload(HelpLog.Snapshot())?[2]?["call"]).Contains("\"barred\":[[0,\"copies\"],[2,\"unfed\"]]"));

        // Every screen is logged when it opens ("asked": false); a click flips it, and its call is checked against the stored one.
        HelpLog.Reset();
        Suggestion open = new(1, 3, 0.9, [0.1, 0.8], 0.1, 1700000000);
        Check("open: an unasked entry is added", HelpLog.Card("card", 4, [O("CARD.A"), O("CARD.B", 0, "green")], false, Deck(deck), open, 1, asked: false));
        string unasked = Json(HelpLog.Take()?[0]);
        Check("open: asked is false, with its marks and call", unasked.Contains("\"asked\":false") && unasked.Contains("\"mark\":\"green\"") && unasked.Contains("\"pick\":1,\"bars\":3,"));
        Check("open: opening the same screen again adds nothing", !HelpLog.Card("card", 4, [O("CARD.A"), O("CARD.B", 0, "green")], false, Deck(deck), open, 1, asked: false));
        List<string> alarms = [];
        Check("click: the same screen flips to asked and adds no second entry",
            HelpLog.Card("card", 4, [O("CARD.A"), O("CARD.B", 0, "green")], false, Deck(deck), open, 1, onDiffer: alarms.Add) && HelpLog.Take()?.Count == 1);
        string flipped = Json(HelpLog.Take()?[0]);
        Check("click: asked is true, no askedDiffers, no alarm", flipped.Contains("\"asked\":true") && !flipped.Contains("askedDiffers") && alarms.Count == 0);
        Check("click: a second click changes nothing", !HelpLog.Card("card", 4, [O("CARD.A"), O("CARD.B", 0, "green")], false, Deck(deck), open, 1, onDiffer: alarms.Add));

        HelpLog.Reset();
        HelpLog.Card("card", 4, [O("CARD.A"), O("CARD.B", 0, "green")], false, Deck(deck), open, 1, asked: false);
        HelpLog.Card("card", 4, [O("CARD.A", 0, "yellow"), O("CARD.B")], false, Deck(deck), open with { Card = 0, Bars = 2 }, 1, onDiffer: alarms.Add);
        JsonObject? differing = HelpLog.Take()?[0] as JsonObject;
        Check("differs: the stored marks and call stay", Json(differing?["options"]) == """["CARD.A",{"id":"CARD.B","mark":"green"}]""" &&
            (int?)differing?["call"]?["pick"] == 1 && (int?)differing?["call"]?["bars"] == 3);
        Check("differs: the click's marks, pick, bars and path are in askedDiffers",
            Json(differing?["askedDiffers"]) == """{"marks":["yellow",null],"pick":0,"bars":2,"path":"model"}""" && (bool?)differing?["asked"] == true);
        Check("differs: an error line was raised, once", alarms.Count == 1);

        HelpLog.Reset();
        Check("error: judging failed at open, the entry is still made", HelpLog.Card("shop", 9, [O("CARD.A"), O("CARD.B", 1)], false, Deck(deck), null, 1, asked: false, error: "NullReferenceException"));
        string failed = Json(HelpLog.Take()?[0]);
        Check("error: options, asked false and the error, no call", failed.Contains("\"error\":\"NullReferenceException\"") && failed.Contains("\"asked\":false") &&
            failed.Contains("\"upgrade\":1") && !failed.Contains("\"call\""));
        Check("error: an unsafe reason is made site-safe", Json(CleanProbe()).Contains("\"error\":\"a_b_c\""));
        HelpLog.Reset();
        HelpLog.Card("shop", 9, [O("CARD.A")], false, Deck(deck), null, 1, asked: false, error: "X");
        Check("upload: error is kept through ForUpload and _had is stripped",
            Json(HelpLog.ForUpload(HelpLog.Snapshot())?[0]).Contains("\"error\":\"X\"") && !Json(HelpLog.ForUpload(HelpLog.Snapshot())).Contains("_had"));

        // Caps.
        HelpLog.Reset();
        List<HelpOption> many = Enumerable.Range(0, 20).Select(i => O($"CARD.{i}")).ToList();
        HelpLog.Card("card", 1, many, false, Deck(deck));
        Check("cap: at most 12 options", (HelpLog.Take()?[0]?["options"] as JsonArray)?.Count == 12);
        HelpLog.Reset();
        for (int floor = 0; floor < 405; floor++) HelpLog.Card("card", floor, [O("CARD.A")], false, Deck(deck));
        Check("cap: at most 400 entries", HelpLog.Take()?.Count == 400);
        Check("cap: further asks of either kind are dropped",
            !HelpLog.Card("shop", 999, [O("CARD.Z")], false, Deck(deck)) &&
            !HelpLog.Map(999, 0, [(1, 1)], null, null, []));

        // pick1: the pick-one flag goes into the entry as given, and is left out when not given.
        HelpLog.Reset();
        HelpLog.Card("card", 30, [O("CARD.A")], false, Deck(deck), null, 1, asked: false, pickOne: true);
        HelpLog.Card("shop", 31, [O("CARD.A")], false, Deck(deck), null, 1, asked: false, pickOne: false);
        HelpLog.Card("grid", 32, [O("CARD.A")], false, Deck(deck), null, 1, asked: false);
        JsonArray? pk = HelpLog.Take();
        Check("pick1: true and false are logged, and absent when not given",
            (bool?)pk?[0]?["pick1"] == true && (bool?)pk?[1]?["pick1"] == false && pk?[2]?["pick1"] == null);

        // grid values: logged at open, index-aligned with the options (cut at MaxOptions), only on a grid, and a click leaves them be.
        HelpLog.Reset();
        GridCall gv = new([0.1234, 0.5], [1, 2], 77, 0.4, 2);
        List<string> gridDiffers = [];
        Check("grid values: made at open with the values",
            HelpLog.Card("grid", 50, [O("CARD.A"), O("CARD.B")], false, Deck(deck), null, 1, asked: false, pickOne: false, values: gv));
        Check("grid values: model, need, take and bars are in the entry, apart from any call",
            Json(HelpLog.Take()?[0]?["values"]) == """{"model":77,"need":2,"take":[0.123,0.5],"bars":[1,2]}""" && HelpLog.Take()?[0]?["call"] == null);
        HelpLog.Card("grid", 50, [O("CARD.A"), O("CARD.B")], false, Deck(deck), null, 1, asked: true, onDiffer: gridDiffers.Add);
        HelpLog.Card("grid", 50, [O("CARD.A"), O("CARD.B")], false, Deck(deck), null, 1, asked: true, onDiffer: gridDiffers.Add, values: new([0.9, 0.9], [0, 0], 1, 0.1, 1));
        Check("grid values: a click flips asked and neither reports a difference nor changes or drops the values",
            gridDiffers.Count == 0 && (bool?)HelpLog.Take()?[0]?["asked"] == true && HelpLog.Take()?[0]?["askedDiffers"] == null &&
            Json(HelpLog.Take()?[0]?["values"]) == """{"model":77,"need":2,"take":[0.123,0.5],"bars":[1,2]}""");
        HelpLog.Reset();
        List<HelpOption> gridMany = Enumerable.Range(0, HelpLog.MaxOptions + 2).Select(i => O($"CARD.X{i}")).ToList();
        HelpLog.Card("grid", 51, gridMany, false, Deck(deck), null, 1, asked: false,
            values: new(gridMany.Select(_ => 0.2).ToList(), gridMany.Select(_ => 1).ToList(), 1, 0.4, 2));
        JsonNode? gvm = HelpLog.Take()?[0];
        Check("grid values: arrays are as long as the stored options",
            (gvm?["options"] as JsonArray)?.Count == HelpLog.MaxOptions && (gvm?["values"]?["take"] as JsonArray)?.Count == HelpLog.MaxOptions &&
            (gvm?["values"]?["bars"] as JsonArray)?.Count == HelpLog.MaxOptions);
        HelpLog.Reset();
        HelpLog.Card("shop", 52, [O("CARD.A")], false, Deck(deck), null, 1, asked: false, values: gv);
        Check("grid values: kept for a shop", HelpLog.Take()?[0]?["values"] != null);
        HelpLog.Reset();
        HelpLog.Card("card", 53, [O("CARD.A")], false, Deck(deck), null, 1, asked: false, values: gv);
        Check("grid values: not kept for a card reward", HelpLog.Take()?[0]?["values"] == null);

        // shop "asks": the purchases already on the entry at each press that showed the suggestion.
        HelpLog.Reset();
        List<HelpOption> stock = [O("CARD.A"), O("CARD.B")];
        bool Press(bool asked) => HelpLog.Card("shop", 60, stock, false, Deck(deck), null, 1, asked: asked);
        Press(false);
        Check("asks: none on a shop only opened", HelpLog.Take()?[0]?["asks"] == null);
        Check("asks: the first press records 0 and is a change", Press(true) && Json(HelpLog.Take()?[0]?["asks"]) == "[0]");
        Check("asks: a repeat of the same number adds nothing", !Press(true) && Json(HelpLog.Take()?[0]?["asks"]) == "[0]");
        HelpLog.ShopBought(60, "RELIC.X");
        Check("asks: reopening the screen records nothing", !Press(false) && Json(HelpLog.Take()?[0]?["asks"]) == "[0]");
        Check("asks: a press after a purchase appends and is a change", Press(true) && Json(HelpLog.Take()?[0]?["asks"]) == "[0,1]");
        Check("asks: asked and taken are as before", (bool?)HelpLog.Take()?[0]?["asked"] == true && Json(HelpLog.Take()?[0]?["taken"]) == "[\"RELIC.X\"]");
        JsonArray kept = (JsonArray)JsonNode.Parse(HelpLog.Snapshot()!.ToJsonString())!;
        HelpLog.Reset();
        HelpLog.Restore(kept);
        Check("asks: kept through the checkpoint text, and still not repeated", !Press(true) && Json(HelpLog.ForUpload(kept)?[0]?["asks"]) == "[0,1]");
        HelpLog.ShopBought(60, "POTION.Y");
        Check("asks: appends to a restored list", Press(true) && Json(HelpLog.Take()?[0]?["asks"]) == "[0,1,2]");
        HelpLog.Reset();
        Press(true);
        HelpLog.Card("card", 61, stock, false, Deck(deck), null, 1, asked: true);
        Check("asks: on an entry made by the press, and on shop entries only",
            Json(HelpLog.Take()?[0]?["asks"]) == "[0]" && HelpLog.Take()?[1]?["asks"] == null);

        ok &= LocalLogs(Check);
        HelpLog.Reset();
        Console.WriteLine(ok ? "help: all ok" : "help: FAILED");
        return ok ? 0 : 1;
    }

    /// <summary>The first rules rev with the pick-one rule; a pick-one entry at or after it with no suggestion has no "yellow" mark.</summary>
    private const int PickOneRev = 19;

    /// <summary>The help logs the mod saved on this machine (map-checkpoints/*/profile*/*.json): no entry at rules rev
    /// <see cref="PickOneRev"/> or later with "pick1" true, no "call" and a "yellow" mark. Earlier entries, and entries with
    /// no "pick1" or no readable rev (a downloaded rules file), are skipped. Passes when there are no logs.</summary>
    private static bool LocalLogs(Action<string, bool> check)
    {
        string root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlayTheSpire2", "SlayMyStats", "map-checkpoints");
        List<string> bad = [];
        int files = 0, seen = 0, skipped = 0;
        foreach (string file in Directory.Exists(root) ? Directory.EnumerateFiles(root, "*.json", SearchOption.AllDirectories) : [])
        {
            JsonArray? help;
            try { help = CheckpointFile.Read(file).Help; }
            catch (Exception e) { Console.WriteLine($"     skipped {Path.GetFileName(file)}: {e.GetType().Name}"); continue; }
            files++;
            foreach (JsonNode? e in help ?? [])
            {
                string? label = (string?)e?["rules"];
                if (label == null || !label.StartsWith("built-in.") || !int.TryParse(label["built-in.".Length..], out int rev) || rev < PickOneRev || (bool?)e?["pick1"] != true)
                {
                    skipped++;
                    continue;
                }
                seen++;
                try
                {
                    // Options are card ids (strings), card objects with a mark, or map coordinates (arrays): only objects carry a mark.
                    bool yellow = (e?["options"] as JsonArray ?? []).OfType<JsonObject>().Any(o => (string?)o["mark"] == "yellow");
                    if (e?["call"] == null && yellow) bad.Add($"{Path.GetFileName(file)} floor {(int?)e?["floor"]} {(string?)e?["kind"]}");
                }
                catch (Exception ex)
                {
                    bad.Add($"{Path.GetFileName(file)} floor {e?["floor"]?.ToJsonString()} {e?["kind"]?.ToJsonString()} unreadable ({ex.GetType().Name})");
                }
            }
        }
        Console.WriteLine($"     local help logs: {files} files, {seen} pick-one entries at rules rev {PickOneRev}+, {skipped} skipped");
        check($"local logs: no pick-one entry at rules rev {PickOneRev}+ with no suggestion has a yellow mark{(bad.Count == 0 ? "" : " (" + string.Join("; ", bad) + ")")}", bad.Count == 0);
        return bad.Count == 0;
    }
}
