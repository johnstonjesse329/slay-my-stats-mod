namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Draft, for the owner to approve (2026-12-07: "Ideally the deck is set up by the middle of act 2 more or less and we need
/// much better reasons to take things at that point"): a rising bar for a card suggestion late in the run. Stage 0 is the
/// run before the middle of Act 2, stage 1 the second half of Act 2, stage 2 Act 3. From stage 1 on only a sure card
/// (3 bars) or a Skip is ever the suggestion: every 2-bar card, rules-led ones included, drops to 1 bar ("No clear pick
/// here."), never to Skip, and the rules no longer take over from a Skip or a 1-bar call. The one exception is a card that
/// fills an open all-enemy need (owner hard rule). A 3-bar pick and a Skip suggestion are never touched
/// (<see cref="PickMarks.Compose"/>). Switched by "LateBar" in the advice file. No Godot or game code.
/// </summary>
public static class LateBar
{
    /// <summary>The "LateBar" switch in the advice file; false turns the whole rule off.</summary>
    public static bool Enabled => Advice.Flag("LateBar");

    /// <summary>How far through Act 2's map rows the second half starts (advice "LateBarSecondHalf", 0.5 when missing).</summary>
    public static double SecondHalf => Advice.Number("LateBarSecondHalf") is > 0 and var h ? h : 0.5;

    /// <summary>The stage of a screen: 0 for Act 1 and the first half of Act 2, 1 for the second half of Act 2, 2 from Act 3.</summary>
    /// <param name="act">1 to 3.</param>
    /// <param name="index">Which of the act's map rows the player is on, counting from 0 (the position in the act's
    /// <c>map_point_history</c>).</param>
    /// <param name="length">How many map rows the act has; unknown (0 or less) in Act 2 counts as stage 0.</param>
    public static int Stage(int act, int index, int length) =>
        act >= 3 ? 2 : act == 2 && length > 0 && index >= 0 && (double)index / length >= SecondHalf ? 1 : 0;

    /// <summary>The stage in force: 0 when the switch is off; stage 1 counts as 2 when the deck already holds the act's
    /// <see cref="PickReasons.SkipDeckSize"/> cards (the size guide).</summary>
    public static int Effective(int stage, int act, int deckCount)
    {
        if (stage <= 0 || !Enabled) return 0;
        int cap = PickReasons.SkipDeckSize(act);
        return stage == 1 && cap > 0 && deckCount >= cap ? 2 : Math.Min(stage, 2);
    }
}
