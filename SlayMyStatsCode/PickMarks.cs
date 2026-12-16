namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the card screen shows once the pick model has had its say.</summary>
/// <param name="Cards">What the suggestions say about each offered card, in the order given.</param>
/// <param name="Skip">Whether the Skip button is the suggestion.</param>
/// <param name="Overridden">1 when a data green replaced a yellow or red rule mark, else 0 (the probe counts these).</param>
/// <param name="Suggestion">The one suggestion for a combat reward screen (a card or Skip, with 1 to 3 bars), or null.</param>
public sealed record Marked(IReadOnlyList<CardReasons> Cards, bool Skip, int Overridden, Suggestion? Suggestion = null);

/// <summary>The single suggestion on a combat card reward screen.</summary>
/// <param name="Card">Index into the offered cards, or -1 for Skip.</param>
/// <param name="Bars">Confidence bars, 1 to 3; 3 is the sure tier (shown green). Skip stops at <see cref="PickMarks.MaxSkipBars"/>.</param>
/// <param name="Confidence">The model's number behind it: the suggested option's chance (the best card's take, or the
/// skip chance when Skip is the suggestion).</param>
/// <param name="Take">The model's take chance per offered card.</param>
/// <param name="Skip">The model's skip chance.</param>
/// <param name="ModelBuilt">When the model file was built (epoch seconds), so the call can be traced to it.</param>
/// <param name="SkipMargin">How far the skip chance had to beat the best card for a 1- or 2-bar Skip (recorded).</param>
/// <param name="Likely">The model's cut between 2 bars and 1, used to give the other options of the tip their own bars.</param>
/// <param name="RulesLed">The model had no clear pick or said Skip, and the rules favour a card: the suggestion is the
/// rules' card at <see cref="PickMarks.RulesBars"/> bars, and the tip gives the rules' reason, not a share of winning runs.</param>
/// <param name="Rule">Which rule produced the final suggestion when it is not the plain model call: "size-skip" for the
/// deck-size Skip (<see cref="PickMarks.SizeSkipRule"/>); null otherwise. Recorded in the logged call.</param>
/// <param name="Path">What chose the suggestion: <see cref="PickMarks.PathModel"/> (the model's own call), <see cref="PickMarks.PathOwnerRule"/>
/// (a card with a relic pairing led) or <see cref="PickMarks.PathBarredFallback"/> (the model's choice was barred, the next one stands).</param>
/// <param name="ModelCard">The model's own pick before any barring or relic-pairing rule (-1 Skip); null when not recorded (read as <paramref name="Card"/>).</param>
/// <param name="ModelBars">The bars of that model-only suggestion; null when not recorded (read as <paramref name="Bars"/>).</param>
/// <param name="BarredWhy">The barred offered indexes with a reason code each (<see cref="CardJudge.BarredWhy"/>).</param>
/// <param name="LedBy">Which branch of <see cref="PickMarks.Compose"/> put a rules green in the lead (set only with <paramref name="RulesLed"/>; read by the probe, not the game): "all-enemy-need", "over-skip", "no-clear-pick" or "owner-rule".</param>
/// <param name="Trigger">The rule that triggered a path other than the model's: "relic-pair.&lt;relic id&gt;" or "barred.&lt;reason code&gt;"; null otherwise.</param>
/// <param name="Fallback">The "FallbackMode" ("skip", "green" or "gap") that replaced a suggestion under 2 bars (<see cref="PickMarks.ApplyFallback"/>); null when none did.</param>
/// <param name="FallbackFrom">What the replaced suggestion was: "late-bar", "barred", "model-low" or "none" (no suggestion at all); null without a fallback.</param>
public sealed record Suggestion(int Card, int Bars, double Confidence, IReadOnlyList<double> Take, double Skip, long ModelBuilt,
    double SkipMargin = 0, double Likely = PickModel.DefaultLikely, bool RulesLed = false, string? Rule = null,
    string Path = PickMarks.PathModel, int? ModelCard = null, int? ModelBars = null,
    IReadOnlyList<(int Index, string Why)>? BarredWhy = null, string? Trigger = null, string? LedBy = null, string? Fallback = null, string? FallbackFrom = null);

/// <summary>The model's per-card value on a card grid screen (an event's "choose 2 cards"), from <see cref="PickMarks.GridValues"/>.</summary>
/// <param name="Take">The model's take chance per offered card.</param>
/// <param name="Bars">Bars per offered card, 0 to 2 (never 3).</param>
/// <param name="ModelBuilt">When the model file was built (epoch seconds).</param>
/// <param name="Likely">The model's cut between 2 bars and 1.</param>
/// <param name="Need">How many cards the screen takes.</param>
public sealed record GridCall(IReadOnlyList<double> Take, IReadOnlyList<int> Bars, long ModelBuilt, double Likely, int Need);

