// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.Cards.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;




namespace SlayMyStats.BotNet.Obs;

public sealed partial class ObsEncoder
{
    /// <summary>CARDS columns that are part of the multiset content key (schema 5.2.3: all but pos/count/var_off/var_cnt/link_row/sel_count).</summary>
    private static readonly int[] KeyCols =
    {
        CardC.Zone, CardC.Seat, CardC.CardId, CardC.UpgradeLevel, CardC.EnergyCost, CardC.CostFlags, CardC.EnergyCostColor,
        CardC.StarCost, CardC.StarCostColor, CardC.KeywordBits, CardC.EnchantId, CardC.EnchantAmount, CardC.EnchantStatus,
        CardC.AfflictionId, CardC.AfflictionAmount, CardC.ReplayCount, CardC.HandFlags, CardC.UnplayableReason, CardC.Aux,
    };

    private readonly int[] _drawRangeStart = new int[4];

    private readonly int[] _drawRangeEnd = new int[4];

    private decimal[] _savedVals = new decimal[64];

    private int[] _keyBuf = new int[4096];

    private int[] _keyOff = new int[256];

    private int[] _keyLen = new int[256];

    private int[] _order = new int[256];

    private int[] _newRel = new int[256];

    private int[] _permScratch = new int[256 * 25];

    private readonly int[] _varIdx = new int[256];


    // =====================================================================================================
    //  CARDS (schema 5.2): zones in ascending zone order, seats ascending inside a zone
    // =====================================================================================================

    private void EncodeCards(DecisionKind kind)
    {
        IReadOnlyList<Player> players = _run.Players;
        // DECK is public for every seat (NMultiplayerPlayerExpandedState.cs:211-217)
        for (int s = 0; s < _nSeats; s++)
        {
            EncodeMultiset(players[s].Deck.Cards, Zone.Deck, s);
        }
        if (kind == DecisionKind.CardSelect && _d?.Context is CardSelectContext sel)
        {
            EncodeChoice(sel);
        }
    }

    /// <summary>
    /// The one place that turns a pile into rows (schema 5.2.3 "PublicMultiset.Build"): every instance is encoded,
    /// then the rows are grouped by their full content key (row columns + VARS) and written in ascending key order
    /// with count = group size. The output depends only on the multiset, never on the pile's internal order.
    /// </summary>
    private void EncodeMultiset(IReadOnlyList<CardModel> cards, int zone, int seat)
    {
        int n = cards.Count;
        if (n == 0)
        {
            return;
        }
        int first = _w.Count(T.Cards);
        for (int i = 0; i < n; i++)
        {
            EncodeCardRow(cards[i], zone, seat, -1, 1, CardPreviewMode.Normal, unpowered: false, linkRow: -1, aux: -1, selCount: 0);
        }
        Canonicalize(first, n);
        for (int i = 0; i < n; i++)
        {
            _cardRow[cards[i]] = first + _newRelOfInstance[i];
        }
        if (Options.PublicInputsV2)
        {
            RecordMultisetCardRowExtra(cards, first, zone);
        }
    }


    private int[] _newRelOfInstance = new int[256];


    /// <summary>Sorts rows [first, first+n) of CARDS by content key, merges equal keys (count), fixes VARS owners. Returns the group count.</summary>
    private int Canonicalize(int first, int n)
    {
        EnsureKeyScratch(n);
        int pos = 0;
        for (int i = 0; i < n; i++)
        {
            _keyOff[i] = pos;
            pos = WriteKey(first + i, pos);
            _keyLen[i] = pos - _keyOff[i];
            _order[i] = i;
        }
        // insertion sort (n is small; stable, deterministic)
        for (int i = 1; i < n; i++)
        {
            int x = _order[i];
            int j = i - 1;
            while (j >= 0 && CompareKeys(_order[j], x) > 0)
            {
                _order[j + 1] = _order[j];
                j--;
            }
            _order[j + 1] = x;
        }
        int groups = 0;
        for (int k = 0; k < n; k++)
        {
            int inst = _order[k];
            if (k > 0 && CompareKeys(_order[k - 1], inst) == 0)
            {
                _newRelOfInstance[inst] = groups - 1;
                _newRel[inst] = -1; // merged: its VARS rows are dropped
                _counts[groups - 1]++;
            }
            else
            {
                _newRelOfInstance[inst] = groups;
                _newRel[inst] = groups;
                _repOf[groups] = inst;
                _counts[groups] = 1;
                groups++;
            }
        }
        // move the representatives into place
        int cols = SchemaV1.NCols[T.Cards];
        Span<int> scratch = _permScratch.AsSpan(0, n * cols);
        for (int i = 0; i < n; i++)
        {
            _w.Row(T.Cards, first + i).CopyTo(scratch.Slice(i * cols, cols));
        }
        for (int g = 0; g < groups; g++)
        {
            Span<int> dst = _w.Row(T.Cards, first + g);
            scratch.Slice(_repOf[g] * cols, cols).CopyTo(dst);
            dst[CardC.Count] = _counts[g];
        }
        _w.Truncate(T.Cards, first + groups);
        _w.RemapVars(T.Cards, first, n, _newRel.AsSpan(0, n));
        return groups;
    }


