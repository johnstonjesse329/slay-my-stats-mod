using System.Reflection;
using HarmonyLib;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Counts the events after which the reachable map nodes may differ (<see cref="MapEventTargets"/>), so the map
/// screen's per-frame check can hold its answer between them.
/// </summary>
[HarmonyPatch]
public static class MapEvents
{
    internal static long Epoch { get; private set; }

    /// <summary>Every target is patched. While false nothing may be held, as some change would go unseen.</summary>
    internal static bool Wired { get; private set; }

    /// <summary>Targets the game no longer has; the mod's start logs them.</summary>
    internal static List<string> Missing { get; private set; } = [];

    /// <summary>What is patched: the Probe swaps in a list with a name that does not exist.</summary>
    internal static IReadOnlyList<(Type Type, string Name, bool Setter)> Wanted { get; set; } = MapEventTargets.All;

    // Only the targets that exist are handed to Harmony: one that does not would make it throw.
    [HarmonyTargetMethods]
    public static IEnumerable<MethodBase> Targets()
    {
        (List<MethodBase> found, Missing) = MapEventTargets.Resolve(Wanted);
        return found;
    }

    [HarmonyPostfix]
    public static void Postfix() => Epoch++;

    [HarmonyCleanup]
    public static void Cleanup(Exception? ex) => Wired = ex == null && Missing.Count == 0;
}
