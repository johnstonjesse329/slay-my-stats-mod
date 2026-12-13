namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Which Neow or Ancient relic screen a confirmed option belongs to, so the help log entry made for that screen gets
/// "taken" (<see cref="HelpLog.AncientTaken"/>). No Godot or game code, so the probe can link it.
///
/// The game empties the screen's options when the player clicks (<c>NEventRoom.OptionButtonClicked</c> calls
/// <c>Layout.ClearOptions()</c>) and only afterwards runs the option (<c>EventOption.Chosen</c> sets WasChosen). So the offer
/// cannot be dropped when the options clear: it moves to "awaiting" and stays there until the next offer, a run
/// start or a choice. An offer abandoned unchosen (the run ended on that screen) keeps no "taken", which is allowed.
/// </summary>
internal sealed class AncientTracker
{
    private sealed record Offer(int Floor, string Encounter, IReadOnlyList<string> Ids, IReadOnlyList<object> Options);

    private Offer? _open;
    private Offer? _awaiting;

    /// <summary>A screen showed these options (<paramref name="options"/> are the game's option objects, same order as
    /// <paramref name="ids"/>). It replaces any offer still waiting for a choice.</summary>
    public void Open(int floor, string encounter, IReadOnlyList<string> ids, IReadOnlyList<object> options)
    {
        _awaiting = null;
        _open = new Offer(floor, encounter, ids, options);
    }

    /// <summary>The screen's options were emptied (a click, a page change or a rebuild): the offer waits for its choice.</summary>
    public void OptionsCleared()
    {
        if (_open == null) return;
        _awaiting = _open;
        _open = null;
    }

    /// <summary>Forgets everything (a run started or loaded).</summary>
    public void Reset()
    {
        _open = null;
        _awaiting = null;
    }

    /// <summary>The game ran <paramref name="option"/> (the same object, by reference) and it gives <paramref name="relic"/>.
    /// Fills "taken" on the entry of the offer that option belongs to, once, then the offer is done. Returns whether it filled one.</summary>
    public bool Chosen(object option, string relic)
    {
        Offer? offer = _awaiting != null && Holds(_awaiting, option) ? _awaiting : _open != null && Holds(_open, option) ? _open : null;
        if (offer == null) return false;
        if (offer == _awaiting) _awaiting = null;
        else _open = null;
        return HelpLog.AncientTaken(offer.Floor, offer.Encounter, offer.Ids, relic);
    }

    private static bool Holds(Offer offer, object option) => offer.Options.Any(o => ReferenceEquals(o, option));
}
