using System.Text.Json.Nodes;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of the replay's deck rebuild (<see cref="DeckUnwind"/>): undoing a floor's gain removes a copy at the gained
/// level, undoing an upgrade moves a copy back one level, and a run that does not rebuild exactly is flagged or dropped
/// with a named reason. Cases are runs built here, no files needed.
/// </summary>
public static class DeckUnwindTest
{
    private static readonly Func<string, bool> Basic = id => id.Contains("STRIKE") || id.Contains("DEFEND");
    private static int failures;

    private static JsonObject C(string id, int level = 0) => level == 0 ? new() { ["id"] = id } : new() { ["id"] = id, ["current_upgrade_level"] = level };

    /// <summary>A run with <paramref name="floors"/> floors; <paramref name="stats"/> maps a floor (1-based) to its player_stats.</summary>
    private static JsonObject Run(JsonObject[] deck, int floors, Dictionary<int, JsonObject> stats)
    {
        JsonArray act = [];
        for (int f = 1; f <= floors; f++)
            act.Add(new JsonObject { ["player_stats"] = new JsonArray(stats.TryGetValue(f, out JsonObject? s) ? s : new JsonObject()) });
        return new JsonObject
        {
            ["players"] = new JsonArray(new JsonObject { ["deck"] = new JsonArray(deck.Select(d => (JsonNode)d).ToArray()) }),
            ["map_point_history"] = new JsonArray(act),
        };
    }

    private static JsonObject Gained(string id, int level = 0) => new() { ["cards_gained"] = new JsonArray(C(id, level)) };
    private static JsonObject Upgraded(string id) => new() { ["upgraded_cards"] = new JsonArray(id) };

    private static string Show(List<Held> deck) => string.Join(",", deck.OrderBy(c => c.Id).ThenBy(c => c.Level).Select(c => c.Id + "+" + c.Level));

    private static void Check(string what, bool ok)
    {
        Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
        if (!ok) failures++;
    }

    private static void Expect(string what, Unwound u, bool inexact, params (int Floor, string Deck)[] decks)
    {
        bool ok = u.Dropped == null && u.Inexact == inexact;
        string got = "";
        if (u.Before != null)
            foreach ((int floor, string deck) in decks)
            {
                string d = Show(u.Before[floor - 1]);
                got += $" [floor {floor}: {d}]";
                ok &= d == deck;
            }
        Check(what + (ok ? "" : " (dropped " + u.Dropped + ", inexact " + u.Inexact + "," + got + ")"), ok);
    }

    public static int SelfTest()
    {
        failures = 0;
        const string S = "CARD.STRIKE_X", T = "CARD.TAUNT", A = "CARD.A";

        // The recorded bug: TAUNT gained on floor 14, upgraded on 16, gained again on 31; final deck TAUNT+1 and TAUNT.
        Unwound taunt = DeckUnwind.Run(Run([C(S), C(T, 1), C(T)], 40,
            new() { [14] = Gained(T), [16] = Upgraded(T), [31] = Gained(T) }), Basic);
        Expect("TAUNT: deck on arriving at floor 31 keeps the upgraded copy, floor 16 has TAUNT+0, floor 14 none", taunt, false,
            (31, $"{S}+0,{T}+1"), (16, $"{S}+0,{T}+0"), (14, $"{S}+0"));

        // Two copies, one upgraded twice: the later gain is the base copy.
        Unwound twice = DeckUnwind.Run(Run([C(S), C(A, 2), C(A)], 10,
            new() { [2] = Gained(A), [4] = Upgraded(A), [6] = Upgraded(A), [8] = Gained(A) }), Basic);
        Expect("A+2 and A+0: floor 8 takes the base copy, 6 and 4 step the other down one level each", twice, false,
            (8, $"{A}+2,{S}+0"), (6, $"{A}+1,{S}+0"), (4, $"{A}+0,{S}+0"));

        // The upgrade's resulting level is not logged: the newer copy is the one upgraded last (A+1 beside A+2).
        Unwound which = DeckUnwind.Run(Run([C(S), C(A, 2), C(A, 1)], 10,
            new() { [2] = Gained(A), [3] = Upgraded(A), [4] = Upgraded(A), [5] = Gained(A), [6] = Upgraded(A) }), Basic);
        Expect("A+2 and A+1: the last upgrade was the new copy's, found by trying the other copy when the first fails", which, false,
            (6, $"{A}+0,{A}+2,{S}+0"), (5, $"{A}+2,{S}+0"), (3, $"{A}+0,{S}+0"));

        // A card that arrived already upgraded is gained at that level.
        Unwound arrived = DeckUnwind.Run(Run([C(S), C(A, 1), C(A)], 6, new() { [2] = Gained(A, 1), [4] = Gained(A) }), Basic);
        Expect("a gain logged with its level removes that level", arrived, false, (4, $"{A}+1,{S}+0"), (2, $"{S}+0"));

        // Within one floor: an event upgrades a card, then transforms it. Undoing the transform first is the order that works.
        JsonObject eventFloor = new()
        {
            ["upgraded_cards"] = new JsonArray(A),
            ["cards_transformed"] = new JsonArray(new JsonObject { ["original_card"] = C(A, 1), ["final_card"] = C("CARD.B") }),
        };
        Unwound reorder = DeckUnwind.Run(Run([C(S), C("CARD.B")], 4, new() { [2] = Gained(A), [3] = eventFloor }), Basic);
        Expect("same floor: upgrade then transform needs the other undo order", reorder, false, (3, $"{A}+0,{S}+0"));
        Check("  and the run is marked reordered", reorder.Reordered);

        // A level the log never shows: only an inexact stand-in rebuilds it, and the run is kept but marked.
        Unwound inexact = DeckUnwind.Run(Run([C(S), C(A, 1)], 4, new() { [2] = Gained(A) }), Basic);
        Expect("no copy at the gained level: kept, marked inexact", inexact, true, (2, $"{S}+0"));

        // Dropped runs carry a named reason.
        Unwound noCard = DeckUnwind.Run(Run([C(S)], 4, new() { [2] = Gained(A) }), Basic);
        Check("gained card not in the deck: dropped as CardIdNotFound", noCard.Dropped == DropReason.CardIdNotFound);
        Unwound noUp = DeckUnwind.Run(Run([C(S), C(A)], 4, new() { [2] = Gained(A), [3] = Upgraded(A) }), Basic);
        Check("upgrade with no upgraded copy: dropped as UpgradeReversalFailed", noUp.Dropped == DropReason.UpgradeReversalFailed);
        Unwound starter = DeckUnwind.Run(Run([C(S), C(A), C("CARD.B"), C("CARD.C")], 4, new()), Basic);
        Check("leftover non-starter cards: dropped as StarterDeckCheckFailed", starter.Dropped == DropReason.StarterDeckCheckFailed);

        Console.WriteLine(failures == 0 ? "PASS deck unwind" : $"FAIL deck unwind: {failures}");
        return failures == 0 ? 0 : 1;
    }
}
