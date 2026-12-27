using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.BotNet.Obs;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One choice on a map, rest, reward or treasure screen: its action identity (<see cref="RoomActionIds"/>), the words for the tip and the control to tint.</summary>
internal sealed record RoomOpt(string Kind, string Id, int Slot, string Name, Func<CanvasItem?> Node);

/// <summary>The bot's pick on a room screen once it is the shown call (or ours, on the map): the target option, or the skip / proceed button.</summary>
internal sealed record RoomShown(ShownCall? Call, RoomOpt? Target, int Floor, string HelpKind);

/// <summary>
/// Shared by the map, rest, reward and treasure screens: opens the wait for the bot's answer (<see cref="BotNetLive.OnRoomScreen"/>), turns it into the shown
/// call once it is in time and the screen is still there, writes the help entry (made at screen open, asked or not), and offers the pick to the top bar's
/// question mark: a click tints the option's control the game's green, as the event options are, and puts its name in the tip. Ours is the fallback only where
/// we have a call (the map).
/// </summary>
internal static class RoomAdvice
{
    private static bool SwitchedOff => CardAdvicePatch.SwitchedOff;

    /// <summary>The options of the latest open of each kind, in the bot's order (what a choice's slot is looked up in).</summary>
    internal static readonly Dictionary<string, List<RoomOpt>> LastOptions = [];

    /// <summary>Everything a screen's open needs: the choices (skip and proceed buttons are the <paramref name="skip"/> option, not a choice).</summary>
    internal static (List<RoomOpt> Options, RoomOpt? Skip) Options(BotScreen bs, Func<string, string, int, (string Name, Func<CanvasItem?> Node)?> describe)
    {
        List<RoomOpt> options = [];
        RoomOpt? skip = null;
        for (int i = 0; i < bs.Actions.Count; i++)
        {
            (string kind, string id, int slot) = RoomActionIds.Decode(bs, i);
            if (kind == "potion") continue;
            if (describe(kind, id, slot) is not { } d) continue;
            RoomOpt opt = new(kind, id, slot, d.Name, d.Node);
            if (kind is "skip" or "confirm") skip = opt;
            else options.Add(opt);
        }
        return (options, skip);
    }

    /// <summary>
    /// Waits for the slot, then makes the help entry and hands <paramref name="show"/> the shown pick (only while the screen is live and a call was shown).
    /// </summary>
    internal static void Resolve(string helpKind, BotPickSlot? slot, List<RoomOpt> options, RoomOpt? skip, string? oursId, Func<bool> screenLive,
        Action<RoomShown> show, Func<RoomOpt?, bool>? worthShowing = null)
    {
        if (slot == null) return;
        if (SwitchedOff)
        {
            BotPicks.Settle(slot, false);
            return;
        }
        slot.WhenResolved(s =>
        {
            try
            {
                if (s.State == BotPickState.Closed) Finish(helpKind, s, options, skip, oursId, show, offer: false, worthShowing);
                else if (BotPicks.IsLive(s) && screenLive()) Finish(helpKind, s, options, skip, oursId, show, offer: true, worthShowing);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms ({helpKind}): couldn't offer the pick: {e}");
            }
        });
    }

