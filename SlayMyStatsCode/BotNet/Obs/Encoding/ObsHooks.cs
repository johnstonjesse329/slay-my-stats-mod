// Adapted from SpireNet host SpireHost.Driver HookCache (the ExactGameCalls path), https://github.com/YuuLuo/spirenet,
// MIT License, Copyright (c) 2026 YuuLuo. See THIRD_PARTY_NOTICES.md at the repository root.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// The game's own card calls, no listener cache (the host's HookCache has a cached path for combat; out of combat it always takes
/// the exact path, and its self-test asserts identical bytes for both).
/// </summary>
internal sealed class HookCache
{
    static HookCache()
    {
        if ((int)CardKeyword.Retain != 5 || (int)CardKeyword.Sly != 6)
        {
            throw new InvalidOperationException("CardKeyword.Retain / Sly are no longer 5 / 6: re-check ShouldRetainThisTurn / IsSlyThisTurn against HasSingleTurnRetain / HasSingleTurnSly.");
        }
    }

    public int EnergyCost(CardModel card) => card.EnergyCost.GetWithModifiers(CostModifiers.All);

    public int StarCost(CardModel card) => card.GetStarCostWithModifiers();

    /// <summary>
    /// Bit k-1 for every CardKeyword k in 1..7 the card has. The host ORs Keywords.Contains(key) with the private
    /// HasSingleTurnRetain / HasSingleTurnSly; the public ShouldRetainThisTurn / IsSlyThisTurn are exactly
    /// `Keywords.Contains(Retain|Sly) || HasSingleTurnRetain|Sly` (IL identical in v0.114 and v0.115; Retain = 5, Sly = 6).
    /// </summary>
    public int KeywordBits(CardModel card)
    {
        IReadOnlySet<CardKeyword> kw = card.Keywords;
        int bits = 0;
        for (int k = 1; k <= 7; k++)
        {
            CardKeyword key = (CardKeyword)k;
            bool on = key == CardKeyword.Retain ? card.ShouldRetainThisTurn
                : key == CardKeyword.Sly ? card.IsSlyThisTurn
                : kw.Contains(key);
            if (on)
            {
                bits |= 1 << (k - 1);
            }
        }
        return bits;
    }

    public void UpdateDynamicVarPreview(CardModel card, CardPreviewMode mode, Creature? target, DynamicVarSet set) => card.UpdateDynamicVarPreview(mode, target, set);
}
