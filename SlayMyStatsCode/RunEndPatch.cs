using System.Text.Json.Nodes;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The game writes a run's history file exactly once, when the run ends (win, death or abandon), through
/// RunHistorySaveManager.SaveHistory. Running after it means the .run file is already on disk, and the same
/// text is what gets queued for upload.
/// </summary>
[HarmonyPatch(typeof(RunHistorySaveManager), nameof(RunHistorySaveManager.SaveHistory))]
public static class RunEndPatch
{
    [HarmonyPostfix]
    public static void Postfix(RunHistory history)
    {
        // A failure here must never reach the game's save code.
        try
        {
            JsonObject? botHealth = BotNet.BotPicks.HealthJson();
            BotNetLive.OnRunEnd();
            LiveRun.ForgetGate();
            if (MainFile.Uploaders.Count == 0) return;

            // Only turning the run into text happens here, on the game's thread, while the run can't change.
            // Writing it to the queue and sending it are left to a background task.
            string json = JsonSerializationUtility.ToJson(history);
            RunCheckpoint.EnsureLoaded(history.StartTime);
            JsonArray mods = LoadedMods();
            SteamBuild.Capture();
            Uploader.SteamBuildInfo? steamBuild = Uploader.SessionSteamBuild;
            EventLog.Verify(runEnded: true);
            LiveRun.KeepFinishedRemoved();
            if (history.Win) LiveRun.KeepFinishedRecords();
            JsonObject? telemetry = EventLog.Take();
            JsonObject logHealth = LogHealth.Take();        // after Take: a recorder failure while serializing is in it
            JsonArray? maps = MapLog.Take();
            JsonArray? help = HelpLog.Take();
            JsonArray? chests = ChestLog.Take();
            JsonArray? shops = ShopLog.Take();
            RunCheckpoint.Save(mods);
            (string? checkpoint, Task written) = RunCheckpoint.Detach(history.StartTime);
            MainFile.Logger.Info($"Run ended: {history.StartTime}.run win={history.Win} abandoned={history.WasAbandoned}.");

            // The history file the game just wrote went to the profile being played; no need to search the disk for it.
            string? profile = ProfileOf();
            long start = history.StartTime;
            RunLinkPatch.RunEnded(start, profile);
            _ = Task.Run(() =>
            {
                try
                {
                    if (!MainFile.Uploaders.Any(u => u.Wants(profile)))
                        MainFile.Logger.Info($"Run {start} (profile {profile ?? "unknown"}) isn't on the config's profile list; not uploading it.");
                    foreach (Uploader uploader in MainFile.Uploaders.Where(u => u.Wants(profile)))
                    {
                        MainFile.Logger.Info($"Run {start}: queuing it for upload.");
                        uploader.Enqueue(json, mods, telemetry, maps, profile, help, steamBuild, botHealth, logHealth, chests, shops);
                        uploader.Kick();
                    }
                    if (checkpoint != null)
                    {
                        written.Wait();
                        CheckpointFile.Delete(checkpoint);
                    }
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Couldn't queue the run: {e}");
                }
            });
            MapLog.Reset();
            HelpLog.Reset();
            ChestLog.Reset();
            ShopLog.Reset();
            EventLog.Reset();       // the next run starts with an empty log
            EventHooks.Reset();     // and a hook failure is retried on the next one
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Run-end hook failed: {e}");
        }
    }

    /// <summary>The profile ("profile1") being played, standard or modded: the game saves a run's history under it.</summary>
    private static string? ProfileOf()
    {
        try
        {
            return $"profile{SaveManager.Instance.CurrentProfileId}";
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't tell which profile the run was played on: {e.Message}");
            return null;
        }
    }

    /// <summary>
    /// Every mod the game has loaded, this one included, as its manifest describes it. The site shows the run
    /// as modded and lists these; "affects_gameplay" is each mod's own word for whether it changes the game.
    /// </summary>
    private static JsonArray LoadedMods()
    {
        JsonArray mods = [];
        foreach (Mod mod in ModManager.GetLoadedMods())
        {
            ModManifest? manifest = mod.manifest;
            if (manifest?.id == null) continue;

            mods.Add(new JsonObject
            {
                ["id"] = manifest.id,
                ["name"] = manifest.name,
                ["version"] = manifest.version,
                ["affects_gameplay"] = manifest.affectsGameplay,
            });
        }

        return mods;
    }
}

/// <summary>Tells the top bar the run is over, once the game has written the last floor's HP and turns.</summary>
[HarmonyPatch(typeof(RunManager), nameof(RunManager.OnEnded))]
public static class RunOverPatch
{
    [HarmonyPostfix]
    public static void Postfix()
    {
        try
        {
            LiveRun.NotifyRunEnded();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't refresh the rating as the run ended: {e}");
        }
    }
}
