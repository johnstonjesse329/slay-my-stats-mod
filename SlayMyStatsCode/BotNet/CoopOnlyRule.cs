namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// Which actions need something that only exists in a multiplayer run: Mend at a rest site, a multiplayer-only card the player would take into the
/// deck, a multiplayer-only relic. A model that was never trained on co-op has no idea what those are worth, so the bot does not suggest them
/// there (see <see cref="BotNetLog.CoopMask"/>). Pure: plain facts in, no game types, so the probe tests it.
/// </summary>
public static class CoopOnlyRule
{
    /// <summary>The ids of the relics the game only offers in multiplayer runs (the game has one: MassiveScroll; its card pool
    /// is filtered on CardMultiplayerConstraint.MultiplayerOnly). The id is the model's Id.Entry.</summary>
    public static readonly IReadOnlySet<string> MultiplayerOnlyRelics = new HashSet<string>(StringComparer.Ordinal) { "MASSIVE_SCROLL" };

    /// <summary>True when taking the action needs a multiplayer-only thing.</summary>
    /// <param name="isMendOption">A rest-site option that is Mend.</param>
    /// <param name="cardMultiplayerOnly">The action takes a card (or a bundle with a card) whose constraint is MultiplayerOnly.</param>
    /// <param name="cardAlreadyOwned">That card is already in the acting player's piles (a remove / upgrade / transform pick): nothing is acquired.</param>
    /// <param name="relicId">The relic the action would give (treasure, shop, reward, event or ancient option), or null.</param>
    public static bool IsCoopOnly(bool isMendOption, bool cardMultiplayerOnly, bool cardAlreadyOwned, string? relicId)
    {
        if (isMendOption) return true;
        if (cardMultiplayerOnly && !cardAlreadyOwned) return true;
        return relicId != null && MultiplayerOnlyRelics.Contains(relicId);
    }
}
