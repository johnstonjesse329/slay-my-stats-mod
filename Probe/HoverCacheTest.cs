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
    /// <summary>A made-up deck card. The last five fields are ones the signature leaves out.</summary>
    private sealed record Card(string Id, string Rarity, string Type, bool Exhaust, bool CardsVar, bool Colorless, bool Upgraded,
        int RollType = 0, int RollRider = 0, int Cost = 1, int Level = 1, bool GainsBlock = false, bool Retain = false, bool EnergyVar = false);

    private const string Rolled = "CARD.MAD_SCIENCE";

    private static readonly string[] Rarities = ["Basic", "Common", "Uncommon", "Rare"];
    private static readonly string[] Types = ["Attack", "Skill", "Power"];

    private static SynergyItem Item(Card c) =>
        new(c.Id, c.Id, Upgraded: c.Upgraded, Roll: c.Id == Rolled ? $"{c.RollType}.{c.RollRider}" : null);

    private static CardFacts Facts(Card c)
    {
        HashSet<string> keywords = [];
        if (c.Exhaust) keywords.Add("Exhaust");
        if (c.Retain) keywords.Add("Retain");
        Dictionary<string, int> vars = [];
        if (c.CardsVar) vars["Cards"] = 1;
        if (c.EnergyVar) vars["Energy"] = 1;
        return new(Item(c), c.Id, c.Type, c.Rarity, false, c.Cost, -1, c.GainsBlock, false, false, keywords, vars,
            Level: c.Upgraded ? c.Level : 0, Colorless: c.Colorless);
    }

    private static GateCard Signature(Card c) =>
        new(c.Id, Array.IndexOf(Rarities, c.Rarity), Array.IndexOf(Types, c.Type), c.Exhaust, c.CardsVar, c.Colorless, c.Upgraded,
            c.Id == Rolled ? c.RollType : 0, c.Id == Rolled ? c.RollRider : 0);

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
        // Every item with source rows, making those tags (the rows the gate can take off). An upgraded card ("cardVariants") and each
        // roll of the rolled card ("cardRolls") also make a tag the requirements count, so they reach what the gate drops.
        List<string> counted = real.Conditions!.Keys.Values.SelectMany(k => k.Tags).Distinct().Order(StringComparer.Ordinal).ToList();
        JsonArray Row(IEnumerable<string> makes) => new(new JsonArray(makes.Select(t => (JsonNode?)t).ToArray()), new JsonArray());
        JsonObject Table()
        {
            JsonObject cards = [], relicRows = [];
            foreach ((string item, Dictionary<string, JobRow> byTag) in real.Conditions!.SourceRows)
                (item.StartsWith("RELIC.", StringComparison.Ordinal) ? relicRows : cards)[item] = Row(byTag.Keys);
            JsonObject variants = [], rolls = [];
            int n = 0;
            foreach ((string item, JsonNode? row) in cards)
            {
                string[] plain = row![0]!.AsArray().Select(t => (string)t!).ToArray();
                variants[item] = new JsonArray(Row(plain), Row(plain.Append(counted[n++ % counted.Count]).Distinct()));
            }
            cards[Rolled] ??= Row([]);
            JsonObject byRoll = [];
            for (int type = 1; type <= 3; type++)
                for (int rider = 1; rider <= 3; rider++)
                    byRoll[$"{Rolled}.{type}.{rider}"] = new JsonArray(Row([counted[(type * 3 + rider) % counted.Count]]),
                        Row([counted[(type * 5 + rider) % counted.Count]]));
            rolls[Rolled] = byRoll;
            return new()
            {
                ["basic"] = new JsonArray(),
                ["synergy"] = new JsonObject { ["cards"] = cards, ["relics"] = relicRows, ["cardVariants"] = variants, ["cardRolls"] = rolls },
            };
        }

        List<string> cardIds = Table()["synergy"]!["cards"]!.AsObject().Select(p => p.Key).ToList();
        List<string> relicIds = Table()["synergy"]!["relics"]!.AsObject().Select(p => p.Key).ToList();

        Random rnd = new(7);
        T Any<T>(IReadOnlyList<T> from) => from[rnd.Next(from.Count)];
        // Half the cards are ones with a gated tag, so the deck moves what the gate drops.
        List<string> gated = cardIds.Where(id => real.Conditions!.SourceRows[id].Values.Any(r => r.Class == JobConditions.Requires)).ToList();
        Card NewCard() => new(rnd.Next(6) == 0 ? Rolled : Any(rnd.Next(2) == 0 ? gated : cardIds), Any(Rarities), Any(Types), rnd.Next(4) == 0,
            rnd.Next(4) == 0, rnd.Next(8) == 0, rnd.Next(3) == 0, rnd.Next(1, 4), rnd.Next(1, 4));
        List<Card> deck = Enumerable.Range(0, 18).Select(_ => NewCard()).ToList();
        List<string> relics = Enumerable.Range(0, 4).Select(_ => Any(relicIds)).ToList();
        JsonObject table = Table();
        SolveLists lists = real;
        object advice = new(), player = new();
        string character = "IRONCLAD";
        int act = 1, floor = 5;
        List<(string, string)> pairs = real.Conditions!.Rows.SelectMany(c => c.Value.Keys.Where(l => real.OnList(l, c.Key))
            .Select(l => (c.Key, l))).ToList();
        int nextPair = 0;
        bool listsKept = false;

        RunFacts Run(JsonObject t) => new(character, 3, act, floor, 0, deck.Select(Facts).ToList(),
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
            (table, lists, advice, player, character, string.Join("|", deck.Select(Signature)), string.Join("|", relics));
        void EnsureRolled()
        {
            if (!deck.Any(c => c.Id == Rolled)) deck.Add(NewCard() with { Id = Rolled });
        }
        void Each(Func<Card, Card> change)
        {
            int i = rnd.Next(deck.Count);
            deck[i] = change(deck[i]);
        }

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
            ("solves lists", () =>
            {
                if (nextPair == pairs.Count) (lists, nextPair) = (real, 0);
                SolveLists was = lists;
                lists = lists.WithoutPairs([pairs[nextPair++]]);
                listsKept |= ReferenceEquals(was, lists);
            }),
            ("roll", () =>
            {
                EnsureRolled();
                int i = deck.FindIndex(c => c.Id == Rolled);
                deck[i] = deck[i] with { RollType = rnd.Next(1, 4), RollRider = rnd.Next(1, 4) };
            }),
            // Nothing the signature holds: the table must not move with any of these.
            ("cost", () => Each(c => c with { Cost = c.Cost + 1 })),
            ("level", () => Each(c => c with { Level = c.Level + 1 })),
            ("gains block", () => Each(c => c with { GainsBlock = !c.GainsBlock })),
            ("extra keyword", () => Each(c => c with { Retain = !c.Retain })),
            ("extra var", () => Each(c => c with { EnergyVar = !c.EnergyVar })),
            ("act and floor", () => (act, floor) = (rnd.Next(1, 4), rnd.Next(1, 50))),
            ("player", () => player = new object()),
            ("character", () => character = character == "IRONCLAD" ? "SILENT" : "IRONCLAD"),
            ("nothing", () => { }),
        ];

        Hover();
        List<string> stale = [], wrongCount = [];
        HashSet<string> outputs = [];
        Dictionary<string, int> moved = [];
        int hits = 0;
        for (int round = 0; round < 600; round++)
        {
            var (name, change) = round < changes.Length ? changes[round] : Any(changes);
            if (deck.Count < 2) deck.Add(NewCard());
            var before = Inputs();
            string freshBefore = Fresh(table).ToJsonString();
            change();
            bool changed = !before.Equals(Inputs());
            int was = cache.Rebuilds;
            JsonObject got = Hover();
            if (cache.Rebuilds - was != (changed ? 1 : 0)) wrongCount.Add($"{round} {name}: {cache.Rebuilds - was} rebuilds");
            if (!JsonNode.DeepEquals(got, Fresh(table))) stale.Add($"{round} {name}");
            if (Fresh(table).ToJsonString() != freshBefore) moved[name] = moved.GetValueOrDefault(name) + 1;
            // Repeated hovers, each reading the table as the tip does.
            was = cache.Rebuilds;
            for (int i = 0; i < 3; i++)
            {
                SynergyItem hovered = Item(deck[rnd.Next(deck.Count)]);
                Synergy.Of(Hover(), character, hovered, deck.Select(Item).ToList());
                hits++;
            }
            if (cache.Rebuilds != was) wrongCount.Add($"{round} {name}: an unchanged run was made again");
            if (!JsonNode.DeepEquals(Hover(), Fresh(table))) stale.Add($"{round} {name} after hovers");
            outputs.Add(Hover().ToJsonString());
        }
        Check($"the cached table is the freshly made one after every change{(stale.Count == 0 ? "" : " (" + string.Join("; ", stale.Take(5)) + ")")}", stale.Count == 0);
        Check($"a change makes it once and {hits} unchanged hovers make nothing{(wrongCount.Count == 0 ? "" : " (" + string.Join("; ", wrongCount.Take(5)) + ")")}",
            wrongCount.Count == 0 && made == cache.Rebuilds);
        Check($"the changes reach the table ({outputs.Count} different tables; roll moved it {moved.GetValueOrDefault("roll")} times, upgrade {moved.GetValueOrDefault("upgrade")})",
            outputs.Count > 8 && moved.GetValueOrDefault("roll") > 0 && moved.GetValueOrDefault("upgrade") > 0);
        Check("each solves lists change is another object", !listsKept && pairs.Count > 0);

        advice = new object();
        int kept = cache.Rebuilds, runs = 0;
        cache.Begin();
        foreach (Card c in deck) cache.Cards.Add(Signature(c));
        foreach (string r in relics) cache.Relics.Add(r);
        JsonObject Fail(JsonObject t)
        {
            runs++;
            throw new InvalidOperationException("x");
        }
        for (int i = 0; i < 2; i++)
            try
            {
                cache.Get(table, lists, advice, player, character, Fail);
            }
            catch (InvalidOperationException)
            {
            }
        Check("a failed make keeps nothing: the same key makes again", runs == 2 && cache.Rebuilds == kept);
        int after = made;
        Hover();
        Check("and the next hover keeps what it makes", cache.Rebuilds == kept + 1 && made == after + 1);

        cache.Clear();
        after = made;
        Hover();
        Check("after Clear the table is made again", made == after + 1);

        Console.WriteLine(ok ? "hover-cache: all passed" : "hover-cache: FAILED");
        return ok ? 0 : 1;
    }
}