    private int[] _repOf = new int[256];

    private int[] _counts = new int[256];


    private void EnsureKeyScratch(int n)
    {
        if (_keyOff.Length < n)
        {
            int m = Math.Max(n, _keyOff.Length * 2);
            _keyOff = new int[m];
            _keyLen = new int[m];
            _order = new int[m];
            _newRel = new int[m];
            _newRelOfInstance = new int[m];
            _repOf = new int[m];
            _counts = new int[m];
            _permScratch = new int[m * SchemaV1.NCols[T.Cards]];
        }
    }


    private int WriteKey(int row, int pos)
    {
        int nv = _w.CollectVarsOf(T.Cards, row, _varIdx);
        int need = pos + KeyCols.Length + 6 * nv;
        if (_keyBuf.Length < need)
        {
            Array.Resize(ref _keyBuf, Math.Max(need, _keyBuf.Length * 2));
        }
        Span<int> r = _w.Row(T.Cards, row);
        for (int c = 0; c < KeyCols.Length; c++)
        {
            _keyBuf[pos++] = r[KeyCols[c]];
        }
        // VARS of the instance sorted by (target_row, var_id), each contributing (var_id, target_row, shown, base, enchanted, flags)
        for (int i = 1; i < nv; i++)
        {
            int x = _varIdx[i];
            int j = i - 1;
            while (j >= 0 && VarOrder(_varIdx[j], x) > 0)
            {
                _varIdx[j + 1] = _varIdx[j];
                j--;
            }
            _varIdx[j + 1] = x;
        }
        for (int i = 0; i < nv; i++)
        {
            ReadOnlySpan<int> v = _w.StagedVar(_varIdx[i]);
            _keyBuf[pos++] = v[VarC.VarId];
            _keyBuf[pos++] = v[VarC.TargetRow];
            _keyBuf[pos++] = v[VarC.Shown];
            _keyBuf[pos++] = v[VarC.Base];
            _keyBuf[pos++] = v[VarC.Enchanted];
            _keyBuf[pos++] = v[VarC.Flags];
        }
        return pos;
    }


    private int VarOrder(int a, int b)
    {
        ReadOnlySpan<int> x = _w.StagedVar(a), y = _w.StagedVar(b);
        int c = x[VarC.TargetRow].CompareTo(y[VarC.TargetRow]);
        return c != 0 ? c : x[VarC.VarId].CompareTo(y[VarC.VarId]);
    }


    /// <summary>Lexicographic int32 comparison, a proper prefix is smaller (= Python tuple order).</summary>
    private int CompareKeys(int a, int b)
    {
        int la = _keyLen[a], lb = _keyLen[b];
        int oa = _keyOff[a], ob = _keyOff[b];
        int n = Math.Min(la, lb);
        for (int i = 0; i < n; i++)
        {
            int c = _keyBuf[oa + i].CompareTo(_keyBuf[ob + i]);
            if (c != 0)
            {
                return c;
            }
        }
        return la.CompareTo(lb);
    }


    // =====================================================================================================
    //  One CARDS row + its VARS (schema 5.2.2, 5.3.2)
    // =====================================================================================================

    private int EncodeCardRow(CardModel c, int zone, int seat, int pos, int count, CardPreviewMode mode, bool unpowered, int linkRow, int aux, int selCount)
    {
        int r = _w.AddRow(T.Cards);
        Span<int> row = _w.Row(T.Cards, r);
        row[CardC.Zone] = zone;
        row[CardC.Seat] = seat;
        row[CardC.Pos] = pos;
        row[CardC.Count] = count;
        row[CardC.CardId] = _v.Model("card", c);
        row[CardC.UpgradeLevel] = c.CurrentUpgradeLevel;
        CardEnergyCost ec = c.EnergyCost;
        // NCard.UpdateEnergyCostVisuals shows "X" or GetWithModifiers(All) (Nodes.Cards/NCard.cs:680-690); HookCache = the same
        // computation with the frame's hook listeners enumerated once (exactness tested against the game call)
        row[CardC.EnergyCost] = ec.CostsX ? 0 : _hooks.EnergyCost(c);
        int starCost = c.HasStarCostX ? 0 : _hooks.StarCost(c);
        int cf = 0;
        if (ec.CostsX)
        {
            cf |= CostFlag.CostsX;
        }
        if (ec.WasJustUpgraded)
        {
            cf |= CostFlag.CostJustUpgraded;
        }
        if (c.HasStarCostX)
        {
            cf |= CostFlag.StarX;
        }
        if (c.WasStarCostJustUpgraded)
        {
            cf |= CostFlag.StarJustUpgraded;
        }
        if (c.HasStarCostX || starCost >= 0)
        {
            cf |= CostFlag.StarVisible; // NCard.UpdateStarCostVisuals (NCard.cs:744-752)
        }
        row[CardC.CostFlags] = cf;
        row[CardC.StarCost] = c.HasStarCostX ? 0 : (starCost >= 0 ? starCost : -1);
        bool hand = false; // hand rows are combat only
        row[CardC.KeywordBits] = _hooks.KeywordBits(c);
        EnchantmentModel? en = c.Enchantment;
        if (en != null)
        {
            row[CardC.EnchantId] = _v.Model("enchantment", en);
            row[CardC.EnchantAmount] = (en.ShowAmount || en.Amount > 0) ? en.DisplayAmount : -1;
            row[CardC.EnchantStatus] = Enum(Ev.EnchantmentStatus, (int)en.Status);
        }
        else
        {
            row[CardC.EnchantAmount] = -1;
        }
        AfflictionModel? af = c.Affliction;
        if (af != null)
        {
            row[CardC.AfflictionId] = _v.Model("affliction", af);
            row[CardC.AfflictionAmount] = af.Amount;
        }
        row[CardC.ReplayCount] = c.GetEnchantedReplayCount();
        row[CardC.LinkRow] = linkRow;
        row[CardC.Aux] = zone == Zone.Choice || zone == Zone.Offer ? aux : -1;
        row[CardC.SelCount] = selCount;
        CardVars(c, r, hand, unpowered, mode);
        return r;
    }


