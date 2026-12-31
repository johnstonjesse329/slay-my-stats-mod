// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.Calc5.cs (spire-advisor 5a28264). MIT, see THIRD_PARTY_NOTICES.md.
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Dread.Dominions;
using MegaCrit.Sts2.Core.Models.Dread;
using MegaCrit.Sts2.Core.Models.Enchantments;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Potions;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.MonsterMoves.Intents;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.ValueProps;
using System.Collections.Generic;
using System.Numerics;
using System;

namespace SlayMyStats.BotNet.Obs;

public sealed partial class ObsEncoder
{
    private void EncodeActDominion(int[] g)
    {
        DominionModel? runDom = _run.Dominion;
        DominionModel? active = runDom;   // this copy only encodes outside combat
        int domId = ClassifyDominion(active);
        int flags = 0;
        bool isDread = _run.GameMode == GameMode.Dread;
        if (isDread)
        {
            flags |= ActDominionFlag.IsDreadRun;
        }
        if (runDom != null)
        {
            flags |= ActDominionFlag.ActiveInRun;
        }
        if (isDread && active == null && _run.CurrentRoom?.RoomType == RoomType.Boss)
        {
            flags |= ActDominionFlag.ClearedForBoss;
        }
        switch (domId)
        {
            case ActDominion.CeremonialBeast:
            case ActDominion.KaiserCrab:
            case ActDominion.TestSubject:
                flags |= ActDominionFlag.IsEnemyBuffDominion;
                break;
            case ActDominion.Vantom:
                flags |= ActDominionFlag.IsEnemyBuffDominion | ActDominionFlag.HasSlipperyDominion;
                break;
            case ActDominion.WaterfallGiant:
                flags |= ActDominionFlag.IsEnemyBuffDominion | ActDominionFlag.HasExplosiveDominion;
                break;
            case ActDominion.Aeonglass:
            case ActDominion.Insatiable:
            case ActDominion.Kin:
            case ActDominion.KnowledgeDemon:
            case ActDominion.LagavulinMatriarch:
            case ActDominion.Queen:
            case ActDominion.SoulFysh:
                flags |= ActDominionFlag.IsPlayerDebuffDominion;
                break;
        }
        g[Gl.ActDominion] = domId;
        g[Gl.ActDominionFlags] = flags;
    }

    internal static int ClassifyDominion(DominionModel? dom)
    {
        if (dom == null)
        {
            return ActDominion.None;
        }
        return dom switch
        {
            AeonglassDominion => ActDominion.Aeonglass,
            CeremonialBeastDominion => ActDominion.CeremonialBeast,
            InsatiableDominion => ActDominion.Insatiable,
            KaiserCrabDominion => ActDominion.KaiserCrab,
            KinDominion => ActDominion.Kin,
            KnowledgeDemonDominion => ActDominion.KnowledgeDemon,
            LagavulinMatriarchDominion => ActDominion.LagavulinMatriarch,
            QueenDominion => ActDominion.Queen,
            SoulFyshDominion => ActDominion.SoulFysh,
            TestSubjectDominion => ActDominion.TestSubject,
            VantomDominion => ActDominion.Vantom,
            WaterfallGiantDominion => ActDominion.WaterfallGiant,
            _ => ActDominion.Unknown,
        };
    }
}
