using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using Steamworks;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Local recovery data for a run that can span multiple game sessions (the files are described on
/// <see cref="CheckpointFile"/>). Saving only takes what changed on the game's thread; the writing happens on
/// a background task, one write at a time and in order.
/// </summary>
internal static class RunCheckpoint
{
    private static readonly System.Reflection.FieldInfo? StartTime =
        AccessTools.Field(typeof(RunManager), "_startTime");

    internal static string Root => Path.Combine(ModFiles.UserRoot, "map-checkpoints");
    private static string? _path;
    private static string? _lastFight;
    private static Task _writes = Task.CompletedTask;
    private static int _writeFailed;
    /// <summary>The small file as last handed to a write, so a save that changes nothing writes nothing.</summary>
    private static string? _lastMeta;

    internal static void EnsureLoaded(long? runStart = null)
    {
        long start = runStart ?? (StartTime?.GetValue(RunManager.Instance) is long value ? value : 0);
        if (start <= 0 || MainFile.Uploaders.Count == 0) return;
        string path = Path.Combine(Root,
            SteamUser.GetSteamID().m_SteamID.ToString(), $"profile{SaveManager.Instance.CurrentProfileId}", $"{start}.json");
        if (path == _path) return;

        MapLog.Reset();
        HelpLog.Reset();
        ChestLog.Reset();
        ShopLog.Reset();
        EventLog.Reset();
        _path = path;
        _lastFight = null;
        _lastMeta = null;
        if (!ModFiles.Exists(path)) return;

        try
        {
            _writes.Wait();     // a save from before the quit may still be on its way to the files
            CheckpointFile.Saved saved = CheckpointFile.Read(path);
            MapLog.Restore(saved.Maps);
            HelpLog.Restore(saved.Help);
            ChestLog.Restore(saved.Chests);
            ShopLog.Restore(saved.Shops);
            EventLog.Restore(saved.Telemetry, saved.LogInOwnFile, saved.LogHealth);
            _lastFight = saved.LastFight;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Could not load run checkpoint: {e}");
        }
    }

    /// <param name="retry">The same fight (act, floor, map point, room, encounter) as the last one the checkpoint saw
    /// start: the player quit mid-fight and continued, so the game replays it from the start.</param>
    internal static string? FightStarted(IRunState state, string encounter, out bool retry)
    {
        retry = false;
        try
        {
            EnsureLoaded();
            var coord = state.CurrentMapCoord;
            string key = $"{state.CurrentActIndex}:{state.TotalFloor}:{coord?.row}:{coord?.col}:{state.CurrentRoomCount}:{encounter}";
            // The same fight starting again is a retry after a quit: the caller keeps the earlier attempt, marked.
            retry = _lastFight == key;
            _lastFight = key;
            if (state is RunState live && coord != null) MapLog.Visit(live);
            return key;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Could not prepare combat checkpoint: {e}");
            return null;
        }
    }

    internal static void Save(JsonArray? mods = null)
    {
        if (_path == null) return;
        try
        {
            SteamBuild.Capture();
            // A write that failed may have left the log short, so the next one replaces it.
            (string lines, bool whole) = EventLog.TakeUnsaved(Interlocked.Exchange(ref _writeFailed, 0) == 1);
            JsonObject small = new()
            {
                ["maps"] = MapLog.Take(),
                ["help"] = HelpLog.Snapshot(),
                ["chests"] = ChestLog.Snapshot(),
                ["shops"] = ShopLog.Snapshot(),
                ["lastFight"] = _lastFight,
                ["truncated"] = EventLog.Truncated,
                ["mods"] = mods?.DeepClone(),
                // The build of the session that last saved the run, so a restart that sends it still reports the right one.
                ["steamBuild"] = Uploader.SessionSteamBuild?.ToJson()
            };
            if (RunHealth.Take(EventLog.Count) is { } health) small["health"] = health;     // debug only
            small["logHealth"] = LogHealth.Take();      // always: a resumed run keeps what its earlier sessions lost
            string meta = small.ToJsonString();
            if (lines.Length == 0 && !whole && meta == _lastMeta) return;
            _lastMeta = meta;
            string path = _path;
            _writes = _writes.ContinueWith(_ =>
            {
                try
                {
                    CheckpointFile.Write(path, meta, lines, whole);
                }
                catch (Exception e)
                {
                    Interlocked.Exchange(ref _writeFailed, 1);
                    MainFile.Logger.Error($"Could not write run checkpoint: {e}");
                }
            }, TaskScheduler.Default);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Could not write run checkpoint: {e}");
        }
    }

    /// <summary>Back at the main menu, the run in memory may hold play the game threw away on the quit (a fight
    /// cut short, a room left half done). Forgetting it makes the next continue load the run as it was last
    /// saved, as the game does.</summary>
    internal static void Forget()
    {
        if (_path == null) return;
        MainFile.Logger.Info("Back at the menu; the run checkpoint loads again from disk on continue.");
        _path = null;
        _lastFight = null;
        _lastMeta = null;
    }

    /// <summary>Stops saving to the run's checkpoint. Returns its path (when it is that run's) and the writes
    /// still under way, which must finish before the files are deleted.</summary>
    internal static (string? Path, Task Written) Detach(long start)
    {
        string? path = _path;
        _path = null;
        _lastFight = null;
        _lastMeta = null;
        return (Path.GetFileNameWithoutExtension(path) == start.ToString() ? path : null, _writes);
    }
}
