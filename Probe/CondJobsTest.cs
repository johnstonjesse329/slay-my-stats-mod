using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>
/// The suggestions' two overrides of the pick model, replayed offline: a card the rules call "too many
/// copies" is barred from leading (<see cref="CardJudge.Barred"/>, per-card limits in the advice file's MaxCopies), and a card with an
/// relic-pairing rule relic pairing leads at 2 bars over a Skip or a model guess (<see cref="PickMarks.Compose"/>). The model's call on each real
/// screen is the one the run recorded; the cards, deck and relics are the run's (excerpt in condjobs_fixture.json). Part of "advice".
/// </summary>
public static class CondJobsTest
{
    private static byte[] Zip(string text)
    {
        MemoryStream into = new();
        using (GZipStream zip = new(into, CompressionLevel.Fastest, leaveOpen: true)) zip.Write(Encoding.UTF8.GetBytes(text));
        return into.ToArray();
    }

    /// <summary>A pick model for Necrobinder with its gate on; every call in this test is given, so its trees never run.</summary>
    private const string ModelJson = """
        {"v":1,"built":7,"features":["act"],"skipFeatures":["pmax"],"chars":["NECROBINDER"],"generic":[],"basic":1,"rare":4,
         "cards":{"S":[1,1,1,3,[],[]]},
         "prior":{"m":8,"base":0.2,"tables":{"p_card":{},"p_card_act":{},"p_card_fit":{}}},
         "card":{"base":0,"trees":[[[1,0.5,1,2],[-1,-2,0,0],[-1,2,0,0]]]},
         "skip":{"base":0,"trees":[[[0,0.5,1,2],[-1,2,0,0],[-1,-2,0,0]]]},
         "sure":{"pick":0.65,"skip":0.55},
         "gate":{"NECROBINDER":{"pick":[30,0.7],"skip":[30,0.7]}}}
        """;

    private static readonly string[] Starter =
    [
        "CARD.STRIKE_NECROBINDER", "CARD.STRIKE_NECROBINDER", "CARD.STRIKE_NECROBINDER", "CARD.STRIKE_NECROBINDER",
        "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER", "CARD.DEFEND_NECROBINDER",
        "CARD.BODYGUARD", "CARD.UNLEASH",
    ];

    /// <summary>The run's deck apart from the Pagestorm copies: starter plus the cards the brief names.</summary>
    private static readonly string[] Base = [.. Starter, "CARD.ENFEEBLING_TOUCH", "CARD.DEFY", "CARD.DEFILE", "CARD.DEATHS_DOOR",
        "CARD.FRIENDSHIP", "CARD.OBLIVION"];

    private static CardCatalog? _catalog;
    private static JsonObject? _table;
    private static PickModel? _model;

    private static SynergyItem Item(string id, int level = 0)
    {
        string name = id[(id.IndexOf('.') + 1)..];
        return new(id, level > 0 ? name + "+" : name, Upgraded: level > 0);
    }

    private static SynergyItem Relic(string id) => new(id, id[(id.IndexOf('.') + 1)..], Relic: true);

    /// <summary>What one replayed screen came to.</summary>
    private sealed record Played(Marked Before, Marked After, List<CardReasons> Rules, IReadOnlyDictionary<int, string> Why, string Tip);

    private static string Show(Marked m, IReadOnlyList<CardReasons> rules) => m.Suggestion is not { } s ? "none"
        : $"{(s.Card < 0 ? "Skip" : rules[s.Card].Name)} {s.Bars} bar{(s.Bars == 1 ? "" : "s")}{(s.RulesLed ? " (rules-led)" : "")}";

