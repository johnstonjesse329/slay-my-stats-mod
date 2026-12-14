// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.Options.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Events;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Rewards;




namespace SlayMyStats.BotNet.Obs;

public sealed partial class ObsEncoder
{
    // =====================================================================================================
    //  Kind-specific tables: OPTIONS / REFS / OFFER entities / CELLS + GLOBAL 24-42 (schema 4, 5.11, 5.12, 6)
    // =====================================================================================================

    private void EncodeKindSpecific(DecisionKind kind)
    {
        if (_d == null)
        {
            return; // TERMINAL: final state only
        }
        object? context = _d.Context;
        int seat = _d.ActingSeat >= 0 ? _d.ActingSeat : 0;
        switch (kind)
        {
            case DecisionKind.Event when context is EventContext ev:
                EventOptions(ev, seat);
                break;
            case DecisionKind.CardReward when context is CardRewardContext cr:
                CardRewardOptions(cr, seat);
                break;
            case DecisionKind.Shop when context is ShopContext sc:
                ShopOptions(sc, seat);
                break;
            case DecisionKind.CardSelect when context is CardSelectContext sel:
                SelectionGlobals(sel);
                break;
        }
    }

    /// <summary>REFS category (errata E-1 numbering) + vocab id of a model.</summary>
    private (int cat, int id) ModelRef(AbstractModel? m)
    {
        return m switch
        {
            null => (RefCategory.Unknown, 0),
            CardModel => (RefCategory.Card, _v.Model("card", m)),
            RelicModel => (RefCategory.Relic, _v.Model("relic", m)),
            PotionModel => (RefCategory.Potion, _v.Model("potion", m)),
            PowerModel => (RefCategory.Power, _v.Model("power", m)),
            EnchantmentModel => (RefCategory.Enchantment, _v.Model("enchantment", m)),
            AfflictionModel => (RefCategory.Affliction, _v.Model("affliction", m)),
            OrbModel => (RefCategory.Orb, _v.Model("orb", m)),
            MonsterModel => (RefCategory.Monster, _v.Model("monster", m)),
            EventModel => (RefCategory.Event, _v.Model("event", m)),
            _ => (RefCategory.Unknown, 0),
        };
    }


    private int AddOption(int kind, int seat, int pos, int keyId)
    {
        int r = _w.AddRow(T.Options);
        Span<int> row = _w.Row(T.Options, r);
        row[OptionC.Kind] = kind;
        row[OptionC.Seat] = seat;
        row[OptionC.Pos] = pos;
        row[OptionC.KeyId] = keyId;
        row[OptionC.Price] = -1;
        row[OptionC.Amount] = -1;
        row[OptionC.RefTable] = -1;
        row[OptionC.RefRow] = -1;
        row[OptionC.Group] = -1;
        row[OptionC.RefOff] = -1;
        row[OptionC.RefCnt] = 0;
        return r;
    }


    private void MapOption(RefKind kind, int index, int row)
    {
        _optRefKind = (int)kind;
        if (index >= _optRow.Length)
        {
            int[] n = new int[Math.Max(index + 1, _optRow.Length * 2)];
            Array.Fill(n, -1);
            Array.Copy(_optRow, n, _optRow.Length);
            _optRow = n;
        }
        _optRow[index] = row;
    }


    private void ResetOptionMap()
    {
        Array.Fill(_optRow, -1);
    }


    private int OfferCard(CardModel card, int seat, int pos, int group)
    {
        int r = EncodeCardRow(card, Zone.Offer, seat, pos, 1, CardPreviewMode.Normal, unpowered: false, linkRow: -1, aux: group, selCount: 0);
        if (Options.PublicInputsV2)
        {
            RecordSingleCardRowExtra(card, Zone.Offer, r);
        }
        return r;
    }


    private void SetRef(int optRow, int table, int row)
    {
        _w.Set(T.Options, optRow, OptionC.RefTable, table);
        _w.Set(T.Options, optRow, OptionC.RefRow, row);
    }


