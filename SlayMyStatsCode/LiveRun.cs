using System.Text.Json.Nodes;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The run being played, for the in-game stats: the snapshot it holds on to, and the game's run state in the shape
/// <see cref="Ruler"/> reads. With debug on, the reading so far is also logged after each won fight.
/// Nothing here may disturb the game.
/// </summary>
public static class LiveRun
{
    private static PackStore? _store;
    private static Func<DisplaySettings>? _settings;
    private static SettingsCache? _cache;
    private static bool _retryPending;
    private static StatsPack? _pack;
    private static CombatRecords? _finishedRecords;
    private static IReadOnlyDictionary<int, int>? _finishedRemoved;
    /// <summary>The hover tip's gated synergy table, for this run.</summary>
    private static readonly GateCache Gate = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<ModelId, string> IdTexts = new();

    /// <summary>The snapshot for this run. One downloaded mid-run waits for the next, unless there was none.</summary>
    public static StatsPack? Pack => _pack ??= _store?.Current;

    /// <summary>The newest snapshot, for screens that belong to no run.</summary>
    public static StatsPack? LatestPack => _store?.Current;

    /// <summary>What the player wants shown, as their config said at the last <see cref="RefreshSettings"/>; null
    /// before <see cref="Watch"/>. Reads nothing, so hover and per-frame code may ask.</summary>
    public static DisplaySettings? Settings => _cache?.Get();

    /// <summary>What to show changed: a setting ticked in the game, or a refresh that found another value.</summary>
    public static event Action? SettingsChanged;

    /// <summary>The run has ended and the game has written its last floor's HP and turns.</summary>
    public static event Action? RunEnded;

    internal static void NotifyRunEnded() => RunEnded?.Invoke();

    public static void ChangedSettings()
    {
        Reread(notify: false);
        SettingsChanged?.Invoke();
    }

    /// <summary>Read the config again: called where it can have changed, never from hover or per-frame code.</summary>
    private static void RefreshSettings() => Reread(notify: true);

    /// <summary>Once more a moment after coming back to the window: an editor may still be writing the file.</summary>
    private static void RefreshOnFocus()
    {
        Reread(notify: true);
        RetryShortly();
    }

    private static void Reread(bool notify, bool mayRetry = true)
    {
        try
        {
            DisplaySettings? before = Settings;
            _cache?.Refresh();
            DisplaySettings? after = Settings;
            // Everything off is what a broken or half-written file reads as: that alone shouldn't stick.
            if (mayRetry && before is { Any: true } && after is { Any: false }) RetryShortly();
            if (notify && before != after) SettingsChanged?.Invoke();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't refresh the settings: {e}");
        }
    }

    /// <summary>One more read in about a second. At most one is waiting, and it never asks for another.</summary>
    private static void RetryShortly()
    {
        if (_retryPending) return;
        try
        {
            if (Engine.GetMainLoop() is not SceneTree tree) return;
            tree.CreateTimer(1.0, ignoreTimeScale: true).Timeout += Retry;
            _retryPending = true;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't plan another read of the settings: {e}");
        }
    }

    private static void Retry()
    {
        _retryPending = false;
        Reread(notify: true, mayRetry: false);
    }

    /// <summary>What the run strength mark has to show now; null if it's switched off, there is no run or
    /// snapshot, or no fight to read yet.</summary>
    public static Strength? Strength()
    {
        if (Settings?.RunStrength != true || Pack?.Data.Ruler is not { } demand || Record() is not { } run)
            return null;
        RunState state = RunManager.Instance.DebugOnlyGetState()!;
        // Over: the room after the last boss (won), or every player dead (lost or abandoned).
        return SlayMyStatsCode.Strength.Of(run, demand, state.CurrentActIndex, LocalPlayer(),
            over: state.CurrentRoom?.IsVictoryRoom == true || state.IsGameOver);
    }

