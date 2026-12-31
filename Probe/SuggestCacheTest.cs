using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// The suggestion screens' caches (<see cref="JobGate.Effective"/>'s answer per run): over deterministic random decks and shops
/// the cached answers are the uncached ones, a planted stale answer is seen, and one screen open costs no more table copies than its
/// limit, which an open with the caches off breaks. The synergy tables are made from the real (item, made tag) pairs.
/// </summary>
public static class SuggestCacheTest
{
    private static readonly string[] Characters = ["IRONCLAD", "SILENT", "DEFECT", "NECROBINDER", "REGENT", "FOOL"];
    private static readonly string[] Types = ["Attack", "Skill", "Power"];
    private static readonly string[] Rarities = ["Basic", "Common", "Uncommon", "Rare"];

    private sealed record Case(RunFacts Run, List<CardFacts> Deck, List<CardFacts> Offered, int Gold);

    private static void Cache(bool on) => JobGate.Uncached = !on;

    private static JsonObject Table(Random rnd, Dictionary<string, IReadOnlyList<string>> pairs)
    {
        List<string> tags = pairs.Values.SelectMany(t => t).Distinct().Order(StringComparer.Ordinal).ToList();
        JsonArray Arr(IEnumerable<string> words) => new(words.Select(w => (JsonNode?)w).ToArray());
        JsonObject cards = [], relics = [];
        foreach ((string id, IReadOnlyList<string> makes) in pairs.OrderBy(p => p.Key, StringComparer.Ordinal))
            (id.StartsWith("RELIC.", StringComparison.Ordinal) ? relics : cards)[id] =
                new JsonArray(Arr(makes), Arr(Enumerable.Range(0, rnd.Next(3)).Select(_ => tags[rnd.Next(tags.Count)]).Distinct()));
        return new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = cards, ["relics"] = relics } };
    }

    private static CardFacts Card(Random rnd, string id)
    {
        Dictionary<string, int> vars = [];
        if (rnd.Next(4) == 0) vars["Cards"] = 1;
        if (rnd.Next(6) == 0) vars["Energy"] = 1;
        return new(new SynergyItem(id, id["CARD.".Length..], Upgraded: rnd.Next(3) == 0), id["CARD.".Length..], Types[rnd.Next(3)],
            Rarities[rnd.Next(4)], false, rnd.Next(4), -1, rnd.Next(3) == 0, false, false,
            rnd.Next(5) == 0 ? new HashSet<string> { "Exhaust" } : new HashSet<string>(), vars);
    }

    private static Case Make(int seed, Dictionary<string, IReadOnlyList<string>> pairs, JsonObject table, int minDeck = 5, int maxDeck = 40)
    {
        Random rnd = new(seed);
        string[] cards = pairs.Keys.Where(k => k.StartsWith("CARD.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        string[] relics = pairs.Keys.Where(k => k.StartsWith("RELIC.", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToArray();
        // A smaller pool per case, so copies and links happen.
        string[] pool = Enumerable.Range(0, 60).Select(_ => cards[rnd.Next(cards.Length)]).ToArray();
        List<CardFacts> deck = Enumerable.Range(0, rnd.Next(minDeck, maxDeck)).Select(_ => Card(rnd, pool[rnd.Next(pool.Length)])).ToList();
        List<CardFacts> offered = Enumerable.Range(0, 7).Select(_ => Card(rnd, pool[rnd.Next(pool.Length)])).ToList();
        List<SynergyItem> held = Enumerable.Range(0, rnd.Next(1, 12)).Select(_ => relics[rnd.Next(relics.Length)]).Distinct()
            .Select(r => new SynergyItem(r, r["RELIC.".Length..], Relic: true)).ToList();
        int act = rnd.Next(1, 4);
        return new(new(Characters[seed % Characters.Length], 3, act, act * 14, 10, deck, held, table, Rules.Solves, null, null, null,
            rnd.Next(3, 5)), deck, offered, rnd.Next(100, 900));
    }

    /// <summary>A card reward open, as the card patch runs it: the judge, the bars and the size rule.</summary>
    private static string CardOpen(Case c, RunFacts run)
    {
        List<CardFacts> offered = c.Offered.Take(3).ToList();
        IReadOnlyList<CardReasons> judged = CardJudge.Judge(run, offered);
        var why = CardJudge.BarredWhy(offered, run.Deck.Select(x => x.Id), run.Deck, judged, run);
        return JsonSerializer.Serialize(judged) + string.Join(",", why.OrderBy(p => p.Key)) + CardJudge.SizeSkip(run);
    }

    /// <summary>A shop open: a second run object for the removal line, then the gold limit, the bars and the size rule.</summary>
    private static string ShopOpen(Case c, RunFacts run)
    {
        IReadOnlyList<CardReasons> judged = CardJudge.Judge(run, c.Offered);
        bool block = CardJudge.Solved(run with { }).Block;
        ShopBudgetResult budget = ShopBudget.Apply(run, c.Offered, judged, c.Offered.Select((_, i) => new ShopRow(40 + i * 15, false)).ToList(),
            c.Gold, 75);
        var why = CardJudge.BarredWhy(c.Offered, run.Deck.Select(x => x.Id), run.Deck, budget.Cards, run);
        return JsonSerializer.Serialize(judged) + block + JsonSerializer.Serialize(budget) + string.Join(",", why.OrderBy(p => p.Key)) +
               CardJudge.SizeSkip(run) + string.Join(",", c.Offered.Select(o => CardJudge.Unplayable(run, o)));
    }

    private static string Both(Case c) => CardOpen(c, c.Run) + ShopOpen(c, c.Run);

    private static string Reference(Case c)
    {
        Cache(false);
        // A copy of the table and of the run: nothing kept can answer for them.
        string said = Both(c with { Run = c.Run with { Table = (JsonObject)c.Run.Table!.DeepClone() } });
        Cache(true);
        return said;
    }

    public static void Run(Action<string, bool> check)
    {
        Rules.Use(null);
        Dictionary<string, IReadOnlyList<string>> pairs = SourceGateTest.FixturePairs();
        try
        {
            Same(check, pairs);
            Stale(check, pairs);
            Cost(check, pairs);
        }
        finally { Cache(true); }
    }

    private static void Same(Action<string, bool> check, Dictionary<string, IReadOnlyList<string>> pairs)
    {
        const int cases = 300;
        List<int> wrong = [], changedTable = [], changedState = [];
        long copied = SourceGate.Copies;
        for (int i = 0; i < cases; i++)
        {
            Case c = Make(i, pairs, Table(new(i), pairs));
            string want = Reference(c);
            if (Both(c) != want || Both(c) != want) wrong.Add(i);
            // The same deck over another table (a new snapshot).
            Case other = c with { Run = c.Run with { Table = Table(new(i + 10_000), pairs) } };
            if (Both(other) != Reference(other)) changedTable.Add(i);
            // The same run object after its deck changed under it.
            c.Deck.Add(c.Offered[0]);
            c.Deck.RemoveAt(0);
            if (Both(c) != Reference(c)) changedState.Add(i);
        }
        Console.WriteLine($"  suggestion caches: {cases} random decks and shops, {SourceGate.Copies - copied} table copies");
        check($"suggestion caches: cached and uncached answers are identical over {cases} random decks and shops (cold and warm)", wrong.Count == 0);
        check("suggestion caches: the same deck over a changed table answers as uncached", changedTable.Count == 0);
        check("suggestion caches: a run whose deck changed between calls answers as uncached", changedState.Count == 0);
    }

    private static void Stale(Action<string, bool> check, Dictionary<string, IReadOnlyList<string>> pairs)
    {
        int seen = 0;
        for (int i = 0; i < 50; i++)
        {
            JsonObject table = Table(new(i), pairs);
            Case c = Make(i, pairs, table), from = Make(i + 1, pairs, table);
            string want = Reference(c);
            JobGate.Keep(c.Run, JobGate.Effective(from.Run));
            if (Both(c) != want) seen++;
        }
        check($"suggestion caches: the comparison fails on a planted stale gate answer ({seen} of 50 differ)", seen > 25);

        Case one = Make(3, pairs, Table(new(3), pairs));
        RunFacts gated = JobGate.Effective(one.Run);
        check("suggestion caches: a run is gated once, a changed advice file gates it again, and the shared answer refuses a write",
            ReferenceEquals(JobGate.Effective(one.Run), gated) && Regated(one.Run, gated) &&
            gated.Deck is not List<CardFacts> && Throws(() => ((IList<CardFacts>)gated.Deck).Clear()) &&
            Throws(() => ((ICollection<string>)gated.Usable!).Add("CARD.X")));
    }

    private static bool Regated(RunFacts run, RunFacts was)
    {
        Rules.Use(AdviceFile.Empty());
        bool again = !ReferenceEquals(JobGate.Effective(run), was);
        Rules.Use(null);
        return again;
    }

    private static bool Throws(Action write)
    {
        try { write(); return false; }
        catch (NotSupportedException) { return true; }
    }

    private static long[] Spent(Action open)
    {
        long copies = SourceGate.Copies;
        open();
        return [SourceGate.Copies - copies];
    }

    private static void Cost(Action<string, bool> check, Dictionary<string, IReadOnlyList<string>> pairs)
    {
        // A fixed big deck whose gate drops tags (so it copies the table) and whose shop runs the second pass.
        const int seed = 11;
        foreach ((string screen, Func<Case, RunFacts, string> open, long copyLimit) in
                 new (string, Func<Case, RunFacts, string>, long)[] { ("card reward", CardOpen, 1), ("shop", ShopOpen, 12) })
        {
            long[] Measure(bool cached)
            {
                Case c = Make(seed, pairs, Table(new(seed), pairs), 60, 61);
                Cache(cached);
                long[] spent = Spent(() => open(c, c.Run with { }));
                Cache(true);
                return spent;
            }
            long[] on = Measure(true), off = Measure(false);
            bool Within(long[] spent) => spent[0] <= copyLimit;
            Console.WriteLine($"  {screen} open: table copies {off[0]} uncached, {on[0]} cached (limit {copyLimit})");
            check($"cost limit: a {screen} open copies the table at most {copyLimit} times, and copies it at all", Within(on) && on[0] > 0);
            check($"cost limit: a {screen} open with the caches off breaks the limit", !Within(off));
        }
    }
}