/// <summary>
/// Draft: how the rules and the pick model (<see cref="PickModel"/>) share the marks on one
/// screen. The game (CardAdvicePatch) and the probe's replay both call <see cref="Compose"/>, so they cannot drift.
/// With a model loaded, green means one thing: the model's sure pick, shown only for a character whose sure picks
/// were right at least the file's bar of the time. The rules' greens are put away (a card with nothing to say),
/// except an Act 1 multi-enemy need. Yellow and red stay as the rules gave them. Skip is the model's sure skip, for a
/// character whose sure skips proved right. Without a model everything is as the rules alone had it. No Godot or
/// game code, and no words of its own: a data green keeps the rule's line if the rule had a green or yellow one.
/// </summary>
public static class PickMarks
{
    /// <param name="model">The loaded pick model, or null.</param>
    /// <param name="combatReward">True for a card reward after a fight; the model only reads those (a grid has its own simpler path, <see cref="GridValues"/>).</param>
    /// <param name="rules">What <see cref="CardJudge.Judge"/> said, one per offered card, before one-kind trimming.</param>
    /// <param name="oneKind">Keep one kind of mark per screen (<see cref="PickReasons.OneKind"/>); not for the shop.</param>
    /// <param name="barred">Offered indexes that can never be the suggestion (<see cref="CardJudge.Barred"/>). A barred sure
    /// pick counts as none; the best card and the Skip comparison look only at the others, and with none left the
    /// suggestion is Skip at 1 bar. A barred card's own entry in the result is as the rules gave it.</param>
    /// <param name="sizeSkip">The deck is big and has no clear Block or turns deficit (<see cref="CardJudge.SizeSkip"/>):
    /// a 2-bar model pick, or a rules-led pairing-only green, loses to Skip at 2 bars. A model sure pick (3 bars) and a card that
    /// fills a live need keep their place.</param>
    /// <param name="stage">How late in the run the screen is (<see cref="LateBar.Stage"/>): 0 before the middle of Act 2, 1 in its
    /// second half, 2 in Act 3. From stage 1 on only a sure card (3 bars) or a Skip is suggested: a 2-bar card drops to 1 bar,
    /// except one that fills an open all-enemy need (<see cref="LateBar"/>);
    /// 0, or the "LateBar" switch off in the advice file, leaves everything as it was.</param>
    /// <param name="barredWhy">The reason code of each barred index (<see cref="CardJudge.BarredWhy"/>), for the help log; null when unknown.</param>
    /// <param name="given">A model call to use instead of asking the model (the probe replays the call a run recorded); null in the game.</param>
    public static Marked Compose(PickModel? model, bool combatReward, string character, int ascension, int act,
        int floor, IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, bool oneKind, IReadOnlySet<int>? barred = null, bool sizeSkip = false, int stage = 0,
        IReadOnlyDictionary<int, string>? barredWhy = null, PickCall? given = null)
    {
        Marked marked = ComposeLate(model, combatReward, character, ascension, act, floor, deck, offered, rules, oneKind, barred,
            sizeSkip, stage, ownerRule: true, given);
        if (marked.Suggestion is not { } s) return ApplyFallback(model, combatReward, character, ascension, act, floor, deck, offered, rules, barred, marked, given);
        // What chose the suggestion (help log). The model's own call (model0) is read with the rules' greens put away and nothing barred, no
        // deck-size Skip and no rising bar, so the rules cannot have touched it. The path is the model's unless the relic-pairing rule led, or
        // barring changed the outcome of the call the rules and the model made without it.
        Suggestion? model0 = ComposeLate(model, combatReward, character, ascension, act, floor, deck, offered,
            rules.Select(r => r.Green ? new CardReasons(r.Name, [], []) : r).ToList(), oneKind, null, false, 0, ownerRule: false, given).Suggestion;
        Suggestion? unbarred = barred is { Count: > 0 } && s.Rule != OwnerRule
            ? ComposeLate(model, combatReward, character, ascension, act, floor, deck, offered, rules, oneKind, null, sizeSkip, stage,
                ownerRule: false, given).Suggestion : s;
        string path = s.Rule == OwnerRule ? PathOwnerRule
            : unbarred != null && (unbarred.Card != s.Card || unbarred.Bars != s.Bars) ? PathBarredFallback : PathModel;
        string? trigger = path == PathOwnerRule ? $"relic-pair.{rules[s.Card].RelicPair}"
            : path == PathBarredFallback && model0 != null && barredWhy != null && barredWhy.TryGetValue(model0.Card, out string? why) ? $"barred.{why}" : null;
        return ApplyFallback(model, combatReward, character, ascension, act, floor, deck, offered, rules, barred, marked with
        {
            Suggestion = s with
            {
                Path = path, ModelCard = model0?.Card ?? s.Card, ModelBars = model0?.Bars ?? s.Bars, Trigger = trigger,
                BarredWhy = barredWhy?.OrderBy(p => p.Key).Select(p => (p.Key, p.Value)).ToList() ?? [],
            },
        }, given);
    }

