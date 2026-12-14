// Adapted from spirenet host/SpireHost.Driver/DecisionModel.cs, host/SpireHost.Driver/RunContext.cs, host/SpireHost.Driver/Episode.cs, host/SpireHost.Driver.Rooms/Rewards.cs and host/SpireHost.Driver.Events/EventRoomHandler.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

/// <summary>The five numbers of public run history the host tracks per episode (GLOBAL 44-48).</summary>
public sealed class EpisodeCounters
{
    public long CombatsWon;
    public int ElitesWon, BossesWon;
    public int LastWonRoomType = -1;
    public int LastWonTotalFloor = -1;
}

/// <summary>
/// Everything the encoder reads about one screen: kind, acting seat, the run state, the screen's context (offered cards and
/// buttons, or the event page), the parent menus visible behind it, and the legal actions in the host driver's canonical order.
/// Replaces the host's Decision + RunContext. Build it with <see cref="ForCardReward"/> / <see cref="ForEvent"/>; nothing here
/// applies an action.
/// </summary>
public sealed partial class BotScreen
{
    public DecisionKind Kind;

    /// <summary>Kind-specific; 0 for the two supported screens.</summary>
    public int SubKind;

    public int ActingSeat;

    public RunState Run = null!;

    public EpisodeCounters Counters = new EpisodeCounters();

    /// <summary><see cref="CardRewardContext"/> or <see cref="EventContext"/>.</summary>
    public object? Context;

    public readonly List<LegalAction> Actions = new List<LegalAction>(32);

    /// <summary>Multi-seat only (GLOBAL 52-59): zeros in a single-seat run.</summary>
    public readonly int[] SeatScreens = new int[4];
    public readonly int[] SeatStatuses = new int[4];

    /// <summary>The Reward screen behind a card reward: the active reward set's rewards in order (null = none). See <see cref="BotNetAccess.ActiveRewards"/>.</summary>
    public IReadOnlyList<Reward>? ParentRewards;

    /// <summary>The shop shelf behind the screen (only read when the current room is a merchant).</summary>
    public IReadOnlyList<MerchantEntry>? ParentShop;

    /// <summary>The rest site's options behind the screen (only read when the current room is a rest site).</summary>
    public IReadOnlyList<RestSiteOption>? ParentRest;

    /// <summary>Out-of-combat potion use already requested (host: PotionModel.IsQueued for a local seat).</summary>
    public Func<PotionModel, bool> IsPotionQueued = static p => p.IsQueued;

    public void Add(Verb verb, int seat, GameRef source = default)
    {
        Actions.Add(new LegalAction(verb, seat, source));
    }

    /// <summary>
    /// Puts the actions into the host's canonical order (stable insertion sort on (verb, seat, source kind, source index,
    /// target index, aux)); throws on two actions with the same key, as the host does.
    /// </summary>
    public void Seal()
    {
        List<LegalAction> a = Actions;
        for (int i = 1; i < a.Count; i++)
        {
            LegalAction x = a[i];
            int j = i - 1;
            while (j >= 0 && LegalAction.Compare(a[j], x) > 0)
            {
                a[j + 1] = a[j];
                j--;
            }
            a[j + 1] = x;
        }
        for (int i = 1; i < a.Count; i++)
        {
            if (LegalAction.Compare(a[i - 1], a[i]) == 0)
            {
                throw new InvalidOperationException($"BotScreen {Kind}: two actions share the canonical key {a[i]}.");
            }
        }
    }

    // =====================================================================================================
    //  CARD REWARD (host: SpireHost.Driver.Rooms/Rewards.cs CardRewardSelector.GetSelectedCardReward)
    // =====================================================================================================

    private const string RerollId = "REROLL"; // CardRewardAlternative.Generate

    /// <summary>
    /// A card reward screen. <paramref name="alternatives"/> is the list the game hands to the selector; a REROLL that the screen would no
    /// longer show (!reward.CanReroll) is dropped. Actions: one ChooseOption per alternative (ordinal = index in the exposed list), one
    /// PickOfferCard per card (ordinal = index in the options); no potion actions (a nested screen).
    /// </summary>
    public static BotScreen ForCardReward(RunState run, int seat, CardReward reward, IReadOnlyList<CardCreationResult> options,
        IReadOnlyList<CardRewardAlternative> alternatives, EpisodeCounters counters)
    {
        var exposed = new List<CardRewardAlternative>(alternatives.Count);
        for (int k = 0; k < alternatives.Count; k++)
        {
            CardRewardAlternative alt = alternatives[k];
            if (alt.OptionId == RerollId && !reward.CanReroll)
            {
                continue;
            }
            exposed.Add(alt);
        }
        var s = new BotScreen { Kind = DecisionKind.CardReward, ActingSeat = seat, Run = run, Counters = counters };
        s.Context = new CardRewardContext { Reward = reward, Options = options, Alternatives = exposed };
        for (int i = 0; i < options.Count; i++)
        {
            s.Add(Verb.PickOfferCard, seat, GameRef.OfCard(options[i].Card, i));
        }
        for (int k = 0; k < exposed.Count; k++)
        {
            s.Add(Verb.ChooseOption, seat, GameRef.OfCardRewardAlt(exposed[k], k));
        }
        s.CaptureParents(seat);
        s.Seal();
        return s;
    }

