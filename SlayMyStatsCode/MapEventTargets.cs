using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The game's methods after which the nodes the player can travel to may differ (<see cref="MapEvents"/> patches each
/// of them): the map screen opening, taking a new map or recomputing travel itself; a step taken or the visited steps
/// cleared; a new act; and the relics that allow free travel changing (gained, lost, melted, or Winged Boots using a
/// charge). No Harmony here, so the Probe can check that every name still exists in the game.
/// </summary>
public static class MapEventTargets
{
    /// <summary>A target is a method, or a property's setter when <c>Setter</c>.</summary>
    public static readonly (Type Type, string Name, bool Setter)[] All =
    [
        (typeof(NMapScreen), nameof(NMapScreen.Open), false),
        (typeof(NMapScreen), nameof(NMapScreen.SetMap), false),
        (typeof(NMapScreen), "RecalculateTravelability", false),
        (typeof(RunState), nameof(RunState.AddVisitedMapCoord), false),
        (typeof(RunState), nameof(RunState.RemoveStaleVisitedMapCoords), false),
        (typeof(RunState), nameof(RunState.ClearVisitedMapCoordsDebug), false),
        (typeof(RunState), nameof(RunState.CurrentActIndex), true),
        (typeof(Player), nameof(Player.AddRelicInternal), false),
        (typeof(Player), nameof(Player.RemoveRelicInternal), false),
        (typeof(Player), nameof(Player.MeltRelicInternal), false),
        (typeof(WingedBoots), nameof(WingedBoots.TimesUsed), true),
    ];

    /// <summary>The targets the game has, and the names of those it no longer has (or has more than one of).</summary>
    public static (List<MethodBase> Found, List<string> Missing) Resolve(IEnumerable<(Type Type, string Name, bool Setter)> targets)
    {
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        List<MethodBase> found = [];
        List<string> missing = [];
        foreach (var (type, name, setter) in targets)
        {
            MethodInfo[] named = type.GetMethods(any).Where(m => m.Name == (setter ? "set_" + name : name)).ToArray();
            if (named.Length == 1) found.Add(named[0]);
            else missing.Add($"{type.Name}.{name}");
        }
        return (found, missing);
    }
}
