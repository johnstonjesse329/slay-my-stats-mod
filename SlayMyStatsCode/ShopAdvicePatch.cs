using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions in the shop, offered to the top bar's button (see <see cref="AdviceButton"/>) while the shop's
/// inventory is open. Its marks are for the cards still for sale when the button is clicked, and the marked buys, cards and the
/// removal line, are affordable together at the entries' real costs (<see cref="ShopBudget"/>): a card that can't be bought with
/// the rest gets no mark and no line (owner, 2026-12-05, 2026-12-07). When the
/// card removal service is still there it adds a line naming the card to remove (<see cref="ShopRules"/>) and tints
/// the removal's cost green or yellow; the game resets that label's colour, so it is held every frame while shown.
/// </summary>
[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
public static class ShopAdvicePatch
{
    [HarmonyPostfix]
    public static void Postfix(NMerchantInventory __instance, MerchantInventory inventory)
    {
        try
        {
            bool noData = CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null;
            // Every card still in stock, each with its own entry for the cost (a sale is already taken off, MerchantCardEntry.cs:121-124).
            List<MerchantCardEntry> Stock() => inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries)
                .Where(e => e.CreationResult != null).ToList();
            List<CardModel> OnSale() => Stock().Select(e => e.CreationResult!.Card).ToList();
            if (!inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries).Any() &&
                inventory.CardRemovalEntry == null) return;
            if (noData)
            {
                CardAdvicePatch.NoteOpen("shop", OnSale, false, false, noData: "no-data");
                return;
            }
            RemovalMark mark = new(__instance, inventory);
            List<CardReasons> Budget(RunFacts run, IReadOnlyList<CardFacts> facts, List<CardReasons> rules)
            {
                List<MerchantCardEntry> stock = Stock();
                ShopBudgetResult budget = ShopBudget.Apply(run, facts, rules, stock.Select(e => new ShopRow(e.Cost, e.IsOnSale)).ToList(),
                    LocalContext.GetMe(RunManager.Instance.DebugOnlyGetState()!)!.Gold, mark.Line()?.Cost);
                mark.Allowed = budget.Removal;
                return [.. budget.Cards];
            }
            CardAdvicePatch.Offer(__instance, "shop", () => __instance.IsOpen, OnSale, pickOne: false,
                CardAdvicePatch.Painter(() => __instance.GetAllSlots().OfType<NMerchantCard>()
                    .Select(slot => Traverse.Create(slot).Field("_cardNode").GetValue<NCard?>()).OfType<NCard>()),
                mark.Words, mark.Paint, Budget);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions in the shop: {e}");
        }
    }

    /// <summary>The removal service's line and the tint on its cost label while the suggestions are on.</summary>
    private sealed class RemovalMark(NMerchantInventory screen, MerchantInventory inventory)
    {
        private ShopTint _tint = ShopTint.None;
        private SceneTree? _tree;

        private NMerchantCardRemoval? Slot => screen.GetAllSlots().OfType<NMerchantCardRemoval>().FirstOrDefault();

        private MegaLabel? Label => Slot is { } slot && GodotObject.IsInstanceValid(slot)
            ? Traverse.Create(slot).Field("_costLabel").GetValue<MegaLabel?>() : null;

        private static Color Colour(ShopTint tint) => tint == ShopTint.Green ? StsColors.green : NCardHighlight.gold;

        /// <summary>False when the shop's gold limit left no room for the removal next to the cards marked (<see cref="ShopBudget"/>).</summary>
        public bool Allowed { get; set; } = true;

        /// <summary>The removal advice and its cost, before the gold limit; null when there is no removal to speak of.</summary>
        public (string Text, ShopTint Tint, int Cost)? Line()
        {
            try
            {
                if (inventory.CardRemovalEntry is not { IsStocked: true, Used: false } entry ||
                    RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
                    return null;
                ShopFacts facts = new(me.Deck.Cards.Select(Card).ToList(),
                    me.Relics.Select(r => r.Id.ToString()).ToList(), entry.Cost, me.Gold,
                    me.ExtraFields.CardShopRemovalsUsed, CardAdvicePatch.BlockCovered());
                return ShopRules.Advise(facts) is { } line ? (line.Text, line.Tint, entry.Cost) : null;
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't work out the card removal suggestion: {e}");
                return null;
            }
        }

        /// <summary>The line to add to the tip; null when there is no removal to speak of or no gold left for it.</summary>
        public string? Words()
        {
            _tint = ShopTint.None;
            try
            {
                bool allowed = Allowed;
                Allowed = true;
                if (!allowed || Line() is not { } line) return null;
                _tint = line.Tint;
                return line.Text;
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't work out the card removal suggestion: {e}");
                return null;
            }
        }

        private static ShopCard Card(CardModel c) => new(c.Id.ToString(), c.Title, c.Type == CardType.Curse,
            c.Keywords.Contains(CardKeyword.Ethereal), c.IsRemovable, c.Tags.Contains(CardTag.Strike),
            c.Tags.Contains(CardTag.Defend), c.Rarity == CardRarity.Basic, c.Enchantment != null);

        private void Hold()
        {
            if (Label is { } label && GodotObject.IsInstanceValid(label) && _tint != ShopTint.None)
                label.Modulate = Colour(_tint);
        }

        /// <summary>Tints the cost label while on; off, puts back what the game would show.</summary>
        public void Paint(bool on)
        {
            try
            {
                if (_tree != null && GodotObject.IsInstanceValid(_tree)) _tree.ProcessFrame -= Hold;
                _tree = null;
                MegaLabel? label = Label;
                if (!on || _tint == ShopTint.None)
                {
                    if (label != null && GodotObject.IsInstanceValid(label) && inventory.CardRemovalEntry is { } entry)
                        label.Modulate = entry.EnoughGold ? StsColors.cream : StsColors.red;
                    return;
                }
                _tree = screen.GetTree();
                _tree.ProcessFrame += Hold;
                Hold();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't mark the card removal: {e}");
            }
        }
    }
}
