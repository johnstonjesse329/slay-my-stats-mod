// Adapted from spirenet host/SpireHost.Driver/DecisionModel.cs, host/SpireHost.Driver/RunContext.cs, host/SpireHost.Driver/Episode.cs, host/SpireHost.Driver.Rooms/Rewards.cs and host/SpireHost.Driver.Events/EventRoomHandler.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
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
/// The public per-seat progress of a multi-seat run (GLOBAL 52-59): the screen each seat has open (a DecisionKind value) and its
/// status bits (<see cref="SeatStatus"/>). The host tracks these itself (RunContext.SeatScreen / SeatStatusBits); a caller that has
/// the same facts passes them here. Slots of seats >= the seat count stay 0. <see cref="FromRoom"/> is the live default.
/// </summary>
public sealed class SeatProgress
{
    public readonly int[] Screens = new int[4];
    public readonly int[] Statuses = new int[4];

    /// <summary>
    /// The live default, from the game's own state for every seat (<see cref="GameSeatSignals"/>): the room's screen and the game's
    /// per-seat screen type (reward screen / map open), the five votes and choices its synchronizers keep, and the act-change ready
    /// list. Differs from the host's bookkeeping only where the game shows less: a seat peeking at the map from inside its room looks
    /// like one that left it (NetScreenType.Map), and a prompt (card selection, relic picking) is not a screen of its own here.
    /// </summary>
    public static SeatProgress FromRoom(RunState run)
    {
        RunManager? rm = RunManager.Instance;
        if (rm == null || Math.Min(run.Players.Count, 4) < 2)
        {
            return new SeatProgress();
        }
        DecisionKind room = run.CurrentRoom switch
        {
            MapRoom => DecisionKind.Map,
            EventRoom => DecisionKind.Event,
            MerchantRoom => DecisionKind.Shop,
            RestSiteRoom => DecisionKind.Rest,
            TreasureRoom => DecisionKind.Treasure,
            _ => DecisionKind.None,
        };
        return Compute(Math.Min(run.Players.Count, 4), new SeatRoomFacts(CombatManager.Instance.IsInProgress, room), new GameSeatSignals(rm, run));
    }

    /// <summary>
    /// GLOBAL 52-59 from room facts and per-seat signals, the host's rules (RunContext.SeatScreen / SeatStatusBits): COMBAT while a combat
    /// runs; REWARD while the seat shows its reward screen; NONE once it is ready for the next act; MAP once its map is open or in a map
    /// room; else the room's screen. Status bits: Proceeded (map open outside a map room), VotedMap, ActReady, VotedSharedPage,
    /// VotedTreasure, RestDone, each only in the room that owns it (the host resets them at every room entry).
    /// </summary>
    public static SeatProgress Compute(int seats, SeatRoomFacts facts, ISeatSignals sig)
    {
        var p = new SeatProgress();
        int n = Math.Min(seats, 4);
        if (n < 2)
        {
            return p;
        }
        for (int s = 0; s < n; s++)
        {
            NetScreenType? net = facts.CombatInProgress ? null : sig.Screen(s);
            bool actReady = !facts.CombatInProgress && sig.ActReady(s);
            bool mapOpen = net == NetScreenType.Map && facts.Room != DecisionKind.Map;
            int status = 0;
            if (mapOpen)
            {
                status |= (int)SeatStatus.Proceeded;
            }
            if (actReady)
            {
                status |= (int)SeatStatus.ActReady;
            }
            if ((facts.Room == DecisionKind.Map || mapOpen) && sig.VotedMap(s))
            {
                status |= (int)SeatStatus.VotedMap;
            }
            switch (facts.Room)
            {
                case DecisionKind.Event when sig.VotedSharedPage(s):
                    status |= (int)SeatStatus.VotedSharedPage;
                    break;
                case DecisionKind.Treasure when sig.VotedTreasure(s):
                    status |= (int)SeatStatus.VotedTreasure;
                    break;
                case DecisionKind.Rest when sig.RestChosen(s):
                    status |= (int)SeatStatus.RestDone;
                    break;
            }
            DecisionKind screen;
            if (facts.CombatInProgress)
            {
                screen = DecisionKind.Combat;
            }
            else if (net == NetScreenType.Rewards)
            {
                screen = DecisionKind.Reward;
            }
            else if (actReady)
            {
                screen = DecisionKind.None;
            }
            else if (mapOpen || facts.Room == DecisionKind.Map)
            {
                screen = DecisionKind.Map;
            }
            else
            {
                screen = facts.Room;
            }
            p.Screens[s] = (int)screen;
            p.Statuses[s] = status;
        }
        return p;
    }

