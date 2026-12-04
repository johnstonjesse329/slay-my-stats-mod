namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the card screen shows once the pick model has had its say.</summary>
/// <param name="Cards">What the suggestions say about each offered card, in the order given.</param>
/// <param name="Skip">Whether the Skip button is the suggestion.</param>
/// <param name="Overridden">1 when a data green replaced a yellow or red rule mark, else 0 (the probe counts these).</param>
public sealed record Marked(IReadOnlyList<CardReasons> Cards, bool Skip, int Overridden);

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
    public static Marked Compose(PickModel? model, bool combatReward, string character, int ascension, int act,
        int floor, IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered,
        IReadOnlyList<CardReasons> rules, bool oneKind)
    {
        if (model == null)
        {
            IReadOnlyList<CardReasons> same = oneKind ? PickReasons.OneKind(rules) : rules;
            return new(same, PickReasons.SkipIsGood(act, same), 0);
        }

        List<CardReasons> cards = rules.Select(c =>
            c.Green && !(act == 1 && c.State == PickState.Need && c.Solves.Contains(SolveLists.Multi))
                ? new CardReasons(c.Name, [], [])
                : c).ToList();
        bool skip = false;
        int overridden = 0;
        if (combatReward && offered.Count > 0 && offered.Count == rules.Count)
        {
            PickCall call = model.Call(character, ascension, act, floor, deck, offered);
            if (call.SurePick >= 0 && model.GateOn(character, skip: false))
            {
                CardReasons was = rules[call.SurePick];
                string? line = was.Green || IsYellow(was.State) ? PickReasons.LineText(was) : null;
                cards[call.SurePick] = new(was.Name, [], [], PickState.Data, line);
                if (IsYellow(was.State) || was.State == PickState.TooLate) overridden = 1;
            }
            skip = call.SureSkip && model.GateOn(character, skip: true);
        }
        return new(oneKind ? PickReasons.OneKind(cards) : cards, skip, overridden);
    }

    private static bool IsYellow(PickState state) =>
        state is not (PickState.Plain or PickState.EnoughBlock or PickState.FewCostly or PickState.TooLate) &&
        state is not (PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data);
}