    private static void Finish(string helpKind, BotPickSlot slot, List<RoomOpt> options, RoomOpt? skip, string? oursId,
        Action<RoomShown> show, bool offer, Func<RoomOpt?, bool>? worthShowing)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state)
        {
            BotPicks.Settle(slot, false);
            return;
        }
        List<string> ids = options.Select(o => o.Id).ToList();
        int oursIndex = oursId == null ? -1 : ids.IndexOf(oursId);
        int bot = -2; // -2: the bot's pick is not shown; -1: its pick is the skip / proceed button
        RoomOpt? target = null;
        if (slot is { State: BotPickState.Bot, Pick: { } p })
        {
            int i = options.FindIndex(o => o.Kind == p.Kind && o.Id == p.Id && o.Slot == p.Slot);
            if (i >= 0) { bot = i; target = options[i]; }
            else if (p.Kind is "skip" or "confirm" && skip != null && skip.Kind == p.Kind) { bot = -1; target = skip; }
            else BotPicks.Demote(slot, "failed");
        }
        RoomOpt? shownOpt = bot > -2 ? target : oursIndex >= 0 ? options[oursIndex] : null;
        // A screen that only offers a trade-off (see PickMarks.RewardWorthSuggesting) gets no box and no highlight; the pick is still logged.
        bool worth = worthShowing == null || !offer || worthShowing(shownOpt);
        // One rule for every screen: no real choice (one option or none, e.g. only Proceed after a rest) writes no suggestion line and no help entry;
        // a call that was not shown (no box) is logged as shown:false in suggest_log and carries no "call" in the help entry.
        bool noChoice = PickMarks.SoleOption(options.Count);
        BotPicks.Settle(slot, oursIndex >= 0, oursIndex >= 0 ? oursId : null, shown: worth, record: !noChoice);
        if (noChoice) return;
        ShownCall? call = bot > -2 && worth ? new ShownCall("bot", bot, new BotShown(slot.Pick!.Kind, slot.Pick.Id, slot.Pick.Slot, slot.Net, slot.Ms))
            : oursIndex >= 0 && worth ? new ShownCall("ours", oursIndex) : null;
        RunCheckpoint.EnsureLoaded();
        int floor = state.TotalFloor;
        if (HelpLog.Room(helpKind, floor, ids, call, oursIndex >= 0 ? oursIndex : null, asked: false)) RunCheckpoint.Save();
        if (!offer || call == null || !worth || PickMarks.SoleOption(options.Count)) return;
        RoomOpt? shown = shownOpt;
        // The offer's click counts on the entry (a screen may replace this noter before it shows).
        // The map and its offer outlive the floor: a later floor's click must not write these options under it.
        SetAsk(slot, AdviceClick.OnFloor(floor, () => state.TotalFloor, () =>
        {
            RunCheckpoint.EnsureLoaded();
            if (HelpLog.Room(helpKind, floor, ids, call, oursIndex >= 0 ? oursIndex : null, asked: true)) RunCheckpoint.Save();
        }));
        show(new RoomShown(call, shown, state.TotalFloor, helpKind));
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<BotPickSlot, Action> Asks = new();

    internal static void SetAsk(BotPickSlot slot, Action ask) => Asks.AddOrUpdate(slot, ask);

    /// <summary>The click-time noter of a slot's help entry (adds one click); run by the question mark's click only (<see cref="AdviceClick"/>).</summary>
    internal static void Ask(BotPickSlot slot)
    {
        if (Asks.TryGetValue(slot, out Action? ask)) ask();
    }

    /// <summary>Offers a tint pick to the question mark on the screen node: a click tints the target's control green and gives its name; a second click puts it away.</summary>
    internal static void OfferTint(Node owner, string title, BotPickSlot slot, RoomShown shown, Func<bool> screenLive)
    {
        if (shown.Target == null) return;
        string? words = null;
        List<(CanvasItem Node, Color Was)> painted = [];
        void Away()
        {
            foreach ((CanvasItem node, Color was) in painted)
                if (GodotObject.IsInstanceValid(node)) node.Modulate = was;
            painted.Clear();
        }
        AdviceButton.Offer(owner, title,
            () => !SwitchedOff && GodotObject.IsInstanceValid(owner) && BotPicks.IsLive(slot) && screenLive(),
            () =>
            {
                if (words != null)
                {
                    words = null;
                    Away();
                    return null;
                }
                words = SuggestionWords.BotPick(shown.Target.Name);
                if (shown.Target.Node() is { } node && GodotObject.IsInstanceValid(node))
                {
                    painted.Add((node, node.Modulate));
                    node.Modulate = new Color(StsColors.green, node.Modulate.A);
                }
                return words;
            },
            () =>
            {
                words = null;
                Away();
            },
            asked: () => Ask(slot));
    }

    /// <summary>The player chose (or left) on a room screen: the bot's wait ends, the engine's loop-ban memory gets the row, and the help entry gets "taken".</summary>
    internal static void Taken(string helpKind, string botKind, object? screen, string actionKind, string id, int ordinal)
    {
        if (screen == null) return;
        BotNetLive.OnRoomChosen(botKind, screen, actionKind, id, ordinal);
        if (RunManager.Instance.DebugOnlyGetState() is not { } state) return;
        RunCheckpoint.EnsureLoaded();
        if (HelpLog.RoomTaken(helpKind, state.TotalFloor, id)) RunCheckpoint.Save();
    }

    internal static string SkipName(RoomOpt? skip) =>
        skip?.Kind == "skip" ? NProceedButton.SkipLoc.GetFormattedText() : NProceedButton.ProceedLoc.GetFormattedText();
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>
/// The map: when the screen opens for a choice (travel enabled), the bot's node is the shown call and gets the green path mark in place of our moderate route's;
/// ours is the fallback. Help kind "map_pick", nodes "col_row".
/// </summary>
[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetTravelEnabled))]
public static class BotMapPatch
{
    private static (NMapScreen Screen, int Act, int Visited)? _last;