    private int AddRefRow(int optRow, int category, int vocabId, int entTable, int entRow)
    {
        int r = _w.AddRow(T.Refs);
        Span<int> row = _w.Row(T.Refs, r);
        row[RefC.OwnerTable] = T.Options;
        row[RefC.OwnerRow] = optRow;
        row[RefC.Category] = category;
        row[RefC.VocabId] = vocabId;
        row[RefC.EntTable] = entTable;
        row[RefC.EntRow] = entRow;
        return r;
    }


    private void CloseRefs(int optRow, int firstRef)
    {
        int n = _w.Count(T.Refs) - firstRef;
        if (n > 0)
        {
            _w.Set(T.Options, optRow, OptionC.RefOff, firstRef);
            _w.Set(T.Options, optRow, OptionC.RefCnt, n);
        }
    }


    /// <summary>OPTIONS VARS rows from (name, shown) pairs: base = enchanted = shown (errata E-27), flags bit1 (LocString-rendered).</summary>
    private void AddOptionVars(int optRow, List<KeyValuePair<string, int>> vars)
    {
        for (int i = 0; i < vars.Count; i++)
        {
            int id = _v.Id("var_name", vars[i].Key);
            if (_w.HasVar(T.Options, optRow, -1, id))
            {
                continue;
            }
            int v = vars[i].Value;
            _w.AddVar(T.Options, optRow, -1, id, v, v, v, VarFlag.LocString);
        }
    }


    // ---------------------------------------------------------------------------------------------- EVENT

    /// <summary>
    /// EVENT (schema 5.11, GLOBAL 31-33) from the EventContext the events module filled (contract R1): the screen exactly as
    /// the UI shows it. Nothing else is read (no side table; EventOptionInfo.Option only for the vocabulary name rule).
    /// </summary>
    private void EventOptions(EventContext ec, int seat)
    {
        EventModel ev = ec.Event;
        int[] g = _w.Global;
        g[Gl.EventId] = _v.Model("event", ev);
        g[Gl.EventPageKey] = ec.PageKey == null ? 0 : _v.Id("event_page", ec.PageKey);
        g[Gl.EventFlags] = (ec.IsShared ? 1 : 0) | (ec.IsAncient ? 2 : 0) | (ec.Finished ? 4 : 0);
        if (ec.Finished)
        {
            return; // the UI-synthesized PROCEED has no OPTIONS row (its action has no source)
        }
        ResetOptionMap();
        List<EventOptionInfo> buttons = ec.Options;
        for (int k = 0; k < buttons.Count; k++)
        {
            EventOptionInfo b = buttons[k];
            if (b.Synthesized || b.Index < 0)
            {
                continue;
            }
            int i = b.Index;
            // TextKeys that are not loc entries map to structural keys (relic choices -> RELIC_OPTION, dialogue -> <EVENT>.dialogue; errata V-6)
            bool offersRelic = b.Relic != null;
            for (int m = 0; !offersRelic && m < b.Models.Count; m++)
            {
                offersRelic = b.Models[m] is RelicModel;
            }
            string key = VocabExport.EventOptionName(_v, b.TextKey, offersRelic);
            int r = AddOption(OptionKind.EventOption, seat, i, _v.Id("event_option_key", key));
            MapOption(RefKind.EventOption, i, r);
            int f = 0;
            if (b.IsLocked)
            {
                f |= OptionFlag.Locked;
            }
            if (b.WillKillPlayer)
            {
                f |= OptionFlag.Lethal; // NEventOptionButton kill warning (Nodes.Events/NEventOptionButton.cs:214,266,338)
            }
            if (b.IsProceed)
            {
                f |= OptionFlag.IsProceed;
            }
            if (b.WasChosen)
            {
                f |= OptionFlag.WasChosen;
            }
            for (int s = 0; s < ec.SeatVotes.Count; s++)
            {
                if (ec.SeatVotes[s] == i)
                {
                    f |= OptionFlag.VoteSeat0 << s; // erratum H5: the votes on a shared event page are public
                }
            }
            _w.Set(T.Options, r, OptionC.Flags, f);
            AddOptionVars(r, b.Vars);
            AddOptionVars(r, ec.PageVars);
            int firstRef = _w.Count(T.Refs);
            // REFS order (errata E-10): the option's relic icon, then card hover tips, then model hover tips (each in hover-tip order)
            if (b.Relic != null)
            {
                int rr = AddRelicRow(b.Relic, seat, ItemZone.Offer, i);
                SetRef(r, T.Relics, rr);
                AddRefRow(r, RefCategory.Relic, _v.Model("relic", b.Relic), T.Relics, rr);
                if (Options.StructuredRefs && b.Relic is SeaGlass sg && sg.CharacterId != null)
                {
                    int charId = _v.Id("character", sg.CharacterId.Entry);
                    if (charId > VocabSet.PadId)
                    {
                        _w.AddStructRef(T.Options, r, StructRefRole.OptionCharacter, charId, 0, 0, 1);
                    }
                }
            }
            for (int c = 0; c < b.Cards.Count; c++)
            {
                int cr = OfferCard(b.Cards[c], seat, i, -1);
                AddRefRow(r, RefCategory.Card, _v.Model("card", b.Cards[c]), T.Cards, cr);
            }
            for (int m = 0; m < b.Models.Count; m++)
            {
                ModelRefRow(r, b.Models[m], seat, i);
            }
            CloseRefs(r, firstRef);
        }
    }