    /// <summary>
    /// The card's printed numbers exactly as NCard.UpdateVisuals computes them (Nodes.Cards/NCard.cs:562-605):
    /// ClearPreview, UpdateDynamicVarPreview(mode, target = null) for the card's and the enchantment's DynamicVars
    /// (CardModel.UpdateDynamicVarPreview decides from the card's pile whether global hooks run). Per-target rows
    /// for hand cards (schema 5.3.2-3). Every PreviewValue / EnchantedValue written here is restored afterwards.
    /// </summary>
    private void CardVars(CardModel c, int row, bool hand, bool unpowered, CardPreviewMode mode)
    {
        DynamicVarSet set = c.DynamicVars;
        EnchantmentModel? en = c.Enchantment;
        DynamicVarSet? eset = en?.DynamicVars;
        if (set.Count == 0 && (eset == null || eset.Count == 0))
        {
            return;
        }
        int saved = Save(set, 0);
        if (eset != null)
        {
            Save(eset, saved);
        }
        try
        {
            Preview(c, set, eset, null, unpowered, mode);
            string[] printed = _tpl.PrintedVars(c);
            for (int i = 0; i < printed.Length; i++)
            {
                if (set.TryGetValue(printed[i], out DynamicVar? dv) && IsNumeric(dv))
                {
                    int id = _v.Id("var_name", printed[i]);
                    if (!_w.HasVar(T.Cards, row, -1, id))
                    {
                        _w.AddVar(T.Cards, row, -1, id, (int)dv.PreviewValue, (int)dv.BaseValue, (int)dv.EnchantedValue, dv.WasJustUpgraded ? VarFlag.JustUpgraded : 0);
                    }
                }
            }
            if (en != null && eset != null && eset.Count > 0)
            {
                string[] ep = _tpl.PrintedVars(en);
                for (int i = 0; i < ep.Length; i++)
                {
                    if (eset.TryGetValue(ep[i], out DynamicVar? dv) && IsNumeric(dv))
                    {
                        int id = _v.Id("var_name", ep[i]);
                        if (!_w.HasVar(T.Cards, row, -1, id)) // a name the card prints itself wins (errata E-18)
                        {
                            _w.AddVar(T.Cards, row, -1, id, (int)dv.PreviewValue, (int)dv.BaseValue, (int)dv.EnchantedValue, VarFlag.Enchantment | (dv.WasJustUpgraded ? VarFlag.JustUpgraded : 0));
                        }
                    }
                }
            }
        }
        finally
        {
            Restore(set, 0);
            if (eset != null)
            {
                Restore(eset, saved);
            }
        }
    }


    private static bool IsNumeric(DynamicVar dv) => LocText.IsNumeric(dv);


    private void Preview(CardModel c, DynamicVarSet set, DynamicVarSet? eset, Creature? target, bool unpowered, CardPreviewMode mode)
    {
        // c.UpdateDynamicVarPreview(mode, target, set) with the frame's hook listeners enumerated once (HookCache.Previews.cs)
        set.ClearPreview();
        if (!unpowered)
        {
            _hooks.UpdateDynamicVarPreview(c, mode, target, set);
        }
        if (eset != null)
        {
            eset.ClearPreview();
            if (!unpowered)
            {
                _hooks.UpdateDynamicVarPreview(c, mode, target, eset);
            }
        }
    }


    private int Save(DynamicVarSet set, int at)
    {
        int need = at + set.Count * 2;
        if (_savedVals.Length < need)
        {
            Array.Resize(ref _savedVals, Math.Max(need, _savedVals.Length * 2));
        }
        foreach (DynamicVar dv in set.Values)
        {
            _savedVals[at++] = dv.EnchantedValue;
            _savedVals[at++] = dv.PreviewValue;
        }
        return at;
    }


    private void Restore(DynamicVarSet set, int at)
    {
        foreach (DynamicVar dv in set.Values)
        {
            dv.EnchantedValue = _savedVals[at++];
            dv.PreviewValue = _savedVals[at++];
        }
    }

}
