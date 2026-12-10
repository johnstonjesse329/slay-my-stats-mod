using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the job conditions (<see cref="JobConditions"/>, <see cref="JobGate"/>): a card on a "solves" list only
/// counts for that job once the deck meets what the card's game code needs (owner, 2026-12-07, Forgotten Ritual with no exhaust in
/// the deck). Part of "advice". Needs no game or network; reads the advice file built into the probe.</summary>
public static class JobGateTest
{
    private static CardFacts F(string id, string type = "Attack", int cost = 1, string rarity = "Common", bool exhaust = false,
        Dictionary<string, int>? vars = null, bool block = false) =>
        new(new SynergyItem(id, id.Replace("CARD.", "")), id.Replace("CARD.", ""), type, rarity, false, cost, -1, block, false, false,
            exhaust ? new HashSet<string> { "Exhaust" } : new HashSet<string>(), vars ?? []);

    /// <summary>A synergy table where each listed card makes the given tags.</summary>
    private static JsonObject Table(params (string Id, string Tag)[] makes)
    {
        JsonObject cards = [];
        foreach ((string id, string tag) in makes) cards[id] = new JsonArray(new JsonArray(tag), new JsonArray());
        return new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = cards, ["relics"] = new JsonObject() } };
    }

    /// <summary>An Ironclad starter deck (5 Strikes, 4 Defends, Bash) plus 4 more cards costing 2, so 5 cards cost 2 or more.</summary>
    private static List<CardFacts> Starter() =>
    [
        .. Enumerable.Range(0, 5).Select(_ => F("CARD.STRIKE_IRONCLAD", rarity: "Basic")),
        .. Enumerable.Range(0, 4).Select(_ => F("CARD.DEFEND_IRONCLAD", "Skill", rarity: "Basic", block: true)),
        F("CARD.BASH", cost: 2, rarity: "Basic"),
        .. Enumerable.Range(0, 4).Select(i => F("HEAVY" + i, cost: 2)),
    ];

    private static IEnumerable<CardFacts> Exhausters(int n) => Enumerable.Range(0, n).Select(i => F("EXH" + i, "Skill", exhaust: true));

    public static bool Run(Action<string, bool> check)
    {
        Rules.Use(null);
        SolveLists lists = Rules.Solves!;
        JobConditions cond = lists.Conditions!;
        int exhaustAt = PickReasons.ExhaustSources;
        CardFacts ritual = F("CARD.FORGOTTEN_RITUAL", "Skill", 0, "Uncommon", true, new() { ["Energy"] = 3 });
        CardFacts slam = F("CARD.BODY_SLAM"), fist = F("CARD.MOLTEN_FIST", "Attack", 1, "Uncommon");
        JsonObject table = Table();
        RunFacts RunOf(IEnumerable<CardFacts> deck) => new("IRONCLAD", 3, 2, 25, 0, deck.ToList(), [], table, lists, null, null);
        List<CardReasons> Offer(IEnumerable<CardFacts> deck, params CardFacts[] offered) => CardJudge.Judge(RunOf(deck), offered);
        PickState Ritual(IEnumerable<CardFacts> deck) => Offer(deck, ritual)[0].State;

        // The guard: every pair classified, keys with a counter, no stale card.
        IReadOnlyList<string> problems = cond.Problems(lists);
        foreach (string p in problems.Take(10)) Console.WriteLine("  conditions: " + p);
        check("conditions guard: every (card, list) pair of the built-in advice file has a row, every key a counter, no stale card", problems.Count == 0);
        SolveLists Tiny(string conditions, string extraKey = "") => SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[\"CARD.A\"],\"block\":[],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[],\"attack\":[],\"singleStack\":[]," +
            "\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]," +
            "\"requirementKeys\":{\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}" + extraKey + "}," +
            "\"conditions\":{" + conditions + "}}"))!;
        SolveLists missing = Tiny(""), ok1 = Tiny("\"CARD.A\":{\"damage\":\"always\"}"),
            noKey = Tiny("\"CARD.A\":{\"damage\":{\"class\":\"requires\",\"requires\":[{\"key\":\"zzz\"}]}}"),
            noCounter = Tiny("\"CARD.A\":{\"damage\":{\"class\":\"requires\",\"requires\":[{\"key\":\"bad\"}]}}", ",\"bad\":{\"counter\":\"nothing\"}"),
            stale = Tiny("\"CARD.A\":{\"damage\":\"always\"},\"CARD.B\":{\"damage\":\"always\"}"),
            wrongList = Tiny("\"CARD.A\":{\"damage\":\"always\",\"block\":\"always\"}");
        Console.WriteLine($"  guard counts: {ok1.Conditions!.Problems(ok1).Count} {missing.Conditions!.Problems(missing).Count} {noKey.Conditions!.Problems(noKey).Count} {noCounter.Conditions!.Problems(noCounter).Count} {stale.Conditions!.Problems(stale).Count} {wrongList.Conditions!.Problems(wrongList).Count}");
        check("conditions guard fails loudly: a missing row, an unknown key, a key without a counter, a card gone from its list, a row for a list it is not on",
            ok1.Conditions!.Problems(ok1).Count == 0 && missing.Conditions!.Problems(missing).Count == 1 &&
            noKey.Conditions!.Problems(noKey).Count == 1 && noCounter.Conditions!.Problems(noCounter).Count == 1 &&
            stale.Conditions!.Problems(stale).Count == 1 && wrongList.Conditions!.Problems(wrongList).Count == 1);

        // The reported screen: Ironclad act 2, 5 cards costing 2 or more, no exhaust; Body Slam, Forgotten Ritual, Molten Fist offered.
        List<CardFacts> deck = Starter();
        RunFacts screen = RunOf(deck);
        CardFacts[] offered = [slam, ritual, fist];
        List<CardReasons> rules = CardJudge.Judge(screen, offered);
        IReadOnlySet<int> barred = CardJudge.Barred(offered, deck.Select(c => c.Id), deck, rules, screen);
        Marked composed = PickMarks.Compose(null, true, "IRONCLAD", 0, 2, 25, deck.Select(c => (c.Id, 0)).ToList(),
            offered.Select(c => (c.Id, 0)).ToList(), rules, false, barred);
        Console.WriteLine("  reported screen: " + string.Join("; ", rules.Select(r => $"{r.Name} {r.State} green={r.Green} \"{r.Detail}\"")) +
            $"; suggestion card={composed.Suggestion?.Card} bars={composed.Suggestion?.Bars} skip={composed.Skip}");
        check("reported screen: Forgotten Ritual has no bars, shows the few-exhaust line, and is not the suggestion",
            rules[1] is { Green: false, State: PickState.FewCostly } && rules[1].Detail == PickReasons.FewExhaustLine &&
            barred.Contains(1) && composed.Suggestion?.Card != 1);
        check("reported screen: the other offered cards are unaffected by the gate",
            rules[0].State == Offer(deck.Where(c => c.Id != ritual.Id), slam)[0].State && !barred.Contains(0));
        // At the threshold (3 non-Basic exhaust cards) and one below.
        List<CardFacts> atThreshold = [.. deck, .. Exhausters(exhaustAt)], below = [.. deck, .. Exhausters(exhaustAt - 1)];
        CardReasons met = Offer(atThreshold, ritual)[0], unmet = Offer(below, ritual)[0];
        Console.WriteLine($"  Forgotten Ritual at {exhaustAt} exhaust cards: {met.State} green={met.Green} \"{met.Detail}\"; at {exhaustAt - 1}: {unmet.State}");
        check("threshold: Forgotten Ritual with enough exhaust cards is no longer gated; one below it is",
            JobGate.UnmetFor(JobGate.Effective(RunOf(atThreshold)), ritual).Count == 0 &&
            JobGate.UnmetFor(JobGate.Effective(RunOf(below)), ritual).Count == 1 && met.State == PickState.AlwaysGood && met.Detail != PickReasons.FewExhaustLine &&
            unmet.Detail == PickReasons.FewExhaustLine && !unmet.Green);
        check("threshold: two cards that exhaust others meet the other bar, Basic exhaust cards never count",
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. deck, .. Enumerable.Range(0, 5).Select(i => F("BEXH" + i, "Skill", rarity: "Basic", exhaust: true))])), ritual).Count == 1);

        // The offered card is never its own source: its own Exhaust (after its check) does not enable it, in the deck or offered.
        check("effect order: Forgotten Ritual's own Exhaust never enables its own energy, offered or already held",
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. deck, .. Exhausters(exhaustAt - 1)])), ritual).Count == 1 &&
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. deck, ritual, .. Exhausters(exhaustAt - 1)])), ritual).Count == 1);

        // A partial effect keeps its unconditional job: Steady Cadence draws only with Melody cards, but its Attack job is always on.
        CardFacts cadence = F("CARD.STEADY_CADENCE", "Skill", 1, "Uncommon", vars: new() { ["Cards"] = 1 });
        RunFacts cadenceRun = JobGate.Effective(RunOf(deck));
        SolveLists? cadenceLists = cadenceRun.Lists?.WithoutPairs(JobGate.UnmetFor(cadenceRun, cadence).Select(u => (cadence.Id, u.List)).ToList());
        check("partial effect: an unmet draw job is taken off, the card's always-on attack job stays",
            JobGate.UnmetFor(cadenceRun, cadence).Select(u => u.List).SequenceEqual(["draw"]) &&
            cadenceLists!.OnList("attack", cadence.Id) && !cadenceLists.OnList("draw", cadence.Id) &&
            JobGate.Mask(cadence, ["draw"]).HasVar("Cards") == false);

        // Circular credit: a card that needs exhaust is no source for another card that needs it while its own need is unmet.
        CardFacts fnp = F("CARD.FEEL_NO_PAIN", "Power", 1, "Uncommon");
        CardFacts[] loop = [ritual, .. Exhausters(exhaustAt - 1)];
        check("circular: Forgotten Ritual (exhaust, but unmet itself) is no source for Feel No Pain; once a real source joins it is",
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. deck, .. loop])), fnp).Count == 1 &&
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. deck, .. loop, F("EXTRA", "Skill", exhaust: true)])), fnp).Count == 0);

        // Every requires row, every key: one below its minimum is unmet, at the minimum met (the sources are plain stand-ins).
        int rowsRun = 0, rowsBad = 0, starterBad = 0;
        foreach ((string card, Dictionary<string, JobRow> byList) in cond.Rows)
            foreach ((string list, JobRow row) in byList.Where(r => r.Value.Class == JobConditions.Requires))
                foreach (Requirement need in row.Requires)
                {
                    KeyDef def = cond.Keys[need.Key];
                    int min = def.Counter == JobConditions.ExhaustCounter ? exhaustAt : need.Min ?? def.Min ?? JobConditions.MinSources;
                    IReadOnlySet<string> tags = need.Kind != null ? def.Kinds[need.Kind] : def.Tags;
                    IEnumerable<CardFacts> Sources(int n) => Enumerable.Range(0, n).Select(i => def.Counter switch
                    {
                        JobConditions.ExhaustCounter => F("SRC" + i, "Skill", exhaust: true),
                        JobConditions.PowerCardsCounter => F("SRC" + i, "Power"),
                        JobConditions.DrawSourceCounter => F("SRC" + i, "Skill", vars: new() { ["Cards"] = 1 }),
                        _ => F("SRC" + i, "Skill"),
                    });
                    JsonObject keyTable = def.Counter == JobConditions.TagsCounter
                        ? Table(Enumerable.Range(0, min).Select(i => ("SRC" + i, tags.First())).ToArray()) : table;
                    CardFacts candidate = F(card, "Skill", 1, "Uncommon");
                    List<UnmetJob> Unmets(int n) => [.. JobGate.UnmetFor(JobGate.Effective(new("IRONCLAD", 3, 2, 25, 0, [.. deck, .. Sources(n)], [], keyTable, lists, null, null)), candidate)
                        .Where(u => u.List == list && u.Need.Key == need.Key)];
                    // Starter (Basic) cards never count as sources, however many the deck holds.
                    int basicUnmet = JobGate.UnmetFor(JobGate.Effective(new("IRONCLAD", 3, 2, 25, 0, [.. deck, .. Sources(min + 2).Select(c => c with { Rarity = "Basic" })], [], keyTable, lists, null, null)), candidate)
                        .Count(u => u.List == list && u.Need.Key == need.Key);
                    if (basicUnmet != 1) { starterBad++; Console.WriteLine($"  starter row {card} {list} {need.Key}: basic sources met the need"); }
                    rowsRun++;
                    if (Unmets(min - 1).Count != 1 || Unmets(min).Count != 0) { rowsBad++; Console.WriteLine($"  key row {card} {list} {need.Key}: below={Unmets(min - 1).Count} at={Unmets(min).Count}"); }
                }
        check($"requirement keys: for all {rowsRun} requires rows, one source below the minimum leaves the job unmet and the minimum meets it", rowsRun >= 70 && rowsBad == 0);
        check("starter items: Basic cards never meet a requirement, for every requires row (owner, 2026-12-07)", starterBad == 0);
        // Measured bar (enabler-threshold study, 2026-12-07): one enabler is enough; the exhaust, sadness and forge numbers are untouched.
        check("min sources: the default is 1 (measured), the exhaust bar and the sadness (3) and forge (1) keys keep their own numbers",
            JobConditions.MinSources == 1 && exhaustAt == PickReasons.ExhaustSources && cond.Rows.Values.SelectMany(r => r.Values).SelectMany(r => r.Requires)
                .Where(q => q.Key == "sadness").All(q => q.Min == 3) && cond.Rows.Values.SelectMany(r => r.Values).SelectMany(r => r.Requires)
                .Where(q => q.Key == "forge").All(q => q.Min == 1));
        check("requirement keys: every key the file defines is used by a row and every counter has code",
            cond.Keys.Keys.All(k => cond.Rows.Values.Concat(cond.SourceRows.Values).SelectMany(r => r.Values).Any(r => r.Requires.Any(q => q.Key == k))) &&
            cond.Keys.Values.All(d => JobConditions.Counters.Contains(d.Counter)));

        // An upgrade that removes a condition would be a card whose upgraded text drops its requirement; none of the audited
        // cards does (the game code reads the same condition at both levels), so nothing is gated differently when upgraded.
        check("upgraded copy: gated exactly like the plain one (no audited upgrade removes a condition)",
            JobGate.UnmetFor(JobGate.Effective(RunOf(deck)), ritual with { Level = 1 }).Count == JobGate.UnmetFor(JobGate.Effective(RunOf(deck)), ritual).Count);

        // Shops: an affordable offered enabler, marked on its own, satisfies the requirement through the pair pass; not affordable, it does not.
        // Burning Pact (exhaust, a Need on its own) offered with Feel No Pain (block job, needs exhaust) in a deck with 2 exhaust cards.
        RunFacts shopRun = RunOf([.. deck, .. Exhausters(exhaustAt - 1)]);
        CardFacts pact = F("CARD.BURNING_PACT", "Skill", 1, "Uncommon", true, new() { ["Cards"] = 2 });
        check("shop enabler: buying one more exhaust card turns Feel No Pain's block job from unmet to met (JobGate.Enables); a plain card or no deck of 2 does not",
            JobGate.Enables(shopRun, fnp, pact) && !JobGate.Enables(shopRun, fnp, F("PLAIN", "Skill")) && !JobGate.Enables(RunOf(deck), fnp, pact));
        List<CardReasons> aloneShop = CardJudge.Judge(shopRun, [pact, fnp]);
        CardReasons together = CardJudge.Judge(shopRun with { Deck = [.. shopRun.Deck, pact] }, [fnp])[0];
        ShopBudgetResult rich = ShopBudget.Apply(shopRun, [pact, fnp], aloneShop, [new(60, false), new(60, false)], 200, null);
        ShopBudgetResult poor = ShopBudget.Apply(shopRun, [pact, fnp], aloneShop, [new(60, false), new(60, false)], 70, null);
        Console.WriteLine($"  shop alone: pact {aloneShop[0].State}/{aloneShop[0].Green}, fnp {aloneShop[1].State}/{aloneShop[1].Green}; fnp with pact {together.State}/{together.Green}");
        Console.WriteLine($"  shop rich: {string.Join(" | ", rich.Cards.Select((c, i) => $"{c.State}/{c.Green}/{rich.Notes[i]}"))}; poor: {string.Join(" | ", poor.Cards.Select((c, i) => $"{c.State}/{c.Green}/{poor.Notes[i]}"))}");
        check("shop enabler: affordable and marked on its own, the enabler lets Feel No Pain be marked together with it",
            aloneShop[0].Green && !aloneShop[1].Green && together.Green && rich.Cards[1].Green && rich.Notes[1] == "bought with " + pact.Name);
        check("shop enabler: when the enabler is not affordable Feel No Pain stays unmarked",
            poor.Cards[0].Green && !poor.Cards[1].Green);
        // A card reward is pick one: an offered card never enables another, so each is judged against the deck alone.
        List<CardReasons> reward = CardJudge.Judge(shopRun, [pact, fnp]);
        check("card reward: an offered enabler never enables another offered card (pick one)", !reward[1].Green && reward[1].State != PickState.PaysOff);
        return true;
    }
}
