using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of the hover tip's gated table cache (<see cref="GateCache"/>): over many random changes to a made-up run, the cached table is the
/// one <see cref="JobGate.Effective"/> makes afresh, an unchanged run makes nothing, and a changed input makes it exactly once. The synergy rows and
/// the conditions are made from the built-in advice file's source rows. The signature mirrors LiveRun's, which needs the game to run.
/// Needs no game or Steam.
/// </summary>
public static class HoverCacheTest
{
    private sealed record Card(string Id, string Rarity, string Type, bool Exhaust, bool CardsVar, bool Colorless, bool Upgraded);

    private static readonly string[] Rarities = ["Basic", "Common", "Uncommon", "Rare"];
    private static readonly string[] Types = ["Attack", "Skill", "Power"];

    private static CardFacts Facts(Card c) => new(new SynergyItem(c.Id, c.Id, Upgraded: c.Upgraded), c.Id, c.Type, c.Rarity, false, 1, -1, false,
        false, false, c.Exhaust ? new HashSet<string> { "Exhaust" } : new HashSet<string>(),
        c.CardsVar ? new Dictionary<string, int> { ["Cards"] = 1 } : new Dictionary<string, int>(), Colorless: c.Colorless);

    private static GateCard Signature(Card c) =>
        new(c.Id, Array.IndexOf(Rarities, c.Rarity), Array.IndexOf(Types, c.Type), c.Exhaust, c.CardsVar, c.Colorless, c.Upgraded);

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} hover-cache: {what}");
            ok &= passed;
        }

        Rules.Use(null);
        SolveLists real = Rules.Solves!;
        // Every item with source rows, making those tags: the rows the gate can take off.
        JsonObject Table()
        {
            JsonObject cards = [], relicRows = [];
            foreach ((string item, Dictionary<string, JobRow> byTag) in real.Conditions!.SourceRows)
                (item.StartsWith("RELIC.", StringComparison.Ordinal) ? relicRows : cards)[item] =
                    new JsonArray(new JsonArray(byTag.Keys.Select(t => (JsonNode?)t).ToArray()), new JsonArray());
            return new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = cards, ["relics"] = relicRows } };
        }

        List<string> cardIds = Table()["synergy"]!["cards"]!.AsObject().Select(p => p.Key).ToList();
        List<string> relicIds = Table()["synergy"]!["relics"]!.AsObject().Select(p => p.Key).ToList();

        Random rnd = new(7);
        T Any<T>(IReadOnlyList<T> from) => from[rnd.Next(from.Count)];
        // Half the cards are ones with a gated tag, so the deck moves what the gate drops.
        List<string> gated = cardIds.Where(id => real.Conditions!.SourceRows[id].Values.Any(r => r.Class == JobConditions.Requires)).ToList();
        Card NewCard() => new(Any(rnd.Next(2) == 0 ? gated : cardIds), Any(Rarities), Any(Types), rnd.Next(4) == 0, rnd.Next(4) == 0, rnd.Next(8) == 0, rnd.Next(3) == 0);
        List<Card> deck = Enumerable.Range(0, 18).Select(_ => NewCard()).ToList();
        List<string> relics = Enumerable.Range(0, 4).Select(_ => Any(relicIds)).ToList();
        JsonObject table = Table();
        SolveLists lists = real;
        object advice = new(), player = new();
        string character = "IRONCLAD";

        RunFacts Run(JsonObject t) => new(character, 3, 1, 5, 0, deck.Select(Facts).ToList(),
            relics.Select(r => new SynergyItem(r, r, Relic: true)).ToList(), t, lists, null, null);
        JsonObject Fresh(JsonObject t) => JobGate.Effective(Run(t)).Table ?? t;

        GateCache cache = new();
        int made = 0;
        JsonObject Hover()
        {
            cache.Begin();
            foreach (Card c in deck) cache.Cards.Add(Signature(c));
            foreach (string r in relics) cache.Relics.Add(r);
            return cache.Get(table, lists, advice, player, character, t => { made++; return Fresh(t); });
        }
        // Everything the key is made of, spelled out apart from the cache.
        (JsonObject, SolveLists, object, object, string, string, string) Inputs() =>
            (table, lists, advice, player, character, string.Join("|", deck), string.Join("|", relics));

        (string Name, Action Change)[] changes =
        [
            ("add", () => deck.Insert(rnd.Next(deck.Count + 1), NewCard())),
            ("remove", () => { if (deck.Count > 0) deck.RemoveAt(rnd.Next(deck.Count)); }),
            ("upgrade", () => { int i = rnd.Next(deck.Count); deck[i] = deck[i] with { Upgraded = !deck[i].Upgraded }; }),
            ("duplicate then reorder", () =>
            {
                int i = rnd.Next(deck.Count);
                deck.Insert(0, deck[i] with { Rarity = Any(Rarities), Exhaust = rnd.Next(2) == 0 });
            }),
            ("swap two cards", () => { int i = rnd.Next(deck.Count), j = rnd.Next(deck.Count); (deck[i], deck[j]) = (deck[j], deck[i]); }),
            ("rarity", () => { int i = rnd.Next(deck.Count); deck[i] = deck[i] with { Rarity = Any(Rarities) }; }),
            ("type", () => { int i = rnd.Next(deck.Count); deck[i] = deck[i] with { Type = Any(Types) }; }),
            ("exhaust", () => { int i = rnd.Next(deck.Count); deck[i] = deck[i] with { Exhaust = !deck[i].Exhaust }; }),
            ("cards var", () => { int i = rnd.Next(deck.Count); deck[i] = deck[i] with { CardsVar = !deck[i].CardsVar }; }),
            ("colorless", () => { int i = rnd.Next(deck.Count); deck[i] = deck[i] with { Colorless = !deck[i].Colorless }; }),
            ("add relic", () => relics.Add(Any(relicIds))),
            ("swap relic", () => { if (relics.Count > 0) relics[rnd.Next(relics.Count)] = Any(relicIds); }),
            ("remove relic", () => { if (relics.Count > 0) relics.RemoveAt(rnd.Next(relics.Count)); }),
            ("advice object", () => advice = new object()),
            ("table reference", () => table = Table()),
            ("solves lists", () => lists = lists.WithoutPairs([])),
            ("player", () => player = new object()),
            ("character", () => character = character == "IRONCLAD" ? "SILENT" : "IRONCLAD"),
            ("nothing", () => { }),
        ];

        Hover();
        List<string> stale = [], wrongCount = [];
        HashSet<string> outputs = [];
        int hits = 0;
        for (int round = 0; round < 600; round++)
        {
            var (name, change) = round < changes.Length ? changes[round] : Any(changes);
            if (deck.Count < 2) deck.Add(NewCard());
            var before = Inputs();
            change();
            bool changed = !before.Equals(Inputs());
            int was = cache.Rebuilds;
            JsonObject got = Hover();
            if (cache.Rebuilds - was != (changed ? 1 : 0)) wrongCount.Add($"{round} {name}: {cache.Rebuilds - was} rebuilds");
            if (!JsonNode.DeepEquals(got, Fresh(table))) stale.Add($"{round} {name}");
            // Repeated hovers, each reading the table as the tip does.
            was = cache.Rebuilds;
            for (int i = 0; i < 3; i++)
            {
                SynergyItem hovered = Facts(deck[rnd.Next(deck.Count)]).Item;
                Synergy.Of(Hover(), character, hovered, deck.Select(c => Facts(c).Item).ToList());
                hits++;
            }
            if (cache.Rebuilds != was) wrongCount.Add($"{round} {name}: an unchanged run was made again");
            if (!JsonNode.DeepEquals(Hover(), Fresh(table))) stale.Add($"{round} {name} after hovers");
            outputs.Add(Hover().ToJsonString());
        }
        Check($"the cached table is the freshly made one after every change{(stale.Count == 0 ? "" : " (" + string.Join("; ", stale.Take(5)) + ")")}", stale.Count == 0);
        Check($"a change makes it once and {hits} unchanged hovers make nothing{(wrongCount.Count == 0 ? "" : " (" + string.Join("; ", wrongCount.Take(5)) + ")")}",
            wrongCount.Count == 0 && made == cache.Rebuilds);
        Check($"the changes reach the table ({outputs.Count} different tables)", outputs.Count > 8);

        advice = new object();
        int kept = cache.Rebuilds;
        cache.Begin();
        try
        {
            cache.Get(table, lists, advice, player, character, _ => throw new InvalidOperationException("x"));
        }
        catch (InvalidOperationException)
        {
        }
        int after = made;
        Hover();
        Check("a failed make keeps nothing", cache.Rebuilds == kept + 1 && made == after + 1);

        cache.Clear();
        after = made;
        Hover();
        Check("after Clear the table is made again", made == after + 1);

        Console.WriteLine(ok ? "hover-cache: all passed" : "hover-cache: FAILED");
        return ok ? 0 : 1;
    }
}
