using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>Self-test for the bot's pick on Neow and Ancient relic screens (<see cref="AncientPick"/>, data/ancients.json),
/// run as <c>SlayMyStatsProbe ancients</c>. The screen hook itself needs the game and is not run here.</summary>
public static class AncientsTest
{
    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        AncientPick? table = AncientPick.Builtin;
        Check("the table is built in and loads", table != null);
        if (table == null) return 1;
        Check($"it has the 0.70 threshold ({table.Threshold})", Math.Abs(table.Threshold - 0.70) < 1e-9);
        Check($"it has scores ({table.Entries})", table.Entries > 90);
        Check("a file with no scores does not load", AncientPick.Parse("{\"global\":{}}") == null && AncientPick.Parse("not json") == null);

        // Three fixed screens whose top weight is clearly 0.70 or more.
        AncientCall a = table.Decide("NEOW", "SILENT", ["SMALL_CAPSULE", "LOST_COFFER", "HEFTY_TABLET"]);
        Check($"Neow, Silent: Small Capsule ({a.Pick}, {a.Weight:0.000})", a is { Pick: 0 } && a.Weight >= 0.95);
        AncientCall b = table.Decide("NEOW", "DEFECT", ["SMALL_CAPSULE", "WINGED_BOOTS", "STONE_HUMIDIFIER"]);
        Check($"Neow, Defect: Stone Humidifier, the last option ({b.Pick}, {b.Weight:0.000})", b is { Pick: 2 } && b.Weight >= 0.75);
        AncientCall c = table.Decide("PAEL", "IRONCLAD", ["PAELS_EYE", "PAELS_CLAW", "PAELS_BLOOD"]);
        Check($"Pael, Ironclad: Pael's Blood ({c.Pick}, {c.Weight:0.000})", c is { Pick: 2 } && c.Weight >= 0.95);
        // Relics added by the refit: Sea Glass (one option per character in the game, all the same id) and Lava Rock.
        AncientCall sea = table.Decide("OROBAS", "SILENT", ["SEA_GLASS", "ELECTRIC_SHRYMP", "ARCHAIC_TOOTH"]);
        Check($"Orobas with Sea Glass gets a row: Archaic Tooth ({sea.Pick}, {sea.Weight:0.000})", sea.Suggests && sea.Pick == 2 && sea.Reason == null);
        AncientCall lava = table.Decide("NEOW", "IRONCLAD", ["LAVA_ROCK", "LOST_COFFER", "HEFTY_TABLET"]);
        Check($"Neow with Lava Rock gets a row: Lava Rock ({lava.Pick}, {lava.Weight:0.000})", lava.Suggests && lava.Pick == 0 && lava.Reason == null);
        Check("a suggestion has no reason", a.Reason == null && a.Suggests);

        // The character's offset moves a score: the same screen with and without it.
        double plain = table.Decide("NEOW", "NOBODY", ["SMALL_CAPSULE", "WINGED_BOOTS", "STONE_HUMIDIFIER"]).Weights[2];
        Check($"a character's offsets move the weights ({plain:0.000} vs {b.Weights[2]:0.000})", Math.Abs(plain - b.Weights[2]) > 1e-6);

        AncientCall tie = table.Decide("NEOW", "FOOL", ["GOLDEN_PEARL", "WINGED_BOOTS", "NEW_LEAF"]);
        Check($"a screen whose top weight is under 0.70 still gives its top option, belowCut ({tie.Pick}, {tie.Weight:0.000})",
            tie.Suggests && tie.Reason == null && tie.BelowCut && tie.Weight < 0.70 && tie.Weight >= tie.Weights.Max() - 1e-9);
        Check("a clear screen is not belowCut", !a.BelowCut && !b.BelowCut && !c.BelowCut);

        AncientCall unknown = table.Decide("NEOW", "SILENT", ["SMALL_CAPSULE", "NOT_A_RELIC", "HEFTY_TABLET"]);
        Check("a screen with a relic the table lacks gives none, \"unknown\", naming the missing id",
            !unknown.Suggests && unknown.Reason == "unknown" && unknown.Missing is ["NOT_A_RELIC"] && !unknown.UnknownEncounter);
        Check("an encounter the table lacks is unknown and says so", table.Decide("NOBODY_HOME", "SILENT", ["X"]) is { Suggests: false, UnknownEncounter: true, Missing: ["X"] });
        Check("a relic scored for another Ancient is unknown here", table.Decide("PAEL", "SILENT", ["PAELS_BLOOD", "SMALL_CAPSULE"]).Reason == "unknown");

