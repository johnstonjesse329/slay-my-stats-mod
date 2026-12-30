using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Relics;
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
/// (<see cref="SafeColor"/>, green), and the way to a shop when there is gold to spend (<see cref="ShopColor"/>,
/// yellow). A step two or three routes share gets one lane of dots per route, side by side. The game
/// tweens the outlines when the mouse moves over them, so the tints are set again every frame while the hints are on.
/// A second click, a new map or closing the screen puts the act's colours back.
/// When the bot has a pick on the map (<see cref="Offer(NMapScreen, string?)"/>), only that pick is shown instead: the tip is the room type of its node (with the Winged Boots relic's name and the charges remaining after it when the pick is a flight to a node
/// the current one doesn't lead to), the node's outline is tinted green and the step to it, where the map has one, is marked green; none of the hints above is drawn or said. With no bot pick the hints are as described.
/// </summary>
[HarmonyPatch(typeof(NMapScreen), nameof(NMapScreen.SetMap))]
public static class MapAdvicePatch
{
    /// <summary>The aggressive route's dots (the most elites): the game's own red (<see cref="StsColors.red"/>).</summary>
    internal static readonly Color RouteColor = StsColors.red;

    /// <summary>The dots of the moderate route: the game's own green (<see cref="StsColors.green"/>).</summary>
    internal static readonly Color SafeColor = StsColors.green;

    /// <summary>The dots of the way to the nearest shop: the yellow the elite warnings and soft card marks use
    ///.</summary>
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

    /// <summary>The map node the bot's pick named for this screen, "col_row"; the offer then shows that pick alone (our hints are not drawn or said); null for none, and our hints stand.</summary>
    internal static void Offer(NMapScreen screen, string? botNode, Action? asked = null) => Offer(screen, botNode == null ? null : BotCoord(botNode), asked);

    private static MapCoord? BotCoord(string id)
    {
        string[] part = id.Split('_');
        return part.Length == 2 && int.TryParse(part[0], out int col) && int.TryParse(part[1], out int row) ? new MapCoord(col, row) : null;
    }

    /// <summary>Our own call for the choice on screen as a node id "col_row": the first step of the moderate route among the nodes the player can move to; null when we have none.</summary>
    internal static string? OursNode(NMapScreen screen)
    {
        try
        {
            if (RunManager.Instance.DebugOnlyGetState() is not { } state || Judge(screen) is not { } result) return null;
            List<string> ids = Travelable(screen, state).Select(p => $"{p.col},{p.row}").ToList();
            return result.ModerateRoute.FirstOrDefault(ids.Contains)?.Replace(',', '_');
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Map: couldn't work out our own pick: {e}");
            return null;
        }
    }

    private static void Offer(NMapScreen screen) => Offer(screen, (MapCoord?)null, null);

    /// <summary>The nodes the player can move to now (the start nodes before the first step, else the current node's children).</summary>
    private static List<MapCoord> NextCoords(NMapScreen screen) =>
        RunManager.Instance.DebugOnlyGetState() is not { } state ? [] : Travelable(screen, state);

    /// <summary>The nodes the game lets the player travel to: the start nodes before the first step, else MapTravel.GetTravelablePointsFrom
    /// (the current node's children, or the whole next row while a relic allows free travel, e.g. Winged Boots with charges). The one rule
    /// for the bot's candidates, the sole-option check, the route start and the logs.</summary>
    internal static List<MapCoord> Travelable(NMapScreen screen, RunState state)
    {
        ActMap map = Traverse.Create(screen).Field("_map").GetValue<ActMap>();
        IEnumerable<MapPoint> next = state.CurrentMapPoint is { } here ? MapTravel.GetTravelablePointsFrom(state, here) : map.startMapPoints;
        return next.Select(p => p.coord).ToList();
    }

    /// <summary>Whether the game lets the player travel anywhere in the next row now (Hook.ShouldAllowFreeTravel); false outside a run.</summary>
    private static bool FreeTravel() =>
        RunManager.Instance.DebugOnlyGetState() is { } state && Hook.ShouldAllowFreeTravel(state);

