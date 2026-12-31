using System;
using System.Collections.Generic;
using System.Collections;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// The game members the encoder needs that have no public equivalent of identical behaviour, read through cached reflection.
/// A member that is missing (a game patch renamed it) throws a MissingMemberException naming it, instead of returning a guess.
///   MerchantEntry._cost (protected field)                  RemovalCost
///   ActModel.NumberOfWeakEncounters (protected virtual)    NumberOfWeakEncounters
///   ActChangeSynchronizer._readyPlayers (private field)    ActReady
///   RewardsSetSynchronizer._rewardStates (private field), PlayerRewardState.rewardsStack, RewardsSetState.set   ActiveRewards
/// </summary>
public static class BotNetAccess
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static FieldInfo? _cost;
    private static PropertyInfo? _weak;
    private static PropertyInfo? _disableOnChosen;
    private static PropertyInfo? _rewardType;
    private static FieldInfo? _cardTypes;
    private static FieldInfo? _specialCard;
    private static FieldInfo? _readyPlayers;
    private static FieldInfo? _rewardStates, _rewardsStack, _set;

    private static FieldInfo Field(ref FieldInfo? cache, System.Type owner, string name)
    {
        return cache ??= owner.GetField(name, Any)
            ?? throw new MissingMemberException(owner.FullName, name);
    }

    private static System.Type Nested(System.Type owner, string name)
    {
        return owner.GetNestedType(name, BindingFlags.Public | BindingFlags.NonPublic)
            ?? throw new MissingMemberException(owner.FullName, name);
    }

    /// <summary>Reward.RewardType (protected abstract property): the reward's kind, as the enum value (the vocabulary enum RewardType).</summary>
    public static int RewardType(Reward reward)
    {
        _rewardType ??= typeof(Reward).GetProperty("RewardType", Any)
            ?? throw new MissingMemberException(typeof(Reward).FullName, "RewardType");
        return Convert.ToInt32(_rewardType.GetValue(reward)!);
    }

    private static FieldInfo? _ownedRelics, _newRelics, _drinkRelic;

    /// <summary>RelicTrader._ownedRelics / _newRelics (private fields; the getters fill them with the event's RNG, so they are not called).</summary>
    public static IReadOnlyList<RelicModel>? RelicTraderOwned(MegaCrit.Sts2.Core.Models.Events.RelicTrader ev)
    {
        return (IReadOnlyList<RelicModel>?)Field(ref _ownedRelics, typeof(MegaCrit.Sts2.Core.Models.Events.RelicTrader), "_ownedRelics").GetValue(ev);
    }

    public static IReadOnlyList<RelicModel>? RelicTraderNew(MegaCrit.Sts2.Core.Models.Events.RelicTrader ev)
    {
        return (IReadOnlyList<RelicModel>?)Field(ref _newRelics, typeof(MegaCrit.Sts2.Core.Models.Events.RelicTrader), "_newRelics").GetValue(ev);
    }

    public static RelicModel? NonupeipeDrink(MegaCrit.Sts2.Core.Models.Events.ThermaeNonupeipe ev)
    {
        return (RelicModel?)Field(ref _drinkRelic, typeof(MegaCrit.Sts2.Core.Models.Events.ThermaeNonupeipe), "_drinkRelic").GetValue(ev);
    }

    /// <summary>TheFutureOfPotions._cardTypes (private field, filled when the event is generated; read directly so no RNG is drawn).</summary>
    public static Dictionary<PotionModel, MegaCrit.Sts2.Core.Entities.Cards.CardType>? FutureOfPotionsCardTypes(MegaCrit.Sts2.Core.Models.Events.TheFutureOfPotions ev)
    {
        return (Dictionary<PotionModel, MegaCrit.Sts2.Core.Entities.Cards.CardType>?)Field(ref _cardTypes, typeof(MegaCrit.Sts2.Core.Models.Events.TheFutureOfPotions), "_cardTypes").GetValue(ev);
    }

    /// <summary>SpecialCardReward._card (non-public field): the card the reward button shows.</summary>
    public static MegaCrit.Sts2.Core.Models.CardModel? SpecialCard(SpecialCardReward reward)
    {
        return (MegaCrit.Sts2.Core.Models.CardModel?)Field(ref _specialCard, typeof(SpecialCardReward), "_card").GetValue(reward);
    }

    /// <summary>
    /// ActChangeSynchronizer._readyPlayers[slot]: the seat's cast vote to move to the next act (the list is filled lazily, so a slot past its
    /// end is not ready). Public API only has IsWaitingForOtherPlayers for the local seat.
    /// </summary>
    public static bool ActReady(ActChangeSynchronizer? sync, int slot)
    {
        if (sync == null || slot < 0)
        {
            return false;
        }
        IList? ready = (IList?)Field(ref _readyPlayers, typeof(ActChangeSynchronizer), "_readyPlayers").GetValue(sync);
        return ready != null && slot < ready.Count && ready[slot] is true;
    }

    /// <summary>EventOption.DisableOnChosen (non-public property; the host's event handler skips an already chosen option that has it).</summary>
    public static bool DisableOnChosen(EventOption option)
    {
        _disableOnChosen ??= typeof(EventOption).GetProperty("DisableOnChosen", Any)
            ?? throw new MissingMemberException(typeof(EventOption).FullName, "DisableOnChosen");
        return (bool)_disableOnChosen.GetValue(option)!;
    }

    /// <summary>MerchantEntry._cost: what the removal entry stores before the price hooks (the public Cost already applies Hook.ModifyMerchantPrice in a merchant room).</summary>
    public static int RemovalCost(MerchantEntry entry)
    {
        return (int)Field(ref _cost, typeof(MerchantEntry), "_cost").GetValue(entry)!;
    }

    /// <summary>ActModel.NumberOfWeakEncounters, a per-act constant (the base getter is `ldc.i4.3`); AllWeakEncounters is a different, computed list.</summary>
    public static int NumberOfWeakEncounters(ActModel act)
    {
        _weak ??= typeof(ActModel).GetProperty("NumberOfWeakEncounters", Any)
            ?? throw new MissingMemberException(typeof(ActModel).FullName, "NumberOfWeakEncounters");
        return (int)_weak.GetValue(act)!;
    }

    /// <summary>
    /// The rewards of the reward set on top of the seat's stack (the Reward screen behind a card reward), or null when the seat has none.
    /// Same walk as the host: _rewardStates[seat].rewardsStack, last entry, .set.Rewards.
    /// </summary>
    public static IReadOnlyList<Reward>? ActiveRewards(RunManager rm, int seat)
    {
        RewardsSetSynchronizer? rss = rm.RewardsSetSynchronizer;
        if (rss == null)
        {
            return null;
        }
        System.Type sync = typeof(RewardsSetSynchronizer);
        IList? states = (IList?)Field(ref _rewardStates, sync, "_rewardStates").GetValue(rss);
        if (states == null || seat >= states.Count)
        {
            return null;
        }
        object state = states[seat]!;
        IList? stack = (IList?)Field(ref _rewardsStack, Nested(sync, "PlayerRewardState"), "rewardsStack").GetValue(state);
        if (stack == null || stack.Count == 0)
        {
            return null;
        }
        object top = stack[stack.Count - 1]!;
        RewardsSet? set = (RewardsSet?)Field(ref _set, Nested(sync, "RewardsSetState"), "set").GetValue(top);
        return set?.Rewards;
    }
}
