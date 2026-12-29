using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.TreasureRelicPicking;

using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Turns one award of a chest (the game's results) into a <see cref="ChestAward"/>. Game types but no Godot nodes, so the probe can
/// link it. Relic ids and shelf places come only from the results: by the time of the award the synchronizer's CurrentRelics has
/// already lost the awarded relics.
/// </summary>
public static class ChestEntry
{
    /// <summary>
    /// Takes one award into <see cref="ChestLog"/>. After a quit and continue the chest is awarded again, so what this award
    /// supersedes is dropped first, even when it has no results itself: Blitz's first award replays the whole chest and drops
    /// both rounds of the floor, any other award drops its own floor and round. Returns whether the log changed.
    /// The parameters are those of <see cref="Make"/>.
    /// </summary>
    public static bool Record(int floor, bool blitz, bool isFinished, IReadOnlyList<RelicPickingResult> results,
        IReadOnlyList<int?> votes, IReadOnlyList<Player> players)
    {
        bool changed = ChestLog.Drop(floor, blitz && isFinished ? 1 : 0);
        if (blitz && !isFinished) changed |= ChestLog.Drop(floor, 1);
        if (results.Count == 0) return changed;
        ChestLog.Add(Make(floor, blitz, isFinished, results, votes, players));
        return true;
    }

    /// <param name="votes">Per seat, the shelf place voted for in this award; null = skipped.</param>
    /// <param name="isFinished">The game's own flag: in Blitz false is the first award of the chest and true the second.</param>
    public static ChestAward Make(int floor, bool blitz, bool isFinished, IReadOnlyList<RelicPickingResult> results,
        IReadOnlyList<int?> votes, IReadOnlyList<Player> players)
    {
        // A place above the highest one with a result or a vote cannot be told apart from no place.
        int places = 1 + Math.Max(results.Max(r => r.relicIndex), votes.Max() ?? -1);
        string?[] relics = new string?[places];
        int[] got = new int[places];
        Array.Fill(got, -1);
        List<ChestRoll> rolls = [];
        foreach (RelicPickingResult result in results)
        {
            relics[result.relicIndex] = RoomActionIds.Safe(result.relic.Id.Entry);
            if (result.player != null) got[result.relicIndex] = Seat(players, result.player);
            if (result.fight is { } fight)
            {
                rolls.Add(new ChestRoll(result.relicIndex,
                    fight.playersInvolved.Select(p => Seat(players, p)).ToArray(),
                    fight.rounds.Select(r => string.Concat(r.moves.Select(Letter))).ToArray()));
            }
        }
        return new ChestAward(floor, blitz && isFinished ? 1 : 0, blitz, relics, votes.Select(v => v ?? -1).ToArray(), got, rolls.ToArray());
    }

    private static int Seat(IReadOnlyList<Player> players, Player player)
    {
        for (int i = 0; i < players.Count; i++)
        {
            if (ReferenceEquals(players[i], player)) return i;
        }
        throw new InvalidOperationException("a player of the award is not in the run's player list");
    }

    private static string Letter(RelicPickingFightMove? move) => move switch
    {
        RelicPickingFightMove.Rock => "R",
        RelicPickingFightMove.Paper => "P",
        RelicPickingFightMove.Scissors => "S",
        null => "-",
        _ => throw new InvalidOperationException($"unknown move {move}"),
    };
}