    /// <summary>The "FallbackMode" switch in the advice file: "skip", "green" or "gap" turns the always-at-least-2-bars fallback on;
    /// absent, empty or anything else is off (the default, no change to any suggestion).</summary>
    public static string FallbackMode => Advice.Text("FallbackMode").Trim().ToLowerInvariant() is var m && m is "skip" or "green" or "gap" ? m : "off";

    /// <summary>The always-at-least-2-bars fallback (probe experiment, default off). With a mode on, a fight-reward suggestion that would end under
    /// 2 bars (<see cref="Suggestion.FallbackFrom"/>: "late-bar" the rising bar's demotion, "barred" a barred-fallback, "model-low" a low-confidence
    /// model card or Skip, "none" no suggestion) is replaced and shown at exactly 2 bars. "skip": Skip. "green": the rules' green card (the
    /// same choice as the rules lead: highest model take, offer order on ties; barred and never-suggested cards excluded), none: Skip.
    /// "gap": among cards that fill an open need (<see cref="PickState.Need"/>) the highest model take; with none, the highest-take card while
    /// the deck is under the act's <see cref="PickReasons.SkipDeckSize"/> (the deck-size Skip's threshold; no threshold counts as under), else
    /// Skip. Barred and never-suggested cards are never picked; sure, 2-bar, owner-rule and size-skip suggestions are not touched.</summary>
    private static Marked ApplyFallback(PickModel? model, bool combatReward, string character, int ascension, int act, int floor,
        IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered, IReadOnlyList<CardReasons> rules,
        IReadOnlySet<int>? barred, Marked marked, PickCall? given)
    {
        string mode = FallbackMode;
        if (mode == "off" || model == null || !combatReward || offered.Count == 0 || offered.Count != rules.Count) return marked;
        Suggestion? s = marked.Suggestion;
        if (s is { Bars: >= 2 }) return marked;
        PickCall? call = s == null ? given ?? model.Call(character, ascension, act, floor, deck, offered) : null;
        IReadOnlyList<double> take = s?.Take ?? call!.Take;
        double skipChance = s?.Skip ?? call!.Skip;
        if (take.Count != offered.Count) return marked;
        string from = s == null ? "none" : s.Rule == LateBarRule ? "late-bar" : s.Path == PathBarredFallback ? "barred" : "model-low";
        List<int> eligible = Enumerable.Range(0, offered.Count)
            .Where(i => barred?.Contains(i) != true && !PickReasons.NeverSuggested.Contains(offered[i].Id)).ToList();
        int Best(IEnumerable<int> from2) => from2.Aggregate(-1, (b, i) => b < 0 || take[i] > take[b] ? i : b);
        int pick = -1;
        if (mode == "green") pick = Best(eligible.Where(i => rules[i].Green));
        else if (mode == "gap")
        {
            pick = Best(eligible.Where(i => rules[i].State == PickState.Need));
            int cap = PickReasons.SkipDeckSize(act);
            if (pick < 0 && (cap <= 0 || deck.Count < cap)) pick = Best(eligible);
        }
        Suggestion basis = s ?? new Suggestion(-1, 1, skipChance, take, skipChance, model.Built, model.SkipMargin, model.Likely);
        Suggestion result = basis with
        {
            Card = pick, Bars = 2, Confidence = pick < 0 ? skipChance : take[pick], RulesLed = false, Rule = "fallback",
            Fallback = mode, FallbackFrom = from,
        };
        return marked with { Suggestion = result };
    }

