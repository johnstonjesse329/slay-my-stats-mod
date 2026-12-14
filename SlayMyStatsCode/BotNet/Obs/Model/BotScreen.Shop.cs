// Adapted from spirenet host/SpireHost.Driver.Rooms/Shop.cs (ShopHandler.Step, IsPurchasable). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

public sealed partial class BotScreen
{
    /// <summary>
    /// The shop screen of <paramref name="seat"/>: <paramref name="inventory"/> is MerchantSynchronizer.GetInventoryFor(player). One
    /// ChooseOption per shelf entry the game would accept a click on (stocked, affordable, a potion only with a free slot and when
    /// Hook.ShouldProcurePotion allows it, a card removal only with a removable card), one Proceed (leave), then the out-of-combat
    /// potion actions. The bot buys one thing at a time: build the screen again after every purchase. Single seat only.
    /// Action ordinal (Source.Index) of a ChooseOption = index in inventory.AllEntries.
    /// </summary>
    public static BotScreen ForShop(RunState run, int seat, MerchantInventory inventory, EpisodeCounters counters, ISet<PotionModel>? pendingDiscard = null, bool fakeMerchant = false,
        SeatProgress? progress = null, Func<PotionModel, bool>? isPotionQueued = null)
    {
        Player player = run.Players[seat];
        var s = new BotScreen { Kind = DecisionKind.Shop, ActingSeat = seat, Run = run, Counters = counters };
        s.Context = new ShopContext { Inventory = inventory, FakeMerchant = fakeMerchant };
        if (isPotionQueued != null)
        {
            s.IsPotionQueued = isPotionQueued;
        }
        List<MerchantEntry> entries = inventory.AllEntries;
        for (int i = 0; i < entries.Count; i++)
        {
            MerchantEntry e = entries[i];
            if (IsPurchasable(e, player, run))
            {
                s.Add(Verb.ChooseOption, seat, GameRef.OfShopEntry(e, i));
            }
        }
        s.Add(Verb.Proceed, seat);
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    /// <summary>
    /// OnTryPurchaseUnsynchronized refuses out-of-stock and unaffordable entries; a potion also fails with a full belt or when
    /// Hook.ShouldProcurePotion forbids it; a card removal without any removable card returns before spending.
    /// </summary>
    private static bool IsPurchasable(MerchantEntry e, Player player, RunState run)
    {
        if (!e.IsStocked || !e.EnoughGold)
        {
            return false;
        }
        switch (e)
        {
            case MerchantPotionEntry pe:
                return pe.Model != null && player.HasOpenPotionSlots && Hook.ShouldProcurePotion(run, player.Creature.CombatState, pe.Model, player);
            case MerchantCardRemovalEntry:
                return AnyRemovableDeckCard(player);
            default:
                return true;
        }
    }

    private static bool AnyRemovableDeckCard(Player player)
    {
        IReadOnlyList<CardModel> deck = player.Deck.Cards;
        for (int i = 0; i < deck.Count; i++)
        {
            if (deck[i].IsRemovable)
            {
                return true;
            }
        }
        return false;
    }
}
