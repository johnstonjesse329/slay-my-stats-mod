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
public sealed record Suggestion(int Card, int Bars, double Confidence, IReadOnlyList<double> Take, double Skip, long ModelBuilt,
    double SkipMargin = 0, double Likely = PickModel.DefaultLikely, bool RulesLed = false, string? Rule = null);

/// <summary>
/// Draft, for the owner to approve: how the rules and the pick model (<see cref="PickModel"/>) share the marks on one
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
    /// <param name="combatReward">True for a card reward after a fight; the model only reads those.</param>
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
    public static Marked Compose(PickModel? model, bool combatReward, string character, int ascension, int act,
        int floor, IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, bool oneKind, IReadOnlySet<int>? barred = null, bool sizeSkip = false, int stage = 0)
    {
        int late = LateBar.Effective(stage, act, deck.Count);
        Marked marked = ComposeCore(model, combatReward, character, ascension, act, floor, deck, offered, rules, oneKind, barred,
            sizeSkip, late);
        // The rising bar (owner, 2026-12-07): from late stage 1 on only a sure card (3 bars) or a Skip is ever the suggestion.
        // Every 2-bar card suggestion drops to 1 bar, "No clear pick here.", whatever the rules say about the card, rules-led
        // ones included. Never into a Skip; a 3-bar pick, a Skip suggestion and a 1-bar call are left as they are. The one
        // exception is a card that fills an open all-enemy need (RulesLed here only comes from that path): owner hard rule,
        // "If you don't have at least one AOE card, you're dead".
        // Why: a replay of 477 OP winning runs showed strong runs took a 2-bar card 35 in 100 times in late Act 2 and 26 in
        // Act 3 (3-bar: 75 and 60), and the 2-bar cards the old "do the rules back it" test kept were taken less often
        // (30, 15) than the ones it dropped (45, 43).
        if (late > 0 && marked.Suggestion is { Card: >= 0, Bars: 2, RulesLed: false } two)
            return marked with { Suggestion = two with { Bars = 1, RulesLed = false, Rule = LateBarRule } };
        return marked;
    }

    /// <summary>The <see cref="Suggestion.Rule"/> of a card suggestion the rising bar (<see cref="LateBar"/>) dropped to 1 bar.</summary>
    public const string LateBarRule = "late-bar";

    private static Marked ComposeCore(PickModel? model, bool combatReward, string character, int ascension, int act,
        int floor, IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, bool oneKind, IReadOnlySet<int>? barred, bool sizeSkip, int late)
    {
        if (model == null)
        {
            IReadOnlyList<CardReasons> same = oneKind ? PickReasons.OneKind(rules) : rules;
            return new(same, PickReasons.SkipIsGood(act, same), 0);
        }

        // The model only speaks on a card reward after a fight. Anywhere else (the shop, other card picks) it has no
        // suggestion to put in a green's place, so the rules' greens stay (owner, 2026-12-05, on Sleight of Flesh and
        // Poke unmarked in shops while yellow cards were outlined: "Why tf is poke not highlighted here?").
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
            PickCall call = model.Call(character, ascension, act, floor, deck, offered);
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
                // A Sly card the deck barely discards for, or a capped Arrow card (owner, 2026-12-06): the model's sure pick shows at 2 bars, its row as the rules gave it.
                suggestion = new(sure, 2, bestTake, call.Take, call.Skip, model.Built, margin, model.Likely);
            else if (sure >= 0 && model.GateOn(character, skip: false))
                suggestion = new(sure, 3, bestTake, call.Take, call.Skip, model.Built, margin, model.Likely);
            else if (skip)
                // A Skip suggestion never shows as sure: on players the model had not seen, strong winning runs
                // skipped on 52 of 98 sure-skip screens, under the 2-in-3 bar (owner capped it, 2026-12-05).
                suggestion = new(-1, MaxSkipBars, call.Skip, call.Take, call.Skip, model.Built, margin, model.Likely);
            else
            {
                // Below the sure tier, Skip must clearly beat the best card: winning runs skip less than the model
                // guesses (owner chose a 0.15 margin for the offline test, 2026-12-05).
                bool skipIt = best < 0 || call.Skip >= bestTake + margin;
                double conf = skipIt ? call.Skip : bestTake;
                suggestion = new(skipIt ? -1 : best,
                    best < 0 ? 1 : TierBars(conf, model.Likely), conf, call.Take, call.Skip, model.Built, margin, model.Likely);
            }
        }
        // No clear pick from the model (1 bar): a card the rules mark green is shown as the rules show it, with their
        // line, instead of "No clear pick here." (owner, 2026-12-05, on Banshee's Cry unmarked with Sentry Mode held: "I have
        // a power that feeds this card a free ethereal card every turn already on its own. Why wouldn't I take this?").
        // A barred card's green does not count.
        // The same when the model's suggestion is Skip, which is never sure (owner, 2026-12-05, on Skip lit over Invoke+
        // with 8 costly cards in the deck: "Why no invoke here?").
        // One scale for everything (owner, 2026-12-06: "If we're sure, we're sure. If it's some degree of confidence, that's
        // what that means too."): the rules' card becomes the suggestion at RulesBars, the one the model rates highest when
        // the rules favour several. The rules paint no colours of their own.
        // A best-guess card (2 bars) also gives way to a card that fills an open all-enemy need: the deck holds too few of
        // them for the act (owner, 2026-12-06: "If you don't have at least one AOE card, you're dead").
        bool multiOpen = suggestion is { Bars: 2, Card: >= 0 } && Enumerable.Range(0, rules.Count).Any(i =>
            rules[i].Green && rules[i].Solves.Contains(SolveLists.Multi) && barred?.Contains(i) != true);
        // Deck-size Skip (owner, 2026-12-06: "Agreed with B as long as there's not a clear deficit in block or turns. Skipping
        // won't fix the deck at that point."), part 1: a 2-bar model pick that fills no live need gives way to Skip at 2 bars.
        bool sizeSkipOn = sizeSkip && speaks && suggestion != null;
        if (sizeSkipOn && !multiOpen && suggestion is { Card: >= 0, Bars: 2 } two && rules[two.Card].State != PickState.Need)
            suggestion = SizeSkipCall(suggestion!);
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
                return new(same, false, 0, suggestion! with { Card = led, Bars = RulesBars, Confidence = suggestion!.Take[led], RulesLed = true });
            if (lateBlocked && !pairingOnly && suggestion is { Card: >= 0, Bars: <= 1 })
                return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden, suggestion with { Rule = LateBarRule });
            if (pairingOnly)
                return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden, SizeSkipCall(suggestion!));
        }
        return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden, suggestion);
    }

    /// <summary>Whether the suggested card glows on a reward screen: only the model's sure pick (3 bars, green). A best guess
    /// (2 bars) and "no clear pick" glow nothing (owner, 2026-12-07: players read any confidence as "the right call").</summary>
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