    /// <summary>A REFS row for a hover-tip model: category + vocab id; relics and potions also get an OFFER row (schema 5.11).</summary>
    private void ModelRefRow(int optRow, AbstractModel m, int seat, int pos)
    {
        (int cat, int id) = ModelRef(m);
        if (cat == RefCategory.Unknown)
        {
            return;
        }
        if (m is RelicModel rm)
        {
            int rr = AddRelicRow(rm, seat, ItemZone.Offer, pos);
            AddRefRow(optRow, cat, id, T.Relics, rr);
        }
        else if (m is PotionModel pm)
        {
            int pr = AddPotionRow(pm, seat, ItemZone.Offer, pos);
            AddRefRow(optRow, cat, id, T.Potions, pr);
        }
        else
        {
            AddRefRow(optRow, cat, id, -1, -1);
        }
    }


    // ---------------------------------------------------------------------------------------------- CARD_REWARD

    private void CardRewardOptions(CardRewardContext cr, int seat)
    {
        ResetOptionMap();
        CardReward reward = cr.Reward;
        _w.Global[Gl.CardRewardFlags] = (reward.CanSkip ? 1 : 0) | (reward.CanReroll ? 2 : 0);
        IReadOnlyList<CardCreationResult> options = cr.Options;
        if (_offerCardRow.Length < options.Count)
        {
            _offerCardRow = new int[Math.Max(options.Count, _offerCardRow.Length * 2)];
        }
        for (int i = 0; i < options.Count; i++)
        {
            _offerCardRow[i] = OfferCard(options[i].Card, seat, i, -1);
        }
        IReadOnlyList<CardRewardAlternative> alts = cr.Alternatives;
        for (int k = 0; k < alts.Count; k++)
        {
            int r = AddOption(OptionKind.CardRewardAlt, seat, k, _v.Id("card_reward_alt", alts[k].OptionId.ToUpperInvariant()));
            MapOption(RefKind.CardRewardAlt, k, r);
        }
    }


    private static bool Contains<TItem>(IReadOnlyList<TItem> list, TItem item) where TItem : class
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (ReferenceEquals(list[i], item))
            {
                return true;
            }
        }
        return false;
    }

}