    private void CopyTo(BotScreen s)
    {
        Array.Copy(Screens, s.SeatScreens, 4);
        Array.Copy(Statuses, s.SeatStatuses, 4);
    }

    internal static void Apply(BotScreen s, RunState run, SeatProgress? progress)
    {
        if (run.Players.Count > 1)
        {
            (progress ?? FromRoom(run)).CopyTo(s);
        }
    }
}

/// <summary>
/// Everything the encoder reads about one screen: kind, acting seat, the run state, the screen's context (offered cards and
/// buttons, or the event page), the parent menus visible behind it, and the legal actions in the host driver's canonical order.
/// Replaces the host's Decision + RunContext. Build it with <see cref="ForCardReward"/> / <see cref="ForEvent"/> / <see cref="ForMap"/> / <see cref="ForRest"/> / <see cref="ForReward"/> / <see cref="ForTreasure"/> / <see cref="ForBundle"/>; nothing here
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

    /// <summary>The kind's context class (<see cref="CardRewardContext"/>, <see cref="EventContext"/>, <see cref="MapContext"/>, <see cref="RestContext"/>, <see cref="RewardContext"/>, <see cref="TreasureContext"/>, <see cref="BundleContext"/>).</summary>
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

    public void Add(Verb verb, int seat, GameRef source = default, int aux = 0)
    {
        Actions.Add(new LegalAction(verb, seat, source, aux: aux));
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
        IReadOnlyList<CardRewardAlternative> alternatives, EpisodeCounters counters, SeatProgress? progress = null)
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
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    // =====================================================================================================
    //  EVENT (host: SpireHost.Driver.Events/EventRoomHandler.cs Step, single seat)
    // =====================================================================================================

    /// <summary>
    /// The event page of <paramref name="seat"/> as the UI shows it. A finished event gets the synthesized PROCEED; otherwise one
    /// ChooseOption per button that is not locked, not an already-chosen DisableOnChosen option. Then the out-of-combat potion actions
    /// of the room-frame extension (DiscardPotion, UsePotion per usable potion). Any seat of a 1-4 seat run: a seat that already voted on a shared page has no
    /// decision (throws); a shared page also carries the seats' votes; an option that would kill the player is not clickable with more than one seat.
    /// </summary>
    public static BotScreen ForEvent(RunState run, int seat, EventModel ev, EpisodeCounters counters, ISet<PotionModel>? pendingDiscard = null,
        SeatProgress? progress = null, Func<PotionModel, bool>? isPotionQueued = null)
    {
        if (ev is MegaCrit.Sts2.Core.Models.Events.FakeMerchant { StartedFight: false })
        {
            throw new NotSupportedException("BotScreen.ForEvent: the unstarted FakeMerchant event is a shop screen, not an event page");
        }
        Player owner = run.Players[seat];
        bool multi = run.Players.Count > 1;
        var s = new BotScreen { Kind = DecisionKind.Event, ActingSeat = seat, Run = run, Counters = counters };
        if (isPotionQueued != null)
        {
            s.IsPotionQueued = isPotionQueued;
        }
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
            bool sharedVote = multi && ev.IsShared;
            EventSynchronizer? sync = RunManager.Instance?.EventSynchronizer;
            if (sharedVote && sync != null && sync.GetPlayerVote(owner).HasValue)
            {
                throw new InvalidOperationException("BotScreen.ForEvent: seat " + seat + " has voted on this shared event page (no decision to build)");
            }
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
                if (multi && willKill)
                {
                    continue; // NEventOptionButton.OnRelease blocks it in multiplayer only (:266-284)
                }
                view.Legal = true;
                s.Add(Verb.ChooseOption, seat, GameRef.OfEventOption(o, i));
            }
            if (sharedVote && sync != null)
            {
                // The votes cast so far are public (EventSynchronizer.PlayerVoteChanged / GetPlayerVote).
                for (int p = 0; p < run.Players.Count; p++)
                {
                    uint? vote = sync.GetPlayerVote(run.Players[p]);
                    ctx.SeatVotes.Add(vote.HasValue ? (int)vote.Value : -1);
                }
            }
        }
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    // =====================================================================================================
    //  MAP (host: SpireHost.Driver/MapHandler.cs Step, single seat)
    // =====================================================================================================

    /// <summary>
    /// The map screen: one Travel action per node the UI marks travelable (the next row of the current node, the start row on a fresh act,
    /// the boss rows), in (row, col) order, plus the out-of-combat potion actions. Single seat only.
    /// </summary>
    public static BotScreen ForMap(RunState run, int seat, EpisodeCounters counters, ISet<PotionModel>? pendingDiscard = null,
        SeatProgress? progress = null, Func<PotionModel, bool>? isPotionQueued = null)
    {
        bool multi = run.Players.Count > 1;
        MapSelectionSynchronizer? msync = RunManager.Instance?.MapSelectionSynchronizer;
        if (multi && msync != null && MapVoteOf(msync, run.Players[seat]) != null)
        {
            throw new InvalidOperationException("BotScreen.ForMap: seat " + seat + " has voted on the map (no decision to build)");
        }
        ActMap map = run.Map;
        var ctx = new MapContext { Map = map };
        List<MapPoint> travelable = ctx.Travelable;
        IReadOnlyList<MapCoord> visited = run.VisitedMapCoords;
        if (visited.Count == 0)
        {
            travelable.Add(map.StartingMapPoint);
        }
        else
        {
            MapCoord last = visited[visited.Count - 1];
            if (map.SecondBossMapPoint != null && last == map.BossMapPoint.coord)
            {
                travelable.Add(map.SecondBossMapPoint);
            }
            else if (last.row == map.GetRowCount() - 1)
            {
                travelable.Add(map.BossMapPoint);
            }
            else
            {
                MapPoint? point = map.GetPoint(last);
                if (point == null)
                {
                    travelable.Add(map.StartingMapPoint);
                }
                else
                {
                    foreach (MapPoint next in MapTravel.GetTravelablePointsFrom(run, point))
                    {
                        travelable.Add(next);
                    }
                }
            }
        }
        travelable.Sort(static (a, b) => a.coord.row != b.coord.row ? a.coord.row.CompareTo(b.coord.row) : a.coord.col.CompareTo(b.coord.col));
        if (multi && msync != null)
        {
            // The votes cast so far are public (MapSelectionSynchronizer.GetVote of the current map generation).
            for (int p = 0; p < run.Players.Count; p++)
            {
                MapCoord? vc = MapVoteOf(msync, run.Players[p]);
                ctx.SeatVotes.Add(vc.HasValue ? map.GetPoint(vc.Value) : null);
            }
        }
        var s = new BotScreen { Kind = DecisionKind.Map, ActingSeat = seat, Run = run, Counters = counters, Context = ctx };
        if (isPotionQueued != null)
        {
            s.IsPotionQueued = isPotionQueued;
        }
        for (int i = 0; i < travelable.Count; i++)
        {
            s.Add(Verb.Travel, seat, GameRef.OfMapPoint(travelable[i]));
        }
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    /// <summary>The map location the player voted for in this map generation, or null.</summary>
    private static MapCoord? MapVoteOf(MapSelectionSynchronizer sync, Player player)
    {
        MapVote? v = sync.GetVote(player);
        return v.HasValue && v.Value.mapGenerationCount == sync.MapGenerationCount ? v.Value.coord : null;
    }

    // =====================================================================================================
    //  REST (host: SpireHost.Driver.Rooms/Rest.cs RestHandler.Step, single seat)
    // =====================================================================================================

    /// <summary>
    /// The rest site: one ChooseOption per enabled option (ordinal = index in <paramref name="options"/>), PROCEED once a choice has
    /// succeeded (<paramref name="successes"/> > 0, counted by the caller) or when there are no options, then the potion actions.
    /// A MEND option has no target in a single-seat run and so no action. Single seat only.
    /// </summary>
    public static BotScreen ForRest(RunState run, int seat, IReadOnlyList<RestSiteOption> options, int successes, EpisodeCounters counters,
        ISet<PotionModel>? pendingDiscard = null, SeatProgress? progress = null, Func<PotionModel, bool>? isPotionQueued = null)
    {
        var s = new BotScreen { Kind = DecisionKind.Rest, ActingSeat = seat, Run = run, Counters = counters };
        if (isPotionQueued != null)
        {
            s.IsPotionQueued = isPotionQueued;
        }
        s.Context = new RestContext { Options = options, Successes = successes };
        for (int i = 0; i < options.Count; i++)
        {
            if (!options[i].IsEnabled)
            {
                continue;
            }
            if (options[i] is MendRestSiteOption)
            {
                // One action per target: every player except the owner (none in a single-seat run).
                for (int t = 0; t < run.Players.Count; t++)
                {
                    if (t != seat)
                    {
                        s.Add(Verb.ChooseOption, seat, GameRef.OfRestOption(options[i], i), aux: t);
                    }
                }
                continue;
            }
            s.Add(Verb.ChooseOption, seat, GameRef.OfRestOption(options[i], i));
        }
        if (successes > 0 || options.Count == 0)
        {
            s.Add(Verb.Proceed, seat);
        }
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    // =====================================================================================================
    //  REWARD (host: SpireHost.Driver.Rooms/Rewards.cs RewardFrame.Build)
    // =====================================================================================================

    /// <summary>
    /// A rewards screen. One ChooseOption per reward not yet taken that a click can still take (a potion with a full belt, an upgrade / removal
    /// reward without a valid card are not offered), PROCEED (the skip button while rewards are left) unless the set disallows skipping with
    /// rewards left, then the potion actions. The host answers gold itself (AutoGold) and so never asks the bot while a gold reward is
    /// untaken: build this screen after the gold is taken to match what the bot was trained on.
    /// </summary>
    public static BotScreen ForReward(RunState run, int seat, RewardsSet set, bool terminal, EpisodeCounters counters, ISet<PotionModel>? pendingDiscard = null,
        SeatProgress? progress = null, Func<PotionModel, bool>? isPotionQueued = null)
    {
        var s = new BotScreen { Kind = DecisionKind.Reward, ActingSeat = seat, Run = run, Counters = counters };
        if (isPotionQueued != null)
        {
            s.IsPotionQueued = isPotionQueued;
        }
        s.Context = new RewardContext { Set = set, Terminal = terminal };
        Player player = set.Player;
        List<Reward> rewards = set.Rewards;
        bool anyUntaken = false;
        for (int i = 0; i < rewards.Count; i++)
        {
            Reward r = rewards[i];
            if (r.SuccessfullySelected)
            {
                continue;
            }
            anyUntaken = true;
            if (r is LinkedRewardSet || r.ParentRewardSet != null)
            {
                throw new NotSupportedException("BotScreen.ForReward: a linked reward set is not supported");
            }
            if (!IsTakeEffective(r, player, run))
            {
                continue;
            }
            s.Add(Verb.ChooseOption, seat, GameRef.OfReward(r, i));
        }
        bool skipDisallowed = set.DisallowSkipping && anyUntaken;
        if (!skipDisallowed && Hook.ShouldProceedToNextMapPoint(run))
        {
            s.Add(Verb.Proceed, seat);
        }
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    private static bool IsTakeEffective(Reward r, Player player, RunState run)
    {
        switch (r)
        {
            case PotionReward pr:
                return player.HasOpenPotionSlots || pr.Potion == null || !Hook.ShouldProcurePotion(run, player.Creature.CombatState, pr.Potion, player);
            case CardUpgradeReward:
                return AnyDeckCard(player, upgradable: true);
            case CardRemovalReward:
                return AnyDeckCard(player, upgradable: false);
            default:
                return true;
        }
    }

    private static bool AnyDeckCard(Player player, bool upgradable)
    {
        IReadOnlyList<CardModel> deck = player.Deck.Cards;
        for (int i = 0; i < deck.Count; i++)
        {
            if (upgradable ? deck[i].IsUpgradable : deck[i].IsRemovable)
            {
                return true;
            }
        }
        return false;
    }

    // =====================================================================================================
    //  TREASURE (host: SpireHost.Driver.Rooms/Treasure.cs TreasureHandler.Step, relic page, single seat)
    // =====================================================================================================

    /// <summary>
    /// The relic page of an opened chest: one ChooseOption per offered relic (ordinal = index in <paramref name="relics"/>), SKIP, then the potion
    /// actions; once picking is <paramref name="finished"/> (or the chest was empty) only PROCEED and the potion actions. (The chest page, the empty chest and the finished page have one action and the host never asks the bot there.) Single seat only.
    /// </summary>
    public static BotScreen ForTreasure(RunState run, int seat, IReadOnlyList<RelicModel> relics, EpisodeCounters counters, ISet<PotionModel>? pendingDiscard = null, bool finished = false,
        SeatProgress? progress = null, Func<PotionModel, bool>? isPotionQueued = null)
    {
        bool multi = run.Players.Count > 1;
        var s = new BotScreen { Kind = DecisionKind.Treasure, SubKind = (int)TreasurePhase.Relic, ActingSeat = seat, Run = run, Counters = counters };
        if (finished)
        {
            relics = Array.Empty<RelicModel>(); // relic picking done (or an empty chest): only the proceed button is left
        }
        var tctx = new TreasureContext { Relics = relics };
        s.Context = tctx;
        if (isPotionQueued != null)
        {
            s.IsPotionQueued = isPotionQueued;
        }
        if (multi && !finished)
        {
            // The votes cast so far are public (TreasureRoomRelicSynchronizer.GetPlayerVote); no skip with more than one player.
            TreasureRoomRelicSynchronizer? tsync = RunManager.Instance?.TreasureRoomRelicSynchronizer;
            for (int p = 0; p < run.Players.Count; p++)
            {
                TreasureRoomRelicSynchronizer.PlayerVote? pv = tsync?.GetPlayerVote(run.Players[p]);
                tctx.SeatVotes.Add(pv != null && pv.voteReceived && pv.index.HasValue ? pv.index.Value : -1);
            }
        }
        for (int i = 0; i < relics.Count; i++)
        {
            s.Add(Verb.ChooseOption, seat, GameRef.OfTreasureRelic(relics[i], i));
        }
        if (finished)
        {
            s.Add(Verb.Proceed, seat);
        }
        else if (!multi)
        {
            s.Add(Verb.Skip, seat);
        }
        s.AddOutOfCombatPotions(seat, pendingDiscard);
        SeatProgress.Apply(s, run, progress);
        s.Seal();
        return s;
    }

    // =====================================================================================================
    //  BUNDLE (host: SpireHost.Driver.Events/Frames.cs BundleFrame.Build)
    // =====================================================================================================

    /// <summary>The choose-a-bundle screen: one ChooseOption per bundle, SKIP when <paramref name="canSkip"/>; no potion actions (nested screen).</summary>
    public static BotScreen ForBundle(RunState run, int seat, IReadOnlyList<IReadOnlyList<CardModel>> bundles, bool canSkip, EpisodeCounters counters, SeatProgress? progress = null)
    {
        var s = new BotScreen { Kind = DecisionKind.Bundle, ActingSeat = seat, Run = run, Counters = counters };
        s.Context = new BundleContext { Player = run.Players[seat], Bundles = bundles, CanSkip = canSkip };
        for (int i = 0; i < bundles.Count; i++)
        {
            s.Add(Verb.ChooseOption, seat, GameRef.OfBundle(bundles[i], i));
        }
        if (canSkip)
        {
            s.Add(Verb.Skip, seat);
        }
        s.CaptureParents(seat);
        SeatProgress.Apply(s, run, progress);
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
