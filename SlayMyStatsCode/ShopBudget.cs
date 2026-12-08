namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One stocked card of the shop: what it costs now (<c>MerchantEntry.Cost</c>, a sale already taken off) and whether it is
/// on sale (<c>MerchantCardEntry.IsOnSale</c>). A sale never marks a card; it only lowers the cost.</summary>
public sealed record ShopRow(int Cost, bool OnSale);

/// <summary>What the budget left of a shop screen: the rows as they are marked now, whether the card removal line stays, and one note
/// per row for the probe's replay ("", "dropped: budget", "bought with X").</summary>
public sealed record ShopBudgetResult(IReadOnlyList<CardReasons> Cards, bool Removal, IReadOnlyList<string> Notes);

/// <summary>
/// The shop's gold limit on the marks (owner, 2026-12-07: a shop screen suggested more than the player could afford). The marked
/// buys, cards and the removal line, must be affordable together: the combination with the highest total benefit within the gold
/// is kept, ties going to the lower total cost. A sale never creates a mark. Then an offered card that is not marked alone but
/// links to a kept one (or, for a card too dear in energy, is made playable by a kept energy card) is marked too when the gold
/// that is left covers it. No Godot or game code, so the probe replays it.
/// </summary>
public static class ShopBudget
{
    /// <summary>Benefit of a marked card, by how it earned its mark (the rules' own order: a live need first, then a card that is
    /// strong or the pick model's, then a pairing alone). Draft numbers.</summary>
    public static int Benefit(CardReasons r) => r.State switch
    {
        PickState.Need => 3,
        PickState.Strong or PickState.ThinStrong or PickState.Data => 2,
        PickState.PaysOff => 1,
        _ => 0,
    };

    /// <summary>Benefit of the removal line (a Curse or a Strike that is the weakest card). Draft number.</summary>
    public const int RemovalBenefit = 2;

    /// <param name="run">The run as the rules read it.</param>
    /// <param name="offered">The shop's cards, in order.</param>
    /// <param name="judged">What the rules said of each card alone (<see cref="CardJudge.Judge"/>).</param>
    /// <param name="rows">Each card's cost and sale flag, same order.</param>
    /// <param name="gold">The player's gold.</param>
    /// <param name="removalCost">The removal's cost when a removal line is on offer (<see cref="ShopRules.Advise"/> gave one); else null.</param>
    public static ShopBudgetResult Apply(RunFacts run, IReadOnlyList<CardFacts> offered, IReadOnlyList<CardReasons> judged,
        IReadOnlyList<ShopRow> rows, int gold, int? removalCost)
    {
        int n = offered.Count;
        List<int> marked = Enumerable.Range(0, n).Where(i => judged[i].Green).ToList();
        // Candidates: the marked cards the player can pay for alone, and the removal as one more item at index n.
        List<int> items = marked.Where(i => rows[i].Cost <= gold).ToList();
        if (removalCost is { } rc && rc <= gold) items.Add(n);
        int Cost(int i) => i == n ? removalCost!.Value : rows[i].Cost;
        int Gain(int i) => i == n ? ShopBudget.RemovalBenefit : Benefit(judged[i]);

        // Every combination (a shop holds at most a dozen stocked cards): most benefit, then least gold, then the earlier rows.
        int bestMask = 0, bestBenefit = 0, bestCost = 0;
        for (int mask = 1; mask < 1 << items.Count; mask++)
        {
            int benefit = 0, cost = 0;
            for (int b = 0; b < items.Count; b++)
                if ((mask & 1 << b) != 0) { benefit += Gain(items[b]); cost += Cost(items[b]); }
            if (cost > gold) continue;
            if (benefit > bestBenefit || (benefit == bestBenefit && cost < bestCost)) (bestMask, bestBenefit, bestCost) = (mask, benefit, cost);
        }
        HashSet<int> kept = Enumerable.Range(0, items.Count).Where(b => (bestMask & 1 << b) != 0).Select(b => items[b]).ToHashSet();
        bool removal = kept.Contains(n);

        List<CardReasons> result = [.. judged];
        string[] notes = new string[n];
        Array.Fill(notes, "");
        foreach (int i in marked.Where(i => !kept.Contains(i)))
        {
            result[i] = new(judged[i].Name, [], []);
            notes[i] = "dropped: gold";
        }
        // A card the player cannot pay for at all gets no outline and no line, whatever the rules said (owner, 2026-12-05).
        for (int i = 0; i < n; i++)
            if (rows[i].Cost > gold)
            {
                result[i] = new(judged[i].Name, [], []);
                notes[i] = "too dear";
            }

        // A card the rules do not mark alone, marked with a kept card bought too: the second pass, in shop order.
        int left = gold - bestCost;
        for (int b = 0; b < n; b++)
        {
            if (judged[b].Green || rows[b].Cost > left) continue;
            foreach (int a in kept.Where(k => k < n && k != b))
            {
                List<CardFacts> deck2 = [.. run.Deck, offered[a]];
                RunFacts run2 = run with { Deck = deck2 };
                CardReasons r = CardJudge.Judge(run2, [offered[b]])[0];
                if (!r.Green || CardJudge.Barred([offered[b]], deck2.Select(c => c.Id), deck2, [r], run2).Count > 0) continue;
                // Only what the kept card changes: a pairing that names it, or a card it makes playable.
                bool pairs = r.With.Contains(offered[a].Name);
                bool playable = CardJudge.Unplayable(run, offered[b]) && !CardJudge.Unplayable(run, offered[b], [offered[a]]);
                // Or a job of the card the deck did not meet before (JobGate): the kept card, marked on its own, supplies it.
                bool enables = JobGate.Enables(run, offered[b], offered[a]);
                if (!pairs && !playable && !enables) continue;
                result[b] = r;
                notes[b] = "bought with " + offered[a].Name;
                left -= rows[b].Cost;
                break;
            }
        }
        return new(result, removal, notes);
    }
}
