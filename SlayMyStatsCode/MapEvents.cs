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

    [HarmonyTargetMethods]
    public static IEnumerable<MethodBase> Targets() => MapEventTargets.All.Select(t => (MethodBase)(t.Setter
        ? AccessTools.PropertySetter(t.Type, t.Name)
        : AccessTools.Method(t.Type, t.Name)));

    [HarmonyPostfix]
    public static void Postfix() => Epoch++;

    [HarmonyCleanup]
    public static void Cleanup(Exception? ex) => Wired = ex == null;
}
