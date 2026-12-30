using System.Reflection;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of values held between events (<see cref="EventHeld{T}"/>): on a made-up map the held count of reachable
/// nodes is the one worked out afresh after every change, a change whose event is not reported is caught, and every
/// game method the mod takes its events from still exists. That the game really goes through those methods needs the
/// running game. Needs no game or Steam.
/// </summary>
public static class HeldTest
{
    private sealed class Map
    {
        public int Row, Bootleft = 0, Children = 1, RowWidth = 4;
        public bool Flight;
        public int Reachable() => Flight || Bootleft > 0 ? RowWidth : Children;
    }

    /// <summary>Each change, with whether it can alter the reachable count.</summary>
    private static readonly (string Name, Action<Map> Do)[] Changes =
    [
        ("travel to a node with two children", m => { m.Row++; m.Children = 2; }),
        ("Winged Boots gained", m => m.Bootleft = 3),
        ("Winged Boots used up", m => m.Bootleft = 0),
        ("new map", m => { m.Row = 0; m.Children = 1; m.RowWidth = 3; }),
        ("free travel from a modifier", m => m.Flight = true),
    ];

    /// <summary>The name of the first change after which the held count differs from a fresh one; null when none does.
    /// <paramref name="unreported"/> is a change whose event is left out.</summary>
    private static string? FirstStale(string? unreported)
    {
        Map map = new();
        EventHeld<int> held = new();
        long epoch = 0;
        int Get() => held.TryGet(epoch, out int n) ? n : held.Set(epoch, map.Reachable());
        if (Get() != map.Reachable()) return "first read";
        foreach (var (name, change) in Changes)
        {
            change(map);
            if (name != unreported) epoch++;
            if (Get() != map.Reachable()) return name;
        }
        return null;
    }

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool passed)
        {
            Console.WriteLine($"{(passed ? "ok  " : "FAIL")} held: {what}");
            ok &= passed;
        }

        Check("the held count is the fresh one after every change", FirstStale(null) == null);
        foreach (var (name, _) in Changes)
            Check($"leaving out the event for \"{name}\" is caught", FirstStale(name) == name);

        EventHeld<int> once = new();
        int made = 0;
        for (int frame = 0; frame < 100; frame++)
            if (!once.TryGet(5, out _)) once.Set(5, ++made);
        Check("100 frames without an event work it out once", made == 1);

        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        foreach (var (type, method, setter) in MapEventTargets.All)
        {
            bool found = setter ? type.GetProperty(method, any)?.GetSetMethod(true) != null : type.GetMethod(method, any) != null;
            Check($"the game still has {type.Name}.{method}{(setter ? " (setter)" : "")}", found);
        }

        Console.WriteLine(ok ? "held: all passed" : "held: FAILED");
        return ok ? 0 : 1;
    }
}
