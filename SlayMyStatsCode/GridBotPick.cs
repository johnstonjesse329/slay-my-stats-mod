using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Reads the bot's answer for an "add cards" grid (an event or relic that offers generated cards to add to the deck) against the prompt it was asked about.
/// The bot sees the grid as a card-select frame (the host's SimpleGridRewards prompt): one SelectCard action per candidate, in the candidates' order
/// (sorted with the prompt's comparison when it has one, as the screen shows them), and a Skip action only when the prompt takes zero cards. This maps the answer back to the
/// candidate by identity and refuses anything that is not one of this prompt's candidates. No game code, so the probe tests it.
/// </summary>
public static class GridBotPick
{
    /// <summary>The bot is asked about a grid that takes exactly one card (a choose-1); a bigger pick is asked pick by pick upstream and is not shown here.</summary>
    public const string MultiPick = "skipped_multi_pick";

    /// <summary>The reason logged when the answer names no candidate of the prompt.</summary>
    public const string NotCandidate = "skipped_not_candidate";

    /// <summary>The reason logged when the bot answered with something the grid has no button for (a potion, a confirm...).</summary>
    public const string NotShown = "skipped_not_shown";

    /// <summary>Why the grid is not asked at all: null when it is a choose-1 the bot answers. <paramref name="effMax"/> is how many cards the prompt takes.</summary>
    public static string? NotAsked(int effMax) => effMax == 1 ? null : MultiPick;

    /// <summary>The candidate the bot named: its index into <paramref name="candidateIds"/> (the bot's candidate order), -1 for Skip; or a reason to demote (null index).</summary>
    /// <param name="candidateIds">The prompt's candidates by card id ("CARD.X" as the bot's frame names them), in the bot's order.</param>
    /// <param name="skipLegal">The prompt takes zero cards, so Skip was one of the bot's actions.</param>
    public static (int? Index, string? Demote) Resolve(BotPickAction pick, IReadOnlyList<string> candidateIds, bool skipLegal)
    {
        if (pick.Kind == "skip") return skipLegal ? (-1, null) : (null, NotCandidate);
        if (pick.Kind != "card_select") return (null, pick.Kind == "potion" ? "skipped_potion" : NotShown);
        return pick.Slot >= 0 && pick.Slot < candidateIds.Count && candidateIds[pick.Slot] == pick.Id ? (pick.Slot, null) : (null, NotCandidate);
    }
}
