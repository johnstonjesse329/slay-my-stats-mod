using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the made-tag conditions (<see cref="SourceGate"/>, the advice file's "sourceConditions"): a tag a card or relic
/// makes only counts toward pairings, feeders and requirement keys once the deck meets what the effect needs (owner, 2026-12-08, Regent
/// with Pillar of Creation and no Colorless card, Heirloom Hammer "synergizes with Pillar of Creation+": "Heirloom hammer entirely
/// speculative with 0 colorless cards right now."). Part of "advice". Needs no game or network; reads the advice file built into the
/// probe and the pair fixture checked in beside it (<c>synergy_pairs_fixture.json</c>, from tools/gen_source_conditions.py).
/// With SMST_SYNERGY_FILE set to a synergy file (unzipped) the guard also reads that file's pairs.</summary>
public static class SourceGateTest
{
    private static CardFacts F(string id, string type = "Skill", string rarity = "Uncommon", bool colorless = false, bool exhaust = false) =>
        new(new SynergyItem(id, id.Replace("CARD.", "")), id.Replace("CARD.", ""), type, rarity, false, 1, -1, false, false, false,
            exhaust ? new HashSet<string> { "Exhaust" } : new HashSet<string>(), new Dictionary<string, int>(), Colorless: colorless);

    private static SynergyItem Relic(string id) => new(id, id.Replace("RELIC.", ""), Relic: true);

    private static JsonArray Arr(params string[] s) => new(s.Select(x => (JsonNode?)x).ToArray());

    /// <summary>A synergy table with these rows: id, what it makes, what it needs (cards and relics by their prefix).</summary>
    private static JsonObject Table(params (string Id, string[] Makes, string[] Needs)[] rows)
    {
        JsonObject cards = [], relics = [];
        foreach ((string id, string[] makes, string[] needs) in rows)
            (id.StartsWith("RELIC.", StringComparison.Ordinal) ? relics : cards)[id] = new JsonArray(Arr(makes), Arr(needs));
        return new() { ["basic"] = new JsonArray(), ["synergy"] = new JsonObject { ["cards"] = cards, ["relics"] = relics } };
    }

    private static readonly string[] None = [];

    /// <summary>A solves file with the given requirement keys (as JSON members) and source rows, over a one-card lists section.</summary>
    private static SolveLists Tiny(string keys, string sourceRows, string conditions = "") => SolveLists.Parse(Encoding.UTF8.GetBytes(
        "{\"v\":2,\"damage\":[\"CARD.A\"],\"block\":[],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[],\"attack\":[],\"singleStack\":[]," +
        "\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]," +
        "\"requirementKeys\":{" + keys + "},\"sourceConditions\":{" + sourceRows + "},\"conditions\":{" + conditions + "}}"))!;

    public static bool Run(Action<string, bool> check)
    {
        Rules.Use(null);
        SolveLists lists = Rules.Solves!;
        JobConditions cond = lists.Conditions!;

        // ---- The guard: the real table against the pairs of the synergy data ----
        Dictionary<string, IReadOnlyList<string>> pairs = FixturePairs();
        int pairCount = pairs.Values.Sum(t => t.Count);
        IReadOnlyList<string> problems = cond.SourceProblems(pairs, Rules.Map("sometimesMakes"));
        foreach (string p in problems.Take(10)) Console.WriteLine("  sourceConditions: " + p);
        check($"sourceConditions guard: all {pairCount} (item, made tag) pairs of the pair fixture have a row, every row a known class and key, no stale row, sometimesMakes agrees",
            pairCount > 1500 && problems.Count == 0);
        string? file = Environment.GetEnvironmentVariable("SMST_SYNERGY_FILE");
        if (file != null && File.Exists(file))
        {
            Dictionary<string, IReadOnlyList<string>> live = PairsOf(JsonNode.Parse(File.ReadAllText(file))!["synergy"]!);
            IReadOnlyList<string> liveProblems = cond.SourceProblems(live, Rules.Map("sometimesMakes"));
            foreach (string p in liveProblems.Take(10)) Console.WriteLine("  sourceConditions vs " + Path.GetFileName(file) + ": " + p);
            check("sourceConditions guard: the synergy file named in SMST_SYNERGY_FILE has a row for every pair and no row is stale", liveProblems.Count == 0);
            // What a gated read costs on the real table (it copies the table once per deck when something is dropped).
            JsonObject liveTable = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
            RunFacts timed = new("REGENT", 3, 2, 25, 0, [F("CARD.HEIRLOOM_HAMMER", "Attack", "Rare"), F("CARD.PILLAR_OF_CREATION", "Power", "Rare")], [], liveTable, lists, null, null);
            System.Diagnostics.Stopwatch clock = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) JobGate.Effective(timed);
            Console.WriteLine($"  gated read of the real table: {clock.Elapsed.TotalMilliseconds / 20:0.0} ms each");
        }
        else Console.WriteLine("  (SMST_SYNERGY_FILE not set: the guard read the checked-in pair fixture only)");
        SolveLists missing = Tiny("\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}", "\"CARD.A\":{\"t\":\"always\"}"),
            noRow = Tiny("\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}", ""),
            badClass = Tiny("\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}", "\"CARD.A\":{\"t\":\"sometimes\"}"),
            badKey = Tiny("\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}", "\"CARD.A\":{\"t\":{\"class\":\"requires\",\"requires\":[{\"key\":\"zzz\"}]}}"),
            empty = Tiny("\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}", "\"CARD.A\":{\"t\":{\"class\":\"requires\",\"requires\":[]}}"),
            stale = Tiny("\"k\":{\"counter\":\"tags\",\"tags\":[\"t\"]}", "\"CARD.A\":{\"t\":\"always\",\"gone\":\"always\"}");
        Dictionary<string, IReadOnlyList<string>> one = new() { ["CARD.A"] = ["t"] };
        int Count(SolveLists l, Dictionary<string, IReadOnlyList<string>>? p = null, Dictionary<string, string[]>? s = null) =>
            l.Conditions!.SourceProblems(p ?? one, s).Count;
        check("sourceConditions guard fails loudly: a missing row, an unknown class, an unknown key, a requires row with nothing, a stale tag, a stale card, a sometimesMakes pair not unsupported/never",
            Count(missing) == 0 && Count(noRow) == 1 && Count(badClass) == 1 && Count(badKey) == 1 && Count(empty) == 1 && Count(stale) == 1 &&
            Count(missing, new() { ["CARD.B"] = ["t"] }) == 2 && Count(missing, null, new() { ["CARD.A"] = ["t"] }) == 1);

        // ---- The screenshot: Regent, Pillar of Creation+ held, no Colorless card ----
        JsonObject real = Table(
            ("CARD.HEIRLOOM_HAMMER", ["attacks", "creation"], ["colorless", "power:Vigor"]),
            ("CARD.PILLAR_OF_CREATION", ["block scaling"], ["creation"]),
            ("CARD.ARSENAL", ["power:Strength"], ["creation"]),
            ("CARD.PREP_TIME", ["power:Vigor"], None),
            ("CARD.SPECTRUM_SHIFT", ["colorless", "creation"], None),
            ("CARD.COMPACT", ["block scaling", "card Block", "creation"], ["status", "stretch"]),
            ("CARD.STATUS_MAKER", ["status"], None),
            ("CARD.BULK_UP", ["dark slots", "lightning slots", "orb count", "power:Strength"], None),
            ("CARD.FLAK_CANNON", ["attacks", "exhaust"], None),
            ("RELIC.BURNING_STICKS", ["creation"], None),
            ("RELIC.TEA_OF_DISCOURTESY", ["status"], None));
        string rawBefore = real.ToJsonString();
        CardFacts hammer = F("CARD.HEIRLOOM_HAMMER", "Attack", "Rare"), pillar = F("CARD.PILLAR_OF_CREATION", "Power", "Rare"),
            arsenal = F("CARD.ARSENAL", "Power", "Rare");
        List<CardFacts> starters = [.. Enumerable.Range(0, 5).Select(_ => F("CARD.STRIKE_REGENT", "Attack", "Basic")),
            .. Enumerable.Range(0, 4).Select(_ => F("CARD.DEFEND_REGENT", "Skill", "Basic"))];
        RunFacts RunOf(IEnumerable<CardFacts> deck, params SynergyItem[] relics) =>
            new("REGENT", 3, 2, 25, 0, deck.ToList(), relics.ToList(), real, lists, null, null);
        IReadOnlyList<string> Made(RunFacts run, CardFacts c) => Synergy.MadeTags(JobGate.Effective(run).Table!, c.Item);
        SynergyLink? Gives(RunFacts run, CardFacts offered, string tag)
        {
            RunFacts e = JobGate.Effective(run);
            return Synergy.Of(e.Table!, "REGENT", offered.Item, e.Deck.Select(c => c.Item).ToList(), PickReasons.NotALink)?.Gives.FirstOrDefault(l => l.Tag == tag);
        }

        RunFacts noColorless = RunOf([.. starters, pillar with { Level = 1, Item = pillar.Item with { Upgraded = true } }]);
        check("screenshot (1): Pillar of Creation+ held, no Colorless card: Heirloom Hammer makes no creation, so it pairs with nothing and Judge gives no pairing line",
            !Made(noColorless, hammer).Contains("creation") && Made(noColorless, hammer).Contains("attacks") &&
            Gives(noColorless, hammer, "creation") == null &&
            !CardJudge.Judge(noColorless, [hammer])[0].With.Any(w => w.Contains("PILLAR")) && CardJudge.Judge(noColorless, [hammer])[0].State != PickState.PaysOff);
        check("screenshot (1b): the same deck, Heirloom Hammer held: it is no source for a creation requirement (Arsenal's damage job stays unmet)",
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. starters, hammer])), arsenal).Count == 1 &&
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. starters, hammer])), pillar).Count == 1);
        CardFacts prep = F("CARD.PREP_TIME", "Skill", "Uncommon", colorless: true);
        RunFacts withPool = RunOf([.. noColorless.Deck, prep]);
        check("screenshot (2): the same deck plus a card of the colorless pool: Hammer makes creation again and pairs with Pillar",
            Made(withPool, hammer).Contains("creation") && Gives(withPool, hammer, "creation")?.Names.Any(n => n.Contains("PILLAR")) == true);
        RunFacts withMaker = RunOf([.. noColorless.Deck, F("CARD.SPECTRUM_SHIFT")]);
        check("screenshot (3): the same deck plus a card that makes the colorless tag (Spectrum Shift): Hammer pairs with Pillar",
            Made(withMaker, hammer).Contains("creation") && Gives(withMaker, hammer, "creation") != null);
        check("screenshot (3b): a relic that makes colorless (Orange Dough or Toolbox in the real table) counts the same as a card",
            RelicColorless(lists));
        // Offered Pillar with only Hammer held and no colorless: the creation gate of Pillar's own block job stays shut, and opens with colorless.
        check("screenshot (4): Pillar offered, Hammer the only creation source held, no colorless: Pillar's creation requirement is unmet and it has no pairing; with a colorless card it is met",
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. starters, hammer])), pillar).Any(u => u.Need.Key == "creation") &&
            Gives(RunOf([.. starters, hammer]), pillar, "creation") == null && Wants(RunOf([.. starters, hammer]), pillar) == null &&
            JobGate.UnmetFor(JobGate.Effective(RunOf([.. starters, hammer, prep])), pillar).Count == 0 &&
            Wants(RunOf([.. starters, hammer, prep]), pillar) != null);

        // ---- Counting rules ----
        // (5) A card does not satisfy its own requirement; the same id held twice does not either.
        check("own requirement (5): a card never meets its own requirement (a lone Hammer, two copies of it, or Spectrum Shift offered and held)",
            !Made(RunOf([.. starters, hammer, hammer]), hammer).Contains("creation") &&
            !Made(RunOf([.. starters, hammer]), hammer).Contains("creation") &&
            Made(RunOf([.. starters, hammer, F("CARD.SPECTRUM_SHIFT")]), hammer).Contains("creation"));
        // (6) Chains and rings, with a table of its own: a2 makes t2 if the deck makes t1; b makes t1 if the deck makes t0; c makes t0.
        string keys = "\"k0\":{\"counter\":\"tags\",\"tags\":[\"t0\"]},\"k1\":{\"counter\":\"tags\",\"tags\":[\"t1\"]},\"k2\":{\"counter\":\"tags\",\"tags\":[\"t2\"]}";
        SolveLists chainLists = Tiny(keys,
            "\"CARD.A\":{\"t2\":{\"class\":\"requires\",\"requires\":[{\"key\":\"k1\"}]}}," +
            "\"CARD.B\":{\"t1\":{\"class\":\"requires\",\"requires\":[{\"key\":\"k0\"}]}}," +
            "\"CARD.C\":{\"t0\":\"always\"}," +
            "\"CARD.R1\":{\"r1\":{\"class\":\"requires\",\"requires\":[{\"key\":\"k2\"}]}}," +
            "\"CARD.R2\":{\"r2\":{\"class\":\"requires\",\"requires\":[{\"key\":\"k3\"}]}}");
        JsonObject chain = Table(("CARD.A", ["t2"], None), ("CARD.B", ["t1"], None), ("CARD.C", ["t0"], None), ("CARD.D", ["x"], None));
        RunFacts ChainRun(SolveLists l, JsonObject t, params string[] ids) => new("X", 3, 2, 25, 0, ids.Select(i => F(i)).ToList(), [], t, l, null, null);
        IReadOnlyList<string> MadeOf(RunFacts r, string id) => Synergy.MadeTags(JobGate.Effective(r).Table!, new(id, id));
        check("chain (6): a 2-step chain activates (C makes t0, so B makes t1, so A makes t2)",
            MadeOf(ChainRun(chainLists, chain, "CARD.A", "CARD.B", "CARD.C"), "CARD.A").Contains("t2") &&
            MadeOf(ChainRun(chainLists, chain, "CARD.A", "CARD.B", "CARD.C"), "CARD.B").Contains("t1"));
        check("chain (6): the same chain without its seed (no C) activates nothing, and A alone or B alone does not",
            !MadeOf(ChainRun(chainLists, chain, "CARD.A", "CARD.B"), "CARD.A").Contains("t2") &&
            !MadeOf(ChainRun(chainLists, chain, "CARD.A", "CARD.B"), "CARD.B").Contains("t1"));
        SolveLists ringLists = Tiny("\"kx\":{\"counter\":\"tags\",\"tags\":[\"tx\"]},\"ky\":{\"counter\":\"tags\",\"tags\":[\"ty\"]}",
            "\"CARD.X\":{\"tx\":{\"class\":\"requires\",\"requires\":[{\"key\":\"ky\"}]}},\"CARD.Y\":{\"ty\":{\"class\":\"requires\",\"requires\":[{\"key\":\"kx\"}]}}");
        JsonObject ring = Table(("CARD.X", ["tx"], None), ("CARD.Y", ["ty"], None), ("CARD.Z", ["ty"], None));
        check("ring (6): two cards that each need the other's tag, with no independent source, make neither; one independent source (Z, an unknown pair) starts both",
            !MadeOf(ChainRun(ringLists, ring, "CARD.X", "CARD.Y"), "CARD.X").Contains("tx") && !MadeOf(ChainRun(ringLists, ring, "CARD.X", "CARD.Y"), "CARD.Y").Contains("ty") &&
            MadeOf(ChainRun(ringLists, ring, "CARD.X", "CARD.Y", "CARD.Z"), "CARD.X").Contains("tx"));
        // (7) A pair the table has no row for reads as always (a newer synergy file).
        JsonObject unknown = Table(("CARD.NEW", ["t0", "brand-new tag"], None), ("CARD.A", ["t2"], None), ("CARD.B", ["t1"], None));
        check("unknown pair (7): a made tag with no row (CARD.NEW) counts as always: it is kept, and it is a source for a requirement",
            MadeOf(ChainRun(chainLists, unknown, "CARD.NEW"), "CARD.NEW").SequenceEqual(["t0", "brand-new tag"]) &&
            MadeOf(ChainRun(chainLists, unknown, "CARD.NEW", "CARD.B", "CARD.A"), "CARD.A").Contains("t2"));
        // (8) Bulk Up loses an Orb Slot: it makes none of the slots tags, however the deck is built; the rest of its row stays.
        IReadOnlyList<string> bulk = Made(RunOf(starters), F("CARD.BULK_UP"));
        check("bulk up (8): no '* slots' tag, with the rest of its row (orb count, Strength) intact",
            !bulk.Any(t => t.EndsWith(" slots")) && bulk.Contains("orb count") && bulk.Contains("power:Strength"));
        // (9) Raw rows are never changed by a gated read.
        RunFacts gated = JobGate.Effective(noColorless);
        check("raw rows (9): the table the file gave is byte-for-byte what it was after gated reads, the deck's copy is a different table, and gating twice gives the same rows",
            real.ToJsonString() == rawBefore && !ReferenceEquals(gated.Table, real) && ReferenceEquals(gated.Source, real) &&
            Synergy.MadeTags(real, hammer.Item).Contains("creation") &&
            JobGate.Effective(gated with { Gated = false, Usable = null }).Table!.ToJsonString() == gated.Table!.ToJsonString());

        // ---- Relics take part ----
        // Burning Sticks makes creation only with exhaust behind it (the game's relic copies a Skill exhausted in combat): with no
        // exhaust source it counts toward no creation requirement (Pillar of Creation's block job), with the exhaust bar met it does.
        SynergyItem sticks = Relic("RELIC.BURNING_STICKS");
        IEnumerable<CardFacts> Exhausters(int n) => Enumerable.Range(0, n).Select(i => F("CARD.EXH" + i, exhaust: true));
        bool PillarMet(RunFacts r) => !JobGate.UnmetFor(JobGate.Effective(r), pillar).Any(u => u.Need.Key == "creation");
        check("relic requires: held Burning Sticks with no exhaust source is no creation source (Pillar's gate stays shut); with the exhaust bar met it is; one below the bar it is not",
            !PillarMet(RunOf(starters, sticks)) && PillarMet(RunOf([.. starters, .. Exhausters(PickReasons.ExhaustSources)], sticks)) &&
            !PillarMet(RunOf([.. starters, .. Exhausters(PickReasons.ExhaustSources - 1)], sticks)) &&
            !Synergy.MadeTags(JobGate.Effective(RunOf(starters, sticks)).Table!, sticks).Contains("creation") &&
            Synergy.MadeTags(JobGate.Effective(RunOf([.. starters, .. Exhausters(PickReasons.ExhaustSources)], sticks)).Table!, sticks).Contains("creation"));
        // Tea of Discourtesy is never a status source (it lasts a fight): Compact makes no creation with it, with a real status card it does.
        CardFacts compact = F("CARD.COMPACT");
        check("relic never: Tea of Discourtesy never counts as a status source (Compact's creation needs one); a card that makes status does",
            !Made(RunOf([.. starters, compact], Relic("RELIC.TEA_OF_DISCOURTESY")), compact).Contains("creation") &&
            !Synergy.MadeTags(JobGate.Effective(RunOf(starters, Relic("RELIC.TEA_OF_DISCOURTESY"))).Table!, Relic("RELIC.TEA_OF_DISCOURTESY")).Contains("status") &&
            Made(RunOf([.. starters, compact, F("CARD.STATUS_MAKER")]), compact).Contains("creation"));
        Regression(check, lists);
        return true;
    }

    /// <summary>The solves lists without the made-tag table: what the rules read before rev 19 (job gates as they were, every tag counts).</summary>
    private static SolveLists WithoutSourceTable()
    {
        JsonObject solves = (JsonObject)Rules.Builtin.Root["solves"]!.DeepClone();
        solves.Remove("sourceConditions");
        return SolveLists.Parse(Encoding.UTF8.GetBytes(solves.ToJsonString()))!;
    }

    private static SynergyItem ItemOf(string id) =>
        new(id.TrimEnd('+'), id.TrimEnd('+')[(id.IndexOf('.') + 1)..], Relic: id.StartsWith("RELIC.", StringComparison.Ordinal), Upgraded: id.EndsWith('+'));

    /// <summary>The cases of <c>source_gate_fixture.json</c> (real synergy rows and card data, the screens of a replay of recent runs where gating
    /// a made tag changed a verdict): gating only ever removes pairings. Everything the rules said before the table (the same lists without
    /// "sourceConditions") is the yardstick: a row whose only partners were starters or that was barely used / barely fed / unfed / plain stays that
    /// way, and every partner after is a partner before. (A starter may still be named beside an added card, as before.)</summary>
    private static void Regression(Action<string, bool> check, SolveLists gatedLists)
    {
        JsonObject fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "source_gate_fixture.json")))!.AsObject();
        JsonObject table = new() { ["basic"] = fixture["basic"]!.DeepClone(), ["synergy"] = fixture["synergy"]!.DeepClone(), ["archetypes"] = fixture["archetypes"]!.DeepClone() };
        CardCatalog catalog = new(fixture["cardData"]!.AsObject(), Path.Combine(AppContext.BaseDirectory, "no-card-source"));
        SolveLists rawLists = WithoutSourceTable();
        string rawJson = table.ToJsonString();
        int rows = 0, lifted = 0, newPartners = 0, newPartnersOfAnyKind = 0;
        Dictionary<string, (PickState Raw, PickState Gated, IReadOnlyList<string> RawWith, IReadOnlyList<string> GatedWith)> byCard = [];
        foreach (JsonNode? node in fixture["cases"]!.AsArray())
        {
            JsonObject c = node!.AsObject();
            string who = (string)c["character"]!;
            List<SynergyItem> have = [.. c["deck"]!.AsArray().Select(x => ItemOf((string)x!)), .. c["relics"]!.AsArray().Select(x => ItemOf((string)x!))];
            List<(SynergyItem, int)> offer = c["offered"]!.AsArray().Select(x => (ItemOf((string)x!), 1)).ToList();
            int act = (int)c["act"]!, floor = (int)c["floor"]!;
            List<CardReasons> before = Advice.Judge(rawLists, table, catalog, who, have, offer, act, 0, floor);
            List<CardReasons> after = Advice.Judge(gatedLists, table, catalog, who, have, offer, act, 0, floor);
            RunFacts gated = JobGate.Effective(Advice.Run(gatedLists, table, catalog, who, have, act, 0, floor));
            RunFacts plain = Advice.Run(rawLists, table, catalog, who, have, act, 0, floor);
            for (int i = 0; i < offer.Count; i++)
            {
                rows++;
                string name = offer[i].Item1.Id;
                byCard[name + "@" + (string)c["name"]!] = (before[i].State, after[i].State, before[i].With, after[i].With);
                // Partners (Synergy.Of): the gated table's are a subset of the table's own.
                HashSet<string> Names(RunFacts r) => (Synergy.Of(r.Table!, who, offer[i].Item1, have.Where(h => !PickReasons.NoLinks.Contains(h.Id)).ToList(), PickReasons.NotALink) is { } s
                    ? s.Wants.Concat(s.Gives).SelectMany(l => l.Names).ToHashSet() : []);
                if (!Names(gated).IsSubsetOf(Names(plain))) newPartnersOfAnyKind++;
                // The row's words: no partner it did not have, and no mark lifted off a negative verdict.
                if (!after[i].With.ToHashSet().IsSubsetOf(before[i].With.ToHashSet()) && before[i].State is not (PickState.PaysOff or PickState.Need)) newPartners++;
                if (before[i].State is PickState.Plain or PickState.BarelyUsed or PickState.BarelyFed or PickState.Unfed or PickState.TooLate or PickState.Speculative &&
                    after[i].State is PickState.PaysOff or PickState.Need) lifted++;
            }
        }

        foreach (var (k, v) in byCard.Where(p => p.Value.Raw != p.Value.Gated || p.Value.GatedWith.Except(p.Value.RawWith).Any()))
            Console.WriteLine($"  gate changed {k}: {v.Raw} -> {v.Gated}, with [{string.Join(",", v.RawWith)}] -> [{string.Join(",", v.GatedWith)}]");
        check($"partners (general): for {rows} offered cards over {fixture["cases"]!.AsArray().Count} fixture decks, every partner Synergy.Of finds in the gated table is a partner in the file's own table",
            rows > 20 && newPartnersOfAnyKind == 0);
        check("no lifted verdicts (general): no offered card that was plain, barely used, barely fed, unfed, too late or speculative became a pairing or a need, and none gained a partner in its words",
            lifted == 0 && newPartners == 0);
        List<SynergyItem> Held(string caseName)
        {
            JsonObject c = fixture["cases"]!.AsArray().Select(n => n!.AsObject()).First(n => (string)n["name"]! == caseName);
            return [.. c["deck"]!.AsArray().Select(x => ItemOf((string)x!)), .. c["relics"]!.AsArray().Select(x => ItemOf((string)x!))];
        }
        (PickState Raw, PickState Gated, IReadOnlyList<string> RawWith, IReadOnlyList<string> GatedWith) Of(string id, string caseName) => byCard[id + "@" + caseName];
        bool Same(string id, string caseName) => Of(id, caseName).Raw == Of(id, caseName).Gated && Of(id, caseName).RawWith.SequenceEqual(Of(id, caseName).GatedWith);
        // Fool starter, Recall and the other Arrow cards that pair with Foolish Shot only: barely used before, still barely used (links rest on added cards first).
        check("starter-only partners (Fool): Recall, Uproot, Wrest and Epic Retrieval offered to the Fool starter deck read exactly as before the table (Foolish Shot alone does not make a pairing mark)",
            new[] { "CARD.RECALL", "CARD.UPROOT", "CARD.WREST", "CARD.EPIC_RETRIEVAL" }.All(id => Same(id, "fool starter: Arrow cards offered")) &&
            Of("CARD.RECALL", "fool starter: Arrow cards offered").Gated != PickState.PaysOff);
        // (Dualcast, a starter, is named beside the need in this deck both before and after: a starter may be named, it just never lifts a mark.)
        check("starter-only partners (Defect): Cold Snap, Lightning Rod, Glacier and Ball Lightning offered to the Defect starter deck read exactly as before the table, with the same words",
            new[] { "CARD.COLD_SNAP", "CARD.LIGHTNING_ROD", "CARD.GLACIER", "CARD.BALL_LIGHTNING" }.All(id => Same(id, "defect starter: orb cards offered")));
        check("screenshot (Regent fixture): Heirloom Hammer with Pillar of Creation+ held reads as plain, not as a pairing with Pillar, through the rules",
            !Of("CARD.HEIRLOOM_HAMMER", "regent: Pillar of Creation+").GatedWith.Any(w => w.Contains("PILLAR")) &&
            Of("CARD.HEIRLOOM_HAMMER", "regent: Pillar of Creation+").Gated != PickState.PaysOff);
        check("raw table (fixture): the table the fixture gave is unchanged after every gated read", table.ToJsonString() == rawJson);

        // Gunk Up (owner, 2026-12-08: the links are right): a multi-hit Attack pays off Bulk Up+'s Strength, and the Slimed it adds is a Status
        // Iteration draws off. Rev 18 showed it plain only because Tea of Discourtesy (a status maker that lasts one fight, now never a source)
        // made Smokestack a need on the same screen and PickReasons.OneKind keeps one kind of mark per screen; with Tea's status gone
        // Smokestack is barely fed and Gunk Up's pairing shows.
        CardReasons Gunk(SolveLists lists) => Advice.Judge(lists, table, catalog, "DEFECT", Held("defect: Gunk Up with Bulk Up+ and Iteration, Tea of Discourtesy held"),
            [(ItemOf("CARD.GUNK_UP"), 1)], 2, 0, 28)[0];
        CardReasons gunk = Gunk(gatedLists);
        check("Gunk Up (rev 19): offered with Bulk Up+ and Iteration held it pairs with both and is a pairing mark",
            gunk.State == PickState.PaysOff && gunk.With.Contains("BULK_UP") && gunk.With.Contains("ITERATION"));
        check("Gunk Up (rev 18 rules): the same screen without the table gave the same pairing; the plain read of rev 18 was Smokestack's need (Tea's status) taking the screen's one mark",
            Gunk(rawLists).State == PickState.PaysOff && Advice.Judge(rawLists, table, catalog, "DEFECT", Held("defect: Gunk Up with Bulk Up+ and Iteration, Tea of Discourtesy held"),
                [(ItemOf("CARD.SMOKESTACK"), 1)], 2, 0, 28)[0].State == PickState.Need &&
            Advice.Judge(gatedLists, table, catalog, "DEFECT", Held("defect: Gunk Up with Bulk Up+ and Iteration, Tea of Discourtesy held"),
                [(ItemOf("CARD.SMOKESTACK"), 1)], 2, 0, 28)[0].State != PickState.Need);

        // Plenty counts real sources only: an offered creation maker (Discovery) with Pillar of Creation held and two Heirloom Hammers (no Colorless
        // card: they make no creation) does not read as "enough creation"; with two real creation makers beside them it does, as before.
        string[] regent = ["CARD.STRIKE_REGENT", "CARD.STRIKE_REGENT", "CARD.STRIKE_REGENT", "CARD.DEFEND_REGENT", "CARD.DEFEND_REGENT", "CARD.FALLING_STAR", "CARD.VENERATE", "CARD.PILLAR_OF_CREATION+"];
        List<SynergyItem> Regent(params string[] more) => [.. regent.Concat(more).Select(ItemOf)];
        CardReasons Discovery(SolveLists lists, List<SynergyItem> have) =>
            Advice.Judge(lists, table, catalog, "REGENT", have, [(ItemOf("CARD.DISCOVERY"), 1)], 1, 0, 8)[0];
        List<SynergyItem> unfed = Regent("CARD.HEIRLOOM_HAMMER", "CARD.HEIRLOOM_HAMMER");
        List<SynergyItem> realToo = Regent("CARD.HEIRLOOM_HAMMER", "CARD.HEIRLOOM_HAMMER", "CARD.BOOST_AWAY", "CARD.SORROWFUL_STRIKE");
        CardReasons unfedRaw = Discovery(rawLists, unfed), unfedGated = Discovery(gatedLists, unfed);
        CardReasons realRaw = Discovery(rawLists, realToo), realGated = Discovery(gatedLists, realToo);
        Console.WriteLine($"  plenty: unfed Hammers raw {unfedRaw.State} gated {unfedGated.State}; plus real makers raw {realRaw.State} gated {realGated.State}");
        check("plenty (i): a deck whose only creation makers are unfed (two Heirloom Hammers, no Colorless card) is not 'enough creation' for an offered creation source: the file's own table reads it as enough, the deck's copy does not",
            unfedRaw.State == PickState.Plain && unfedGated.State != PickState.Plain);
        check("plenty (i): the same deck plus real creation makers (Boost Away, Sorrowful Strike) reads as before: enough, on the deck's copy as on the file's",
            realGated.State == realRaw.State && realGated.State == PickState.Plain);
    }

    private static SynergyLink? Wants(RunFacts run, CardFacts offered)
    {
        RunFacts e = JobGate.Effective(run);
        return Synergy.Of(e.Table!, "REGENT", offered.Item, e.Deck.Select(c => c.Item).ToList(), PickReasons.NotALink)?.Wants.FirstOrDefault(l => l.Tag == "creation");
    }

    private static bool RelicColorless(SolveLists lists)
    {
        JsonObject table = Table(("CARD.HEIRLOOM_HAMMER", ["attacks", "creation"], ["colorless"]), ("RELIC.TOOLBOX", ["colorless", "creation"], None));
        CardFacts hammer = F("CARD.HEIRLOOM_HAMMER", "Attack", "Rare");
        RunFacts run = new("REGENT", 3, 2, 25, 0, [hammer], [Relic("RELIC.TOOLBOX")], table, lists, null, null);
        return Synergy.MadeTags(JobGate.Effective(run).Table!, hammer.Item).Contains("creation");
    }

    /// <summary>Item id to made tags of a synergy file's "synergy" part: cards over their plain row, both upgrade rows and every roll, relics.</summary>
    internal static Dictionary<string, IReadOnlyList<string>> PairsOf(JsonNode synergy)
    {
        Dictionary<string, SortedSet<string>> found = [];
        void Add(string id, JsonNode? row)
        {
            if (row is not JsonArray { Count: > 0 } pair || pair[0] is not JsonArray makes) return;
            if (!found.TryGetValue(id, out SortedSet<string>? set)) found[id] = set = new(StringComparer.Ordinal);
            foreach (JsonNode? tag in makes) set.Add(tag!.GetValue<string>());
        }

        foreach ((string id, JsonNode? row) in synergy["cards"]!.AsObject()) Add(id, row);
        if (synergy["cardVariants"] is JsonObject variants)
            foreach ((string id, JsonNode? rows) in variants)
                foreach (JsonNode? row in rows!.AsArray()) Add(id, row);
        if (synergy["cardRolls"] is JsonObject rolls)
            foreach ((string id, JsonNode? byRoll) in rolls)
                foreach ((string _, JsonNode? rows) in byRoll!.AsObject())
                    foreach (JsonNode? row in rows!.AsArray()) Add(id, row);
        foreach ((string id, JsonNode? row) in synergy["relics"]!.AsObject()) Add(id, row);
        return found.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value.ToList());
    }

    private static Dictionary<string, IReadOnlyList<string>> FixturePairs()
    {
        JsonObject fixture = JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "synergy_pairs_fixture.json")))!.AsObject();
        return fixture.ToDictionary(p => p.Key, p => (IReadOnlyList<string>)p.Value!.AsArray().Select(t => t!.GetValue<string>()).ToList());
    }
}