    [HarmonyPostfix]
    public static void Postfix(NMapScreen __instance, bool enabled)
    {
        // Travel is switched on when a shop, rest site or treasure room is entered, with the map hidden and the deck, gold and HP still to change:
        // an answer then is stale (and was never shown), so the ask waits for the map to open (OpenPatch) or to be visible.
        if (!enabled || !__instance.IsTravelEnabled || !__instance.IsVisibleInTree()) return;
        Begin(__instance, opened: false);
    }

    /// <summary>
    /// The map screen is opened (from a room's proceed or the top bar) with travel on. The game enables travel when a shop, rest site or treasure room
    /// is entered, with the map still hidden, and shop purchases switch it off and on again; an answer that came while the map was hidden is never shown,
    /// and nothing asked again once it was opened. So an open with travel on asks afresh whenever the screen's last ask was not shown and recorded.
    /// </summary>
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.Open))]
    public static class OpenPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NMapScreen __instance)
        {
            if (!__instance.IsTravelEnabled) return;
            Begin(__instance, opened: true);
        }
    }

    private static void Begin(NMapScreen __instance, bool opened)
    {
        try
        {
            if (RunManager.Instance.DebugOnlyGetState() is not { } state) return;
            (NMapScreen, int, int) key = (__instance, state.CurrentActIndex, state.VisitedMapCoords.Count);
            if (opened)
            {
                BotPickSlot? had = BotPicks.For(__instance);
                if (!BotPicks.AskAgainOnOpen(had)) return;
                // The earlier ask ended unshown (answered while the map was hidden): it is counted as nothing shown before the new one opens.
                if (had is { Final: true, Settled: false }) BotPicks.Settle(had, false);
            }
            else if (_last is { } l && l == key) return;
            _last = key;
            if (BotNetService.Current == null) return;
            BotScreen? built = null;
            NMapScreen screen = __instance;
            BotPickSlot? slot = BotNetLive.OnRoomScreen("map", screen, (run, me, seat, c) => built = BotScreen.ForMap(run, seat, c),
                () => GodotObject.IsInstanceValid(screen) && screen.IsTravelEnabled);
            if (built == null || slot == null) return;
            (List<RoomOpt> options, RoomOpt? _) = RoomAdvice.Options(built, (kind, id, s) => kind == "map_node" ? (id, () => null) : null);
            RoomAdvice.LastOptions["map"] = options;
            string? ours = MapAdvicePatch.OursNode(screen);
            RoomAdvice.Resolve("map_pick", slot, options, null, ours, () => screen.IsTravelEnabled && screen.IsVisibleInTree(), shown =>
            {
                // The bot's node (or ours when the bot's was not shown) is drawn as the green path mark; our moderate route's mark gives way to the bot's node.
                string? node = shown.Call?.Src == "bot" ? shown.Target?.Id : null;
                // A click on the map's offer counts on the new entry (this slot's) and writes the old "map" entry (MapAdvicePatch); opening the screen counts nothing.
                MapAdvicePatch.Offer(screen, node, () => RoomAdvice.Ask(slot));
            });
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Rooms (map): couldn't open the bot's pick: {e}");
        }
    }

    /// <summary>The player travels to a node.</summary>
    [HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.TravelToMapCoord))]
    public static class TravelPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NMapScreen __instance, MapCoord coord)
        {
            try
            {
                if (_last is not { } l || !ReferenceEquals(l.Screen, __instance)) return;
                string id = $"{coord.col}_{coord.row}";
                int slot = RoomAdvice.LastOptions.TryGetValue("map", out List<RoomOpt>? opts) ? opts.FindIndex(o => o.Id == id) : -1;
                if (slot < 0) return;
                RoomAdvice.Taken("map_pick", "map", __instance, "map_node", id, opts![slot].Slot);
                _last = null;
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (map): couldn't note the node taken: {e}");
            }
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>The rest site: each time the room lists its options (when it opens, and after each choice), the bot's pick is the shown call; a click on the question mark tints that option's button.</summary>
[HarmonyPatch(typeof(NRestSiteRoom), "UpdateRestSiteOptions")]
public static class BotRestPatch
{
    private static NRestSiteRoom? _room;
    private static int _successes;

    [HarmonyPostfix]
    public static void Postfix(NRestSiteRoom __instance)
    {
        try
        {
            if (BotNetService.Current == null) return;
            if (!ReferenceEquals(_room, __instance))
            {
                _room = __instance;
                _successes = 0;
            }
            NRestSiteRoom room = __instance;
            IReadOnlyList<RestSiteOption> rest = room.Options;
            int successes = _successes;
            BotScreen? built = null;
            BotPickSlot? slot = BotNetLive.OnRoomScreen("rest", room, (run, me, seat, c) => built = BotScreen.ForRest(run, seat, rest, successes, c),
                () => GodotObject.IsInstanceValid(room));
            if (built == null || slot == null) return;
            (List<RoomOpt> options, RoomOpt? skip) = RoomAdvice.Options(built, (kind, id, s) => kind switch
            {
                "rest_option" => (rest[s].Title.GetFormattedText(), () => room.GetButtonForOption(rest[s])),
                "confirm" => (NProceedButton.ProceedLoc.GetFormattedText(), () => room.ProceedButton),
                _ => null,
            });
            RoomAdvice.LastOptions["rest"] = options;
            RoomAdvice.Resolve("rest", slot, options, skip, null, () => GodotObject.IsInstanceValid(room) && room.IsVisibleInTree(),
                shown => RoomAdvice.OfferTint(room, "Rest suggestions", slot, shown, () => room.IsVisibleInTree()));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Rooms (rest): couldn't open the bot's pick: {e}");
        }
    }

    /// <summary>An option ran: the next listing has a Proceed.</summary>
    [HarmonyPatch(typeof(NRestSiteRoom), nameof(NRestSiteRoom.AfterSelectingOption))]
    public static class AfterPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NRestSiteRoom __instance)
        {
            if (ReferenceEquals(_room, __instance)) _successes++;
        }
    }

    /// <summary>The player picks a rest option.</summary>
    [HarmonyPatch(typeof(NRestSiteButton), "SelectOption")]
    public static class OptionPatch
    {
        [HarmonyPrefix]
        public static void Prefix(RestSiteOption option)
        {
            try
            {
                if (_room == null || !GodotObject.IsInstanceValid(_room)) return;
                int i = _room.Options.ToList().FindIndex(o => ReferenceEquals(o, option));
                if (i >= 0) RoomAdvice.Taken("rest", "rest", _room, "rest_option", RoomActionIds.Safe(option.OptionId), i);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (rest): couldn't note the option taken: {e}");
            }
        }
    }

    /// <summary>The player leaves the rest site.</summary>
    [HarmonyPatch(typeof(NRestSiteRoom), "OnProceedButtonReleased")]
    public static class ProceedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NRestSiteRoom __instance)
        {
            try
            {
                if (ReferenceEquals(_room, __instance)) RoomAdvice.Taken("rest", "rest", __instance, "confirm", "PROCEED", 0);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (rest): couldn't note the proceed: {e}");
            }
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>The rewards screen: a frame when it opens (once the gold is taken), after each reward collected and after a reward is skipped (a card reward left: the screen is back).</summary>
[HarmonyPatch(typeof(NRewardsScreen), "_Ready")]
public static class BotRewardPatch
{
    private static NRewardsScreen? _screen;
    private static RewardsSet? _set;

    [HarmonyPostfix]
    public static void Postfix(NRewardsScreen __instance) => Open(__instance);

    internal static void Open(NRewardsScreen screen)
    {
        try
        {
            if (BotNetService.Current == null) return;
            Traverse t = Traverse.Create(screen);
            RewardsSet? set = t.Field("_rewardsSet").GetValue<RewardsSet>();
            if (set == null) return;
            bool terminal = t.Field("_isTerminal").GetValue<bool>();
            _screen = screen;
            _set = set;
            // The bot never saw a rewards screen with the gold untaken: wait for the frame after it is.
            if (set.Rewards.Any(r => r is GoldReward && !r.SuccessfullySelected) || set.Rewards.All(r => r.SuccessfullySelected)) return;
            BotScreen? built = null;
            BotPickSlot? slot = BotNetLive.OnRoomScreen("reward", screen, (run, me, seat, c) => built = BotScreen.ForReward(run, seat, set, terminal, c),
                () => GodotObject.IsInstanceValid(screen));
            if (built == null || slot == null) return;
            (List<RoomOpt> options, RoomOpt? skip) = RoomAdvice.Options(built, (kind, id, s) => kind switch
            {
                "reward" => (set.Rewards[s].Description.GetFormattedText(), () => Button(screen, set.Rewards[s])),
                "skip" => (NProceedButton.SkipLoc.GetFormattedText(), () => Traverse.Create(screen).Field("_proceedButton").GetValue<NProceedButton>()),
                "confirm" => (NProceedButton.ProceedLoc.GetFormattedText(), () => Traverse.Create(screen).Field("_proceedButton").GetValue<NProceedButton>()),
                _ => null,
            });
            RoomAdvice.LastOptions["reward"] = options;
            RoomAdvice.Resolve("reward", slot, options, skip, null, () => GodotObject.IsInstanceValid(screen) && screen.IsVisibleInTree(),
                shown => RoomAdvice.OfferTint(screen, "Reward suggestions", slot, shown, () => screen.IsVisibleInTree()),
                // Taking every reward is no choice: only a left reward, or a potion that needs one discarded, is worth a box.
                t => t != null && PickMarks.RewardWorthSuggesting(t.Kind, t.Id,
                    t.Kind == "reward" && set.Rewards[t.Slot] is PotionReward && !set.Player.HasOpenPotionSlots));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Rooms (reward): couldn't open the bot's pick: {e}");
        }
    }

    private static CanvasItem? Button(NRewardsScreen screen, Reward reward) =>
        Traverse.Create(screen).Field("_rewardButtons").GetValue<List<Control>>()?.OfType<NRewardButton>().FirstOrDefault(b => ReferenceEquals(b.Reward, reward));

    [HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen.RewardCollectedFrom))]
    public static class CollectedPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NRewardsScreen __instance)
        {
            if (ReferenceEquals(_screen, __instance) && GodotObject.IsInstanceValid(__instance)) Open(__instance);
        }
    }

    [HarmonyPatch(typeof(NRewardsScreen), nameof(NRewardsScreen.RewardSkippedFrom))]
    public static class SkippedPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NRewardsScreen __instance)
        {
            if (ReferenceEquals(_screen, __instance) && GodotObject.IsInstanceValid(__instance)) Open(__instance);
        }
    }

    /// <summary>The player clicks a reward (before it is claimed).</summary>
    [HarmonyPatch(typeof(NRewardButton), "GetReward")]
    public static class ClaimPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NRewardButton __instance)
        {
            try
            {
                if (_screen == null || _set == null || __instance.Reward is not { } reward) return;
                int i = _set.Rewards.IndexOf(reward);
                if (i >= 0) RoomAdvice.Taken("reward", "reward", _screen, "reward", RoomActionIds.Safe(RoomActionIds.RewardId(reward)), i);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (reward): couldn't note the reward taken: {e}");
            }
        }
    }

    /// <summary>The player presses Skip / Proceed on the rewards screen.</summary>
    [HarmonyPatch(typeof(NRewardsScreen), "OnProceedButtonPressed")]
    public static class ProceedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NRewardsScreen __instance)
        {
            try
            {
                if (!ReferenceEquals(_screen, __instance)) return;
                bool skip = Traverse.Create(__instance).Field("_proceedButton").GetValue<NProceedButton>()?.IsSkip ?? true;
                if (skip) RoomAdvice.Taken("reward", "reward", __instance, "skip", "SKIP", 0);
                else RoomAdvice.Taken("reward", "reward", __instance, "confirm", "PROCEED", 0);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (reward): couldn't note the skip: {e}");
            }
        }
    }
}

