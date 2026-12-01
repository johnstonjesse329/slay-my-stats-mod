namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What a map point is, as far as path hints care.</summary>
public enum HintKind { Other, Elite, Rest, Boss }

/// <summary>One map point: an id, its kind and the ids of the points it leads to.</summary>
public sealed record HintNode(string Id, HintKind Kind, IReadOnlyList<string> Children);

/// <summary>The act's map; <see cref="Starts"/> are the points a player can enter first.</summary>
public sealed record HintGraph(IReadOnlyList<HintNode> Nodes, IReadOnlyList<string> Starts);

/// <summary>How worried to be about meeting an elite at this health.</summary>
public enum HpBand { Fine, Risky, Low }

/// <summary>The colour drawn round an elite's map point.</summary>
public enum HintTint { None, Yellow, Red }

/// <summary>What the hints say about one elite still ahead.</summary>
/// <param name="Band">From health now, before a rest is taken into account.</param>
/// <param name="Eased">One step better when a rest site can come first.</param>
public sealed record EliteHint(string Id, bool RestBefore, bool WayAround, HpBand Band, HpBand Eased, bool DeckGap,
    HintTint Tint);

/// <summary>The elites ahead with their colours, and the words for the tip.</summary>
/// <param name="MostElites">The most elites on any one route from here to the boss (0 when none are ahead).</param>
/// <param name="Route">That route as node ids in order: the current node first when the player stands on one,
/// then each step ahead down to the boss. Empty when the map has no route. Each neighbouring pair is a map edge.</param>
public sealed record HintResult(IReadOnlyList<EliteHint> Elites, string Words, int MostElites,
    IReadOnlyList<string> Route);

/// <summary>
/// Path hints for the map screen: for each elite still reachable it asks whether health is low for it, whether the
/// deck has no answer to several enemies at once, whether a rest site can come first and whether the elite can be
/// walked around, and turns that into a colour for the elite's map point (from health alone) and a few lines of
/// words. It also finds the route with the most elites. No Godot or game code.
/// </summary>
public static class PathHints
{
    // Draft numbers, for the owner to approve: below Low is under this share of max health; Risky runs up to the
    // next share, which is higher from Ascension 8.
    public const double LowBelow = 0.4;
    public const double RiskyBelow = 0.5;
    public const double RiskyBelowHard = 0.6;
    public const int HardAscension = 8;

    /// <summary>Act 1 relics that answer a group of enemies like a card that hits them all.</summary>
    public static readonly IReadOnlyList<string> MultiRelics =
        ["RELIC.MERCURY_HOURGLASS", "RELIC.FESTIVE_POPPER", "RELIC.LETTER_OPENER"];

    // Draft wording, for the owner to approve.
    public const string TipTitle = "Path hints";
    public const string LowLine = "HP {0}/{1}: low for an elite";
    public const string RiskyLine = "HP {0}/{1}: risky for an elite";
    public const string GapLine = "No card that hits all enemies";
    public const string RestLine = "{0} of {1} elites ahead have a rest site before them";
    public const string UnavoidableLine = "{0} elites ahead can't be avoided";
    public const string UnavoidableOne = "1 elite ahead can't be avoided";
    public const string MostLine = "Most elites on one route: {0}";
    public const string NoElites = "No elites ahead.";
    public const string AllClear = "Nothing to warn about.";

    /// <summary>The band for this health, before any easing.</summary>
    public static HpBand Band(int hp, int maxHp, int ascension)
    {
        if (maxHp <= 0) return HpBand.Fine;
        double share = (double)hp / maxHp;
        if (share < LowBelow) return HpBand.Low;
        return share < (ascension >= HardAscension ? RiskyBelowHard : RiskyBelow) ? HpBand.Risky : HpBand.Fine;
    }

    /// <summary>True when the deck has no answer to several enemies at once for this act.</summary>
    public static bool DeckGap(int act, IEnumerable<string> deck, IEnumerable<string> relics,
        IReadOnlySet<string> multi)
    {
        if (act >= 3) return false;
        if (deck.Any(multi.Contains)) return false;
        return act != 1 || !relics.Any(r => MultiRelics.Contains(r));
    }

