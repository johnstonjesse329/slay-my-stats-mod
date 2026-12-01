using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Path hints on the map screen: the same hot sauce bottle as on the card reward screen
/// (<see cref="CardAdvicePatch"/>), hung under the map legend so it slides and fades with it. Nothing is said or
/// drawn until the bottle is clicked. A click works out <see cref="PathHints"/> from the live run, puts the words in
/// the tip and tints the outline of each elite ahead that is worth a warning, red or yellow, using the game's own
/// card highlight colours. The game tweens those outlines when the mouse moves over them, so the tint is set again
/// every frame while the hints are on. A second click, a new map or closing the screen puts the act's colour back.
/// </summary>
[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
public static class MapAdvicePatch
{
    private const string IconName = "SlayMyStatsPathHints";
    // Under the legend (340 wide, 454 tall in map_screen.tscn), centred.
    private static readonly Vector2 Spot = new(142, 458);

    /// <summary>The player's switch (<see cref="DisplaySettings.PathHints"/>): off, the map has no icon.</summary>
    private static bool SwitchedOff => LiveRun.Settings is { PathHints: false };

    // Puts the screen back as the game had it; null when no hints are on.
    private static Action? _off;

    [HarmonyPostfix]
    public static void Postfix(NMapScreen __instance)
    {
        try
        {
            _off?.Invoke();
            Control legend = Traverse.Create(__instance).Field("_mapLegend").GetValue<Control>();
            if (legend.GetNodeOrNull(IconName) is { } old)
            {
                old.Name = "SlayMyStatsPathHintsGone";
                old.QueueFree();
            }
            if (CardAdvicePatch.Solves == null) return;
            if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) == null) return;
            legend.AddChild(MakeIcon(__instance));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Path hints: couldn't add the icon to the map: {e}");
        }
    }

    private static TextureRect MakeIcon(NMapScreen screen)
    {
        TextureRect icon = CardAdvicePatch.NewBottle();
        icon.Name = IconName;
        icon.Size = icon.CustomMinimumSize;
        icon.Position = Spot;
        icon.Visible = !SwitchedOff;
        string? words = null;
        List<(NNormalMapPoint Point, Color Tint)> tinted = [];
        SceneTree? tree = null;

        void Hold()
        {
            foreach (var (point, tint) in tinted)
                if (GodotObject.IsInstanceValid(point)) Outline(point).Modulate = tint;
        }

        void Off()
        {
            if (tree != null && GodotObject.IsInstanceValid(tree)) tree.ProcessFrame -= Hold;
            tree = null;
            if (RunManager.Instance.DebugOnlyGetState() is { } state)
                foreach (var (point, _) in tinted)
                    if (GodotObject.IsInstanceValid(point)) Outline(point).Modulate = state.Act.MapBgColor;
            tinted.Clear();
            words = null;
            if (_off == Off) _off = null;
        }

        void Show()
        {
            NHoverTipSet.Remove(icon);
            NHoverTipSet.CreateAndShow(icon, ModTip.Create(PathHints.TipTitle, words ?? ""));
        }

        icon.MouseEntered += () =>
        {
            try
            {
                Show();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Path hints: couldn't show the tip: {e}");
            }
        };
        icon.MouseExited += () => NHoverTipSet.Remove(icon);
        icon.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
            icon.AcceptEvent();
            try
            {
                bool was = words != null;
                Off();
                if (!was && Judge(screen) is { } result)
                {
                    words = result.Words;
                    Traverse points = Traverse.Create(screen).Field("_mapPointDictionary");
                    var byCoord = points.GetValue<Dictionary<MapCoord, NMapPoint>>();
                    foreach (EliteHint elite in result.Elites)
                    {
                        if (elite.Tint == HintTint.None) continue;
                        string[] part = elite.Id.Split(',');
                        MapCoord coord = new(int.Parse(part[0]), int.Parse(part[1]));
                        if (byCoord.TryGetValue(coord, out NMapPoint? node) && node is NNormalMapPoint normal)
                            tinted.Add((normal, elite.Tint == HintTint.Red ? NCardHighlight.red : NCardHighlight.gold));
                    }
                    tree = icon.GetTree();
                    tree.ProcessFrame += Hold;
                    _off = Off;
                    Hold();
                }
                Show();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Path hints: couldn't work out the hints: {e}");
            }
        };
        // Closing the screen hides it; the hints go with it. Opening it reads the player's switch again.
        void Closed()
        {
            if (!screen.Visible) Off();
            else icon.Visible = !SwitchedOff;
        }

        screen.VisibilityChanged += Closed;
        icon.TreeExiting += () =>
        {
            screen.VisibilityChanged -= Closed;
            NHoverTipSet.Remove(icon);
            Off();
        };
        return icon;
    }

    private static TextureRect Outline(NNormalMapPoint point) =>
        Traverse.Create(point).Field("_outline").GetValue<TextureRect>();

    /// <summary>The hints for the live run, from the map the screen holds; null outside a run.</summary>
    private static HintResult? Judge(NMapScreen screen)
    {
        if (CardAdvicePatch.Solves is not { } solves) return null;
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return null;
        ActMap map = Traverse.Create(screen).Field("_map").GetValue<ActMap>();
        static string Id(MapPoint p) => $"{p.coord.col},{p.coord.row}";
        static HintKind Kind(MapPoint p) => p.PointType switch
        {
            MapPointType.Elite => HintKind.Elite,
            MapPointType.RestSite => HintKind.Rest,
            MapPointType.Boss => HintKind.Boss,
            _ => HintKind.Other,
        };
        IEnumerable<MapPoint> all = map.GetAllMapPoints().Append(map.BossMapPoint).Append(map.StartingMapPoint);
        if (map.SecondBossMapPoint is { } second) all = all.Append(second);
        HintGraph graph = new(
            all.Select(p => new HintNode(Id(p), Kind(p), p.Children.Select(Id).ToList())).ToList(),
            map.startMapPoints.Select(Id).ToList());
        return PathHints.Compute(state.CurrentActIndex + 1, state.AscensionLevel, me.Creature.CurrentHp,
            me.Creature.MaxHp, me.Deck.Cards.Select(c => c.Id.ToString()), me.Relics.Select(r => r.Id.ToString()),
            solves.Cards(SolveLists.Multi), graph, state.CurrentMapPoint is { } here ? Id(here) : null);
    }
}
