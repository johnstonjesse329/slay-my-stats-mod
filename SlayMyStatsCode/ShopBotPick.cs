namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The shop's reading of a bot pick that names a relic or a potion on the shelf: the bot's pick is the suggestion on every covered
/// screen, so such a pick is shown (its cost tinted, its name in the tip) whenever the entry is still for sale. No game code, so the
/// probe tests it.
/// </summary>
public static class ShopBotPick
{
    /// <summary>The decision for a pick that is shown.</summary>
    public const string ShowBot = "show bot";

    /// <summary>The reason logged when the entry is gone (sold, or not where the bot saw it).</summary>
    public const string NoEntry = "skipped_no_entry";

    /// <summary>Whether a shop entry id names a relic or a potion.</summary>
    public static bool IsItem(string id) =>
        id.StartsWith("RELIC.", StringComparison.Ordinal) || id.StartsWith("POTION.", StringComparison.Ordinal);

    /// <summary>"show bot" when the pick's slot on the shelf still holds the entry it named, else the reason it can't be shown.</summary>
    /// <param name="entryIds">The shelf's entries in order, each by its id; null for an entry no longer for sale.</param>
    public static string Decide(string id, int slot, IReadOnlyList<string?> entryIds) =>
        IsItem(id) && slot >= 0 && slot < entryIds.Count && entryIds[slot] == id ? ShowBot : NoEntry;
}