    /// <param name="act">1 to 3.</param>
    /// <param name="deck">Every card, copies included.</param>
    /// <param name="multi">The cards that hit every enemy (<see cref="SolveLists.Cards"/>).</param>
    /// <param name="current">The point the player stands on; null when the act hasn't started.</param>
    public static HintResult Compute(int act, int ascension, int hp, int maxHp, IEnumerable<string> deck,
        IEnumerable<string> relics, IReadOnlySet<string> multi, HintGraph graph, string? current)
    {
        Dictionary<string, HintNode> nodes = graph.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        List<string> entries = current != null && nodes.TryGetValue(current, out HintNode? here)
            ? here.Children.ToList()
            : graph.Starts.ToList();
        entries = entries.Where(nodes.ContainsKey).ToList();

        // Walk every path from here, remembering whether a rest site came first.
        HashSet<(string Id, bool Rested)> seen = [];
        Queue<(string Id, bool Rested)> queue = new(entries.Select(e => (e, false)));
        Dictionary<string, bool> restBefore = [];
        List<string> order = [];
        while (queue.Count > 0)
        {
            (string id, bool rested) = queue.Dequeue();
            if (!seen.Add((id, rested))) continue;
            HintNode node = nodes[id];
            if (node.Kind == HintKind.Elite)
            {
                if (!restBefore.ContainsKey(id)) order.Add(id);
                restBefore[id] = restBefore.GetValueOrDefault(id) || rested;
            }
            bool next = rested || node.Kind == HintKind.Rest;
            foreach (string child in node.Children.Where(nodes.ContainsKey)) queue.Enqueue((child, next));
        }

        List<string> held = relics.ToList();
        List<string> cards = deck.ToList();
        HpBand band = Band(hp, maxHp, ascension);
        bool gap = DeckGap(act, cards, held, multi);
        List<EliteHint> elites = order.Select(id =>
        {
            bool rest = restBefore[id];
            HpBand eased = rest && band != HpBand.Fine ? band - 1 : band;
            // Health alone colours an elite; a deck gap is only a line of words.
            HintTint tint = eased == HpBand.Low ? HintTint.Red : eased == HpBand.Risky ? HintTint.Yellow : HintTint.None;
            return new EliteHint(id, rest, WayAround(nodes, entries, id), band, eased, gap, tint);
        }).ToList();
        (int most, _, List<string> path) = BestRoute(nodes, entries);
        List<string> route = current != null && nodes.ContainsKey(current) && path.Count > 0
            ? [current, .. path]
            : path;
        return new HintResult(elites, Words(elites, hp, maxHp, most), most, route);
    }

    /// <summary>The route from one of the entry points to the end of the map with the most elites; ties go to the
    /// route with more rest sites, then to the first found (entries and children in their given order). The map is a
    /// DAG, so each point's best way on is worked out once.</summary>
    private static (int Elites, int Rests, List<string> Path) BestRoute(Dictionary<string, HintNode> nodes,
        List<string> entries)
    {
        Dictionary<string, (int Elites, int Rests, List<string> Path)> memo = [];
        HashSet<string> open = [];

        (int Elites, int Rests, List<string> Path) From(string id)
        {
            if (memo.TryGetValue(id, out var known)) return known;
            HintNode node = nodes[id];
            (int Elites, int Rests, List<string> Path)? best = null;
            // A point already being worked out is a loop in a map that should have none; don't follow it.
            if (open.Add(id))
            {
                foreach (string child in node.Children.Where(nodes.ContainsKey))
                {
                    var way = From(child);
                    if (best == null || way.Elites > best.Value.Elites ||
                        (way.Elites == best.Value.Elites && way.Rests > best.Value.Rests))
                        best = way;
                }
                open.Remove(id);
            }
            var tail = best ?? (0, 0, []);
            var result = (tail.Elites + (node.Kind == HintKind.Elite ? 1 : 0),
                tail.Rests + (node.Kind == HintKind.Rest ? 1 : 0), new List<string>([id, .. tail.Path]));
            return memo[id] = result;
        }

        (int Elites, int Rests, List<string> Path)? top = null;
        foreach (string entry in entries)
        {
            var way = From(entry);
            if (top == null || way.Elites > top.Value.Elites ||
                (way.Elites == top.Value.Elites && way.Rests > top.Value.Rests))
                top = way;
        }
        return top ?? (0, 0, []);
    }

    /// <summary>True when some path from the entry points reaches a boss without passing this point.</summary>
    private static bool WayAround(Dictionary<string, HintNode> nodes, List<string> entries, string blocked)
    {
        HashSet<string> seen = [];
        Stack<string> stack = new(entries.Where(e => e != blocked));
        while (stack.Count > 0)
        {
            string id = stack.Pop();
            if (!seen.Add(id)) continue;
            if (nodes[id].Kind == HintKind.Boss) return true;
            foreach (string child in nodes[id].Children.Where(c => c != blocked && nodes.ContainsKey(c)))
                stack.Push(child);
        }
        return false;
    }

    private static string Words(List<EliteHint> elites, int hp, int maxHp, int most)
    {
        if (elites.Count == 0) return NoElites;
        List<string> lines = [];
        HpBand band = elites[0].Band;
        if (band == HpBand.Low) lines.Add(string.Format(LowLine, hp, maxHp));
        else if (band == HpBand.Risky) lines.Add(string.Format(RiskyLine, hp, maxHp));
        bool hpLine = lines.Count > 0;
        if (elites[0].DeckGap) lines.Add(GapLine);
        // The rest line goes with a health warning, not with the missing card alone.
        if (hpLine) lines.Add(string.Format(RestLine, elites.Count(e => e.RestBefore), elites.Count));
        int stuck = elites.Count(e => !e.WayAround);
        if (stuck == 1) lines.Add(UnavoidableOne);
        else if (stuck > 1) lines.Add(string.Format(UnavoidableLine, stuck));
        // With nothing to warn about, the route line still says how many elites the worst route holds.
        if (lines.Count == 0) lines.Add(AllClear);
        lines.Add(string.Format(MostLine, most));
        return string.Join("\n", lines);
    }
}
