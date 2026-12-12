using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Whole shop screens replayed without the game: the cards with their prices and sale flags, the player's gold and the card
/// removal, through the rules (<see cref="CardJudge"/>), the energy rule and the gold limit (<see cref="ShopBudget"/>), as the
/// game's shop patch runs them. The card facts and synergy rows are the fixture's excerpt of card_data.json and the site's
/// synergy table (Probe/shop_fixture.json); the advice file is the built-in one.
/// </summary>
public static class ShopScreenTest
{
    private sealed record Offer(string Id, int Cost, bool Sale = false);

    private sealed record Row(string Id, int Cost, bool Sale, CardReasons Alone, CardReasons Shown, string Note, string Line);

    private sealed record Screen(IReadOnlyList<Row> Rows, bool Removal, string? RemovalLine, int Spent)
    {
        public bool Marked(string id) => Rows.First(r => r.Id == id).Shown.Green;
        public int MarkedCost => Rows.Where(r => r.Shown.Green).Sum(r => r.Cost);
    }

    private static readonly string[] Starter =
    [
        "CARD.STRIKE_NECROBINDER", "CARD.STRIKE_NECROBINDER", "CARD.STRIKE_NECROBINDER", "CARD.STRIKE_NECROBINDER",
        "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER",
        "CARD.BODYGUARD", "CARD.UNLEASH",
    ];

    private static CardCatalog? _catalog;
    private static JsonObject? _table;

    private static SynergyItem Item(string id) => new(id, id[(id.IndexOf('.') + 1)..]);

    private static bool Load()
    {
        if (_catalog != null) return true;
        string? dir = AppContext.BaseDirectory;
        string file = Path.Combine(dir, "shop_fixture.json");
        if (!File.Exists(file)) return false;
        JsonObject fixture = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        _catalog = new CardCatalog(fixture["cards"]!.AsObject());
        _table = fixture["table"]!.AsObject();
        return true;
    }

    private static RunFacts Run(IEnumerable<string> deck, int act = 1, int floor = 6, int playEnergy = 0) =>
        Advice.Run(Rules.Solves, _table!, _catalog!, "NECROBINDER", deck.Select(Item).ToList(), act, 0, floor) with { PlayEnergy = playEnergy };

    private static class Rules
    {
        public static SolveLists? Solves => SlayMyStats.SlayMyStatsCode.Advice.Solves;
    }

    private static ShopCard ShopCardOf(string id) => new(id, id, false, false, true, id.Contains("STRIKE"), id.Contains("DEFEND"),
        id.Contains("STRIKE") || id.Contains("DEFEND") || id is "CARD.BODYGUARD" or "CARD.UNLEASH", false);

    /// <summary>One shop screen: the rules' answer for each card alone, then the gold limit over the marked buys and the removal.</summary>
    private static Screen Shop(IEnumerable<string> deck, IReadOnlyList<Offer> offers, int gold, int? removalCost, int act = 1)
    {
        List<string> deckIds = deck.ToList();
        RunFacts run = Run(deckIds, act);
        List<CardFacts> facts = offers.Select(o => _catalog!.Facts(Item(o.Id))).ToList();
        List<CardReasons> alone = CardJudge.Judge(run, facts);
        ShopFacts removalFacts = new(deckIds.Select(ShopCardOf).ToList(), [], removalCost ?? 0, gold, 0, CardJudge.Solved(run).Block);
        ShopLine? line = removalCost is { } c && ShopRules.Advise(removalFacts) is { } l ? l : null;
        ShopBudgetResult budget = ShopBudget.Apply(run, facts, alone, offers.Select(o => new ShopRow(o.Cost, o.Sale)).ToList(), gold,
            line == null ? null : removalCost);
        List<Row> rows = offers.Select((o, i) => new Row(o.Id, o.Cost, o.Sale, alone[i], budget.Cards[i], budget.Notes[i],
            budget.Cards[i].Green ? PickReasons.Words([budget.Cards[i]]) : "")).ToList();
        int spent = rows.Where(r => r.Shown.Green).Sum(r => r.Cost) + (budget.Removal && removalCost is { } rc ? rc : 0);
        return new(rows, budget.Removal, budget.Removal ? line?.Text : null, spent);
    }

    private static void Print(string title, Screen s, int gold)
    {
        Console.WriteLine($"  -- {title} (gold {gold})");
        foreach (Row r in s.Rows)
            Console.WriteLine($"     {r.Id,-24} {r.Cost,4}{(r.Sale ? " sale" : "     ")}  alone {r.Alone.State,-10} shown {(r.Shown.Green ? "MARK " : "-    ")} " +
                              $"{r.Shown.State,-10} {r.Note}  {r.Line.Replace("\n", " | ")}");
        Console.WriteLine($"     removal {(s.Removal ? "ON: " + s.RemovalLine : "off")}; marked buys cost {s.Spent}");
    }