    /// <summary>The model's value of each card on a grid screen that takes <paramref name="need"/> cards and has no Skip. Bars per card:
    /// 0 for a barred card, a never-suggested or late all-enemy one (<paramref name="never"/>) or one the rules mark too late; else 1,
    /// except 2 for a card that is both among the top <paramref name="need"/> scored cards by take chance and at or above the model's
    /// "likely" cut. Never 3. Why: the model was trained and validated on fight rewards only, so on a grid nothing is "sure". Only the
    /// take chances are used, never the model's Skip or sure pick. Null when there is no model, nothing offered or the counts differ.
    /// Pure; the reward logic of <see cref="Compose"/> is untouched.</summary>
    public static GridCall? GridValues(PickModel? model, string character, int ascension, int act, int floor,
        IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, IReadOnlySet<int>? barred, IReadOnlySet<int>? never, int need)
    {
        if (model == null || offered.Count == 0 || offered.Count != rules.Count) return null;
        PickCall call = model.Call(character, ascension, act, floor, deck, offered);
        if (call.Take.Count != offered.Count) return null;
        need = Math.Max(1, need);
        bool[] zero = Enumerable.Range(0, offered.Count)
            .Select(i => barred?.Contains(i) == true || never?.Contains(i) == true || rules[i].State == PickState.TooLate).ToArray();
        HashSet<int> top = Enumerable.Range(0, offered.Count).Where(i => !zero[i])
            .OrderByDescending(i => call.Take[i]).ThenBy(i => i).Take(need).ToHashSet();
        int[] bars = Enumerable.Range(0, offered.Count)
            .Select(i => zero[i] ? 0 : top.Contains(i) && call.Take[i] >= model.Likely ? 2 : 1).ToArray();
        return new GridCall(call.Take.ToList(), bars, model.Built, model.Likely, need);
    }

    /// <summary>The bars of the shop's cards. <paramref name="rules"/> is what the rules say after the gold limit
    /// (<see cref="ShopBudget"/>), so a card it dropped has no mark and takes no place. Kept cards are the marked ones that are not barred,
    /// never-suggested (<paramref name="never"/>) or too late; N is how many are kept. A kept card gets 1 bar, or 2 when it is among the top N
    /// kept cards by the model's take chance and at or above the model's "likely" cut (a rules-liked card below the cut stays 1 bar even
    /// if first; a card with no model score stays 1). Every other card has 0 bars. Never 3. Pure; with no model every kept card has 1 bar
    /// and the take chances are 0.</summary>
    public static GridCall ShopValues(PickModel? model, string character, int ascension, int act, int floor,
        IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, IReadOnlySet<int>? barred, IReadOnlySet<int>? never)
    {
        int n = offered.Count;
        bool[] kept = Enumerable.Range(0, n).Select(i => i < rules.Count && rules[i].Green && barred?.Contains(i) != true &&
            never?.Contains(i) != true).ToArray();
        int count = kept.Count(k => k);
        double[] take = new double[n];
        double likely = model?.Likely ?? double.PositiveInfinity;
        if (model != null && n > 0 && count > 0)
        {
            PickCall call = model.Call(character, ascension, act, floor, deck, offered);
            if (call.Take.Count == n) take = call.Take.Select(t => double.IsFinite(t) ? t : 0).ToArray();
        }
        HashSet<int> top = Enumerable.Range(0, n).Where(i => kept[i]).OrderByDescending(i => take[i]).ThenBy(i => i).Take(count).ToHashSet();
        int[] bars = Enumerable.Range(0, n).Select(i => !kept[i] ? 0 : top.Contains(i) && take[i] >= likely ? 2 : 1).ToArray();
        return new GridCall(take, bars, model?.Built ?? 0, model?.Likely ?? 0, count);
    }

    /// <summary>The <see cref="Suggestion.Path"/> values.</summary>
    public const string PathModel = "model", PathOwnerRule = "owner-rule", PathBarredFallback = "barred-fallback";

    /// <summary>The <see cref="Suggestion.Rule"/> of a card a relic pairing put in the lead (<see cref="CardReasons.RelicPair"/>).</summary>
    public const string OwnerRule = "owner-rule";