    /// <summary>Winged Boots charges left as text: 3 minus the times used, or "none" without the relic.</summary>
    private static string WingedCharges() =>
        RunManager.Instance.DebugOnlyGetState() is { } state && LocalContext.GetMe(state) is { } me && me.Relics.OfType<WingedBoots>().FirstOrDefault() is { } boots
            ? Math.Max(0, 3 - boots.TimesUsed).ToString() : "none";

    private static void Offer(NMapScreen screen, MapCoord? bot, Action? asked)
    {
        try
        {
            MainFile.Logger.Info($"Map advice: offered, free travel {(FreeTravel() ? "allowed" : "not allowed")}, winged boots charges left {WingedCharges()}, bot pick {(bot is { } o ? $"{o.col}_{o.row}" : "none")}");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Map advice: couldn't log the free travel state: {e.Message}");
        }
        string? words = null;
        // Our own hints the last click showed: the old "map" entry is written from them when the click is counted.
        HintResult? lastResult = null;
        // The outline of each tinted node, looked up once when it is tinted.
        List<(TextureRect Outline, Color Tint)> tinted = [];
        // A step one route takes: its own dots, recoloured.
        List<(TextureRect Dot, Color Color)> single = [];
        // A step several routes take: the game's dot is hidden and each route gets a copy beside it.
        List<(TextureRect Dot, List<(TextureRect Copy, Color Color)> Lanes)> shared = [];
        SceneTree? tree = null;

        void Hold()
        {
            foreach (var (outline, tint) in tinted)
                if (GodotObject.IsInstanceValid(outline)) outline.Modulate = tint;
            foreach (var (dot, color) in single)
                // The game turns a dot dark when the player walks it; leave that be.
                if (GodotObject.IsInstanceValid(dot) && dot.Modulate != StsColors.pathDotTraveled) dot.Modulate = color;
            foreach (var (dot, lanes) in shared)
            {
                if (!GodotObject.IsInstanceValid(dot)) continue;
                bool walked = dot.Modulate == StsColors.pathDotTraveled;
                if (!walked) dot.Modulate = Colors.Transparent;
                foreach (var (copy, color) in lanes)
                    if (GodotObject.IsInstanceValid(copy)) { copy.Visible = !walked; copy.Modulate = color; }
            }
        }

        void Off()
        {
            if (tree != null && GodotObject.IsInstanceValid(tree)) tree.ProcessFrame -= Hold;
            tree = null;
            if (RunManager.Instance.DebugOnlyGetState() is { } state)
            {
                foreach (var (outline, _) in tinted)
                    if (GodotObject.IsInstanceValid(outline)) outline.Modulate = state.Act.MapBgColor;
                foreach (var (dot, _) in single)
                    if (GodotObject.IsInstanceValid(dot) &&
                        (dot.Modulate == RouteColor || dot.Modulate == SafeColor || dot.Modulate == ShopColor))
                        dot.Modulate = state.Act.MapUntraveledColor;
                foreach (var (dot, _) in shared)
                    if (GodotObject.IsInstanceValid(dot) && dot.Modulate == Colors.Transparent)
                        dot.Modulate = state.Act.MapUntraveledColor;
            }
            foreach (var (_, lanes) in shared)
                foreach (var (copy, _) in lanes)
                    if (GodotObject.IsInstanceValid(copy)) copy.QueueFree();
            tinted.Clear();
            single.Clear();
            shared.Clear();
            words = null;
        }

        string? Toggle()
        {
            bool was = words != null;
            Off();
            lastResult = null;
            if (was) return null;
            // The bot's node is the shown call only while it is still one of the nodes the player can move to; a stale one (the player moved on) falls back to ours.
            MapCoord? shownBot = bot is { } b && NextCoords(screen).Contains(b) ? b : null;
            // A pick off the current node's children with no free travel (Winged Boots used up) can't be walked to: treated like a stale pick.
            if (shownBot is { } picked && RunManager.Instance.DebugOnlyGetState() is { CurrentMapPoint: { } standing } &&
                !PickMarks.MapPickOffered((standing.coord.col, standing.coord.row), standing.Children.Select(c => (c.coord.col, c.coord.row)), (picked.col, picked.row), FreeTravel()))
            {
                MainFile.Logger.Error($"Map advice: the bot's pick {picked.col}_{picked.row} is not connected to {standing.coord.col}_{standing.coord.row} and free travel is not allowed (winged boots charges left {WingedCharges()}); not shown as a jump, falling back");
                shownBot = null;
            }
            HintResult? result = shownBot == null ? Judge(screen) : null;
            if (shownBot == null && result == null) return null;
            // With the bot's pick shown, our own hints are not: no route marks, no elite tints, no route words; the tip names only the node's room (the game's
            // own name for its type, plus the Winged Boots relic for a flight) and its marks are the green outline and, where an edge exists, the green path step.
            words = shownBot is { } nodeCoord ? BotNodeName(screen, nodeCoord) + (IsJump(nodeCoord) ? JumpTail() : "") : InMapColors(result!.Words);
            lastResult = result;
            Traverse fields = Traverse.Create(screen);
            var byCoord = fields.Field("_mapPointDictionary").GetValue<Dictionary<MapCoord, NMapPoint>>();
            foreach (EliteHint elite in result?.Elites ?? [])
            {
                if (elite.Tint == HintTint.None) continue;
                if (byCoord.TryGetValue(Coord(elite.Id), out NMapPoint? node) && node is NNormalMapPoint normal)
                    tinted.Add((Outline(normal), elite.Tint == HintTint.Red ? NCardHighlight.red : NCardHighlight.gold));
            }
            var paths = fields.Field("_paths").GetValue<Dictionary<(MapCoord, MapCoord), IReadOnlyList<TextureRect>>>();
            // Each step's routes in a fixed order, so the lanes sit the same way round all along the map.
            Dictionary<(MapCoord, MapCoord), List<Color>> steps = [];
            (IReadOnlyList<string> Route, Color Color)[] marked = result == null ? []
                : [(result.Route, RouteColor), (result.ModerateRoute, SafeColor), (result.ShopRoute, ShopColor)];
            foreach (var (route, color) in marked)
                for (int i = 0; i + 1 < route.Count; i++)
                {
                    var key = (Coord(route[i]), Coord(route[i + 1]));
                    if (!steps.TryGetValue(key, out List<Color>? colors)) steps[key] = colors = [];
                    if (!colors.Contains(color)) colors.Add(color);
                }
            int outlined = 0;
            if (shownBot is { } pickCoord)
            {
                if (byCoord.TryGetValue(pickCoord, out NMapPoint? pickNode) && pickNode is NNormalMapPoint pickNormal)
                {
                    tinted.Add((Outline(pickNormal), SafeColor));
                    outlined++;
                }
            }
            if (shownBot is { } botCoord && RunManager.Instance.DebugOnlyGetState() is { } here)
            {
                MapCoord from = here.VisitedMapCoords.Count > 0 ? here.VisitedMapCoords[^1] : Traverse.Create(screen).Field("_map").GetValue<ActMap>().StartingMapPoint.coord;
                var botKey = (from, botCoord);
                if (!steps.TryGetValue(botKey, out List<Color>? botColors)) steps[botKey] = botColors = [];
                if (!botColors.Contains(SafeColor)) botColors.Add(SafeColor);
            }
            foreach (var (key, colors) in steps)
            {
                // An edge the screen has no dots for is skipped.
                if (paths == null || !paths.TryGetValue(key, out var edge) || edge.Count == 0) continue;
                if (colors.Count == 1)
                {
                    single.AddRange(edge.Select(d => (d, colors[0])));
                    continue;
                }
                // Routes that share a step are drawn side by side, not over each other.
                Vector2 across = Across(edge, byCoord, key);
                foreach (TextureRect dot in edge)
                {
                    if (dot.GetParent() is not { } parent) continue;
                    float gap = Math.Max(dot.Size.X * dot.Scale.X, 6f) * LaneGap;
                    List<(TextureRect, Color)> lanes = [];
                    for (int lane = 0; lane < colors.Count; lane++)
                    {
                        var copy = (TextureRect)dot.Duplicate();
                        parent.AddChild(copy);
                        copy.Position = dot.Position + across * gap * (lane - (colors.Count - 1) / 2f);
                        lanes.Add((copy, colors[lane]));
                    }
                    shared.Add((dot, lanes));
                }
            }
            if (shownBot is { } markedCoord && outlined == 0 && single.Count == 0 && shared.Count == 0)
            {
                bool known = byCoord.TryGetValue(markedCoord, out NMapPoint? kind);
                MainFile.Logger.Error($"Map: the bot's pick {markedCoord.col}_{markedCoord.row} has no mark on the map: " +
                    (known ? $"node type {kind!.GetType().Name} has no outline and no path dots lead to it" : "the screen has no map point for it"));
            }
            tree = screen.GetTree();
            tree.ProcessFrame += Hold;
            Hold();
            return words;
        }

        // How many nodes can be travelled to, asked every frame by the button: held between the events that change it.
        EventHeld<int> reachable = new();
        int Reachable()
        {
            long epoch = MapEvents.Epoch;
            if (MapEvents.Wired && reachable.TryGet(epoch, out int held)) return held;
            return reachable.Set(epoch, NextCoords(screen).Count);
        }

        AdviceButton.Offer(screen, PathHints.TipTitle,
            () => !SwitchedOff && (bot != null || CardAdvicePatch.Solves != null) && screen.IsVisibleInTree() &&
                  RunManager.Instance.DebugOnlyGetState() != null && !PickMarks.SoleOption(Reachable()),
            Toggle, Off,
            asked: () =>
            {
                // Every click that opened the map's suggestion counts, with the bot's pick shown or not.
                asked?.Invoke();
                if (lastResult != null) NoteAsk(screen, lastResult, noCallback: asked == null);
            });
    }

