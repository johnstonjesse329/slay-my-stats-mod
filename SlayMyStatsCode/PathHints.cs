namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What a map point is, as far as path hints care.</summary>
public enum HintKind { Other, Elite, Rest, Boss, Fight, Unknown, Shop }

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
/// <param name="FewestFights">The fewest fights to expect on any one route from here: enemies and elites count 1
/// (the boss aside), a mystery room its chance of being a fight.</param>
/// <param name="SafeRests">The rest sites on that route.</param>
/// <param name="SafeRoute">That route, laid out as <paramref name="Route"/> is. It is a way out, so it is empty
/// while health is fine, and when every route from here holds the same fights and rest sites.</param>
/// <param name="RestForks">The steps on <paramref name="Route"/> where another way on is a rest site.</param>
/// <param name="ShopRoute">The way to the nearest shop, laid out as <paramref name="Route"/> is and ending at the
/// shop. Empty unless gold is at least <see cref="PathHints.ShopGold"/> and a shop is still ahead.</param>
public sealed record HintResult(IReadOnlyList<EliteHint> Elites, string Words, int MostElites,
    IReadOnlyList<string> Route, double FewestFights, int SafeRests, IReadOnlyList<string> SafeRoute, int RestForks,
    IReadOnlyList<string> ShopRoute);

