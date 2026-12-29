using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Runs;

using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Records each award of a multiplayer chest (<see cref="ChestLog"/>), with or without the bot, and sets the treasure help entry's
/// "taken" to the local player's final vote. A prefix, so the votes are read before the screen acts on the award.
/// </summary>
[HarmonyPatch(typeof(NTreasureRoomRelicCollection), "OnRelicsAwarded")]
public static class ChestLogPatch
{
    [HarmonyPrefix]
    public static void Prefix(List<RelicPickingResult> results, bool isFinished)
    {
        try
        {
            if (RunManager.Instance.DebugOnlyGetState() is not { } state || state.Players.Count <= 1) return;
            TreasureRoomRelicSynchronizer sync = RunManager.Instance.TreasureRoomRelicSynchronizer;
            IReadOnlyList<Player> players = state.Players;
            // An empty award still drops what it supersedes; it has no votes to read.
            int?[] votes = results.Count == 0 ? [] : players.Select(p => sync.GetPlayerVote(p).index).ToArray();
            bool blitz = state.GameMode == GameMode.Blitz;

            RunCheckpoint.EnsureLoaded();
            bool changed = ChestEntry.Record(state.TotalFloor, blitz, isFinished, results, votes, players);
            // The player may have changed their vote before the chest was settled; the help log keeps the last one.
            if (results.Count > 0 && !blitz && LocalContext.GetMe(state) is { } me)
            {
                int? mine = sync.GetPlayerVote(me).index;
                string? taken = mine is { } place
                    ? results.FirstOrDefault(r => r.relicIndex == place) is { } result ? RoomActionIds.Safe(result.relic.Id.Entry) : null
                    : "SKIP";
                if (taken != null) HelpLog.RoomFinal("treasure", state.TotalFloor, taken);
            }
            if (changed) RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Couldn't record the chest: {e}");
        }
    }
}