    private static Marked ComposeLate(PickModel? model, bool combatReward, string character, int ascension, int act,
        int floor, IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, bool oneKind, IReadOnlySet<int>? barred, bool sizeSkip, int stage, bool ownerRule, PickCall? given)
    {
        int late = LateBar.Effective(stage, act, deck.Count);
        Marked marked = ComposeCore(model, combatReward, character, ascension, act, floor, deck, offered, rules, oneKind, barred,
            sizeSkip, late, ownerRule, given);
        // The rising bar: from late stage 1 on only a sure card (3 bars) or a Skip is ever the suggestion.
        // Every 2-bar card suggestion drops to 1 bar, "No clear pick here.", whatever the rules say about the card, rules-led
        // ones included. Never into a Skip; a 3-bar pick, a Skip suggestion and a 1-bar call are left as they are. The one
        // exception is a card that fills an open all-enemy need (RulesLed here only comes from that path): hard rule:
        // a deck with no all-enemy card is in trouble.
        // Why: a replay of 477 OP winning runs showed strong runs took a 2-bar card 35 in 100 times in late Act 2 and 26 in
        // Act 3 (3-bar: 75 and 60), and the 2-bar cards the old "do the rules back it" test kept were taken less often
        // (30, 15) than the ones it dropped (45, 43).
        if (late > 0 && marked.Suggestion is { Card: >= 0, Bars: 2, RulesLed: false } two)
            return marked with { Suggestion = two with { Bars = 1, RulesLed = false, Rule = LateBarRule } };
        return ApplyBarCaps(marked, rules);
    }

    /// <summary>The "SkipMinChance" switch (top-level number; absent = off, probe experiment): a model Skip suggestion keeps 2 or more bars
    /// only when its skip chance is at least this value, else it drops to 1 bar (it stays the suggestion). Null when off.</summary>
    public static double? SkipMinChance => Advice.TopNumber("SkipMinChance") is var v and >= 0 ? v : null;

    /// <summary>The "PaysOffMaxBars" switch (absent = off, probe experiment): a rules-led suggestion whose card's state is PaysOff
    /// ("no-clear-pick" or "over-skip") shows at most this many bars. Null when off.</summary>
    public static int? PaysOffMaxBars => Advice.TopNumber("PaysOffMaxBars") is var v and >= 0 ? (int)Math.Round(v) : null;

    private static Marked ApplyBarCaps(Marked marked, IReadOnlyList<CardReasons> rules) =>
        CalibrateBars(ApplyOldBarCaps(marked, rules));

    /// <summary>The "CalibratedBars" switch (probe experiment, absent = off): {"cardTake2", "skipMax", "rulesLedMax"}, applied after the other
    /// caps. A model card suggestion (not rules-led) keeps 2 bars only when its model take is at least cardTake2, else 1; a Skip suggestion
    /// shows at most skipMax bars; a rules-led one at most rulesLedMax. 3-bar cards, the suggestion itself, and a missing key are left alone.</summary>
    private static Marked CalibrateBars(Marked marked)
    {
        if (marked.Suggestion is not { } s) return marked;
        Dictionary<string, double> cal = Advice.NumberMap("CalibratedBars");
        if (cal.Count == 0) return marked;
        int bars = s.Bars;
        if (s.Card >= 0 && !s.RulesLed && bars == 2 && cal.TryGetValue("cardTake2", out double t2) &&
            s.Card < s.Take.Count && s.Take[s.Card] < t2)
            bars = 1;
        if (s.Card < 0 && cal.TryGetValue("skipMax", out double sm) && bars > (int)Math.Round(sm)) bars = (int)Math.Round(sm);
        if (s.RulesLed && cal.TryGetValue("rulesLedMax", out double rm) && bars > (int)Math.Round(rm)) bars = (int)Math.Round(rm);
        return bars == s.Bars ? marked : marked with { Suggestion = s with { Bars = bars } };
    }

    private static Marked ApplyOldBarCaps(Marked marked, IReadOnlyList<CardReasons> rules)
    {
        if (marked.Suggestion is not { } s) return marked;
        if (SkipMinChance is double min && s.Card < 0 && s.Bars >= 2 && s.Rule != SizeSkipRule && s.Skip < min)
            return marked with { Suggestion = s with { Bars = 1 } };
        if (PaysOffMaxBars is int max && s.RulesLed && s.Card >= 0 && s.Card < rules.Count && s.LedBy is "no-clear-pick" or "over-skip" &&
            rules[s.Card].State == PickState.PaysOff && s.Bars > max)
            return marked with { Suggestion = s with { Bars = max } };
        return marked;
    }

    /// <summary>The <see cref="Suggestion.Rule"/> of a card suggestion the rising bar (<see cref="LateBar"/>) dropped to 1 bar.</summary>
    public const string LateBarRule = "late-bar";

