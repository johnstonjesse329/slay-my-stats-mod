using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>Card suggestions (PickReasons and SolveLists), without the game.</summary>
public static class Advice
{
    /// <summary>The solves lists in a file that is either an advice file (v 1, which also becomes the advice in use
    /// for the rest of the run, so its lines and numbers apply) or a plain solves.json (v 2); null when it is neither.</summary>
    public static SolveLists? LoadLists(string file)
    {
        byte[] bytes = File.ReadAllBytes(file);
        if (AdviceFile.Parse(bytes) is { } advice && advice.Root["solves"] != null)
        {
            Rules.Use(advice);
            return Rules.Solves;
        }
        return SolveLists.Parse(bytes);
    }

    /// <summary>Loads a solves.json as the mod does and prints how many cards and relics each list holds.</summary>
    public static int Lists(string file)
    {
        if (LoadLists(file) is not { } lists)
        {
            Console.WriteLine($"FAIL {file} isn't a usable solves file");
            return 1;
        }
        Console.WriteLine("cards: " + string.Join(", ", SolveLists.Gaps.Select(g => $"{g} {lists.Count(g)}")));
        Console.WriteLine("relics: " + string.Join(", ", SolveLists.RelicGaps.Select(g => $"{g} {lists.RelicCount(g)}")));
        Console.WriteLine($"strong {lists.StrongCount}, costly {lists.CostlyCount}");
        bool ok = SolveLists.Gaps.All(g => lists.Count(g) > 0) && SolveLists.RelicGaps.All(g => lists.RelicCount(g) > 0);
        Console.WriteLine(ok ? "Solves file is usable." : "FAIL a list is empty");
        return ok ? 0 : 1;
    }