    /// <summary>The current act's total damage taken and what winners took on the same fights, the figures of the
    /// stats panel's "Act total" row (<see cref="SlayMyStatsCode.Strength.Of"/>), whether or not the panel is switched on;
    /// null outside a run, without the stats file, or with no fight to read in the current act.</summary>
    public static (double Took, double Winners)? ActDamage()
    {
        if (Pack?.Data.Ruler is not { } demand || Record() is not { } run ||
            RunManager.Instance.DebugOnlyGetState() is not { } state) return null;
        if (SlayMyStatsCode.Strength.Of(run, demand, state.CurrentActIndex, LocalPlayer()) is not { } strength ||
            strength.Current is not { } current || current.Act != state.CurrentActIndex) return null;
        return (current.Taken, current.WinTaken);
    }

    /// <summary>The current act against winners for the card tip (<see cref="ActReadingTip"/>), whether or not the top-bar
    /// panel is switched on. <c>Available</c> is false outside a run or without the stats file; <c>Read</c> is null when the
    /// current act has no fight to read yet (the previous act's reading is never lent).</summary>
    internal static (bool Available, ActRead? Read) ActNow()
    {
        if (Pack?.Data.Ruler is not { } demand || Record() is not { } run ||
            RunManager.Instance.DebugOnlyGetState() is not { } state) return (false, null);
        if (SlayMyStatsCode.Strength.Of(run, demand, state.CurrentActIndex, LocalPlayer()) is { } strength &&
            strength.Current?.Act == state.CurrentActIndex) return (true, ReadOf(strength.Current));
        // No fight in this act yet: no act reading, but the last fights still read against this act's cut.
        (string? speed, string? held) = RecentMarks(demand, Ruler.ActCut(demand.Cuts, state.CurrentActIndex));
        return (true, speed == null ? null : new ActRead(0, "", "", 0, 0, speed, held));
    }

    /// <summary>The act reading plus the last fights' verdicts, for both tips (the card tip's "?" and the top bar), so they
    /// cannot disagree; null outside a run or without the stats file.</summary>
    internal static ActRead? ReadOf(ActReading a)
    {
        if (Pack?.Data.Ruler is not { } demand) return null;
        Cut cut = Ruler.ActCut(demand.Cuts, a.Act);
        static double Gap(double value, double[] edges) => edges.Length > 0 && edges[0] > 0 ? value / edges[0] : value;
        (string? speed, string? held) = RecentMarks(demand, cut);
        return new ActRead(a.Fights, a.Speed, a.Held, Gap(a.Pace, cut.Pace), Gap(a.Guard, cut.Guard), speed, held);
    }

    private static (string? Speed, string? Held) RecentMarks(RulerData demand, Cut cut)
    {
        if (RecentDamage(ActReadingTip.RecentFights) is not { } recent) return (null, null);
        (string speed, string held) = Ruler.MarkRecent(recent, cut);
        return (speed, held);
    }

    /// <summary>Whether the Decimillipede elite (advice "AllEnemyUntilEncounter") has been fought, the fact behind
    /// <see cref="PickReasons.AllEnemyNeedClosed"/>; null outside a run.</summary>
    internal static bool? EncounterFought() =>
        Record() is { } run ? Ruler.Fought(Ruler.RunFights(run), PickReasons.AllEnemyUntilEncounter) : null;