    /// <summary>True when the bot's pick is a flight: the player stands on a node and the pick is not one of its children.</summary>
    private static bool IsJump(MapCoord pick) =>
        RunManager.Instance.DebugOnlyGetState() is { CurrentMapPoint: { } here } &&
        PickMarks.IsMapJump((here.coord.col, here.coord.row), here.Children.Select(c => (c.coord.col, c.coord.row)), (pick.col, pick.row), FreeTravel());

    private static bool _wingedTitleWarned;

    /// <summary>" · Winged Boots (N remaining)", N the charges left after this flight, with the relic's own localized title; "" (and one warning) when the game's model can't be found.</summary>
    private static int UsedCharges() =>
        RunManager.Instance.DebugOnlyGetState() is { } state && LocalContext.GetMe(state) is { } me && me.Relics.OfType<WingedBoots>().FirstOrDefault() is { } boots
            ? boots.TimesUsed : 0;

    private static string JumpTail()
    {
        try
        {
            if (ModelDb.GetByIdOrNull<RelicModel>(ModelId.Deserialize("RELIC.WINGED_BOOTS")) is { } relic)
                return $" · {relic.Title.GetFormattedText()} ({PickMarks.WingedLeftAfter(UsedCharges())} remaining)";
        }
        catch (Exception e)
        {
            if (!_wingedTitleWarned) { _wingedTitleWarned = true; MainFile.Logger.Warn($"Map: couldn't read the Winged Boots title: {e.Message}"); }
            return "";
        }
        if (!_wingedTitleWarned) { _wingedTitleWarned = true; MainFile.Logger.Warn("Map: the Winged Boots relic isn't in the model database; the flight tip shows the room name only."); }
        return "";
    }