    /// <summary>The screen as the game plays it: the rules, the barred cards, the model's call and the composed suggestion (after), and
    /// the same without the new bars and the relic-pairing rule (before).</summary>
    private static Played Play(IEnumerable<string> deck, string[] relics, (string Id, int Level)[] offered, double[] take, double skip,
        int act, int floor, int stage)
    {
        List<SynergyItem> have = deck.Select(d => Item(d)).Concat(relics.Select(Relic)).ToList();
        RunFacts run = Advice.Run(Rules.Solves, _table!, _catalog!, "NECROBINDER", have, act, 0, floor);
        List<CardFacts> facts = offered.Select(o => _catalog!.Facts(Item(o.Id, o.Level), 1)).ToList();
        List<CardReasons> rules = CardJudge.Judge(run, facts);
        IReadOnlyDictionary<int, string> why = CardJudge.BarredWhy(facts, run.Deck.Select(c => c.Id), run.Deck, rules, run);
        int best = Array.IndexOf(take, take.Max());
        int sure = take[best] >= 0.65 ? best : -1;
        PickCall call = new(take, skip, sure, sure < 0 && skip >= 0.55);
        List<(string, int)> deckLevels = deck.Select(d => (d, 0)).ToList();
        List<(string, int)> offerLevels = offered.Select(o => (o.Id, o.Level)).ToList();
        bool sizeSkip = CardJudge.SizeSkip(run);
        Marked after = PickMarks.Compose(_model, true, "NECROBINDER", 0, act, floor, deckLevels, offerLevels, rules, oneKind: true,
            why.Keys.ToHashSet(), sizeSkip, stage, why, call);
        // Before: no bar for too many copies, no relic-pairing rule (the rules rows as the old code read them).
        Dictionary<int, string> oldWhy = why.Where(p => p.Value != CardJudge.WhyCopies).ToDictionary(p => p.Key, p => p.Value);
        Marked before = PickMarks.Compose(_model, true, "NECROBINDER", 0, act, floor, deckLevels, offerLevels,
            rules.Select(r => r with { RelicPair = null }).ToList(), oneKind: true, oldWhy.Keys.ToHashSet(), sizeSkip, stage, oldWhy, call);
        string tip = after.Suggestion == null ? "" : SuggestionWords.Lines(after.Suggestion, b => $"<{b}bars>",
            after.Cards, [], why.Keys.ToHashSet());
        return new(before, after, rules, why, tip);
    }