    private static Marked ComposeCore(PickModel? model, bool combatReward, string character, int ascension, int act,
        int floor, IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, bool oneKind, IReadOnlySet<int>? barred, bool sizeSkip, int late, bool ownerRule = false, PickCall? given = null)
    {
        if (model == null)
        {
            IReadOnlyList<CardReasons> same = oneKind ? PickReasons.OneKind(rules) : rules;
            return new(same, PickReasons.SkipIsGood(act, same), 0);
        }

        // The model only speaks on a card reward after a fight. Anywhere else (the shop, other card picks) it has no
        // suggestion to put in a green's place, so the rules' greens stay.
        bool speaks = combatReward && offered.Count > 0 && offered.Count == rules.Count;
        List<CardReasons> cards = rules.Select(c =>
            speaks && c.Green && !(c.State == PickState.Need && c.Solves.Contains(SolveLists.Multi))
                ? new CardReasons(c.Name, [], [])
                : c).ToList();
        bool skip = false;
        int overridden = 0;
        Suggestion? suggestion = null;
        if (speaks)
        {
            PickCall call = given ?? model.Call(character, ascension, act, floor, deck, offered);
            int sure = call.SurePick >= 0 && barred?.Contains(call.SurePick) != true ? call.SurePick : -1;
            bool lean = sure >= 0 && rules[sure].Lean;
            if (sure >= 0 && !lean && model.GateOn(character, skip: false))
            {
                CardReasons was = rules[sure];
                string? line = was.Green || IsYellow(was.State) ? PickReasons.LineText(was) : null;
                cards[sure] = new(was.Name, [], [], PickState.Data, line);
                if (IsYellow(was.State) || was.State == PickState.TooLate) overridden = 1;
            }
            skip = call.SureSkip && model.GateOn(character, skip: true);

            int best = -1;
            for (int i = 0; i < call.Take.Count; i++)
                if (barred?.Contains(i) != true && (best < 0 || call.Take[i] > call.Take[best])) best = i;
            double bestTake = best < 0 ? 0 : call.Take[best];
            double margin = model.SkipMargin;
            if (lean && model.GateOn(character, skip: false))
                // A Sly card the deck barely discards for, or a capped Arrow card: the model's sure pick shows at 2 bars, its row as the rules gave it.
                suggestion = new(sure, 2, bestTake, call.Take, call.Skip, model.Built, margin, model.Likely);
            else if (sure >= 0 && model.GateOn(character, skip: false))
                suggestion = new(sure, 3, bestTake, call.Take, call.Skip, model.Built, margin, model.Likely);
            else if (skip)
                // A Skip suggestion never shows as sure: on players the model had not seen, strong winning runs
                // skipped on 52 of 98 sure-skip screens, under the 2-in-3 bar.
                suggestion = new(-1, MaxSkipBars, call.Skip, call.Take, call.Skip, model.Built, margin, model.Likely);
            else
            {
                // Below the sure tier, Skip must clearly beat the best card: winning runs skip less than the model
                // guesses.
                bool skipIt = best < 0 || call.Skip >= bestTake + margin;
                double conf = skipIt ? call.Skip : bestTake;
                suggestion = new(skipIt ? -1 : best,
                    best < 0 ? 1 : TierBars(conf, model.Likely), conf, call.Take, call.Skip, model.Built, margin, model.Likely);
            }
        }
        // No clear pick from the model (1 bar): a card the rules mark green is shown as the rules show it, with their
        // line, instead of "No clear pick here.".
        // A barred card's green does not count.
        // The same when the model's suggestion is Skip, which is never sure.
        // One scale for everything: the rules' card becomes the suggestion at RulesBars, the one the model rates highest when
        // the rules favour several. The rules paint no colours of their own.
        // A best-guess card (2 bars) also gives way to a card that fills an open all-enemy need: the deck holds too few of
        // them for the act.
        bool multiOpen = suggestion is { Bars: 2, Card: >= 0 } && Enumerable.Range(0, rules.Count).Any(i =>
            rules[i].Green && rules[i].Solves.Contains(SolveLists.Multi) && barred?.Contains(i) != true);
        // Deck-size Skip, part 1: a 2-bar model pick that fills no live need gives way to Skip at 2 bars.
        bool sizeSkipOn = sizeSkip && speaks && suggestion != null;
        if (sizeSkipOn && !multiOpen && suggestion is { Card: >= 0, Bars: 2 } two && rules[two.Card].State != PickState.Need)
            suggestion = SizeSkipCall(suggestion!);
        // Relic-pairing rule: pairs lead. A
        // card whose green row carries a relic pairing (CardReasons.RelicPair) and is not barred becomes the suggestion at 2 bars when
        // the model's own suggestion is Skip, or a card below 3 bars with no such pairing. A sure card (3 bars) stands. Of several paired
        // cards the model rates highest leads. The all-enemy hard rule above keeps its place. The rising bar and the deck-size Skip do not
        // stop it: it is a rule, not a guess.
        if (ownerRule && speaks && suggestion is { } cur && !multiOpen && !(cur.Card >= 0 && cur.Bars >= 3) &&
            !(cur.Card >= 0 && rules[cur.Card].RelicPair != null))
        {
            int lead = -1;
            for (int i = 0; i < rules.Count && i < cur.Take.Count; i++)
                if (rules[i].RelicPair != null && barred?.Contains(i) != true && (lead < 0 || cur.Take[i] > cur.Take[lead])) lead = i;
            if (lead >= 0)
            {
                List<CardReasons> plain = rules.Select((c, i) => c.Green && barred?.Contains(i) == true ? new CardReasons(c.Name, [], []) : c).ToList();
                return new(oneKind ? PickReasons.OneKind(plain) : plain, false, 0,
                    cur with { Card = lead, Bars = RulesBars, Confidence = cur.Take[lead], RulesLed = true, Rule = OwnerRule, LedBy = OwnerRule });
            }
        }
        if (suggestion is { Bars: <= 1 } or { Card: < 0 } || multiOpen)
        {
            List<CardReasons> plain = rules.Select((c, i) => c.Green && barred?.Contains(i) == true ? new CardReasons(c.Name, [], []) : c).ToList();
            IReadOnlyList<CardReasons> same = oneKind ? PickReasons.OneKind(plain) : plain;
            int led = -1;
            bool pairingOnly = false, lateBlocked = false;
            for (int i = 0; i < same.Count; i++)
            {
                // Part 2: a rules green that is only a pairing (no live need, not strong) loses to Skip at the size cap.
                if (sizeSkipOn && same[i].State == PickState.PaysOff)
                {
                    pairingOnly = true;
                    continue;
                }
                // "EarlyAttackNoSwap" (default off): the early-attack need does not swap one Attack for another.
                if (PickReasons.EarlyAttackNoSwap && suggestion!.Card >= 0 && i != suggestion.Card && rules[suggestion.Card].IsAttack &&
                    same[i].Solves.Contains(SolveLists.Attack) && !same[i].Solves.Contains(SolveLists.Multi))
                    continue;
                if (same[i].Green && (!multiOpen || same[i].Solves.Contains(SolveLists.Multi)) &&
                    (led < 0 || suggestion!.Take[i] > suggestion.Take[led]))
                {
                    // Rising bar: late in the run the rules no longer take over from a Skip or a 1-bar call. Only the open
                    // all-enemy need path (multiOpen) leads, and in Act 3 only when the card fills an open need.
                    if (late > 0 && (!multiOpen || (late >= 2 && same[i].State != PickState.Need)))
                    {
                        lateBlocked = true;
                        continue;
                    }
                    led = i;
                }
            }
            if (led >= 0)
                return new(same, false, 0, suggestion! with { Card = led, Bars = RulesBars, Confidence = suggestion!.Take[led], RulesLed = true,
                    LedBy = multiOpen ? "all-enemy-need" : suggestion.Card < 0 ? "over-skip" : "no-clear-pick" });
            if (lateBlocked && !pairingOnly && suggestion is { Card: >= 0, Bars: <= 1 })
                return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden, suggestion with { Rule = LateBarRule });
            if (pairingOnly)
                return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden, SizeSkipCall(suggestion!));
        }
        return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden, suggestion);
    }

    /// <summary>Red outlines (never suggested, late all-enemy) stay on a pick-one screen with no suggestion. Red is kept for
    /// the cards never worth suggesting. The game passes this to
    /// <see cref="OutlineName"/>; false would take red off there, as the white ones are, and the probe tests both values.</summary>
    public const bool RedOnNoBarRewards = true;

    /// <summary>A screen with at most one real option (not counting Skip, Proceed or Leave) has nothing to suggest: no box and no highlight, from the bot or from our rules.
    /// Every screen's offer asks this with the options as presented to this player.</summary>
    public static bool SoleOption(int realOptions) => realOptions <= 1;

    /// <summary>A map pick is a jump (a Winged Boots flight) when the player stands on a node, the pick is not one of that node's children and the game allows
    /// free travel (charges left). The start of an act (no current node) is never a jump. The same rule as the bot's winged-reachable flag.</summary>
    public static bool IsMapJump((int Col, int Row)? current, IEnumerable<(int Col, int Row)> children, (int Col, int Row) pick, bool freeTravelAllowed) =>
        freeTravelAllowed && current != null && !children.Contains(pick);

    /// <summary>Winged Boots charges left after the flight now being shown: 3 minus the times used minus this one, never below 0.</summary>
    public static int WingedLeftAfter(int timesUsed) => Math.Max(0, 3 - timesUsed - 1);

    /// <summary>A pick off the current node's children while free travel is not allowed (charges used up) can't be walked to: it is not offered, like a stale pick.</summary>
    public static bool MapPickOffered((int Col, int Row)? current, IEnumerable<(int Col, int Row)> children, (int Col, int Row) pick, bool freeTravelAllowed) =>
        freeTravelAllowed || current == null || children.Contains(pick);

    /// <summary>On the combat rewards screen the player simply takes every reward, which is no choice: a pick is worth a box and a highlight only when it is a
    /// trade-off, meaning a reward is left (the skip / proceed button), or taking it means discarding something (a discard-potion action, or a potion reward
    /// with the belt full: <paramref name="potionNeedsDiscard"/>).</summary>
    public static bool RewardWorthSuggesting(string? pickKind, string? pickId, bool potionNeedsDiscard) =>
        potionNeedsDiscard || pickKind is "skip" or "confirm" ||
        (pickKind == "potion" && pickId != null && pickId.StartsWith("DISCARD.POTION.", StringComparison.Ordinal));

    /// <summary>The outline of option <paramref name="index"/> when the bot's pick (<paramref name="botPick"/>, -1 for Skip) is the shown call: "green" for the
    /// picked option, null for every other (the rules' red and every other outline go).</summary>
    public static string? BotOutline(int botPick, int index) => botPick >= 0 && botPick == index ? "green" : null;

    /// <summary>The help-log colour name of the outline one offered card gets, null for none (<paramref name="redOnNoBar"/> is the
    /// red policy; the game passes <see cref="RedOnNoBarRewards"/>): "green" (the model's sure pick, 3 bars) or "red" (never
    /// suggested, or late all-enemy; see <see cref="RedOnNoBarRewards"/>). There is no white or "yellow" outline: bars 1 to 3 are the
    /// only confidence scale and only a sure card glows. With a suggestion only its card glows, and only when sure
    /// (<see cref="Glows"/>). A screen that takes 2 or more cards (the shop, a grid; <paramref name="pickOne"/> false) never reaches
    /// 3 bars, so it glows nothing and only red stays.</summary>
    public static string? OutlineName(bool neverSuggested, bool lateAllEnemy, PickState state, Suggestion? suggestion, int index, bool pickOne, bool redOnNoBar)
    {
        // Red is kept for the cards never worth suggesting.
        if ((neverSuggested || lateAllEnemy) && (redOnNoBar || !pickOne || suggestion != null)) return "red";
        if (!pickOne || suggestion is not { } s) return null;
        return index == s.Card && Glows(s, index) ? "green" : null;
    }

    /// <summary>Whether the suggested card glows on a reward screen: only the model's sure pick (3 bars, green). A best guess
    /// (2 bars) and "no clear pick" glow nothing.</summary>
    public static bool Glows(Suggestion suggestion, int index) => index == suggestion.Card && suggestion.Bars >= 3;

    /// <summary>Whether the Skip button turns green: only a 3-bar Skip, which today's rules never give. A 2-bar Skip is not lit.</summary>
    public static bool SkipGlows(Suggestion suggestion) => suggestion.Card < 0 && suggestion.Bars >= 3;

    /// <summary>The <see cref="Suggestion.Rule"/> of a Skip the deck-size rule put in place of a card.</summary>
    public const string SizeSkipRule = "size-skip";

    private static Suggestion SizeSkipCall(Suggestion call) =>
        call with { Card = -1, Bars = MaxSkipBars, Confidence = call.Skip, RulesLed = false, Rule = SizeSkipRule };

    /// <summary>The bars a card the rules favour gets when the model has no clear pick: some confidence, never sure. On 2,504
    /// reward screens of winning runs such cards were taken 24 to 43 in 100 by act (2026-12-06).</summary>
    public const int RulesBars = 2;

    /// <summary>The most bars a Skip suggestion gets: best guess, never sure.</summary>
    public const int MaxSkipBars = 2;

    /// <summary>Bars below the sure tier: 2 when the chance reaches the model's "likely" cut, else 1. The one rule for
    /// the suggestion and for the other rows of the tip (<see cref="SuggestionWords"/>).</summary>
    public static int TierBars(double chance, double likely) => chance >= likely ? 2 : 1;

    private static bool IsYellow(PickState state) =>
        state is not (PickState.Plain or PickState.EnoughBlock or PickState.FewCostly or PickState.TooLate) &&
        state is not (PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data);
}