/// <summary>
/// Path hints for the map screen: for each elite still reachable it asks whether health is low for it, whether the
/// deck has no answer to several enemies at once, whether a rest site can come first and whether the elite can be
/// walked around, and turns that into a colour for the elite's map point (from health alone) and a few lines of
/// words. It also finds the route with the most elites and the one with the fewest fights. No Godot or game code.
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
    public const string ForkLine = "Forks to a rest site on that route: {0}";
    public const string SafeLine = "Fewest fights on one route: {0} (rest sites: {1})";

    /// <summary>The game's own numbers (UnknownMapPointOdds): a mystery room is a fight 1 time in 10, and each
    /// mystery room that isn't one adds as much again to the next.</summary>
    public const double MysteryFight = 0.1;
    public const double MysteryStep = 0.1;
    public const string NoElites = "No elites ahead.";

    /// <summary>At this much gold or more the hints point to a shop (owner, 2026-12-01: "Any time you're over
    /// 300 gold, you should be spending it ideally"; lowered 2026-12-02: "If we're already at 200 gold, we should
    /// plan around at least 1 shop before the boss. Right now I'm being pathed away from all of them on the last
    /// floor at 261 gold").</summary>
    public const int ShopGold = 200;

    /// <summary>Draft wording, for the owner to approve.</summary>
    public const string ShopLine = "{0} gold to spend: nearest shop in {1} steps";
    public const string ShopNext = "{0} gold to spend: a shop is the next step";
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
    /// <param name="mysteryFight">The chance the next mystery room is a fight, as the run holds it now.</param>
    public static HintResult Compute(int act, int ascension, int hp, int maxHp, IEnumerable<string> deck,
        IEnumerable<string> relics, IReadOnlySet<string> multi, HintGraph graph, string? current,
        double mysteryFight = MysteryFight, int gold = 0)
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
        List<string> Whole(List<string> ahead) => current != null && nodes.ContainsKey(current) && ahead.Count > 0
            ? [current, .. ahead]
            : ahead;
        var safe = FightRoute(nodes, entries, fewest: true, mysteryFight);
        var rough = FightRoute(nodes, entries, fewest: false, mysteryFight);
        // The easier route is a way out: it shows once health is a worry, and only when the routes differ.
        bool choice = band != HpBand.Fine &&
                      (Math.Abs(safe.Fights - rough.Fights) > 1e-9 || safe.Rests != rough.Rests ||
                       Elites(nodes, safe.Path) != Elites(nodes, rough.Path));
        List<string> route = Whole(path);
        int forks = RestForks(nodes, route);
        string words = Words(elites, hp, maxHp, most, forks);
        if (choice)
            words += "\n" + string.Format(SafeLine,
                safe.Fights.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture), safe.Rests);
        List<string> shop = gold >= ShopGold ? ShopRoute(nodes, entries, band, most > 0 ? path : []) : [];
        if (shop.Count == 1) words += "\n" + string.Format(ShopNext, gold);
        else if (shop.Count > 1) words += "\n" + string.Format(ShopLine, gold, shop.Count);
        return new HintResult(elites, words, most, route, safe.Fights, safe.Rests, choice ? Whole(safe.Path) : [],
            forks, Whole(shop));
    }

    /// <summary>How many steps farther than the nearest shop a shop may be and still be picked, when the way to it
    /// stays on the most-elites route (owner, 2026-12-02: "Shop is 1 floor closer this way but takes me off the
    /// optimal elite path where the shop is just 1 floor later").</summary>
    public const int ShopSlack = 1;

    /// <summary>The way from one of the entry points to a shop. Candidates are the ways to a first shop at most
    /// <see cref="ShopSlack"/> steps farther than the nearest one, dangerous ways left out (owner, 2026-12-01: "if
    /// the path beyond isn't dangerous for you to delay (multiple elites without rest, low HP with no rest close
    /// after, etc)"; reading: two elites with no rest site between, or low health and an elite with no rest site
    /// before it). Among them: the one that follows <paramref name="eliteRoute"/> the longest from the start, then
    /// the fewest steps, then fewer elites, then fewer fights, then the first found. When every way within that reach is
    /// dangerous, a shop farther on that is not; when every shop ahead is only reachable by a dangerous way (2026-12-02:
    /// the filter hid the last shops before the boss), the shortest way to the nearest shop is shown anyway. Empty only
    /// when no shop is left ahead.</summary>
    private static List<string> ShopRoute(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
        IReadOnlyList<string> eliteRoute)
    {
        // Steps to the nearest shop, breadth first.
        int nearest = 0;
        HashSet<string> seen = [];
        List<string> layer = entries.Where(nodes.ContainsKey).Distinct().ToList();
        while (layer.Count > 0 && !layer.Any(id => nodes[id].Kind == HintKind.Shop))
        {
            seen.UnionWith(layer);
            layer = layer.SelectMany(id => nodes[id].Children)
                .Where(c => nodes.ContainsKey(c) && !seen.Contains(c)).Distinct().ToList();
            nearest++;
        }
        if (layer.Count == 0) return [];
        int limit = nearest + 1 + ShopSlack;

        // Every way to a first shop within the limit; the walk stops at the first shop on a way.
        List<string> trail = [];
        List<List<string>> WaysWithin(int reach)
        {
            List<List<string>> found = [];
            void Walk(string id)
            {
                if (!nodes.TryGetValue(id, out HintNode? node) || trail.Contains(id) || trail.Count >= reach) return;
                trail.Add(id);
                if (node.Kind == HintKind.Shop) found.Add([.. trail]);
                else foreach (string child in node.Children) Walk(child);
                trail.RemoveAt(trail.Count - 1);
            }
            foreach (string entry in entries) Walk(entry);
            return found;
        }

        bool Dangerous(List<string> way)
        {
            bool rested = false, eliteSinceRest = false;
            foreach (string id in way)
            {
                HintKind kind = nodes[id].Kind;
                if (kind == HintKind.Rest) { rested = true; eliteSinceRest = false; }
                if (kind != HintKind.Elite) continue;
                if (eliteSinceRest || (band == HpBand.Low && !rested)) return true;
                eliteSinceRest = true;
            }
            return false;
        }
        int Shared(List<string> way)
        {
            int n = 0;
            while (n < way.Count && n < eliteRoute.Count && way[n] == eliteRoute[n]) n++;
            return n;
        }
        int Count(List<string> way, HintKind kind) => way.Count(id => nodes[id].Kind == kind);

        List<string>? Pick(List<List<string>> ways) => ways
            .OrderByDescending(Shared).ThenBy(w => w.Count)
            .ThenBy(w => Count(w, HintKind.Elite)).ThenBy(w => Count(w, HintKind.Fight))
            .FirstOrDefault();

        List<List<string>> near = WaysWithin(limit);
        List<string>? chosen = Pick(near.Where(w => !Dangerous(w)).ToList());
        if (chosen != null) return chosen;
        // Every near way is dangerous: any shop ahead by a way that is not, however far.
        List<List<string>> all = WaysWithin(int.MaxValue);
        chosen = Pick(all.Where(w => !Dangerous(w)).ToList());
        if (chosen != null) return chosen;
        // Only dangerous ways are left: still show the nearest shop.
        return all.OrderBy(w => w.Count).ThenBy(w => Count(w, HintKind.Elite)).FirstOrDefault() ?? [];
    }

    /// <summary>The route from one of the entry points to the end of the map with the fewest fights to expect, ties
    /// going to fewer elites, then to more rest sites, then to the sooner rest site, then to the first found. An enemy or elite counts 1 (the boss is on every route); a
    /// mystery room counts its chance of being a fight, which starts at <paramref name="mysteryFight"/> and goes up
    /// by <see cref="MysteryStep"/> for each mystery room already on the route (as if none of them was a fight). With
    /// <paramref name="fewest"/> false it is the other end: the most fights, ties going to fewer rest sites.</summary>
    private static (double Fights, int Rests, List<string> Path) FightRoute(Dictionary<string, HintNode> nodes,
        List<string> entries, bool fewest, double mysteryFight)
    {
        Dictionary<(string, int), (double Fights, int Rests, List<string> Path)> memo = [];
        HashSet<string> open = [];

        bool Better((double Fights, int Rests, List<string> Path) a, (double Fights, int Rests, List<string> Path) b)
        {
            if (Math.Abs(a.Fights - b.Fights) > 1e-9) return fewest ? a.Fights < b.Fights : a.Fights > b.Fights;
            // The same number of fights: an enemy is the easier one than an elite (owner, 2026-12-01, 5/82 HP with
            // an elite or an enemy next: "not telling me to try the normal fight instead").
            int ea = Elites(nodes, a.Path), eb = Elites(nodes, b.Path);
            if (ea != eb) return fewest ? ea < eb : ea > eb;
            if (a.Rests != b.Rests) return fewest ? a.Rests > b.Rests : a.Rests < b.Rests;
            return fewest && FirstRest(nodes, a.Path) < FirstRest(nodes, b.Path);
        }

        // mysteries: the mystery rooms already passed on the way to this point.
        (double Fights, int Rests, List<string> Path) From(string id, int mysteries)
        {
            if (memo.TryGetValue((id, mysteries), out var known)) return known;
            HintNode node = nodes[id];
            bool mystery = node.Kind == HintKind.Unknown;
            // Odds below zero mean the run never rolls a fight there.
            double cost = node.Kind is HintKind.Elite or HintKind.Fight ? 1
                : mystery && mysteryFight >= 0 ? Math.Min(1, mysteryFight + MysteryStep * mysteries)
                : 0;
            (double Fights, int Rests, List<string> Path)? best = null;
            // A point already being worked out is a loop in a map that should have none; don't follow it.
            if (open.Add(id))
            {
                foreach (string child in node.Children.Where(nodes.ContainsKey))
                {
                    var way = From(child, mysteries + (mystery ? 1 : 0));
                    if (best == null || Better(way, best.Value)) best = way;
                }
                open.Remove(id);
            }
            var tail = best ?? (0, 0, []);
            return memo[(id, mysteries)] = (tail.Fights + cost, tail.Rests + (node.Kind == HintKind.Rest ? 1 : 0),
                new List<string>([id, .. tail.Path]));
        }

        (double Fights, int Rests, List<string> Path)? top = null;
        foreach (string entry in entries)
        {
            var way = From(entry, 0);
            if (top == null || Better(way, top.Value)) top = way;
        }
        return top ?? (0, 0, []);
    }

    /// <summary>The route from one of the entry points to the end of the map with the most elites; ties go to the
    /// route with more rest sites, then to the sooner rest site, then to the first found (entries and children in their given order). The map is a
    /// DAG, so each point's best way on is worked out once.</summary>
    private static (int Elites, int Rests, List<string> Path) BestRoute(Dictionary<string, HintNode> nodes,
        List<string> entries)
    {
        Dictionary<string, (int Elites, int Rests, List<string> Path)> memo = [];
        HashSet<string> open = [];

        bool Better((int Elites, int Rests, List<string> Path) a, (int Elites, int Rests, List<string> Path) b)
        {
            if (a.Elites != b.Elites) return a.Elites > b.Elites;
            if (a.Rests != b.Rests) return a.Rests > b.Rests;
            return FirstRest(nodes, a.Path) < FirstRest(nodes, b.Path);
        }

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
                    if (best == null || Better(way, best.Value)) best = way;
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
            if (top == null || Better(way, top.Value)) top = way;
        }
        return top ?? (0, 0, []);
    }

    /// <summary>How many steps into the route its first rest site is; a route with none comes last. Between routes
    /// with the same fights and rest sites the one that rests sooner wins (owner, 2026-12-01: "why not fire first
    /// here for safety or upgrades? It's the same nodes to the chest but different and better order").</summary>
    private static int Elites(Dictionary<string, HintNode> nodes, List<string> path) =>
        path.Count(id => nodes[id].Kind == HintKind.Elite);

    private static int FirstRest(Dictionary<string, HintNode> nodes, List<string> path)
    {
        int at = path.FindIndex(id => nodes[id].Kind == HintKind.Rest);
        return at < 0 ? int.MaxValue : at;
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

    /// <summary>The steps on the route where another way on is a rest site: places to pivot to a fire.</summary>
    private static int RestForks(Dictionary<string, HintNode> nodes, List<string> route)
    {
        int forks = 0;
        for (int i = 0; i + 1 < route.Count; i++)
            if (nodes.TryGetValue(route[i], out HintNode? node) && node.Children.Any(c =>
                    c != route[i + 1] && nodes.TryGetValue(c, out HintNode? other) && other.Kind == HintKind.Rest))
                forks++;
        return forks;
    }

    private static string Words(List<EliteHint> elites, int hp, int maxHp, int most, int forks)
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
        lines.Add(string.Format(ForkLine, forks));
        return string.Join("\n", lines);
    }
}
