using System.Text.Json;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test that the replay judges the other screens the game gives card advice on, not only fight rewards: an event's card reward,
/// a card grid that takes two cards, and a shop, from a run built here on the shop test's card excerpt (shop_fixture.json).
/// Each must be judged and carry its <c>screen</c> kind, map point type and the fight inputs; the shop also carries its costs.
/// </summary>
public static class ReplayCoverTest
{
    private static int failures;

    private static void Check(string what, bool ok)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok) failures++;
    }

    private static JsonObject C(string id) => new() { ["id"] = id };
    private static JsonObject Choice(string id, bool picked) => new() { ["card"] = C(id), ["was_picked"] = picked };

    private static JsonObject Point(string type, string room, JsonObject stats) => new()
    {
        ["map_point_type"] = type,
        ["rooms"] = new JsonArray(new JsonObject { ["room_type"] = room, ["turns_taken"] = 0 }),
        ["player_stats"] = new JsonArray(stats),
    };

    public static int SelfTest()
    {
        failures = 0;
        string file = Path.Combine(AppContext.BaseDirectory, "shop_fixture.json");
        if (!File.Exists(file)) { Console.WriteLine("FAIL shop_fixture.json is not next to the probe"); return 1; }
        JsonObject fixture = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        CardCatalog catalog = new(fixture["cards"]!.AsObject());
        JsonObject table = fixture["table"]!.AsObject();

        string S = "CARD.STRIKE_NECROBINDER", D = "CARD.DEFEND_NECROBINDER";
        JsonArray deck = new();
        foreach (string id in new[] { S, S, S, S, D, D, D, D, "CARD.BODYGUARD", "CARD.UNLEASH", "CARD.REAVE", "CARD.DEFILE", "CARD.DREDGE", "CARD.PAGESTORM" }) deck.Add(C(id));
        JsonArray act = new()
        {
            Point("unknown", "event", new JsonObject
            {
                ["card_choices"] = new JsonArray(Choice("CARD.REAVE", true), Choice("CARD.DREDGE", false), Choice("CARD.BURY", false)),
                ["cards_gained"] = new JsonArray(C("CARD.REAVE")), ["current_gold"] = 150,
            }),
            Point("unknown", "event", new JsonObject
            {
                ["card_choices"] = new JsonArray(Choice("CARD.DEFILE", true), Choice("CARD.DREDGE", true), Choice("CARD.BURY", false)),
                ["cards_gained"] = new JsonArray(C("CARD.DEFILE")), ["current_gold"] = 150,
            }),
            Point("shop", "shop", new JsonObject
            {
                ["card_choices"] = new JsonArray(Choice("CARD.PAGESTORM", true), Choice("CARD.BURY", false)),
                ["cards_gained"] = new JsonArray(C("CARD.DREDGE"), C("CARD.PAGESTORM")), ["current_gold"] = 150,
            }),
        };
        JsonObject run = new()
        {
            ["ascension"] = 0, ["win"] = false, ["game_mode"] = "standard",
            ["players"] = new JsonArray(new JsonObject { ["character"] = "CHARACTER.NECROBINDER", ["deck"] = deck, ["relics"] = new JsonArray() }),
            ["map_point_history"] = new JsonArray(act),
        };
        RunRecord record = JsonSerializer.Deserialize<RunRecord>(run.ToJsonString())!;
        List<Replay.Screen>? screens = Replay.Screens("fixture", run, record, SlayMyStats.SlayMyStatsCode.Advice.Solves!, table, catalog,
            new RulerData(), null, out DropReason? dropped, out bool inexact, out bool reordered);
        Check("the fixture run rebuilds (no drop)", screens != null && dropped == null);
        if (screens == null) return 1;
        Check("three screens judged: event reward, grid, shop", screens.Count == 3);
        Check("screen 1 is an event_reward on the unknown point", screens.Any(s => s.Kind == "event_reward" && s.PointType == "unknown" && (string?)s.State["screen"] == "event_reward"));
        Check("screen 2 (two cards picked) is a grid", screens.Any(s => s.Kind == "grid" && (string?)s.State["screen"] == "grid"));
        Replay.Screen? shop = screens.FirstOrDefault(s => s.Kind == "shop");
        Check("screen 3 is a shop, judged, with its costs and gold", shop != null && shop.State["shop"] is JsonObject { } j &&
            j["costs"]!.AsArray().Count == 3 && (int)j["gold"]! == 150 && shop.Offered.Count == 3);
        Check("the shop's offer is the closing stock plus the unclaimed buy, marked taken", shop != null && shop.Offered.SequenceEqual(["PAGESTORM", "BURY", "DREDGE"]) &&
            shop.Picked.SequenceEqual([true, false, true]));
        Check("a flagged shelf card claims its buy (PAGESTORM is not offered twice); an unflagged one stays unbought", shop != null && shop.Offered.Count(o => o == "PAGESTORM") == 1);
        Check("every screen carries the fight inputs", screens.All(s => s.State["inputs"] is JsonObject i && i["recentPresent"] != null && i["encounterFought"] != null));
        Check("the event reward without fights says why the recent fights are absent", screens.First(s => s.Kind == "event_reward").State["inputs"]!["recentWhy"] is { } w &&
            ((string)w!).StartsWith("no fights yet"));
        Console.WriteLine(failures == 0 ? "PASS replay cover" : $"FAIL replay cover: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
