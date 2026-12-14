// Adapted from SpireNet host SpireHost.Obs (https://github.com/YuuLuo/spirenet), MIT License, Copyright (c) 2026 YuuLuo.
// See THIRD_PARTY_NOTICES.md at the repository root. Namespaces and the host-only types were changed; the encoding logic is the original.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;





namespace SlayMyStats.BotNet.Obs;

public sealed partial class ObsEncoder
{

    // =====================================================================================================
    //  VARS of non-card models (relics, potions, powers): printed DynamicVars only (schema 5.3.3)
    // =====================================================================================================

    private void AddModelVars(int ownerTable, int ownerRow, AbstractModel model, DynamicVarSet vars, int flags)
    {
        if (vars.Count == 0 && model is not PowerModel)
        {
            return;
        }
        string[] printed = _tpl.PrintedVars(model);
        for (int i = 0; i < printed.Length; i++)
        {
            if (model is PowerModel pw && printed[i] == Templates.PowerAmount)
            {
                // the tooltip's {Amount} when the icon does not show it (Templates.PowerPrinted, errata E-34)
                int a = pw.Amount;
                _w.AddVar(ownerTable, ownerRow, -1, _v.Id("var_name", Templates.PowerAmount), a, a, a, flags);
                continue;
            }
            if (!vars.TryGetValue(printed[i], out DynamicVar? dv) || dv is BoolVar || dv is StringVar)
            {
                continue;
            }
            int b = (int)dv.BaseValue;
            _w.AddVar(ownerTable, ownerRow, -1, _v.Id("var_name", printed[i]), (int)dv.PreviewValue, b, b, flags | (dv.WasJustUpgraded ? VarFlag.JustUpgraded : 0));
        }
    }

}