    public static bool Run(Action<string, bool> check)
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            check(what, passed);
            ok &= passed;
        }

        string file = Path.Combine(AppContext.BaseDirectory, "condjobs_fixture.json");
        if (!File.Exists(file))
        {
            Check("condjobs: condjobs_fixture.json is next to the probe", false);
            return false;
        }
        JsonObject fixture = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        _catalog = new CardCatalog(fixture["cards"]!.AsObject());
        _table = fixture["table"]!.AsObject();
        _model = PickStore.Read(Zip(ModelJson))!;
        Rules.Use(null);

        // Where the verdict fires today: the deck holds CopiesPlenty copies (2) of the card, any type, any upgrade level of either.
        Check("copies: the general limit is 2 held copies and the file caps Pagestorm at 2",
            PickReasons.CopiesPlenty == 2 && PickReasons.MaxCopies.GetValueOrDefault("CARD.PAGESTORM") == 2 &&
            PickReasons.CopyLimit("CARD.PAGESTORM") == 2 && PickReasons.CopyLimit("CARD.DEFY") == 2);

        // ---- The three real Pagestorm screens, with 1, 2 and 3 held copies. The model's call is the one the run recorded.
        (string Name, int Floor, int Act, int Stage, (string, int)[] Offer, double[] Take, double Skip)[] screens =
        [
            ("floor 18", 18, 2, 0, [("CARD.PAGESTORM", 0), ("CARD.WISP", 0), ("CARD.PULL_AGGRO", 0)], [0.657, 0.108, 0.138], 0.089),
            ("floor 22", 22, 2, 0, [("CARD.DELAY", 0), ("CARD.SEVERANCE", 0), ("CARD.PAGESTORM", 0)], [0.523, 0.14, 0.68], 0.056),
            ("floor 33", 33, 3, 2, [("CARD.PAGESTORM", 1), ("CARD.UNDERWORLD", 0), ("CARD.DEFILE", 0)], [0.768, 0.234, 0.014], 0.106),
        ];
        bool leadsBefore = true, noLeadAfter = true, firstStill = false;
        foreach (var scr in screens)
            for (int held = 1; held <= 3; held++)
            {
                string[] deck = [.. Base, .. Enumerable.Repeat("CARD.PAGESTORM", held)];
                Played p = Play(deck, [], scr.Offer, scr.Take, scr.Skip, scr.Act, scr.Floor, scr.Stage);
                int pagestorm = Array.FindIndex(scr.Offer, o => o.Item1 == "CARD.PAGESTORM");
                Console.WriteLine($"info {scr.Name}, {held} Pagestorm held: before {Show(p.Before, p.Rules)}; after {Show(p.After, p.Rules)}" +
                                  $" [path {p.After.Suggestion?.Path}, trigger {p.After.Suggestion?.Trigger}]; Pagestorm row: {p.Rules[pagestorm].State}" +
                                  $" many={p.Rules[pagestorm].ManyCopies} \"{p.Rules[pagestorm].Detail}\"");
                if (held >= 2)
                {
                    leadsBefore &= p.Before.Suggestion?.Card == pagestorm;
                    noLeadAfter &= p.After.Suggestion?.Card != pagestorm && p.Why.GetValueOrDefault(pagestorm) == CardJudge.WhyCopies &&
                        p.Rules[pagestorm] is { ManyCopies: true, State: PickState.Plain } && p.After.Suggestion?.Path == PickMarks.PathBarredFallback &&
                        p.After.Suggestion?.ModelCard == pagestorm && p.After.Suggestion?.Trigger == "barred.copies";
                }
                if (scr.Floor == 18 && held == 1)
                    firstStill = p.After.Suggestion is { Card: 0, Bars: 3, Path: PickMarks.PathModel } && p.Why.Count == 0;
            }
        Check("pagestorm: with 2 or 3 held the model led with the Pagestorm before; now none of the three screens does, the row says the held count, it is barred 'copies' and the log says barred-fallback",
            leadsBefore && noLeadAfter);
        Check("pagestorm: the second copy (floor 18, 1 held) still leads as the model's 3-bar pick, not barred", firstStill);

        // Fallback bars come from the next card's own score, never the barred pick's.
        Played f22 = Play([.. Base, "CARD.PAGESTORM", "CARD.PAGESTORM"], [], screens[1].Offer, screens[1].Take, screens[1].Skip, 2, 22, 0);
        Check("fallback: floor 22 with 2 held: the best unbarred card is Delay at its own score (0.523, 2 bars), not the 3 bars of the barred pick",
            f22.After.Suggestion is { Card: 0, Bars: 2 } fs && fs.Confidence == 0.523 && fs.ModelBars == 3);
        Played f33 = Play([.. Base, .. Enumerable.Repeat("CARD.PAGESTORM", 3)], [], screens[2].Offer, screens[2].Take, screens[2].Skip, 3, 33, 2);
        Console.WriteLine($"info floor 33 tip after: {f33.Tip.Replace("\n", " | ")}");
        Check("fallback: floor 33 (act 3) the next card has 0.234, under the likely cut: 1 bar, 'No clear pick here.', and Pagestorm+ gets empty bars",
            f33.After.Suggestion is { Card: 1, Bars: 1 } && f33.Tip.StartsWith("No clear pick here.", StringComparison.Ordinal) &&
            f33.Tip.Contains("[gold]PAGESTORM+[/gold]") && f33.Tip.Contains("<0bars> [gold]PAGESTORM+"));

        // ---- MaxCopies is what bars below the general rule: a limit of 1 bars the second copy; other cards are not touched.
        JsonObject capOne = (JsonObject)JsonNode.Parse(Rules.Builtin.Root.ToJsonString())!;
        capOne["MaxCopies"] = new JsonObject { ["CARD.PAGESTORM"] = 1 };
        capOne["rev"] = 1000;
        Rules.Use(AdviceFile.Parse(Encoding.UTF8.GetBytes(capOne.ToJsonString())));
        Played cap1 = Play([.. Base, "CARD.PAGESTORM"], [], screens[0].Offer, screens[0].Take, screens[0].Skip, 2, 18, 0);
        Played capDefy = Play([.. Base], [], [("CARD.DEFY", 0), ("CARD.WISP", 0), ("CARD.PULL_AGGRO", 0)], [0.657, 0.108, 0.138], 0.089, 2, 18, 0);
        bool limitOne = PickReasons.CopyLimit("CARD.PAGESTORM") == 1 && cap1.Why.GetValueOrDefault(0) == CardJudge.WhyCopies &&
            cap1.Rules[0] is { ManyCopies: true, State: PickState.Plain } && cap1.Rules[0].Detail == "you already have 1" && cap1.After.Suggestion?.Card != 0;
        Rules.Use(null);
        Check("max copies: a file limit of 1 gives the same verdict and line with the held count at 1 copy and bars it; Defy (no entry) is untouched",
            limitOne && !capDefy.Why.ContainsKey(0) && capDefy.Rules[0] is { ManyCopies: false });
        Check("max copies: back on the built-in file the limit is 2 again", PickReasons.CopyLimit("CARD.PAGESTORM") == 2);

        // ---- The general rule: where the verdict fires (held >= 2 of any card type), and what it spares.
        CardReasons One(string[] deck, string offered, int level = 0) =>
            Play(deck, [], [(offered, level)], [0.3], 0.1, 2, 20, 0).Rules[0];
        bool BarredOf(string[] deck, string offered) => Play(deck, [], [(offered, 0)], [0.3], 0.1, 2, 20, 0).Why.ContainsKey(0);
        string[] twoDefy = [.. Base, "CARD.DEFY"]; // Base already holds 1 Defy
        Check("verdict: a Skill (Defy) with 2 held is the too-many-copies row with its line and barred; with 1 held it is not",
            One(twoDefy, "CARD.DEFY") is { ManyCopies: true, Detail: "you already have 2" } && BarredOf(twoDefy, "CARD.DEFY") &&
            !One(Base.ToArray(), "CARD.DEFY").ManyCopies && !BarredOf(Base.ToArray(), "CARD.DEFY"));
        Check("verdict: an upgraded offer counts as the same card",
            One([.. Base, "CARD.PAGESTORM", "CARD.PAGESTORM"], "CARD.PAGESTORM", 1).ManyCopies);
        string[] twoStone = [.. Base, "CARD.STONE_ARMOR", "CARD.STONE_ARMOR"];
        CardReasons stone = One(twoStone, "CARD.STONE_ARMOR");
        Console.WriteLine($"info stone armor third copy: {stone.State} many={stone.ManyCopies} barred={BarredOf(twoStone, "CARD.STONE_ARMOR")} \"{stone.Detail}\"");
        Check("verdict: a stacking scaler's third copy (Stone Armor) is not the verdict and not barred",
            PickReasons.StackingScalers.Contains("CARD.STONE_ARMOR") && !stone.ManyCopies && !BarredOf(twoStone, "CARD.STONE_ARMOR"));
        // The exception applies even when the flag is there (a rules row built by hand): the scalers list wins in Barred.
        CardFacts stoneFacts = _catalog.Facts(Item("CARD.STONE_ARMOR"), 1);
        Check("verdict: Barred excepts a stacking scaler even for a row that carries the flag, and a flagged ordinary card is barred",
            CardJudge.Barred([stoneFacts], twoStone, null, [new("Stone Armor", [], [], PickState.Plain) { ManyCopies = true }]).Count == 0 &&
            CardJudge.Barred([_catalog.Facts(Item("CARD.DEFY"), 1)], twoDefy, null, [new("Defy", [], [], PickState.Plain) { ManyCopies = true }]).Count == 1);

        // ---- Floor 42: Borrowed Time+ with Ice Cream held. The call is the run's: Skip at 2 bars (skip 0.52, best card 0.327).
        (string, int)[] f42 = [("CARD.BORROWED_TIME", 1), ("CARD.REAP", 0), ("CARD.UNDERWORLD", 0)];
        double[] take42 = [0.327, 0.012, 0.171];
        string[] deck42 = [.. Base, .. Enumerable.Repeat("CARD.PAGESTORM", 4)];
        // These asserts are about the rules before the bar caps (SkipMinChance, PaysOffMaxBars), so they run with the caps explicitly off;
        // the caps-on result follows below.
        Rules.Use(AdviceCaps.Off());
        Played ice = Play(deck42, ["RELIC.ICE_CREAM"], f42, take42, 0.52, 3, 42, 2);
        Played noIce = Play(deck42, [], f42, take42, 0.52, 3, 42, 2);
        Rules.Use(null);
        Played iceCaps = Play(deck42, ["RELIC.ICE_CREAM"], f42, take42, 0.52, 3, 42, 2);
        Played noIceCaps = Play(deck42, [], f42, take42, 0.52, 3, 42, 2);
        Console.WriteLine($"info floor 42 with Ice Cream: before {Show(ice.Before, ice.Rules)}; after {Show(ice.After, ice.Rules)}; row {ice.Rules[0].State} pair={ice.Rules[0].RelicPair}");
        Console.WriteLine($"info floor 42 with Ice Cream tip: {ice.Tip.Replace("\n", " | ")}");
        Console.WriteLine($"info floor 42 without Ice Cream: before {Show(noIce.Before, noIce.Rules)}; after {Show(noIce.After, noIce.Rules)}; row {noIce.Rules[0].State} pair={noIce.Rules[0].RelicPair}");
        Check("floor 42: with Ice Cream Borrowed Time+ is the suggestion at 2 bars (rules-led, owner-rule, logged), though the model said Skip",
            ice.Before.Suggestion is { Card: -1, Bars: 2 } && ice.After.Suggestion is { Card: 0, Bars: 2, RulesLed: true, Rule: PickMarks.OwnerRule, Path: PickMarks.PathOwnerRule } s42 &&
            s42.ModelCard == -1 && s42.ModelBars == 2 && s42.Trigger == "relic-pair.RELIC.ICE_CREAM" && ice.Rules[0].RelicPair == "RELIC.ICE_CREAM" &&
            !PickMarks.Glows(s42, 0));
        Check("floor 42: the tip leads with the card and its reason, no Skip headline above it (existing rules-led wording)",
            ice.Tip.Split('\n')[0].Contains("[gold]BORROWED_TIME+[/gold]") && !ice.Tip.Contains("Winning runs skipped") &&
            !ice.Tip.Contains("No clear pick") && ice.Tip.Split('\n')[0].StartsWith("<2bars>", StringComparison.Ordinal) &&
            ice.Tip.Split('\n')[0].Contains("ICE_CREAM"));
        Check("floor 42: without Ice Cream it is Skip at 2 bars as before, no pairing flag",
            noIce.After.Suggestion is { Card: -1, Bars: 2, Path: PickMarks.PathModel } && noIce.Rules[0].RelicPair == null);
        Console.WriteLine($"info floor 42 caps on: with Ice Cream {Show(iceCaps.After, iceCaps.Rules)} led by {iceCaps.After.Suggestion?.LedBy}; without {Show(noIceCaps.After, noIceCaps.Rules)}");
        Check("floor 42 (caps on): the suggestion is unchanged (Ice Cream: the card, rules-led by the relic-pairing rule, still 2 bars as that path is not capped; without it Skip), the model's Skip at 0.52 is under SkipMinChance 0.6 so it shows 1 bar",
            iceCaps.After.Suggestion is { Card: 0, Bars: 2, RulesLed: true, Rule: PickMarks.OwnerRule } && iceCaps.After.Suggestion.Card == ice.After.Suggestion!.Card &&
            iceCaps.Before.Suggestion is { Card: -1, Bars: 1 } &&
            noIceCaps.After.Suggestion is { Card: -1, Bars: 1, Path: PickMarks.PathModel } && noIceCaps.After.Suggestion.Card == noIce.After.Suggestion!.Card);

        // ---- Chemical X with an X-cost card against a model Skip in the second half of act 2 (rising bar on: the older rules-led path is blocked there; Necrobinder's Eradicate; Underworld and Wisp are unmarked in act 2 here, so the Skip is the model's only rival).
        string[] oneStrike = [.. Starter];
        (string, int)[] xOffer = [("CARD.ERADICATE", 0), ("CARD.UNDERWORLD", 0), ("CARD.WISP", 0)];
        Played chem = Play(oneStrike, ["RELIC.CHEMICAL_X"], xOffer, [0.2, 0.1, 0.15], 0.6, 2, 24, 1);
        Played noChem = Play(oneStrike, [], xOffer, [0.2, 0.1, 0.15], 0.6, 2, 24, 1);
        Console.WriteLine($"info Chemical X + Eradicate vs Skip: before {Show(chem.Before, chem.Rules)}; after {Show(chem.After, chem.Rules)}; row {chem.Rules[0].State} pair={chem.Rules[0].RelicPair}; " +
                          $"without the relic {Show(noChem.After, noChem.Rules)}");
        Check("chemical x: with the relic an X-cost card leads at 2 bars over a model Skip; without it the Skip stands",
            chem.Before.Suggestion is { Card: -1 } && chem.After.Suggestion is { Card: 0, Bars: 2, RulesLed: true, Path: PickMarks.PathOwnerRule } &&
            chem.Rules[0].RelicPair == "RELIC.CHEMICAL_X" && noChem.After.Suggestion is { Card: -1 } && noChem.Rules[0].RelicPair == null);

        // ---- The composition rules on hand-built rows (every call given; the rows are green with a pairing or plain).
        CardReasons Paired(string n) => new(n, ["Ice Cream"], [], PickState.PaysOff) { RelicPair = "RELIC.ICE_CREAM" };
        CardReasons Plain(string n) => new(n, [], []);
        (string, int)[] abc = [("A", 0), ("B", 0), ("C", 0)];
        List<(string, int)> deckAbc = [("S", 0)];
        Marked Go(double[] take, double skip, IReadOnlyList<CardReasons> rows, params int[] barred)
        {
            int best = Array.IndexOf(take, take.Max());
            PickCall call = new(take, skip, take[best] >= 0.65 ? best : -1, take[best] < 0.65 && skip >= 0.55);
            Dictionary<int, string> why = barred.ToDictionary(i => i, _ => CardJudge.WhyCopies);
            return PickMarks.Compose(_model, true, "NECROBINDER", 0, 2, 20, deckAbc, abc, rows, true, barred.ToHashSet(), false, 0, why, call);
        }
        Marked two = Go([0.30, 0.40, 0.45], 0.1, [Paired("A"), Paired("B"), Plain("C")]);
        Check("relic-pairing rule: two paired cards under a 1-bar model guess: the one the model rates higher (B, 0.40 over 0.30) leads at 2 bars",
            two.Suggestion is { Card: 1, Bars: 2, RulesLed: true, Path: PickMarks.PathOwnerRule, ModelCard: 2, ModelBars: 1 });
        Marked pairedBarred = Go([0.30, 0.40, 0.45], 0.1, [Paired("A"), Paired("B"), Plain("C")], 1);
        Marked allPairedBarred = Go([0.30, 0.40, 0.45], 0.1, [Paired("A"), Paired("B"), Plain("C")], 0, 1);
        Check("relic-pairing rule: a paired card that is barred never leads (A leads when B is barred; with both barred the model's card stands)",
            pairedBarred.Suggestion is { Card: 0, Bars: 2, Path: PickMarks.PathOwnerRule } &&
            allPairedBarred.Suggestion is { Card: 2, Bars: 1, Path: PickMarks.PathBarredFallback });
        Marked sure = Go([0.30, 0.40, 0.70], 0.1, [Paired("A"), Paired("B"), Plain("C")]);
        Check("relic-pairing rule: the model's 3-bar pick of another card stands over a pairing, path model",
            sure.Suggestion is { Card: 2, Bars: 3, RulesLed: false, Path: PickMarks.PathModel, ModelCard: 2, ModelBars: 3 });
        Marked pairedPick = Go([0.30, 0.55, 0.20], 0.1, [Paired("A"), Paired("B"), Plain("C")]);
        Check("relic-pairing rule: when the model's own 2-bar pick is the paired card, the model stands (nothing to override)",
            pairedPick.Suggestion is { Card: 1, Bars: 2, RulesLed: false, Path: PickMarks.PathModel });
        Marked overSkip = Go([0.2, 0.1, 0.15], 0.6, [Plain("A"), Paired("B"), Plain("C")]);
        Check("relic-pairing rule: a paired card leads over the model's sure Skip too (Skip stops at 2 bars, it is never sure)",
            overSkip.Suggestion is { Card: 1, Bars: 2, RulesLed: true, ModelCard: -1, ModelBars: 2 });
        Marked fallbackLow = Go([0.30, 0.60, 0.70], 0.1, [Plain("A"), Plain("B"), Plain("C")], 2);
        Marked fallbackLower = Go([0.2, 0.3, 0.70], 0.1, [Plain("A"), Plain("B"), Plain("C")], 2);
        Check("fallback: a barred sure pick gives way to the next card at its own score (0.60: 2 bars; 0.30: 1 bar), never 3",
            fallbackLow.Suggestion is { Card: 1, Bars: 2, Path: PickMarks.PathBarredFallback, ModelCard: 2, ModelBars: 3, Trigger: "barred.copies" } &&
            fallbackLower.Suggestion is { Card: 1, Bars: 1, Path: PickMarks.PathBarredFallback });
        Marked allBarred = Go([0.30, 0.40, 0.70], 0.1, [Plain("A"), Plain("B"), Plain("C")], 0, 1, 2);
        Check("fallback: every offered card barred is Skip at 1 bar by the existing Skip rule",
            allBarred.Suggestion is { Card: -1, Bars: 1, Path: PickMarks.PathBarredFallback });
        Marked noBars = Go([0.30, 0.40, 0.70], 0.1, [Plain("A"), Plain("B"), Plain("C")]);
        Check("log: an unchanged model call says path model, its own pick and bars, and no barred cards",
            noBars.Suggestion is { Path: PickMarks.PathModel, ModelCard: 2, ModelBars: 3, Trigger: null } && noBars.Suggestion.BarredWhy!.Count == 0);

        Rules.Use(null);
        return ok;
    }
}