    /// <summary>The room type of a map node as the game's own map legend names it (localization table "map", key LEGEND_*.title); "" when the game has no name for the type.</summary>
    private static string BotNodeName(NMapScreen screen, MapCoord node)
    {
        ActMap map = Traverse.Create(screen).Field("_map").GetValue<ActMap>();
        MapPoint? point = map.GetAllMapPoints().Append(map.BossMapPoint).FirstOrDefault(p => p.coord.Equals(node));
        string? key = point?.PointType switch
        {
            MapPointType.Monster => "LEGEND_ENEMY.title",
            MapPointType.Elite => "LEGEND_ELITE.title",
            MapPointType.RestSite => "LEGEND_REST.title",
            MapPointType.Shop => "LEGEND_MERCHANT.title",
            MapPointType.Treasure => "LEGEND_TREASURE.title",
            MapPointType.Unknown => "LEGEND_UNKNOWN.title",
            MapPointType.Boss => "LEGEND_BOSS.title",
            MapPointType.Ancient => "LEGEND_ANCIENT.title",
            _ => null,
        };
        return key == null ? "" : new MegaCrit.Sts2.Core.Localization.LocString("map", key).GetFormattedText();
    }

    /// <summary>Notes that the player turned the hints on here (<see cref="HelpLog"/>): the nodes they can move to
    /// next, the first step of each route (the first point of the route that is one of those nodes, since a route
    /// starts with the point the player stands on), the elites tinted, and for every reachable elite why it was or
    /// wasn't (health, band, whether a path gets there with no rest site first). A failure here never stops the hints
    /// from showing.</summary>
    private static void NoteAsk(NMapScreen screen, HintResult result, bool noCallback)
    {
        try
        {
            if (RunManager.Instance.DebugOnlyGetState() is not { } state) return;
            List<string> ids = Travelable(screen, state).Select(p => $"{p.col},{p.row}").ToList();
            static (int Row, int Col) At(string id) { MapCoord c = Coord(id); return (c.row, c.col); }
            (int, int)? First(IReadOnlyList<string> route) => route.FirstOrDefault(ids.Contains) is { } id ? At(id) : null;
            List<(int Row, int Col, string Tint)> warned = result.Elites.Where(e => e.Tint != HintTint.None)
                .Select(e => (At(e.Id).Row, At(e.Id).Col, e.Tint == HintTint.Red ? "red" : "yellow")).ToList();
            List<(int Row, int Col, bool RestFree, bool RestAny, string Tint)> checks = result.Elites.Select(e =>
                (At(e.Id).Row, At(e.Id).Col, e.RestFree, e.RestBefore,
                    e.Tint == HintTint.Red ? "red" : e.Tint == HintTint.Yellow ? "yellow" : "none")).ToList();
            if (LocalContext.GetMe(state) is not { } me) return;
            int hp = me.Creature.CurrentHp, maxHp = me.Creature.MaxHp;
            string band = PathHints.Band(hp, maxHp, state.AscensionLevel) switch
            {
                HpBand.Low => "low", HpBand.Risky => "risky", _ => "fine",
            };
            RunCheckpoint.EnsureLoaded();
            if (HelpLog.Map(state.TotalFloor, state.CurrentActIndex, ids.Select(At).ToList(), First(result.Route),
                    First(result.ModerateRoute), warned, First(result.ShopRoute), hp, maxHp, band, checks, noCallback))
                RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the path hints: {e}");
        }
    }

