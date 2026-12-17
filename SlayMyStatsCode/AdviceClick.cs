namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// What one press of the top bar's question mark does, with no Godot in it so the probe drives the very code the button runs
/// (<see cref="AdviceButton"/>). The press asks the screen's toggle for its words; a press that opens the suggestion (words given) is
/// a click on that screen and is counted through its <c>asked</c> callback, whichever suggestion (the bot's or ours) the screen then shows.
/// A press that puts the words away (null), or finds nothing to show, is not counted. Screens never mark their own help entry as asked.
/// </summary>
internal static class AdviceClick
{
    /// <summary>One press: the words the toggle gave (null when it put them away or had none), after counting the click when it opened them.</summary>
    internal static string? Activate(Func<string?> toggle, Action? asked, Action<Exception>? onError = null)
    {
        string? words = toggle();
        if (words == null || asked == null) return words;
        try
        {
            asked();
        }
        catch (Exception e)
        {
            onError?.Invoke(e);
        }
        return words;
    }
}
