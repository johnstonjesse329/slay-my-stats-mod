using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions in the shop, offered to the top bar's button (see <see cref="AdviceButton"/>) while the shop's
/// inventory is open. Its lines and outlines are for the cards still for sale when the button is clicked.
/// </summary>
[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
public static class ShopAdvicePatch
{
    [HarmonyPostfix]
    public static void Postfix(NMerchantInventory __instance, MerchantInventory inventory)
    {
        try
        {
            if (CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null) return;
            if (!inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries).Any()) return;
            CardAdvicePatch.Offer(__instance, "shop", () => __instance.IsOpen, () => inventory.CharacterCardEntries
                .Concat(inventory.ColorlessCardEntries)
                .Where(e => e.CreationResult != null).Select(e => e.CreationResult!.Card).ToList(),
                CardAdvicePatch.Painter(() => __instance.GetAllSlots().OfType<NMerchantCard>()
                    .Select(slot => Traverse.Create(slot).Field("_cardNode").GetValue<NCard?>()).OfType<NCard>()));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions in the shop: {e}");
        }
    }
}