// ---------------------------------------------------------------------------------------------------------------------------------------------------------

/// <summary>The treasure room's relic page (and its finished page, which only feeds the bot's loop-ban memory).</summary>
[HarmonyPatch(typeof(NTreasureRoomRelicCollection), nameof(NTreasureRoomRelicCollection.InitializeRelics))]
public static class BotTreasurePatch
{
    private static NTreasureRoomRelicCollection? _collection;

    [HarmonyPostfix]
    public static void Postfix(NTreasureRoomRelicCollection __instance)
    {
        try
        {
            if (BotNetService.Current == null) return;
            IReadOnlyList<RelicModel>? relics = RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics;
            if (relics == null || relics.Count == 0) return;
            NTreasureRoomRelicCollection screen = __instance;
            _collection = screen;
            BotScreen? built = null;
            BotPickSlot? slot = BotNetLive.OnRoomScreen("treasure", screen, (run, me, seat, c) => built = BotScreen.ForTreasure(run, seat, relics, c),
                () => GodotObject.IsInstanceValid(screen));
            if (built == null || slot == null) return;
            (List<RoomOpt> options, RoomOpt? skip) = RoomAdvice.Options(built, (kind, id, s) => kind switch
            {
                "treasure" => (relics[s].Title.GetFormattedText(), () => screen.HoldersInUse.FirstOrDefault(h => h.Index == s)),
                "skip" => (NProceedButton.SkipLoc.GetFormattedText(), () => Proceed()),
                _ => null,
            });
            RoomAdvice.LastOptions["treasure"] = options;
            RoomAdvice.Resolve("treasure", slot, options, skip, null, () => GodotObject.IsInstanceValid(screen) && screen.IsVisibleInTree(),
                shown => RoomAdvice.OfferTint(screen, "Treasure suggestions", slot, shown, () => screen.IsVisibleInTree()));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Rooms (treasure): couldn't open the bot's pick: {e}");
        }
    }