    /// <summary>Each route's name in the tip in the exact colour of its dots, not the text theme's red, green and gold
    ///.</summary>
    internal static string InMapColors(string words)
    {
        foreach (var (tag, color) in new[] { ("red", RouteColor), ("green", SafeColor), ("gold", ShopColor) })
            words = words.Replace($"[{tag}]", $"[color=#{color.ToHtml(false)}]").Replace($"[/{tag}]", "[/color]");
        return words;
    }

    /// <summary>Draft number: how far apart side-by-side lanes sit, in dot widths.</summary>
    internal const float LaneGap = 1.1f;

    /// <summary>The unit sideways to a step, pointing right (down when the step runs sideways), so every step's
    /// lanes sit the same way round. From the step's first and last dot, or from its two map points when it has one.</summary>
    private static Vector2 Across(IReadOnlyList<TextureRect> edge, Dictionary<MapCoord, NMapPoint> byCoord,
        (MapCoord From, MapCoord To) key)
    {
        Vector2 along = edge[^1].Position - edge[0].Position;
        if (along.LengthSquared() < 1 && byCoord.TryGetValue(key.From, out NMapPoint? from) &&
            byCoord.TryGetValue(key.To, out NMapPoint? to))
            along = to.GlobalPosition - from.GlobalPosition;
        if (along.LengthSquared() < 1) return Vector2.Right;
        Vector2 across = new Vector2(-along.Y, along.X).Normalized();
        return across.X < -0.01f || (Math.Abs(across.X) <= 0.01f && across.Y < 0) ? -across : across;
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
            PathHints.PlanningGold(me.Gold, me.Potions.Select(p => p.Id.ToString())),
            state.MapPointHistory.SelectMany(act => act).Any(point => point.MapPointType == MapPointType.Shop),
            Travelable(screen, state).Select(c => $"{c.col},{c.row}").ToList());
    }
}
