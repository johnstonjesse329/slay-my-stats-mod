using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Models;

using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Reads the game's shop objects for <see cref="ShopLog"/>. Game types but no Godot nodes, so the probe can link it.
/// </summary>
public static class ShopShelf
{
    /// <summary>What is on a shop entry ("CARD.X", "RELIC.X", "POTION.X", "CARD_REMOVAL", "BLITZ.&lt;entry type&gt;"), or null
    /// for an empty one.</summary>
    public static string? Id(MerchantEntry entry) => entry switch
    {
        MerchantCardEntry { CreationResult: { } made } => Model(made.Card.Id),
        MerchantRelicEntry { Model: { } relic } => Model(relic.Id),
        MerchantPotionEntry { Model: { } potion } => Model(potion.Id),
        MerchantCardRemovalEntry => "CARD_REMOVAL",
        BlitzMerchantEntry => RoomActionIds.Safe("BLITZ." + entry.GetType().Name),
        _ => null,
    };

    /// <summary>Everything that can still be bought, with the price the shop shows.</summary>
    public static IReadOnlyList<ShopItem> Read(MerchantInventory inventory)
    {
        List<ShopItem> shelf = [];
        foreach (MerchantEntry entry in inventory.AllEntries)
        {
            if (!entry.IsStocked || entry.Id is not { } slot || Id(entry) is not { } id) continue;
            shelf.Add(new ShopItem((int)slot, id, entry.Cost, entry is MerchantCardEntry { IsOnSale: true }));
        }
        return shelf;
    }

    /// <summary>A purchase is starting: holds what is bought, its price and the gold before, all of which the purchase itself
    /// changes. Nothing is held for an empty entry, which the game refuses.</summary>
    public static void Begin(MerchantEntry entry, bool ignoreCost, int floor, int seat)
    {
        if (!entry.IsStocked || Id(entry) is not { } id) return;
        ShopLog.Begin(entry, floor, seat, id, ignoreCost ? 0 : entry.Cost, entry.Player.Gold);
    }

    private static string Model(ModelId id) => RoomActionIds.Safe(id.Category + "." + id.Entry);
}
