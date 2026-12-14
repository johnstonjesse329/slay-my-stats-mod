using MegaCrit.Sts2.Core.Entities.Multiplayer;
using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.Probe;

/// <summary>botnet-seats: SeatProgress.Compute (the live GLOBAL 52-59 rule) on stubbed synchronizer answers.</summary>
public static class SeatSignalsTest
{
    private sealed class Stub : ISeatSignals
    {
        public NetScreenType?[] Net = new NetScreenType?[4];
        public bool[] Event = new bool[4], Map = new bool[4], Treasure = new bool[4], Rest = new bool[4], Act = new bool[4];
        public NetScreenType? Screen(int seat) => Net[seat];
        public bool VotedSharedPage(int seat) => Event[seat];
        public bool VotedMap(int seat) => Map[seat];
        public bool VotedTreasure(int seat) => Treasure[seat];
        public bool RestChosen(int seat) => Rest[seat];
        public bool ActReady(int seat) => Act[seat];
    }

    private static int _bad;

    private static void Check(string what, SeatProgress p, int[] screens, int[] statuses)
    {
        bool ok = p.Screens.SequenceEqual(screens) && p.Statuses.SequenceEqual(statuses);
        if (!ok) { _bad++; Console.WriteLine($"FAIL {what}: screens [{string.Join(",", p.Screens)}] want [{string.Join(",", screens)}], statuses [{string.Join(",", p.Statuses)}] want [{string.Join(",", statuses)}]"); }
        else Console.WriteLine($"ok   {what}");
    }

    public static int SelfTest()
    {
        const int K = (int)DecisionKind.None;
        var st = new Stub();
        Check("single seat stays zero", SeatProgress.Compute(1, new SeatRoomFacts(false, DecisionKind.Event), st), [0, 0, 0, 0], [0, 0, 0, 0]);
        Check("combat", SeatProgress.Compute(3, new SeatRoomFacts(true, DecisionKind.None), new Stub { Act = [true, true, true, false] }), [2, 2, 2, 0], [0, 0, 0, 0]);
        // finished combat room: seat 1 shows rewards, seat 2 already proceeded (map screen), seat 0 has nothing open
        st = new Stub(); st.Net[1] = NetScreenType.Rewards; st.Net[2] = NetScreenType.Map;
        Check("reward / map open in a combat room", SeatProgress.Compute(3, new SeatRoomFacts(false, DecisionKind.None), st), [K, 4, 1, 0], [0, 0, 1, 0]);
        // act ready beats map
        st = new Stub(); st.Net[0] = NetScreenType.Map; st.Act[0] = true; st.Act[1] = true; st.Net[2] = NetScreenType.Rewards;
        Check("act ready", SeatProgress.Compute(3, new SeatRoomFacts(false, DecisionKind.None), st), [K, K, 4, 0], [1 | 4, 4, 0, 0]);
        // map room: all MAP, votes only there
        st = new Stub(); st.Map[1] = true; st.Map[3] = true; st.Event[0] = true; st.Net[0] = NetScreenType.Map;
        Check("map votes", SeatProgress.Compute(3, new SeatRoomFacts(false, DecisionKind.Map), st), [1, 1, 1, 0], [0, 2, 0, 0]);
        // partner voted on a map opened from the room just left (local room is not the map room): VotedMap is kept
        st = new Stub(); st.Net[1] = NetScreenType.Map; st.Map[1] = true; st.Map[2] = true;
        Check("map vote while the room is not the map room", SeatProgress.Compute(3, new SeatRoomFacts(false, DecisionKind.None), st), [K, 1, K, 0], [0, 1 | 2, 0, 0]);
        st = new Stub(); st.Event[0] = true; st.Event[2] = true; st.Map[1] = true; st.Net[1] = NetScreenType.Room;
        Check("shared event votes", SeatProgress.Compute(4, new SeatRoomFacts(false, DecisionKind.Event), st), [6, 6, 6, 6], [8, 0, 8, 0]);
        st = new Stub(); st.Treasure[1] = true; st.Net[2] = NetScreenType.Map; st.Treasure[0] = true; st.Rest[0] = true;
        Check("treasure votes, one seat left", SeatProgress.Compute(3, new SeatRoomFacts(false, DecisionKind.Treasure), st), [9, 9, 1, 0], [16, 16, 1, 0]);
        st = new Stub(); st.Rest[0] = true; st.Rest[2] = true; st.Treasure[1] = true; st.Net[1] = NetScreenType.SharedRelicPicking;
        Check("rest done", SeatProgress.Compute(3, new SeatRoomFacts(false, DecisionKind.Rest), st), [8, 8, 8, 0], [32, 0, 32, 0]);
        st = new Stub(); st.Net[1] = NetScreenType.Map;
        Check("shop, one seat left", SeatProgress.Compute(2, new SeatRoomFacts(false, DecisionKind.Shop), st), [7, 1, 0, 0], [0, 1, 0, 0]);
        Console.WriteLine(_bad == 0 ? "PASS" : $"FAIL ({_bad})");
        return _bad == 0 ? 0 : 1;
    }
}
