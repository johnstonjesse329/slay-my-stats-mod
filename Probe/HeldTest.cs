using System.Reflection;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Self-test of values held between events (<see cref="EventHeld{T}"/>) and of held screen nodes (<see cref="RefHeld{T}"/>): on a made-up map the held count of reachable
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

    private sealed class FakeNode
    {
        public bool Freed, InTree = true;
    }

    /// <summary>The name of the first change after which the held node is not the one a fresh search finds.</summary>
    private static string? FirstStaleNode(Predicate<FakeNode> usable)
    {
        FakeNode? onScreen = new();
        RefHeld<FakeNode> held = new();
        int searches = 0;
        FakeNode? Find()
        {
            searches++;
            return onScreen;
        }
        FakeNode? Get() => held.TryGet(usable, out FakeNode n) ? n : held.Set(Find());
        for (int frame = 0; frame < 100; frame++)
            if (Get() != onScreen) return "first read";
        if (searches != 1) return "searched again with nothing changed";
        (string Name, Action Do)[] changes =
        [
            ("removed and replaced", () => { onScreen!.InTree = false; onScreen = new(); }),
            ("freed and replaced", () => { onScreen!.Freed = true; onScreen!.InTree = false; onScreen = new(); }),
            ("removed for good", () => { onScreen!.InTree = false; onScreen = null; }),
            ("shown again", () => onScreen = new()),
        ];
        foreach (var (name, change) in changes)
        {
            change();
            if (Get() != onScreen) return name;
        }
        return null;
    }

    private static bool SameAsLinq(List<string> items, Func<string, bool> matches)
    {
        List<string> mine = [], theirs = [];
        string? found = LastMatch.Of(items, s => { mine.Add(s); return matches(s); });
        string? expected = items.LastOrDefault(s => { theirs.Add(s); return matches(s); });
        return found == expected && mine.SequenceEqual(theirs);
    }

    /// <summary>Bytes this thread allocates over 1000 calls, after one that may set things up.</summary>
    private static long Allocated(Func<object?> once)
    {
        once();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int frame = 0; frame < 1000; frame++) once();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    private static readonly string[] Required =
    [
        "NMapScreen.Open", "NMapScreen.SetMap", "NMapScreen.RecalculateTravelability",
        "RunState.AddVisitedMapCoord", "RunState.RemoveStaleVisitedMapCoords", "RunState.ClearVisitedMapCoordsDebug",
        "RunState.CurrentActIndex=", "Player.AddRelicInternal", "Player.RemoveRelicInternal", "Player.MeltRelicInternal",
        "WingedBoots.TimesUsed=",
    ];

    private static HashSet<string> Listed(IEnumerable<(Type Type, string Name, bool Setter)> targets) =>
        targets.Select(t => $"{t.Type.Name}.{t.Name}{(t.Setter ? "=" : "")}").ToHashSet();

    /// <summary>The game's models that override the free travel hook. A type that cannot be loaded fails the run
    /// (GetTypes throws), so none goes unlooked at.</summary>
    private static List<string> FreeTravelModels() => typeof(AbstractModel).Assembly.GetTypes()
        .Where(t => t != typeof(AbstractModel) && typeof(AbstractModel).IsAssignableFrom(t) &&
            t.GetMethod(nameof(AbstractModel.ShouldAllowFreeTravel), BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly) != null)
        .Select(t => t.Name).Order(StringComparer.Ordinal).ToList();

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

        Check("the held node is the one a fresh search finds after every change", FirstStaleNode(usable: n => !n.Freed && n.InTree) == null);
        Check("keeping a node that left the screen is caught", FirstStaleNode(usable: n => !n.Freed) == "removed and replaced");
        Check("never checking the held node is caught", FirstStaleNode(usable: _ => true) != null);

        List<string> offers = ["a", "bb", "c", "dd"];
        Check("the last match is LINQ's, asked in the same order", SameAsLinq(offers, s => s.Length == 2) && SameAsLinq(offers, _ => false) && SameAsLinq([], _ => true));
        Func<string, bool> single = s => s.Length == 1;
        Check("finding it every frame allocates nothing", Allocated(() => LastMatch.Of(offers, single)) == 0);
        Check("a filtered copy every frame is caught allocating", Allocated(() => offers.Where(single).ToList()) > 0);

        var (found, missing) = MapEventTargets.Resolve(MapEventTargets.All);
        Check($"the game still has every target{(missing.Count == 0 ? "" : ": missing " + string.Join(", ", missing))}", missing.Count == 0);
        Check("the target list is the required one", Listed(MapEventTargets.All).SetEquals(Required));
        Check("dropping a row from the list is caught", !Listed(MapEventTargets.All.Where(t => t.Name != "TimesUsed")).SetEquals(Required));

        List<string> free = FreeTravelModels();
        Check($"only Flight and WingedBoots allow free travel (found: {string.Join(", ", free)})", free.SequenceEqual(["Flight", "WingedBoots"]));

        // The real patch class on the real game methods, as the mod's start applies it.
        Harmony harmony = new("probe.held");
        bool Apply(params (Type, string, bool)[] planted)
        {
            MapEvents.Wanted = [.. MapEventTargets.All, .. planted];
            harmony.CreateClassProcessor(typeof(MapEvents)).Patch();
            return harmony.GetPatchedMethods().Count() == found.Count;
        }
        Check("with every target there the patches apply and values may be held", Apply() && MapEvents.Wired);
        harmony.UnpatchAll("probe.held");
        Check("a missing name does not throw, the rest are patched and nothing is held",
            Apply((typeof(RunState), "PlantedMissingName", false)) && !MapEvents.Wired && MapEvents.Missing.SequenceEqual(["RunState.PlantedMissingName"]));
        harmony.UnpatchAll("probe.held");

        Console.WriteLine(ok ? "held: all passed" : "held: FAILED");
        return ok ? 0 : 1;
    }
}