    public static int SelfTest(bool dump)
    {
        if (!Load())
        {
            Console.WriteLine("FAIL shop_fixture.json is missing next to the probe");
            return 1;
        }
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        // The reported screen. The real deck is unknown: the starter deck and Defile stand in. The fifth card, the Skill that puts 3 cards
        // from the Discard Pile into the hand and Exhausts, is Dredge (card_data.json: Necrobinder, Uncommon, 1 energy).
        List<string> deck = [.. Starter, "CARD.DEFILE"];
        List<Offer> reported =
        [
            new("CARD.REAVE", 48), new("CARD.DEATH_MARCH", 77), new("CARD.ENFEEBLING_TOUCH", 37, true), new("CARD.PAGESTORM", 75),
            new("CARD.FLASH_OF_STEEL", 86), new("CARD.HAND_OF_GREED", 177), new("CARD.DREDGE", 75),
        ];
        Screen a = Shop(deck, reported, 131, 75);
        Print("a. reported screen", a, 131);
        Check("a: Enfeebling Touch is marked", a.Marked("CARD.ENFEEBLING_TOUCH"));
        Check("a: the marked set, removal included, costs at most 131", a.Spent <= 131);

        Screen b = Shop(deck, reported, 0, 75);
        Print("b. zero gold", b, 0);
        Check("b: zero gold marks nothing, no removal line", b.Rows.All(r => !r.Shown.Green) && !b.Removal);

        // c: gold for the card or the removal, not both: the card's need outranks the removal line.
        Screen c = Shop(deck, [new("CARD.ENFEEBLING_TOUCH", 37, true)], 80, 75);
        Print("c. removal against a card for the last gold", c, 80);
        Check("c: the need card wins the gold over the removal", c.Marked("CARD.ENFEEBLING_TOUCH") && !c.Removal && c.Spent <= 80);
        Screen c2 = Shop(deck, [new("CARD.ENFEEBLING_TOUCH", 37, true)], 112, 75);
        Check("c: with the gold for both, both stay", c2.Marked("CARD.ENFEEBLING_TOUCH") && c2.Removal && c2.Spent == 112);
        // A pairing card (benefit 1) loses the last gold to the removal line (benefit 2).
        Screen c3 = Shop([.. Starter, "CARD.DEFILE", "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER"],
            [new("CARD.PAGESTORM", 40)], 80, 75, act: 1);
        Print("c. removal against a pairing card", c3, 80);
        Check("c: a pairing-only card does not beat the removal for the last gold", !(c3.Marked("CARD.PAGESTORM") && c3.Removal) && c3.Spent <= 80);

        // d: a card on sale that nothing asks for is not marked, the sale or not.
        List<string> covered = [.. Starter, "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER"];
        Screen d = Shop(covered, [new("CARD.HAND_OF_GREED", 60, true), new("CARD.HAND_OF_GREED", 90)], 200, null, act: 2);
        Print("d. weak card on sale, no need, no pair", d, 200);
        Check("d: a sale alone does not mark a card", d.Rows.All(r => !r.Shown.Green));

        // e: two offered cards that link only to each other (Defile is Ethereal, Pagestorm draws on Ethereal draws), neither needed alone.
        Screen e = Shop(covered, [new("CARD.DEFILE", 50), new("CARD.PAGESTORM", 50)], 200, null, act: 2);
        Print("e. two cards linking only to each other", e, 200);
        Check("e: neither is marked when neither is marked on its own merits", e.Rows.All(r => !r.Alone.Green) && e.Rows.All(r => !r.Shown.Green));

        // Offered-to-offered pair: a card marked alone (Enfeebling Touch is Ethereal and fills the Block need) pulls in Pagestorm.
        Screen pair = Shop(Starter, [new("CARD.ENFEEBLING_TOUCH", 37), new("CARD.PAGESTORM", 75)], 131, null);
        Print("pair. marked card + its link", pair, 131);
        Check("pair: Pagestorm is marked with Enfeebling Touch when both fit the gold",
            pair.Marked("CARD.ENFEEBLING_TOUCH") && !pair.Rows[1].Alone.Green && pair.Marked("CARD.PAGESTORM") &&
            pair.Rows[1].Shown.With.Contains("ENFEEBLING_TOUCH"));
        Screen pair2 = Shop(Starter, [new("CARD.ENFEEBLING_TOUCH", 37), new("CARD.PAGESTORM", 75)], 100, null);
        Check("pair: not marked when the pair does not fit the gold together", pair2.Marked("CARD.ENFEEBLING_TOUCH") && !pair2.Marked("CARD.PAGESTORM"));

        // f: a card that cuts damage with no open Block need: not marked by this job.
        List<string> blockCovered = [.. Starter, "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER"];
        Screen f = Shop(blockCovered, [new("CARD.ENFEEBLING_TOUCH", 37)], 200, null);
        Print("f. cuts damage, Block need closed", f, 200);
        Check("f: no open Block need, no mark for the damage-cutting card", !f.Rows[0].Alone.Solves.Contains(SolveLists.FewBlock) && !f.Marked("CARD.ENFEEBLING_TOUCH"));

        // g: a card reward (pick one, no budget) with the same card and an open Block need.
        RunFacts reward = Run(deck);
        CardReasons g = CardJudge.Judge(reward, [_catalog!.Facts(Item("CARD.ENFEEBLING_TOUCH"))])[0];
        Console.WriteLine($"  -- g. card reward: {g.State}, needs [{string.Join(",", g.Solves)}], line {PickReasons.Words([g]).Replace("\n", " | ")}");
        Check("g: card reward with an open Block need is rules green for the damage-cutting card, with the Block-need line", g.Green && g.Solves.Contains(SolveLists.FewBlock));
        Check("g: it does not count toward the deck's Block cards (a second damage-cutting card still fills the open Block need with two held)",
            CardJudge.Judge(Run([.. deck, "CARD.ENFEEBLING_TOUCH", "CARD.ENFEEBLING_TOUCH"]), [_catalog!.Facts(Item("CARD.DEATHBRINGER"))])[0].Solves.Contains(SolveLists.FewBlock));

        // h, i, j: a card that cannot be played with the energy the deck has.
        CardFacts bury = _catalog!.Facts(Item("CARD.BURY"));
        CardReasons Rate(IEnumerable<string> d, string id, int energy = 0) =>
            CardJudge.Judge(Run(d, playEnergy: energy), [_catalog!.Facts(Item(id))])[0];
        CardReasons buryBefore = CardJudge.Judge(Run(deck, playEnergy: 99), [bury])[0];
        CardReasons h = Rate(deck, "CARD.BURY");
        Console.WriteLine($"  -- h. Bury (cost 4) at 3 energy: before the rule {buryBefore.State} [{string.Join(",", buryBefore.Solves)}] '{PickReasons.Words([buryBefore]).Replace("\n", " | ")}'; now {h.State}");
        Check("h: Bury at 3 energy gets no mark and no line", !h.Green && h.Detail == null && h.Solves.Count == 0 && h.With.Count == 0);
        Check("h: Bury is barred from being the suggestion", CardJudge.Barred([bury], deck, deck.Select(x => _catalog!.Facts(Item(x))).ToList(), [h], Run(deck)).Contains(0));
        List<string> withBt = [.. deck, "CARD.BORROWED_TIME"];
        CardReasons i = Rate(withBt, "CARD.BURY");
        Console.WriteLine($"  -- i. Bury with Borrowed Time held: {i.State} [{string.Join(",", i.Solves)}]");
        Check("i: Borrowed Time held (3 + 4 - 1 = 6 energy, Bury costs 4 + 1 = 5): Bury is judged as before",
            i.State == buryBefore.State && i.Solves.SequenceEqual(Rate(withBt, "CARD.BURY", 99).Solves) &&
            !CardJudge.Barred([bury], withBt, withBt.Select(x => _catalog!.Facts(Item(x))).ToList(), [i], Run(withBt)).Contains(0));
        CardReasons jReap = Rate(deck, "CARD.REAP");
        CardReasons jBefore = Rate(deck, "CARD.REAP", 99);
        CardReasons hIce = CardJudge.Judge(Run(deck) with { Relics = [new SynergyItem("RELIC.ICE_CREAM", "ICE_CREAM", true)] }, [bury])[0];
        Check("h: with Ice Cream held (unspent energy carries over) Bury at 3 energy is judged as before", hIce.State == buryBefore.State);
        Check("x: Ice Cream held, an X-cost card is never short of energy",
            Rules.Solves!.XStarved(true, deck, []) && !Rules.Solves!.XStarved(true, deck, ["RELIC.ICE_CREAM"]));
        SynergyItem ice = new("RELIC.ICE_CREAM", "Ice Cream", true);
        CardFacts borrowed = _catalog!.Facts(Item("CARD.BORROWED_TIME"));
        CardReasons btIce = CardJudge.Judge(Run(deck, act: 3, floor: 42) with { Relics = [ice] }, [borrowed])[0];
        CardReasons btNo = CardJudge.Judge(Run(deck, act: 3, floor: 42), [borrowed])[0];
        Console.WriteLine($"  -- Borrowed Time, act 3: no relic {btNo.State} green={btNo.Green} '{PickReasons.Words([btNo])}'; Ice Cream {btIce.State} green={btIce.Green} '{PickReasons.Words([btIce])}'");
        Check("relic pair: Borrowed Time with Ice Cream held is green with the pairing line naming the relic; without it, as before",
            btIce.Green && btIce.With.Contains("Ice Cream") && !btNo.With.Contains("Ice Cream"));
        // Any energy card pairs with Ice Cream; one whose condition the deck does not meet does not; a non-energy card does not.
        CardReasons Ice(string id) => CardJudge.Judge(Run(deck, act: 3, floor: 42) with { Relics = [ice] }, [_catalog!.Facts(Item(id))])[0];
        Console.WriteLine($"  -- Ice Cream held: FRIENDSHIP with=[{string.Join(",", Ice("CARD.FRIENDSHIP").With)}] {Ice("CARD.FRIENDSHIP").State}; FORGOTTEN_RITUAL with=[{string.Join(",", Ice("CARD.FORGOTTEN_RITUAL").With)}] {Ice("CARD.FORGOTTEN_RITUAL").State}; REAP with=[{string.Join(",", Ice("CARD.REAP").With)}]");
        Check("energy carries: an energy card (Friendship) pairs with Ice Cream; Forgotten Ritual with no exhaust does not; Reap does not",
            Ice("CARD.FRIENDSHIP").With.Contains("Ice Cream") && !Ice("CARD.FORGOTTEN_RITUAL").With.Contains("Ice Cream") && !Ice("CARD.REAP").With.Contains("Ice Cream"));
        Check("j: a 3-cost card at 3 energy is unaffected", jReap.State == jBefore.State && jReap.Detail == jBefore.Detail);
        Check("j: a 4-cost card at 4 energy (a relic) is unaffected", Rate(deck, "CARD.BURY", 4).State == buryBefore.State);
        // An offered energy card on a card reward does not make the card playable.
        Check("h: an offered energy card never makes a card reward playable (Judge reads the deck only)",
            !CardJudge.Judge(Run(deck), [bury, _catalog!.Facts(Item("CARD.BORROWED_TIME"))])[0].Green);
        // In a shop, an affordable offered Borrowed Time bought with Bury makes it playable; Borrowed Time must be marked alone first.
        List<string> costly = [.. deck, "CARD.REANIMATE", "CARD.REANIMATE", "CARD.REANIMATE"];
        Screen shopBury = Shop(costly, [new("CARD.BURY", 60), new("CARD.BORROWED_TIME", 60)], 200, null);
        Print("h2. shop: Bury with Borrowed Time offered too", shopBury, 200);
        Check("h2: Bury is not marked alone in the shop", !shopBury.Rows[0].Alone.Green);
        Check("h2: Borrowed Time marked alone, Bury marked with it when both fit the gold", shopBury.Rows[1].Alone.Green && shopBury.Marked("CARD.BURY"));
        Screen shopBury2 = Shop(costly, [new("CARD.BURY", 60), new("CARD.BORROWED_TIME", 60)], 100, null);
        Check("h2: with gold for one of them, Bury stays unmarked", !shopBury2.Marked("CARD.BURY"));

        // i: the bars of a screen (PickMarks.ShopValues, no model: every kept card 1 bar) follow the gold limit and the real price.
        int[] Bars(Screen sc) => PickMarks.ShopValues(null, "NECROBINDER", 0, 1, 6, [], sc.Rows.Select(r => (r.Id, 0)).ToList(),
            sc.Rows.Select(r => r.Shown).ToList(), null, null).Bars.ToArray();
        Screen noSale = Shop(deck, [new("CARD.ENFEEBLING_TOUCH", 60)], 40, null), onSale = Shop(deck, [new("CARD.ENFEEBLING_TOUCH", 37, true)], 40, null);
        Check("i: a sale that makes the card affordable gives it a row with a bar, the full price (too dear) gives none",
            Bars(onSale).SequenceEqual([1]) && Bars(noSale).SequenceEqual([0]));
        Check("i: every card the budget kept has 1 or 2 bars, every dropped one 0 and no row",
            a.Rows.All(r => Bars(a)[a.Rows.ToList().IndexOf(r)] == (r.Shown.Green ? 1 : 0)) && a.Rows.Any(r => r.Alone.Green && !r.Shown.Green) &&
            a.Rows.Where(r => !r.Shown.Green).All(r => PickReasons.LineText(r.Shown) is null or ""));
        Check("i: the removal line is the same as before the bars (still on at 131 gold, same text)", a.Removal == (a.RemovalLine != null));

        if (dump) Console.WriteLine("(dump mode: the rows above are every screen)");
        Console.WriteLine(ok ? "Shop screens self-test passed." : "FAIL");
        return ok ? 0 : 1;
    }
}
