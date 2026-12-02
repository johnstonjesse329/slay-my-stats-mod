using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Path hints on the map screen, offered to the question mark in the top bar (<see cref="AdviceButton"/>). Nothing
/// is said or drawn until the button is clicked. A click works out <see cref="PathHints"/> from the live run, puts the
/// words in the tip, tints the outline of each elite ahead that is worth a warning, red or yellow, using the game's own
/// card highlight colours, and colours the dots of the aggressive route with the most elites (<see cref="RouteColor"/>,
/// red) and of the moderate route, the most elites that are not dangerous, which is always shown
/// (<see cref="SafeColor"/>, green, which wins where the two share a step), and the way to a shop when there is gold to
/// spend (<see cref="ShopColor"/>, yellow, which wins over both). The game
/// tweens the outlines when the mouse moves over them, so the tints are set again every frame while the hints are on.
/// A second click, a new map or closing the screen puts the act's colours back.
/// </summary>
[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
public static class MapAdvicePatch
{
    /// <summary>The aggressive route's dots (the most elites): the game's own red (<see cref="StsColors.red"/>).</summary>
    internal static readonly Color RouteColor = StsColors.red;

    /// <summary>The dots of the moderate route: the game's own green (<see cref="StsColors.green"/>).</summary>
    internal static readonly Color SafeColor = StsColors.green;

    /// <summary>The dots of the way to the nearest shop: the yellow the elite warnings and soft card marks use
    /// (owner, 2026-12-01: "at least be a yellow path recommendation").</summary>
    internal static readonly Color ShopColor = NCardHighlight.gold;

    /// <summary>The player's switch (<see cref="DisplaySettings.PathHints"/>): off, the map offers nothing.</summary>
    private static bool SwitchedOff => LiveRun.Settings is { PathHints: false };

    [HarmonyPostfix]
    public static void Postfix(NMapScreen __instance)
    {
        try
        {
            // A new map replaces the offer, which puts the old tints away.
            if (CardAdvicePatch.Solves == null ||
                RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) == null)
            {
                AdviceButton.Withdraw(__instance);
                return;
            }
            Offer(__instance);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Path hints: couldn't offer the hints on the map: {e}");
        }
    }

    private static void Offer(NMapScreen screen)
    {
        string? words = null;
        List<(NNormalMapPoint Point, Color Tint)> tinted = [];
        List<TextureRect> dots = [];
        List<TextureRect> safeDots = [];
        List<TextureRect> shopDots = [];
        SceneTree? tree = null;

        void Hold()
        {
            foreach (var (point, tint) in tinted)
                if (GodotObject.IsInstanceValid(point)) Outline(point).Modulate = tint;
            foreach (TextureRect dot in dots)
                // The game turns a dot dark when the player walks it; leave that be.
                if (GodotObject.IsInstanceValid(dot) && dot.Modulate != StsColors.pathDotTraveled) dot.Modulate = RouteColor;
            foreach (TextureRect dot in shopDots)
                if (GodotObject.IsInstanceValid(dot) && dot.Modulate != StsColors.pathDotTraveled) dot.Modulate = ShopColor;
            foreach (TextureRect dot in safeDots)
                if (GodotObject.IsInstanceValid(dot) && dot.Modulate != StsColors.pathDotTraveled) dot.Modulate = SafeColor;
        }

        void Off()
        {
            if (tree != null && GodotObject.IsInstanceValid(tree)) tree.ProcessFrame -= Hold;
            tree = null;
            if (RunManager.Instance.DebugOnlyGetState() is { } state)
            {
                foreach (var (point, _) in tinted)
                    if (GodotObject.IsInstanceValid(point)) Outline(point).Modulate = state.Act.MapBgColor;
                foreach (TextureRect dot in dots.Concat(safeDots).Concat(shopDots))
                    if (GodotObject.IsInstanceValid(dot) &&
                        (dot.Modulate == RouteColor || dot.Modulate == SafeColor || dot.Modulate == ShopColor))
                        dot.Modulate = state.Act.MapUntraveledColor;
            }
            tinted.Clear();
            dots.Clear();
            safeDots.Clear();
            shopDots.Clear();
            words = null;
        }

        string? Toggle()
        {
            bool was = words != null;
            Off();
            if (was || Judge(screen) is not { } result) return null;
            words = result.Words;
            NoteAsk(screen, result);
            Traverse fields = Traverse.Create(screen);
            var byCoord = fields.Field("_mapPointDictionary").GetValue<Dictionary<MapCoord, NMapPoint>>();
            foreach (EliteHint elite in result.Elites)
            {
                if (elite.Tint == HintTint.None) continue;
                if (byCoord.TryGetValue(Coord(elite.Id), out NMapPoint? node) && node is NNormalMapPoint normal)
                    tinted.Add((normal, elite.Tint == HintTint.Red ? NCardHighlight.red : NCardHighlight.gold));
            }
            var paths = fields.Field("_paths").GetValue<Dictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>>>();
            for (int i = 0; paths != null && i + 1 < result.Route.Count; i++)
                // An edge the screen has no dots for is skipped.
                if (paths.TryGetValue((Coord(result.Route[i]), Coord(result.Route[i + 1])), out var edge))
                    dots.AddRange(edge);
            for (int i = 0; paths != null && i + 1 < result.ModerateRoute.Count; i++)
                if (paths.TryGetValue((Coord(result.ModerateRoute[i]), Coord(result.ModerateRoute[i + 1])), out var edge))
                    safeDots.AddRange(edge);
            for (int i = 0; paths != null && i + 1 < result.ShopRoute.Count; i++)
                if (paths.TryGetValue((Coord(result.ShopRoute[i]), Coord(result.ShopRoute[i + 1])), out var edge))
                    shopDots.AddRange(edge);
            // A shared step is drawn once: the way to the shop first, then the moderate route (owner, 2026-12-02,
            // 394 gold with a shop next on the green route: "should be directing me to the shop").
            safeDots.RemoveAll(shopDots.Contains);
            dots.RemoveAll(d => safeDots.Contains(d) || shopDots.Contains(d));
            tree = screen.GetTree();
            tree.ProcessFrame += Hold;
            Hold();
            return words;
        }

        AdviceButton.Offer(screen, PathHints.TipTitle,
            () => !SwitchedOff && CardAdvicePatch.Solves != null && screen.IsVisibleInTree() &&
                  RunManager.Instance.DebugOnlyGetState() != null,
            Toggle, Off);
    }

    /// <summary>Notes that the player turned the hints on here (<see cref="HelpLog"/>): the nodes they can move to
    /// next, the first step of each route (the first point of the route that is one of those nodes, since a route
    /// starts with the point the player stands on), and the elites tinted. A failure here never stops the hints
    /// from showing.</summary>
    private static void NoteAsk(NMapScreen screen, HintResult result)
    {
        try
        {
            if (RunManager.Instance.DebugOnlyGetState() is not { } state) return;
            ActMap map = Traverse.Create(screen).Field("_map").GetValue<ActMap>();
            IEnumerable<MapPoint> next = state.CurrentMapPoint is { } here ? here.Children : map.startMapPoints;
            List<string> ids = next.Select(p => $"{p.coord.col},{p.coord.row}").ToList();
            static (int Row, int Col) At(string id) { MapCoord c = Coord(id); return (c.row, c.col); }
            (int, int)? First(IReadOnlyList<string> route) => route.FirstOrDefault(ids.Contains) is { } id ? At(id) : null;
            List<(int Row, int Col, string Tint)> warned = result.Elites.Where(e => e.Tint != HintTint.None)
                .Select(e => (At(e.Id).Row, At(e.Id).Col, e.Tint == HintTint.Red ? "red" : "yellow")).ToList();
            RunCheckpoint.EnsureLoaded();
            if (HelpLog.Map(state.TotalFloor, state.CurrentActIndex, ids.Select(At).ToList(), First(result.Route),
                    First(result.ModerateRoute), warned, First(result.ShopRoute)))
                RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the path hints: {e}");
        }
    }

    private static MapCoord Coord(string id)
    {
        string[] part = id.Split(',');
        return new MapCoord(int.Parse(part[0]), int.Parse(part[1]));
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
            MapPointType.Monster => HintKind.Fight,
            MapPointType.Unknown => HintKind.Unknown,
            MapPointType.RestSite => HintKind.Rest,
            MapPointType.Boss => HintKind.Boss,
            MapPointType.Shop => HintKind.Shop,
            _ => HintKind.Other,
        };
        IEnumerable<MapPoint> all = map.GetAllMapPoints().Append(map.BossMapPoint).Append(map.StartingMapPoint);
        if (map.SecondBossMapPoint is { } second) all = all.Append(second);
        HintGraph graph = new(
            all.Select(p => new HintNode(Id(p), Kind(p), p.Children.Select(Id).ToList())).ToList(),
            map.startMapPoints.Select(Id).ToList());
        return PathHints.Compute(state.CurrentActIndex + 1, state.AscensionLevel, me.Creature.CurrentHp,
            me.Creature.MaxHp, me.Deck.Cards.Select(c => c.Id.ToString()), me.Relics.Select(r => r.Id.ToString()),
            solves.Cards(SolveLists.Multi), graph, state.CurrentMapPoint is { } here ? Id(here) : null,
            state.Odds.UnknownMapPoint.MonsterOdds,
            PathHints.PlanningGold(me.Gold, me.Potions.Select(p => p.Id.ToString())));
    }
}
