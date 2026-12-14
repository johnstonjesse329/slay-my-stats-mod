using System;
using System.Collections;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// What the game itself knows about every seat of a co-op run, one question per host bookkeeping fact behind GLOBAL 52-59
/// (the host keeps these in RunContext.SeatScreen / SeatStatusBits). <see cref="GameSeatSignals"/> reads the game's synchronizers;
/// a test passes its own.
/// </summary>
public interface ISeatSignals
{
    /// <summary>The screen the seat shows its teammates (PeerInputSynchronizer.GetScreenType); null = the game has no state for it.</summary>
    NetScreenType? Screen(int seat);

    /// <summary>The seat voted on the current page of a shared event (EventSynchronizer.GetPlayerVote has a value).</summary>
    bool VotedSharedPage(int seat);

    /// <summary>The seat cast its vote for the current map location (MapSelectionSynchronizer.GetVote has a value of this map).</summary>
    bool VotedMap(int seat);

    /// <summary>The seat voted for a relic of the treasure chest (TreasureRoomRelicSynchronizer.GetPlayerVote.voteReceived).</summary>
    bool VotedTreasure(int seat);

    /// <summary>The seat made a successful rest-site choice (RestSiteSynchronizer.GetChosenOptionIndex has a value).</summary>
    bool RestChosen(int seat);

    /// <summary>The seat pressed the last boss's proceed: its act vote is cast (ActChangeSynchronizer._readyPlayers[slot]).</summary>
    bool ActReady(int seat);
}

/// <summary>The room facts <see cref="SeatProgress.Compute"/> needs besides the per-seat signals.</summary>
public readonly record struct SeatRoomFacts(bool CombatInProgress, DecisionKind Room);

/// <summary>
/// <see cref="ISeatSignals"/> over the game's live synchronizers, for every seat of the run (local and remote alike). A getter that
/// throws (a game patch moved something) answers false and is counted in <see cref="Faults"/> with its first message; nothing is guessed.
/// </summary>
public sealed class GameSeatSignals : ISeatSignals
{
    private readonly RunManager _rm;
    private readonly RunState _run;

    public static int Faults;
    public static string? FirstFault;

    public GameSeatSignals(RunManager rm, RunState run)
    {
        _rm = rm;
        _run = run;
    }

    private static T Try<T>(string what, Func<T> read, T fallback)
    {
        try
        {
            return read();
        }
        catch (Exception e)
        {
            Faults++;
            FirstFault ??= what + ": " + e.GetType().Name + ": " + e.Message;
            return fallback;
        }
    }

    private Player P(int seat) => _run.Players[seat];

    public NetScreenType? Screen(int seat)
    {
        return Try<NetScreenType?>("InputSynchronizer.GetScreenType", () => _rm.InputSynchronizer?.GetScreenType(P(seat).NetId), null);
    }

    public bool VotedSharedPage(int seat)
    {
        return Try("EventSynchronizer.GetPlayerVote", () => _rm.EventSynchronizer?.GetPlayerVote(P(seat)).HasValue == true, false);
    }

    public bool VotedMap(int seat)
    {
        return Try("MapSelectionSynchronizer.GetVote", () =>
        {
            MapSelectionSynchronizer? sync = _rm.MapSelectionSynchronizer;
            MapVote? v = sync?.GetVote(P(seat));
            return sync != null && v.HasValue && v.Value.mapGenerationCount == sync.MapGenerationCount;
        }, false);
    }

    public bool VotedTreasure(int seat)
    {
        return Try("TreasureRoomRelicSynchronizer.GetPlayerVote", () => _rm.TreasureRoomRelicSynchronizer?.GetPlayerVote(P(seat))?.voteReceived == true, false);
    }

    public bool RestChosen(int seat)
    {
        return Try("RestSiteSynchronizer.GetChosenOptionIndex", () => _rm.RestSiteSynchronizer?.GetChosenOptionIndex(P(seat).NetId).HasValue == true, false);
    }

    public bool ActReady(int seat)
    {
        return Try("ActChangeSynchronizer._readyPlayers", () => BotNetAccess.ActReady(_rm.ActChangeSynchronizer, _run.GetPlayerSlotIndex(P(seat))), false);
    }
}
