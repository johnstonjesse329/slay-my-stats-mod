// Adapted from spirenet host/SpireHost.Driver.Combat/SelectionCapture.cs (InferDeckSourceModel). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// The model that raised a deck card prompt (GLOBAL prompt_source), attributed exactly as the host does: walk the call stack of the
/// CardSelectCmd.From* call (so call it from a prefix on that method, on the calling thread) up to the first relic / event / card / power /
/// potion model type; stop with null at a rest-site option, merchant entry or reward frame; last fallback the active event. An explicit
/// source argument or choice-context source wins over this (set CardSelectPrompt.SourceModel from it); a DeckForEnchantment prompt falls
/// back to the enchantment itself.
/// </summary>
public static class CardSelectSource
{
    private static Dictionary<Type, AbstractModel>? _byType;

    private static Dictionary<Type, AbstractModel> ModelsByType()
    {
        if (_byType != null)
        {
            return _byType;
        }
        var map = new Dictionary<Type, AbstractModel>();
        foreach (AbstractModel m in ModelDb.All)
        {
            if (m is RelicModel or EventModel or CardModel or PowerModel or PotionModel)
            {
                map.TryAdd(m.GetType(), m);
            }
        }
        _byType = map;
        return map;
    }

    public static AbstractModel? InferDeckSource(Player? player, AbstractModel? hint = null)
    {
        if (hint != null)
        {
            return hint;
        }
        try
        {
            Dictionary<Type, AbstractModel> models = ModelsByType();
            StackFrame[] frames = new StackTrace(false).GetFrames();
            for (int i = 0; i < frames.Length; i++)
            {
                Type? t = frames[i].GetMethod()?.DeclaringType;
                if (t == null)
                {
                    continue;
                }
                while (t.DeclaringType != null)
                {
                    t = t.DeclaringType;
                }
                if (t == typeof(CardSelectSource) || t.FullName == "MegaCrit.Sts2.Core.Commands.CardSelectCmd")
                {
                    continue;
                }
                if (typeof(RestSiteOption).IsAssignableFrom(t) || typeof(MerchantEntry).IsAssignableFrom(t) || typeof(Reward).IsAssignableFrom(t))
                {
                    return null;
                }
                if (models.TryGetValue(t, out AbstractModel? found))
                {
                    return found;
                }
            }
            if (player?.RunState?.CurrentRoom is EventRoom)
            {
                EventModel? ev = RunManager.Instance?.EventSynchronizer?.GetEventForPlayer(player);
                if (ev != null)
                {
                    return ev;
                }
            }
        }
        catch
        {
            // never disturb a selection prompt
        }
        return null;
    }
}
