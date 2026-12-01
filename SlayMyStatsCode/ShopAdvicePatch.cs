using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions in the shop: the same bottle as on the card reward screen (see <see cref="CardAdvicePatch"/>),
/// on the shop's sheet to the right of the top row of cards, so it slides in and out with it. Its lines are for the
/// cards still for sale when it is clicked.
/// </summary>
[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
public static class ShopAdvicePatch
{
    // On the sheet (SlotsContainer in merchant_inventory.tscn), clear of the fifth card and the torn right edge.
    private static readonly Vector2 Spot = new(1522, 275);

    [HarmonyPostfix]
    public static void Postfix(NMerchantInventory __instance, MerchantInventory inventory)
    {
        try
        {
            if (CardAdvicePatch.SwitchedOff) return;
            if (CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null) return;
            if (!inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries).Any()) return;
            Control sheet = Traverse.Create(__instance).Field("_slotsContainer").GetValue<Control>();
            TextureRect icon = CardAdvicePatch.MakeIcon(() => inventory.CharacterCardEntries
                .Concat(inventory.ColorlessCardEntries)
                .Where(e => e.CreationResult != null).Select(e => e.CreationResult!.Card).ToList());
            icon.Size = icon.CustomMinimumSize;
            icon.Position = Spot;
            sheet.AddChild(icon);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't add the card suggestions icon to the shop: {e}");
        }
    }
}
