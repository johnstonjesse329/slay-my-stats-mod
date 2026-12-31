// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.Options.cs (ShopOptions). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Merchant;

namespace SlayMyStats.BotNet.Obs;

public sealed partial class ObsEncoder
{
    // ---------------------------------------------------------------------------------------------- SHOP

    private void ShopOptions(ShopContext sc, int seat)
    {
        ResetOptionMap();
        _w.Global[Gl.ShopFlags] = sc.FakeMerchant ? 1 : 0;
        MerchantInventory inv = sc.Inventory;
        List<MerchantEntry> entries = inv.AllEntries;
        for (int i = 0; i < entries.Count; i++)
        {
            MerchantEntry e = entries[i];
            string section = e switch
            {
                MerchantCardEntry ce when Contains(inv.ColorlessCardEntries, ce) => "COLORLESS_CARD",
                MerchantCardEntry => "CHARACTER_CARD",
                MerchantRelicEntry => "RELIC",
                MerchantPotionEntry => "POTION",
                MerchantCardRemovalEntry => "CARD_REMOVAL",
                // an entry type this encoder does not know: not a vocabulary name, so the lookup below returns UNK and counts it
                _ => "UNRECOGNISED:" + e.GetType().Name,
            };
            int r = AddOption(OptionKind.ShopEntry, seat, i, _v.Id("shop_section", section));
            MapOption(RefKind.ShopEntry, i, r);
            int f = 0;
            if (e.IsStocked)
            {
                f |= OptionFlag.Stocked;
            }
            if (e.EnoughGold)
            {
                f |= OptionFlag.Affordable;
            }
            if (e is MerchantCardEntry mc && mc.IsOnSale)
            {
                f |= OptionFlag.OnSale;
            }
            if (Options.Calc6Truth && e is MerchantPotionEntry && e.IsStocked && !_run.Players[seat].HasOpenPotionSlots)
            {
                f |= OptionFlag.Locked;
            }
            _w.Set(T.Options, r, OptionC.Flags, f);
            _w.Set(T.Options, r, OptionC.Price, e.IsStocked ? e.Cost : -1);
            switch (e)
            {
                case MerchantCardEntry ce when ce.CreationResult != null:
                    SetRef(r, T.Cards, OfferCard(ce.CreationResult.Card, seat, i, -1));
                    break;
                case MerchantRelicEntry re when re.Model != null:
                    SetRef(r, T.Relics, AddRelicRow(re.Model, seat, ItemZone.Offer, i));
                    break;
                case MerchantPotionEntry pe when pe.Model != null:
                    SetRef(r, T.Potions, AddPotionRow(pe.Model, seat, ItemZone.Offer, i));
                    break;
            }
        }
    }
}