    // =====================================================================================================
    //  EVENT (host: SpireHost.Driver.Events/EventRoomHandler.cs Step, single seat)
    // =====================================================================================================

    /// <summary>
    /// The event page of <paramref name="seat"/> as the UI shows it. A finished event gets the synthesized PROCEED; otherwise one
    /// ChooseOption per button that is not locked, not an already-chosen DisableOnChosen option. Then the out-of-combat potion actions
    /// of the room-frame extension (DiscardPotion, UsePotion per usable potion). Single seat only.
    /// </summary>
    public static BotScreen ForEvent(RunState run, int seat, EventModel ev, EpisodeCounters counters, ISet<PotionModel>? pendingDiscard = null)
    {
        if (run.Players.Count != 1)
        {
            throw new NotSupportedException("BotScreen.ForEvent: single-seat runs only");
        }
        Player owner = run.Players[seat];
        var s = new BotScreen { Kind = DecisionKind.Event, ActingSeat = seat, Run = run, Counters = counters };
        var ctx = new EventContext();
        s.Context = ctx;
        ctx.BeginPage(ev);
        if (ev.IsFinished)
        {
            ctx.AddSynthesizedProceed();
            s.Add(Verb.Proceed, seat);
        }
        else
        {
            IReadOnlyList<EventOption> options = ev.CurrentOptions;
            for (int i = 0; i < options.Count; i++)
            {
                EventOption o = options[i];
                bool willKill = o.WillKillPlayer?.Invoke(owner) ?? false;
                EventOptionInfo view = ctx.AddOption(o, i, willKill);
                if (o.IsLocked)
                {
                    continue;
                }
                if (o.WasChosen && BotNetAccess.DisableOnChosen(o))
                {
                    continue; // Chosen() would be a no-op
                }
                view.Legal = true;
                s.Add(Verb.ChooseOption, seat, GameRef.OfEventOption(o, i));
            }
        }
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        s.Seal();
        return s;
    }

    // ---- the host's OutOfCombatPotions room-frame extension (Driver.Rooms/Potions.cs) ----

    private void AddOutOfCombatPotions(int seat, ISet<PotionModel>? pendingDiscard)
    {
        if (CombatManager.Instance.IsInProgress)
        {
            return;
        }
        if (Run.IsGameOver || RunManager.Instance.IsPotionUseLocked)
        {
            return;
        }
        Player player = Run.Players[seat];
        if (player.Creature.IsDead || !player.CanUseOrRemovePotions)
        {
            return;
        }
        IReadOnlyList<PotionModel?> slots = player.PotionSlots;
        for (int i = 0; i < slots.Count; i++)
        {
            PotionModel? p = slots[i];
            if (p == null || IsPotionQueued(p) || p.HasBeenRemovedFromState || (pendingDiscard != null && pendingDiscard.Contains(p)))
            {
                continue;
            }
            Add(Verb.DiscardPotion, seat, GameRef.OfPotionSlot(player, i));
            if (TryUiUse(p, player))
            {
                Add(Verb.UsePotion, seat, GameRef.OfPotionSlot(player, i));
            }
        }
    }

    /// <summary>The UI's use button for an out-of-combat potion; false when it cannot be used now.</summary>
    private static bool TryUiUse(PotionModel p, Player owner)
    {
        if (p.Usage != PotionUsage.AnyTime || !p.PassesCustomUsabilityCheck)
        {
            return false;
        }
        TargetType tt = p.TargetType;
        Creature self = owner.Creature;
        if (tt == TargetType.AnyEnemy || p.CanThrowAtAlly())
        {
            return false;
        }
        Creature? uiTarget = tt == TargetType.Self ? self : null;
        Creature? enqueued = uiTarget ?? (p.IsValidTarget(self) ? self : null);
        Creature? atExecution = enqueued != null ? enqueued.Player!.Creature : (tt != TargetType.TargetedNoCreature ? self : null);
        return p.IsValidTarget(atExecution);
    }

    // =====================================================================================================
    //  Parent menus (host: read inside EncodePubParentMenu through RunContext.RunManager)
    // =====================================================================================================

    private void CaptureParents(int seat)
    {
        RunManager? rm = RunManager.Instance;
        if (rm == null)
        {
            return;
        }
        ParentRewards = BotNetAccess.ActiveRewards(rm, seat);
        if (Run.CurrentRoom is MerchantRoom && rm.MerchantSynchronizer is { } ms)
        {
            ParentShop = ms.GetInventoryFor(Run.Players[seat])?.AllEntries;
        }
        if (Run.CurrentRoom is RestSiteRoom && rm.RestSiteSynchronizer is { } rs)
        {
            ParentRest = rs.GetOptionsForPlayer(Run.Players[seat]);
        }
    }
}