        // Skips that need no game.
        Check("a solo run, no modifiers, all relics: judged", AncientPick.SkipReason(1, false, ["A", "B", "C"]) == null);
        Check("multiplayer: skipped", AncientPick.SkipReason(2, false, ["A", "B"]) == "multiplayer");
        Check("modifiers or Blitz: skipped", AncientPick.SkipReason(1, true, ["A", "B"]) == "modifiers");
        Check("an option with no relic: skipped", AncientPick.SkipReason(1, false, ["A", null, "C"]) == "no-relic");
        Check("no options: skipped", AncientPick.SkipReason(1, false, []) == "no-relic");

        // The row: bars, then the relic's name.
        Check("the row is bars then the name", AncientPick.Row(n => $"<{n}>", "Stone Humidifier") == "<1> [gold]Stone Humidifier[/gold]" &&
            AncientPick.Row(_ => null, "X") == "[gold]X[/gold]");
        Check("the title is the approved wording", AncientPick.TipTitle == "Relic suggestions");

        // The help log: taken is the game's confirmed choice, not the suggestion.
        HelpLog.Reset();
        string[] ids = ["SMALL_CAPSULE", "LOST_COFFER", "HEFTY_TABLET"];
        Check("an entry is logged at open", HelpLog.Ancient(3, "NEOW", ids, "SMALL_CAPSULE", null, a.Weight, asked: false));
        Check("a second open of the same screen changes nothing", !HelpLog.Ancient(3, "NEOW", ids, "SMALL_CAPSULE", null, a.Weight, asked: false));
        Check("a click flips asked", HelpLog.Ancient(3, "NEOW", ids, "SMALL_CAPSULE", null, a.Weight, asked: true));
        Check("taken is the relic chosen", HelpLog.AncientTaken(3, "NEOW", ids, "LOST_COFFER"));
        Check("taken is set once", !HelpLog.AncientTaken(3, "NEOW", ids, "SMALL_CAPSULE"));
        Check("another screen's options never take it", !HelpLog.AncientTaken(3, "NEOW", ["A", "B"], "A"));
        HelpLog.Ancient(4, "PAEL", ["PAELS_EYE", "PAELS_CLAW"], null, "unknown", 0, asked: false, missing: ["PAELS_EYE"]);
        HelpLog.Ancient(5, "NEOW", ["GOLDEN_PEARL", "WINGED_BOOTS", "NEW_LEAF"], "GOLDEN_PEARL", null, tie.Weight, asked: false, belowCut: true, weights: tie.Weights);
        JsonArray? log = HelpLog.Snapshot();
        JsonObject? first = log?.OfType<JsonObject>().FirstOrDefault(e => (int?)e["floor"] == 3);
        JsonObject? second = log?.OfType<JsonObject>().FirstOrDefault(e => (int?)e["floor"] == 4);
        Check("the entry has kind, encounter, options, suggestion, weight, bars, source, asked and taken",
            first != null && (string?)first["kind"] == "ancient" && (string?)first["encounter"] == "NEOW" &&
            (first["options"] as JsonArray)?.Count == 3 && (string?)first["suggestion"] == "SMALL_CAPSULE" && first["weight"] != null &&
            (int?)first["bars"] == 1 && (string?)first["source"] == "bot" && (bool?)first["asked"] == true && (string?)first["taken"] == "LOST_COFFER");
        Check("an entry with no suggestion has null and the reason, not asked, and the missing ids",
            second != null && second["suggestion"] == null && (string?)second["reason"] == "unknown" && (bool?)second["asked"] == false && second["taken"] == null &&
            (second["missing"] as JsonArray)?.Count == 1 && (string?)second["missing"]![0] == "PAELS_EYE");
        JsonObject? third = log?.OfType<JsonObject>().FirstOrDefault(e => (int?)e["floor"] == 5);
        Check("a near-tie entry has its suggestion, belowCut true and all weights; a clear one has no belowCut",
            third != null && (string?)third["suggestion"] == "GOLDEN_PEARL" && (bool?)third["belowCut"] == true && (third["weights"] as JsonArray)?.Count == 3 &&
            first != null && first["belowCut"] == null);
        HelpLog.Reset();

        Console.WriteLine(ok ? "ancients: all passed" : "ancients: FAILED");
        return ok ? 0 : 1;
    }
}