    /// <summary>Each offered card's state and the tip's words for a deck and an offer, against a real solves file
    /// and the site's synergy file (unzipped). Ids are comma separated, "RELIC." ones are relics, a trailing + is an
    /// upgraded card and @2 after an offered card is its energy cost (1 when left off); names are the ids, as there
    /// is no game here to ask.</summary>
    public static int Preview(string solvesFile, string synergyFile, string character, string owned, string offered,
        int act = 1, int ascension = 0, string? cardDataFile = null, int floor = 0, string? recentDamage = null)
    {
        // The last fights and what they cost winners, as "took/winners/turns/winnersTurns"; the game reads it from the run.
        RecentFights? recent = recentDamage?.Split('/') is [var took, var winners, var turns, var winTurns]
            ? new(double.Parse(took), double.Parse(winners), double.Parse(turns), double.Parse(winTurns)) : null;
        // Card types, costs, keywords and vars come from the site's card_data.json when given; without it they are unknown.
        JsonObject? cardData = cardDataFile == null ? null : JsonNode.Parse(File.ReadAllText(cardDataFile))!.AsObject();
        SolveLists? lists = LoadLists(solvesFile);
        JsonObject table = JsonNode.Parse(File.ReadAllText(synergyFile))!.AsObject();
        SynergyItem Item(string id)
        {
            id = id.Split('@')[0];
            // "CARD.MAD_SCIENCE#2.5" is the copy rolled type 2, rider 5.
            string? roll = id.Split('#') is [var bare, var rolled] ? rolled : null;
            id = id.Split('#')[0];
            return new(id.TrimEnd('+'), id[(id.IndexOf('.') + 1)..],
                Relic: id.StartsWith("RELIC.", StringComparison.Ordinal), Upgraded: id.EndsWith('+'), Roll: roll);
        }
        List<SynergyItem> have = owned.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(Item).ToList();
        if (Environment.GetEnvironmentVariable("SMST_NO_SOLVED") == "1") CardJudge.SolvedRuleOn = false;
        // SMST_PARTY gives the party size (default 1); the draft named "enough" line is printed for every offered card.
        int party = int.TryParse(Environment.GetEnvironmentVariable("SMST_PARTY"), out int partyEnv) ? partyEnv : 1;
        CardJudge.NamedTrace = [];
        List<CardReasons> judged = Judge(lists, table, new CardCatalog(cardData), character, have,
            offered.Split(',', StringSplitOptions.RemoveEmptyEntries)
                .Select(text => (Item(text), text.Contains('@') ? int.Parse(text.Split('@')[1]) : 1)).ToList(),
            act, ascension, floor, recent, party: party);
        foreach (CardReasons card in judged)
            Console.WriteLine($"{card.Name}: {card.State}, bars {card.Count}, line: {card.Detail ?? "(none)"}" +
                (CardJudge.NamedTrace.TryGetValue("CARD." + card.Name.ToUpperInvariant().Replace(' ', '_'), out string? named) && named != null
                    ? $"  | draft named line: {named}" : ""));
        CardJudge.NamedTrace = null;
        // What the box may never lead with, whatever the picks model rates it (CardJudge.BarredWhy, as the game calls it).
        CardCatalog barCatalog = new(cardData);
        RunFacts barRun = Run(lists, table, barCatalog, character, have, act, ascension, floor, recent) with { PartySize = party };
        List<string> offeredIds = offered.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => Item(t).Id).ToList();
        List<CardFacts> offeredFacts = offered.Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(text => barCatalog.Facts(Item(text), text.Contains('@') ? int.Parse(text.Split('@')[1]) : 1)).ToList();
        IReadOnlyDictionary<int, string> barredWhy = CardJudge.BarredWhy(offeredFacts, barRun.Deck.Select(c => c.Id), barRun.Deck, judged, barRun);
        Console.WriteLine("barred: " + (barredWhy.Count == 0 ? "(none)" :
            string.Join("; ", barredWhy.OrderBy(b => b.Key).Select(b => $"{judged[b.Key].Name} ({b.Value})"))));
        Console.WriteLine($"skip suggested: {PickReasons.SkipIsGood(act, judged)}");
        if (CardJudge.Solved(Run(lists, table, new CardCatalog(cardData), character, have, act, ascension, floor, recent)) is var sol)
            Console.WriteLine($"solved: block {sol.Block}, damage {sol.Damage}");
        Console.WriteLine(PickReasons.Words(judged));
        // SMST_GRID="<picks.json>|<cards taken>": also print the card-grid tip (GridValues) for this deck and offer, as the game would.
        if (Environment.GetEnvironmentVariable("SMST_GRID")?.Split('|') is [var picksFile, var takes])
        {
            PickModel? gridModel = PickModel.Parse(JsonNode.Parse(File.ReadAllText(picksFile)) as JsonObject);
            IReadOnlySet<int> never = Enumerable.Range(0, judged.Count)
                .Where(i => PickReasons.NeverSuggested.Contains("CARD." + judged[i].Name.ToUpperInvariant().Replace(' ', '_')) || PickReasons.LateAllEnemy(judged[i])).ToHashSet();
            GridCall? grid = PickMarks.GridValues(gridModel, character, ascension, act, floor,
                have.Where(i => !i.Relic).Select(i => (i.Id, 0)).ToList(), offeredIds.Select(id => (id, 0)).ToList(),
                judged, barredWhy.Keys.ToHashSet(), never, int.Parse(takes));
            Console.WriteLine(grid == null ? "grid tip: (none: no model or no cards)"
                : $"grid tip (model {grid.ModelBuilt}, need {grid.Need}, likely {grid.Likely:0.###}, take {string.Join(" ", grid.Take.Select(t => t.ToString("0.000")))}):\n" +
                  SuggestionWords.GridLines(grid, n => $"[{n}]", judged));
        }
        if (cardData == null) Console.WriteLine("(no card_data.json given: card types, costs, keywords and vars are unknown)");
        return 0;
    }

    /// <summary>Cards whose target is all enemies, from the game code (TargetType.AllEnemies): card_data.json has no
    /// target. Only a fallback for cards the decompiled source has no class for (CardCatalog).</summary>
    public static readonly IReadOnlySet<string> AllEnemyTargets = new HashSet<string>
    {
        "CARD.DEATHBRINGER", "CARD.HAZE", "CARD.METEOR_SHOWER", "CARD.END_OF_DAYS", "CARD.NEGATIVE_PULSE", "CARD.OUTBREAK",
    };

    /// <summary>The shared rules (<see cref="CardJudge"/>) over a deck and an offer given as ids, with card facts from
    /// the catalog. The character's max energy is 3 for every playable character.</summary>
    public static List<CardReasons> Judge(SolveLists? lists, JsonObject table, CardCatalog catalog, string character,
        List<SynergyItem> have, IReadOnlyList<(SynergyItem Card, int Cost)> offered, int act, int ascension, int floor,
        RecentFights? recent = null, (double Took, double Winners)? actDamage = null, bool? encounterFought = null, int party = 1)
    {
        RunFacts run = Run(lists, table, catalog, character, have, act, ascension, floor, recent, actDamage, encounterFought) with { PartySize = party };
        return CardJudge.Judge(run, offered.Select(o => catalog.Facts(o.Card, o.Cost)).ToList());
    }

    internal static RunFacts Run(SolveLists? lists, JsonObject table, CardCatalog catalog, string character,
        List<SynergyItem> have, int act, int ascension, int floor, RecentFights? recent = null,
        (double Took, double Winners)? actDamage = null, bool? encounterFought = null) => new(character, 3, act, floor, ascension,
        have.Where(i => !i.Relic).Select(i => catalog.Facts(i)).ToList(), have.Where(i => i.Relic).ToList(), table,
        lists, actDamage, recent, encounterFought);

    /// <summary>The outline-name decision (<see cref="PickMarks.OutlineName"/>, which the game's Shown only maps to colours):
    /// every state, the bar levels the player sees (no suggestion, 1, 2, 3 bars, Skip), pick-one or not, red with each red
    /// policy, and red against a 3-bar green.
    /// The tests pass the red policy in, so flipping <see cref="PickMarks.RedOnNoBarRewards"/> never breaks them.</summary>
    private static bool OutlineNameTest(Action<string, bool> check)
    {
        bool ok = true;
        void C(string what, bool passed) { check(what, passed); ok &= passed; }
        Suggestion Sug(int card, int bars) => new(card, bars, 0.5, [], 0.1, 0);
        static bool Favoured(PickState st) => st is PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data;
        string? Name(PickState st, Suggestion? sug, int index, bool pickOne, bool red, bool never = false, bool late = false) =>
            PickMarks.OutlineName(never, late, st, sug, index, pickOne, red);
        foreach (PickState st in Enum.GetValues<PickState>())
            foreach (bool red in new[] { true, false })
            {
                C($"outline {st}, red policy {red}: shop or grid of 2+, no suggestion: no white or yellow outline, none",
                    Name(st, null, 0, false, red) == null);
                C($"outline {st}, red policy {red}: pick-one, no suggestion: no outline and no logged mark", Name(st, null, 0, true, red) == null);
                foreach (bool pickOne in new[] { false, true })
                {
                    foreach (int bars in new[] { 1, 2, 3 })
                        C($"outline {st}, red policy {red}, pickOne={pickOne}: suggestion of {bars} bars: the suggested card {(bars == 3 && pickOne ? "is green" : "glows nothing")}, another card none",
                            Name(st, Sug(1, bars), 1, pickOne, red) == (bars == 3 && pickOne ? "green" : null) && Name(st, Sug(1, bars), 0, pickOne, red) == null);
                    C($"outline {st}, red policy {red}, pickOne={pickOne}: Skip suggested at 1, 2 or 3 bars glows no card",
                        new[] { 1, 2, 3 }.All(bars => Name(st, Sug(-1, bars), 0, pickOne, red) == null && Name(st, Sug(-1, bars), 1, pickOne, red) == null));
                }
            }
        foreach (bool pickOne in new[] { false, true })
            foreach (PickState st in Enum.GetValues<PickState>())
            {
                // With the red policy on, red shows everywhere; off, it goes only from a pick-one screen with no suggestion.
                C($"outline red {st}, pickOne={pickOne}: policy on, never suggested and late all-enemy are red with or without a suggestion",
                    Name(st, null, 0, pickOne, true, never: true) == "red" && Name(st, Sug(1, 3), 0, pickOne, true, never: true) == "red" &&
                    Name(st, null, 0, pickOne, true, late: true) == "red");
                C($"outline red {st}, pickOne={pickOne}: policy off, red {(pickOne ? "goes with no suggestion but stays under one" : "stays")}",
                    Name(st, Sug(1, 3), 0, pickOne, false, never: true) == "red" &&
                    Name(st, null, 0, pickOne, false, never: true) == (pickOne ? null : "red") &&
                    Name(st, null, 0, pickOne, false, late: true) == (pickOne ? null : "red"));
                // Red against a sure green: another card's red does not take the green, the suggested card's own red wins.
                C($"outline red {st}, pickOne={pickOne}: 3-bar green on card 1 stays green when card 0 is red, and red wins on the same card",
                    Name(st, Sug(1, 3), 1, pickOne, true) == (pickOne ? "green" : null) && Name(st, Sug(1, 3), 0, pickOne, true, never: true) == "red" &&
                    Name(st, Sug(1, 3), 1, pickOne, true, never: true) == "red" && Name(st, Sug(1, 3), 1, pickOne, true, late: true) == "red");
            }
        C("outline: the game's red policy is the constant, so the tests above hold for either value",
            PickMarks.OutlineName(true, false, PickState.Plain, null, 0, true, PickMarks.RedOnNoBarRewards) == (PickMarks.RedOnNoBarRewards ? "red" : null));
        C("outline: no state, suggestion or screen kind ever gives the white (yellow) outline",
            Enum.GetValues<PickState>().All(st => new[] { false, true }.All(po => new[] { true, false }.All(red =>
                new Suggestion?[] { null, Sug(0, 1), Sug(0, 2), Sug(0, 3), Sug(-1, 3) }.All(sg => Name(st, sg, 0, po, red) != "yellow")))));
        return ok;
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} {what}");
            ok &= passed;
        }

        const string file = """
            {"v":2,"damage":["INFLAME","PROWESS","DEMON"],"block":["PROWESS","PLATE"],"energy":["PYRE","DEMON2"],
             "draw":["TRANCE"],"stars":["GENESIS"],"multi":["CLAP","WHIRL"],
             "relics":{"damage":["VAJRA"],"block":["SAI"],"energy":["BREAD"],"draw":["FIDDLE"]},
             "strong":["INFLAME","PYRE","VAJRA","BREAD"],"costly":["DEMON","DEMON2"]}
            """;
        SolveLists lists = SolveLists.Parse(Encoding.UTF8.GetBytes(file))!;
        string[] Many(string id, int n) => Enumerable.Repeat(id, n).ToArray();
        string Solved(string card, int act = 1, string who = "IRONCLAD", string[]? deck = null, string[]? relics = null) =>
            string.Join(",", lists.Solved(who, card, act, deck ?? [], relics ?? []));
        Check("all-enemy Attack that is not multi-hit: act 1 as the rules say; act 2 the all-enemy need alone gives no mark, other greens stay; act 3 too late and red whatever the rules found",
            PickReasons.LateActs(1, true, true, new("A", [], ["multi"], PickState.Need)).State == PickState.Need &&
            PickReasons.LateActs(2, true, true, new("A", [], ["multi"], PickState.Need)).State == PickState.Plain &&
            PickReasons.LateActs(2, true, true, new("A", [], ["multi", "damage"], PickState.Need)).State == PickState.Need &&
            PickReasons.LateActs(2, true, true, new("A", [], [], PickState.Strong)).State == PickState.Strong &&
            PickReasons.LateActs(3, true, true, new("A", [], [], PickState.Strong)) is { State: PickState.TooLate } late3 && PickReasons.LateAllEnemy(late3) &&
            PickReasons.LateActs(3, true, false, new("A", [], ["multi"], PickState.Need)).State == PickState.Need &&
            !PickReasons.LateAllEnemy(new("A", [], [], PickState.TooLate)) &&
            PickReasons.Words([late3]).EndsWith("[gold]A[/gold]: " + PickReasons.TooLateLine));
        Check("late acts: from act 2 a pairing green on a plain Attack becomes no mark; act 1, other cards and other verdicts stay (the second-copy warning is lifted in Judge now, batch 6)",
            PickReasons.LateActs(2, false, false, new("A", [], [], PickState.SecondCopy)).State == PickState.SecondCopy &&
            PickReasons.LateActs(1, false, false, new("A", [], [], PickState.SecondCopy)).State == PickState.SecondCopy &&
            PickReasons.LateActs(2, true, false, new("A", ["x"], [], PickState.PaysOff)).State == PickState.Plain &&
            PickReasons.LateActs(1, true, false, new("A", ["x"], [], PickState.PaysOff)).State == PickState.PaysOff &&
            PickReasons.LateActs(3, false, false, new("A", ["x"], [], PickState.PaysOff)).State == PickState.PaysOff &&
            PickReasons.LateActs(3, true, false, new("A", [], ["block"], PickState.Need)).State == PickState.Need &&
            PickReasons.EnoughBlockFromAct == 3);
        Check("own job: a speculative verdict on a card that gains Block, energy or draw becomes no mark; other verdicts and other cards stay",
            PickReasons.OwnJob(true, new("A", [], [], PickState.Speculative)).State == PickState.Plain &&
            PickReasons.OwnJob(false, new("A", [], [], PickState.Speculative)).State == PickState.Speculative &&
            PickReasons.OwnJob(true, new("A", [], [], PickState.TooLate)).State == PickState.TooLate);
        Check("needs: a listed card fills the need an empty deck has", Solved("INFLAME") == "damage");
        Check("needs: one card can fill two needs", Solved("PROWESS") == "damage,block");
        Check("needs: a card on no list fills nothing", Solved("STRIKE") == "" && !lists.Listed("STRIKE"));
        Check("needs: damage is open until the deck holds 4, copies counted",
            Solved("INFLAME", deck: Many("INFLAME", 3)) == "damage" && Solved("INFLAME", deck: Many("INFLAME", 4)) == "");
        Check("needs: block is open until 5, draw until 3",
            Solved("PLATE", deck: Many("PLATE", 4)) == "block" && Solved("PLATE", deck: Many("PLATE", 5)) == "" &&
            Solved("TRANCE", 2, deck: Many("TRANCE", 2)) == "draw" && Solved("TRANCE", 2, deck: Many("TRANCE", 3)) == "");
        Check("needs: a relic never counts toward the target, listed or strong",
            Solved("INFLAME", deck: Many("INFLAME", 3), relics: ["VAJRA"]) == "damage" &&
            Solved("PLATE", deck: Many("PLATE", 4), relics: ["SAI"]) == "block");
        SolveLists stretch = SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"PLATE\"]", "\"PLATE\",\"CARD.CHO_KI\"]")))!;
        string ChoKi(string[]? deck = null, string[]? relics = null) =>
            string.Join(",", stretch.Solved("FOOL", "CARD.CHO_KI", 1, deck ?? [], relics ?? []));
        Check("needs: Cho Ki fills Block only when a card or relic already gives Stretch",
            ChoKi() == "" && ChoKi(deck: ["PLATE"]) == "" && ChoKi(deck: ["CARD.DEEP_STRETCH"]) == "block" &&
            ChoKi(relics: ["RELIC.EXERCISE_MAT"]) == "block" && ChoKi(deck: ["CARD.CHO_KI"]) == "");
        SolveLists chorusLists = SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"PLATE\"]", "\"PLATE\",\"CARD.CHO_CHORUS\"]")))!;
        Check("needs: a Block-list Cho Chorus fills no Block need, any deck",
            chorusLists.Solved("FOOL", "CARD.CHO_CHORUS", 1, [], []).Count == 0 &&
            chorusLists.Solved("FOOL", "CARD.CHO_CHORUS", 1, [], ["RELIC.EXERCISE_MAT"]).Count == 0);
        CardReasons Chorus(int feeders) =>
            PickReasons.Judge("Cho Chorus", ["Wah Sweep"], [], false, false, true, true, 1, fed: feeders + 1,
                feederCards: feeders, deckSize: 15, feedersNeeded: SolveLists.ChorusFeeders(15));
        Check("needs: damage is live in act 1 only",
            Solved("INFLAME", 1) == "damage" && Solved("INFLAME", 2) == "" && Solved("INFLAME", 3) == "");
        Check("needs: block is live in every act",
            Solved("PLATE", 1) == "block" && Solved("PLATE", 2) == "block" && Solved("PLATE", 3) == "block");
        Check("needs: draw is live from act 2",
            Solved("TRANCE", 1) == "" && Solved("TRANCE", 2) == "draw" && Solved("TRANCE", 3) == "draw");
        Check("needs: energy is never a need, but the card is still on a list",
            Solved("PYRE", 1) == "" && Solved("PYRE", 2) == "" && Solved("PYRE", 3) == "" && lists.Listed("PYRE"));
        Check("needs: Stars are only the Regent's, and one is enough",
            Solved("GENESIS") == "" && Solved("GENESIS", 1, "REGENT") == "stars" &&
            Solved("GENESIS", 3, "CHARACTER.REGENT") == "stars" && Solved("GENESIS", 1, "REGENT", ["GENESIS"]) == "");
        Check("multi: open until the deck holds 1 in act 1 and 2 in acts 2 and 3, copies counted",
            Solved("CLAP") == "multi" && Solved("CLAP", deck: ["WHIRL"]) == "" &&
            Solved("CLAP", 2, deck: ["WHIRL"]) == "multi" && Solved("CLAP", 2, deck: ["WHIRL", "CLAP"]) == "" &&
            Solved("CLAP", 3, deck: ["CLAP"]) == "multi" && Solved("CLAP", 3, deck: Many("CLAP", 2)) == "");
        // The open all-enemy need counts until the Decimillipede elite is fought, never in Act 3.
        const string deci = "ENCOUNTER.DECIMILLIPEDE_ELITE";
        CardFacts clap = new(new SynergyItem("CLAP", "CLAP"), "CLAP", "Attack", "Common", false, 1, -1, false, false, true, new HashSet<string>(), new Dictionary<string, int>());
        CardReasons Aoe(int act, bool? fought, bool blocks = false) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, act, 10, 0, [], [], null, lists, null, null, fought), [blocks ? clap with { GainsBlock = true } : clap])[0];
        bool NeedMulti(CardReasons c) => c.State == PickState.Need && c.Solves.Contains(SolveLists.Multi);
        Check("all-enemy need until Decimillipede: counts in act 1, in act 2 before it (another elite fought is not the fact), and with an unknown fact",
            deci == PickReasons.AllEnemyUntilEncounter && Aoe(1, false).State == Aoe(1, null).State && Aoe(1, true).State == Aoe(1, null).State && Aoe(1, null).State is PickState.Need or PickState.SoftNeed && NeedMulti(Aoe(2, false)) &&
            NeedMulti(Aoe(2, null)) && NeedMulti(Aoe(3, null)));
        Check("all-enemy need until Decimillipede: off once it is fought in act 2, and off in act 3 (green gone, not just softened)",
            !PickReasons.AllEnemyNeedClosed(1, true) && PickReasons.AllEnemyNeedClosed(2, true) && PickReasons.AllEnemyNeedClosed(3, false) &&
            !PickReasons.AllEnemyNeedClosed(2, false) && !PickReasons.AllEnemyNeedClosed(2, null) && !PickReasons.AllEnemyNeedClosed(3, null) &&
            !Aoe(2, true).Green && !Aoe(3, false).Green && !Aoe(2, true).Solves.Contains(SolveLists.Multi) && !Aoe(3, false).Solves.Contains(SolveLists.Multi));
        Check("all-enemy need until Decimillipede: a card with another reason keeps it when the need goes",
            Aoe(2, true, true).Solves.Contains(SolveLists.FewBlock) && !Aoe(2, true, true).Solves.Contains(SolveLists.Multi) &&
            Aoe(2, false, true).Solves.Contains(SolveLists.FewBlock) && Aoe(2, false, true).Solves.Contains(SolveLists.Multi));
        AdviceFile? keepFile = Rules.Current;
        try
        {
            Rules.Use(AdviceFile.Parse(Encoding.UTF8.GetBytes(Rules.Builtin.Root.ToJsonString().Replace("\"AllEnemyNeedEnds\":true", "\"AllEnemyNeedEnds\":false")))!);
            Check("all-enemy need until Decimillipede: switched off in the advice file it is today's behaviour in every act",
                !PickReasons.AllEnemyNeedClosed(2, true) && !PickReasons.AllEnemyNeedClosed(3, true) && NeedMulti(Aoe(2, true)) && NeedMulti(Aoe(3, true)));
        }
        finally
        {
            Rules.Use(keepFile);
        }
        Check("multi: soft in act 1 below Ascension 8 only, and a file without the list still loads",
            SolveLists.Soft("multi", 1, 0, 1) && SolveLists.Soft("multi", 1, 7, 1) && !SolveLists.Soft("multi", 1, 8, 1) &&
            !SolveLists.Soft("multi", 2, 0, 1) && !SolveLists.Soft("damage", 1, 0, 1) &&
            SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"multi\":[\"CLAP\",\"WHIRL\"],", "")))
                is { } bare && bare.Solved("IRONCLAD", "CLAP", 1, [], []).Count == 0);
        Check("state: a soft need alone is yellow, with a link it is green for the link, a firm need stays green",
            PickReasons.Judge("A", [], ["multi"], false, true, false, true, 1, soft: true).State == PickState.SoftNeed &&
            PickReasons.Judge("A", ["x"], ["multi"], false, true, false, true, 1, soft: true).State == PickState.PaysOff &&
            PickReasons.Judge("A", [], ["multi"], false, true, false, true, 1).State == PickState.Need &&
            PickReasons.Judge("A", [], [], false, true, false, true, 1, soft: true).State == PickState.Plain);
        Check("state: a Power the deck already holds is never marked, a need or a link or not",
            PickReasons.Judge("A", [], ["damage"], false, true, false, true, 1, ownedPower: true).State == PickState.Plain &&
            PickReasons.Judge("A", ["x"], [], false, true, false, true, 1, ownedPower: true).State == PickState.Plain &&
            PickReasons.Judge("A", [], ["damage"], false, true, true, true, 3, ownedPower: true).State == PickState.Plain);
        Check("state: an X-cost card with little energy behind it is never marked",
            PickReasons.Judge("A", ["x"], ["damage"], false, true, true, true, 2, xStarved: true).State == PickState.Plain &&
            PickReasons.Judge("A", ["x"], [], false, true, true, true, 2).State == PickState.PaysOff);
        Check("covered: a covered card the deck feeds from 2 sources keeps its mark",
            PickReasons.Judge("A", ["x", "y"], ["draw"], true, true, true, true, 2, fed: 2).State == PickState.Need &&
            PickReasons.Judge("A", ["x"], ["draw"], true, true, true, true, 2, fed: 1).State == PickState.Plain &&
            PickReasons.Judge("A", [], ["damage"], true, true, true, true, 2).State == PickState.Plain);
        Check("free power: a Sly Power with 3 discard cards behind it keeps its mark as a second copy",
            PickReasons.FreePower(true, true, 3) && !PickReasons.FreePower(true, true, 2) &&
            !PickReasons.FreePower(false, true, 3) && !PickReasons.FreePower(true, false, 3) &&
            PickReasons.Judge("A", ["x"], [], false, true, true, true, 2, enough: true, fed: 3, ownedPower: true,
                freePower: true).State == PickState.PaysOff &&
            PickReasons.Judge("A", ["x"], [], false, true, true, true, 2, fed: 3, ownedPower: true, freePower: true,
                manyCopies: true).State == PickState.Plain);
        JsonObject regent = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"SMITH":[["forge","star spending","star-cost cards"],["stars"]],
                          "FALL":[["star spending","star-cost cards"],["stars"]],
                          "GAMMA":[["star spending","star-cost cards"],["stars"]],
                          "VEN":[["star gain","stars"],[]],"SOLAR":[["star gain","stars"],[]],
                          "GAMBLE":[["star gain","star spending","star-cost cards","stars"],["stars"]],
                          "REFINE":[["forge"],[]],"SPOILS":[["forge"],[]],"PARRY":[["blade upgrades"],[]]},
                        "relics":{"RIGHT":[["star gain","stars"],[]]}}}
            """)!.AsObject();
        SynergyItem RC(string id) => new(id, id.ToLowerInvariant());
        SynergyItem right = new("RIGHT", "right", Relic: true);
        JsonObject defect = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"HOTFIX":[["exhaust","lightning focus","frost focus"],[]],
                          "DEFRAG":[["lightning focus","frost focus"],[]],
                          "ZAP":[["lightning"],["lightning focus","lightning slots"]],
                          "COOL":[["frost"],["frost focus","frost slots"]],
                          "CHARGE":[["card Block"],["stretch"]]},
                        "relics":{"CORE":[["lightning"],["lightning focus"]]}}}
            """)!.AsObject();
        SynergyItem core = new("CORE", "core", Relic: true);
        Check("focus: a Focus card that Exhausts gets no mark until 4 owned cards and relics want Focus",
            SolveLists.FocusCommitted == 4 &&
            Synergy.FocusEarly(defect, RC("HOTFIX"), [RC("ZAP"), core, RC("CHARGE"), RC("NOROW")], 4) &&
            Synergy.FocusEarly(defect, RC("HOTFIX"), [RC("ZAP"), RC("COOL"), core, RC("HOTFIX"), RC("DEFRAG")], 4) &&
            Synergy.FocusEarly(defect, RC("HOTFIX"), [RC("ZAP"), RC("ZAP"), RC("COOL"), core], 4) &&
            Synergy.OrbCards(defect, RC("HOTFIX"), [RC("ZAP"), RC("ZAP"), RC("COOL"), core]) == 4 &&
            PickReasons.SlotWords("CARD.CAPACITOR", 4) == "4 Orb cards in your deck" &&
            PickReasons.SlotWords("CARD.CAPACITOR", 2) == null && PickReasons.SlotWords("CARD.MODDED", 3) == "3 Orb cards in your deck" && PickReasons.SlotWords("CARD.ZAP", 9) == null &&
            PickReasons.SlotWords("CARD.CAPACITOR", 9, 1) != null && PickReasons.SlotWords("CARD.CAPACITOR", 9, 2) == null &&
            PickReasons.SlotPlentyWords("CARD.CAPACITOR", 9, 2) == "situational, you already have 2" &&
            PickReasons.SlotPlentyWords("CARD.CAPACITOR", 9, 1) == null && PickReasons.SlotPlentyWords("CARD.CAPACITOR", 2, 2) == null &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, heldCopy: true, strong: "s", strongAgain: true).State == PickState.Strong &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, heldCopy: true, strong: "s").State == PickState.SecondCopy &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, manyCopies: true, plenty: "p") is { State: PickState.BarelyFed, Detail: "p" } &&
            PickReasons.Words([PickReasons.Judge("Need", ["y"], [], false, false, false, true, 3),
                PickReasons.Judge("Count", [], [], false, true, false, true, 3, strong: "s")]).StartsWith("[gold]Count[/gold]") &&
            PickReasons.UproarWords("CARD.UPROAR", 3, 2, 1) == "only 2 big Attacks in your deck" &&
            PickReasons.UproarWords("CARD.UPROAR", 3, 0, 0) == "no big Attacks in your deck" &&
            PickReasons.UproarWords("CARD.UPROAR", 1, 0, 0) == null && PickReasons.UproarWords("CARD.UPROAR", 2, 0, 0) != null &&
            PickReasons.UproarWords("CARD.UPROAR", 3, 0, 0, 1) == null && PickReasons.UproarWords("CARD.UPROAR", 3, 3, 0) == null &&
            PickReasons.UproarWords("CARD.UPROAR", 3, 0, 2) == null && PickReasons.UproarWords("CARD.CLAW", 3, 0, 0) == null &&
            PickReasons.Judge("A", ["y"], [], false, false, false, true, 3, dicey: "d") is { State: PickState.BarelyFed, Detail: "d" } &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, dicey: "d").State == PickState.Plain &&
            !Synergy.FocusEarly(defect, RC("DEFRAG"), [], 4) && !Synergy.FocusEarly(defect, RC("ZAP"), [], 4));
        JsonObject sad = JsonNode.Parse("""
            {"synergy":{"cards":{"CARD.JEST":[["sadness"],[]],"CARD.MOURNING_BLOW":[["sadness"],["sadness"]],
                                 "CARD.RUMMAGE":[["sadness"],[]],"CARD.PUNCH_OF_JOY":[[],["sadness"]],
                                 "CARD.GROWTH":[[],["sadness"]],"CARD.OPTIMISM":[[],["sadness"]],
                                 "CARD.ANGUISH":[[],["sadness"]]},
                        "relics":{}}}
            """)!.AsObject();
        SynergyItem Sd(string id) => new("CARD." + id, id.ToLowerInvariant());
        List<SynergyItem> twoMakersTwoRemovers = [Sd("JEST"), Sd("MOURNING_BLOW"), Sd("PUNCH_OF_JOY"), Sd("GROWTH")];
        Check("sadness: a remover needs more makers than removers held, a payoff needs 3 makers",
            SolveLists.SadnessPayoffMakers == 3 &&
            Synergy.SadnessStarved(sad, Sd("OPTIMISM"), twoMakersTwoRemovers, 3) &&
            !Synergy.SadnessStarved(sad, Sd("OPTIMISM"), [.. twoMakersTwoRemovers, Sd("RUMMAGE")], 3) &&
            !Synergy.SadnessStarved(sad, Sd("OPTIMISM"), [Sd("JEST")], 3) &&
            Synergy.SadnessStarved(sad, Sd("OPTIMISM"), [], 3) &&
            Synergy.SadnessStarved(sad, Sd("ANGUISH"), twoMakersTwoRemovers, 3) &&
            !Synergy.SadnessStarved(sad, Sd("ANGUISH"), [Sd("JEST"), Sd("JEST"), Sd("RUMMAGE")], 3) &&
            !Synergy.SadnessStarved(sad, Sd("JEST"), [], 3) && !Synergy.SadnessStarved(sad, Sd("RUMMAGE"), [], 3));
        // Regent screens whose Stars all came from starters (Venerate, Falling Star, Divine Right): Royal Gamble and Child of the Stars
        // must not name them. A link resting on starters alone names nothing; one added maker brings the link back, starters named beside it.
        JsonObject regentStart = JsonNode.Parse("""
            {"basic":["FALL","VEN"],
             "synergy":{"cards":{"FALL":[["star spending","star-cost cards"],["stars"]],"VEN":[["star gain","stars"],[]],
                                 "GLOW":[["star gain","stars"],[]],"CHILD":[["block scaling"],["star spending"]],
                                 "GAMBLE":[["star gain","star spending","star-cost cards","stars"],["stars"]]},
                        "relics":{"RELIC.DIVINE_RIGHT":[["star gain","stars"],[]]}}}
            """)!.AsObject();
        SynergyItem divine = new("RELIC.DIVINE_RIGHT", "divine", Relic: true);
        List<string> StartNamed(string id, params SynergyItem[] owned) =>
            Synergy.Of(regentStart, "REGENT", RC(id), owned, PickReasons.NotALink) is { } syn
                ? syn.Wants.Concat(syn.Gives).SelectMany(l => l.Names).Distinct().Order().ToList() : [];
        Check("starters: a link resting on starter cards and relics alone names nothing; an added card brings it back with the starters beside it",
            PickReasons.StarterRelics.Contains("RELIC.DIVINE_RIGHT") &&
            StartNamed("GAMBLE", RC("FALL"), RC("VEN"), divine) is [] && StartNamed("CHILD", RC("FALL"), RC("VEN"), divine) is [] &&
            string.Join(",", StartNamed("GAMBLE", RC("FALL"), RC("VEN"), RC("GLOW"), divine)) == "divine,glow,ven");
        Check("starved: an unmarked row the rules call Star- or X-starved is barred, so the model never leads with it",
            CardJudge.BarredWhy([new CardFacts(RC("GAMBLE"), "gamble", "Skill", "Uncommon", false, 0, 5, false, true, false,
                    new HashSet<string>(), new Dictionary<string, int>())], [],
                rules: [new CardReasons("gamble", [], [], PickState.Plain, "x") { Starved = true }]) is { Count: 1 } bar &&
            bar[0] == CardJudge.WhyStarved);
        Check("stars: a Star-cost card is starved once Star-cost cards outnumber Star makers, relics counted",
            Synergy.StarStarved(regent, RC("SMITH"), [RC("FALL"), RC("GAMMA"), RC("VEN"), right]) &&
            !Synergy.StarStarved(regent, RC("GAMMA"), [RC("FALL"), RC("VEN"), right]) &&
            !Synergy.StarStarved(regent, RC("SMITH"), [RC("FALL"), RC("GAMMA"), RC("VEN"), RC("SOLAR"), right]) &&
            Synergy.StarStarved(regent, RC("FALL"), []) &&
            // Royal Gamble makes Stars but costs them up front: starved with no makers or with
            // Venerate and Divine Right (5 >= 2 x 2), not with a third maker.
            Synergy.StarStarved(regent, RC("GAMBLE"), [], 5) && Synergy.StarStarved(regent, RC("GAMBLE"), [RC("FALL"), RC("VEN"), right], 5) &&
            !Synergy.StarStarved(regent, RC("GAMBLE"), [RC("FALL"), RC("VEN"), RC("SOLAR"), right], 5) &&
            !Synergy.StarStarved(regent, RC("VEN"), []) &&
            Synergy.StarStarved(regent, RC("SMITH"), [RC("VEN"), RC("SOLAR"), right], 6) &&
            !Synergy.StarStarved(regent, RC("SMITH"), [RC("VEN"), RC("SOLAR"), right], 5) &&
            !Synergy.StarStarved(regent, RC("SMITH"), [RC("VEN"), RC("VEN"), RC("SOLAR"), right], 6) &&
            PickReasons.Judge("A", ["x"], ["damage"], false, true, false, true, 1, starStarved: true).State == PickState.Plain);
        Check("stars: a deck with as many Star-cost cards as Star makers is short, and the Stars need reopens",
            Synergy.StarShort(regent, [RC("FALL"), RC("GAMMA"), RC("VEN"), right]) &&
            !Synergy.StarShort(regent, [RC("FALL"), RC("GAMMA"), RC("VEN"), RC("SOLAR"), right]) &&
            !Synergy.StarShort(regent, [RC("VEN")]) && !Synergy.StarShort(regent, []) &&
            string.Join(",", lists.Solved("REGENT", "GENESIS", 1, ["GENESIS"], [])) == "" &&
            string.Join(",", lists.Solved("REGENT", "GENESIS", 1, ["GENESIS"], [], starShort: true)) == "stars" &&
            string.Join(",", lists.Solved("IRONCLAD", "GENESIS", 1, ["GENESIS"], [], starShort: true)) == "");
        Check("void form: yellow with its own line when nothing else marks it; a held copy stays unmarked",
            PickReasons.Judge("V", [], [], false, true, true, true, 1, voidForm: true).State == PickState.FreePlays &&
            PickReasons.Judge("V", [], [], false, true, true, true, 3, voidForm: true).State == PickState.FreePlays &&
            PickReasons.Judge("V", ["x"], [], false, true, true, true, 1, voidForm: true).State == PickState.PaysOff &&
            PickReasons.Judge("V", [], [], false, true, true, true, 1, voidForm: true, ownedPower: true).State == PickState.Plain &&
            PickReasons.Words([PickReasons.Detailed(new CardReasons("V", [], [], PickState.FreePlays), 0, 0, 6)])
                .EndsWith("[gold]V[/gold]: 6 of your cards cost 2 or more") &&
            PickReasons.FreePlaysWords(1) == "1 of your cards costs 2 or more");
        Check("soft: a green card goes yellow when it is situational or a copy is held; other marks stay",
            PickReasons.Judge("A", [], ["draw"], false, true, false, true, 2, situational: true).State == PickState.Situational &&
            PickReasons.Judge("A", ["x"], [], false, true, false, true, 2, heldCopy: true).State == PickState.SecondCopy &&
            PickReasons.Judge("A", [], ["draw"], false, true, false, true, 2, situational: true, heldCopy: true).State == PickState.Situational &&
            PickReasons.Judge("A", [], [], false, false, false, false, 2, situational: true, heldCopy: true).State == PickState.TooLate &&
            PickReasons.Judge("A", ["x"], ["draw"], false, true, false, true, 2, heldCopy: true, manyCopies: true).State == PickState.Plain &&
            PickReasons.Situational.Contains("CARD.RESTLESSNESS") &&
            PickReasons.Words([new CardReasons("A", [], [], PickState.Situational), new CardReasons("B", [], [], PickState.SecondCopy)])
                .Contains("[gold]A[/gold]: " + PickReasons.SituationalLine + "\n[gold]B[/gold]: " + PickReasons.SecondCopyLine));
        Check("multi: an all-enemy attack is fed on its own, a multi Power or an unlisted attack is not",
            lists.HitsAllAlone("CLAP", true) && !lists.HitsAllAlone("CLAP", false) && !lists.HitsAllAlone("STRIKE", true));
        Check("late: a Common that fills the multi-enemy need is still green late in the run",
            PickReasons.Judge("A", [], ["multi"], false, true, false, true, 2, lateCommon: true).State == PickState.Need &&
            PickReasons.Judge("A", [], ["multi"], false, true, false, true, 3, lateCommon: true).State == PickState.Need &&
            PickReasons.Judge("A", [], ["draw"], false, true, false, true, 2, lateCommon: true).State == PickState.TooLate);
        Check("gamble: Hidden Gem is yellow in every act, never too late; a third copy is unmarked",
            PickReasons.Gambles.Contains("CARD.HIDDEN_GEM") &&
            PickReasons.Judge("A", [], [], false, false, false, false, 1, gamble: true).State == PickState.Gamble &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, gamble: true, lateCommon: true).State == PickState.Gamble &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3).State == PickState.TooLate &&
            PickReasons.Judge("A", [], [], false, false, false, false, 2, gamble: true, manyCopies: true).State == PickState.Plain &&
            PickReasons.Words([PickReasons.Detailed(new CardReasons("A", [], [], PickState.Gamble), 0, 0, 0, 22)])
                .EndsWith("[gold]A[/gold]: 22 cards, you'll draw the Replay card often") &&
            PickReasons.GambleWords(24).EndsWith("card often") && PickReasons.GambleWords(25) == "25 cards, you'll draw the Replay card less often");
        Check("always good: Alchemize and Dark Shackles are at least yellow, keep a green, a third copy is unmarked",
            PickReasons.AlwaysGood.ContainsKey("CARD.ALCHEMIZE") && PickReasons.AlwaysGood.ContainsKey("CARD.DARK_SHACKLES") &&
            PickReasons.Judge("A", [], [], false, false, false, false, 1, always: "x").State == PickState.AlwaysGood &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, always: "x", lateCommon: true).State == PickState.AlwaysGood &&
            PickReasons.Judge("A", ["y"], [], false, false, false, true, 2, always: "x").Green &&
            PickReasons.Judge("A", [], [], false, false, false, false, 2, always: "x", manyCopies: true).State == PickState.Plain &&
            PickReasons.Words([PickReasons.Detailed(PickReasons.Judge("A", [], [], false, false, false, false, 3, always: "why"), 0, 0, 0)])
                .EndsWith("[gold]A[/gold]: why") &&
            PickReasons.AlwaysLine("CARD.WHITE_NOISE", 0, false) == "a free Power every fight" &&
            PickReasons.AlwaysLine("CARD.MYTHIC_FORM", 0, false) == "great in any deck, costly" &&
            PickReasons.AlwaysLine(PickReasons.Supercritical, 2, false) == null &&
            PickReasons.AlwaysLine(PickReasons.Supercritical, 3, false) == "3 of your cards cost 2 or more" &&
            PickReasons.AlwaysLine(PickReasons.Supercritical, 0, true) == PickReasons.XCostLine &&
            PickReasons.HungryWords("CARD.VOLTAIC", 3) == "only 3 Lightning sources in your deck" &&
            PickReasons.HungryWords("CARD.VOLTAIC", 4) == null && PickReasons.HungryWords("CARD.VOLTAIC", 0) == null &&
            PickReasons.HungryWords("CARD.ZAP", 1) == null &&
            PickReasons.Judge("A", ["y"], [], false, false, false, true, 2, hungry: "h") is { Green: false, State: PickState.BarelyFed, Detail: "h" } &&
            PickReasons.Words([PickReasons.Judge("A", ["y"], [], false, false, false, true, 2, hungry: "h")]).EndsWith("[gold]A[/gold]: h") &&
            !PickReasons.SkipIsGood(3, [new CardReasons("A", [], [], PickState.AlwaysGood)]) &&
            PickReasons.SkipIsGood(3, [new CardReasons("A", [], [], PickState.Gamble)]));
        Check("block: taking 1.25x what winners take makes Block a need; enough Block is said on an unmarked Block card",
            SolveLists.TakingDamage(new(50, 40, 9, 9)) && !SolveLists.TakingDamage(new(49, 40, 9, 9)) && !SolveLists.TakingDamage(null) &&
            !SolveLists.TakingDamage(new(5, 0, 9, 9)) && SolveLists.HurtKey(new(41.4, 22.5, 9, 9)) == "hurt:41:22" &&
            SolveLists.WeakBlock(new(50, 40, 12, 10)) && !SolveLists.WeakDamage(new(50, 40, 12, 10)) &&
            SolveLists.WeakDamage(new(50, 40, 15, 12)) && !SolveLists.WeakBlock(new(50, 40, 15, 12)) &&
            !SolveLists.WeakDamage(new(30, 40, 15, 12)) && !SolveLists.TakingLong(new(50, 40, 15, 0)) &&
            SolveLists.SlowKey(new(50, 40, 15.4, 12.2)) == "slow:15:12" && SolveLists.SlowNeed("slow:15:12") &&
            PickReasons.SolveWords("slow:15:12") == "15 turns in your last 3 fights, winners take 12" &&
            PickReasons.Judge("A", [], ["slow:15:12"], false, true, false, true, 3, lateCommon: true).State == PickState.Need &&
            PickReasons.Judge("A", [], ["x"], false, true, false, true, 3, unfed: true).State == PickState.TooLate &&
            PickReasons.Judge("A", [], ["x"], false, true, false, true, 2, unfed: true).State == PickState.Unfed &&
            SolveLists.BlockNeed("hurt:41:22") && SolveLists.BlockNeed(SolveLists.FewBlock) &&!SolveLists.BlockNeed("damage") &&
            PickReasons.SolveWords("hurt:41:22") == "41 damage taken in your last 3 fights, winners take 22" &&
            PickReasons.Judge("A", [], ["hurt:41:22"], false, false, false, true, 3, lateCommon: true).State == PickState.Need &&
            PickReasons.Words([PickReasons.Judge("A", [], ["hurt:41:22"], false, false, false, true, 2)])
                .EndsWith("[gold]A[/gold]: 41 damage taken in your last 3 fights, winners take 22") &&
            PickReasons.EnoughBlockWords(true, [], 9, 3) == "9 Block cards in your deck already" &&
            PickReasons.EnoughBlockWords(true, [], 9, 1) == null && PickReasons.EnoughBlockWords(true, [], 9, 2) == null && PickReasons.EnoughBlockFromAct == 3 &&
            PickReasons.EnoughBlockWords(true, ["hurt:41:22"], 9, 3) == null && PickReasons.EnoughBlockWords(false, [], 9, 3) == null &&
            PickReasons.EnoughBlockWords(true, [], 4, 3) == null &&
            PickReasons.Judge("A", [], [], false, true, false, true, 2, enoughBlock: "e") is { Green: false, State: PickState.EnoughBlock } &&
            PickReasons.Judge("A", ["y"], [], false, true, false, true, 2, enoughBlock: "e").Green &&
            PickReasons.Judge("A", [], [], false, true, false, true, 2, enoughBlock: "e", manyCopies: true).State == PickState.Plain &&
            PickReasons.Words([new CardReasons("A", [], [], PickState.EnoughBlock, "e")]) == PickReasons.Nothing + "\n[gold]A[/gold]: e" &&
            PickReasons.SkipIsGood(2, [new CardReasons("A", [], [], PickState.EnoughBlock, "e")]) &&
            PickReasons.StartOnly.Contains("RELIC.CRACKED_CORE"));
        // Draft rule: cards that stack Plating are green at any copy count and over the Block surplus line.
        CardReasons Plating(bool held, bool many, bool block) => PickReasons.Judge("Stone Armor", [], [], false, true, false, true, 2,
            ownedPower: held, heldCopy: held, manyCopies: many, copies: held ? 2 : 0, enoughBlock: block ? "e" : null,
            stackingLine: PickReasons.StackingLine);
        Check("stacking scaler: Stone Armor is green as a first, second and third copy, over the Block surplus; a plain Block card is still EnoughBlock",
            Plating(false, false, true) is { Green: true, State: PickState.Strong } &&
            Plating(true, false, true).Green && Plating(true, true, true) is { Green: true, Detail: var detail1 } && detail1 == PickReasons.StackingLine &&
            PickReasons.StackingScalers.SetEquals(["CARD.STONE_ARMOR", "CARD.ETERNAL_ARMOR", "CARD.NEUTRON_AEGIS", "CARD.HIDDEN_ROOTS"]) &&
            PickReasons.StackingLineOf("CARD.HIDDEN_ROOTS") == PickReasons.StretchStackingLine &&
            PickReasons.StackingLineOf("CARD.STONE_ARMOR") == PickReasons.StackingLine &&
            PickReasons.StackingLineOf("CARD.DEFEND") == null &&
            PickReasons.Judge("Defend", [], [], false, true, false, true, 2, enoughBlock: "e").State == PickState.EnoughBlock &&
            PickReasons.Judge("Defend", [], [], false, true, false, true, 2, manyCopies: true, enoughBlock: "e").State == PickState.Plain);
        Check("orb kinds: Compile Driver is green at any floor with 3 kinds of Orb, by its count",
            PickReasons.KindWords("CARD.COMPILE_DRIVER", 4) == "your deck makes 4 kinds of Orb" &&
            PickReasons.KindWords("CARD.COMPILE_DRIVER", 2) == null && PickReasons.KindWords("CARD.ZAP", 5) == null &&
            PickReasons.Judge("A", [], ["draw"], false, true, false, true, 3, lateCommon: true).State == PickState.TooLate &&
            PickReasons.Judge("A", [], ["draw"], false, true, false, true, 3, lateCommon: true, strong: "s") is { Green: true, State: PickState.Strong } &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, strong: "s", manyCopies: true).State == PickState.Plain &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, strong: "s", heldCopy: true).State == PickState.SecondCopy &&
            PickReasons.Words([PickReasons.Judge("A", [], [], false, true, false, true, 3, strong: "s")]).EndsWith("[gold]A[/gold]: s") &&
            !PickReasons.SkipIsGood(3, [new CardReasons("A", [], [], PickState.Strong, "s")]));
        Check("block: a Block card that Exhausts does not count toward enough Block",
            SolveLists.CountsAsBlock(true, false) && !SolveLists.CountsAsBlock(true, true) &&
            !SolveLists.CountsAsBlock(false, false) &&
            SolveLists.NeedsMoreBlock(true, 9 - 4) && !SolveLists.NeedsMoreBlock(true, 9));
        Check("thin: BEGONE! is yellow while the deck holds a Strike or a curse, late too; a green mark stays",
            PickReasons.Thinners.Contains("CARD.BEGONE") && PickReasons.ThinTarget("CARD.STRIKE_REGENT", false) &&
            PickReasons.ThinTarget("CARD.CLUMSY", true) && !PickReasons.ThinTarget("CARD.DEFEND_REGENT", false) &&
            PickReasons.Judge("A", [], [], false, false, false, false, 1, thin: true).State == PickState.Thin &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, thin: true).State == PickState.Thin &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3).State == PickState.TooLate &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, thin: true, manyCopies: true).State != PickState.Thin &&
            PickReasons.Judge("A", ["x"], ["damage"], false, true, false, true, 1, thin: true).Green &&
            PickReasons.Words([PickReasons.Detailed(new CardReasons("A", [], [], PickState.Thin), 4, 1, 0)])
                .EndsWith("[gold]A[/gold]: 4 Strikes, 1 curse to remove in combat") &&
            PickReasons.ThinWords(1, 0) == "1 Strike to remove in combat" &&
            PickReasons.ThinWords(0, 2) == "2 curses to remove in combat");
        Check("thin: 4 Strikes or 2 curses is green, 2-3 Strikes yellow, 1 Strike or 1 curse nothing",
            PickReasons.ThinLevel(4, 0) == 2 && PickReasons.ThinLevel(0, 2) == 2 && PickReasons.ThinLevel(1, 2) == 2 &&
            PickReasons.ThinLevel(3, 1) == 1 && PickReasons.ThinLevel(2, 0) == 1 && PickReasons.ThinLevel(1, 1) == 0 &&
            PickReasons.ThinLevel(0, 1) == 0 && PickReasons.ThinLevel(0, 0) == 0 &&
            PickReasons.ThinCurse(true, false) && !PickReasons.ThinCurse(true, true) && !PickReasons.ThinCurse(false, false) &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, thin: true, thinStrong: true) is { Green: true, State: PickState.ThinStrong } &&
            PickReasons.Judge("A", [], [], false, false, true, true, 2, thin: true, thinStrong: true).State == PickState.ThinStrong &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, thin: true, thinStrong: true, manyCopies: true).State == PickState.Plain &&
            PickReasons.Judge("A", ["x"], ["damage"], false, true, false, true, 1, thin: true, thinStrong: true).State == PickState.Need &&
            !PickReasons.SkipIsGood(3, [new CardReasons("A", [], [], PickState.ThinStrong)]) &&
            PickReasons.Words([PickReasons.Detailed(new CardReasons("A", [], [], PickState.ThinStrong), 4, 1, 0)])
                .EndsWith("[gold]A[/gold]: 4 Strikes, 1 curse to remove in combat"));
        // Held cards that remove Strikes/curses in a fight shrink what is left to thin (ThinCovers); the cover is split to leave the lowest level.
        string thinDataPath = Environment.GetEnvironmentVariable("SMST_CARD_DATA") ?? @"E:\GitHub repos\slay-my-stats\card_data.json";
        JsonObject? thinData = File.Exists(thinDataPath) ? JsonNode.Parse(File.ReadAllText(thinDataPath))!.AsObject() : null;
        CardCatalog thinCatalog = new(thinData);
        int HeldCover(params string[] held) => held.Sum(h => PickReasons.ThinCover(h, thinCatalog.Facts(new SynergyItem(h, h[(h.IndexOf('.') + 1)..])).Vars));
        (int s, int c) left4 = PickReasons.ThinLeft(4, 0, HeldCover("CARD.BEGONE", "CARD.CHARGE"));
        (int s, int c) left5 = PickReasons.ThinLeft(5, 0, HeldCover("CARD.BEGONE"));
        (int s, int c) left42 = PickReasons.ThinLeft(4, 2, HeldCover("CARD.CHARGE"));
        Check("thin cover: 4 Strikes with BEGONE! and CHARGE!! held leave 1 Strike, level 0, no thin mark",
            left4 == (1, 0) && PickReasons.ThinLevel(left4.s, left4.c) == 0 &&
            PickReasons.ThinWords(1, 0) == "1 Strike to remove in combat");
        Check("thin cover: 4 Strikes with nothing held stay level 2 (green)",
            PickReasons.ThinLeft(4, 0, 0) == (4, 0) && PickReasons.ThinLevel(4, 0) == 2);
        Check("thin cover: 5 Strikes with a BEGONE! held leave 4, level 2 (CardJudge passes no held copy for a Thinners card)",
            left5 == (4, 0) && PickReasons.ThinLevel(left5.s, left5.c) == 2 &&
            PickReasons.Thinners.Contains("CARD.BEGONE") &&
            PickReasons.Judge("A", [], [], false, false, false, false, 3, thin: true, thinStrong: true).State == PickState.ThinStrong);
        // 4 Strikes + 2 curses, cover 2: (4,0)->2, (3,1)->1, (2,2)->2; the lowest level is 1 at (3,1).
        Check("thin cover: the cover is split to leave the lowest level (4 Strikes, 2 curses, 2 cover -> 3 Strikes, 1 curse, level 1)",
            left42 == (3, 1) && PickReasons.ThinLevel(3, 1) == 1 && PickReasons.ThinLeft(1, 0, 5) == (0, 0) &&
            PickReasons.ThinLeft(2, 2, 1) == (2, 1) && PickReasons.ThinLeft(0, 0, 3) == (0, 0));
        Check("thin cover: BEGONE! and CHARGE!! are suggested; the covers are the five transformers, GUARDS! any number from the hand",
            PickReasons.Thinners.SetEquals(["CARD.BEGONE", "CARD.CHARGE"]) &&
            PickReasons.ThinCovers.SetEquals(["CARD.BEGONE", "CARD.CHARGE", "CARD.GUARDS", "CARD.FLORESCENCE", "CARD.SEANCE"]) &&
            PickReasons.ThinCoversAnyHand.SetEquals(["CARD.GUARDS"]) && PickReasons.ThinAnyHand == 4 &&
            PickReasons.Thinners.IsSubsetOf(PickReasons.ThinCovers));
        {
            // The cover the mod computes is read from the card's own data (card_data.json: SMST_CARD_DATA, else the sibling site repo's).
            List<string> wrong = [], notTransform = [];
            if (thinData == null) wrong.Add($"card_data.json not found at {thinDataPath}");
            else
                foreach (string id in PickReasons.ThinCovers)
                {
                    if (thinData[id] is not JsonObject card) { wrong.Add("missing card " + id); continue; }
                    int expect = PickReasons.ThinCoversAnyHand.Contains(id) ? PickReasons.ThinAnyHand
                        : (card["vars"] as JsonObject)?["Cards"] is { } cards ? (int)(double)cards : 1;
                    int got = HeldCover(id);
                    if (got != expect) wrong.Add($"{id} covers {got}, card data says {expect}");
                    if (!((string?)card["desc"] ?? "").Contains("Transform")) notTransform.Add(id);
                }
            Check("thin cover: every ThinCovers card's cover is its Cards var (1 with none; ThinAnyHand for any number)" +
                (wrong.Count == 0 ? "" : " (" + string.Join("; ", wrong) + ")"), wrong.Count == 0);
            Check("thin cover: every ThinCovers card still says Transform in card_data.json (a rework fails here)" +
                (notTransform.Count == 0 ? "" : " (" + string.Join(", ", notTransform) + ")"), notTransform.Count == 0);
        }
        Check("thin cover: the cover is the card's Cards var (CHARGE!! 2, SEANCE 1), 1 without, the rest of a hand for GUARDS!, 0 for other cards",
            PickReasons.ThinCover("CARD.CHARGE", new Dictionary<string, int> { ["Cards"] = 2 }) == 2 &&
            PickReasons.ThinCover("CARD.CHARGE", new Dictionary<string, int> { ["Cards"] = 3 }) == 3 &&
            PickReasons.ThinCover("CARD.BEGONE", new Dictionary<string, int>()) == 1 &&
            PickReasons.ThinCover("CARD.GUARDS", new Dictionary<string, int>()) == 4 &&
            PickReasons.ThinCover("CARD.STRIKE_REGENT", new Dictionary<string, int> { ["Cards"] = 2 }) == 0);
        {
            (int s, int c) leftGuards = PickReasons.ThinLeft(4, 0, HeldCover("CARD.GUARDS"));
            Check("thin cover: 4 Strikes with GUARDS! held leave 0, no mark", leftGuards == (0, 0) && PickReasons.ThinLevel(0, 0) == 0);
        }
        if (thinData != null)
        {
            // End to end through CardJudge: CHARGE!! offered, and the cover of what is held.
            SolveLists thinLists = SolveLists.Parse(Encoding.UTF8.GetBytes("{}"));
            JsonObject thinTable = JsonNode.Parse("""{"basic":[],"synergy":{"cards":{},"relics":{}}}""")!.AsObject();
            SynergyItem ThinItem(string id) => new(id, id[(id.IndexOf('.') + 1)..]);
            CardReasons ThinOffer(string offered, params string[] held) => Judge(thinLists, thinTable, thinCatalog, "REGENT",
                [.. Enumerable.Repeat(ThinItem("CARD.STRIKE_REGENT"), 4), .. held.Select(ThinItem)], [(ThinItem(offered), 1)], 1, 0, 3)[0];
            CardReasons chargeOffer = ThinOffer("CARD.CHARGE");
            Check("thin cover: CHARGE!! offered to 4 Strikes, nothing held, is a green thin mark: 4 Strikes to remove in combat",
                chargeOffer is { State: PickState.ThinStrong, Green: true } &&
                PickReasons.Words([PickReasons.Detailed(chargeOffer, 4, 0, 0)]).EndsWith("4 Strikes to remove in combat"));
            Check("thin cover: with BEGONE! and CHARGE!! held, 4 Strikes leave 1 and BEGONE! offered gets no thin mark",
                ThinOffer("CARD.BEGONE", "CARD.BEGONE", "CARD.CHARGE").State is not (PickState.Thin or PickState.ThinStrong));
        }
        Check("forge: a Forge card is speculative until 2 other owned cards Forge or use the blade",
            Synergy.ForgeEarly(regent, RC("SPOILS"), [], 2) && Synergy.ForgeEarly(regent, RC("SPOILS"), [RC("REFINE")], 2) &&
            Synergy.ForgeEarly(regent, RC("SPOILS"), [RC("SPOILS"), RC("REFINE")], 2) &&
            !Synergy.ForgeEarly(regent, RC("SPOILS"), [RC("REFINE"), RC("PARRY")], 2) &&
            !Synergy.ForgeEarly(regent, RC("VEN"), [], 2) &&
            PickReasons.Judge("A", ["x"], ["damage"], false, true, false, true, 1, forgeEarly: true).State == PickState.Speculative);
        Check("shivs: a Shiv maker with no payoff owned is never marked",
            PickReasons.Judge("A", ["x"], ["draw"], false, true, false, true, 2, noPayoff: true).State == PickState.Plain);
        Check("hand trick: fewer than 3 discard cards is yellow with its own line; Diadem links nothing; Nightmare always marked",
            PickReasons.HungryWords("CARD.HAND_TRICK", 1) == PickReasons.DiscardOne &&
            PickReasons.HungryWords("CARD.HAND_TRICK", 2) == "only 2 cards in your deck discard" &&
            PickReasons.HungryWords("CARD.HAND_TRICK", 3) == null &&
            PickReasons.HungryWords("CARD.VOLTAIC", 1) == PickReasons.HungryOne &&
            PickReasons.NoLinks.Contains("RELIC.DIAMOND_DIADEM") &&
            PickReasons.AlwaysLine("CARD.NIGHTMARE", 0, false) != null);
        // Sly with few discard sources: a Sly card is never green or a sure pick below SlyLeanSources
        // discard sources, shows the existing discard line, and is not barred.
        JsonObject slyTable = JsonNode.Parse("""
            {"basic":["CARD.SURVIVOR","CARD.ZAP"],
             "synergy":{"cards":{"CARD.SURVIVOR":[["block scaling","card Block","discard"],["stretch"]],
                          "CARD.PREPARED":[["card draw","discard","zero-cost"],[]],
                          "CARD.UNTOUCHABLE":[["block scaling","card Block"],["discard","stretch"]],
                          "CARD.FLICK_FLACK":[["attacks"],["discard","power:Vigor"]],
                          "CARD.HAND_TRICK":[["block scaling","card Block"],["discard","stretch"]],
                          "CARD.MASTER_PLANNER":[[],["discard"]],
                          "CARD.BLUR":[["block scaling","card Block"],["block scaling","stretch"]],
                          "CARD.ZAP":[["lightning","orb count"],["lightning focus","lightning slots"]],
                          "CARD.BALL_LIGHTNING":[["attacks","lightning","orb count"],["lightning focus","lightning slots"]]},
                        "relics":{}}}
            """)!.AsObject();
        CardCatalog slyCatalog = new(JsonNode.Parse("""
            {"CARD.UNTOUCHABLE":{"type":"Skill","rarity":"Common","energy":2,"keywords":["Sly"],"vars":{"Block":9}},
             "CARD.FLICK_FLACK":{"type":"Attack","rarity":"Uncommon","energy":1,"keywords":["Sly"],"vars":{"Damage":7}},
             "CARD.HAND_TRICK":{"type":"Skill","rarity":"Uncommon","energy":1,"keywords":["Sly"],"vars":{"Block":7}},
             "CARD.MASTER_PLANNER":{"type":"Power","rarity":"Rare","energy":2,"keywords":["Sly"],"vars":{}},
             "CARD.BALL_LIGHTNING":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":7}},
             "CARD.SURVIVOR":{"type":"Skill","rarity":"Basic","energy":1,"keywords":[],"vars":{"Block":8}},
             "CARD.PREPARED":{"type":"Skill","rarity":"Common","energy":0,"keywords":[],"vars":{}},
             "CARD.BLUR":{"type":"Skill","rarity":"Uncommon","energy":1,"keywords":[],"vars":{"Block":5}},
             "CARD.ZAP":{"type":"Skill","rarity":"Basic","energy":1,"keywords":[],"vars":{}}}
            """)!.AsObject());
        SolveLists slyLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[\"CARD.FLICK_FLACK\",\"CARD.UNTOUCHABLE\",\"CARD.HAND_TRICK\"],\"block\":[],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[],\"relics\":{},\"strong\":[],\"costly\":[]}"))!;
        SynergyItem Sc(string id) => new(id, id[(id.IndexOf('.') + 1)..]);
        CardReasons SlyOffer(string who, string[] deck, string offered, int actNo = 1)
        {
            List<SynergyItem> have = deck.Select(Sc).ToList();
            return Judge(slyLists, slyTable, slyCatalog, who, have, [(Sc(offered), 1)], actNo, 0, 6)[0];
        }
        bool SlyBarred(string[] deck, string offered, int actNo = 1)
        {
            List<CardReasons> rules = Judge(slyLists, slyTable, slyCatalog, "SILENT", deck.Select(Sc).ToList(), [(Sc(offered), 1)], actNo, 0, 6);
            return CardJudge.Barred([slyCatalog.Facts(Sc(offered))], deck, deck.Select(d => slyCatalog.Facts(Sc(d))).ToList(), rules).Count > 0;
        }
        CardReasons oneSource = SlyOffer("SILENT", ["CARD.SURVIVOR", "CARD.BLUR"], "CARD.UNTOUCHABLE");
        Check("sly lean: with only Survivor to discard, Untouchable is not green, says the one-card line, is not barred, and does not say it synergizes",
            PickReasons.SlyLeanSources == 2 && oneSource is { Green: false, Lean: true, State: PickState.BarelyFed } &&
            oneSource.Detail == PickReasons.DiscardOne && !SlyBarred(["CARD.SURVIVOR", "CARD.BLUR"], "CARD.UNTOUCHABLE") &&
            !PickReasons.Words([oneSource]).Contains("synergizes"));
        CardReasons fed = SlyOffer("SILENT", ["CARD.SURVIVOR", "CARD.PREPARED"], "CARD.FLICK_FLACK");
        Check("sly lean: with Survivor and Prepared, Flick Flack keeps its green as before",
            fed is { Green: true, Lean: false });
        CardReasons none = SlyOffer("SILENT", ["CARD.BLUR"], "CARD.UNTOUCHABLE");
        CardReasons none3 = SlyOffer("SILENT", ["CARD.BLUR"], "CARD.UNTOUCHABLE", 3);
        Check("sly lean: with no discard source at all the existing states stand (not lifted to yellow); in act 3 too late and barred",
            none is { Green: false, Lean: false } && none.State is not PickState.BarelyFed &&
            none3 is { Lean: false, State: PickState.TooLate } && SlyBarred(["CARD.BLUR"], "CARD.UNTOUCHABLE", 3));
        CardReasons planner = SlyOffer("SILENT", ["CARD.SURVIVOR"], "CARD.MASTER_PLANNER");
        // Survivor is a starter: alone it is no discard source, so Master Planner reads as with none at all.
        Check("sly lean: a Sly Power whose only discard source is the starter Survivor is unmarked, as with no source",
            planner.State == PickState.Plain && planner.Detail == null && !planner.Green);
        CardReasons trick = SlyOffer("SILENT", ["CARD.SURVIVOR", "CARD.PREPARED"], "CARD.HAND_TRICK");
        Check("sly lean: Hand Trick with Survivor and Prepared is still yellow (it needs 3) with its own line",
            trick is { Green: false, Lean: false, State: PickState.BarelyFed } && trick.Detail == "only 2 cards in your deck discard");
        CardReasons bolt = SlyOffer("DEFECT", ["CARD.ZAP"], "CARD.BALL_LIGHTNING");
        Check("sly lean: a card with no Sly keyword, Defect with Zap, is judged as before",
            bolt is { Lean: false } && bolt.State is not (PickState.BarelyFed or PickState.Unfed));
        // Arrow caps. The lines are drafts.
        JsonObject arrowTable = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"CARD.QUICK_SHOT":[["shots"],["aim"]],"CARD.TWIN_SHOT":[["shots"],["aim"]],"CARD.HEAVY_SHOT":[["shots"],["aim"]],
                          "CARD.SKY_SHOT":[["shots"],["aim"]],"CARD.TRICK_SHOT":[["shots"],["aim"]],"CARD.REPEAT_SHOT":[["shots"],["aim"]],
                          "CARD.RAIN_SHOT":[["shots"],["aim"]],
                          "CARD.MELODIC_SHOT":[["attacks","shots"],["aim","melodies"]],
                          "CARD.WREST":[["dislodge"],[]],"CARD.UPROOT":[["dislodge"],[]],
                          "CARD.ARCHERY":[["aim"],[]],"CARD.NOCK":[["aim"],[]],
                          "CARD.BOW_SMACK":[[],["impale"]],"CARD.NAIL":[[],["impale"]],
                          "CARD.WAH":[["melodies"],[]],"CARD.CHO_KI":[["melodies"],[]]},
                        "relics":{}}}
            """)!.AsObject();
        CardCatalog arrowCatalog = new(JsonNode.Parse("""
            {"CARD.QUICK_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.TWIN_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.HEAVY_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.SKY_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.TRICK_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.REPEAT_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.RAIN_SHOT":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6},"target":"AllEnemies"},
             "CARD.MELODIC_SHOT":{"type":"Attack","rarity":"Uncommon","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.WREST":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.UPROOT":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.ARCHERY":{"type":"Power","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.NOCK":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.BOW_SMACK":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.NAIL":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":6}},
             "CARD.WAH":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.CHO_KI":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}}}
            """)!.AsObject(), readTags: false);
        SolveLists arrowLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[\"CARD.RAIN_SHOT\"],\"attack\":[\"CARD.NAIL\"],\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"))!;
        CardReasons ArrowOffer(string[] deck, string offered, int actNo = 2, string who = "FOOL")
        {
            List<SynergyItem> have = deck.Select(Sc).ToList();
            return Judge(arrowLists, arrowTable, arrowCatalog, who, have, [(Sc(offered), 1)], actNo, 0, 20)[0];
        }
        string[] threeShots = ["CARD.QUICK_SHOT", "CARD.TWIN_SHOT", "CARD.SKY_SHOT"];
        CardReasons shot4 = ArrowOffer(threeShots, "CARD.TRICK_SHOT");
        Check("arrow caps: with 3 shots held a 4th is an unmarked row with the cap line and the 2-bar ceiling, not barred",
            shot4 is { State: PickState.Plain, Lean: true } && shot4.With.Count == 0 && shot4.Solves.Count == 0 &&
            shot4.Detail == "3 cards that Shoot in your deck already" && PickReasons.Words([shot4]).Contains("3 cards that Shoot") &&
            CardJudge.Barred([arrowCatalog.Facts(Sc("CARD.TRICK_SHOT"))], threeShots, threeShots.Select(d => arrowCatalog.Facts(Sc(d))).ToList(), [shot4]).Count == 0);
        CardReasons shot3 = ArrowOffer(["CARD.QUICK_SHOT", "CARD.TWIN_SHOT"], "CARD.TRICK_SHOT");
                Check("arrow caps: with 2 shots held a 3rd is judged as before", shot3 is { Lean: false } && shot3.Detail?.Contains("in your deck already") != true);
        CardReasons rain = ArrowOffer([.. threeShots, "CARD.WREST"], "CARD.RAIN_SHOT", 2);
        Check("arrow caps: Rain Shot filling the open all-enemy need is exempt and stays green",
            rain is { Lean: false, Green: true } && rain.Solves.Contains(SolveLists.Multi));
        CardReasons arrowEarly = ArrowOffer(["CARD.BOW_SMACK", "CARD.BOW_SMACK"], "CARD.NAIL", 1);
        Check("arrow caps: an Impaled Attack filling the open act 1 early damage need is exempt with 2 Impaled held", arrowEarly is { Lean: false } && arrowEarly.Solves.Contains(SolveLists.Attack));
        CardReasons melodic = ArrowOffer([.. threeShots, "CARD.WAH", "CARD.CHO_KI"], "CARD.MELODIC_SHOT");
        CardReasons melodicOne = ArrowOffer([.. threeShots, "CARD.WAH"], "CARD.MELODIC_SHOT");
        Check("arrow caps: Melodic Shot with 2 Melody makers is exempt; with 1 it is capped",
            melodic is { Lean: false } && melodicOne is { Lean: true });
        CardReasons dislodge = ArrowOffer(["CARD.WREST", "CARD.UPROOT"], "CARD.WREST");
        Check("arrow caps: with 2 Dislodge cards held a 3rd is capped with the Dislodge line",
            dislodge is { Lean: true } && dislodge.Detail == "2 cards that Dislodge in your deck already");
        CardReasons total = ArrowOffer([.. threeShots, "CARD.WREST", "CARD.UPROOT", "CARD.ARCHERY", "CARD.NOCK"], "CARD.NAIL");
        Check("arrow caps: 7 Arrow cards held and no Impaled card yet, an Impaled one is capped with the total line",
            total is { Lean: true } && total.Detail == "7 Arrow cards in your deck already");
        Check("arrow caps: a missing cap turns that cap off, the kind line wins over the total, a non-arrow card is never capped",
            PickReasons.ArrowCapWords("CARD.NAIL", [.. threeShots, "CARD.WREST", "CARD.UPROOT", "CARD.ARCHERY", "CARD.NOCK"]) != null &&
            PickReasons.ArrowCapWords("CARD.BARRICADE", [.. threeShots, "CARD.WREST", "CARD.UPROOT", "CARD.ARCHERY", "CARD.NOCK"]) == null &&
            PickReasons.ArrowCapWords("CARD.BOW_SMACK", ["CARD.NAIL", "CARD.BOW_SMACK"]) == "2 cards that need an Impaled enemy in your deck already");
        // Melody rules. Numbers and lines are drafts from one cut of run data: Cho cards are the
        // block, the Wah count drives damage, a third damage payoff hurts.
        string[] melodyIds = ["WAH_BLAST", "WAH_TOUCH", "WAH_SWEEP", "WAH_HAMMER", "WAH_SYMPHONY", "WAH_CHO", "CHO_BARBS", "CHO_FIRM", "CHO_LIMBS", "CHO_READY",
            "KI_CHANT", "VIOLENT_CHORD", "RHYTHM_STRIKE", "CODA", "MELODIC_SHOT"];
        string[] fillerIds = ["GROW", "AOE1", "AOE2", "ATK1", "ATK2", "ATK3", "BLK1", "BLK2", "BLK3", "BLK4", "BLK5", "BLK6"];
        string melodyCatalogText = "{" + string.Join(",", melodyIds.Concat(fillerIds).Select(i =>
            $"\"CARD.{i}\":{{\"type\":\"{(i.StartsWith("BLK") || i.StartsWith("CHO") || i == "WAH_TOUCH" ? "Skill" : "Attack")}\",\"rarity\":\"Common\",\"energy\":1,\"keywords\":[],\"vars\":{{{(i.StartsWith("BLK") || (i.StartsWith("CHO") && i != "CHO_READY") ? "\"Block\":5" : "\"Damage\":6")}}}}}")) + "}";
        CardCatalog melodyCatalog = new(JsonNode.Parse(melodyCatalogText)!.AsObject(), readTags: false);
        JsonObject melodyTable = JsonNode.Parse("{\"basic\":[],\"synergy\":{\"cards\":{},\"relics\":{}}}")!.AsObject();
        SolveLists melodyLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[\"CARD.GROW\"],\"block\":[\"CARD.BLK1\",\"CARD.BLK2\",\"CARD.BLK3\",\"CARD.BLK4\",\"CARD.BLK5\",\"CARD.BLK6\"],\"energy\":[],\"draw\":[],\"stars\":[]," +
            "\"multi\":[\"CARD.AOE1\",\"CARD.AOE2\",\"CARD.VIOLENT_CHORD\"],\"attack\":[\"CARD.ATK1\",\"CARD.ATK2\",\"CARD.ATK3\"],\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"))!;
        CardReasons MelodyOffer(string[] deck, string offered, int actNo = 3) =>
            Judge(melodyLists, melodyTable, melodyCatalog, "FOOL", deck.Select(d => Sc("CARD." + d)).ToList(), [(Sc("CARD." + offered), 1)], actNo, 0, 20)[0];
        string[] damageSolved = ["GROW", "AOE1", "AOE2", "ATK1", "ATK2", "ATK3"];
        CardReasons wah3 = MelodyOffer(["WAH_TOUCH", "WAH_SWEEP", "WAH_HAMMER", "KI_CHANT", "RHYTHM_STRIKE", "CODA"], "WAH_BLAST");
        Check("melody: a Melody deck with 3 Wah held gets an offered Wah card as a soft state with the short line, never too late",
            wah3 is { State: PickState.SoftNeed, Detail: "only 3 Wah cards in your deck for damage" } && PickReasons.Words([wah3]).Contains("only 3 Wah cards"));
        CardReasons wah5 = MelodyOffer(["WAH_TOUCH", "WAH_SWEEP", "WAH_HAMMER", "WAH_SYMPHONY", "WAH_TOUCH"], "WAH_BLAST");
        Check("melody: with 5 Wah held the card is judged as before", wah5.State != PickState.SoftNeed && wah5.Detail == null);
        CardReasons notMelody = MelodyOffer(["WAH_TOUCH", "ATK1"], "WAH_BLAST");
        Check("melody: not a Melody deck (1 Melody card), the card is judged as before", notMelody.State != PickState.SoftNeed && notMelody.Detail == null);
        CardReasons wahGated = MelodyOffer([.. damageSolved, "WAH_TOUCH", "WAH_SWEEP", "KI_CHANT", "RHYTHM_STRIKE", "CODA"], "WAH_BLAST");
        Check("melody: gate, Block open and damage solved, the Wah nudge is not applied", wahGated.State != PickState.SoftNeed);
        // A Cho card gains Block, so it fills any open Block need and earns green there: the Cho nudge is checked on the rule itself.
        string[] choDeck3 = ["CARD.CHO_FIRM", "CARD.CHO_LIMBS", "CARD.CHO_FIRM", "CARD.KI_CHANT", "CARD.MOTIF"];
        Check("melody: 3 Cho held gives the Cho short line, 4 held none, and the mirrored gate (damage open, Block not) stops it",
            PickReasons.MelodyShortWords("CARD.CHO_BARBS", choDeck3, true, true) == "only 3 Cho cards in your deck for Block" &&
            PickReasons.MelodyShortWords("CARD.CHO_BARBS", [.. choDeck3, "CARD.CHO_READY"], true, true) == null &&
            PickReasons.MelodyShortWords("CARD.CHO_BARBS", choDeck3, false, true) == null &&
            PickReasons.MelodyShortWords("CARD.CHO_BARBS", choDeck3, false, false) != null);
        Check("melody: the Wah gate on the rule itself, Block open and damage solved stops it; a card on both sides takes the short, ungated side",
            PickReasons.MelodyShortWords("CARD.WAH_BLAST", ["CARD.WAH_TOUCH", "CARD.WAH_SWEEP", "CARD.KI_CHANT", "CARD.MOTIF", "CARD.TUNE"], true, false) == null &&
            PickReasons.MelodyShortWords("CARD.WAH_BLAST", ["CARD.WAH_TOUCH", "CARD.WAH_SWEEP", "CARD.KI_CHANT", "CARD.MOTIF", "CARD.TUNE"], true, true) != null &&
            PickReasons.MelodyShortWords("CARD.WAH_CHO", ["CARD.WAH_TOUCH", "CARD.CHO_FIRM", "CARD.KI_CHANT", "CARD.MOTIF", "CARD.TUNE"], true, true)!.Contains("Wah") &&
            PickReasons.MelodyShortWords("CARD.WAH_CHO", [.. choDeck3, "CARD.WAH_TOUCH", "CARD.WAH_SWEEP", "CARD.WAH_HAMMER", "CARD.WAH_BLAST", "CARD.WAH_SYMPHONY"], true, true)!.Contains("Cho"));
        // 
        Check("melody: the tips wait for 2 Melody payoffs: 3 Wah held with 0 or 1 payoff gets no short line, with 2 it does",
            PickReasons.MelodyShortWords("CARD.WAH_BLAST", ["CARD.WAH_TOUCH", "CARD.WAH_SWEEP", "CARD.WAH_HAMMER"], true, true) == null &&
            PickReasons.MelodyShortWords("CARD.WAH_BLAST", ["CARD.WAH_TOUCH", "CARD.WAH_SWEEP", "CARD.WAH_HAMMER", "CARD.MOTIF"], true, true) == null &&
            PickReasons.MelodyShortWords("CARD.WAH_BLAST", ["CARD.WAH_TOUCH", "CARD.WAH_SWEEP", "CARD.WAH_HAMMER", "CARD.MOTIF", "CARD.CHO_LIMBS"], true, true) ==
                "only 3 Wah cards in your deck for damage");
        CardReasons choGreen = MelodyOffer(["CHO_FIRM", "CHO_LIMBS", "CHO_FIRM", "KI_CHANT"], "CHO_BARBS");
        Check("melody: a Cho card that already earns green (fills the open Block need) keeps its state and gets no short line",
            choGreen is { State: PickState.Need, Detail: null } && choGreen.Green);
        CardReasons payoff3 = MelodyOffer(["RHYTHM_STRIKE", "CODA"], "MELODIC_SHOT");
        CardReasons payoff2 = MelodyOffer(["RHYTHM_STRIKE", "WAH_TOUCH"], "CODA");
        CardReasons payoffAoe = MelodyOffer(["RHYTHM_STRIKE", "CODA"], "VIOLENT_CHORD");
        Check("melody: 2 damage payoffs held cap a third with the payoff line and Lean; 1 held is as before; an all-enemy fill is exempt",
            payoff3 is { State: PickState.Plain, Lean: true, Detail: "2 Melody damage payoffs in your deck already" } &&
            payoff2 is { Lean: false } && payoffAoe is { Lean: false });
        Check("melody: Melodic Shot capped by the payoff cap even with 2 Melody makers (the arrow exemption does not lift it)",
            PickReasons.MelodyPayoffCapWords("CARD.MELODIC_SHOT", ["CARD.CODA", "CARD.RHYTHM_STRIKE"]) != null &&
            PickReasons.MelodyPayoffCapWords("CARD.WAH_BLAST", ["CARD.CODA", "CARD.RHYTHM_STRIKE"]) == null);
        // Lullaby needs a Wah, a Cho AND a Ki card in the same turn (game: LullabyPower.AfterCardPlayed; ): it is fed by the smallest side, not by every Melody card.
        HashSet<string> allMelody = Rules.Set("MelodyWah").Concat(Rules.Set("MelodyCho")).Concat(Rules.Set("MelodyKi")).ToHashSet();
        string[] lullabyIds = [.. allMelody, "CARD.LULLABY", "CARD.VIOLENT_CHORD", "CARD.DEEP_STRETCH", "CARD.DEFEND_FOOL", "CARD.STRIKE_FOOL",
            "CARD.FLORESCENCE", "CARD.FOOLISH_SHOT", "CARD.NOCK", "CARD.QUIVER", "CARD.RAIN_SHOT", "CARD.WHISTLING_ARROWS", "CARD.WREST", "CARD.FILLER"];
        CardCatalog lullabyCatalog = new(JsonNode.Parse("{" + string.Join(",", lullabyIds.Distinct().Select(i =>
            $"\"{i}\":{{\"type\":\"{(i == "CARD.LULLABY" || i == "CARD.VIOLENT_CHORD" ? "Power" : i.Contains("STRIKE") || i.Contains("SHOT") ? "Attack" : "Skill")}\"," +
            $"\"rarity\":\"Common\",\"energy\":1,\"keywords\":[],\"vars\":{{{(i.Contains("DEFEND") || i.Contains("CHO_") ? "\"Block\":5" : "\"Damage\":6")}}}}}")) + "}")!.AsObject());
        JsonObject lullabyTable = JsonNode.Parse("{\"basic\":[],\"synergy\":{\"cards\":{" +
            string.Join(",", allMelody.Select(i => $"\"{i}\":[[\"melodies\"],[]]")) +
            ",\"CARD.LULLABY\":[[],[\"melodies\"]],\"CARD.VIOLENT_CHORD\":[[],[\"melodies\"]]},\"relics\":{}}}")!.AsObject();
        SolveLists lullabyLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[\"CARD.STRIKE_FOOL\"],\"block\":[\"CARD.DEFEND_FOOL\",\"CARD.LULLABY\"],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[\"CARD.RAIN_SHOT\",\"CARD.VIOLENT_CHORD\"],\"attack\":[],\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"))!;
        (CardReasons Rule, bool Barred) LullabyOffer(string offered, string[] deck, int actNo = 2)
        {
            List<SynergyItem> have = deck.Select(d => d.StartsWith("CARD.") ? Sc(d) : Sc("CARD." + d)).ToList();
            List<CardReasons> rules = Judge(lullabyLists, lullabyTable, lullabyCatalog, "FOOL", have, [(Sc(offered), 1)], actNo, 0, 20);
            bool barred = CardJudge.Barred([lullabyCatalog.Facts(Sc(offered))], have.Select(h => h.Id).ToList(),
                have.Select(h => lullabyCatalog.Facts(h)).ToList(), rules).Count > 0;
            return (rules[0], barred);
        }
        string[] Ids(params string[] ids) => ids.Select(i => "CARD." + i).ToArray();
        string[] realDeck = Ids("CHO_BARBS", "CHO_LIMBS", "CHO_READY", "WAH_CHO", "WAH_HAMMER", "WAH_KI", "WAH_TOUCH", "DEEP_STRETCH", "DEFEND_FOOL", "DEFEND_FOOL",
            "DEFEND_FOOL", "DEFEND_FOOL", "FLORESCENCE", "FOOLISH_SHOT", "NOCK", "QUIVER", "RAIN_SHOT", "STRIKE_FOOL", "STRIKE_FOOL", "STRIKE_FOOL",
            "STRIKE_FOOL", "STRIKE_FOOL", "WHISTLING_ARROWS", "WREST");
        string[] LFill(string[] cards, int size) => [.. cards, .. Enumerable.Repeat("CARD.FILLER", Math.Max(0, size - cards.Length))];
        string[] Without(string[] deck, params string[] drop) => deck.Where(d => !Ids(drop).Contains(d)).ToArray();
        // The real deck, before (an empty "MelodyAllSides" in the file in use) and after.
        JsonObject withoutMap = (JsonObject)JsonNode.Parse(Rules.Builtin.Root.ToJsonString())!;
        withoutMap["MelodyAllSides"] = new JsonObject();
        withoutMap["rev"] = 1000;
        Rules.Use(AdviceFile.Parse(Encoding.UTF8.GetBytes(withoutMap.ToJsonString())));
        (CardReasons Rule, bool Barred) lullabyBefore = LullabyOffer("CARD.LULLABY", realDeck);
        Rules.Use(null);
        (CardReasons Rule, bool Barred) lullabyReal = LullabyOffer("CARD.LULLABY", realDeck);
        Console.WriteLine($"info lullaby real deck before: {lullabyBefore.Rule.State}, barred {lullabyBefore.Barred}, block need {lullabyBefore.Rule.Solves.Contains("block")}");
        Console.WriteLine($"info lullaby real deck after:  {lullabyReal.Rule.State}, barred {lullabyReal.Barred}, block need {lullabyReal.Rule.Solves.Contains("block")}");
        int Smallest(string[] deck) => PickReasons.AllSidesFeeders("CARD.LULLABY", deck);
        Check("lullaby: real deck smallest side 1 (4 Wah, 4 Cho, 1 Ki), BarelyFed, barred from the suggestion, no Block need",
            Smallest(realDeck) == 1 && lullabyReal is { Barred: true, Rule.State: PickState.BarelyFed } && !lullabyReal.Rule.Solves.Contains("block"));
        Check("lullaby: with the map empty (the old rule) the same deck counts every Melody card and is a Block-need pick, not barred",
            lullabyBefore is { Barred: false, Rule.State: PickState.Need } && lullabyBefore.Rule.Solves.Contains("block"));
        (CardReasons Rule, bool Barred) noKi = LullabyOffer("CARD.LULLABY", Without(realDeck, "WAH_KI"));
        Check("lullaby: each side missing in turn is Unfed and barred (no Ki, no Cho, no Wah)",
            noKi is { Barred: true, Rule.State: PickState.Unfed } && Smallest(Without(realDeck, "WAH_KI")) == 0 &&
            LullabyOffer("CARD.LULLABY", Without(realDeck, "CHO_BARBS", "CHO_LIMBS", "CHO_READY", "WAH_CHO")) is { Barred: true, Rule.State: PickState.Unfed } &&
            LullabyOffer("CARD.LULLABY", Without(realDeck, "WAH_CHO", "WAH_HAMMER", "WAH_KI", "WAH_TOUCH")) is { Barred: true, Rule.State: PickState.Unfed });
        string[] onlyTriple = LFill(Ids("WAH_CHO_KI"), 20);
        Check("lullaby: one Wah-Cho-Ki card as the deck's only Melody card counts once on each side: smallest 1, BarelyFed",
            Smallest(onlyTriple) == 1 && LullabyOffer("CARD.LULLABY", onlyTriple) is { Barred: true, Rule.State: PickState.BarelyFed });
        string[] threeTriple = LFill(Ids("WAH_CHO_KI", "WAH_CHO_KI", "WAH_CHO_KI"), 20);
        string[] threeEach = LFill(Ids("WAH_TOUCH", "WAH_SWEEP", "WAH_BLAST", "CHO_FIRM", "CHO_LIMBS", "CHO_BARBS", "KI_CHANT", "KI_HOP", "KI_REST"), 20);
        (CardReasons Rule, bool Barred) viaTriple = LullabyOffer("CARD.LULLABY", threeTriple), viaEach = LullabyOffer("CARD.LULLABY", threeEach);
        Check("lullaby: 3 triple cards and 3 single cards per side (20 cards each) both give smallest 3 and the same state, fed by the ordinary bar (not BarelyFed)",
            Smallest(threeTriple) == 3 && Smallest(threeEach) == 3 && PickReasons.FeedersNeeded(20) == 2 && viaTriple.Rule.State == viaEach.Rule.State &&
            viaTriple.Barred == viaEach.Barred && viaTriple.Rule.State is not (PickState.BarelyFed or PickState.FewFeeders or PickState.Unfed) && !viaEach.Barred);
        Check("lullaby: the exact boundary at 20 cards (ordinary bar FedSources 2, FeedersNeeded 2): smallest 1 is barely fed, smallest 2 is fed",
            PickReasons.FedSources == 2 && PickReasons.FeedersNeeded(20) == 2 &&
            LullabyOffer("CARD.LULLABY", LFill(Ids("WAH_TOUCH", "WAH_SWEEP", "CHO_FIRM", "CHO_LIMBS", "KI_CHANT", "KI_HOP"), 20)) is { Barred: false, Rule.State: not (PickState.BarelyFed or PickState.FewFeeders or PickState.Unfed) } &&
            LullabyOffer("CARD.LULLABY", LFill(Ids("WAH_TOUCH", "WAH_SWEEP", "CHO_FIRM", "CHO_LIMBS", "KI_CHANT"), 20)) is { Barred: true, Rule.State: PickState.BarelyFed });
        CardReasons chordOne = LullabyOffer("CARD.VIOLENT_CHORD", LFill(Ids("WAH_TOUCH"), 4)).Rule;
        Check("lullaby: a Melody payoff not on the map (Violent Chord with one Wah maker) is judged as before: not counted by the map, not barred or unfed by it",
            PickReasons.AllSidesFeeders("CARD.VIOLENT_CHORD", Ids("WAH_TOUCH")) == -1 && chordOne.State is not (PickState.Unfed or PickState.BarelyFed) &&
            PickReasons.AllSidesFeeders("CARD.LULLABY", []) == 0);
        Check("shivs: only Accuracy pays out for a Shiv maker, Knife Trap and Fan of Knives aside",
            PickReasons.ShivPayoffs([new("CARD.KNIFE_TRAP", "Knife Trap"), new("CARD.FAN_OF_KNIVES", "Fan of Knives")]).Count == 0 &&
            PickReasons.ShivPayoffs([new("CARD.ACCURACY", "Accuracy", Upgraded: true)]).Count == 1 &&
            PickReasons.Judge("A", ["Knife Trap"], ["attack"], false, true, false, true, 1, noPayoff: true).State == PickState.Need);
        Check("late: a Common that only fills a need is too late from floor 25; a pairing keeps its mark",
            PickReasons.LateCommon(true, 25) && !PickReasons.LateCommon(true, 24) && !PickReasons.LateCommon(false, 40) &&
            PickReasons.Judge("A", [], ["draw"], false, true, true, true, 2, lateCommon: true).State == PickState.TooLate &&
            PickReasons.Judge("A", ["x"], ["draw"], false, true, true, true, 2, lateCommon: true).State == PickState.Need &&
            PickReasons.Judge("A", [], [], false, true, false, true, 2, lateCommon: true).State == PickState.Plain &&
            PickReasons.Judge("A", [], [], false, true, true, true, 2, lateCommon: true).State == PickState.TooLate);
        Check("copies: a card the deck holds 2 of is never marked",
            PickReasons.Judge("A", ["x"], ["draw"], false, true, false, true, 2, manyCopies: true).State == PickState.Plain);
        Check("ring: Rainbow Ring pairs with a cheap Power and nothing else",
            PickReasons.RingFit(["Ring", "x"], "Ring", false, false, 0).SequenceEqual(["x"]) &&
            PickReasons.RingFit([], "Ring", true, false, 1).SequenceEqual(["Ring"]) &&
            PickReasons.RingFit(["Ring"], "Ring", true, false, 2).Count == 0 &&
            PickReasons.RingFit([], "Ring", true, true, 0).Count == 0 &&
            PickReasons.RingFit([], "Ring", true, false, 1, unfed: true).Count == 0 &&
            PickReasons.RingFit(["Ring"], null, false, false, 0).SequenceEqual(["Ring"]));
        Check("planner: a Skill costing 2 or more pairs with Master Planner, named first",
            PickReasons.PlannerFit(["x"], "Planner", true, false, 3).SequenceEqual(["Planner", "x"]) &&
            PickReasons.PlannerFit(["x"], "Planner", true, false, 1).SequenceEqual(["x"]) &&
            PickReasons.PlannerFit(["x"], "Planner", false, false, 3).SequenceEqual(["x"]) &&
            PickReasons.PlannerFit(["x"], "Planner", true, true, 3).SequenceEqual(["x"]) &&
            PickReasons.PlannerFit(["x"], null, true, false, 3).SequenceEqual(["x"]));
        Check("plain block: a Block card at 0 added Block fills no need of its own (removed 2026-12-03)",
            PickReasons.Judge("A", [], [], false, true, false, true, 1) is { Green: false });
        Check("cho chorus: no Block need; green needs ceil((deck - 1) / 4) Wah/Ki cards, else yellow 'only N of your M cards feed it'",
            SolveLists.ChorusFeeders(15) == 4 && SolveLists.ChorusFeeders(20) == 5 && SolveLists.ChorusFeeders(25) == 6 &&
            Chorus(2).State == PickState.FewFeeders && Chorus(2).Detail == "only 2 of your 15 cards feed it" &&
            Chorus(1).State == PickState.BarelyFed && Chorus(3).State == PickState.FewFeeders &&
            Chorus(4).State == PickState.PaysOff);
        // Ki Chant offered with Cho Chorus held: yellow until the deck, counting the pick, holds ChorusFeeders(deck + 1).
        JsonObject chant = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"CARD.CHO_CHORUS":[["block scaling","cho cards"],["ki cards","stretch","wah cards"]],
                          "CARD.CHO_KI":[["ki cards","stretch"],["stretch"]],"CARD.WAH_SWEEP":[["wah cards"],[]],
                          "CARD.WAH_X":[["wah cards"],[]],"CARD.KI_CHANT":[["creation","ki cards"],["top of Draw Pile"]]},"relics":{}}}
            """)!.AsObject();
        CardCatalog chantCatalog = new(null);
        string[] Fill(int n) => Enumerable.Range(0, n).Select(i => "CARD.FILL" + i).ToArray();
        CardReasons Chant(bool chorus, int feeders)
        {
            List<string> ids = [.. Fill(16 - feeders - (chorus ? 1 : 0))];
            if (chorus) ids.Add("CARD.CHO_CHORUS");
            string[] feeds = ["CARD.CHO_KI", "CARD.WAH_SWEEP+", "CARD.WAH_X"];
            ids.AddRange(feeds.Take(feeders));
            List<SynergyItem> have = ids.Select(id => new SynergyItem(id.TrimEnd('+'), id[(id.IndexOf('.') + 1)..].TrimEnd('+'),
                Relic: false, Upgraded: id.EndsWith('+'))).ToList();
            SynergyItem chantItem = new("CARD.KI_CHANT", "KI_CHANT", Relic: false);
            return Judge(lists, chant, chantCatalog, "FOOL", have, [(chantItem, 1)], 1, 0, 9)[0];
        }
        Check("ki chant: Cho Chorus held with 2 Wah/Ki cards in 16 cards is yellow 'needs 4, you'd have 3'",
            Chant(true, 2) is { Green: false, State: PickState.FewFeeders, Detail: "Cho Chorus needs 4 Wah/Ki cards, you'd have 3" });
        Check("ki chant: 3 held (you'd have 4) stays green; no Cho Chorus held is unchanged",
            Chant(true, 3).State == PickState.PaysOff && Chant(false, 2).Detail != PickReasons.ChorusShortLine);
        Check("few block: a Block card fills a need under 6 Block cards, late Commons included",
            SolveLists.NeedsMoreBlock(true, 5) && !SolveLists.NeedsMoreBlock(true, 6) &&
            !SolveLists.NeedsMoreBlock(false, 0) &&
            PickReasons.Judge("A", [], [SolveLists.FewBlock], false, false, false, true, 3, lateCommon: true).State ==
            PickState.Need &&
            PickReasons.Judge("A", [], ["draw"], false, true, true, true, 3, lateCommon: true).State == PickState.TooLate);
        Check("plenty: a Common multi-enemy card is enough already once the deck holds 3, an Uncommon is not",
            lists.PlentyMulti("CLAP", ["CLAP", "WHIRL", "WHIRL"], true) &&
            !lists.PlentyMulti("CLAP", ["CLAP", "WHIRL"], true) &&
            !lists.PlentyMulti("CLAP", ["CLAP", "WHIRL", "WHIRL"], false) &&
            !lists.PlentyMulti("BASH", ["CLAP", "WHIRL", "WHIRL"], true));
        // Early damage: the attack list in act 1, until the deck holds 3 of them.
        SolveLists early = SolveLists.Parse(Encoding.UTF8.GetBytes(
            file.Replace("\"multi\"", "\"attack\":[\"HEMO\",\"CINDER\",\"FEED\",\"RAMP\"],\"multi\"")))!;
        string Early(string card, int act = 1, params string[] deck) =>
            string.Join(",", early.Solved("IRONCLAD", card, act, deck, []));
        Check("attack: early damage is open in act 1 until the deck holds 3 cards from the list",
            Early("HEMO") == "attack" && Early("HEMO", 1, "CINDER", "FEED") == "attack" &&
            Early("HEMO", 1, "CINDER", "FEED", "RAMP") == "" && Early("HEMO", 1, "HEMO", "HEMO", "HEMO") == "");
        Check("attack: closed in acts 2 and 3, and a card off the list never fills it",
            Early("HEMO", 2) == "" && Early("HEMO", 3) == "" && Early("STRIKE") == "");
        Check("attack: with card types known, any added Attack counts toward the 3, a listed one or not",
            string.Join(",", early.Solved("IRONCLAD", "HEMO", 1, ["CINDER"], [], addedAttacks: 2)) == "attack" &&
            string.Join(",", early.Solved("IRONCLAD", "HEMO", 1, [], [], addedAttacks: 3)) == "");
        Check("attack: the list is no gap, leaves no card listed, and a file without it still loads",
            !SolveLists.Gaps.Contains("attack") && early.OnList("attack", "HEMO") && !early.Listed("HEMO") &&
            !SolveLists.Soft("attack", 1, 0, 1) && !lists.OnList("attack", "HEMO") &&
            lists.Solved("IRONCLAD", "HEMO", 1, [], []).Count == 0);
        Check("costly: held back once a strong card from its list is owned, never by a relic",
            !lists.Covered("DEMON", [], []) && !lists.Covered("DEMON", ["PROWESS", "PLATE"], ["SAI"]) &&
            lists.Covered("DEMON", ["INFLAME"], []) && !lists.Covered("DEMON", [], ["VAJRA"]) &&
            !lists.Covered("DEMON2", [], ["BREAD"]));
        Check("costly: a strong card from another list doesn't hold it back",
            !lists.Covered("DEMON", ["PYRE"], []) && lists.Covered("DEMON2", ["PYRE"], []) &&
            !lists.Covered("DEMON2", ["INFLAME"], []));
        Check("costly: a card that isn't costly is never held back", !lists.Covered("PROWESS", ["INFLAME"], ["VAJRA"]));
        Check("file: rubbish, another version or a missing list gives null",
            SolveLists.Parse(Encoding.UTF8.GetBytes("nope")) == null && SolveLists.Parse(null) == null &&
            SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"v\":2", "\"v\":1"))) == null &&
            SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"strong\"", "\"weak\""))) == null &&
            SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"draw\":[\"FIDDLE\"]", "\"x\":[]"))) == null &&
            SolveLists.Parse(Encoding.UTF8.GetBytes("""{"v":2,"damage":[]}""")) == null);

        JsonObject links = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"INFLAME":[["power:Strength"],[]],"WHIRL":[["zero-cost"],["power:Strength"]],
                          "BLEED":[["HP loss"],[]],"RUPTURE":[["power:Strength"],["HP loss","zero-cost"]],
                          "SHIV":[["zero-cost"],["attacks"]]},
                        "relics":{"VAJRA":[["power:Strength"],[]]}}}
            """)!.AsObject();
        SynergyItem Card(string id) => new(id, id.ToLowerInvariant());
        IReadOnlyList<string> With(string id, IReadOnlySet<string>? leaveOut, params SynergyItem[] owned) =>
            PickReasons.With(Synergy.Of(links, "IRONCLAD", Card(id), owned, leaveOut));
        SynergyItem vajra = new("VAJRA", "vajra", Relic: true);
        Check("links: what feeds the card first, then what it feeds, each name once",
            string.Join(",", With("RUPTURE", null, Card("WHIRL"), Card("BLEED"), Card("BLEED"))) == "bleed,whirl");
        JsonObject rolled = JsonNode.Parse("""
            {"synergy":{"cards":{"MAD":[["attacks"],[]],"CAL":[[],["attacks"]]},"relics":{},
              "cardRolls":{"MAD":{"MAD.1.1":[[["attacks"],[]],[["attacks"],[]]],"MAD.2.5":[[[],[]],[[],[]]]}}}}
            """)!.AsObject();
        int Linked(string? roll) =>
            PickReasons.With(Synergy.Of(rolled, "DEFECT", Card("CAL"), [new SynergyItem("MAD", "mad", Roll: roll)])).Count;
        Check("links: a rolled card reads only its own roll, and an unlisted roll links with nothing",
            Linked("1.1") == 1 && Linked("2.5") == 0 && Linked("9.9") == 0 && Linked(null) == 1);
        Check("links: relics count",
            string.Join(",", With("WHIRL", null, vajra, Card("INFLAME"))) == "vajra,inflame");
        Check("links: a key left out makes no link",
            string.Join(",", With("RUPTURE", PickReasons.NotALink, Card("WHIRL"))) == "whirl" &&
            With("RUPTURE", new HashSet<string> { "power:Strength", "zero-cost" }, Card("WHIRL")).Count == 0);
        Check("links: no connection gives no names", With("BLEED", null, Card("INFLAME")).Count == 0);
        Check("links: a card can link when it has a key that isn't left out",
            Synergy.CanLink(links, Card("BLEED"), PickReasons.NotALink) &&
            Synergy.CanLink(links, Card("SHIV")) && !Synergy.CanLink(links, Card("SHIV"), PickReasons.NotALink) &&
            !Synergy.CanLink(links, Card("STRIKE")) && Synergy.CanLink(links, vajra));

        PickState State(string[] with, string[] needs, int act, bool covered = false, bool listed = false,
            bool two = false, bool canLink = false) =>
            PickReasons.Judge("A", with, needs, covered, listed, two, canLink, act).State;
        Check("state: a need comes first, then a link",
            State(["x"], ["block"], 1) == PickState.Need && State(["x"], [], 1) == PickState.PaysOff &&
            State(["x"], [], 3, two: true, canLink: true) == PickState.PaysOff);
        Check("state: a covered costly card is plain, whatever it links with or fills",
            State(["x"], ["damage"], 1, covered: true, listed: true) == PickState.Plain &&
            PickReasons.Judge("A", ["x"], ["damage"], true, true, true, true, 2).Count == 0);
        Check("state: speculative is a 2+ cost card that could link, from act 2 only",
            State([], [], 1, two: true, canLink: true) == PickState.Plain &&
            State([], [], 2, two: true, canLink: true) == PickState.Speculative &&
            State([], [], 3, two: true, canLink: true, listed: true) == PickState.Speculative &&
            State([], [], 2, canLink: true) == PickState.Plain);
        Check("state: a need card nothing feeds is unfed in any act, and only a need card",
            PickReasons.Judge("A", ["x"], ["damage"], false, true, false, true, 1, unfed: true).State == PickState.Unfed &&
            PickReasons.Judge("A", [], ["damage"], false, true, false, true, 3, unfed: true).Count == 0 &&
            PickReasons.Judge("A", [], [], false, false, false, true, 1, unfed: true).State == PickState.Plain &&
            PickReasons.Judge("A", ["x"], [], false, false, false, true, 2, unfed: true).State == PickState.PaysOff &&
            PickReasons.Judge("A", ["x"], ["damage"], true, true, false, true, 2, unfed: true).State == PickState.Plain);
        // Barely fed: exactly one deck card or relic makes what the card depends on.
        JsonObject feed = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"FNP":[["power:Strength"],["exhaust"]],"TREM":[["exhaust"],[]],"BURN":[["exhaust"],[]],
                          "COLOSSUS":[[],["power:Vulnerable"]],"BASH":[["power:Vulnerable"],[]],
                          "THUND":[["power:Vulnerable"],[]],"TREM2":[["power:Vulnerable"],[]],"SELF":[["exhaust"],["exhaust"]]},
                        "relics":{"CHARON":[["exhaust"],[]]}}}
            """)!.AsObject();
        int Feeders(string id, params SynergyItem[] owned) =>
            Synergy.Feeders(feed, Card(id), owned, PickReasons.Boost, PickReasons.NotALink);
        Check("fed: counts owned cards and relics that give what it wants, not itself, not a boost",
            Feeders("FNP") == 0 && Feeders("FNP", Card("TREM")) == 1 && Feeders("FNP", Card("TREM"), Card("BURN")) == 2 &&
            Feeders("FNP", Card("TREM"), new SynergyItem("CHARON", "charon", Relic: true)) == 2 &&
            Feeders("SELF", Card("SELF")) == 0 && Feeders("COLOSSUS", Card("BASH")) == 1 && Feeders("BASH") == -1);
        // A card that changes the Sovereign Blade depends on Forge, whatever its row says it needs.
        JsonObject blade = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"PARRY":[["blade upgrades"],[]],"REFINE":[["forge"],[]],
                          "EDGE":[["blade upgrades","forge"],["forge"]]},"relics":{}}}
            """)!.AsObject();
        bool BladeUnfed(string id, params SynergyItem[] owned) =>
            Synergy.Unfed(blade, Card(id), owned, PickReasons.Boost, PickReasons.NotALink);
        Check("fed: a Sovereign Blade card is unfed with no Forge in the deck, fed with one, and feeds itself if it Forges",
            BladeUnfed("PARRY") && !BladeUnfed("PARRY", Card("REFINE")) && !BladeUnfed("EDGE") && !BladeUnfed("REFINE") &&
            Synergy.Feeders(blade, Card("PARRY"), [], PickReasons.Boost, PickReasons.NotALink) == 0 &&
            Synergy.Feeders(blade, Card("PARRY"), [Card("REFINE")], PickReasons.Boost, PickReasons.NotALink) == 1);
        // The downloaded pick model: one tree per forest. Card tree: fits (feature 1) > 0.5 -> +2, else -2; skip tree:
        // pmax (feature 0) <= 0.5 -> +2, else -2. A (a shiv card) fits a shiv deck, B does not.
        JsonObject pickFile = JsonNode.Parse("""
            {"v":1,"features":["act","fits"],"skipFeatures":["pmax"],"chars":["SILENT"],"generic":[],"basic":1,"rare":4,
             "cards":{"S":[1,1,1,3,[],[]],"BD":[2,2,1,3,["shiv"],[]],"ACC":[3,3,1,3,[],["shiv"]],"A":[1,2,1,3,["shiv"],[]],
                      "B":[1,2,1,3,[],[]]},
             "prior":{"m":8,"base":0.2,"tables":{"p_card":{},"p_card_act":{},"p_card_fit":{}}},
             "card":{"base":0,"trees":[[[1,0.5,1,2],[-1,-2,0,0],[-1,2,0,0]]]},
             "skip":{"base":0,"trees":[[[0,0.5,1,2],[-1,2,0,0],[-1,-2,0,0]]]},
             "sure":{"pick":0.65,"skip":0.55},"gate":{"SILENT":{"pick":[10,0.7],"skip":[10,0.6]}}}
            """)!.AsObject();
        PickModel picks = PickModel.Parse(pickFile)!;
        List<(string, int)> shivDeck = [("S", 0), ("BD", 0), ("ACC", 0)];
        PickCall fitCall = picks.Call("SILENT", 0, 1, 5, shivDeck, [("A", 0), ("B", 0)]);
        PickCall noCall = picks.Call("SILENT", 0, 1, 5, [("S", 0)], [("A", 0), ("B", 0)]);
        Check("pick model: a file of another version does not load; a fitting card is a sure pick, and with nothing fitting it is a sure skip",
            PickModel.Parse(JsonNode.Parse("{\"v\":2}")!.AsObject()) == null && PickModel.Parse(null) == null &&
            fitCall.SurePick == 0 && !fitCall.SureSkip && Math.Abs(fitCall.Take[0] - 1 / (1 + Math.Exp(-2))) < 1e-12 &&
            Math.Abs(fitCall.Take[1] - 1 / (1 + Math.Exp(2))) < 1e-12 &&
            noCall.SurePick == -1 && noCall.SureSkip && picks.Gate("SILENT") == (0.7, 0.6) && picks.Gate("DEFECT") == (0, 0));
        // Aim, impale and Arrows: every Fool fight starts with an Arrow, so no Shot waits on a feeder. A link that rests on starters alone
        // (Foolish Shot, Song Bow) names nothing; a starter is named only beside an added card; Quiver
        // (Arrows, no dislodge) also lodges Arrows and spends Aim.
        JsonObject arrows = JsonNode.Parse("""
            {"basic":["FSHOT"],
             "synergy":{"cards":{"QSHOT":[["impale"],["aim","arrows"]],"FSHOT":[["impale"],["aim","arrows"]],
                          "NAIL":[[],["impale"]],"BRACE":[["aim"],[]],"QUIVER":[["arrows"],[]],
                          "WREST":[["arrows","dislodge"],["impale"]]},
                        "relics":{"RELIC.SONG_BOW":[["aim"],[]]}}}
            """)!.AsObject();
        SynergyItem bow = new("RELIC.SONG_BOW", "bow", Relic: true);
        List<string> Named(string id, params SynergyItem[] owned) =>
            Synergy.Of(arrows, "X", Card(id), owned, PickReasons.NotALink)?.Wants.Concat(
                Synergy.Of(arrows, "X", Card(id), owned, PickReasons.NotALink)!.Gives).SelectMany(l => l.Names)
                .Distinct().Order().ToList() ?? [];
        Check("arrows: a Shot is never unfed (the starting Arrow), nor barely fed by Quiver; a link to starters alone names nothing",
            !Synergy.Unfed(arrows, Card("QSHOT"), [bow, Card("FSHOT")], PickReasons.Boost, PickReasons.NotALink) &&
            !Synergy.Unfed(arrows, Card("QSHOT"), [], PickReasons.Boost, PickReasons.NotALink) &&
            !Synergy.Unfed(arrows, Card("QSHOT"), [Card("QUIVER")], PickReasons.Boost, PickReasons.NotALink) &&
            Synergy.Feeders(arrows, Card("QSHOT"), [Card("QUIVER")], PickReasons.Boost, PickReasons.NotALink) == -1 &&
            !Synergy.IsPayoff(arrows, Card("QSHOT"), PickReasons.Boost, PickReasons.NotALink) &&
            Synergy.Users(arrows, Card("QUIVER"), [Card("QSHOT")], PickReasons.Boost, PickReasons.NotALink) == 1 &&
            !Synergy.Unfed(arrows, Card("NAIL"), [], PickReasons.Boost, PickReasons.NotALink) &&
            Named("QSHOT", bow, Card("FSHOT")) is [] && Named("NAIL", Card("FSHOT")) is [] &&
            Named("BRACE", Card("FSHOT")) is [] && Named("FSHOT", Card("FSHOT"), bow) is [] &&
            string.Join(",", Named("QSHOT", bow, Card("BRACE"), Card("FSHOT"))) == "bow,brace");
        Check("arrows: Quiver pairs with added Aim and impale cards (Song Bow named beside Brace), not with Foolish Shot alone; a dislodge card does not lodge",
            string.Join(",", Named("QUIVER", Card("NAIL"), Card("BRACE"), Card("FSHOT"), bow)) == "bow,brace,nail" &&
            !Named("WREST", Card("NAIL")).Contains("nail"));
        // Draft rule: a second Shoot card shares the Fool's one Arrow, so it is
        // yellow when the deck has no Arrow help (arrows, dislodge) and no multi-hit Attack; it lifts green and no mark only.
        JsonObject shoot = JsonNode.Parse("""
            {"basic":["FSHOT"],
             "synergy":{"cards":{"QSHOT":[["attacks","impale","shots"],["aim","arrows"]],"FSHOT":[["attacks","impale","shots"],["aim","arrows"]],
                          "QUIVER":[["arrows"],[]],"WREST":[["arrows","dislodge"],["impale"]],"STRIKE":[["attacks"],[]],
                          "WHIRL":[["attacks"],[]],"NAIL":[[],["impale"]]},
                        "relics":{"RELIC.SONG_BOW":[["aim"],[]]}}}
            """)!.AsObject();
        CardFacts Arrow(string id, string type = "Attack", int hits = 0, bool x = false, string rarity = "Common") =>
            new(new SynergyItem(id, id), id, type, rarity, x, 1, -1, false, false, false, new HashSet<string>(),
                hits > 0 ? new Dictionary<string, int> { ["HitCount"] = hits } : []);
        CardReasons Shoot(string offer, int act, params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("FOOL", 3, act, 5, 0, deck, [], shoot, null, null, null), [Arrow(offer)])[0];
        CardReasons shotHeld = Shoot("QSHOT", 1, Arrow("FSHOT", rarity: "Basic")),
            shotCopy = Shoot("QSHOT", 1, Arrow("QSHOT")),
            shotQuiver = Shoot("QSHOT", 1, Arrow("FSHOT", rarity: "Basic"), Arrow("QUIVER", "Skill")),
            shotWrest = Shoot("QSHOT", 1, Arrow("FSHOT", rarity: "Basic"), Arrow("WREST")),
            shotMulti = Shoot("QSHOT", 1, Arrow("FSHOT", rarity: "Basic"), Arrow("WHIRL", hits: 3)),
            shotX = Shoot("QSHOT", 1, Arrow("FSHOT", rarity: "Basic"), Arrow("WHIRL", x: true)),
            shotAlone = Shoot("QSHOT", 1, Arrow("STRIKE")),
            shotPlain = Shoot("QSHOT", 3, Arrow("FSHOT", rarity: "Basic")),
            nailHeld = Shoot("NAIL", 1, Arrow("FSHOT", rarity: "Basic"));
        Check("shoot share: a Shoot card is yellow with its line when another Shoot card is held, a held copy counts",
            shotHeld is { State: PickState.BarelyFed, Green: false, Detail: "shares your one Arrow with FSHOT" } &&
            shotCopy is { State: PickState.BarelyFed, Detail: "shares your one Arrow with QSHOT" });
        Check("shoot share: not yellow with Quiver or Wrest held, a multi-hit or X Attack held, no other Shoot card, or a non-Shoot card",
            shotQuiver.State != PickState.BarelyFed && shotWrest.State != PickState.BarelyFed &&
            shotMulti.State != PickState.BarelyFed && shotX.State != PickState.BarelyFed &&
            shotAlone.State != PickState.BarelyFed && nailHeld.State != PickState.BarelyFed);
        Check("shoot share: no mark is lifted to yellow, a third copy is not, the pure rule needs all four",
            shotPlain.State == PickState.BarelyFed &&
            Shoot("QSHOT", 3, Arrow("FSHOT", rarity: "Basic"), Arrow("QSHOT"), Arrow("QSHOT")).State == PickState.Plain &&
            PickReasons.ShareArrowWords(true, ["A", "B", "C", "D"], false, false) == "shares your one Arrow with A, B, C +1" &&
            PickReasons.ShareArrowWords(false, ["A"], false, false) == null && PickReasons.ShareArrowWords(true, [], false, false) == null &&
            PickReasons.ShareArrowWords(true, ["A"], true, false) == null && PickReasons.ShareArrowWords(true, ["A"], false, true) == null);
        // Arrow balance: shooters (CardTag.Shoot) against freeing power
        // (Recall, Uproot, Wrest, Quiver 1 each, plus the hits of every non-shooter Attack / 3).
        CardFacts Balance(string id, string type = "Attack", bool shooter = false, int hits = 0, string rarity = "Common") =>
            new(new SynergyItem(id, id), id, type, rarity, false, 1, -1, false, false, false, new HashSet<string>(),
                hits > 0 ? new Dictionary<string, int> { ["HitCount"] = hits } : [], Shoot: shooter);
        CardFacts[] Strikes(int n) => Enumerable.Range(0, n).Select(_ => Balance("CARD.STRIKE_FOOL", rarity: "Basic")).ToArray();
        CardReasons BalanceOffer(string offer, string type, bool shooter, bool tagged, params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("FOOL", 3, 2, 20, 0, tagged ? deck : deck.Select(c => c with { Shoot = false }).ToList(), [], shoot, null, null, null),
            [Balance(offer, type, shooter && tagged)])[0];
        CardFacts[] hotsauce = [Balance("CARD.FOOLISH_SHOT", shooter: true, rarity: "Basic"), Balance("CARD.RAIN_SHOT", shooter: true),
            Balance("CARD.MELODIC_SHOT", shooter: true), Balance("CARD.STRIKE_FOOL", rarity: "Basic"), Balance("CARD.BOW_SMACK"),
            Balance("CARD.WAH_TOUCH"), Balance("CARD.KI_WHIP")];
        CardReasons twinOver = BalanceOffer("CARD.TWIN_SHOT", "Attack", true, true, hotsauce);
        Check("arrow balance: hotsauce deck (3 shooters, freeing 4/3) offered Twin Shot: no suggestion, an unmarked row with its reason, barred",
            twinOver is { State: PickState.Plain, Green: false, ArrowOver: true, Detail: "would make 4 cards that Shoot, more than ways to free your Arrow" } &&
            CardJudge.BarredWhy([Balance("CARD.TWIN_SHOT", shooter: true)], hotsauce.Select(c => c.Id), hotsauce, [twinOver])
                .GetValueOrDefault(0) == CardJudge.WhyArrowBalance);
        CardReasons uprootGuess = BalanceOffer("CARD.UPROOT", "Skill", false, true, hotsauce);
        Check("arrow balance: the same deck offered Uproot: a guess mark (2 bars at most through Lean), never green, not barred",
            uprootGuess is { State: PickState.SoftNeed, Green: false, Lean: true, Keeps: true, ArrowOver: false,
                Detail: "3 cards that Shoot in your deck and too few ways to free your Arrow" } &&
            CardJudge.BarredWhy([Balance("CARD.UPROOT", "Skill")], hotsauce.Select(c => c.Id), hotsauce, [uprootGuess]).Count == 0);
        foreach (string freer in new[] { "CARD.RECALL", "CARD.WREST", "CARD.QUIVER" })
            Check($"arrow balance: {freer} offered to the over-shot deck is a guess too",
                BalanceOffer(freer, freer == "CARD.QUIVER" ? "Power" : "Skill", false, true, hotsauce) is { State: PickState.SoftNeed, Lean: true });
        CardFacts[] balanced = [Balance("CARD.FOOLISH_SHOT", shooter: true, rarity: "Basic"), .. Strikes(6)];
        foreach ((string what, CardReasons on, CardReasons off) in new[] {
            ("1 shooter, 6 Strikes (freeing 2) offered Rain Shot", BalanceOffer("CARD.RAIN_SHOT", "Attack", true, true, balanced), BalanceOffer("CARD.RAIN_SHOT", "Attack", true, false, balanced)),
            ("1 shooter, 3 Strikes (even) offered Uproot", BalanceOffer("CARD.UPROOT", "Skill", false, true, [balanced[0], .. Strikes(3)]), BalanceOffer("CARD.UPROOT", "Skill", false, false, [balanced[0], .. Strikes(3)])) })
            Check($"arrow balance: at even nothing changes ({what})",
                !on.ArrowOver && !on.Lean && on.State == off.State && on.Detail == off.Detail && on.Green == off.Green && on.Keeps == off.Keeps);
        CardReasons strikesFour = BalanceOffer("CARD.RAIN_SHOT", "Attack", true, true, [balanced[0], .. Strikes(4)]);
        Check("arrow balance: 1 shooter + 4 Strikes (freeing 4/3) offered Rain Shot: taking it makes 2 shooters above 4/3, so no suggestion (by the rule as written)",
            strikesFour.ArrowOver);
        Check("arrow balance: multi-hit Attacks count each hit, a shooter's own hits and a Skill count nothing, a third is not rounded",
            PickReasons.ArrowBalanceOf(true, false, 1, 0, 3) == PickReasons.ArrowBalance.ShooterOver &&   // 2 shooters, 1 free
            PickReasons.ArrowBalanceOf(true, false, 1, 0, 5) == PickReasons.ArrowBalance.ShooterOver &&
            PickReasons.ArrowBalanceOf(true, false, 1, 0, 6) == PickReasons.ArrowBalance.None &&
            PickReasons.ArrowBalanceOf(true, false, 1, 1, 0) == PickReasons.ArrowBalance.ShooterOver && PickReasons.ArrowBalanceOf(true, false, 1, 2, 0) == PickReasons.ArrowBalance.None &&
            PickReasons.ArrowBalanceOf(false, true, 2, 0, 5) == PickReasons.ArrowBalance.FreeingNeeded && PickReasons.ArrowBalanceOf(false, true, 2, 0, 6) == PickReasons.ArrowBalance.None);
        CardReasons multiBalance = BalanceOffer("CARD.QUICK_SHOT", "Attack", true, true,
            [Balance("CARD.FOOLISH_SHOT", shooter: true, rarity: "Basic"), Balance("CARD.WHIRL", hits: 5), Balance("CARD.STRIKE_FOOL", rarity: "Basic")]);
        Check("arrow balance: a 5-hit Attack and a Strike (6 hits, freeing 2) let a second shooter through", !multiBalance.ArrowOver);
        // A shooter that fills the open all-enemy need (Rain Shot) keeps its normal verdict past the Arrow line; once the
        // deck holds an all-enemy card the rule applies again.
        SolveLists balanceLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[\"CARD.RAIN_SHOT\",\"CARD.AOE_CARD\",\"CARD.AOE_CARD2\"],\"attack\":[],\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"))!;
        CardReasons RainAt(int act, params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("FOOL", 3, act, 5, 0, deck, [], shoot, balanceLists, null, null), [Balance("CARD.RAIN_SHOT", "Attack", true)])[0];
        CardFacts[] pastEven = [Balance("CARD.FOOLISH_SHOT", shooter: true, rarity: "Basic"), Balance("CARD.QUICK_SHOT", shooter: true),
            Balance("CARD.SKY_SHOT", shooter: true), Balance("CARD.STRIKE_FOOL", rarity: "Basic"), Balance("CARD.BOW_SMACK")];
        foreach (int actNo in new[] { 1, 2 })
        {
            CardReasons rainOpen = RainAt(actNo, pastEven), rainClosed = RainAt(actNo, [.. pastEven, Balance("CARD.AOE_CARD"), Balance("CARD.AOE_CARD2")]);
            Check($"arrow balance: act {actNo}, past even and no all-enemy card, Rain Shot keeps its normal verdict (the open all-enemy need)",
                !rainOpen.ArrowOver && rainOpen is { State: PickState.Need, Green: true } &&
                CardJudge.BarredWhy([Balance("CARD.RAIN_SHOT", shooter: true)], pastEven.Select(c => c.Id), pastEven, [rainOpen]).Count == 0);
            Check($"arrow balance: act {actNo}, past even and the all-enemy need filled (the act's target held), Rain Shot gets no suggestion",
                rainClosed.ArrowOver && rainClosed.State == PickState.Plain);
        }
        Check("arrow balance: a shooter on no all-enemy list (Twin Shot) gets no exemption with the need open",
            CardJudge.Judge(new RunFacts("FOOL", 3, 1, 5, 0, pastEven, [], shoot, balanceLists, null, null), [Balance("CARD.TWIN_SHOT", "Attack", true)])[0].ArrowOver);
        Check("arrow balance: a non-Fool deck is never touched", CardJudge.Judge(new RunFacts("IRONCLAD", 3, 2, 20, 0, hotsauce, [], shoot, null, null, null),
            [Balance("CARD.TWIN_SHOT", shooter: true)])[0] is { ArrowOver: false });
        if (Directory.Exists(CardCatalog.DefaultSource))
        {
            CardCatalog tags = new(null);
            string[] shooters = ["BLOSSOM_SHOT", "DIVINE_SHOT", "FOOLISH_SHOT", "HEAVY_SHOT", "HOBBLING_SHOT", "MELODIC_SHOT", "QUICK_SHOT", "RAIN_SHOT",
                "REPEAT_SHOT", "SKY_SHOT", "THE_SHOT", "TRICK_SHOT", "TWIN_SHOT"];
            Check("arrow balance: the probe reads CardTag.Shoot from the decompile, the 13 shooters and no others (Blot Out the Sky only reads the tag)",
                shooters.All(n => tags.Facts(new SynergyItem("CARD." + n, n)).Shoot) &&
                !tags.Facts(new SynergyItem("CARD.BLOT_OUT_THE_SKY", "x")).Shoot && !tags.Facts(new SynergyItem("CARD.RECALL", "x")).Shoot);
        }
        // Reptile Trinket's Strength is conditional (a potion, that turn), so it feeds no Strength card;
        // Dominate needs the Vulnerable it makes, so Bash and Uppercut feed it and it never waits on "users".
        JsonObject strength = JsonNode.Parse("""
            {"basic":["BASH"],
             "synergy":{"cards":{"THRASH":[["exhaust"],["power:Strength"]],"INFLAME":[["power:Strength"],[]],
                          "BASH":[["power:Vulnerable"],[]],"UPPERCUT":[["power:Vulnerable"],[]],
                          "DOMINATE":[["power:Strength","power:Vulnerable"],["power:Vulnerable"]]},
                        "relics":{"RELIC.REPTILE_TRINKET":[["power:Strength"],[]]}}}
            """)!.AsObject();
        SynergyItem trinket = new("RELIC.REPTILE_TRINKET", "trinket", Relic: true);
        Check("conditional: Reptile Trinket feeds no Strength card, Inflame does; Dominate is fed by Vulnerable, not waiting on users",
            Synergy.Of(strength, "X", Card("THRASH"), [trinket], PickReasons.NotALink) == null &&
            Synergy.Of(strength, "X", trinket, [Card("THRASH")], PickReasons.NotALink) == null &&
            Synergy.Of(strength, "X", Card("THRASH"), [Card("INFLAME")], PickReasons.NotALink) != null &&
            Synergy.Users(strength, Card("DOMINATE"), [Card("BASH"), Card("UPPERCUT")], PickReasons.Boost, PickReasons.NotALink) == -1 &&
            Synergy.Feeders(strength, Card("DOMINATE"), [Card("BASH"), Card("UPPERCUT")], PickReasons.Boost, PickReasons.NotALink) == 2);
        Check("body slam: yellow with 1 good Block card, no mark with none, left alone from 2; other cards untouched",
            PickReasons.FewGoodBlock("A", PickReasons.BodySlam, 1) is { State: PickState.AlwaysGood, Green: false, Detail: var detail2 } && detail2 == PickReasons.OneGoodBlockLine &&
            PickReasons.FewGoodBlock("A", PickReasons.BodySlam, 0) is { State: PickState.FewCostly, Green: false, Detail: var detail3 } && detail3 == PickReasons.NoGoodBlockLine &&
            PickReasons.FewGoodBlock("A", PickReasons.BodySlam, 2) == null && PickReasons.FewGoodBlock("A", "CARD.PYRE", 0) == null);
        Check("draw: Unceasing Top closes the draw need and Pyre's little-draw line; other relics don't",
            SolveLists.DrawCovered([SolveLists.UnceasingTop]) && !SolveLists.DrawCovered(["RELIC.FIDDLE"]) &&
            !lists.Solved("IRONCLAD", "CARD.BATTLE_TRANCE", 2, [], [SolveLists.UnceasingTop]).Contains("draw"));
        Check("x-cost: Brace needs one energy card, other X cards three",
            !lists.XStarved(true, ["PYRE"], [], "CARD.BRACE") &&
            lists.XStarved(true, [], [], "CARD.BRACE") && lists.XStarved(true, ["PYRE"], [], "CARD.WHIRLWIND"));
        CardReasons Barely(string[] with, string[] needs, int fed, int act = 1, bool unfed = false) =>
            PickReasons.Judge("A", with, needs, false, true, false, true, act, unfed: unfed, fed: fed);
        Check("fed: exactly 1 feeder makes a need or pairing card barely fed, overriding Need and PaysOff",
            PickReasons.FedSources == 2 && Barely(["x"], ["block"], 1).State == PickState.BarelyFed &&
            Barely(["x"], [], 1, 2).State == PickState.BarelyFed && Barely([], ["block"], 1).State == PickState.BarelyFed &&
            Barely(["x"], ["block"], 2).State == PickState.Need && Barely(["x"], [], 3).State == PickState.PaysOff &&
            Barely(["x"], ["block"], -1).State == PickState.Need && Barely([], [], 1, 2).State != PickState.BarelyFed);
        Check("fed: zero feeders stays unfed, and a card that depends on nothing (Colossus-like, 3 suppliers) pays off",
            Barely([], ["block"], 0, unfed: true).State == PickState.Unfed &&
            Barely(["x"], ["block"], 1, unfed: true).State == PickState.Unfed &&
            Barely(["a", "b", "c"], [], Feeders("COLOSSUS", Card("BASH"), Card("THUND"), Card("TREM2"))).State ==
                PickState.PaysOff &&
            PickReasons.Judge("A", ["x"], ["block"], true, true, false, true, 1, fed: 1).State == PickState.Plain);

        // Barely used: a card that needs nothing itself and whose makes only 1 owned card uses.
        JsonObject used = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"CALCIFY":[["osty attacks"],[]],"NOESC":[["osty attacks"],[]],"POKE":[["attacks"],[]],
                          "UNLEASH":[[],["osty attacks"]],"BONE":[[],["osty attacks"]],"BASH":[[],["attacks"]],
                          "FEEDER":[["osty attacks"],["x"]]},
                        "relics":{"RELIC.R":[[],["osty attacks"]]}}}
            """)!.AsObject();
        int Users(string id, params SynergyItem[] owned) =>
            Synergy.Users(used, Card(id), owned, PickReasons.Boost, PickReasons.NotALink);
        CardReasons Spec(string id, string[] needs, params SynergyItem[] owned)
        {
            Synergy? l = Synergy.Of(used, "X", Card(id), owned, PickReasons.NotALink);
            return PickReasons.Judge(id, PickReasons.With(l), needs, false, true, false, true, 1,
                users: Users(id, owned));
        }
        Check("users: counts owned cards that need what it makes, not relics; -1 when it needs something or makes nothing",
            Users("CALCIFY") == 0 && Users("CALCIFY", Card("UNLEASH")) == 1 &&
            Users("CALCIFY", Card("UNLEASH"), Card("BONE")) == 2 &&
            Users("CALCIFY", Card("UNLEASH"), new SynergyItem("RELIC.R", "r", Relic: true)) == 1 &&
            Users("FEEDER", Card("UNLEASH")) == -1 && Users("UNLEASH", Card("CALCIFY")) == -1 &&
            Users("POKE", Card("BASH")) == -1);
        Check("users: exactly 1 user makes a need-green or pairing card yellow with its own line; 0 or 2+ is unchanged",
            PickReasons.BarelyUsedLine == "only 1 card in your deck uses it" &&
            Spec("CALCIFY", ["block"], Card("UNLEASH")).State == PickState.BarelyUsed &&
            Spec("CALCIFY", [], Card("UNLEASH")).State == PickState.BarelyUsed &&
            !Spec("CALCIFY", ["block"], Card("UNLEASH")).Green &&
            Spec("NOESC", ["block"], Card("UNLEASH"), Card("BONE")).State == PickState.Need &&
            Spec("NOESC", [], Card("UNLEASH"), Card("BONE")).State == PickState.PaysOff &&
            Spec("CALCIFY", ["block"]).State == PickState.Need &&
            PickReasons.Words([Spec("CALCIFY", ["block"], Card("UNLEASH"))]) ==
                "[gold]CALCIFY[/gold]: only 1 card in your deck uses it");
        Check("users: a card that depends on something or links to nothing owned is not marked by the rule",
            Spec("POKE", [], Card("UNLEASH")).State == PickState.Plain &&
            PickReasons.Judge("A", ["x"], ["block"], false, true, false, true, 1, users: 3).State == PickState.Need &&
            PickReasons.Judge("A", [], [], false, true, false, true, 1, users: 1).State == PickState.Plain);

        // Kill: a card that pays out on the kill pairs with what grows its own hit.
        SolveLists fatal = SolveLists.Parse(Encoding.UTF8.GetBytes(file.Replace("\"multi\"", "\"kill\":[\"FEED\"],\"multi\"")))!;
        Check("kill: pairs with Strength and Vigor makers and Tracking only (relics too), and only for a card on the list",
            fatal.KillHelpers("FEED", [Card("INFLAME"), Card("INFLAME"), Card("BLEED"), vajra, Card("CARD.TRACKING")],
                links).SequenceEqual(["inflame", "vajra", "card.tracking"]) &&
            !fatal.KillHelpers("FEED", [Card("BLEED"), Card("SHIV")], links).Any() &&
            fatal.KillHelpers("FEED", [Card("INFLAME"), Card("CARD.TRACKING")], null).SequenceEqual(["card.tracking"]) &&
            !fatal.KillHelpers("CLAP", [Card("INFLAME")], links).Any() &&
            !lists.KillHelpers("FEED", [Card("INFLAME")], links).Any() && !fatal.Listed("FEED"));
        SolveLists solved = SolveLists.Parse(Encoding.UTF8.GetBytes(
            file.Replace("\"multi\"", "\"attack\":[\"HEMO\",\"FEED\"],\"kill\":[\"FEED\"],\"multi\"")))!;
        string[] full = ["INFLAME", "CLAP", "WHIRL", "HEMO", "HEMO", "FEED"];
        Check("damage solved: needs a grower, the act's multi count and 3 strong attacks; then Attacks only, never a kill card",
            solved.DamageSolved(full, 2) && !solved.DamageSolved(full[1..], 2) && !solved.DamageSolved(full[..5], 2) &&
            !solved.DamageSolved(["INFLAME", "CLAP", "HEMO", "HEMO", "FEED"], 2) &&
            solved.DamageSolved(["INFLAME", "CLAP", "HEMO", "HEMO", "FEED"], 1) &&
            solved.AttackSurplus("X", true, full, 2) && !solved.AttackSurplus("X", false, full, 2) &&
            !solved.AttackSurplus("FEED", true, full, 2));
        Check("damage solved: a well-fed payoff Attack is exempt from the surplus rule, a plain giver is not",
            solved.AttackSurplus("X", true, full, 2) && !solved.AttackSurplus("X", true, full, 2, fedPayoff: true) &&
            !solved.AttackSurplus("X", false, full, 2, fedPayoff: true));
        // No costly attack: a discount card is yellow in any act while the deck holds no Attack costing 3 or more.
        SolveLists extra = SolveLists.Parse(Encoding.UTF8.GetBytes(
            file.Replace("\"multi\"", "\"discount\":[\"UNREL\"],\"attackCount\":[\"STOMP\"],\"multi\"")))!;
        CardReasons Target(int costly, int act = 1, string[]? needs = null) => PickReasons.Judge("A", ["x"], needs ?? [],
            false, true, false, true, act, noTarget: extra.NoTarget("UNREL", costly));
        Check("discount: yellow with no costly attack, in every act, over Need and PaysOff; judged as before with one",
            SolveLists.CostlyAttack == 3 && Target(0).State == PickState.NoTarget &&
            Target(0, 3, ["block"]).State == PickState.NoTarget && Target(1).State == PickState.PaysOff &&
            Target(1, 2, ["block"]).State == PickState.Need && !extra.NoTarget("INFLAME", 0) && !lists.NoTarget("UNREL", 0) &&
            !extra.Listed("UNREL") && !extra.Listed("STOMP"));
        Check("discount: a small discount on a card costing all the energy needs Attacks that go free, those costing exactly that much",
            extra.NoTarget("UNREL", 2, 3, 3, 1, 0) && !extra.NoTarget("UNREL", 2, 3, 3, 1, 1) &&
            !extra.NoTarget("UNREL", 0, 3, 3, 1, 1) && extra.NoTarget("UNREL", 0, 2, 3, 0, 0) &&
            !extra.NoTarget("UNREL", 1, 2, 3, 0, 0) && extra.NoTarget("UNREL", 0, 1, 3, 1, 0) &&
            !extra.NoTarget("INFLAME", 0, 3, 3, 1, 0));
        Check("discount: a discount card's Energy var is not energy per turn",
            PickReasons.EnergyPerTurn(3, 0, [0, 0, 0], 3) == 3 && PickReasons.EnergyPerTurn(3, 0, [1, 0, 0], 3) > 3);
        Check("discount: a file without the lists still loads",
            lists.Cards("discount").Count == 0 && lists.Cards("attackCount").Count == 0);

        // Cheap with attacks: act 1 only, an attack-heavy deck (half or more), only for a card that is otherwise plain.
        Check("attackCount: half the deck being Attacks is the line, act 1 only",
            SolveLists.AttackHeavy == 0.5 && extra.CheapWithAttacks("STOMP", 1, 5, 10) &&
            !extra.CheapWithAttacks("STOMP", 1, 4, 10) && !extra.CheapWithAttacks("STOMP", 2, 9, 10) &&
            !extra.CheapWithAttacks("STOMP", 3, 9, 10) && !extra.CheapWithAttacks("STOMP", 1, 0, 0) &&
            !extra.CheapWithAttacks("INFLAME", 1, 9, 10) && !lists.CheapWithAttacks("STOMP", 1, 9, 10));
        Check("attackCount: yellow only when otherwise plain; green and unfed states stay",
            PickReasons.Judge("A", [], [], false, true, false, true, 1, attackCheap: true).State == PickState.AttackCheap &&
            PickReasons.Judge("A", [], [], false, true, false, false, 1, attackCheap: true).State == PickState.AttackCheap &&
            PickReasons.Judge("A", [], ["multi"], false, true, false, true, 1, attackCheap: true).State == PickState.Need &&
            PickReasons.Judge("A", ["x"], [], false, true, false, true, 1, attackCheap: true).State == PickState.PaysOff &&
            PickReasons.Judge("A", [], [], false, true, false, true, 2, attackCheap: true).State == PickState.Plain &&
            !PickReasons.Judge("A", [], [], false, true, false, true, 1, attackCheap: true).Green);
        Check("boost: Strength, Focus and orb slots are boosts, Exhaust and Shivs are not",
            PickReasons.Boost("power:Strength") && PickReasons.Boost("frost focus") && PickReasons.Boost("dark slots") &&
            !PickReasons.Boost("exhaust") && !PickReasons.Boost("shiv") && !PickReasons.Boost("power:Poison"));
        Check("state: too late is act 2 or 3, can't link, on no list",
            State([], [], 1) == PickState.Plain && State([], [], 2) == PickState.TooLate &&
            State([], [], 3, two: true) == PickState.TooLate && State([], [], 2, listed: true) == PickState.Plain);
        CardReasons lateA = PickReasons.Judge("A", [], [], false, false, false, false, 2);
        Check("state: Hand of Greed is too late from act 3, no mark in act 2; other cards keep act 2",
            PickReasons.NotLateYet(PickReasons.HandOfGreed, 2, lateA).State == PickState.Plain &&
            PickReasons.NotLateYet(PickReasons.HandOfGreed, 3, lateA).State == PickState.TooLate &&
            PickReasons.NotLateYet("CARD.OTHER", 2, lateA).State == PickState.TooLate);
        CardReasons unfedLate = PickReasons.Judge("A", [], ["x"], false, true, false, true, 3, unfed: true);
        Check("words: in act 3 a card nothing feeds is too late and says why",
            unfedLate.State == PickState.TooLate && PickReasons.Words([unfedLate]).EndsWith(PickReasons.UnfedLateLine) &&
            PickReasons.Words([lateA]).EndsWith(PickReasons.TooLateLine));

        // "Enough already": a pairing alone stops being a reason when the deck has the card or enough givers.
        JsonObject vuln = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"BASH":[["power:Vulnerable"],[]],"THUNDER":[["power:Vulnerable"],[]],
                          "TREMBLE":[["power:Vulnerable"],[]],"BULLY":[[],["power:Vulnerable"]]},
                        "relics":{"PHROG":[[],["power:Vulnerable"]]}}}
            """)!.AsObject();
        SynergyItem phrog = new("PHROG", "phrog", Relic: true);
        CardReasons Judged(string id, int act, bool holdsCopy, params SynergyItem[] owned)
        {
            SynergyItem card = Card(id);
            List<SynergyItem> have = [.. owned];
            Synergy? found = Synergy.Of(vuln, "IRONCLAD", card, have, PickReasons.NotALink);
            IReadOnlyList<string> needs = early.Solved("IRONCLAD", id, act, have.Where(i => !i.Relic).Select(i => i.Id),
                []);
            return PickReasons.Judge(id, PickReasons.With(found), needs, false, true, false, true, act,
                enough: PickReasons.Enough(Synergy.Supply(vuln, found, have.Where(i => !i.Relic).ToList()), found),
                heldCopy: holdsCopy, manyCopies: have.Count(i => i.Id == id) >= PickReasons.CopiesPlenty);
        }
        // Vulnerable payoffs: Cruelty (makes nothing) and Bully (makes Attacks) count the deck's Vulnerable cards as feeders.
        JsonObject vp = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"BASH":[["power:Vulnerable"],["power:Vigor"]],"TREMBLE":[["power:Vulnerable"],[]],
                          "CRUELTY":[[],["power:Vulnerable"]],"BULLY":[["attacks"],["power:Vigor","power:Vulnerable"]],
                          "INFLAME":[["power:Strength"],[]],"HEAVY":[["attacks"],["power:Strength"]]},
                        "relics":{}}}
            """)!.AsObject();
        bool Vb(string k) => PickReasons.Boost(k);
        int FedBy(string id, params string[] deck) =>
            Synergy.FeederCards(vp, Card(id), deck.Select(Card).ToList(), PickReasons.Boost, PickReasons.NotALink);
        bool UnfedBy(string id, params string[] deck) =>
            Synergy.Unfed(vp, Card(id), deck.Select(Card).ToList(), PickReasons.Boost, PickReasons.NotALink);
        Check("vulnerable: Cruelty and Bully count the deck's Vulnerable cards as feeders; Strength stays a boost",
            PickReasons.Boost("power:Vulnerable") && FedBy("CRUELTY", "BASH", "TREMBLE") == 2 &&
            FedBy("BULLY", "BASH", "TREMBLE") == 2 && FedBy("HEAVY", "INFLAME") == -1);
        Check("vulnerable: with no Vulnerable card Cruelty is unfed, Bully is not, and Bash is not unfed",
            UnfedBy("CRUELTY", "INFLAME") && !UnfedBy("CRUELTY", "BASH") && !UnfedBy("BULLY", "INFLAME") &&
            !UnfedBy("BASH", "INFLAME") && FedBy("CRUELTY", "INFLAME") == 0);
        // A deck built around a resource: PlanPayoffs or more deck cards need what the card gives.
        JsonObject plan = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"FIEND":[["exhaust"],["power:Vigor"]],"BURN":[["exhaust"],[]],"BURN2":[["exhaust"],[]],
                          "ASHEN":[["attacks"],["exhaust"]],"EYE":[[],["exhaust"]],"RITUAL":[[],["exhaust"]]},
                        "relics":{}}}
            """)!.AsObject();
        HashSet<string> Plans(params string[] deck)
        {
            List<SynergyItem> have = deck.Select(Card).ToList();
            return Synergy.PlanTags(plan, Synergy.Of(plan, "IRONCLAD", Card("FIEND"), have, PickReasons.NotALink), have,
                "FIEND", PickReasons.PlanPayoffs);
        }
        bool FiendEnough(params string[] deck)
        {
            List<SynergyItem> have = deck.Select(Card).ToList();
            Synergy? found = Synergy.Of(plan, "IRONCLAD", Card("FIEND"), have, PickReasons.NotALink);
            return PickReasons.Enough(Synergy.Supply(plan, found, have), found, Plans(deck));
        }
        Check("plan: a deck with 2 payoffs for exhaust keeps wanting exhaust cards, with 1 or none it is enough as before",
            PickReasons.PlanPayoffs == 2 && Plans("BURN", "BURN2", "EYE", "RITUAL").Contains("exhaust") &&
            !FiendEnough("BURN", "BURN2", "EYE", "RITUAL") && Plans("BURN", "BURN2", "EYE").Count == 0 &&
            FiendEnough("BURN", "BURN2", "EYE") && Plans("BURN", "EYE", "EYE", "RITUAL").Contains("exhaust") &&
            Plans("BURN", "BURN2", "FIEND", "EYE").Count == 0);
        Check("plan: an Attack that feeds a plan is exempt from the damage-solved rule",
            solved.AttackSurplus("X", true, full, 2) &&
            !solved.AttackSurplus("X", true, full, 2, Plans("BURN", "BURN2", "EYE", "RITUAL").Count > 0) &&
            solved.AttackSurplus("X", true, full, 2, Plans("BURN", "BURN2").Count > 0));
        // Engine Power: gives something, depends on something the deck makes, fed by FeedersNeeded or more deck cards.
        JsonObject eng = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"VICIOUS":[["card draw"],["power:Vulnerable"]],"CRUELTY":[[],["power:Vulnerable"]],
                          "BASH":[["power:Vulnerable"],[]],"THUND":[["power:Vulnerable"],[]],"TREM":[["power:Vulnerable"],[]],
                          "FIST":[["power:Vulnerable"],[]],"INFLAME":[["power:Strength"],[]]},"relics":{}}}
            """)!.AsObject();
        string? Engine(string id, bool power, int deckSize, params string[] deck)
        {
            SynergyItem item = Card(id);
            List<SynergyItem> have = deck.Select(Card).ToList();
            int fedBy = Synergy.FeederCards(eng, item, have, PickReasons.Boost, PickReasons.NotALink);
            return PickReasons.EngineWords(power && Synergy.MakesBesides(eng, item, _ => false), fedBy, deckSize);
        }
        Check("engine: a Power that makes something and is fed by the deck's Vulnerable cards is strong, with the count (l)",
            PickReasons.EngineLine == "{0} of your cards trigger it" &&
            Engine("VICIOUS", true, 30, "BASH", "THUND", "TREM", "FIST") == "4 of your cards trigger it");
        Check("engine: not with too few feeders, a card that makes nothing, or a card that is not a Power (m)",
            Engine("VICIOUS", true, 30, "INFLAME") == null && Engine("VICIOUS", true, 30, "BASH") == null &&
            Engine("CRUELTY", true, 30, "BASH", "THUND", "TREM", "FIST") == null &&
            Engine("VICIOUS", false, 30, "BASH", "THUND", "TREM", "FIST") == null);
        Check("enough: the first Tremble with Paper Phrog and only Bash giving Vulnerable still pays off",
            Judged("TREMBLE", 1, false, phrog, Card("BASH")).State == PickState.PaysOff);
        Check("enough: Vulnerable with a payoff held needs three givers, so Bash, Thunderclap and a Tremble owned is plain",
            Judged("TREMBLE", 1, true, phrog, Card("BASH"), Card("THUNDER"), Card("TREMBLE")) is
                { State: PickState.Plain, Count: 0 } &&
            Judged("TREMBLE", 1, false, phrog, Card("BASH"), Card("THUNDER"), Card("BASH")).State == PickState.Plain &&
            PickReasons.VulnerableEnoughWithPayoff == 3);
        Check("enough: two Vulnerable givers and a payoff held is not yet enough",
            Judged("TREMBLE", 1, false, phrog, Card("BASH"), Card("THUNDER")).State == PickState.PaysOff &&
            Judged("TREMBLE", 1, false, phrog, Card("BASH"), Card("BASH")).State == PickState.PaysOff);
        Check("enough: a held copy no longer blanks a pairing, it is yellow; a third copy gets no mark",
            Judged("TREMBLE", 1, true, phrog).State == PickState.SecondCopy &&
            Judged("TREMBLE", 1, true, phrog, Card("BASH"), Card("TREMBLE")).State == PickState.SecondCopy &&
            Judged("TREMBLE", 1, true, phrog, Card("BASH"), Card("TREMBLE"), Card("TREMBLE")) is
                { State: PickState.Plain, Count: 0 } &&
            Judged("BULLY", 1, false, Card("BASH"), Card("THUNDER"), Card("TREMBLE")).State == PickState.PaysOff);
        Check("enough: a duplicate that fills a need keeps its need mark",
            PickReasons.Judge("A", ["x"], ["attack"], false, true, false, true, 1, enough: true).State == PickState.Need &&
            PickReasons.Judge("A", [], ["attack"], false, true, false, true, 1, enough: true).State == PickState.Need);
        Check("enough: the threshold and the empty case",
            PickReasons.EnoughSources == 2 && !PickReasons.Enough([]) &&
            !PickReasons.Enough([2, 1]) && PickReasons.Enough([2, 5]) &&
            PickReasons.Judge("A", ["x"], [], false, true, false, true, 2, enough: true).State == PickState.Plain);

        CardReasons R(string name, string[] with, string[] needs, PickState state) => new(name, with, needs, state);
        CardReasons plain = R("P", [], [], PickState.Plain), late = R("L", [], [], PickState.TooLate),
            spec = R("S", [], [], PickState.Speculative), link = R("B", ["x"], [], PickState.PaysOff);
        Check("skip: suggested in acts 2 and 3 when no card is green",
            !PickReasons.SkipIsGood(1, [plain, late]) && PickReasons.SkipIsGood(2, [plain, late, spec]) &&
            PickReasons.SkipIsGood(3, [plain]) && !PickReasons.SkipIsGood(2, [late, link]) &&
            !PickReasons.SkipIsGood(3, [R("N", [], ["block"], PickState.Need)]));

        string Words(params CardReasons[] cards) => PickReasons.Words(cards);
        Check("words: the early damage line",
            Words(R("A", [], ["attack"], PickState.Need)) == "[gold]A[/gold]: strong pick for early damage");
        Check("words: nothing to say", Words(plain, R("Q", [], [], PickState.Plain)) == PickReasons.Nothing);
        Check("words: a plain card gets no line, and the most reasons come first",
            Words(plain, link, R("C", ["x", "y"], ["damage"], PickState.Need)) ==
            "[gold]C[/gold]: synergizes with x, y; strong pick for damage scaling\n[gold]B[/gold]: synergizes with x");
        Check("words: three names, then how many more",
            Words(R("A", ["w", "x", "y", "z"], [], PickState.PaysOff)) == "[gold]A[/gold]: synergizes with w, x, y +1");
        Check("words: every need has its line, and energy has none",
            Words(R("A", [], ["damage", "block", "energy", "draw", "stars"], PickState.Need)) ==
            "[gold]A[/gold]: strong pick for damage scaling; strong pick for Block scaling; " +
            "strong pick for card draw; strong pick for Stars");
        Check("words: cards with as many reasons keep the order they were offered in",
            Words(R("A", [], ["draw"], PickState.Need), link) ==
            "[gold]A[/gold]: strong pick for card draw\n[gold]B[/gold]: synergizes with x");
        Check("words: speculative then too late, after the green cards",
            Words(late, spec, link) ==
            "[gold]B[/gold]: synergizes with x\n[gold]S[/gold]: nothing in your deck uses it yet\n" +
            "[gold]L[/gold]: Late in run for this");

        Check("words: the three new yellow lines come after the green ones",
            Words(R("C", [], [], PickState.AttackCheap), R("B", [], [], PickState.BarelyFed), R("N", [], [], PickState.NoTarget),
                link) ==
            "[gold]B[/gold]: synergizes with x\n[gold]B[/gold]: only 1 card in your deck feeds it\n" +
            "[gold]N[/gold]: no costly attack for it yet\n[gold]C[/gold]: cheap with your attacks");
        Check("skip: the new yellow states are not green",
            PickReasons.SkipIsGood(2, [R("A", [], [], PickState.BarelyFed), R("N", [], [], PickState.NoTarget),
                R("C", [], [], PickState.AttackCheap)]));

        Check("weak all: a card that applies Weak to all enemies has a full multi-enemy need at any Ascension",
            SolveLists.AppliesWeakToAll(true, true) && !SolveLists.AppliesWeakToAll(true, false) &&
            !SolveLists.AppliesWeakToAll(false, true) &&
            !SolveLists.Soft("multi", 1, 0, 1, weakAll: true) && SolveLists.Soft("multi", 1, 0, 1, weakAll: false) &&
            SolveLists.Soft("multi", 1, 0, 1) && !SolveLists.Soft("multi", 1, 8, 1) &&
            PickReasons.Judge("Deathbringer", [], ["multi"], false, true, true, true, 1, soft: false).State == PickState.Need &&
            PickReasons.Words([PickReasons.Judge("Deathbringer", [], ["multi"], false, true, true, true, 1)])
                == "[gold]Deathbringer[/gold]: strong pick against multiple enemies");
        Check("doom and poison: non-Basic Doom or Poison cards on enemies count as early damage beside Attacks",
            SolveLists.AppliesDoomOrPoison(true, true) && !SolveLists.AppliesDoomOrPoison(true, false) &&
            !SolveLists.AppliesDoomOrPoison(false, true) &&
            SolveLists.CountsAsEarlyDamage(false, true, false) && SolveLists.CountsAsEarlyDamage(false, false, true) &&
            !SolveLists.CountsAsEarlyDamage(true, true, false) && !SolveLists.CountsAsEarlyDamage(true, false, true) &&
            !SolveLists.CountsAsEarlyDamage(false, false, false) &&
            string.Join(",", early.Solved("IRONCLAD", "HEMO", 1, [], [], addedAttacks: 2)) == "attack" &&
            string.Join(",", early.Solved("IRONCLAD", "HEMO", 1, [], [], addedAttacks: 3)) == "");
        // Stand-in deck for the Doom count: each card's vars as the game's models give them, Basic ones skipped.
        int DoomCount(string[] ids) => ids.Count(id => id != "BASIC_DOOM" && SolveLists.AppliesDoom(
            id.StartsWith("DOOM"), true, id == "COUNTDOWN"));
        // Doom deck: 3 non-Basic Doom cards held turn an offered Doom card green.
        string? doom3 = PickReasons.DoomWords(true, 3), doom2 = PickReasons.DoomWords(true, 2);
        CardReasons Doomed(string name, string? line, int act = 2, bool listed = false) =>
            PickReasons.Judge(name, [], [], false, listed, false, false, act, strong: line);
        Check("doom deck: Countdown and Scourge are green with 3 Doom cards held, even where they would be too late",
            doom3 == "adds to your Doom: 3 Doom cards in your deck" &&
            Doomed("Countdown", doom3).State == PickState.Strong && Doomed("Countdown", doom3).Green &&
            Doomed("Scourge", doom3, 3).State == PickState.Strong &&
            Doomed("Scourge", PickReasons.DoomWords(true, 5)).Detail == "adds to your Doom: 5 Doom cards in your deck" &&
            Words(Doomed("Scourge", doom3)) == "[gold]Scourge[/gold]: adds to your Doom: 3 Doom cards in your deck");
        Check("doom deck: with 2 Doom cards, or for a card that does not apply Doom, nothing is green and too late stays red",
            doom2 == null && PickReasons.DoomWords(false, 4) == null && !Doomed("Countdown", doom2).Green &&
            Doomed("Countdown", doom2).State == PickState.TooLate);
        // Path hints: feeders in proportion to deck size, no second scaling plan in a Doom deck,
        // and a stacking Power offered again.
        JsonObject hints = JsonNode.Parse("""
            {"basic":[],"synergy":{"cards":{
              "CALCIFY":[["Osty damage"],["Osty attacks"]],"UNLEASH":[["Osty attacks"],[]],"HIGH_FIVE":[["Osty attacks"],[]],
              "HANG":[["power:Hang"],["power:Hang"]],"NO_ESCAPE":[["Doom application","power:Doom"],["power:Doom"]],
              "DEATHBRINGER":[["Doom application","power:Doom"],[]],"SHROUD":[["power:Shroud"],["power:Doom"]],
              "BLIGHT":[["power:Doom"],[]],"DOOMER":[["power:Doom"],[]],"STRIKE":[[],[]]},
              "relics":{"VAJRA":[["Osty attacks"],[]]}}}
            """)!.AsObject();
        SynergyItem HC(string id) => new(id, id);
        int Cards(string id, params string[] deck) =>
            Synergy.FeederCards(hints, HC(id), deck.Select(HC).ToList(), PickReasons.Boost, PickReasons.NotALink);
        Check("feeders: relics don't count, a card counts once however many copies, none for a card that depends on nothing",
            Cards("CALCIFY", "UNLEASH", "HIGH_FIVE", "HIGH_FIVE", "STRIKE") == 2 &&
            Cards("CALCIFY", "UNLEASH", "VAJRA") == 1 && Cards("UNLEASH", "HIGH_FIVE") == -1 &&
            PickReasons.FeedersNeeded(20) == 2 && PickReasons.FeedersNeeded(31) == 3 && PickReasons.FeedersNeeded(45) == 4);
        CardReasons Fed(int cards, int deckSize) =>
            PickReasons.Judge("Calcify", ["Unleash", "High Five"], [], false, false, false, true, 3, fed: cards + 1,
                feederCards: cards, deckSize: deckSize);
        Check("feeders: Calcify+ fed by 2 cards in a 31-card deck is yellow 'only 2 of your 31 cards feed it'",
            Fed(2, 31) is { Green: false, State: PickState.FewFeeders, Detail: "only 2 of your 31 cards feed it" } &&
            Words(Fed(2, 31)) == "[gold]Calcify[/gold]: only 2 of your 31 cards feed it");
        Check("feeders: enough cards keeps the green; exactly 1 keeps the BarelyFed line; 2 in a small deck is enough",
            Fed(3, 31).State == PickState.PaysOff && Fed(2, 29).State == PickState.PaysOff &&
            Fed(1, 31).State == PickState.BarelyFed && Words(Fed(1, 31)) == "[gold]Calcify[/gold]: only 1 card in your deck feeds it");
        CardReasons Scaling(bool otherScaling, int cards = 3) =>
            PickReasons.Judge("Hang", ["Sleight of Flesh"], [], false, false, false, true, 3, fed: 3, feederCards: cards,
                deckSize: 31, otherScaling: otherScaling);
        Check("doom deck: another damage-scaling plan is yellow 'you already scale with Doom', and outranks too few feeders",
            Scaling(true) is { Green: false, State: PickState.OtherScaling } &&
            Words(Scaling(true, 2)) == "[gold]Hang[/gold]: you already scale with Doom" &&
            Scaling(false).State == PickState.PaysOff && Scaling(false, 2).State == PickState.FewFeeders);
        List<SynergyItem> doomHand = new[] {"NO_ESCAPE", "DEATHBRINGER", "BLIGHT"}.Select(HC).ToList();
        bool OtherScaling(string id, IReadOnlyList<SynergyItem> deck, int doomCards) =>
            PickReasons.DoomDeck(doomCards, Synergy.AnyNeeds(hints, deck, PickReasons.DoomTag)) &&
            !Synergy.Touches(hints, HC(id), PickReasons.DoomKey) &&
            (Synergy.Touches(hints, HC(id), PickReasons.DamageScaling) || Synergy.Stacks(hints, HC(id), PickReasons.SelfStacking));
        Check("doom deck: Hang scales another way, Calcify too; a Doom card or a plain one does not; no payoff or 2 Doom cards is no Doom deck",
            OtherScaling("HANG", doomHand, 3) && OtherScaling("CALCIFY", doomHand, 3) &&
            !OtherScaling("SHROUD", doomHand, 3) && !OtherScaling("NO_ESCAPE", doomHand, 3) && !OtherScaling("STRIKE", doomHand, 3) &&
            !OtherScaling("HANG", doomHand, 2) && !OtherScaling("HANG", [HC("BLIGHT"), HC("DEATHBRINGER"), HC("DOOMER")], 3) &&
            Synergy.AnyNeeds(hints, doomHand, "power:Doom") && !Synergy.AnyNeeds(hints, [HC("BLIGHT")], "power:Doom"));
        // Rule D: a second copy of an owned Power whose game power stacks.
        CardReasons Shroud(int copies, int cards, bool stacks = true, bool many = false) =>
            PickReasons.Judge("Shroud", [], [], false, true, false, true, 3, ownedPower: true, manyCopies: many,
                feederCards: cards, deckSize: 31, stacksPower: stacks, copies: copies);
        Check("stacking power: Shroud with 2 held and 3 Doom feeders in 31 cards is yellow 'stacks with your 2 Shroud'",
            Shroud(2, 3) is { Green: false, State: PickState.StacksPower, Detail: "stacks with your 2 Shroud" } &&
            Shroud(2, 3, many: true).State == PickState.StacksPower &&
            Words(Shroud(2, 3)) == "[gold]Shroud[/gold]: stacks with your 2 Shroud");
        Check("stacking power: a single-instance Power, too few feeders or a fourth copy stays blank",
            Shroud(1, 3, stacks: false).State == PickState.Plain && Shroud(1, 2).State == PickState.Plain &&
            Shroud(3, 3, many: true).State == PickState.Plain);
        SolveLists stackLists = SolveLists.Parse(Encoding.UTF8.GetBytes("""
            {"v":2,"damage":[],"block":[],"energy":[],"draw":[],"stars":[],"singleStack":["CARD.TANK"],
             "relics":{"damage":[],"block":[],"energy":[],"draw":[]},"strong":[],"costly":[]}
            """))!;
        Check("stacking power: the singleStack list holds Tank, not Shroud",
            stackLists.OnList(SolveLists.SingleStack, "CARD.TANK") && !stackLists.OnList(SolveLists.SingleStack, "CARD.SHROUD"));
        // Rule E: damage taken over winners' this act opens the block need again.
        CardReasons Undeath(double? took, double winners) =>
            PickReasons.Judge("Undeath", [], [], false, true, false, false, 2,
                strong: SolveLists.OverWinnersWords(true, took, winners));
        Check("over winners: block need met and 15 over is green 'you've taken 15 more damage than winners this act'",
            Undeath(60, 45) is { Green: true, State: PickState.Strong } &&
            Words(Undeath(60, 45)) == "[gold]Undeath[/gold]: you've taken 15 more damage than winners this act" &&
            SolveLists.OverWinnersWords(true, 55, 45) != null);
        Check("over winners: 9 over, a card off the block list, or no ruler data leaves it unchanged",
            Undeath(54, 45).State == PickState.Plain && SolveLists.OverWinnersWords(true, 54.4, 45) == null &&
            SolveLists.OverWinnersWords(false, 60, 45) == null && Undeath(null, 0).State == PickState.Plain);
        Check("doom deck: Doom needs a Doom var on an enemy-target card or Countdown's var; Poison does not count",
            SolveLists.AppliesDoom(true, true) && !SolveLists.AppliesDoom(true, false) &&
            !SolveLists.AppliesDoom(false, true) && SolveLists.AppliesDoom(false, false, true) &&
            !SolveLists.AppliesDoom(false, true, false) &&
            // A Poison var is no Doom var: a deck of three Poison cards leaves a Doom card unmarked.
            DoomCount(["POISON_A", "POISON_B", "POISON_C"]) == 0 &&
            PickReasons.DoomWords(true, DoomCount(["POISON_A", "POISON_B", "POISON_C"])) == null &&
            PickReasons.DoomWords(true, DoomCount(["DOOM_A", "DOOM_B", "POISON_A", "BASIC_DOOM"])) == null &&
            PickReasons.DoomWords(true, DoomCount(["DOOM_A", "DOOM_B", "COUNTDOWN"])) == doom3);
        // Fetch rule: a fetch card is green with 2 non-Basic, non-Exhaust payoffs held.
        JsonObject fetchTable = JsonNode.Parse("""
            {"synergy":{"cards":{"DOOMA":[["power:Doom"],["power:Doom"]],"DOOMB":[["attacks"],["power:Doom","power:Vigor"]],
                          "EXH":[["exhaust"],["exhaust"]],"STR":[["attacks"],["power:Strength"]],
                          "VIG":[["attacks"],["power:Vigor"]],"PWRA":[["power:Doom"],["power:Doom"]],"PWRB":[["attacks"],["power:Doom"]],"FREE":[["attacks"],[]]}}}
            """)!.AsObject();
        SolveLists fetchLists = SolveLists.Parse(Encoding.UTF8.GetBytes("""
            {"v":2,"damage":[],"block":[],"energy":[],"draw":[],"stars":[],"fetch":["CARD.GRAVEBLAST"],
             "relics":{"damage":[],"block":[],"energy":[],"draw":[]},"strong":[],"costly":[]}
            """))!;
        bool Payoff(string id) => Synergy.IsPayoff(fetchTable, new(id, id), PickReasons.Boost, PickReasons.NotALink);
        List<string> Worth(params (string Id, bool Basic, bool Exhaust)[] deck) => deck
            .Where(d => PickReasons.WorthFetching(d.Basic, d.Exhaust, Payoff(d.Id), d.Id.StartsWith("PWR"))).Select(d => d.Id).Distinct().ToList();
        CardReasons Fetched(string id, List<string> worth) => PickReasons.Judge("Graveblast", [], [], false, false, false,
            false, 2, strong: PickReasons.FetchWords(fetchLists.OnList(SolveLists.Fetch, id), worth));
        List<string> two = Worth(("DOOMA", false, false), ("DOOMB", false, false));
        List<string> one = Worth(("DOOMA", false, false), ("FREE", false, false), ("STR", false, false), ("VIG", false, false));
        Check("fetch: a payoff needs a key that is not a boost and not a non-link (Strength, Vigor leave it out)",
            Payoff("DOOMA") && Payoff("DOOMB") && Payoff("EXH") && !Payoff("STR") && !Payoff("VIG") && !Payoff("FREE") &&
            !Synergy.IsPayoff(fetchTable, new("NONE", "none"), PickReasons.Boost, PickReasons.NotALink));
        Check("fetch: Graveblast is green with 1 built-up non-Exhaust payoff (FetchTargets), naming it, and beats too late",
            PickReasons.FetchTargets == 1 && two.Count == 2 && Fetched("CARD.GRAVEBLAST", two).State == PickState.Strong &&
            Fetched("CARD.GRAVEBLAST", one).Green &&
            Words(Fetched("CARD.GRAVEBLAST", two)) == "[gold]Graveblast[/gold]: brings back DOOMA, DOOMB");
        Check("fetch: nothing built up is no green; an Exhaust payoff or a Basic one is not worth fetching",
            one.Count == 1 && !Fetched("CARD.GRAVEBLAST", []).Green &&
            Worth(("DOOMA", false, false), ("EXH", false, true)).Count == 1 &&
            Worth(("DOOMA", false, false), ("DOOMB", true, false)).Count == 1 &&
            Fetched("CARD.GRAVEBLAST", []).State == PickState.TooLate);
        Check("fetch: Powers are not worth bringing back (a played Power leaves combat): none with only Powers, still the others",
            Payoff("PWRA") && Payoff("PWRB") && Worth(("PWRA", false, false), ("PWRB", false, false)).Count == 0 &&
            Fetched("CARD.GRAVEBLAST", Worth(("PWRA", false, false), ("PWRB", false, false))).State == PickState.TooLate &&
            Fetched("CARD.GRAVEBLAST", Worth(("PWRA", false, false), ("DOOMA", false, false), ("DOOMB", false, false))).Green &&
            Words(Fetched("CARD.GRAVEBLAST", Worth(("PWRA", false, false), ("DOOMA", false, false), ("DOOMB", false, false)))) ==
                "[gold]Graveblast[/gold]: brings back DOOMA, DOOMB");
        Check("fetch: a card off the fetch list is unaffected, and names stop at 3 with +n",
            !Fetched("CARD.INFLAME", two).Green && PickReasons.FetchWords(false, two) == null &&
            PickReasons.FetchWords(true, ["A", "B", "C", "D", "E"]) == "brings back A, B, C +2" &&
            !fetchLists.Listed("CARD.GRAVEBLAST"));
        // Cleanse rule: a cleanse card is green with 2+ Curses held.
        SolveLists cleanseLists = SolveLists.Parse(Encoding.UTF8.GetBytes("""
            {"v":2,"damage":[],"block":[],"energy":[],"draw":[],"stars":[],"cleanse":["CARD.CLEANSE"],
             "relics":{"damage":[],"block":[],"energy":[],"draw":[]},"strong":[],"costly":[]}
            """))!;
        CardReasons Cleansed(string id, int curseCount, int act = 2) => PickReasons.Judge("Cleanse", [], [], false, false,
            false, false, act, strong: PickReasons.CurseWords(cleanseLists.OnList(SolveLists.Cleanse, id), curseCount));
        Check("cleanse: green with 2+ Curses held, with the draft line, and beats too late",
            PickReasons.CurseCards == 2 && Cleansed("CARD.CLEANSE", 3).State == PickState.Strong &&
            Cleansed("CARD.CLEANSE", 2).Green && Cleansed("CARD.CLEANSE", 3, 3).Green &&
            Words(Cleansed("CARD.CLEANSE", 3)) == "[gold]Cleanse[/gold]: exhausts your Curses: 3 in your deck");
        Check("cleanse: not green with 1 Curse; a card off the cleanse list is unaffected; not a need list",
            !Cleansed("CARD.CLEANSE", 1).Green && Cleansed("CARD.CLEANSE", 1).State == PickState.TooLate &&
            !Cleansed("CARD.INFLAME", 5).Green && PickReasons.CurseWords(false, 5) == null &&
            !cleanseLists.Listed("CARD.CLEANSE"));
        // Doom second copy: green with the Doom line only when the card makes something besides Doom.
        JsonObject doomTable = JsonNode.Parse("""
            {"synergy":{"cards":{"SCOURGE":[["Doom application","card draw","power:Doom"],[]],
                          "ONLY":[["Doom application","power:Doom"],[]],
                          "WEAK":[["Doom application","power:Doom","power:Weak","attacks"],[]]}}}
            """)!.AsObject();
        bool Extra(string id) => Synergy.MakesBesides(doomTable, new(id, id),
            k => PickReasons.DoomKey(k) || PickReasons.Boost(k) || PickReasons.NotALink.Contains(k));
        CardReasons DoomCopy(string id, int held, int act = 2)
        {
            string? line = PickReasons.DoomWords(true, 4);
            return PickReasons.Judge(id, [], [], false, false, false, false, act, heldCopy: held >= 1,
                manyCopies: held >= PickReasons.CopiesPlenty, strong: line, strongAgain: PickReasons.DoomAgain(line, Extra(id)));
        }
        Check("doom second copy: Scourge (also makes card draw) is green with the Doom line, a Doom-only card stays yellow",
            Extra("SCOURGE") && !Extra("ONLY") && !Extra("WEAK") &&
            DoomCopy("SCOURGE", 1).State == PickState.Strong && DoomCopy("SCOURGE", 1).Green &&
            DoomCopy("SCOURGE", 1).Detail == "adds to your Doom: 4 Doom cards in your deck" &&
            DoomCopy("ONLY", 1).State == PickState.SecondCopy && DoomCopy("WEAK", 1).State == PickState.SecondCopy);
        Check("doom second copy: a first copy is green either way, a third copy gets no mark",
            DoomCopy("ONLY", 0).State == PickState.Strong && DoomCopy("SCOURGE", 0).State == PickState.Strong &&
            DoomCopy("SCOURGE", PickReasons.CopiesPlenty).State == PickState.Plain);
        Check("nothing line: the wording", PickReasons.Nothing == "Nothing identified your deck strongly needs.");
        Check("few summons: Reanimate is yellow under 3 Summon cards, green needs and pairings win, 3 judge as before",
            PickReasons.FewSummons("CARD.REANIMATE", 2) && !PickReasons.FewSummons("CARD.REANIMATE", 3) &&
            !PickReasons.FewSummons("CARD.INVOKE", 0) &&
            PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, fewSummons: true).State == PickState.FewSummons &&
            PickReasons.Judge("Reanimate", [], [], false, true, true, true, 3, fewSummons: true).State == PickState.FewSummons &&
            PickReasons.Judge("Reanimate", ["x"], [], false, true, true, true, 1, fewSummons: true).State == PickState.PaysOff &&
            PickReasons.Judge("Reanimate", [], ["block"], false, true, true, true, 1, fewSummons: true).State == PickState.Need &&
            PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, fewSummons: false).State == PickState.Plain &&
            PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, fewSummons: true, manyCopies: true).State == PickState.Plain &&
            !PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, fewSummons: true).Green &&
            PickReasons.Words([PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, fewSummons: true)])
                == "[gold]Reanimate[/gold]: good Osty block, but few Summon cards in your deck yet" &&
            PickReasons.Words([R("F", [], [], PickState.FewSummons), R("S", [], [], PickState.SoftNeed),
                R("A", [], [], PickState.AttackCheap)])
                == "[gold]S[/gold]: would help against multiple enemies\n[gold]F[/gold]: good Osty block, but few Summon cards in your deck yet\n[gold]A[/gold]: cheap with your attacks" &&
            PickReasons.SkipIsGood(2, [R("F", [], [], PickState.FewSummons)]));

        // Another Summon card is worth a slot at 4+ energy per turn.
        {
            double Four = PickReasons.EnergyPerTurn(3, 1, [], 20), Three = PickReasons.EnergyPerTurn(3, 0, [], 20);
            string? Up = PickReasons.SummonEnergyWords(true, Four);
            CardReasons Second(double energy, string? strong = null, bool soft = false, bool fewer = false, int act = 1) =>
                PickReasons.Judge("Reanimate", [], [], false, true, true, true, act, heldCopy: true, strong: strong,
                    fewSummons: fewer, summonEnergy: PickReasons.SummonEnergyWords(true, energy));
            // Delay-like next-turn card (Energy 1) and a now card (Energy 2) in a 20-card deck: 3 * 5 / 20 = 0.75.
            double fixture = PickReasons.EnergyPerTurn(3, 1, [0, 1, 0, 2, 0], 20);
            Check("summon energy: energy per turn = base + relics + card energy over a 5-card hand",
                Three == 3 && Four == 4 && Math.Abs(fixture - 4.75) < 1e-9 &&
                PickReasons.EnergyPerTurn(3, 0, [1, 1, 1, 1], 20) == 4 && PickReasons.EnergyPerTurn(3, 2, [], 0) == 5 &&
                PickReasons.EnergyPerTurn(3, 0, [0, -1], 10) == 3 && PickReasons.EnergyPerTurnForSummon == 4);
            Check("summon energy: second Reanimate is yellow with the new line at 4+ energy, unchanged below 4",
                Second(4).State == PickState.SummonEnergy && !Second(4).Green &&
                PickReasons.Words([Second(4)]) == "[gold]Reanimate[/gold]: you have the energy for another Summon" &&
                Second(3.9).State == PickState.Plain && PickReasons.SummonEnergyWords(true, 3.9) == null &&
                PickReasons.SummonEnergyWords(false, 6) == null &&
                PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, summonEnergy: Up).State == PickState.SummonEnergy &&
                Second(3.9, strong: "s").State == PickState.SecondCopy &&
                Second(4, strong: "s").State == PickState.SummonEnergy);
            Check("summon energy: a green Summon stays green, too late stays red, another yellow stays, a third copy stays unmarked",
                PickReasons.Judge("Reanimate", ["x"], [], false, true, true, true, 1, summonEnergy: Up).State == PickState.PaysOff &&
                PickReasons.Judge("Reanimate", [], ["block"], false, true, true, true, 1, summonEnergy: Up).State == PickState.Need &&
                PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, strong: "s", summonEnergy: Up).State == PickState.Strong &&
                PickReasons.Judge("Reanimate", [], [], false, false, false, false, 3, summonEnergy: Up).State == PickState.TooLate &&
                PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, fewSummons: true, summonEnergy: Up).State == PickState.FewSummons &&
                PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, gamble: true, summonEnergy: Up).State == PickState.Gamble &&
                PickReasons.Judge("Reanimate", [], [], false, true, true, true, 1, manyCopies: true, summonEnergy: Up).State == PickState.Plain);
        }

        Check("energy: an energy card is yellow, a strong one green, with 3 cards costing 2+ behind it; Supercritical unchanged",
            PickReasons.EnergyWords("PYRE", true, 4) == "4 of your cards cost 2 or more" &&
            PickReasons.EnergyWords("PYRE", true, 2) == null && PickReasons.EnergyWords("PYRE", false, 4) == null &&
            PickReasons.EnergyWords(PickReasons.Supercritical, true, 4) == null &&
            PickReasons.Judge("Invoke", [], [], false, true, false, true, 1, energy: "e").State == PickState.AlwaysGood &&
            PickReasons.Judge("Invoke", [], [], false, true, false, true, 1, energy: "e") is { Green: false, Detail: "e" } &&
            PickReasons.Judge("Borrowed", [], [], false, true, true, true, 1, energy: "e", energyStrong: true) is { Green: true, State: PickState.Strong, Detail: "e" } &&
            PickReasons.Judge("Borrowed", [], [], false, true, true, true, 3, energy: "e", energyStrong: true).Green &&
            PickReasons.Judge("Borrowed", [], [], false, true, true, true, 3, energy: "e", energyStrong: false, heldCopy: true) is { Green: false, State: PickState.AlwaysGood, Detail: "e" } &&
            PickReasons.Judge("Invoke", ["x"], [], false, true, false, true, 1, energy: "e").State == PickState.PaysOff &&
            PickReasons.Judge("Invoke", [], ["draw"], false, true, false, true, 1, energy: "e").State == PickState.Need &&
            PickReasons.Judge("Invoke", [], [], false, true, false, true, 1, energy: "e", manyCopies: true).State == PickState.Plain &&
            lists.IsStrong("PYRE") && !lists.IsStrong("DEMON") &&
            PickReasons.Words([PickReasons.Judge("Invoke", [], [], false, true, false, true, 1, energy: "4 of your cards cost 2 or more")])
                == "[gold]Invoke[/gold]: 4 of your cards cost 2 or more");

        // Permanent Strength makes multi-hit Attacks a damage solve; Not Yet is situational.
        JsonObject strTable = JsonNode.Parse("""
            {"basic":[],"synergy":{"cards":{"RUPTURE":[["power:Strength"],[]],"CARD.SETUP_STRIKE":[["power:Strength"],[]],
              "CONFLAGRATION":[["attacks"],["power:Strength"]],"UNMOVABLE":[[],[]],"BOOMERANG":[[],[]],"NOT_YET":[[],["exhaust"]],"FNP":[["exhaust"],[]]},
              "relics":{}}}
            """)!.AsObject();
        CardFacts Fact(string id, string type, int hits = 0, bool x = false) => new(new SynergyItem(id, id), id, type, "Rare",
            x, 1, -1, false, false, false, new HashSet<string>(), hits > 0 ? new Dictionary<string, int> { ["HitCount"] = hits } : []);
        CardReasons Strength(string offer, params string[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 1, 5, 0, deck.Select(d => Fact(d, d == "CONFLAGRATION" ? "Attack" : "Power", d == "CONFLAGRATION" ? 4 : 0)).ToList(), [],
                strTable, null, null, null),
            [Fact(offer, offer == "NOT_YET" ? "Skill" : "Attack", offer is "CONFLAGRATION" or "BOOMERANG" ? 4 : 0)])[0];
        CardReasons rupt = Strength("CONFLAGRATION", "RUPTURE"), second = Strength("CONFLAGRATION", "RUPTURE", "CONFLAGRATION"),
            third = Strength("CONFLAGRATION", "RUPTURE", "CONFLAGRATION", "CONFLAGRATION");
        Check("multihit: a multi-hit Attack is green with a permanent Strength maker, listing it",
            rupt is { State: PickState.PaysOff, Green: true } && rupt.With.Contains("RUPTURE"));
        Check("multihit: yellow with one copy held, no mark on a third copy",
            second.State == PickState.SecondCopy && !second.Green && third.State == PickState.Plain);
        Check("multihit: Setup Strike (Strength for one turn) starts no rule, and neither does an empty deck",
            !Strength("BOOMERANG", "CARD.SETUP_STRIKE").Green && !Strength("BOOMERANG").Green && Strength("BOOMERANG", "RUPTURE").Green &&
            PickReasons.TemporaryStrength.Contains("CARD.SETUP_STRIKE") && PickReasons.TemporaryStrength.Contains("CARD.MONOLOGUE") &&
            PickReasons.MultiHit(true, false, 2) && PickReasons.MultiHit(true, true, 0) &&
            !PickReasons.MultiHit(true, false, 1) && !PickReasons.MultiHit(false, true, 3));
        CardReasons notYet = Strength("NOT_YET", "FNP"), notYet3 = CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 1, 5, 0, [Fact("NOT_YET", "Skill"), Fact("NOT_YET", "Skill"), Fact("NOT_YET", "Skill")], [],
                strTable, null, null, null), [Fact("NOT_YET", "Skill")])[0];
        CardReasons notYetCard = CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 1, 5, 0, [Fact("FNP", "Power")], [], strTable, null, null, null),
            [Fact("CARD.NOT_YET", "Skill")])[0];
        Check("situational: Not Yet is yellow with its line, a third copy unmarked, others unaffected",
            notYetCard is { State: PickState.AlwaysGood, Green: false, Detail: "heals 10 damage if you have the space to play it" } &&
            !notYet.Green && PickReasons.SituationalLines.Count == 2 && notYet3.State == PickState.Plain &&
            PickReasons.AlwaysGood.ContainsKey("CARD.ALCHEMIZE"));

        // Draft rules.
        JsonObject bTable = JsonNode.Parse("""
            {"basic":["DEF"],"synergy":{"cards":{"CARD.BARRICADE":[[],["block scaling"]],"STONE":[["block scaling"],[]],
              "DEF":[["block scaling"],[]],"BODYSLAM":[[],["block scaling"]],"CARD.HELLRAISER":[[],["Strike cards"]],
              "SETUP":[["Strike cards"],[]],"PERF":[["Strike cards"],[]],"STRIKE":[["Strike cards"],[]],"POMMEL":[["Strike cards"],[]],
              "CARD.PYRE":[[],[]]},"relics":{}}}
            """)!.AsObject();
        CardFacts BFact(string id, string type, string rarity = "Common", bool draw = false) => new(new SynergyItem(id, id), id, type, rarity,
            false, 1, -1, false, false, false, new HashSet<string>(), draw ? new Dictionary<string, int> { ["Cards"] = 1 } : []);
        CardReasons Offer(string offer, string type, params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 2, 25, 1, deck, [], bTable, null, null, null), [BFact(offer, type, "Rare")])[0];
        CardFacts[] slamDeck = [BFact("STONE", "Power"), BFact("STONE", "Power"), BFact("STONE", "Power"), BFact("DEF", "Skill", "Basic"),
            BFact("BODYSLAM", "Attack"), BFact("SETUP", "Attack"), BFact("PERF", "Attack"), BFact("POMMEL", "Attack", draw: true)];
        CardReasons barrOffer = Offer("CARD.BARRICADE", "Power", slamDeck), hell3 = Offer("CARD.HELLRAISER", "Power", slamDeck),
            hell4 = Offer("CARD.HELLRAISER", "Power", [.. slamDeck, BFact("STRIKE", "Attack")]),
            pyre2 = Offer("CARD.PYRE", "Skill", slamDeck),
            pyre3 = Offer("CARD.PYRE", "Skill", [.. slamDeck, BFact("DRAW2", "Skill", draw: true), BFact("DRAW3", "Skill", draw: true)]);
        Check("block scaling: Barricade stays green and lists the real makers (Stone Armor x3) and Body Slam, not the Defend",
            barrOffer is { State: PickState.PaysOff, Green: true } &&
            barrOffer.With.SequenceEqual(["STONE x3", "BODYSLAM"]) && !barrOffer.With.Contains("DEF"));
        Check("hellraiser: under 4 non-Basic Strikes it has a line and no mark; with 4 it keeps its green",
            hell3 is { State: PickState.FewCostly, Green: false, Detail: var detail4 } && detail4 == PickReasons.FewStrikesLine &&
            PickReasons.StrikeWords("CARD.HELLRAISER", 3) == PickReasons.FewStrikesLine && PickReasons.StrikeWords("CARD.HELLRAISER", 4) == null &&
            PickReasons.StrikeWords("CARD.PYRE", 0) == null && hell4.State == PickState.PaysOff);
        CardReasons rage = Offer("CARD.RAGE", "Skill", slamDeck);
        CardFacts Cheap(string id, int cost, bool x = false, string rarity = "Common") => new(new SynergyItem(id, id), id, "Attack", rarity, x, cost,
            -1, false, false, false, new HashSet<string>(), new Dictionary<string, int>());
        Check("rage: under 8 non-Basic Attacks costing 1 or less it has a line and no mark; X counts as 0, Basic and costly ones do not",
            rage is { State: PickState.FewCostly, Green: false, Detail: var detail5 } && detail5 == PickReasons.FewCheapAttacksLine &&
            PickReasons.RageWords("CARD.RAGE", 7) == PickReasons.FewCheapAttacksLine && PickReasons.RageWords("CARD.RAGE", 8) == null &&
            Offer("CARD.RAGE", "Skill", [Cheap("A", 1), Cheap("B", 0), Cheap("C", 1), Cheap("D", 0, true), Cheap("E", 1), Cheap("F", 2),
                Cheap("G", 1, rarity: "Basic")]).Detail == PickReasons.FewCheapAttacksLine &&
            Offer("CARD.RAGE", "Skill", [Cheap("A", 1), Cheap("B", 0), Cheap("C", 1), Cheap("D", 0, true), Cheap("E", 1), Cheap("F", 1), Cheap("H", 0), Cheap("I", 1)]).Detail
                != PickReasons.FewCheapAttacksLine);
        Check("expect a fight: under 8 non-Basic 1-cost Attacks it has a line and no mark; 0-cost and X do not count, spare energy lets costlier ones in",
            PickReasons.ExpectWords("CARD.EXPECT_A_FIGHT", 7) == PickReasons.FewCheapForCostLine && PickReasons.ExpectWords("CARD.EXPECT_A_FIGHT", 8) == null &&
            PickReasons.ExpectWords("CARD.RAGE", 0) == null &&
            Offer("CARD.EXPECT_A_FIGHT", "Skill", [Cheap("A", 1), Cheap("B", 0), Cheap("F", 2)]) is { State: PickState.FewCostly, Green: false, Detail: var detail6 } && detail6 == PickReasons.FewCheapForCostLine &&
            PickReasons.ExpectSpare(3) == 0 && PickReasons.ExpectSpare(3.9) == 0 && PickReasons.ExpectSpare(4.2) == 1 &&
            Offer("CARD.EXPECT_A_FIGHT", "Skill", [Cheap("A", 1), Cheap("B", 0), Cheap("C", 1), Cheap("D", 0, true), Cheap("E", 1), Cheap("F", 1), Cheap("H", 0), Cheap("I", 1)]).Detail
                == PickReasons.FewCheapForCostLine &&
            Offer("CARD.EXPECT_A_FIGHT", "Skill", [Cheap("A", 1), Cheap("B", 1), Cheap("C", 1), Cheap("D", 1), Cheap("E", 1), Cheap("F", 1), Cheap("H", 1), Cheap("I", 1)]).Detail
                != PickReasons.FewCheapForCostLine);
        CardReasons thrashEats = Offer("CARD.THRASH", "Attack", BFact("BODYSLAM", "Attack"), BFact("PERF", "Attack"), BFact("STONE", "Power")),
            thrashSafe = Offer("CARD.THRASH", "Attack", BFact("STONE", "Power"), BFact("POMMEL", "Attack"));
        Check("thrash: scaling Attacks in the deck give a 'can eat' line and no mark, over any pairing; with none the logic is unchanged",
            thrashEats is { State: PickState.FewCostly, Green: false, Detail: "can eat BODYSLAM" } && thrashEats.With.Count == 0 &&
            PickReasons.ThrashWords("CARD.THRASH", ["A", "B"]) == "can eat A, B" && PickReasons.ThrashWords("CARD.THRASH", []) == null &&
            PickReasons.ThrashWords("CARD.RAGE", ["A"]) == null && thrashSafe.State != PickState.FewCostly);
        CardReasons ruptureHeld(int n) => Offer("CARD.RUPTURE", "Power", Enumerable.Range(0, n).Select(_ => BFact("CARD.RUPTURE", "Power")).ToArray());
        Check("rupture: with 1 held it is yellow 'you already have one for scaling', with 2 or more no mark, with none the logic is unchanged",
            ruptureHeld(1) is { State: PickState.AlwaysGood, Green: false, Detail: var detail7 } && detail7 == PickReasons.HaveOneLine &&
            ruptureHeld(2) is { State: PickState.FewCostly, Green: false, Detail: var detail8 } && detail8 == PickReasons.HaveCapLine &&
            ruptureHeld(3).Detail == PickReasons.HaveCapLine && ruptureHeld(0).Detail != PickReasons.HaveOneLine &&
            PickReasons.CopyCap("A", "CARD.PYRE", 2) == null);
        Check("pyre: under 3 draw cards it is yellow with a line, with 3 it is not capped; others are left alone",
            pyre2 is { State: PickState.AlwaysGood, Green: false, Detail: var detail9 } && detail9 == PickReasons.LittleDrawLine &&
            pyre3.State != PickState.AlwaysGood && PickReasons.DrawWords("CARD.PYRE", 2) == PickReasons.LittleDrawLine &&
            PickReasons.DrawWords("CARD.PYRE", 3) == null && PickReasons.DrawWords("CARD.INVOKE", 0) == null);
        Check("iron wave: no mark with a line from act 2, left alone in act 1; inflame: yellow with Rupture held, left alone without",
            PickReasons.WeakLate("A", PickReasons.IronWave, 2) is { State: PickState.FewCostly, Green: false, Detail: var detail10 } && detail10 == PickReasons.WeakLateLine &&
            PickReasons.WeakLate("A", PickReasons.IronWave, 1) == null && PickReasons.WeakLate("A", "CARD.PYRE", 3) == null &&
            PickReasons.AlreadyScales("A", PickReasons.Inflame, true) is { State: PickState.AlwaysGood, Green: false, Detail: var detail11 } && detail11 == PickReasons.AlreadyScalesLine &&
            PickReasons.AlreadyScales("A", PickReasons.Inflame, false) == null && PickReasons.AlreadyScales("A", "CARD.PYRE", true) == null);

        // Pillage: draft line:
        // capped at yellow over any green, pairing names dropped. The Gambit and Panic Button are never suggested:
        // no mark and no line, here with a pairing in the deck and with a deck short on Block cards.
        CardReasons gambit = Offer("CARD.THE_GAMBIT", "Skill", BFact("STONE", "Power"), BFact("BODYSLAM", "Attack")),
            pillage = CardJudge.Judge(new RunFacts("IRONCLAD", 3, 2, 25, 1, [BFact("POMMEL", "Attack", draw: true)], [], bTable, null, null, null),
                [BFact("CARD.PILLAGE", "Attack", "Rare")])[0];
        CardFacts panicFact = new(new SynergyItem("CARD.PANIC_BUTTON", "CARD.PANIC_BUTTON"), "CARD.PANIC_BUTTON", "Skill", "Uncommon", false, 0, -1,
            true, true, false, new HashSet<string> { "Exhaust" }, new Dictionary<string, int> { ["Block"] = 30, ["Turns"] = 2 }),
            plainBlock = panicFact with { Item = new SynergyItem("SHRUG", "SHRUG"), Name = "SHRUG", Keywords = new HashSet<string>() };
        List<CardReasons> shortOnBlock = CardJudge.Judge(new RunFacts("IRONCLAD", 3, 1, 3, 8, [BFact("POMMEL", "Attack")], [], bTable, null, null, null),
            [panicFact, plainBlock]);
        Check("situational: Pillage is yellow with its line, never green, with no pairing names",
            pillage is { State: PickState.AlwaysGood, Green: false, Detail: "situational, stops drawing at the first non-Attack" } &&
            pillage.With.Count == 0);
        Check("never suggested: The Gambit and Panic Button get no mark and no line, while another Block card is still green",
            gambit is { State: PickState.Plain, Green: false, Detail: null, With.Count: 0, Solves.Count: 0 } &&
            shortOnBlock[0] is { State: PickState.Plain, Green: false, Detail: null } && shortOnBlock[1].Green &&
            PickReasons.NeverSuggested.SetEquals(["CARD.THE_GAMBIT", "CARD.PANIC_BUTTON", "CARD.GRAND_FINALE"]));

        // Solved deck, draft rule: Block and damage solved, only energy and
        // draw cards are green, the rest get no mark; Pillage stays yellow; an unsolved deck is judged as before.
        SolveLists solvedLists = SolveLists.Parse(Encoding.UTF8.GetBytes("""
            {"v":2,"damage":["RUP"],"block":["B1","B2","B3","B4","B5","B6"],"energy":[],"draw":["DRAWPOWER"],"stars":[],"multi":["M1","M2"],
             "attack":["A1","A2","A3"],"singleStack":[],"relics":{"damage":[],"block":[],"energy":[],"draw":[]},"strong":[],"costly":[]}
            """))!;
        CardFacts Solid(string id, string type = "Attack", bool block = false) => new(new SynergyItem(id, id), id, type, "Rare", false, 1, -1,
            block, false, false, new HashSet<string>(), new Dictionary<string, int>());
        List<CardFacts> solvedDeck = new[] { "RUP", "M1", "M2", "A1", "A2", "A3", "CARD.BARRICADE" }.Select(i => Solid(i, i is "RUP" or "CARD.BARRICADE" ? "Power" : "Attack")).ToList();
        solvedDeck.AddRange(new[] { "B1", "B2", "B3", "B4", "B5", "B6" }.Select(i => Solid(i, "Skill", true)));
        List<CardReasons> Solving(List<CardFacts> deck, params CardFacts[] offers) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 2, 27, 1, deck, [], bTable, solvedLists, null, null), offers);
        CardFacts drawCard = new(new SynergyItem("DRAWC", "DRAWC"), "DRAWC", "Skill", "Common", false, 1, -1, false, false, false,
            new HashSet<string>(), new Dictionary<string, int> { ["Cards"] = 2 }),
            energyCard = new(new SynergyItem("ENERGYC", "ENERGYC"), "ENERGYC", "Skill", "Common", false, 1, -1, false, false, false,
            new HashSet<string>(), new Dictionary<string, int> { ["Energy"] = 1 });
        List<CardReasons> solvedOut = Solving(solvedDeck, drawCard, energyCard, BFact("STONE", "Power"), BFact("CARD.PILLAGE", "Attack", "Rare"));
        Check("solved deck: Barricade, Rupture-style damage and Block cards give the solved state",
            CardJudge.Solved(new RunFacts("IRONCLAD", 3, 2, 27, 1, solvedDeck, [], bTable, solvedLists, null, null)) is { Block: true, Damage: true } &&
            CardJudge.Solved(new RunFacts("IRONCLAD", 3, 2, 27, 1, solvedDeck.Where(c => c.Id != "CARD.BARRICADE").ToList(), [], bTable,
                solvedLists, null, null)) is { Block: false });
        Check("solved deck: a draw card is green with the draw line, an energy card with the energy line",
            solvedOut[0] is { State: PickState.Strong, Green: true, Detail: var detail12 } && detail12 == PickReasons.SolvedDrawLine &&
            solvedOut[1] is { State: PickState.Strong, Green: true, Detail: var detail13 } && detail13 == PickReasons.SolvedEnergyLine);
        Check("solved deck: Stone Armor style Plating cards get no mark, Pillage keeps its yellow cap",
            solvedOut[2] is { State: PickState.FewCostly, Green: false, Detail: var detail14 } && detail14 == PickReasons.SolvedOnlyLine &&
            solvedOut[3] is { State: PickState.AlwaysGood, Green: false } &&
            PickReasons.SkipIsGood(2, Solving(solvedDeck, BFact("STONE", "Power"))));
        List<CardReasons> unsolved = Solving(solvedDeck.Where(c => c.Id != "CARD.BARRICADE").ToList(), drawCard, BFact("STONE", "Power"));
        Check("solved deck: without Barricade or two Block Powers the deck is judged as before",
            unsolved[0].Detail != PickReasons.SolvedDrawLine && unsolved[1].Detail != PickReasons.SolvedOnlyLine);

        // Fetch targets need real scaling: green only when a target has a Power that gives what it needs (or Barricade),
        // else yellow with its own line. Plain Block cards and Strikes are no buildup.
        JsonObject buildTable = JsonNode.Parse("""
            {"basic":[],"synergy":{"cards":{"BODYSLAM":[[],["block"]],"PERFSTRIKE":[[],["strike"]],"BLK":[["block"],[]],
              "STK":[["strike"],[]],"BLK2":[["block"],[]],"STK2":[["strike"],[]],"BLK3":[["block"],[]],"STK3":[["strike"],[]],"BASICDEF":[["block"],[]],"BASICSTK":[["strike"],[]],"NOPE":[[],[]],
              "CARD.BARRICADE":[[],["block"]],"MANTLE":[["block"],[]],"STKPOWER":[["strike"],[]]},"relics":{}}}
            """)!.AsObject();
        CardFacts Built(string id, string rarity = "Common", string type = "Attack") => new(new SynergyItem(id, id), id, type, rarity,
            false, 1, -1, false, false, false, new HashSet<string>(), new Dictionary<string, int>());
        string[] basics = ["BASICDEF", "BASICDEF", "BASICDEF", "BASICDEF", "BASICSTK", "BASICSTK", "BASICSTK", "BASICSTK"];
        CardReasons Headbutt2(params string[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 1, 18, 0,
                deck.Select(d => Built(d, d.StartsWith("BASIC") ? "Basic" : "Common", d is "MANTLE" or "CARD.BARRICADE" or "STKPOWER" ? "Power" : "Attack")).ToList(),
                [], buildTable, fetchLists, null, null),
            [Built("CARD.GRAVEBLAST")])[0];
        CardReasons little = Headbutt2([.. basics, "BODYSLAM", "PERFSTRIKE", "BLK", "BLK2", "BLK3", "STK", "STK2", "STK3"]);
        CardReasons barricade = Headbutt2([.. basics, "BODYSLAM", "PERFSTRIKE", "BLK", "CARD.BARRICADE", "STK"]);
        CardReasons mantle = Headbutt2([.. basics, "BODYSLAM", "PERFSTRIKE", "BLK", "MANTLE", "STK"]);
        CardReasons strikePower = Headbutt2([.. basics, "PERFSTRIKE", "STKPOWER"]);
        CardReasons thirdCopy = CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 1, 18, 0, new[] { "BODYSLAM", "PERFSTRIKE", "BLK", "STK", "CARD.GRAVEBLAST", "CARD.GRAVEBLAST" }
                .Select(d => Built(d)).ToList(), [], buildTable, fetchLists, null, null), [Built("CARD.GRAVEBLAST")])[0];
        CardReasons noTargets = Headbutt2([.. basics, "BLK", "NOPE"]);
        Check("fetch buildup: only plain Block and Strike cards behind the targets is no buildup, so Headbutt is yellow with the draft line",
            little is { State: PickState.AlwaysGood, Green: false } &&
            Words(little) == "[gold]CARD.GRAVEBLAST[/gold]: brings back BODYSLAM, PERFSTRIKE, but your deck has little buildup for them" &&
            PickReasons.FetchLittleLine == "brings back {0}, but your deck has little buildup for them");
        Check("fetch buildup: Body Slam with Barricade or a block-scaling Power is green, naming only the built target; a Power giving Strikes is real scaling too",
            barricade is { State: PickState.Strong, Green: true } && Words(barricade) == "[gold]CARD.GRAVEBLAST[/gold]: brings back BODYSLAM" &&
            mantle is { State: PickState.Strong, Green: true } && Words(mantle) == "[gold]CARD.GRAVEBLAST[/gold]: brings back BODYSLAM" &&
            strikePower is { State: PickState.Strong, Green: true } && PickReasons.FetchTargets == 1);
        Check("fetch buildup: a third copy stays unmarked, and no payoff targets leave it unchanged",
            thirdCopy.State == PickState.Plain && !noTargets.Green && noTargets.State != PickState.AlwaysGood &&
            PickReasons.FetchLittleWords(true, [], []) == null && PickReasons.FetchLittleWords(false, ["A"], []) == null &&
            PickReasons.FetchLittleWords(true, ["A", "B"], ["A"]) == null && PickReasons.FetchLittleWords(true, ["A"], []) != null);

        // Stampede wants costly Attacks: too few gives a line and no mark in place of "too late".
        CardFacts Costed(string id, string type, int cost, bool x = false) => new(new SynergyItem(id, id), id, type, "Common",
            x, cost, -1, false, false, false, new HashSet<string>(), new Dictionary<string, int>());
        CardReasons Stampede(params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 2, 18, 0, deck.ToList(), [], null, null, null, null),
            [Costed("CARD.STAMPEDE", "Power", 2)])[0];
        CardReasons stampedeTwo = Stampede(Costed("A", "Attack", 2), Costed("B", "Attack", 3), Costed("CARD.WHIRLWIND", "Attack", 0, true), Costed("C", "Attack", 1));
        CardReasons stampedeThree = Stampede(Costed("A", "Attack", 2), Costed("B", "Attack", 3), Costed("D", "Attack", 2));
        Check("stampede: 2 costly Attacks plus an X-cost one gives no mark with the draft line, not green or yellow",
            stampedeTwo is { State: PickState.FewCostly, Green: false, Detail: var detail15 } && detail15 == PickReasons.FewCostlyLine &&
            PickReasons.FewCostlyLine == "not enough costly attacks to warrant it" && PickReasons.StampedeCostlyAttacks == 3 &&
            Words(stampedeTwo) == "[gold]CARD.STAMPEDE[/gold]: not enough costly attacks to warrant it" &&
            PickReasons.Judge("CARD.STAMPEDE", [], [], false, false, true, false, 3, fewCostly: PickReasons.FewCostlyLine).State == PickState.FewCostly &&
            PickReasons.Judge("CARD.STAMPEDE", [], [], false, false, true, false, 3, fewCostly: "x", manyCopies: true).State == PickState.Plain);
        Check("stampede: with 3 costly Attacks, and for other cards, nothing changes",
            stampedeThree.State != PickState.FewCostly && PickReasons.CostlyWords("CARD.STAMPEDE", 3) == null &&
            PickReasons.CostlyWords("CARD.STAMPEDE", 2) != null && PickReasons.CostlyWords("CARD.HEADBUTT", 0) == null);

        // Danse Macabre wants 3 cards of any type costing 2 or more: too few gives a line and no mark.
        CardReasons Danse(params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 1, 5, 0, deck.ToList(), [], null, null, null, null),
            [Costed("CARD.DANSE_MACABRE", "Power", 1)])[0];
        CardReasons danse0 = Danse(Costed("A", "Attack", 1), Costed("B", "Skill", 0), Costed("X", "Attack", 0, true));
        CardReasons danse1 = Danse(Costed("A", "Skill", 2));
        CardReasons danse2 = Danse(Costed("A", "Skill", 2), Costed("B", "Power", 3), Costed("X", "Attack", 0, true), Costed("C", "Attack", 1));
        CardReasons danse3 = Danse(Costed("A", "Skill", 2), Costed("B", "Power", 3), Costed("C", "Attack", 2), Costed("X", "Skill", 0, true));
        Check("danse macabre: 0 costly cards (X-cost not counted) is no mark with 'no cards in your deck cost 2 or more'",
            danse0 is { State: PickState.FewCostly, Green: false, Detail: "no cards in your deck cost 2 or more" } &&
            Words(danse0) == "[gold]CARD.DANSE_MACABRE[/gold]: no cards in your deck cost 2 or more");
        Check("danse macabre: 1 and 2 costly cards (Skills and Powers count) give the 'only ...' lines, no mark",
            danse1 is { State: PickState.FewCostly, Green: false, Detail: "only 1 card in your deck costs 2 or more" } &&
            danse2 is { State: PickState.FewCostly, Green: false, Detail: "only 2 cards in your deck cost 2 or more" });
        Check("danse macabre: 3 costly cards is judged as before, and other cards are not touched",
            danse3.State != PickState.FewCostly && danse3.Detail == null && PickReasons.CostlyCardNeeds["CARD.DANSE_MACABRE"] == 3 &&
            PickReasons.CostlyCardCost == 2 && PickReasons.CostlyCardWords("CARD.HEADBUTT", 0) == null &&
            PickReasons.CostlyCardWords("CARD.DANSE_MACABRE", 3) == null &&
            CardJudge.CostlyCards([Costed("A", "Skill", 2), Costed("B", "Attack", 1), Costed("C", "Power", 0, true)]) == 1);
        Check("danse macabre: the too-few line wins over a green need, and a third copy still says nothing",
            PickReasons.Judge("CARD.DANSE_MACABRE", ["P"], ["damage"], false, true, false, true, 1, fewCostlyCards: "x").State == PickState.FewCostly &&
            PickReasons.Judge("CARD.DANSE_MACABRE", ["P"], [], false, true, false, true, 1, fewCostlyCards: "x", manyCopies: true).State != PickState.FewCostly);

        // Pact's End, Stoke and Tear Asunder.
        JsonObject pathTable = JsonNode.Parse("""
            {"basic":[],"synergy":{"cards":{"CARD.PACTS_END":[["attacks"],["exhaust"]],"EXH1":[["exhaust"],[]],"EXH2":[["Skill Exhaust"],[]],
              "EXH3":[["exhaust skills"],[]],"GRIT":[["exhaust skills"],[]],"GRIT2":[["exhaust attacks"],[]],"RUPTURE":[["power:Strength"],[]],"CARD.TEAR_ASUNDER":[["attacks"],["HP loss","power:Strength"]],
              "CARD.STOKE":[[],[]],"PLAIN":[[],[]]},"relics":{}}}
            """)!.AsObject();
        CardFacts Pf(string id, string type, string rarity = "Common", string? keyword = null, Dictionary<string, int>? vars = null) =>
            new(new SynergyItem(id, id), id, type, rarity, false, 1, -1, false, false, false,
                keyword == null ? new HashSet<string>() : new HashSet<string> { keyword }, vars ?? []);
        CardReasons Path(string offer, string type, Dictionary<string, int>? vars, params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 2, 18, 0, deck.ToList(), [], pathTable, null, null, null), [Pf(offer, type, "Rare", null, vars)])[0];
        CardReasons pactsFew = Path("CARD.PACTS_END", "Attack", null, Pf("EXH1", "Skill"), Pf("EXH2", "Skill"), Pf("PLAIN", "Skill"), Pf("B", "Skill", "Basic", "Exhaust")),
            pactsKeyword = Path("CARD.PACTS_END", "Attack", null, Pf("EXH1", "Skill"), Pf("EXH2", "Skill"), Pf("EXH3", "Skill"), Pf("K", "Skill", "Common", "Exhaust")),
            pactsEnough = Path("CARD.PACTS_END", "Attack", null, Pf("EXH1", "Skill"), Pf("EXH2", "Skill"), Pf("EXH3", "Skill"), Pf("EXH1", "Skill"));
        Check("pactsend: 2 non-Basic exhausters (a Basic Exhaust card and a plain one do not count) gives no mark and the draft line",
            pactsFew is { State: PickState.FewCostly, Green: false, Detail: var detail16 } && detail16 == PickReasons.FewExhaustLine &&
            PickReasons.FewExhaustLine == "not enough exhaust in your deck to turn it on" &&
            PickReasons.ExhaustSources == 3 && PickReasons.ExhaustOthers == 2 &&
            Words(pactsFew) == "[gold]CARD.PACTS_END[/gold]: not enough exhaust in your deck to turn it on");
        Check("pactsend: 3 exhausters (the Exhaust keyword counts, so does a repeat copy) leave it as it was; other cards are untouched",
            pactsKeyword.State != PickState.FewCostly && pactsEnough.State != PickState.FewCostly &&
            PickReasons.ExhaustWords(PickReasons.PactsEnd, 3, 0) == null && PickReasons.ExhaustWords(PickReasons.PactsEnd, 2, 0) != null &&
            PickReasons.ExhaustWords(PickReasons.PactsEnd, 2, 2) == null && PickReasons.ExhaustWords(PickReasons.PactsEnd, 2, 1) != null &&
            PickReasons.ExhaustWords("CARD.HEADBUTT", 0, 0) == null);
        // Feel No Pain and Dark Embrace need the same exhaust: 3 sources green, 2 cards that exhaust others green, the real deck's 2 no mark.
        CardReasons Fnp(string offer, params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 2, 18, 0, deck.ToList(), [], pathTable, null, null, null), [Pf(offer, "Power", "Rare")])[0];
        CardReasons fnp3 = Fnp("CARD.FEEL_NO_PAIN", Pf("EXH1", "Skill"), Pf("EXH2", "Skill"), Pf("EXH3", "Skill")),
            fnpOthers = Fnp("CARD.FEEL_NO_PAIN", Pf("GRIT", "Skill"), Pf("GRIT2", "Skill")),
            fnp2 = Fnp("CARD.FEEL_NO_PAIN", Pf("EXH1", "Skill"), Pf("GRIT", "Skill")),
            embrace2 = Fnp("CARD.DARK_EMBRACE", Pf("EXH1", "Skill"), Pf("GRIT", "Skill"));
        Check("exhaust payoffs: Feel No Pain and Dark Embrace are unmarked below 3 sources or 2 exhaust-others cards, not above",
            fnp2 is { State: PickState.FewCostly, Green: false, Detail: var detail17 } && detail17 == PickReasons.FewExhaustLine &&
            embrace2.State == PickState.FewCostly && fnp3.State != PickState.FewCostly && fnpOthers.State != PickState.FewCostly);
        // A card that feeds payoffs in the deck stays green however few cards feed it: the payoffs win over "only 1 card feeds it".
        JsonObject feedTable = JsonNode.Parse("""
            {"basic":[],"synergy":{"cards":{"CARD.INFERNO":[["HP loss"],["HP loss"]],"BREAK":[["HP loss"],[]],
              "RUPT":[[],["HP loss"]],"TEAR":[[],["HP loss"]],"BASICSELF":[[],["HP loss"]],"PLAIN":[[],[]]},"relics":{}}}
            """)!.AsObject();
        // Padded to 20 or more cards: a Power payoff needs max(1, deck / 10) makers (batch rule 2), so in a small deck one maker is enough.
        CardReasons Feed(params CardFacts[] deck) => CardJudge.Judge(
            new RunFacts("IRONCLAD", 3, 2, 20, 0, [.. deck, .. Enumerable.Repeat(Pf("PLAIN", "Skill"), 17)], [], feedTable, null, null, null), [Pf("CARD.INFERNO", "Power", "Rare")])[0];
        CardReasons infernoFeeds = Feed(Pf("BREAK", "Skill"), Pf("RUPT", "Power"), Pf("TEAR", "Attack"), Pf("PLAIN", "Skill")),
            infernoBasicOnly = Feed(Pf("BREAK", "Skill"), Pf("BASICSELF", "Skill", "Basic"), Pf("PLAIN", "Skill"));
        Check("feeds payoffs: Inferno with a feeder and two payoffs in the deck is green, not 'only 1 card feeds it'; a Basic payoff does not count",
            infernoFeeds.Green && infernoFeeds.State != PickState.BarelyFed && infernoBasicOnly.State == PickState.BarelyFed);
        CardReasons stoke0 = Path("CARD.STOKE", "Skill", null, Pf("PLAIN", "Skill")),
            stokeGreen = Path("CARD.STOKE", "Skill", null, Pf("PLAIN", "Skill"), Pf("RUPTURE", "Power")),
            stoke1 = Path("CARD.STOKE", "Skill", null, Pf("CARD.STOKE", "Skill")),
            stoke2 = Path("CARD.STOKE", "Skill", null, Pf("CARD.STOKE", "Skill"), Pf("CARD.STOKE", "Skill")),
            stoke3 = Path("CARD.STOKE", "Skill", null, Pf("CARD.STOKE", "Skill"), Pf("CARD.STOKE", "Skill"), Pf("CARD.STOKE", "Skill"));
        Check("stoke: the first copy is yellow with its own line; a held copy is as before; a third gets no mark",
            stoke0 is { State: PickState.AlwaysGood, Green: false, Detail: "swaps junk for random cards, good or bad" } &&
            Words(stoke0) == "[gold]CARD.STOKE[/gold]: swaps junk for random cards, good or bad" &&
            stoke1.State != PickState.AlwaysGood && stoke2.State != PickState.AlwaysGood && stoke3.State == PickState.Plain);
        Check("stoke: a green it earns otherwise stays green",
            PickReasons.Judge("CARD.STOKE", [], ["multi"], false, true, false, true, 1, firstCopyLine: "l").State == PickState.Need &&
            PickReasons.Judge("CARD.STOKE", [], [], false, true, false, true, 1, firstCopyLine: "l").State == PickState.AlwaysGood);
        Dictionary<string, int> tearVars = new() { ["Damage"] = 5, ["Repeat"] = 1, ["CalculatedHits"] = 1, ["CalculationBase"] = 0, ["CalculationExtra"] = 1 };
        CardReasons tear1 = Path("CARD.TEAR_ASUNDER", "Attack", tearVars, Pf("RUPTURE", "Power")),
            tear2 = Path("CARD.TEAR_ASUNDER", "Attack", tearVars, Pf("RUPTURE", "Power"), Pf("CARD.TEAR_ASUNDER", "Attack", "Rare", null, tearVars)),
            tearNone = Path("CARD.TEAR_ASUNDER", "Attack", tearVars, Pf("PLAIN", "Skill")),
            otherCalc = Path("CARD.TEAR_ASUNDER", "Attack", new Dictionary<string, int> { ["CalculatedHits"] = 1 }, Pf("RUPTURE", "Power"));
        Check("tear asunder: its CalculatedHits plus Repeat vars make it multi-hit: green with Rupture (act 2: a Strength payoff keeps its pairing green), a second copy from act 2 earns the same green (batch 6), nothing without a Strength maker",
            tear1 is { State: PickState.PaysOff, Green: true } && tear2 is { State: PickState.PaysOff, Green: true } && !tearNone.Green &&
            PickReasons.GrowsPerHpLoss(true, true, true) && !PickReasons.GrowsPerHpLoss(true, true, false) &&
            !PickReasons.GrowsPerHpLoss(false, true, true) && PickReasons.MultiHit(true, false, 0, true) && !PickReasons.MultiHit(true, false, 0));
        Check("tear asunder: CalculatedHits alone (Barrage's kind) is not covered by this rule", !PickReasons.MultiHit(true, false, 0, PickReasons.GrowsPerHpLoss(true, true, false)));

        CardReasons Kind(string n, PickState st) => new(n, st == PickState.PaysOff ? ["X"] : [], st == PickState.Need ? ["block"] : [], st, "d");
        string Kinds(params PickState[] states) => string.Join(",", PickReasons.OneKind(states.Select((st, i) => Kind("C" + i, st)).ToList()).Select(c => c.State));
        Check("one kind: with a green card on offer the yellow ones lose their mark, red and the unmarked lines stay",
            Kinds(PickState.Need, PickState.BarelyFed, PickState.TooLate) == "Need,Plain,TooLate" &&
            Kinds(PickState.PaysOff, PickState.AlwaysGood, PickState.EnoughBlock) == "PaysOff,Plain,EnoughBlock" &&
            Kinds(PickState.Strong, PickState.SecondCopy, PickState.FewCostly) == "Strong,Plain,FewCostly");
        Check("one kind: only the strongest kind of green stays (fed by the deck's count, then a need, then a link); ties stay",
            Kinds(PickState.Strong, PickState.Need, PickState.PaysOff) == "Strong,Plain,Plain" &&
            Kinds(PickState.PaysOff, PickState.Need, PickState.Need) == "Plain,Need,Need" &&
            Kinds(PickState.ThinStrong, PickState.Strong, PickState.Need) == "ThinStrong,Strong,Plain" &&
            Kinds(PickState.PaysOff, PickState.PaysOff, PickState.Plain) == "PaysOff,PaysOff,Plain");
        Check("one kind: with nothing green, yellow marks stay as they are and a dropped card has no line",
            Kinds(PickState.BarelyFed, PickState.AlwaysGood, PickState.TooLate) == "BarelyFed,AlwaysGood,TooLate" &&
            PickReasons.Words(PickReasons.OneKind([Kind("A", PickState.Need), Kind("B", PickState.BarelyFed), Kind("C", PickState.PaysOff)])) ==
            PickReasons.Words([Kind("A", PickState.Need)]));
        // Rule batch item 1: an all-enemy need beats "only 1 card uses it", and the shared-Arrow yellow.
        Check("batch 1: an all-enemy need with exactly 1 user stays a need; a Block need or a pairing alone is still barely used",
            PickReasons.Judge("Wah Sweep", ["Wah"], [SolveLists.Multi], false, true, false, true, 2, users: 1).State == PickState.Need &&
            PickReasons.Judge("Calcify", ["Unleash"], ["block"], false, true, false, true, 2, users: 1).State == PickState.BarelyUsed &&
            PickReasons.Judge("Calcify", ["Unleash"], [], false, true, false, true, 2, users: 1).State == PickState.BarelyUsed &&
            PickReasons.Judge("Wah Sweep", ["Wah"], [SolveLists.Multi, "block"], false, true, false, true, 2, users: 1).State == PickState.Need);
        // Shining Strike on a deck short on Star makers, with Falling Star its one Star spender.
        Check("stars need: an open Stars need with exactly 1 user stays a need (strong pick for Stars), not barely used",
            PickReasons.Judge("Shining Strike", [], [SolveLists.Stars], false, true, false, true, 1, users: 1).State == PickState.Need &&
            PickReasons.Judge("Shining Strike", ["Falling Star"], [SolveLists.Stars], false, true, false, true, 1, users: 1).State == PickState.Need &&
            PickReasons.Judge("Shining Strike", ["Falling Star"], [], false, true, false, true, 1, users: 1).State == PickState.BarelyUsed);
        Check("batch 1: the shared-Arrow yellow does not replace an all-enemy need green, but still replaces other greens",
            PickReasons.Judge("Rain Shot", ["Quick Shot"], [SolveLists.Multi], false, true, false, true, 2, arrowShare: "shares").State == PickState.Need &&
            PickReasons.Judge("Quick Shot", ["Archery"], ["block"], false, true, false, true, 2, arrowShare: "shares").State == PickState.BarelyFed &&
            PickReasons.Judge("Quick Shot", ["Archery"], [], false, true, false, true, 2, arrowShare: "shares").State == PickState.BarelyFed);
        CardReasons rainNeed = ArrowOffer(threeShots, "CARD.RAIN_SHOT", 2);
        Check("batch 1: Rain Shot with 3 shots held, no Dislodge card and no all-enemy card shows the need green, not the shared-Arrow line",
            rainNeed is { State: PickState.Need, Green: true } && rainNeed.Solves.Contains(SolveLists.Multi) &&
            ArrowOffer(threeShots, "CARD.TRICK_SHOT", 2).State != PickState.Need);
        // Rule batch item 2: feeders scale with deck size. Sly: ceil(deck / 10), at least SlyLeanSources;
        // a Power payoff: max(1, floor(deck / 10)) makers; a card that is not a Power keeps FedSources.
        Check("batch 2: Sly sources needed is max(2, ceil(deck / 10)); the line says the count",
            PickReasons.SlyDeckPerSource == 10 && PickReasons.SlySourcesNeeded(10) == 2 && PickReasons.SlySourcesNeeded(20) == 2 &&
            PickReasons.SlySourcesNeeded(21) == 3 && PickReasons.SlySourcesNeeded(30) == 3 && PickReasons.SlySourcesNeeded(31) == 4 &&
            PickReasons.SlyLeanWords(2, 20) == null && PickReasons.SlyLeanWords(2, 21) == "only 2 cards in your deck discard" &&
            PickReasons.SlyLeanWords(1, 5) == PickReasons.DiscardOne && PickReasons.SlyLeanWords(0, 40) == null &&
            PickReasons.SlyLeanWords(3, 30) == null && PickReasons.SlyLeanWords(3, 31) != null);
        string[] slyFill(int n) => ["CARD.SURVIVOR", "CARD.PREPARED", .. Enumerable.Repeat("CARD.BLUR", n - 2)];
        CardReasons sly20 = SlyOffer("SILENT", slyFill(20), "CARD.UNTOUCHABLE"), sly21 = SlyOffer("SILENT", slyFill(21), "CARD.UNTOUCHABLE");
        Check("batch 2: Sly Untouchable with 2 discard sources is not lean at 20 cards and lean (2 bars, 'only 2' line) at 21",
            sly20.Lean == false && sly21 is { Lean: true, State: PickState.BarelyFed } && sly21.Detail == "only 2 cards in your deck discard");
        CardReasons Feed1(bool power, int deck, int fedCount = 1) => PickReasons.Judge("Violent Chord", ["Wah"], [], false, true, false, true, 2,
            fed: fedCount, feederCards: fedCount, deckSize: deck, power: power);
        Check("batch 2: a Power with 1 maker is fine in a deck of 19 and barely fed at 20; a non-Power with 1 maker is barely fed at any size",
            PickReasons.PowerDeckPerSource == 10 && PickReasons.PowerFeedersNeeded(19) == 1 && PickReasons.PowerFeedersNeeded(20) == 2 &&
            Feed1(true, 19) is { State: PickState.PaysOff, Green: true } && Feed1(true, 20).State == PickState.BarelyFed &&
            Feed1(false, 12).State == PickState.BarelyFed && Feed1(false, 19).State == PickState.BarelyFed);
        Check("batch 2: a Power with 2 makers passes up to 29 cards; at 30 it needs 3, and says 'only 2 of your 30 cards feed it'",
            Feed1(true, 29, 2).Green && Feed1(true, 30, 2) is { State: PickState.BarelyFed, Detail: "only 2 of your 30 cards feed it" } &&
            Feed1(true, 30, 3).Green && Feed1(true, 30, 1).Detail == null);
        // Rule batch item 3: an X-cost card that scales with a stat is judged by the stat's makers as well as energy.
        JsonObject xTable = JsonNode.Parse("""
            {"basic":[],
             "synergy":{"cards":{"CARD.WHIRLWIND":[["attacks"],["power:Strength","power:Vigor"]],
                          "CARD.REPEAT_SHOT":[["attacks","shots"],["aim","power:Strength"]],
                          "CARD.TEMPEST":[["lightning","orb count"],["lightning focus","lightning slots"]],
                          "CARD.CASCADE":[[],["top of Draw Pile"]],
                          "CARD.INFLAME":[["power:Strength"],[]],"CARD.RUPTURE":[["power:Strength"],[]],
                          "CARD.SETUP_STRIKE":[["power:Strength"],[]],
                          "CARD.DEFRAGMENT":[["lightning focus","dark focus"],[]],
                          "CARD.ARCHERY":[["aim"],[]]},
                        "relics":{"RELIC.SONG_BOW":[["aim"],[]]}}}
            """)!.AsObject();
        CardCatalog xCatalog = new(JsonNode.Parse("""
            {"CARD.WHIRLWIND":{"type":"Attack","rarity":"Uncommon","energy":0,"costsX":true,"keywords":[],"vars":{"Damage":5}},
             "CARD.REPEAT_SHOT":{"type":"Attack","rarity":"Uncommon","energy":0,"costsX":true,"keywords":[],"vars":{"Damage":5}},
             "CARD.TEMPEST":{"type":"Skill","rarity":"Uncommon","energy":0,"costsX":true,"keywords":[],"vars":{}},
             "CARD.CASCADE":{"type":"Skill","rarity":"Rare","energy":0,"costsX":true,"keywords":[],"vars":{}},
             "CARD.INFLAME":{"type":"Power","rarity":"Uncommon","energy":1,"keywords":[],"vars":{}},
             "CARD.RUPTURE":{"type":"Power","rarity":"Uncommon","energy":1,"keywords":[],"vars":{}},
             "CARD.SETUP_STRIKE":{"type":"Attack","rarity":"Common","energy":1,"keywords":[],"vars":{"Damage":5}},
             "CARD.DEFRAGMENT":{"type":"Power","rarity":"Uncommon","energy":1,"keywords":[],"vars":{}},
             "CARD.ARCHERY":{"type":"Power","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.E1":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{"Energy":1}},
             "CARD.E2":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{"Energy":1}},
             "CARD.E3":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{"Energy":1}},
             "CARD.FILL":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}}}
            """)!.AsObject());
        SolveLists xLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[],\"block\":[],\"energy\":[\"CARD.E1\",\"CARD.E2\",\"CARD.E3\"],\"draw\":[],\"stars\":[],\"multi\":[],\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"))!;
        CardReasons XOffer(string offered, int deckSize, params string[] held) => XOfferAct(1, offered, deckSize, held);
        CardReasons XOfferAct(int actNo, string offered, int deckSize, params string[] held)
        {
            List<SynergyItem> have = [.. held.Select(h => h.StartsWith("RELIC.") ? new SynergyItem(h, h[6..], Relic: true) : Sc(h)), .. Enumerable.Range(0, Math.Max(0, deckSize - held.Count(h => !h.StartsWith("RELIC.")))).Select(_ => Sc("CARD.FILL"))];
            return Judge(xLists, xTable, xCatalog, "IRONCLAD", have, [(Sc(offered), 1)], actNo, 0, 5)[0];
        }
        // Rank of a result: unmarked 0, soft yellow 1, green 2 (never lower with another stat maker).
        int XRank(CardReasons r) => r.Green ? 2 : r.State == PickState.BarelyFed ? 1 : 0;
        Check("batch 3: Whirlwind with no energy source and no Strength maker is unmarked in a small deck; one Strength maker makes it green (stat path)",
            XOffer("CARD.WHIRLWIND", 12).State == PickState.Plain && XOffer("CARD.WHIRLWIND", 12, "CARD.INFLAME") is { Green: true } &&
            XOffer("CARD.WHIRLWIND", 19, "CARD.INFLAME").Green);
        CardReasons ww20none = XOffer("CARD.WHIRLWIND", 20), ww20one = XOffer("CARD.WHIRLWIND", 20, "CARD.INFLAME"),
            ww20two = XOffer("CARD.WHIRLWIND", 20, "CARD.INFLAME", "CARD.RUPTURE");
        Check("batch 3: at 20 cards 2 makers are needed: 0 is unmarked, 1 is a soft 2-bar row with the 'only 1 of your 20 cards' line, 2 is green; never worse with one more",
            ww20none.State == PickState.Plain && ww20one is { State: PickState.BarelyFed, Lean: true, Detail: "only 1 of your 20 cards feed it" } &&
            ww20two.Green && XRank(ww20none) <= XRank(ww20one) && XRank(ww20one) <= XRank(ww20two));
        Check("batch 3: Strength makers that last one turn do not count; the offered card's own copies do not count",
            XOffer("CARD.WHIRLWIND", 12, "CARD.SETUP_STRIKE").State == PickState.Plain);
        // Act 2: a starved X card is unmarked, one that is not starved and pairs with nothing is speculative.
        Check("batch 3: the energy path still passes with no stat maker (3 energy cards), at 12 and at 20 cards; 2 energy cards do not",
            XOfferAct(2, "CARD.WHIRLWIND", 20).State == PickState.Plain &&
            XOfferAct(2, "CARD.WHIRLWIND", 20, "CARD.E1", "CARD.E2", "CARD.E3").State == PickState.Speculative &&
            XOfferAct(2, "CARD.WHIRLWIND", 12, "CARD.E1", "CARD.E2", "CARD.E3").State == PickState.Speculative &&
            XOfferAct(2, "CARD.WHIRLWIND", 12, "CARD.E1", "CARD.E2").State == PickState.Plain &&
            XOfferAct(2, "CARD.CASCADE", 20, "CARD.E1", "CARD.E2", "CARD.E3").State == PickState.Speculative);
        Check("batch 3: Song Bow (a starter) alone gives Repeat Shot no Aim; Focus for Tempest passes the stat path; Cascade (no stat) is not helped by Strength makers",
            XOffer("CARD.REPEAT_SHOT", 12, "RELIC.SONG_BOW").State == PickState.Plain && XOffer("CARD.REPEAT_SHOT", 12).State == PickState.Plain &&
            XOffer("CARD.TEMPEST", 12, "CARD.DEFRAGMENT") is { Green: true } && XOffer("CARD.TEMPEST", 12).State == PickState.Plain &&
            XOffer("CARD.CASCADE", 12, "CARD.INFLAME", "CARD.RUPTURE").State == PickState.Plain);
        Check("batch 3: verdict: energy passes -> never starved; no stat -> starved; 1 short of the bar -> soft; a missing number turns the stat path off",
            PickReasons.XStatVerdict(false, true, 0, 30) == (false, null) && PickReasons.XStatVerdict(true, false, 5, 30) == (true, null) &&
            PickReasons.XStatVerdict(true, true, 2, 30) == (false, "only 2 of your 30 cards feed it") &&
            PickReasons.XStatVerdict(true, true, 3, 30) == (false, null) && PickReasons.XStatVerdict(true, true, 0, 12) == (true, null) &&
            PickReasons.XStatVerdict(true, true, 1, 12) == (false, null) &&
            PickReasons.XStat["Aim"].SequenceEqual(["CARD.REPEAT_SHOT"]) && PickReasons.XStat["Strength"].Length == 5 && PickReasons.XStat["Focus"].Length == 2);
        // Rule batch item 4: a deck with the Chemical X relic likes X-cost cards.
        SynergyItem chemX = new(SolveLists.ChemicalX, "Chemical X", Relic: true);
        CardReasons XChem(int actNo, string offered, int deckSize, bool relic, params string[] held)
        {
            List<SynergyItem> have = [.. held.Select(Sc), .. Enumerable.Range(0, Math.Max(0, deckSize - held.Length)).Select(_ => Sc("CARD.FILL"))];
            if (relic) have.Add(chemX);
            return Judge(xLists, xTable, xCatalog, "IRONCLAD", have, [(Sc(offered), 1)], actNo, 0, 5)[0];
        }
        CardReasons cascadeChem = XChem(2, "CARD.CASCADE", 20, true), cascadeNo = XChem(2, "CARD.CASCADE", 20, false),
            whirlChem = XChem(2, "CARD.WHIRLWIND", 20, true), whirlNo = XChem(2, "CARD.WHIRLWIND", 20, false);
        Check("batch 4: with Chemical X an X-cost card is green with the pairing line naming the relic; without it the card is unmarked",
            cascadeChem is { State: PickState.PaysOff, Green: true } && cascadeChem.With.SequenceEqual(["Chemical X"]) &&
            PickReasons.Words([cascadeChem]) == "[gold]CASCADE[/gold]: synergizes with Chemical X" && cascadeNo.State == PickState.Plain);
        Check("batch 4: an X-cost Attack with Chemical X keeps its pairing green past act 1; no relic, Whirlwind with no maker is unmarked",
            whirlChem.Green && whirlNo.State == PickState.Plain && XChem(1, "CARD.WHIRLWIND", 20, true).Green);
        Check("batch 4: the relic adds no pairing to a card that is not X-cost, never twice, and a need keeps its own lines",
            XChem(2, "CARD.INFLAME", 20, true).With.Contains("Chemical X") == false &&
            PickReasons.ChemicalXFit(["Chemical X", "Wah"], "Chemical X", true).Count == 2 &&
            PickReasons.ChemicalXFit(["Wah"], "Chemical X", false).SequenceEqual(["Wah"]) &&
            PickReasons.ChemicalXFit(["Wah"], null, true).SequenceEqual(["Wah"]) &&
            PickReasons.ChemicalXFit(["Wah"], "Chemical X", true).SequenceEqual(["Chemical X", "Wah"]) &&
            PickReasons.Judge("Whirlwind", PickReasons.ChemicalXFit([], "Chemical X", true), [SolveLists.Multi], false, true, true, true, 2) is
                { State: PickState.Need } need && need.Solves.Contains(SolveLists.Multi));
        // Rule batch item 5: a further Mythic Form is speculative, never too late, when an energy source is held.
        CardCatalog mythCatalog = new(JsonNode.Parse("""
            {"CARD.MYTHIC_FORM":{"type":"Power","rarity":"Rare","energy":3,"keywords":[],"vars":{}},
             "CARD.DEMON_FORM":{"type":"Power","rarity":"Rare","energy":3,"keywords":[],"vars":{}},
             "CARD.E1":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{"Energy":1}},
             "CARD.FILL":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}}}
            """)!.AsObject());
        JsonObject mythTable = JsonNode.Parse("""{"basic":[],"synergy":{"cards":{"CARD.MYTHIC_FORM":[["creation","exhaust"],[]],"CARD.DEMON_FORM":[["power:Strength"],[]]},"relics":{}}}""")!.AsObject();
        (CardReasons Row, bool Barred) MythOffer(string offered, int actNo, params string[] held)
        {
            List<SynergyItem> have = [.. held.Select(Sc), .. Enumerable.Range(0, 10).Select(_ => Sc("CARD.FILL"))];
            CardReasons row = Judge(xLists, mythTable, mythCatalog, "REGENT", have, [(Sc(offered), 1)], actNo, 0, 20)[0];
            IReadOnlyList<CardFacts> deckFacts = have.Select(h => mythCatalog.Facts(h)).ToList();
            bool barred = CardJudge.Barred([mythCatalog.Facts(Sc(offered))], have.Select(h => h.Id), deckFacts, [row]).Count > 0;
            return (row, barred);
        }
        var mythFirst = MythOffer("CARD.MYTHIC_FORM", 2, "CARD.E1");
        var mythSecond = MythOffer("CARD.MYTHIC_FORM", 2, "CARD.MYTHIC_FORM", "CARD.E1");
        var mythNoEnergy = MythOffer("CARD.MYTHIC_FORM", 2, "CARD.MYTHIC_FORM");
        var mythThird = MythOffer("CARD.MYTHIC_FORM", 2, "CARD.MYTHIC_FORM", "CARD.MYTHIC_FORM", "CARD.E1");
        var demonSecond = MythOffer("CARD.DEMON_FORM", 2, "CARD.DEMON_FORM", "CARD.E1");
        Check("batch 5: a second Mythic Form with an energy source is a soft 2-bar row with its first-copy line and is not barred",
            PickReasons.SecondCopyOk.SetEquals(["CARD.MYTHIC_FORM"]) &&
            mythSecond.Row is { State: PickState.AlwaysGood, Lean: true, Detail: "great in any deck, costly" } && !mythSecond.Barred &&
            mythFirst.Row is { State: PickState.AlwaysGood, Detail: "great in any deck, costly" } && !mythFirst.Row.Lean &&
            PickReasons.Words([mythSecond.Row]) == "[gold]MYTHIC_FORM[/gold]: great in any deck, costly");
        Check("batch 5: with no energy source the second copy keeps its row (not Lean) but stays barred; a third copy is unmarked and barred; another costly Power is still barred",
            mythNoEnergy.Row is { State: PickState.AlwaysGood, Lean: false } && mythNoEnergy.Barred && mythThird.Row.State == PickState.Plain && mythThird.Barred &&
            demonSecond.Row.State == PickState.Plain && demonSecond.Barred);
        Check("batch 5: the exemption leaves the energy count to the rules: XStarved and the Mythic bar read one count (EnergySources)",
            xLists.EnergySources(["CARD.E1", "CARD.E2", "CARD.FILL"], []) == 2 && xLists.EnergySources([], []) == 0);
        // Rule batch item 6: from act 2 a held copy keeps the mark it earns.
        Check("batch 6: Judge with the second-copy warning lifted gives the earned state; third copy and the warning in act 1 are as before",
            PickReasons.Judge("A", ["x"], [], false, true, false, true, 3, heldCopy: true).State == PickState.SecondCopy &&
            PickReasons.Judge("A", ["x"], [], false, true, false, true, 3, heldCopy: true, secondCopyOk: true).State == PickState.PaysOff &&
            PickReasons.Judge("A", [], ["block"], false, true, false, true, 3, heldCopy: true, secondCopyOk: true).State == PickState.Need &&
            PickReasons.Judge("A", [], [], false, true, false, true, 3, heldCopy: true, strong: "s", secondCopyOk: true).State == PickState.Strong &&
            PickReasons.Judge("A", ["x"], ["draw"], false, true, false, true, 3, heldCopy: true, secondCopyOk: true, manyCopies: true).State == PickState.Plain);
        CardCatalog blkCatalog = new(JsonNode.Parse("""
            {"CARD.BLK":{"type":"Skill","rarity":"Uncommon","energy":1,"keywords":[],"vars":{"Block":5}},
             "CARD.FILL":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}}}
            """)!.AsObject());
        JsonObject blkTable = JsonNode.Parse("""{"basic":[],"synergy":{"cards":{},"relics":{}}}""")!.AsObject();
        CardReasons BlkOffer(int actNo, int held) => Judge(xLists, blkTable, blkCatalog, "FOOL",
            [.. Enumerable.Repeat(Sc("CARD.BLK"), held), .. Enumerable.Range(0, 8).Select(_ => Sc("CARD.FILL"))], [(Sc("CARD.BLK"), 1)], actNo, 0, 20)[0];
        Check("batch 6: a second Block card is the warning yellow in act 1 and the Block need green from act 2; a third copy is unmarked in every act",
            PickReasons.SecondCopyWarnUntilAct == 1 && BlkOffer(1, 1).State == PickState.SecondCopy &&
            BlkOffer(2, 1) is { State: PickState.Need, Green: true } && BlkOffer(3, 1) is { State: PickState.Need, Green: true } &&
            BlkOffer(1, 2).State == PickState.Plain && BlkOffer(2, 2).State == PickState.Plain && BlkOffer(3, 2).State == PickState.Plain);
        Check("batch 6: an owned costly Power (not Mythic Form) is still barred and blank from act 2 and in act 3",
            MythOffer("CARD.DEMON_FORM", 3, "CARD.DEMON_FORM", "CARD.E1") is { Row.State: PickState.Plain, Barred: true } &&
            MythOffer("CARD.MYTHIC_FORM", 3, "CARD.MYTHIC_FORM", "CARD.E1") is { Row.Lean: true, Barred: false });
        // Rule batch item 7: the deck-size Skip applies only at the act's size with no Block or turns deficit.
        SolveLists blkLists = SolveLists.Parse(Encoding.UTF8.GetBytes(
            "{\"v\":2,\"damage\":[],\"block\":[\"CARD.BLK\"],\"energy\":[],\"draw\":[],\"stars\":[],\"multi\":[],\"relics\":{\"damage\":[],\"block\":[],\"energy\":[],\"draw\":[]},\"strong\":[],\"costly\":[]}"))!;
        bool Size(int actNo, int deckSize, int blk, RecentFights? recent, SolveLists? lists = null)
        {
            List<CardFacts> deckFacts = [.. Enumerable.Repeat(blkCatalog.Facts(Sc("CARD.BLK")), blk),
                .. Enumerable.Repeat(blkCatalog.Facts(Sc("CARD.FILL")), deckSize - blk)];
            return CardJudge.SizeSkip(new RunFacts("FOOL", 3, actNo, 20, 0, deckFacts, [], blkTable, lists ?? blkLists, null, recent));
        }
        RecentFights fine = new(Took: 40, Winners: 40, Turns: 20, WinTurns: 20);
        Check("batch 7: the caps are 25 (act 2) and 31 (act 3), none in act 1; the rule is on at the cap and off one card below it",
            PickReasons.SkipDeckSize(1) == 0 && PickReasons.SkipDeckSize(2) == 25 && PickReasons.SkipDeckSize(3) == 31 &&
            Size(2, 25, 6, fine) && !Size(2, 24, 6, fine) && Size(3, 31, 6, fine) && !Size(3, 30, 6, fine) && !Size(1, 40, 6, fine));
        Check("batch 7: a Block deficit (fewer than 6 Block cards, or taking damage over fights no longer than winners') or a turns deficit turns it off",
            !Size(2, 30, 5, fine) && !Size(2, 30, 6, new RecentFights(Took: 80, Winners: 40, Turns: 20, WinTurns: 20)) &&
            !Size(2, 30, 6, new RecentFights(Took: 40, Winners: 40, Turns: 30, WinTurns: 20)));
        Check("batch 7: an unknown signal (no recent-fights reading, no winners' turns, no lists) turns it off",
            !Size(2, 30, 6, null) && !Size(2, 30, 6, new RecentFights(40, 40, 20, 0)) && !Size(2, 30, 6, new RecentFights(40, 0, 20, 20)) &&
            !CardJudge.SizeSkip(new RunFacts("FOOL", 3, 2, 20, 0, [], [], blkTable, null, null, fine)));
        // Rule batch item 8:
        // the rows that came back bare get a line; they stay unmarked. The lines are drafts.
        BareLines bareAll = PickReasons.BareWords(2, 1, true, 3);
        CardReasons Bare(bool many = false, bool xs = false, bool star = false, bool owned = false, bool enough = false) =>
            PickReasons.Judge("A", enough ? ["x"] : [], [], false, true, false, true, 2, enough: enough, xStarved: xs, manyCopies: many,
                starStarved: star, ownedPower: owned, bare: bareAll);
        Check("batch 8: the five lines say what the draft says",
            PickReasons.ManyCopiesLine == "you already have {0}" && PickReasons.XStarvedLine == "X cost: only {0} energy sources in your deck" &&
            PickReasons.StarStarvedLine == "not enough Star makers in your deck" && PickReasons.OwnedPowerLine == "you already have this Power" &&
            PickReasons.EnoughSourcesLine == "{0} cards in your deck already do this");
        CardReasons[] bareRows = [Bare(many: true), Bare(xs: true), Bare(star: true), Bare(owned: true), Bare(enough: true)];
        string[] bareWant = ["you already have 2", "X cost: only 1 energy sources in your deck", "not enough Star makers in your deck",
            "you already have this Power", "3 cards in your deck already do this"];
        Check("batch 8: a third copy, an X-cost card short of energy, a Star card short of makers, an owned Power and 'enough' each print their line, unmarked",
            bareRows.Select((r, i) => r.State == PickState.Plain && !r.Green && r.Count == 0 && !r.Lean && r.Detail == bareWant[i] &&
                PickReasons.Words([r]) == $"[gold]A[/gold]: {bareWant[i]}" && PickReasons.LineText(r) == bareWant[i]).All(ok => ok));
        Check("batch 8: with no lines given, or no reason, a row is as bare as before; the Star line is only for the Star case",
            PickReasons.Judge("A", [], [], false, true, false, true, 2, manyCopies: true) is { State: PickState.Plain, Detail: null } &&
            PickReasons.Words([PickReasons.Judge("A", [], [], false, true, false, true, 1)]) == PickReasons.Nothing &&
            PickReasons.BareWords(2, 0, false, 0).Star == null);
        CardReasons thirdBlk = BlkOffer(3, 2), ownedPow = MythOffer("CARD.DEMON_FORM", 2, "CARD.DEMON_FORM", "CARD.E1").Row,
            xShort = XOfferAct(2, "CARD.WHIRLWIND", 12, "CARD.E1", "CARD.E2"), xNone = XOffer("CARD.CASCADE", 12);
        Check("batch 8: end to end, a third Block card, an owned Power and starved X cards say why and stay unmarked",
            thirdBlk is { State: PickState.Plain, Detail: "you already have 2" } && ownedPow is { State: PickState.Plain, Detail: "you already have this Power" } &&
            xShort is { State: PickState.Plain, Detail: "X cost: only 2 energy sources in your deck" } &&
            xNone is { State: PickState.Plain, Detail: "X cost: only 0 energy sources in your deck" });
        CardCatalog enCatalog = new(JsonNode.Parse("""
            {"CARD.PAGESTORM":{"type":"Power","rarity":"Rare","energy":1,"keywords":[],"vars":{}},
             "CARD.BEACON_OF_HOPE":{"type":"Power","rarity":"Rare","energy":2,"keywords":[],"vars":{}},
             "CARD.ENGINE":{"type":"Power","rarity":"Rare","energy":1,"keywords":[],"vars":{}},
             "CARD.LIFT":{"type":"Skill","rarity":"Uncommon","energy":1,"keywords":[],"vars":{"Block":11}},
             "CARD.BLAZE":{"type":"Skill","rarity":"Uncommon","energy":2,"keywords":[],"vars":{}},
             "CARD.DEFY":{"type":"Skill","rarity":"Common","energy":1,"keywords":["Ethereal"],"vars":{}},
             "CARD.SOURCE":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}},
             "CARD.UNDERWORLD":{"type":"Skill","rarity":"Uncommon","energy":1,"keywords":[],"vars":{}},
             "CARD.FILL":{"type":"Skill","rarity":"Common","energy":1,"keywords":[],"vars":{}}}
            """)!.AsObject());
        JsonObject enTable = JsonNode.Parse("""
            {"basic":["CARD.DEFEND"],"synergy":{"cards":{
              "CARD.PAGESTORM":[["card draw"],["ethereal"]],"CARD.DEFY":[["ethereal","exhaust"],[]],"CARD.SOURCE":[["ethereal","power:Doom"],[]],
              "CARD.UNDERWORLD":[["Doom application"],[]],"CARD.DOOMA":[["Doom application"],[]],"CARD.DOOMB":[["Doom application"],[]],
              "CARD.DOOMC":[["Doom application"],[]],"CARD.DOOMUSER":[[],["Doom application"]],
              "CARD.BEACON_OF_HOPE":[["block scaling"],["block scaling"]],"CARD.DEFEND":[["block scaling"],[]],
              "CARD.ENGINE":[["card draw"],["power:Vulnerable"]],"CARD.BASH":[["power:Vulnerable"],[]],
              "CARD.LIFT":[["block scaling"],[]],"CARD.BLAZE":[["power:Strength"],[]],
              "CARD.DEF1":[["block scaling"],[]],"CARD.DEF2":[["block scaling"],[]],"CARD.DEF3":[["block scaling"],[]],"CARD.DEF4":[["block scaling"],[]],"CARD.DEF5":[["block scaling"],[]],
              "CARD.BASH2":[["power:Vulnerable"],[]],"CARD.BASH3":[["power:Vulnerable"],[]],"CARD.BASH4":[["power:Vulnerable"],[]],"CARD.BASH5":[["power:Vulnerable"],[]]},"relics":{}}}
            """)!.AsObject();
        CardReasons EnOffer(string offered, int party, params string[] held) =>
            Judge(null, enTable, enCatalog, "NECROBINDER", [.. held.Select(Sc), .. Enumerable.Range(0, 8).Select(_ => Sc("CARD.FILL"))],
                [(Sc(offered), 1)], 2, 0, 20, party: party)[0];
        bool IsEnough(CardReasons r, int n) => r.Detail == string.Format(PickReasons.EnoughSourcesLine, n);
        // Case A: 1 Pagestorm and 2 other Ethereal cards, Defy offered: Pagestorm pays out per Ethereal card, so more are never enough.
        CardReasons caseA = EnOffer("CARD.DEFY", 3, "CARD.PAGESTORM", "CARD.SOURCE", "CARD.SOURCE");
        Check("per-card: Defy with one Pagestorm (per Ethereal card drawn) and 2 other Ethereal cards held is not 'enough' (before: '2 cards in your deck already do this')",
            PickReasons.PerCardPayoffs.TryGetValue("CARD.PAGESTORM", out string[]? psRow) && psRow[0] == "ethereal" && psRow[1].Contains("PagestormPower.cs") &&
            !IsEnough(caseA, 2) && !(caseA.Detail ?? "").Contains("already do this"));
        // A card giving a tag with no per-card payoff held still reaches 'enough' as before.
        CardReasons doomEnough = EnOffer("CARD.UNDERWORLD", 3, "CARD.DOOMUSER", "CARD.DOOMA", "CARD.DOOMB", "CARD.DOOMC");
        Check("per-card: a tag with no per-card payoff held (Doom application) still reaches 'enough' with the shipped line", IsEnough(doomEnough, 3));
        Check("per-card: the per-card list names its game file for every entry and its tag is one the synergy table's payoff needs",
            PickReasons.PerCardPayoffs.Count >= 7 && PickReasons.PerCardPayoffs.Values.All(v => v.Length == 2 && v[1].StartsWith("Models/Powers/", StringComparison.Ordinal)));
        // Copies count for plans (boundary: one copy of a non-per-card payoff is no plan).
        Check("plan: copies count, so 2 copies of one payoff make a plan, and 1 copy of a non-per-card payoff does not",
            Plans("BURN", "EYE", "EYE").Contains("exhaust") && Plans("BURN", "EYE").Count == 0 && Plans("BURN", "BURN2", "EYE").Count == 0 &&
            !PickReasons.PerCardPayoffs.ContainsKey("CARD.EYE") && FiendEnough("BURN", "BURN2", "EYE") && !FiendEnough("BURN", "EYE", "EYE"));
        // The named line stays off by default; the probe can still say what it would say.
        CardJudge.NamedTrace = [];
        CardReasons caseB = EnOffer("CARD.UNDERWORLD", 3, "CARD.DOOMUSER", "CARD.DOOMA", "CARD.DOOMB", "CARD.DOOMC");
        string? wouldSay = CardJudge.NamedTrace.GetValueOrDefault("CARD.UNDERWORLD");
        CardJudge.NamedTrace = null;
        Check("named line: a draft key, off by default, '{0} {1} cards already feed {2}', and the shipped line is unchanged",
            PickReasons.EnoughSourcesNamedLine == "{0} {1} cards already feed {2}" && !PickReasons.UseEnoughNamedLine &&
            PickReasons.EnoughSourcesLine == "{0} cards in your deck already do this" && IsEnough(caseB, 3) && !caseB.Detail!.Contains("feed"));
        Check("named line: the probe would print the tag in words and the fed card; a tag with no words has none",
            wouldSay == "3 Doom cards already feed DOOMUSER" && PickReasons.EnoughNamedWords("ethereal", 2, ["Pagestorm"]) == "2 ethereal cards already feed Pagestorm" &&
            PickReasons.EnoughNamedWords("no such tag", 2, ["Pagestorm"]) == null && PickReasons.EnoughNamedWords("ethereal", 2, []) == null);
        Check("named line: BareWords uses it only when switched on",
            PickReasons.BareWords(1, 0, false, 3, "x").Enough == "3 cards in your deck already do this" && PickReasons.BareWords(1, 0, false, 3, "x").EnoughNamed == "x");
        // Universal triggers: an engine counting only what every starter deck has says nothing.
        Check("universal: Block scaling, Block, Attacks and Strike cards are the starter-card triggers",
            PickReasons.UniversalTriggers.SetEquals(["block scaling", "card Block", "attacks", "Strike cards"]));
        string[] fiveBlock = ["CARD.DEF1", "CARD.DEF2", "CARD.DEF3", "CARD.DEF4", "CARD.DEF5"];
        CardReasons beacon1 = EnOffer("CARD.BEACON_OF_HOPE", 3, fiveBlock), engineReal = EnOffer("CARD.ENGINE", 3, "CARD.BASH", "CARD.BASH2", "CARD.BASH3", "CARD.BASH4", "CARD.BASH5");
        Check("universal: Beacon of Hope with 5 Block cards shows no 'trigger it' line (before: '5 of your cards trigger it'); a real trigger keeps its line and count",
            !(beacon1.Detail ?? "").Contains("trigger it") && engineReal.Detail == "5 of your cards trigger it");
        // Cards whose whole effect lands on other players: nothing when playing alone.
        CardReasons beaconSolo = EnOffer("CARD.BEACON_OF_HOPE", 1, fiveBlock), liftSolo = EnOffer("CARD.LIFT", 1, fiveBlock), lift3 = EnOffer("CARD.LIFT", 3, fiveBlock),
            blazeSolo = EnOffer("CARD.BLAZE", 1, "CARD.DEFEND"), blaze3 = EnOffer("CARD.BLAZE", 3, "CARD.DEFEND");
        Check("others-only: at party size 1 Beacon of Hope, Lift and Blaze get no mark and no line; the AllyBlock cards get none at any size",
            new[] { beaconSolo, liftSolo, lift3, blazeSolo }.All(r => r is { State: PickState.Plain, Detail: null } && !r.Green) &&
            PickReasons.AllyBlock.IsSubsetOf(PickReasons.OthersOnly.Concat(PickReasons.AllyBlock).ToHashSet()) && PickReasons.OthersOnly.Contains("CARD.BEACON_OF_HOPE"));
        Console.WriteLine($"info: beacon1 {beacon1.State}/{beacon1.Detail}, engineReal {engineReal.State}/{engineReal.Detail}, feeders needed at 13 {PickReasons.FeedersNeeded(13)}");
        Console.WriteLine($"info: party 3 gets Beacon {beacon1.State}/{beacon1.Detail ?? "(none)"}, Lift {lift3.State}/{lift3.Detail ?? "(none)"}, Blaze {blaze3.State}/{blaze3.Detail ?? "(none)"}; case A {caseA.State}/{caseA.Detail ?? "(none)"}");
        // Fool screen fixes (2026-12-07): all-enemy need, Ki Whip in act 1, Deep Stretch with enough Stretch held.
        SolveLists foolLists = SolveLists.Parse(Encoding.UTF8.GetBytes("""
            {"v":2,"multi":["CARD.WAH_SWEEP","CARD.CLAP"],"block":["CARD.DEEP_STRETCH","CARD.HIDDEN_ROOTS","CARD.BOUNCE"],
             "damage":[],"energy":["CARD.KI_WHIP"],"draw":[],"stars":[],
             "relics":{"damage":[],"block":[],"energy":[],"draw":[]},"strong":["CARD.KI_WHIP"],"costly":[]}
            """))!;
        CardFacts FoolCard(string id, string type = "Skill", int cost = 1, bool all = false) => new(new SynergyItem(id, id), id, type, "Common",
            false, cost, -1, false, !all, all, new HashSet<string>(), new Dictionary<string, int>());
        SynergyItem FoolRelic(string id) => new(id, id);
        CardReasons FoolRow(string offer, int act, int asc, string[] deck, string[]? relics = null, string type = "Skill", bool all = false, int cost = 1) =>
            CardJudge.Judge(new RunFacts("FOOL", 3, act, 4, asc, deck.Select(d => FoolCard(d)).ToList(),
                (relics ?? []).Select(FoolRelic).ToList(), null, foolLists, null, null), [FoolCard(offer, type, cost, all)])[0];
        Check("fool fix A: no all-enemy card held is a full need at A4 act 1 (act 1's target is 1, so with one held the need is closed); Soft needs one held; A8 is full either way",
            FoolRow("CARD.WAH_SWEEP", 1, 4, [], type: "Attack", all: true).State == PickState.Need &&
            FoolRow("CARD.WAH_SWEEP", 1, 4, ["CARD.CLAP"], type: "Attack", all: true).State == PickState.Plain &&
            FoolRow("CARD.CLAP", 1, 4, ["CARD.WAH_SWEEP"], type: "Attack", all: true).State is not PickState.Need &&
            FoolRow("CARD.WAH_SWEEP", 1, 8, [], type: "Attack", all: true).State == PickState.Need &&
            !SolveLists.Soft("multi", 1, 4, 0) && SolveLists.Soft("multi", 1, 4, 1) && !SolveLists.Soft("multi", 1, 4, 0, weakAll: true) &&
            foolLists.MultiHeld(["CARD.WAH_SWEEP", "CARD.CLAP", "X"]) == 2);
        Check("fool fix B: Ki Whip in act 1 with no copy and no costly cards is strong with its own line; act 2, a held copy and the costly-cards line are as before",
            FoolRow("CARD.KI_WHIP", 1, 4, []) is { State: PickState.Strong, Detail: "2 energy next turn for 1 now" } &&
            FoolRow("CARD.KI_WHIP", 2, 4, []).State == PickState.Plain &&
            FoolRow("CARD.KI_WHIP", 1, 4, ["CARD.KI_WHIP"]).Detail != PickReasons.EarlyEnergyLine &&
            PickReasons.EarlyEnergyWords("CARD.KI_WHIP", 1, true) == null && PickReasons.EarlyEnergyWords("CARD.KI_WHIP", 3, false) == null &&
            PickReasons.EarlyEnergyWords("CARD.NOCK", 1, false) == null &&
            FoolRow("CARD.KI_WHIP", 1, 4, ["CARD.X1", "CARD.X2", "CARD.X3"], type: "Skill") is { State: PickState.Strong } kw && kw.Detail == PickReasons.EarlyEnergyLine);
        string[] roots = ["CARD.HIDDEN_ROOTS"], rootsBounce = ["CARD.HIDDEN_ROOTS", "CARD.BOUNCE"];
        CardReasons Stretch(string[] deck, string[]? relics = null) => FoolRow("CARD.DEEP_STRETCH", 1, 4, deck, relics);
        Check("fool fix C: Deep Stretch with two Stretch givers (cards or relics) is unmarked with the line; with none or one it keeps its Block need; others are unaffected",
            Stretch([]).State == PickState.Need && Stretch(roots).State == PickState.Need &&
            Stretch(rootsBounce) is { State: PickState.Plain, Detail: "You already have Stretch from CARD.HIDDEN_ROOTS, CARD.BOUNCE" } &&
            Stretch(roots, ["RELIC.EXERCISE_MAT"]) is { State: PickState.Plain } &&
            Stretch(["CARD.HIDDEN_ROOTS", "CARD.HIDDEN_ROOTS"]).State == PickState.Plain &&
            FoolRow("CARD.HIDDEN_ROOTS", 1, 4, ["CARD.HIDDEN_ROOTS", "CARD.BOUNCE"]).State != PickState.Plain &&
            FoolRow("CARD.BOUNCE", 1, 4, roots).State == PickState.Need &&
            foolLists.Solved("FOOL", "CARD.DEEP_STRETCH", 1, rootsBounce, []).Count == 0 &&
            foolLists.Solved("FOOL", "CARD.DEEP_STRETCH", 1, roots, []).Contains("block") &&
            foolLists.Solved("FOOL", "CARD.HIDDEN_ROOTS", 1, rootsBounce, []).Contains("block") &&
            PickReasons.StretchEnoughWords([]) == null && SolveLists.StretchGiversEnough == 2);
        ok &= AdviceFileTest.Run(Check);
        JobGateTest.Run(Check);
        SourceGateTest.Run(Check);
        SuggestCacheTest.Run(Check);
        ok &= CondJobsTest.Run(Check);
        ok &= PicksTest.SelfTest(Check);
        ok &= MimicTest.SelfTest(Check);
        ok &= OutlineNameTest(Check);
        Console.WriteLine(ok ? "Advice self-test passed.": "Advice self-test FAILED.");
        return ok ? 0 : 1;
    }
}