    /// <summary>How far through the act the player is, as <see cref="LateBar.Stage"/> reads it: the act's rows in the history
    /// so far against the act's map rows. 0 (no rising bar) when the map or history can't be read.</summary>
    internal static int LateStage()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state) return 0;
        int act = state.CurrentActIndex + 1;
        if (act >= 3) return LateBar.Stage(act, 0, 0);
        try
        {
            ActMap map = state.Map;
            IEnumerable<MapPoint> all = map.GetAllMapPoints().Append(map.BossMapPoint).Append(map.StartingMapPoint);
            int rows = all.Select(p => p.coord.row).Distinct().Count();
            int at = state.MapPointHistory.Count > state.CurrentActIndex ? state.MapPointHistory[state.CurrentActIndex].Count - 1 : 0;
            return LateBar.Stage(act, at, rows);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't place the run in the act: {e}");
            return 0;
        }
    }

    /// <summary>Read on hover so a record from the current fight shows without waiting for combat to end.</summary>
    public static CombatRecords? RecordsSoFar(int fights)
    {
        if (_finishedRecords is { } finished) return finished;
        RunCheckpoint.EnsureLoaded();       // after a quit, the log comes back from the checkpoint
        return EventLog.RecordsFor(LocalPlayer(), fights);
    }

    /// <summary>What the local player has given the other players so far this run; null when playing solo, with an
    /// incomplete log, or if anything goes wrong (the tooltip must never break).</summary>
    public static TeamHelp? TeamHelpSoFar()
    {
        try
        {
            if (RunManager.Instance.DebugOnlyGetState() is not { Players.Count: > 1 }) return null;
            RunCheckpoint.EnsureLoaded();
            return EventLog.TeamHelpFor(LocalPlayer(), IsJunkCard);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Team help: couldn't read the log: {e}");
            return null;
        }
    }

    /// <summary>Status and Curse cards, which enemies put in a deck and which don't count as cards created for a teammate.</summary>
    private static bool IsJunkCard(string id) =>
        ModelDb.GetByIdOrNull<CardModel>(ModelId.Deserialize(id)) is { } card &&
        (card.Type.ToString() is "Status" or "Curse" || card.Rarity.ToString() is "Status" or "Curse");

    internal static RunChoices? ChoicesSoFar()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || state.Players.Count == 0)
            return null;

        ulong playerId = state.Players[LocalPlayer()].NetId;
        int elites = 0, rested = 0, smithed = 0, removed = 0, skippedRewardFloors = 0;
        foreach (var point in state.MapPointHistory.SelectMany(act => act))
        {
            elites += point.Rooms.Count(room => room.RoomType == RoomType.Elite && room.TurnsTaken > 0);
            if (point.PlayerStats.FirstOrDefault(stats => stats.PlayerId == playerId) is not { } player) continue;
            removed += player.CardsRemoved.Count;
            rested += player.RestSiteChoices.Count(choice => choice == "HEAL");
            smithed += player.RestSiteChoices.Count(choice => choice == "SMITH");

            // History stores the individual cards without grouping them into reward screens.
            // Match the website: a non-shop floor with a card offer and no pick.
            if (point.MapPointType != MapPointType.Shop &&
                player.CardChoices.Count > 0 && player.CardChoices.All(choice => !choice.wasPicked))
                skippedRewardFloors++;
        }
        return new RunChoices(elites, rested, smithed, removed, skippedRewardFloors);
    }

    /// <summary>Keep the logged HP removed for the end screen's rating after the upload takes the event log.</summary>
    internal static void KeepFinishedRemoved()
    {
        try
        {
            _finishedRemoved = Record()?.Removed;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't keep the finished fight log: {e}");
        }
    }

    /// <summary>Keep the records available on the victory screen after the upload takes the event log.</summary>
    internal static void KeepFinishedRecords()
    {
        try
        {
            if (Record() is { } run)
                _finishedRecords = EventLog.RecordsFor(LocalPlayer(), Ruler.RunFights(run).Count);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't save the finished combat records: {e}");
        }
    }

    /// <summary>The synergy table with the tags the local player's deck has not earned taken off (<see cref="SourceGate"/>, the same copy
    /// the card suggestions read), so a hover tip never pairs on a tag that waits on something the deck lacks; the table as it is
    /// when the run or the conditions are unavailable.</summary>
    private static JsonObject Earned(JsonObject data) =>
        CardAdvicePatch.Run() is { } run && JobGate.Effective(run with { Table = data, Source = null }).Table is { } table ? table : data;

    /// <summary>How a card or relic connects to the local player's deck and relics; null outside a run or with
    /// nothing to show.</summary>
    public static Synergy? Synergy(JsonObject data, AbstractModel model, IReadOnlySet<string>? leaveOut = null)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || Item(model) is not { } item) return null;
        var player = state.Players[LocalPlayer()];
        List<SynergyItem> owned = new(player.Deck.Cards.Count + player.Relics.Count);
        JsonObject table = Gated(state, player, data, owned, out _);
        return SlayMyStatsCode.Synergy.Of(table, player.Character.Id.Entry, item, owned, leaveOut);
    }

    /// <summary><see cref="Earned"/>'s table, kept by <see cref="Gate"/>; one pass over the deck and relics fills <paramref name="owned"/>
    /// and the cache's signature.</summary>
    /// <param name="keyed">Whether the cache was used. The table is made from what CardAdvicePatch.Run reads, GetMe's deck: without
    /// that player nothing is kept.</param>
    private static JsonObject Gated(RunState state, Player player, JsonObject data, List<SynergyItem> owned, out bool keyed)
    {
        keyed = LocalContext.GetMe(state) is { } me && ReferenceEquals(me, player);
        Gate.Begin();
        foreach (CardModel card in player.Deck.Cards)
        {
            if (Item(card) is { } held) owned.Add(held);
            if (keyed) Gate.Cards.Add(Signature(card));
        }
        foreach (RelicModel relic in player.Relics)
        {
            if (Item(relic) is { } held) owned.Add(held);
            if (keyed) Gate.Relics.Add(relic.Id);
        }
        return keyed
            ? Gate.Get(data, CardAdvicePatch.Solves, Advice.Current, player, player.Character.Id, Earned)
            : Earned(data);
    }

    /// <summary>For the local test mod, which calls it by reflection; nothing in this mod does. Whether the table a hover would read
    /// now equals one made afresh. False outside a run or when the cache isn't used. It goes the hover's way, so call it (or hover)
    /// once before the change being checked.</summary>
    internal static bool GateCacheMatchesFresh(JsonObject data)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state) return false;
        JsonObject kept = Gated(state, state.Players[LocalPlayer()], data, [], out bool keyed);
        return keyed && JsonNode.DeepEquals(kept, Earned(data));
    }

    /// <summary>Lets go of the kept table and the player it was made for: the run ended or the main menu is up.</summary>
    internal static void ForgetGate() => Gate.Clear();

    /// <summary>What the gate reads off a deck card (<see cref="GateCard"/>), the same values CardAdvicePatch's facts and <see cref="Item"/> read.</summary>
    private static GateCard Signature(CardModel card) => new(card.Id, (int)card.Rarity, (int)card.Type,
        card.Keywords.Contains(CardKeyword.Exhaust), card.DynamicVars.ContainsKey("Cards"), card.VisualCardPool.IsColorless, card.IsUpgraded,
        card is MadScience mad ? (int)mad.TinkerTimeType : 0, card is MadScience rolled ? (int)rolled.TinkerTimeRider : 0);

    private static string IdText(ModelId id) => IdTexts.GetOrAdd(id, static i => i.ToString());

    /// <summary>The card needs a resource nothing in the local player's deck and relics makes; false outside a run.</summary>
    public static bool Unfed(JsonObject data, AbstractModel model, Func<string, bool> boost,
        IReadOnlySet<string>? leaveOut = null)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || Item(model) is not { } item) return false;
        var player = state.Players[LocalPlayer()];
        List<SynergyItem> owned = player.Deck.Cards.Cast<AbstractModel>().Concat(player.Relics)
            .Select(Item).OfType<SynergyItem>().ToList();
        return SlayMyStatsCode.Synergy.Unfed(Earned(data), item, owned, boost, leaveOut);
    }

    /// <summary>How many of the local player's deck cards and relics make what the card depends on
    /// (<see cref="SlayMyStatsCode.Synergy.Feeders"/>); -1 outside a run or when it depends on nothing.</summary>
    public static int Feeders(JsonObject data, AbstractModel model, Func<string, bool> boost,
        IReadOnlySet<string>? leaveOut = null)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || Item(model) is not { } item) return -1;
        var player = state.Players[LocalPlayer()];
        List<SynergyItem> owned = player.Deck.Cards.Cast<AbstractModel>().Concat(player.Relics)
            .Select(Item).OfType<SynergyItem>().ToList();
        return SlayMyStatsCode.Synergy.Feeders(Earned(data), item, owned, boost, leaveOut);
    }

    /// <summary>How many distinct deck cards (relics not counted) make what the card depends on
    /// (<see cref="SlayMyStatsCode.Synergy.FeederCards"/>); -1 outside a run or when it depends on nothing.</summary>
    public static int FeederCards(JsonObject data, AbstractModel model, Func<string, bool> boost,
        IReadOnlySet<string>? leaveOut = null)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || Item(model) is not { } item) return -1;
        var player = state.Players[LocalPlayer()];
        List<SynergyItem> owned = player.Deck.Cards.Cast<AbstractModel>().Select(Item).OfType<SynergyItem>().ToList();
        return SlayMyStatsCode.Synergy.FeederCards(Earned(data), item, owned, boost, leaveOut);
    }

    /// <summary>How many of the local player's deck cards use what the card makes
    /// (<see cref="SlayMyStatsCode.Synergy.Users"/>); -1 outside a run or when the rule does not apply.</summary>
    public static int Users(JsonObject data, AbstractModel model, Func<string, bool> boost,
        IReadOnlySet<string>? leaveOut = null)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || Item(model) is not { } item) return -1;
        var player = state.Players[LocalPlayer()];
        List<SynergyItem> owned = player.Deck.Cards.Cast<AbstractModel>().Select(Item).OfType<SynergyItem>().ToList();
        return SlayMyStatsCode.Synergy.Users(Earned(data), item, owned, boost, leaveOut);
    }

    internal static SynergyItem? Item(AbstractModel model) => model switch
    {
        MadScience mad => new(IdText(mad.Id), mad.Title, Upgraded: mad.IsUpgraded,
            Roll: $"{(int)mad.TinkerTimeType}.{(int)mad.TinkerTimeRider}"),
        CardModel card => new(IdText(card.Id), card.Title, Upgraded: card.IsUpgraded),
        RelicModel relic => new(IdText(relic.Id), relic.Title.GetFormattedText(), Relic: true),
        _ => null,
    };

    /// <summary>In a party, the damage is the local player's; each point's rows are in the players' order.</summary>
    private static int LocalPlayer() => Math.Max(0, RunManager.Instance.DebugOnlyGetState()!.Players.ToList()
        .FindIndex(p => p.NetId == LocalContext.NetId));

    public static void Watch(PackStore store, Func<DisplaySettings> settings)
    {
        _store = store;
        _settings = settings;
        // Through the field on each call, so a replaced reader is the one used.
        _cache = new SettingsCache(() => _settings!());
        RefreshSettings();
        // Subscribed before any screen subscribes, so their handlers see the fresh value.
        RunManager.Instance.RoomEntered += RefreshSettings;
        RunManager.Instance.RoomEntered += ShopHooks.RoomEntered;
        // A hand edit of the file means leaving the game window.
        if (Engine.GetMainLoop() is SceneTree { Root: { } window }) window.FocusEntered += RefreshOnFocus;
        else MainFile.Logger.Error("Stats: no game window to watch; a hand edit of the config applies at the next room.");
        RunManager.Instance.RunStarted += _ =>
        {
            RefreshSettings();
            // A retry that fetched a newer snapshot is taken up here, before the run holds on to one.
            try
            {
                store.OnRunStart();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Stats: couldn't start the retry: {e.Message}");
            }
            AncientAdvicePatch.Clear();
            try
            {
                BotNet.BotNetLive.OnRunStart();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Bot picks: couldn't start the run's network: {e.Message}");
            }
            _pack = store.Current;
            SnapshotHealth.PinForRun();
            _finishedRecords = null;
            _finishedRemoved = null;
            Gate.Clear();
            if (MainFile.Uploaders.Count != 0) return;
            EventHooks.Reset();
            EventLog.Reset();
        };
        CombatManager.Instance.CombatWon += OnCombatWon;
    }

    /// <summary>What the local player took over the last fights against what winners took on them
    /// (<see cref="Ruler.Recent"/>); null outside a run, without the stats file, or with too few fights.</summary>
    public static RecentFights? RecentDamage(int last)
    {
        if (Pack?.Data.Ruler is not { } demand || Record() is not { } run) return null;
        int player = LocalPlayer();
        return Ruler.Recent(Ruler.RunFights(run, player, demand), demand,
            f => f.Coop && player < f.Each.Length ? f.Each[player] : f.Taken, last);
    }

    /// <summary>The run so far, as its run file would have it; null outside a run.</summary>
    public static RunRecord? Record()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state) return null;
        RunRecord record = new()
        {
            InProgress = !state.IsGameOver,
            WasAbandoned = state.IsGameOver && RunManager.Instance.IsAbandoned,
            GameMode = state.GameMode.ToString().ToLowerInvariant(),
            Ascension = state.AscensionLevel,
            Players = state.Players.Select(p => new RunPlayer
            {
                Id = p.NetId,
                Relics = p.Relics.Select(r => new RunRelic
                {
                    Id = r.Id.ToString(),
                    Floor = r.FloorAddedToDeck,
                }).ToList(),
            }).ToList(),
            Acts = state.MapPointHistory.Select(act => act.Select(point => new RunPoint
            {
                Type = point.MapPointType.ToString().ToLowerInvariant(),
                Stats = point.PlayerStats.Select(s => new PointStats
                {
                    PlayerId = s.PlayerId,
                    DamageTaken = s.DamageTaken,
                    HpHealed = s.HpHealed,
                    CurrentHp = s.CurrentHp,
                    GoldGained = s.GoldGained,
                    CardChoices = s.CardChoices.Select(_ => new CardOffer()).ToList(),
                    RelicChoices = s.RelicChoices
                        .Select(c => new RelicChoice { Choice = c.choice.ToString(), WasPicked = c.wasPicked })
                        .ToList(),
                }).ToList(),
                Rooms = point.Rooms.Select(room => new RunRoom
                {
                    ModelId = room.ModelId?.ToString(),
                    MonsterIds = room.MonsterIds.Select(m => m.ToString()).ToList(),
                    Turns = room.TurnsTaken,
                }).ToList(),
            }).ToList()).ToList(),
        };
        List<(string, int)> logged = Ruler.HoldsFurCoat(record) ? EventLog.RemovedByFight() : [];
        record.Removed = logged.Count > 0 ? Ruler.ByFloor(record, logged) : _finishedRemoved;
        return record;
    }

    private static void OnCombatWon(CombatRoom room)
    {
        if (!RunHealth.Enabled) return;
        try
        {
            if (Settings?.RunStrength != true || Pack?.Data.Ruler is not { } demand || Record() is not { } run)
                return;
            int who = LocalPlayer();
            List<Fight> fights = Ruler.RunFights(run, who, demand);
            List<ActReading> acts = Ruler.ActReadings(fights, demand,
                f => f.Coop && who < f.Each.Length ? f.Each[who] : f.Taken);
            string reading = acts.Count == 0
                ? "no act has enough fights yet"
                : string.Join("; ", acts.Select(a =>
                    $"act {a.Act + 1} {a.Verdict} (speed {a.Pace:0.00}, held {a.Guard:0.00}, {a.Fights} fights)"));
            if (Ruler.ReadRun(acts, demand.Cuts) is { } whole) reading += $"; run {whole.Verdict}";
            MainFile.Logger.Info($"Stats: after {fights.Count} fights, {reading}.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't read the run: {e}");
        }
    }
}
