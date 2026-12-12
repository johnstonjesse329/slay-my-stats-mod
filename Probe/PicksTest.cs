using System.IO.Compression;
using System.Net;
using System.Text;
using SlayMyStats.SlayMyStatsCode;
using Rules = SlayMyStats.SlayMyStatsCode.Advice;

namespace SlayMyStats.Probe;

/// <summary>Self-test of the downloaded pick model: its store (<see cref="PickStore"/>) and how its marks are
/// put together with the rules' (<see cref="PickMarks"/>). Part of "advice". Needs no game or network.</summary>
public static class PicksTest
{
    /// <summary>One tree per forest: the card tree gives +2 to a card that fits the deck's plan (shiv) and -2 to one
    /// that doesn't; the skip tree says skip when no card is likely. Gate n and share set per test.</summary>
    private static string Model(object built, double pickShare, double pickN, double skipShare, double skipN,
        string extra = "", int v = 1) => """
        {"v":@V,"built":@BUILT,@EXTRA"features":["act","fits"],"skipFeatures":["pmax"],"chars":["SILENT"],"generic":[],
         "basic":1,"rare":4,
         "cards":{"S":[1,1,1,3,[],[]],"BD":[2,2,1,3,["shiv"],[]],"ACC":[3,3,1,3,[],["shiv"]],"A":[1,2,1,3,["shiv"],[]],
                  "B":[1,2,1,3,[],[]]},
         "prior":{"m":8,"base":0.2,"tables":{"p_card":{},"p_card_act":{},"p_card_fit":{}}},
         "card":{"base":0,"trees":[[[1,0.5,1,2],[-1,-2,0,0],[-1,2,0,0]]]},
         "skip":{"base":0,"trees":[[[0,0.5,1,2],[-1,2,0,0],[-1,-2,0,0]]]},
         "sure":{"pick":0.65,"skip":0.55},
         "gate":{"SILENT":{"pick":[@PN,@PS],"skip":[@SN,@SS]}}}
        """.Replace("@V", v.ToString()).Replace("@BUILT", built.ToString()).Replace("@EXTRA", extra)
            .Replace("@PN", pickN.ToString()).Replace("@PS", pickShare.ToString()).Replace("@SN", skipN.ToString()).Replace("@SS", skipShare.ToString());

    private static byte[] Zip(string text)
    {
        MemoryStream into = new();
        using (GZipStream zip = new(into, CompressionLevel.Fastest, leaveOpen: true))
            zip.Write(Encoding.UTF8.GetBytes(text));
        return into.ToArray();
    }

