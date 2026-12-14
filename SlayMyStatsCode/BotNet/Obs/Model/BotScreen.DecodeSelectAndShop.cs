using System;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Models;

namespace SlayMyStats.BotNet.Obs;

public sealed partial class BotScreen
{
    /// <summary>
    /// What legal action <paramref name="actionIndex"/> of a SHOP or CARD_SELECT screen means for BotPickAction(Kind, Id, Slot):
    ///   shop:        ChooseOption on a shelf entry   -> ("shop_entry", CARD.X | RELIC.X | POTION.X | "CARD_REMOVAL", index in inventory.AllEntries)
    ///                Proceed (leave the shop)        -> ("skip", "LEAVE", 0)
    ///   card_select: SelectCard                      -> ("card_select", CARD.X, class ordinal = index in CardSelectContext.Options; the instances of the
    ///                                                   class are CardSelectContext.Members[slot], or just Options[slot] when not merged)
    ///                ConfirmSelection                -> ("confirm", "CONFIRM", 0)
    ///                Skip                            -> ("skip", "SKIP", 0)
    ///                Cancel (close button)           -> ("skip", "CANCEL", 0)
    ///   either:      UsePotion / DiscardPotion       -> ("potion", "USE.POTION.X" | "DISCARD.POTION.X", potion slot)   [not in the contract list: draft]
    /// </summary>
    public (string Kind, string Id, int Slot) DecodeSelectAndShop(int actionIndex)
    {
        LegalAction a = Actions[actionIndex];
        switch (a.Verb)
        {
            case Verb.SelectCard:
                return ("card_select", ModelKey(a.Source.Card), a.Source.Index);
            case Verb.ConfirmSelection:
                return ("confirm", "CONFIRM", 0);
            case Verb.Skip:
                return ("skip", "SKIP", 0);
            case Verb.Cancel:
                return ("skip", "CANCEL", 0);
            case Verb.Proceed:
                return ("skip", "LEAVE", 0);
            case Verb.ChooseOption when a.Source.Kind == RefKind.ShopEntry:
            {
                MerchantEntry e = a.Source.ShopEntry;
                string id = e switch
                {
                    MerchantCardEntry ce => ce.CreationResult != null ? ModelKey(ce.CreationResult.Card) : "CARD.?",
                    MerchantRelicEntry re => re.Model != null ? ModelKey(re.Model) : "RELIC.?",
                    MerchantPotionEntry pe => pe.Model != null ? ModelKey(pe.Model) : "POTION.?",
                    MerchantCardRemovalEntry => "CARD_REMOVAL",
                    _ => e.GetType().Name,
                };
                return ("shop_entry", id, a.Source.Index);
            }
            case Verb.UsePotion:
            case Verb.DiscardPotion:
            {
                var owner = a.Source.PotionOwner;
                int slot = a.Source.Index;
                PotionModel? p = slot >= 0 && slot < owner.PotionSlots.Count ? owner.PotionSlots[slot] : null;
                return ("potion", (a.Verb == Verb.UsePotion ? "USE." : "DISCARD.") + (p != null ? ModelKey(p) : "POTION.?"), slot);
            }
            default:
                throw new NotSupportedException("BotScreen.DecodeSelectAndShop: " + a.Verb + " on a " + Kind + " screen");
        }
    }

    private static string ModelKey(AbstractModel m) => m.Id.Category + "." + m.Id.Entry;
}
