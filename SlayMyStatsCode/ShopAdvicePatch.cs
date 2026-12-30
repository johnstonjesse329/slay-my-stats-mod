using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions in the shop, offered to the top bar's button (see <see cref="AdviceButton"/>) while the shop's
/// inventory is open. Its marks are for the cards still for sale when the button is clicked, and the marked buys, cards and the
/// removal line, are affordable together at the entries' real costs (<see cref="ShopBudget"/>): a card that can't be bought with
/// the rest gets no mark and no line. When the
/// card removal service is still there it adds a line naming the card to remove (<see cref="ShopRules"/>) and tints
/// the removal's cost green or yellow; the game resets that label's colour, so it is held every frame while shown.
/// </summary>
[HarmonyPatch(typeof(NMerchantInventory), nameof(NMerchantInventory.Initialize))]
public static class ShopAdvicePatch
{
    [HarmonyPostfix]
    public static void Postfix(NMerchantInventory __instance, MerchantInventory inventory)
    {
        Inventories.AddOrUpdate(__instance, inventory);
        Open(__instance, inventory);
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<NMerchantInventory, MerchantInventory> Inventories = new();

    /// <summary>A purchase went through: the bot is asked about the shop again, as it now stands, and its pick (or ours, when it has none) is offered afresh in place of the earlier one.
    /// Nothing happens when the bot does not cover the shop or no ask could be made (the earlier suggestion then stands, and its pick is read against the shop as it is).</summary>
    internal static void Reask(NMerchantInventory screen)
    {
        try
        {
            if (!Inventories.TryGetValue(screen, out MerchantInventory? inventory)) return;
            BotPickSlot? before = BotPicks.For(screen);
            if (before == null) return;
            BotNetLive.OnShop(screen, inventory);
            if (ReferenceEquals(BotPicks.For(screen), before)) return;
            Open(screen, inventory);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't ask the bot about the shop again: {e}");
        }
    }

    private static void Open(NMerchantInventory __instance, MerchantInventory inventory)
    {
        try
        {
            // A screen the bot covers waits for its answer (at most 1.5 s) before anything is offered: ours is never offered first and swapped.
            BotPickSlot? slot = BotPicks.For(__instance);
            if (slot == null)
            {
                Make(__instance, inventory, null);
                return;
            }
            slot.WhenResolved(s =>
            {
                try
                {
                    if (s.State == BotPickState.Closed || BotPicks.IsLive(s)) Make(__instance, inventory, s);
                    else BotPicks.Settle(s, false);
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Advice: couldn't offer the card suggestions in the shop: {e}");
                }
            });
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions in the shop: {e}");
        }
    }

    /// <summary>Makes the shop's help entry and offers its suggestions; <paramref name="slot"/> is the bot's wait for this shop (null when the bot does not cover it).</summary>
    private static void Make(NMerchantInventory __instance, MerchantInventory inventory, BotPickSlot? slot)
    {
        {
            bool noData = CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null;
            // Every card still in stock, each with its own entry for the cost (a sale is already taken off, MerchantCardEntry.cs:121-124).
            List<MerchantCardEntry> Stock() => inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries)
                .Where(e => e.CreationResult != null).ToList();
            List<CardModel> OnSale() => Stock().Select(e => e.CreationResult!.Card).ToList();
            if (!inventory.CharacterCardEntries.Concat(inventory.ColorlessCardEntries).Any() &&
                inventory.CardRemovalEntry == null)
            {
                if (slot != null) BotPicks.Settle(slot, false);
                return;
            }
            if (noData)
            {
                CardAdvicePatch.NoteOpen("shop", OnSale, false, false, noData: "no-data", slot: slot);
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
            ItemMark item = new(__instance, inventory);
            Action<CardAdvicePatch.Judged?> cardPaint = CardAdvicePatch.Painter(() => __instance.GetAllSlots().OfType<NMerchantCard>()
                .Select(shelf => Traverse.Create(shelf).Field("_cardNode").GetValue<NCard?>()).OfType<NCard>());
            CardAdvicePatch.Offer(__instance, "shop", () => __instance.IsOpen, OnSale, pickOne: false,
                judged =>
                {
                    cardPaint(judged);
                    item.Paint(judged);
                },
                mark.Words, mark.Paint, Budget, slot: slot, shopBot: ResolveBot(inventory, mark), realOptions: () => ForSale(inventory));
        }
    }

    /// <summary>Reads the bot's pick against the shop as it stands: a card still on sale (its glow, its name in the tip), leaving (nothing marked), the card removal still on offer, or a relic or
    /// potion still for sale (the cost tinted, the title in the tip). The bot's pick is shown alone: no other card, no reason, none of our removal line or marks. Ours stands only
    /// when the bot's can't be shown (a potion action, an entry that is gone) and the reason is counted.</summary>
    private static CardAdvicePatch.ShopResolver ResolveBot(MerchantInventory inventory, RemovalMark mark) => (p, cards) =>
    {
        if (p.Kind == "skip")
        {
            mark.Allowed = false;
            return (-1, false, null, null);
        }
        if (p.Kind == "potion") return (0, false, "skipped_potion", null);
        if (p.Kind != "shop_entry") return (0, false, "failed", null);
        if (p.Id == "CARD_REMOVAL")
        {
            // The removal service is shown like any other pick: its game title, its cost tinted; our own removal line and tint give way to it.
            if (inventory.CardRemovalEntry is not { IsStocked: true, Used: false }) return (0, false, ShopBotPick.NoEntry, null);
            mark.Allowed = false;
            string removal = new LocString("merchant_room", "MERCHANT.cardRemovalService.title").GetFormattedText();
            return !SuggestionWords.Named(removal) ? (0, false, "failed", null) : (-1, true, null, removal);
        }
        if (ShopBotPick.IsItem(p.Id))
        {
            List<MerchantEntry> shelf = inventory.AllEntries;
            if (ShopBotPick.Decide(p.Id, p.Slot, shelf.Select(ItemId).ToList()) != ShopBotPick.ShowBot) return (0, false, ShopBotPick.NoEntry, null);
            mark.Allowed = false;
            // A pick with no name to show would draw an empty box: it is counted as failed and ours stands.
            return ItemTitle(shelf[p.Slot]) is { } title && SuggestionWords.Named(title) ? (-1, false, null, title) : (0, false, "failed", null);
        }
        if (p.Id.StartsWith("CARD.", StringComparison.Ordinal))
        {
            List<MerchantEntry> all = inventory.AllEntries;
            if (p.Slot >= 0 && p.Slot < all.Count && all[p.Slot] is MerchantCardEntry { CreationResult: { } made } &&
                made.Card.Id.Category + "." + made.Card.Id.Entry == p.Id && cards.IndexOf(made.Card) is var at and >= 0)
            {
                mark.Allowed = false;
                return (at, false, null, null);
            }
            return (0, false, "skipped_no_entry", null);
        }
        return (0, false, "skipped_no_mark", null);
    };

    /// <summary>How many things the shop has for sale now: cards, relics, potions, and the card removal while it is on offer.</summary>
    private static int ForSale(MerchantInventory inventory)
    {
        int n = inventory.AllEntries.Count(e => e is not MerchantCardRemovalEntry && e.IsStocked);
        return inventory.CardRemovalEntry is { IsStocked: true, Used: false } ? n + 1 : n;
    }

    /// <summary>A relic or potion entry's id as the bot names it, null when it is another kind of entry or no longer for sale.</summary>
    private static string? ItemId(MerchantEntry entry) => entry switch
    {
        MerchantRelicEntry { IsStocked: true, Model: { } m } => m.Id.Category + "." + m.Id.Entry,
        MerchantPotionEntry { IsStocked: true, Model: { } m } => m.Id.Category + "." + m.Id.Entry,
        _ => null,
    };

    /// <summary>The item's name as the game shows it.</summary>
    private static string? ItemTitle(MerchantEntry entry) => entry switch
    {
        MerchantRelicEntry { Model: { } m } => m.Title.GetFormattedText(),
        MerchantPotionEntry { Model: { } m } => m.Title.GetFormattedText(),
        _ => null,
    };

    /// <summary>A held cost label is good while its node exists and is on screen.</summary>
    private static readonly Predicate<MegaLabel> Shown = label => GodotObject.IsInstanceValid(label) && label.IsInsideTree();

    /// <summary>The tint on the cost label of the relic, potion or card removal the bot picked, held every frame while the suggestion is on (the game resets the label's colour).</summary>
    private sealed class ItemMark(NMerchantInventory screen, MerchantInventory inventory)
    {
        private NMerchantSlot? _picked;
        private SceneTree? _tree;
        // The picked slot's label, asked for every frame.
        private readonly RefHeld<MegaLabel> _label = new();

        private NMerchantSlot? _slot
        {
            get => _picked;
            set
            {
                if (!ReferenceEquals(_picked, value)) _label.Clear();
                _picked = value;
            }
        }

        private MegaLabel? Label => _label.TryGet(Shown, out MegaLabel held) ? held : _label.Set(FindLabel());

        private MegaLabel? FindLabel() => _slot != null && GodotObject.IsInstanceValid(_slot)
            ? Traverse.Create(_slot).Field("_costLabel").GetValue<MegaLabel?>() : null;

        private void Hold()
        {
            if (Label is { } label && GodotObject.IsInstanceValid(label)) label.Modulate = StsColors.green;
        }

        /// <summary>Tints the picked item's cost label while its suggestion is shown; with nothing (or another pick) given, puts back what the game would show.</summary>
        public void Paint(CardAdvicePatch.Judged? judged)
        {
            try
            {
                if (_tree != null && GodotObject.IsInstanceValid(_tree)) _tree.ProcessFrame -= Hold;
                _tree = null;
                if (Label is { } was && GodotObject.IsInstanceValid(was) && _slot?.Entry is { } old) was.Modulate = old.EnoughGold ? StsColors.cream : StsColors.red;
                _slot = null;
                if (judged?.Bot is not { Item: not null } bot) return;
                if (bot.Removal) _slot = screen.GetAllSlots().OfType<NMerchantCardRemoval>().FirstOrDefault();
                else
                {
                    if (bot.Action.Slot < 0 || bot.Action.Slot >= inventory.AllEntries.Count) return;
                    MerchantEntry entry = inventory.AllEntries[bot.Action.Slot];
                    _slot = screen.GetAllSlots().FirstOrDefault(s => ReferenceEquals(s.Entry, entry));
                }
                if (_slot == null) return;
                _tree = screen.GetTree();
                _tree.ProcessFrame += Hold;
                Hold();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't mark the shop item: {e}");
            }
        }
    }

    /// <summary>The removal service's line and the tint on its cost label while the suggestions are on.</summary>
    private sealed class RemovalMark(NMerchantInventory screen, MerchantInventory inventory)
    {
        private ShopTint _tint = ShopTint.None;
        private SceneTree? _tree;
        // The removal's cost label, asked for every frame: finding it walks every slot of the shop.
        private readonly RefHeld<MegaLabel> _label = new();

        private NMerchantCardRemoval? Slot => screen.GetAllSlots().OfType<NMerchantCardRemoval>().FirstOrDefault();

        private MegaLabel? Label => _label.TryGet(Shown, out MegaLabel held) ? held : _label.Set(FindLabel());

        private MegaLabel? FindLabel() => Slot is { } slot && GodotObject.IsInstanceValid(slot)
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
                // The shop may have a new removal slot since the label was found.
                _label.Clear();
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