    /// <summary>A stand-in for the site: answers the picks file with what <see cref="Body"/> holds.</summary>
    private sealed class Site : HttpMessageHandler
    {
        public byte[] Body = [];
        public string Etag = "\"a\"";
        public string? Asked;
        public int Status = 200;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken stop)
        {
            Asked = request.Headers.IfNoneMatch.FirstOrDefault()?.ToString();
            HttpResponseMessage answer = Asked == Etag && Status == 200 ? new(HttpStatusCode.NotModified)
                : new((HttpStatusCode)Status) { Content = new ByteArrayContent(Body) };
            answer.Headers.ETag = new(Etag);
            return Task.FromResult(answer);
        }
    }

    public static bool SelfTest(Action<string, bool> check)
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            check(what, passed);
            ok &= passed;
        }

        // The store.
        string root = Directory.CreateTempSubdirectory("smst-picks").FullName;
        List<string> log = [];
        long Built(PickStore s) => s.Current?.Built ?? -1;
        PickStore Store(string folder, byte[]? shipped) =>
            new(folder, name => name == "picks.json.gz" ? shipped : null, log.Add);
        void Cache(string folder, byte[] bytes)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, "picks.json.gz"), bytes);
        }
        byte[] Good(long built) => Zip(Model(built, 0.7, 30, 0.7, 30));

        PickStore none = Store(Path.Combine(root, "none"), null);
        none.Load();
        Check("picks store: nothing shipped or downloaded is no model", none.Current == null);
        Check("picks store: a date string for built reads as the oldest, 0",
            PickStore.Read(Zip(Model("\"2026-12-03\"", 0.7, 30, 0.7, 30)))?.Built == 0);
        Check("picks store: the bar and screens default when the file leaves them out, and are read when it gives them",
            PickStore.Read(Zip(Model(5, 0.7, 30, 0.7, 30))) is { Bar: PickModel.DefaultBar, MinScreens: PickModel.DefaultMinScreens } &&
            PickStore.Read(Zip(Model(5, 0.7, 30, 0.7, 30, "\"bar\":0.8,\"minScreens\":50,"))) is { Bar: 0.8, MinScreens: 50 });

        string older = Path.Combine(root, "older");
        Cache(older, Good(50));
        PickStore s1 = Store(older, Good(100));
        s1.Load();
        Check("picks store: a seed newer than the cached copy wins", Built(s1) == 100);
        string newer = Path.Combine(root, "newer");
        Cache(newer, Good(200));
        PickStore s2 = Store(newer, Good(100));
        s2.Load();
        Check("picks store: a cached copy newer than the seed wins", Built(s2) == 200);
        string bad = Path.Combine(root, "bad");
        Cache(bad, Encoding.UTF8.GetBytes("not a model"));
        PickStore s3 = Store(bad, Good(100));
        s3.Load();
        Check("picks store: a damaged cached copy is ignored, the seed is used", Built(s3) == 100);
        string other = Path.Combine(root, "other");
        Cache(other, Zip(Model(900, 0.7, 30, 0.7, 30, v: 2)));
        PickStore s4 = Store(other, Good(100));
        s4.Load();
        Check("picks store: a cached copy of another version is ignored", Built(s4) == 100);

        // Refresh, the ETag, and what a bad download may not do.
        string folder = Path.Combine(root, "net");
        Site site = new() { Body = Good(300) };
        using HttpClient http = new(site);
        Uri url = new("http://site.invalid/mod/v1/picks.json.gz");
        PickStore store = Store(folder, Good(100));
        store.Load();
        store.Refresh(url, http).GetAwaiter().GetResult();
        Check("picks refresh: a newer download is used and kept with its ETag", Built(store) == 300 &&
            File.ReadAllText(Path.Combine(folder, "picks.etag")) == "\"a\"");
        store.Refresh(url, http).GetAwaiter().GetResult();
        Check("picks refresh: asked with the ETag, answered 304, the model stays", site.Asked == "\"a\"" && Built(store) == 300);
        void Stays(string what)
        {
            store.Refresh(url, http).GetAwaiter().GetResult();
            Check(what, Built(store) == 300 && PickStore.Read(File.ReadAllBytes(Path.Combine(folder, "picks.json.gz")))?.Built == 300 &&
                File.ReadAllText(Path.Combine(folder, "picks.etag")) == "\"a\"" && !Directory.GetFiles(folder, "*.tmp").Any());
        }
        site.Etag = "\"b\"";
        site.Body = Encoding.UTF8.GetBytes("<html>nope</html>");
        Stays("picks refresh: a damaged download never replaces the good copy");
        site.Body = Zip(Model(400, 0.7, 30, 0.7, 30, v: 2));
        Stays("picks refresh: a download of another version never replaces the good copy");
        site.Body = Good(400);
        site.Status = 500;
        Stays("picks refresh: a server error leaves the good copy");
        site.Status = 200;
        site.Body = new byte[PackStore.MaxDownload + 1];
        Stays("picks refresh: a too big download is refused");

        // Putting the rules' marks and the model's together. Deck of shiv cards: A fits the plan (a sure pick), B does not.
        PickModel Parse(double share, double n, double skipShare, double skipN) =>
            PickStore.Read(Zip(Model(5, share, n, skipShare, skipN)))!;
        PickModel on = Parse(0.7, 30, 0.7, 30), fewScreens = Parse(0.7, 10, 0.7, 10), lowShare = Parse(0.5, 30, 0.5, 30);
        List<(string, int)> shivDeck = [("S", 0), ("BD", 0), ("ACC", 0)], plainDeck = [("S", 0)];
        List<(string, int)> offer = [("A", 0), ("B", 0)];
        CardReasons Plain(string n) => new(n, [], []);
        CardReasons R(string n, PickState st, params string[] solves) => new(n, st == PickState.PaysOff ? ["x"] : [], solves, st);
        Marked Go(PickModel? m, bool combat, int act, List<(string, int)> deck, params CardReasons[] rules) =>
            PickMarks.Compose(m, combat, "SILENT", 0, act, 5, deck, offer, rules, oneKind: true);
        string States(Marked m) => string.Join(",", m.Cards.Select(c => c.State));

        Marked m1 = Go(on, true, 2, shivDeck, Plain("A"), Plain("B"));
        Check("marks: the model's sure pick is green when its gate is on, with no line of its own to say",
            States(m1) == "Data,Plain" && m1.Cards[0].Green && m1.Cards[0].Detail == null && !m1.Skip && m1.Overridden == 0);
        Marked lean = Go(on, true, 2, shivDeck, new CardReasons("A", [], [], PickState.BarelyFed, PickReasons.DiscardOne) { Lean = true }, Plain("B"));
        Check("marks: the model's sure pick of a Sly card with too few discard sources is shown at 2 bars, not green, with the rules' line",
            lean.Suggestion is { Card: 0, Bars: 2 } && !lean.Cards[0].Green && lean.Cards[0].State == PickState.BarelyFed &&
            lean.Cards[0].Detail == PickReasons.DiscardOne);
        Marked arrowCapped = Go(on, true, 2, shivDeck, new CardReasons("A", [], [], PickState.Plain, "3 cards that Shoot in your deck already") { Lean = true }, Plain("B"));
        Check("marks: the model's sure pick of a capped Arrow card is shown at 2 bars, never 3, with the cap line",
            arrowCapped.Suggestion is { Card: 0, Bars: 2 } && !arrowCapped.Cards[0].Green && arrowCapped.Cards[0].Detail == "3 cards that Shoot in your deck already");
        Marked payoffCapped = Go(on, true, 2, shivDeck, new CardReasons("A", [], [], PickState.Plain, "2 Melody damage payoffs in your deck already") { Lean = true }, Plain("B"));
        Check("marks: the model's sure pick of a payoff-capped Melody card is shown at 2 bars, never 3, with the cap line",
            payoffCapped.Suggestion is { Card: 0, Bars: 2 } && !payoffCapped.Cards[0].Green && payoffCapped.Cards[0].Detail == "2 Melody damage payoffs in your deck already");
        Marked m2 = Go(on, true, 2, shivDeck, Plain("A"), R("B", PickState.PaysOff));
        Check("marks: a rule green is put away, the data green stays",
            States(m2) == "Data,Plain" && m2.Cards[1].With.Count == 0);
        Marked m3 = Go(on, true, 2, shivDeck, R("A", PickState.PaysOff), Plain("B"));
        Check("marks: a data green keeps the rule's line when the rule was green",
            m3.Cards[0].State == PickState.Data && PickReasons.Words(m3.Cards) == "[gold]A[/gold]: synergizes with x");
        Marked m4 = Go(on, true, 2, shivDeck, R("A", PickState.Speculative), Plain("B"));
        Marked m5 = Go(on, true, 2, shivDeck, R("A", PickState.TooLate), Plain("B"));
        Check("marks: data green over a yellow rule keeps its line and is counted; over a red it has no line and is counted",
            m4.Cards[0].State == PickState.Data && m4.Cards[0].Detail == PickReasons.LineText(R("A", PickState.Speculative)) &&
            m4.Cards[0].Detail != null && m4.Overridden == 1 && m5.Cards[0].State == PickState.Data &&
            m5.Cards[0].Detail == null && m5.Overridden == 1);
        Marked m6 = Go(fewScreens, true, 1, shivDeck, Plain("A"), R("B", PickState.Need, SolveLists.Multi));
        Marked m7 = Go(fewScreens, true, 2, shivDeck, Plain("A"), R("B", PickState.Need, SolveLists.Multi));
        Check("marks: gate off (too few screens) gives no data green; the multi need stays green in any act (the rules decide when it is open)",
            States(m6) == "Plain,Need" && States(m7) == "Plain,Need");
        Check("marks: gate off (share under the bar) gives no data green",
            States(Go(lowShare, true, 2, shivDeck, Plain("A"), Plain("B"))) == "Plain,Plain");
        Check("marks: other rule greens (Strong, ThinStrong, a Need that is not multi) lose green with a model",
            States(Go(fewScreens, true, 1, shivDeck, R("A", PickState.Strong), R("B", PickState.Need, "block"))) == "Plain,Plain");
        Check("marks: yellow and red stay as they were",
            States(Go(fewScreens, true, 2, shivDeck, R("A", PickState.Speculative), R("B", PickState.TooLate))) == "Speculative,TooLate");
        Marked s1m = Go(on, true, 2, plainDeck, Plain("A"), Plain("B"));
        Check("marks: a sure skip with its gate on suggests Skip, and does it in Act 1 too",
            s1m.Skip && Go(on, true, 1, plainDeck, Plain("A"), Plain("B")).Skip);
        Check("marks: a sure skip with its gate off does not; a model's skip replaces SkipIsGood",
            !Go(fewScreens, true, 2, plainDeck, Plain("A"), Plain("B")).Skip &&
            !Go(on, true, 2, shivDeck, Plain("A"), Plain("B")).Skip && PickReasons.SkipIsGood(2, [Plain("A"), Plain("B")]));
        Marked shop = Go(on, false, 2, shivDeck, R("A", PickState.PaysOff), R("B", PickState.Need, SolveLists.Multi));
        Check("marks: a screen that isn't a combat reward gets no data call and no suggestion, and keeps the rules' greens",
            shop.Suggestion == null && States(shop) == States(Go(null, false, 2, shivDeck, R("A", PickState.PaysOff), R("B", PickState.Need, SolveLists.Multi))) &&
            States(shop) == "Plain,Need" && !shop.Skip && !Go(on, false, 2, plainDeck, Plain("A"), Plain("B")).Skip &&
            States(Go(on, false, 1, shivDeck, R("A", PickState.PaysOff), R("B", PickState.Need, SolveLists.Multi)))
                == States(Go(null, false, 1, shivDeck, R("A", PickState.PaysOff), R("B", PickState.Need, SolveLists.Multi))));
        Marked none1 = Go(null, true, 2, shivDeck, R("A", PickState.PaysOff), Plain("B"));
        Marked none2 = Go(null, true, 2, shivDeck, Plain("A"), Plain("B"));
        Check("marks: with no model the rules and SkipIsGood are exactly as before",
            States(none1) == "PaysOff,Plain" && !none1.Skip && none2.Skip &&
            States(Go(null, true, 2, shivDeck, R("A", PickState.PaysOff), R("B", PickState.BarelyFed))) == "PaysOff,Plain");

        // The one suggestion per combat reward screen.
        PickModel Tiered(double share, double n, string tiers) =>
            PickStore.Read(Zip(Model(7, share, n, share, n, extra: tiers)))!;
        PickModel strict = Tiered(0.7, 30, "\"tiers\":{\"likely\":0.9},"), strictOff = Tiered(0.7, 10, "\"tiers\":{\"likely\":0.9},");
        Suggestion? g1 = m1.Suggestion, g2 = s1m.Suggestion;
        Check("suggest: a sure pick (gate on) is that card with 3 bars and the numbers behind it",
            g1 is { Card: 0, Bars: 3, ModelBuilt: 5 } && g1.Take.Count == 2 && g1.Take[0] > g1.Take[1] && g1.Confidence == g1.Take[0]);
        Check("suggest: a sure skip (gate on) is Skip, capped at 2 bars: Skip never shows as sure",
            g2 is { Card: -1, Bars: PickMarks.MaxSkipBars } && PickMarks.MaxSkipBars == 2 && g2.Confidence == g2.Skip);
        Marked guessCard = Go(fewScreens, true, 2, shivDeck, Plain("A"), Plain("B"));
        Marked guessSkip = Go(fewScreens, true, 2, plainDeck, Plain("A"), Plain("B"));
        Check("suggest: gate off, the best guess is still given (2 bars with the default cut 0.5), no green",
            guessCard.Suggestion is { Card: 0, Bars: 2 } && guessSkip.Suggestion is { Card: -1, Bars: 2 } &&
            States(guessCard) == "Plain,Plain" && !guessCard.Skip && !guessSkip.Skip);
        Check("suggest: tiers.likely moves the cut (0.9: the same guesses get 1 bar)",
            Go(strictOff, true, 2, shivDeck, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 1 } &&
            Go(strictOff, true, 2, plainDeck, Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 1 } &&
            Go(strict, true, 2, shivDeck, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 3 });
        Check("suggest: the cut is 0.5 when the file has no tiers", on.Likely == 0.5 && strict.Likely == 0.9);
        // Below the sure tier, Skip must beat the best card by the margin (default 0.15; here skip 0.88 vs card 0.12).
        PickModel wide = Tiered(0.7, 10, "\"skipMargin\":0.9,");
        Marked wideSkip = Go(wide, true, 2, plainDeck, Plain("A"), Plain("B"));
        Check("suggest: Skip needs the margin: 0.15 by default (kept on the call), a wider file margin turns the same screen into the best card",
            on.SkipMargin == 0.15 && guessSkip.Suggestion is { Card: -1, SkipMargin: 0.15 } &&
            wideSkip.Suggestion is { Card: 0 } && wideSkip.Suggestion.Confidence == wideSkip.Suggestion.Take[0]);
        Check("suggest: no model, or not a combat reward, gives none",
            none1.Suggestion == null && shop.Suggestion == null);
        // The next check is about the rules before the bar caps (SkipMinChance, PaysOffMaxBars): caps explicitly off, caps-on result after it.
        Rules.Use(AdviceCaps.Off());
        Marked oneBar = Go(strictOff, true, 1, shivDeck, Plain("A"), R("B", PickState.Need, SolveLists.Multi));
        Marked oneBarGreen = Go(strictOff, true, 2, shivDeck, Plain("A"), R("B", PickState.PaysOff));
        Marked oneBarBarred = PickMarks.Compose(strictOff, true, "SILENT", 0, 2, 5, shivDeck, offer,
            [Plain("A"), R("B", PickState.PaysOff)], oneKind: true, new HashSet<int> { 1 });
        Check("suggest: with no clear pick (1 bar) a card the rules mark green becomes the suggestion at 2 bars, rules-led; a barred green does not count; with no green the 1-bar suggestion stays",
            oneBar.Suggestion is { Card: 1, Bars: 2, RulesLed: true } && States(oneBar) == "Plain,Need" && !oneBar.Skip &&
            oneBarGreen.Suggestion is { Card: 1, Bars: 2, RulesLed: true } && States(oneBarGreen) == "Plain,PaysOff" &&
            oneBarGreen.Suggestion.Confidence == oneBarGreen.Suggestion.Take[1] &&
            oneBarBarred.Suggestion is { Bars: 1, RulesLed: false } &&
            Go(strictOff, true, 2, shivDeck, Plain("A"), R("B", PickState.Speculative)).Suggestion is { Bars: 1, RulesLed: false } &&
            Go(strictOff, true, 2, shivDeck, R("A", PickState.Strong), R("B", PickState.Strong)).Suggestion is { RulesLed: true, Card: var ledCard } ledBoth &&
            ledBoth.Take[ledCard] == ledBoth.Take.Max());
        Rules.Use(null);
        Marked oneBarGreenCaps = Go(strictOff, true, 2, shivDeck, Plain("A"), R("B", PickState.PaysOff));
        Check("suggest (caps on): the same screen with a pays-off green keeps the suggestion (card 1, rules-led) but shows at most PaysOffMaxBars (1) bar; a Need green keeps 2 bars",
            PickMarks.PaysOffMaxBars == 1 && oneBarGreenCaps.Suggestion is { Card: 1, Bars: 1, RulesLed: true } &&
            Go(strictOff, true, 1, shivDeck, Plain("A"), R("B", PickState.Need, SolveLists.Multi)).Suggestion is { Card: 1, Bars: 2, RulesLed: true });
        Marked guessA = Go(fewScreens, true, 2, shivDeck, Plain("A"), Plain("B"));
        Check("suggest: a best-guess card (2 bars) gives way to a card filling an open all-enemy need, not to another green; a sure pick (3 bars) stays",
            guessA.Suggestion is { Card: 0, Bars: 2 } &&
            Go(fewScreens, true, 2, shivDeck, Plain("A"), R("B", PickState.Need, SolveLists.Multi)).Suggestion is { Card: 1, Bars: 2, RulesLed: true } &&
            Go(fewScreens, true, 2, shivDeck, Plain("A"), R("B", PickState.Strong)).Suggestion is { Card: 0, RulesLed: false } &&
            Go(on, true, 2, shivDeck, Plain("A"), R("B", PickState.Need, SolveLists.Multi)).Suggestion is { Card: 0, Bars: 3 });
        Marked skipGreen = Go(fewScreens, true, 2, plainDeck, Plain("A"), R("B", PickState.Strong));
        Check("suggest: a Skip suggestion gives way to a card the rules mark green (rules-led, 2 bars); with no green it stays",
            guessSkip.Suggestion is { Card: -1, RulesLed: false } && skipGreen.Suggestion is { Card: 1, Bars: 2, RulesLed: true } &&
            States(skipGreen) == "Plain,Strong" && !skipGreen.Skip);
        string[] ledTip = SuggestionWords.Lines(skipGreen.Suggestion!, n => $"[b{n}]", [Plain("Arrow"), new CardReasons("Brick", [], [], PickState.Strong, "why")], [])
            .Split((char)10);
        Check("tip rows: a rules-led suggestion has no winning-runs sentence; its row is 2 bars, the name and the rules' reason",
            ledTip.Length == 3 && ledTip[0] == "[b2] [gold]Brick[/gold]: why" && ledTip[1].EndsWith("[gold]Arrow[/gold]") && ledTip[2].EndsWith("Skip"));

        // Deck-size Skip: at the size cap a 2-bar pick and a pairing-only rules green lose to Skip at 2 bars.
        Marked Big(PickModel? m, List<(string, int)> deck, bool size, params CardReasons[] rules) =>
            PickMarks.Compose(m, true, "SILENT", 0, 2, 5, deck, offer, rules, oneKind: true, sizeSkip: size);
        Marked sizeCard = Big(fewScreens, shivDeck, true, Plain("A"), Plain("B"));
        Check("size skip: at the cap a 2-bar model pick gives way to Skip at 2 bars and the call records the rule; below the cap it stays",
            sizeCard.Suggestion is { Card: -1, Bars: 2, Rule: "size-skip", RulesLed: false } && sizeCard.Suggestion.Confidence == sizeCard.Suggestion.Skip &&
            Big(fewScreens, shivDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 2, Rule: null });
        Check("size skip: a sure pick (3 bars) survives the cap, and so does a 2-bar pick whose row fills a live need",
            Big(on, shivDeck, true, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 3, Rule: null } &&
            Big(fewScreens, shivDeck, true, R("A", PickState.Need, "block"), Plain("B")).Suggestion is { Card: 0, Bars: 2, Rule: null });
        Marked sizeNeedElse = Big(fewScreens, shivDeck, true, Plain("A"), R("B", PickState.Need, "block"));
        Check("size skip: a card that fills a live need (or is strong) still leads over the Skip",
            sizeNeedElse.Suggestion is { Card: 1, Bars: 2, RulesLed: true } &&
            Big(fewScreens, plainDeck, true, Plain("A"), R("B", PickState.Strong)).Suggestion is { Card: 1, Bars: 2, RulesLed: true });
        // Caps explicitly off for this check (it is about the size rule, not the bar caps); caps-on result after it.
        Rules.Use(AdviceCaps.Off());
        Marked pairSkipBelow = Big(fewScreens, plainDeck, false, Plain("A"), R("B", PickState.PaysOff)),
            pairSkipAt = Big(fewScreens, plainDeck, true, Plain("A"), R("B", PickState.PaysOff));
        Check("size skip: Skip suggested (skip 0.88 vs card 0.12) and a pairing-only green: below the cap the green replaces Skip as before, at the cap Skip stays at 2 bars",
            pairSkipBelow.Suggestion is { Card: 1, Bars: 2, RulesLed: true, Rule: null } &&
            pairSkipAt.Suggestion is { Card: -1, Bars: 2, Rule: "size-skip", RulesLed: false } && States(pairSkipAt) == "Plain,Plain");
        Rules.Use(null);
        Check("size skip (caps on): the pairing-only green that replaces Skip below the cap shows 1 bar (PaysOffMaxBars); at the cap Skip is the size rule's and keeps 2 bars (SkipMinChance does not apply to it)",
            Big(fewScreens, plainDeck, false, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: 1, Bars: 1, RulesLed: true, Rule: null } &&
            Big(fewScreens, plainDeck, true, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: -1, Bars: 2, Rule: "size-skip" });
        Marked pairNoClear = Big(strictOff, shivDeck, true, Plain("A"), R("B", PickState.PaysOff));
        Check("size skip: with no clear pick (1 bar) a pairing-only green gives way to Skip at 2 bars at the cap; a Skip already suggested at 2 bars stays one",
            pairNoClear.Suggestion is { Card: -1, Bars: 2, Rule: "size-skip" } &&
            Big(strictOff, shivDeck, false, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: 1, RulesLed: true } &&
            Big(fewScreens, plainDeck, true, Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 2, Rule: null });
        Check("size skip: with no model, or off a combat reward, it does nothing",
            Big(null, shivDeck, true, Plain("A"), Plain("B")).Suggestion == null &&
            PickMarks.Compose(fewScreens, false, "SILENT", 0, 2, 5, shivDeck, offer, [Plain("A"), Plain("B")], oneKind: true, sizeSkip: true).Suggestion == null);

        Suggestion SgB(int card, int nBars) => new(card, nBars, 0.6, [0.6, 0.2], 0.1, 5);
        // Glow only when sure: a 2-bar guess and a 2-bar Skip light nothing; 3 bars is green.
        Suggestion two2 = SgB(0, 2), three3 = SgB(0, 3), skip2 = SgB(-1, 2), skip3 = SgB(-1, 3);
        Check("glow: a 3-bar card is the one glow; a 2-bar or 1-bar card, and any other card, glows nothing",
            PickMarks.Glows(three3, 0) && !PickMarks.Glows(three3, 1) && !PickMarks.Glows(two2, 0) && !PickMarks.Glows(SgB(0, 1), 0) &&
            !PickMarks.Glows(skip2, 0));
        Check("glow: the Skip button is lit only for a 3-bar Skip (none exists today); a 2-bar Skip and any card suggestion leave it alone",
            !PickMarks.SkipGlows(skip2) && PickMarks.SkipGlows(skip3) && !PickMarks.SkipGlows(three3) && !PickMarks.SkipGlows(two2) &&
            PickMarks.MaxSkipBars == 2);

        // Act reading in the tip, on screens that are not a sure call (draft wording).
        Func<string, string?> vbars = v => $"[{v}]";
        ActRead Read(string speed, string held, int fights = 5, double sg = 1, double hg = 1, string? rs = null, string? rh = null) =>
            new(fights, speed, held, sg, hg, rs, rh);
        List<string> Act(int nBars, bool avail, ActRead? r) => ActReadingTip.Lines(nBars, avail, r, vbars);
        const string Hd = "[table=3][cell=4][/cell][cell][right]Dmg taken[/right][/cell][cell][right]Turns[/right][/cell]";
        string ActRow(string a, string b) => $"[cell=4]This act[/cell][cell][right]{a}[/right][/cell][cell][right]{b}[/right][/cell]";
        string LastRow(string a, string b) => $"[cell=4]Last 3 fights[/cell][cell][right]{a}[/right][/cell][cell][right]{b}[/right][/cell]";
        Check("act tip: the block is the top-bar table's header, a This act row (Dmg taken then Turns) and a Last 3 fights row",
            ActReadingTip.RecentFights == 3 &&
            ActReadingTip.Block(Read("ahead", "behind", 5, 1, 1, "meeting", "ahead"), vbars) ==
                Hd + ActRow("[behind]", "[ahead]") + LastRow("[ahead]", "[meeting]") + "[/table]");
        Check("act tip: no last-3 reading omits that row; no act fight shows dashes, bars from the first fight as the top bar in the act row, last row kept",
            ActReadingTip.Block(Read("ahead", "behind"), vbars) == Hd + ActRow("[behind]", "[ahead]") + "[/table]" &&
            ActReadingTip.Block(Read("behind", "behind", 0, 1, 1, "ahead", "meeting"), vbars) ==
                Hd + ActRow("–", "–") + LastRow("[meeting]", "[ahead]") + "[/table]" &&
            ActReadingTip.Block(Read("behind", "ahead", 2), vbars) == Hd + ActRow("[ahead]", "[behind]") + "[/table]" &&
            ActReadingTip.Block(null, vbars) == Hd + ActRow("–", "–") + "[/table]");
        Check("act tip: act Turns behind alone nudges damage; act Dmg taken behind alone nudges Block; both behind names the worse (speed on a tie)",
            Act(1, true, Read("behind", "meeting"))[1] == "Fights are running long: damage first." &&
            Act(2, true, Read("ahead", "behind"))[1] == "Losing more HP than winners: Block first." &&
            Act(2, true, Read("behind", "behind", 5, 0.5, 0.9))[1] == "Fights are running long: damage first." &&
            Act(2, true, Read("behind", "behind", 5, 0.9, 0.5))[1] == "Losing more HP than winners: Block first." &&
            Act(2, true, Read("behind", "behind", 5, 0.7, 0.7))[1] == "Fights are running long: damage first." &&
            Act(2, true, Read("ahead", "meeting")).Count == 1 && Act(2, true, Read("behind", "behind")).Count == 2);
        Check("act tip: the last 3 fights clear a side (no nudge for it), never start one",
            Act(2, true, Read("behind", "meeting", 5, 1, 1, "meeting", "meeting")).Count == 1 &&
            Act(2, true, Read("behind", "meeting", 5, 1, 1, "behind", "meeting")).Count == 2 &&
            Act(2, true, Read("meeting", "meeting", 5, 1, 1, "behind", "behind")).Count == 1 &&
            Act(2, true, Read("behind", "behind", 5, 0.5, 0.9, "behind", "ahead"))[1] == "Fights are running long: damage first." &&
            Act(2, true, Read("behind", "behind", 5, 0.5, 0.9, "ahead", "meeting")).Count == 1 &&
            Act(2, true, Read("behind", "behind", 5, 0.9, 0.5, "meeting", "behind"))[1] == "Losing more HP than winners: Block first.");
        Check("act tip: act Turns behind + last 3 Turns behind nudges damage; act Dmg taken behind + last 3 Dmg taken level gives none; last 3 clears Dmg taken of two behind sides: damage nudge",
            Act(2, true, Read("behind", "meeting", 5, 1, 1, "behind", "behind"))[1] == "Fights are running long: damage first." &&
            Act(2, true, Read("meeting", "behind", 5, 1, 1, "behind", "meeting")).Count == 1 &&
            Act(2, true, Read("behind", "behind", 5, 0.9, 0.5, "behind", "meeting"))[1] == "Fights are running long: damage first.");
        Check("act tip: under 3 act fights gives dashes and no nudge, never borrowing another act",
            Act(2, true, Read("behind", "behind", 2)).Count == 1 && Act(0, true, null).Count == 1 &&
            Act(0, true, null)[0].Contains("–"));
        Check("act tip: none on a 3-bar screen, and none without a stats file",
            Act(3, true, Read("behind", "behind")).Count == 0 && Act(3, true, null).Count == 0 &&
            Act(2, false, Read("behind", "behind")).Count == 0 && Act(0, false, null).Count == 0);
        Check("act tip: without the bars image the verdict word stands in",
            ActReadingTip.Lines(2, true, Read("ahead", "behind"), _ => null)[0].Contains("[right]behind[/right]"));
        Check("act tip: the three verdict names are the ruler's",
            Ruler.Ahead == "ahead" && Ruler.Meeting == "meeting" && Ruler.Behind == "behind" && Ruler.ActMin == 3);

        // The rising bar: from the second half of Act 2 only a sure card or a Skip is suggested; a 2-bar card drops to 1 bar.
        Check("late bar: stages by act and the place in the act's map rows; unknown rows in Act 2 are stage 0",
            LateBar.Stage(1, 12, 15) == 0 && LateBar.Stage(2, 0, 16) == 0 && LateBar.Stage(2, 7, 16) == 0 &&
            LateBar.Stage(2, 8, 16) == 1 && LateBar.Stage(2, 15, 16) == 1 && LateBar.Stage(3, 0, 16) == 2 && LateBar.Stage(2, 9, 0) == 0);
        List<(string, int)> bigDeck = [.. shivDeck, .. Enumerable.Repeat(("S", 0), 22)];
        Check("late bar: the size guide is 25 cards in Act 2 (the test deck holds 25), and the flag is on in the built-in file",
            bigDeck.Count == 25 && PickReasons.SkipDeckSize(2) == 25 && LateBar.Enabled &&
            LateBar.Effective(1, 2, 24) == 1 && LateBar.Effective(1, 2, 25) == 2 && LateBar.Effective(2, 3, 5) == 2 && LateBar.Effective(0, 2, 40) == 0);
        Marked Late(PickModel? m, int stage, List<(string, int)> deck, bool size, params CardReasons[] rules) =>
            PickMarks.Compose(m, true, "SILENT", 0, stage == 2 ? 3 : 2, 5, deck, offer, rules, oneKind: true, sizeSkip: size, stage: stage);
        string Key(Marked m) => m.Suggestion is not { } g ? "none" : $"{g.Card}/{g.Bars}/{g.Rule}/{g.RulesLed}/{m.Skip}/{States(m)}";
        Check("late bar: a model-only 2-bar guess drops to 1 bar at stages 1 and 2, keeps its card, is not a Skip, and logs the rule",
            Late(fewScreens, 1, shivDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar", RulesLed: false } &&
            Late(fewScreens, 2, shivDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" } &&
            PickMarks.LateBarRule == "late-bar" && Late(fewScreens, 0, shivDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 2, Rule: null });
        Check("late bar: a pairing green or a Need green on the guessed card still drops to 1 bar at stages 1 and 2 (the rules no longer hold a 2-bar card)",
            Late(fewScreens, 1, shivDeck, false, R("A", PickState.PaysOff), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar", RulesLed: false } &&
            Late(fewScreens, 2, shivDeck, false, R("A", PickState.PaysOff), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" } &&
            Late(fewScreens, 1, shivDeck, false, R("A", PickState.Strong), Plain("B")).Suggestion is { Bars: 1 } &&
            Late(fewScreens, 2, shivDeck, false, R("A", PickState.ThinStrong), Plain("B")).Suggestion is { Bars: 1 } &&
            Late(fewScreens, 1, shivDeck, false, R("A", PickState.Need, "block"), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" } &&
            Late(fewScreens, 2, shivDeck, false, R("A", PickState.Need, "block"), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" } &&
            Late(fewScreens, 1, shivDeck, false, R("A", PickState.Speculative), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" });
        Check("late bar: a model sure pick (3 bars) is never changed, even with no rules mark",
            Late(on, 1, shivDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 3, Rule: null } &&
            Late(on, 2, shivDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 3, Rule: null } &&
            States(Late(on, 2, shivDeck, false, Plain("A"), Plain("B"))) == "Data,Plain");
        Check("late bar: a model Skip stays a Skip, and the rules (pairing or Need green) no longer take over from it",
            Late(fewScreens, 1, plainDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 2, Rule: null } &&
            Late(fewScreens, 2, plainDeck, false, Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 2, Rule: null } &&
            Late(fewScreens, 1, plainDeck, false, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: -1, Bars: 2, Rule: null, RulesLed: false } &&
            Late(fewScreens, 2, plainDeck, false, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: -1, Bars: 2, Rule: null, RulesLed: false } &&
            Late(fewScreens, 1, plainDeck, false, Plain("A"), R("B", PickState.Need, "block")).Suggestion is { Card: -1, Bars: 2, RulesLed: false } &&
            Late(fewScreens, 2, plainDeck, false, Plain("A"), R("B", PickState.Need, "block")).Suggestion is { Card: -1, Bars: 2, RulesLed: false });
        Check("late bar: with no clear pick (1 bar) a pairing or Need green no longer leads at stages 1 and 2; the 1-bar call stays, rule logged; stage 0 still leads",
            Late(strictOff, 1, shivDeck, false, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar", RulesLed: false } &&
            Late(strictOff, 2, shivDeck, false, Plain("A"), R("B", PickState.PaysOff)).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar", RulesLed: false } &&
            Late(strictOff, 1, shivDeck, false, Plain("A"), R("B", PickState.Need, "block")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar", RulesLed: false } &&
            Late(strictOff, 2, shivDeck, false, Plain("A"), R("B", PickState.Need, "block")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar", RulesLed: false } &&
            Late(strictOff, 0, shivDeck, false, Plain("A"), R("B", PickState.Need, "block")).Suggestion is { Card: 1, Bars: 2, RulesLed: true });
        Check("late bar: a card that fills an open all-enemy need still leads at 2 bars at stages 1 and 2",
            Late(fewScreens, 1, shivDeck, false, Plain("A"), R("B", PickState.Need, SolveLists.Multi)).Suggestion is { Card: 1, Bars: 2, RulesLed: true } &&
            Late(fewScreens, 2, shivDeck, false, Plain("A"), R("B", PickState.Need, SolveLists.Multi)).Suggestion is { Card: 1, Bars: 2, RulesLed: true });
        Check("late bar: a size-skip Skip stays a size-skip Skip at stages 1 and 2",
            Late(fewScreens, 1, shivDeck, true, Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 2, Rule: "size-skip" } &&
            Late(fewScreens, 2, shivDeck, true, Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 2, Rule: "size-skip" });
        Check("late bar: stage 1 with a deck at the size guide behaves as stage 2 (the same 1 bar)",
            Late(fewScreens, 1, bigDeck, false, R("A", PickState.PaysOff), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" } &&
            Late(fewScreens, 1, bigDeck, false, R("A", PickState.Need, "block"), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" } &&
            Late(fewScreens, 1, shivDeck, false, R("A", PickState.PaysOff), Plain("B")).Suggestion is { Card: 0, Bars: 1, Rule: "late-bar" });
        CardReasons[][] lateCases =
        [
            [Plain("A"), Plain("B")], [R("A", PickState.PaysOff), Plain("B")], [R("A", PickState.Need, "block"), R("B", PickState.Strong)],
            [Plain("A"), R("B", PickState.Need, SolveLists.Multi)], [Plain("A"), R("B", PickState.TooLate)],
        ];
        bool same0 = true;
        foreach (PickModel? mm in new[] { on, fewScreens, strictOff, null })
            foreach (List<(string, int)> dk in new[] { shivDeck, plainDeck, bigDeck })
                foreach (CardReasons[] rr in lateCases)
                    foreach (bool sz in new[] { false, true })
                        same0 &= Key(Late(mm, 0, dk, sz, rr)) == Key(PickMarks.Compose(mm, true, "SILENT", 0, 2, 5, dk, offer, rr, oneKind: true, sizeSkip: sz));
        Check("late bar: stage 0 is today's behaviour on every combination tried", same0);
        AdviceFile? builtinFile = Rules.Current;
        try
        {
            Rules.Use(AdviceFile.Parse(Encoding.UTF8.GetBytes(Rules.Builtin.Root.ToJsonString().Replace("\"LateBar\":true", "\"LateBar\":false")))!);
            bool off = !LateBar.Enabled;
            foreach (CardReasons[] rr in lateCases)
                foreach (int st in new[] { 1, 2 })
                    off &= Key(Late(fewScreens, st, shivDeck, false, rr)) == Key(Late(fewScreens, 0, shivDeck, false, rr));
            Check("late bar: with LateBar false in the advice file every stage is as stage 0", off);
        }
        finally
        {
            Rules.Use(null);
        }
        Marked dropped = Late(fewScreens, 2, shivDeck, false, Plain("A"), Plain("B"));
        string[] droppedTip = SuggestionWords.Lines(dropped.Suggestion!, n => $"[b{n}]", [Plain("Arrow"), Plain("Brick")], []).Split('\n');
        Check("late bar: a dropped suggestion reads 'No clear pick here.' with every row at 1 bar, nothing glows and it is not a Skip suggestion",
            droppedTip[0] == "No clear pick here." && droppedTip.Skip(1).All(l => l.StartsWith("[b1] ")) && !PickMarks.Glows(dropped.Suggestion!, 0) &&
            dropped.Suggestion!.Card >= 0 && !dropped.Skip);

        // Barred cards (CardJudge.Barred) are never the suggestion.
        Marked Bar(PickModel m, List<(string, int)> deck, int[] barredIdx, params CardReasons[] rules) =>
            PickMarks.Compose(m, true, "SILENT", 0, 2, 5, deck, offer, rules, oneKind: true, barredIdx.ToHashSet());
        Marked barSure = Bar(on, shivDeck, [0], Plain("A"), Plain("B"));
        Check("barred: a barred sure pick is no sure pick: no data green, the suggestion is another card or Skip",
            barSure.Suggestion is { } bs && bs.Card != 0 && bs.Bars < 3 && States(barSure) == "Plain,Plain" && !barSure.Skip);
        Marked barBest = Bar(fewScreens, shivDeck, [0], Plain("A"), Plain("B"));
        Check("barred: a barred best card is skipped over for the next best (or Skip when it beats it by the margin)",
            barBest.Suggestion is { } bb && bb.Card != 0 &&
            (bb.Card == 1 ? bb.Confidence == bb.Take[1] && bb.Skip < bb.Take[1] + bb.SkipMargin
                : bb.Skip >= bb.Take[1] + bb.SkipMargin));
        Check("barred: not barred, the same best card is still suggested",
            Bar(fewScreens, shivDeck, [], Plain("A"), Plain("B")).Suggestion is { Card: 0 } &&
            Bar(on, shivDeck, [1], Plain("A"), Plain("B")).Suggestion is { Card: 0, Bars: 3 });
        Marked barAll = Bar(on, shivDeck, [0, 1], Plain("A"), Plain("B"));
        Check("barred: every card barred suggests Skip at 1 bar",
            barAll.Suggestion is { Card: -1, Bars: 1 } && !barAll.Skip && Bar(fewScreens, plainDeck, [0, 1], Plain("A"), Plain("B")).Suggestion is { Card: -1, Bars: 1 });
        Check("barred: the barred card's own entry keeps what the rules said",
            Bar(on, shivDeck, [0], R("A", PickState.Speculative), Plain("B")).Cards[0].State == PickState.Speculative);

        // CardJudge.Barred: an owned Power costing 3 or more, and the never-suggested cards.
        SynergyItem Item(string id) => new(id, id, false);
        CardFacts Fc(string id, string type, int cost, bool costsX = false) => new(Item(id), id, type, "Rare", costsX, cost, -1,
            false, true, false, new HashSet<string>(), new Dictionary<string, int>());
        Check("barred: the cost threshold is 3 in the advice file", CardJudge.OwnedPowerNoSuggestCost == 3);
        Check("barred: an owned Power costing 3 is barred; not owned, owned at 2, or a 3-cost Skill is not",
            CardJudge.Barred([Fc("CARD.REAPER_FORM", "Power", 3)], ["CARD.REAPER_FORM"]).SequenceEqual([0]) &&
            CardJudge.Barred([Fc("CARD.REAPER_FORM", "Power", 3)], ["CARD.OTHER"]).Count == 0 &&
            CardJudge.Barred([Fc("CARD.P2", "Power", 2)], ["CARD.P2"]).Count == 0 &&
            CardJudge.Barred([Fc("CARD.S3", "Skill", 3)], ["CARD.S3"]).Count == 0 &&
            CardJudge.Barred([Fc("CARD.P4", "Power", 4)], ["CARD.P4"]).SequenceEqual([0]));
        Check("barred: a card the rules call unfed (nothing in the deck feeds it) is never the suggestion; a barely fed Skill still can be, a barely fed Power cannot",
            CardJudge.Barred([Fc("CARD.A", "Power", 1), Fc("CARD.B", "Skill", 1)], [], null,
                [R("A", PickState.Unfed), R("B", PickState.BarelyFed)]).SequenceEqual([0]) &&
            CardJudge.Barred([Fc("CARD.LULLABY", "Power", 1), Fc("CARD.B", "Attack", 1)], [], null,
                [R("Lullaby", PickState.BarelyFed), R("B", PickState.BarelyFed)]).SequenceEqual([0]) &&
            CardJudge.Barred([Fc("CARD.A", "Power", 1)], [], null, [Plain("A")]).Count == 0 &&
            CardJudge.Barred([Fc("CARD.A", "Skill", 1), Fc("CARD.B", "Skill", 1)], [], null,
                [R("A", PickState.TooLate), R("B", PickState.Speculative)]).SequenceEqual([0]));
        Check("barred: an X-cost Power is not barred; a never-suggested card is, owned or not",
            CardJudge.Barred([Fc("CARD.PX", "Power", 0, costsX: true)], ["CARD.PX"]).Count == 0 &&
            CardJudge.Barred([Fc("CARD.A", "Skill", 1), Fc("CARD.THE_GAMBIT", "Skill", 1), Fc("CARD.PANIC_BUTTON", "Skill", 0)], [])
                .SequenceEqual([1, 2]));

        // Danse Macabre with no card costing 2 or more in the deck is a dead card: barred, so never the suggestion.
        CardFacts Danse = Fc("CARD.DANSE_MACABRE", "Power", 1);
        Check("barred: Danse Macabre is barred with 0 deck cards costing 2+ (X-cost not counted), not with 1 or more",
            CardJudge.Barred([Danse], [], [Fc("A", "Skill", 1), Fc("X", "Skill", 0, costsX: true)]).SequenceEqual([0]) &&
            CardJudge.Barred([Danse], [], []).SequenceEqual([0]) &&
            CardJudge.Barred([Danse], [], [Fc("A", "Skill", 2)]).Count == 0 &&
            CardJudge.Barred([Fc("A", "Skill", 1), Danse], [], [Fc("A", "Power", 3)]).Count == 0 &&
            CardJudge.Barred([Fc("A", "Skill", 1), Danse], [], [Fc("A", "Power", 1)]).SequenceEqual([1]));
        // The model's card table links an offered card to the deck: A makes shiv, ACC uses it, BD makes it, S is basic.
        string Linked(string offeredId, params string[] deck) =>
            string.Join("|", on.Links(offeredId, deck).Select(l => $"{l.Id}:{string.Join("+", l.Keys)}"));
        Check("links: a card that makes a key links to the deck card that uses it, with the shared key",
            Linked("A", "S", "ACC", "BD") == "ACC:shiv");
        Check("links: a card that uses a key links to the deck cards that make it, each once, in deck order",
            Linked("ACC", "BD", "S", "A", "BD") == "BD:shiv|A:shiv");
        Check("links: none for a plain card, an unknown card or a deck of basics only",
            Linked("B", "ACC", "BD") == "" && Linked("ZZ", "ACC") == "" && Linked("A", "S") == "");

        // The tip led by the suggestion (SuggestionWords): a top sentence, then a row per option.
        Func<int, string?> bars = n => $"[b{n}]";
        Suggestion Sg(int card, int nBars, double conf, double[] take, double skipChance) =>
            new(card, nBars, conf, take, skipChance, 5);
        IReadOnlyList<(string, IReadOnlyList<string>)> noLinks = [];
        string[] Words(Suggestion s, IReadOnlyList<CardReasons> cards, IReadOnlyList<(string, IReadOnlyList<string>)>? links = null) =>
            SuggestionWords.Lines(s, bars, cards, links ?? noLinks).Split('\n');
        CardReasons Card(string n, string? words = null) => words == null ? Plain(n) : new(n, [words], [], PickState.PaysOff);
        CardReasons[] two = [Plain("Arrow"), Plain("Brick")];

        Check("tip: 1-bar card guess: 'No clear pick here.', the guess first with 1 bar, no why when it has no link, Skip last",
            Words(Sg(0, 1, 0.3, [0.3, 0.2], 0.1), two).SequenceEqual(["No clear pick here.",
                "[b1] [gold]Arrow[/gold]", "[b1] [gold]Brick[/gold]", "[b1] Skip"]));
        Check("tip: 1-bar Skip guess says the same top line and leads with Skip",
            Words(Sg(-1, 1, 0.4, [0.1, 0.2], 0.4), two).SequenceEqual(["No clear pick here.",
                "[b1] Skip", "[b1] [gold]Arrow[/gold]", "[b1] [gold]Brick[/gold]"]));
        Check("tip: 2-bar card: the top line names it and the tens; it leads, the other card in offered order, then Skip",
            Words(Sg(1, 2, 0.6, [0.4, 0.6], 0.3), two).SequenceEqual([
                "Winning runs took Brick about 6 in 10 with a deck like yours.",
                "[b2] [gold]Brick[/gold]", "[b1] [gold]Arrow[/gold]", "[b1] Skip"]));
        Check("tip: 3-bar card with deck links: its why names up to 3 deck cards and 3 keys; others get their own tier bars",
            Words(Sg(0, 3, 0.9, [0.9, 0.7], 0.05), two,
                [("Recall", ["arrows", "impale"]), ("Volley", ["arrows", "zeal"]), ("Dart", ["a"]), ("Fourth", ["b"])])
                .SequenceEqual(["Winning runs took Arrow about 9 in 10 with a deck like yours.",
                    "[b3] [gold]Arrow[/gold]: Works with your Recall, Volley, Dart: arrows, impale, zeal.",
                    "[b2] [gold]Brick[/gold]", "[b1] Skip"]));
        Check("tip: one link reads as the plain example",
            Words(Sg(0, 3, 0.9, [0.9, 0.7], 0.05), two, [("Recall", ["arrows", "impale"])])[1] ==
            "[b3] [gold]Arrow[/gold]: Works with your Recall: arrows, impale.");
        Check("tip: Skip suggested with 2 bars: top line about skipping, Skip first, then the cards in offered order",
            Words(Sg(-1, 2, 0.62, [0.2, 0.1], 0.62), [Plain("Arrow"), Plain("Brick"), Plain("Crate")]).SequenceEqual([
                "Winning runs skipped about 6 in 10 with a deck like yours.",
                "[b2] Skip", "[b1] [gold]Arrow[/gold]", "[b1] [gold]Brick[/gold]", "[b1] [gold]Crate[/gold]"]));
        string[] ruled = Words(Sg(0, 3, 0.9, [0.9, 0.6], 0.1), [Card("Arrow", "x"), R("Brick", PickState.Speculative)],
            [("Recall", ["arrows"])]);
        Check("tip: the rules' words are the why (links ignored) for the suggested card and its row for the others",
            ruled.SequenceEqual(["Winning runs took Arrow about 9 in 10 with a deck like yours.",
                "[b3] [gold]Arrow[/gold]: synergizes with x",
                "[b2] [gold]Brick[/gold]: " + PickReasons.SpeculativeLine, "[b1] Skip"]));
        string[] late = Words(Sg(0, 2, 0.55, [0.55, 0.3], 0.1), [Plain("Arrow"), R("Brick", PickState.TooLate)]);
        Check("tip: a too-late card row has empty bars and says 'Late in run for this'",
            late[2] == "[b0] [gold]Brick[/gold]: Late in run for this" && late[2].StartsWith(bars(0)!) && PickReasons.TooLateLine == "Late in run for this" &&
            late.SequenceEqual(["Winning runs took Arrow about 6 in 10 with a deck like yours.", "[b2] [gold]Arrow[/gold]",
                "[b0] [gold]Brick[/gold]: Late in run for this", "[b1] Skip"]));
        Check("tip: a suggested card the rules call too late also gets empty bars",
            Words(Sg(1, 2, 0.55, [0.3, 0.55], 0.1), [Plain("Arrow"), R("Brick", PickState.TooLate)])[1] ==
            "[b0] [gold]Brick[/gold]: Late in run for this");
        Check("tip: a barred or too-late row's line starts with the 0-lit bars markup",
            late[2].StartsWith(bars(0)!, StringComparison.Ordinal) &&
            SuggestionWords.Lines(Sg(0, 2, 0.5, [0.5, 0.2], 0.1), bars, two, noLinks, new HashSet<int> { 1 }).Split('\n')[2].StartsWith(bars(0)!, StringComparison.Ordinal));
        string[] capped = Words(Sg(0, 2, 0.55, [0.55, 0.95], 0.95), two);
        Check("tip: another option never shows more bars than the suggested row",
            capped.SequenceEqual(["Winning runs took Arrow about 6 in 10 with a deck like yours.",
                "[b2] [gold]Arrow[/gold]", "[b2] [gold]Brick[/gold]", "[b2] Skip"]) &&
            Words(Sg(0, 1, 0.3, [0.3, 0.95], 0.95), two).Skip(1).All(l => l.StartsWith("[b1] ")));
        Check("tip: a Skip row is capped at 2 bars even beside a 3-bar card",
            Words(Sg(0, 3, 0.9, [0.9, 0.1], 0.99), two).SequenceEqual(["Winning runs took Arrow about 9 in 10 with a deck like yours.",
                "[b3] [gold]Arrow[/gold]", "[b1] [gold]Brick[/gold]", "[b2] Skip"]) &&
            Words(Sg(-1, PickMarks.MaxSkipBars, 0.99, [0.1, 0.1], 0.99), two)[1] == "[b2] Skip");
        Check("tip: the other rows use the model's own cut (Suggestion.Likely) and PickMarks.TierBars is the one rule",
            Words(new(0, 3, 0.95, [0.95, 0.6], 0.1, 5, 0, 0.9), two)[2] == "[b1] [gold]Brick[/gold]" &&
            PickMarks.TierBars(0.5, 0.5) == 2 && PickMarks.TierBars(0.49, 0.5) == 1);
        Check("tip: tens are the confidence rounded and kept within 1 to 9",
            Words(Sg(-1, 2, 0.04, [0.1], 0.04), [Plain("A")])[0] == "Winning runs skipped about 1 in 10 with a deck like yours." &&
            Words(Sg(-1, 2, 0.97, [0.1], 0.97), [Plain("A")])[0] == "Winning runs skipped about 9 in 10 with a deck like yours." &&
            Words(Sg(0, 2, 0.464, [0.464], 0.1), [Plain("A")])[0] == "Winning runs took A about 5 in 10 with a deck like yours." &&
            Words(Sg(0, 2, 0.35, [0.35], 0.1), [Plain("A")])[0] == "Winning runs took A about 4 in 10 with a deck like yours.");
        Check("tip: without the bars image each row is just the name (and why)",
            SuggestionWords.Lines(Sg(0, 2, 0.5, [0.5], 0.1), _ => null, [Plain("Arrow")], noLinks)
                .Split('\n').SequenceEqual(["Winning runs took Arrow about 5 in 10 with a deck like yours.", "[gold]Arrow[/gold]", "Skip"]));
        Check("tip: the 'nothing' line never shows with a suggestion, even beside a block line",
            !SuggestionWords.Lines(Sg(0, 2, 0.5, [0.5, 0.2], 0.1), bars, [Plain("Arrow"), R("Brick", PickState.EnoughBlock)], noLinks)
                .Contains(PickReasons.Nothing));

        // The tip with a barred card: its row has empty bars and no "Works with" line; the 'power:' key loses its prefix.
        IReadOnlySet<int> bar0 = new HashSet<int> { 0 }, bar1 = new HashSet<int> { 1 };
        string[] barTip = SuggestionWords.Lines(Sg(0, 2, 0.5, [0.5, 0.2], 0.1), bars, two, [("Recall", ["shiv"])], bar0).Split('\n');
        Check("tip: a barred card's row is its name and empty bars (no 'Works with'); the others as before",
            barTip.SequenceEqual(["Winning runs took Arrow about 5 in 10 with a deck like yours.",
                "[b0] [gold]Arrow[/gold]", "[b1] [gold]Brick[/gold]", "[b1] Skip"]));
        string[] barOther = SuggestionWords.Lines(Sg(0, 2, 0.5, [0.5, 0.2], 0.1), bars,
            [Plain("Arrow"), R("Brick", PickState.Speculative)], noLinks, bar1).Split('\n');
        Check("tip: a barred card that is not the suggestion keeps the rules' words, with empty bars",
            barOther[2] == "[b0] [gold]Brick[/gold]: " + PickReasons.SpeculativeLine);
        CardReasons danseRow = new("Danse Macabre", [], [], PickState.FewCostly, "no cards in your deck cost 2 or more");
        Marked danseBar = Bar(on, shivDeck, [0], danseRow, Plain("B"));
        Suggestion dsg = danseBar.Suggestion!;
        Check("sacrifice: with Pael's Wing the Skip row is named Sacrifice; without, Skip",
            SuggestionWords.Lines(Sg(-1, 2, 0.5, [0.2], 0.5), _ => null, [Plain("Arrow")], noLinks, null, SuggestionWords.Sacrifice).Split((char)10)[1] == "Sacrifice" &&
            SuggestionWords.Lines(Sg(-1, 2, 0.5, [0.2], 0.5), _ => null, [Plain("Arrow")], noLinks).Split((char)10)[1] == "Skip");
        string danseTip = SuggestionWords.Lines(Sg(1, 2, 0.5, [0.5, 0.2], 0.1), bars, [danseRow, Plain("Brick")], noLinks, bar0);
        Console.WriteLine("danse tip rows: " + danseTip.Replace("\n", " | "));
        Check("barred: with the model preferring a barred Danse Macabre the suggestion is another card or Skip, and its row has the line and empty bars",
            dsg.Card != 0 && danseBar.Cards[0].State == PickState.FewCostly && !danseBar.Skip &&
            danseTip.Split('\n').Contains("[b0] [gold]Danse Macabre[/gold]: no cards in your deck cost 2 or more"));
        string[] doomTip = Words(Sg(0, 3, 0.9, [0.9, 0.2], 0.05), two,
            [("Death's Door", ["Doom application", "power:Doom"]), ("Shroud", ["Doom application", "power:Doom"])]);
        Check("tip: the 'power:' prefix is not shown, and a repeat is dropped",
            doomTip[1] == "[b3] [gold]Arrow[/gold]: Works with your Death's Door, Shroud: Doom application, Doom." &&
            Words(Sg(0, 3, 0.9, [0.9, 0.2], 0.05), two, [("Recall", ["Doom", "power:Doom", "power:doom"])])[1] ==
            "[b3] [gold]Arrow[/gold]: Works with your Recall: Doom.");


        // Card grids (GridValues, GridLines): the model's take chances as 0 to 2 bars, never 3, no Skip.
        PickModel Tier(string likely) => PickStore.Read(Zip(Model(5, 0.7, 30, 0.7, 30, "\"tiers\":{\"likely\":" + likely + "},")))!;
        PickModel lowCut = Tier("0.001"), highCut = Tier("0.999");
        CardReasons[] gridRules = [Plain("A"), Plain("B")];
        GridCall? Grid(PickModel? m, IReadOnlyList<CardReasons> rules, int[]? barredIdx = null, int[]? neverIdx = null, int need = 1, List<(string, int)>? offeredIds = null) =>
            PickMarks.GridValues(m, "SILENT", 0, 1, 5, shivDeck, offeredIds ?? offer, rules, barredIdx?.ToHashSet(), neverIdx?.ToHashSet(), need);
        PickCall gridCall = lowCut.Call("SILENT", 0, 1, 5, shivDeck, offer);
        Check("grid: the take chances are the model's own, the build time and cut come with them",
            Grid(lowCut, gridRules, need: 1) is { } g0 && g0.Take.SequenceEqual(gridCall.Take) && g0.ModelBuilt == 5 && g0.Likely == lowCut.Likely && g0.Need == 1 &&
            gridCall.Take[0] > gridCall.Take[1]);
        Check("grid: top need at or above the cut gets 2 bars, the rest 1; never 3",
            string.Join(",", Grid(lowCut, gridRules, need: 1)!.Bars) == "2,1" && string.Join(",", Grid(lowCut, gridRules, need: 2)!.Bars) == "2,2" &&
            string.Join(",", Grid(lowCut, gridRules, need: 0)!.Bars) == "2,1" && Grid(lowCut, gridRules, need: 0)!.Need == 1 &&
            string.Join(",", Grid(highCut, gridRules, need: 2)!.Bars) == "1,1" && Grid(on, gridRules, need: 2)!.Bars.All(b => b <= 2));
        Check("grid: a barred, never-suggested or too-late card has 0 bars and does not take a top place",
            string.Join(",", Grid(lowCut, gridRules, [0], need: 1)!.Bars) == "0,2" && string.Join(",", Grid(lowCut, gridRules, null, [0], 1)!.Bars) == "0,2" &&
            string.Join(",", Grid(lowCut, [R("A", PickState.TooLate), Plain("B")], need: 1)!.Bars) == "0,2" &&
            string.Join(",", Grid(lowCut, gridRules, [0, 1], need: 2)!.Bars) == "0,0");
        Check("grid: no model, nothing offered or mismatched counts gives null",
            Grid(null, gridRules) == null && Grid(lowCut, [], offeredIds: []) == null && Grid(lowCut, [Plain("A")]) == null);
        CardReasons[] gridCards = [R("Arrow", PickState.Speculative), Plain("Brick"), Plain("Cairn"), Plain("Dart")];
        GridCall shape = new([0.2, 0.5, 0.3, 0.2], [1, 2, 0, 1], 5, 0.4, 1);
        string[] gridTip = SuggestionWords.GridLines(shape, bars, gridCards).Split('\n');
        Check("grid tip: scored cards by take chance (ties in the order offered), then the 0-bar cards; each row is bars, gold name and the rules' reason; no top line",
            gridTip.SequenceEqual(["[b2] [gold]Brick[/gold]", "[b1] [gold]Arrow[/gold]: " + PickReasons.SpeculativeLine, "[b1] [gold]Dart[/gold]", "[b0] [gold]Cairn[/gold]"]));
        Check("grid tip: without a bars image a row is the name and reason",
            SuggestionWords.GridLines(shape, _ => null, gridCards).Split('\n')[1] == "[gold]Arrow[/gold]: " + PickReasons.SpeculativeLine);

        // The shop (ShopValues, ShopLines): the cards the gold limit kept, ranked among themselves, 1 or 2 bars each, never 3.
        CardReasons Kept(string n) => R(n, PickState.Strong);
        CardReasons Dropped(string n) => Plain(n);
        GridCall Shop(PickModel? m, CardReasons[] rules, int[]? barredIdx = null, int[]? neverIdx = null, List<(string, int)>? offeredIds = null) =>
            PickMarks.ShopValues(m, "SILENT", 0, 1, 5, shivDeck, offeredIds ?? offer, rules, barredIdx?.ToHashSet(), neverIdx?.ToHashSet());
        Check("shop: kept cards at or above the cut get 2 bars, below it 1 (a rules-liked card below the cut is 1 bar even when first); never 3",
            string.Join(",", Shop(lowCut, [Kept("A"), Kept("B")]).Bars) == "2,2" && string.Join(",", Shop(highCut, [Kept("A"), Kept("B")]).Bars) == "1,1" &&
            Shop(on, [Kept("A"), Kept("B")]).Bars.All(b => b is 1 or 2));
        Check("shop: a card the gold limit dropped has 0 bars and takes no top place (N is the cards kept)",
            string.Join(",", Shop(lowCut, [Dropped("A"), Kept("B")]).Bars) == "0,2" && Shop(lowCut, [Dropped("A"), Kept("B")]).Need == 1 &&
            string.Join(",", Shop(lowCut, [Dropped("A"), Dropped("B")]).Bars) == "0,0");
        Check("shop: a red (never-suggested or late) or barred card has 0 bars",
            string.Join(",", Shop(lowCut, [Kept("A"), Kept("B")], neverIdx: [0]).Bars) == "0,2" &&
            string.Join(",", Shop(lowCut, [Kept("A"), Kept("B")], barredIdx: [1]).Bars) == "2,0");
        Check("shop: a kept card with no model score (or no model at all) has 1 bar",
            string.Join(",", Shop(null, [Kept("A"), Kept("B")]).Bars) == "1,1" &&
            string.Join(",", Shop(lowCut, [Kept("Z1"), Kept("Z2")], offeredIds: [("Z1", 0), ("Z2", 0)]).Bars) is "1,1" or "2,2" or "1,2" or "2,1" &&
            string.Join(",", Shop(highCut, [Kept("Z1"), Kept("Z2")], offeredIds: [("Z1", 0), ("Z2", 0)]).Bars) == "1,1");
        GridCall shopShape = new([0.2, 0.5, 0.3, 0.2], [1, 2, 0, 1], 5, 0.4, 3);
        string[] shopTip = SuggestionWords.ShopLines(shopShape, bars, [R("Arrow", PickState.Strong), Plain("Brick"), Plain("Cairn"), Plain("Dart")])
            .Split('\n');
        Check("shop tip: kept cards by take chance with their bars; a dropped card with no reason has no row",
            shopTip.Length == 3 && shopTip[0].StartsWith("[b2] [gold]Brick[/gold]") && shopTip[1].StartsWith("[b1] [gold]Arrow[/gold]") &&
            shopTip[2].StartsWith("[b1] [gold]Dart[/gold]") && !string.Join("\n", shopTip).Contains("Cairn"));

        try { Directory.Delete(root, true); } catch (IOException) { }
        return ok;
    }
}