    private static CanvasItem? Proceed() => Traverse.Create(NRun.Instance?.TreasureRoom).Field("_proceedButton").GetValue<NProceedButton>();

    /// <summary>The page after the relic is awarded (only Proceed is left): a frame for the engine's memory, never shown.</summary>
    [HarmonyPatch(typeof(NTreasureRoomRelicCollection), "OnRelicsAwarded")]
    public static class FinishedPatch
    {
        [HarmonyPostfix]
        public static void Postfix(NTreasureRoomRelicCollection __instance, bool isFinished)
        {
            try
            {
                if (!isFinished || BotNetService.Current == null || !ReferenceEquals(_collection, __instance)) return;
                IReadOnlyList<RelicModel>? relics = RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics;
                BotNetLive.OnRoomScreen("treasure", __instance, (run, me, seat, c) => BotScreen.ForTreasure(run, seat, relics ?? [], c, null, finished: true),
                    () => false, cover: false);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (treasure): couldn't note the finished page: {e}");
            }
        }
    }

    /// <summary>The player picks a relic, or skips (a null index).</summary>
    [HarmonyPatch(typeof(MegaCrit.Sts2.Core.Multiplayer.Game.TreasureRoomRelicSynchronizer), nameof(MegaCrit.Sts2.Core.Multiplayer.Game.TreasureRoomRelicSynchronizer.PickRelicLocally))]
    public static class PickPatch
    {
        [HarmonyPrefix]
        public static void Prefix(int? index)
        {
            try
            {
                if (_collection == null) return;
                IReadOnlyList<RelicModel>? relics = RunManager.Instance.TreasureRoomRelicSynchronizer.CurrentRelics;
                if (index is { } i && relics != null && i >= 0 && i < relics.Count)
                    RoomAdvice.Taken("treasure", "treasure", _collection, "treasure", RoomActionIds.Safe(relics[i].Id.Entry), i);
                else if (index == null)
                    RoomAdvice.Taken("treasure", "treasure", _collection, "skip", "SKIP", 0);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (treasure): couldn't note the relic taken: {e}");
            }
        }
    }

    /// <summary>The player presses Proceed after the relic page (the skip press is the pick patch's).</summary>
    [HarmonyPatch(typeof(NTreasureRoom), "OnProceedButtonReleased")]
    public static class ProceedPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NTreasureRoom __instance)
        {
            try
            {
                if (_collection == null) return;
                if (Traverse.Create(__instance).Field("_proceedButton").GetValue<NProceedButton>() is { IsSkip: false })
                    RoomAdvice.Taken("treasure", "treasure", _collection, "confirm", "PROCEED", 0);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Rooms (treasure): couldn't note the proceed: {e}");
            }
        }
    }
}
