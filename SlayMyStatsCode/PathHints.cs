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
/// <param name="RestBefore">A rest site comes before it on at least one path from here (the tip's "have a rest site
/// before them" count).</param>
/// <param name="RestFree">At least one path from here reaches it with no rest site before it. Only such an elite is
/// outlined: <paramref name="Tint"/> is the colour of <paramref name="Band"/> then, and none when every path rests first.</param>
/// <param name="Band">From health now; no rest site eases it.</param>
public sealed record EliteHint(string Id, bool RestBefore, bool RestFree, bool WayAround, HpBand Band, bool DeckGap,
    HintTint Tint);

/// <summary>The elites ahead with their colours, and the words for the tip.</summary>
/// <param name="MostElites">The most elites on any one route from here to the boss (0 when none are ahead).</param>
/// <param name="Route">The aggressive (red) route, the one with that many elites, as node ids in order: the current
/// node first when the player stands on one, then each step ahead down to the boss. Empty when the map has no route,
/// and when it is the same as <paramref name="ModerateRoute"/> (only the green one is drawn then). Each neighbouring
/// pair is a map edge.</param>
/// <param name="ModerateElites">The elites on the moderate route.</param>
/// <param name="ModerateRests">The rest sites on the moderate route.</param>
/// <param name="ModerateRoute">The moderate (green) route, laid out as <paramref name="Route"/> is: the route with
/// the most elites that is not dangerous (see <see cref="PathHints.Step"/>), always given when the map has a route.</param>
/// <param name="RestForks">The steps on the red route where another way on is a rest site.</param>
/// <param name="ShopRoute">The way to the nearest shop, laid out as <paramref name="Route"/> is and ending at the
/// shop. From <see cref="PathHints.TwoShopGold"/> it runs through 2 shops when a safe way does, ending at the second.
/// Below <see cref="PathHints.ShopGold"/> it is empty, except in act 3, where it is a safe way to a last shop (one with
/// no shop after it) if there is one. Empty when no shop is still ahead.</param>
/// <param name="ShopElites">The elites on the way to the shop.</param>
/// <param name="ShopRests">The rest sites on the way to the shop.</param>
/// <param name="ShopRisky">True when a step on the way to the shop is dangerous (<see cref="PathHints.Step"/>).</param>
public sealed record HintResult(IReadOnlyList<EliteHint> Elites, string Words, int MostElites,
    IReadOnlyList<string> Route, int ModerateElites, int ModerateRests, IReadOnlyList<string> ModerateRoute,
    int RestForks, IReadOnlyList<string> ShopRoute, int ShopElites = 0, int ShopRests = 0, bool ShopRisky = false);

/// <summary>
/// Path hints for the map screen: for each elite still reachable it asks whether health is low for it, whether the
/// deck has no answer to several enemies at once, whether a rest site can come first and whether the elite can be
/// walked around, and turns that into a colour for the elite's map point (from health alone, and only for an elite
/// some path reaches with no rest site before it) and a few lines of
/// words. It also finds the aggressive route (the most elites) and the moderate one (the most elites that is not
/// dangerous). No Godot or game code.
/// </summary>
public static class PathHints
{
    // Draft numbers: below Low is under this share of max health; Risky runs up to the
    // next share, which is higher from Ascension 8.
    public static double LowBelow => Advice.Number("PathHints.LowBelow");
    public static double RiskyBelow => Advice.Number("PathHints.RiskyBelow");
    public static double RiskyBelowHard => Advice.Number("PathHints.RiskyBelowHard");
    public static int HardAscension => Advice.Int("PathHints.HardAscension");

    /// <summary>Act 1 relics that answer a group of enemies like a card that hits them all.</summary>
    public static IReadOnlyList<string> MultiRelics => Advice.Array("PathHints.MultiRelics");

    // Draft wording.
    public static string TipTitle => Advice.Line("PathHints.TipTitle");
    public static string LowLine => Advice.Line("PathHints.LowLine");
    public static string RiskyLine => Advice.Line("PathHints.RiskyLine");
    public static string GapLine => Advice.Line("PathHints.GapLine");
    public static string RestLine => Advice.Line("PathHints.RestLine");
    public static string UnavoidableLine => Advice.Line("PathHints.UnavoidableLine");
    public static string UnavoidableOne => Advice.Line("PathHints.UnavoidableOne");
    public static string MostLine => Advice.Line("PathHints.MostLine");
    public static string ForkLine => Advice.Line("PathHints.ForkLine");

    /// <summary>Said in place of the red and green lines when the route
    /// with the most elites is also the moderate one: only green is drawn then, so no red route is named.</summary>
    public static string OneRouteLine => Advice.Line("PathHints.OneRouteLine");
    public static string OneRouteForkLine => Advice.Line("PathHints.OneRouteForkLine");
    public static string ModerateLine => Advice.Line("PathHints.ModerateLine");
    /// <summary>How a route line ends: risky when a step on it is dangerous (<see cref="Step"/>: two elites with no
    /// rest site between, or low health and an elite before any rest site), else safe.</summary>
    public const string Safe = "safe";
    public const string Risky = "risky";
    private static string Safety(bool risky) => risky ? Risky : Safe;

    /// <summary>The game's own numbers (UnknownMapPointOdds): a mystery room is a fight 1 time in 10, and each
    /// mystery room that isn't one adds as much again to the next.</summary>
    public static double MysteryFight => Advice.Number("PathHints.MysteryFight");
    public static double MysteryStep => Advice.Number("PathHints.MysteryStep");
    public static string NoElites => Advice.Line("PathHints.NoElites");

    /// <summary>At this much gold or more the hints point to a shop.</summary>
    public static int ShopGold => Advice.Int("PathHints.ShopGold");

    /// <summary>What a Foul Potion thrown at the merchant gives: the game's FoulPotion gives GoldVar(100)
    /// (FoulPotion.cs, Core/Models/Potions; ).</summary>
    public static int FoulPotionGold => Advice.Int("PathHints.FoulPotionGold");
    public const string FoulPotionId = "POTION.FOUL_POTION";

    /// <summary>The gold to plan a shop route with: what the player holds plus every held Foul Potion.</summary>
    public static int PlanningGold(int gold, IEnumerable<string> potionIds) =>
        gold + FoulPotionGold * potionIds.Count(id => id == FoulPotionId);

    /// <summary>Draft wording. The way to the shop is drawn gold.</summary>
    public static string ShopLine => Advice.Line("PathHints.ShopLine");
    public static string ShopNext => Advice.Line("PathHints.ShopNext");
    public static string AllClear => Advice.Line("PathHints.AllClear");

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
    /// <param name="shopVisited">True when the run has already visited a shop (any act); on the moderate route the first shop is free before any visit.</param>
    /// <param name="travelable">The nodes the game lets the player travel to now (the whole next row under Winged Boots); null for the current node's children.</param>
    /// <param name="mysteryFight">The chance the next mystery room is a fight, as the run holds it now; null reads the file's <see cref="MysteryFight"/>.</param>
    public static HintResult Compute(int act, int ascension, int hp, int maxHp, IEnumerable<string> deck,
        IEnumerable<string> relics, IReadOnlySet<string> multi, HintGraph graph, string? current,
        double? mysteryFight = null, int gold = 0, bool shopVisited = false, IReadOnlyList<string>? travelable = null)
    {
        Dictionary<string, HintNode> nodes = graph.Nodes.GroupBy(n => n.Id).ToDictionary(g => g.Key, g => g.First());
        // The nodes the game lets the player travel to now (the whole next row under Winged Boots); without it, the current node's children.
        List<string> entries = travelable != null ? travelable.ToList()
            : current != null && nodes.TryGetValue(current, out HintNode? here)
            ? here.Children.ToList()
            : graph.Starts.ToList();
        entries = entries.Where(nodes.ContainsKey).ToList();

        // Walk every path from here, remembering whether a rest site came first, and whether some path got there without one.
        HashSet<(string Id, bool Rested)> seen = [];
        Queue<(string Id, bool Rested)> queue = new(entries.Select(e => (e, false)));
        Dictionary<string, bool> restBefore = [], restFree = [];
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
                restFree[id] = restFree.GetValueOrDefault(id) || !rested;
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
            // Health alone colours an elite, and only one that a path reaches with no rest site before it; a deck gap
            // is only a line of words.
            bool free = restFree[id];
            HintTint tint = !free ? HintTint.None
                : band == HpBand.Low ? HintTint.Red : band == HpBand.Risky ? HintTint.Yellow : HintTint.None;
            return new EliteHint(id, restBefore[id], free, WayAround(nodes, entries, id), band, gap, tint);
        }).ToList();
        (int most, int mostRests, List<string> path) = BestRoute(nodes, entries);
        List<string> Whole(List<string> ahead) => current != null && nodes.ContainsKey(current) && ahead.Count > 0
            ? [current, .. ahead]
            : ahead;
        bool onShop = current != null && nodes.TryGetValue(current, out HintNode? stand) && stand.Kind == HintKind.Shop;
        var moderate = ModerateRoute(nodes, entries, band, mysteryFight ?? MysteryFight, gold, onShop, shopVisited || onShop);
        // The aggressive route is drawn only where it differs from the moderate one.
        bool oneRoute = path.SequenceEqual(moderate.Path);
        List<string> route = oneRoute ? [] : Whole(path);
        int forks = RestForks(nodes, Whole(path));
        string words = Words(elites, hp, maxHp, most, forks, mostRests, IsDangerous(nodes, path, band), oneRoute);
        if (elites.Count > 0 && !oneRoute)
            words += "\n" + string.Format(ModerateLine, moderate.Elites, moderate.Rests,
                Safety(IsDangerous(nodes, moderate.Path, band)));
        List<string> shop = [];
        string shopLine = ShopLine;
        if (gold >= TwoShopGold && TwoShopRoute(nodes, entries, band, moderate.Path) is { } two)
            (shop, shopLine) = (two, TwoShopLine);
        else if (gold >= ShopGold) shop = ShopRoute(nodes, entries, band, moderate.Path, gold);
        else if (act >= 3 && LastShopRoute(nodes, entries, band, moderate.Path) is { } last)
            (shop, shopLine) = (last, LastShopLine);
        int shopElites = shop.Count(id => nodes[id].Kind == HintKind.Elite);
        int shopRests = shop.Count(id => nodes[id].Kind == HintKind.Rest);
        bool shopRisky = IsDangerous(nodes, shop, band);
        if (shop.Count == 1) words += "\n" + string.Format(ShopNext, gold);
        else if (shop.Count > 0)
            words += "\n" + string.Format(shopLine, gold, shop.Count, shopElites, shopRests, Safety(shopRisky));
        return new HintResult(elites, words, most, route, moderate.Elites, moderate.Rests, Whole(moderate.Path),
            forks, Whole(shop), shopElites, shopRests, shopRisky);
    }

    /// <summary>At this much gold or more the hints prefer a way through 2 shops, if one is not dangerous.</summary>
    public static int TwoShopGold => Advice.Int("PathHints.TwoShopGold");

    /// <summary>Draft wording.</summary>
    public static string TwoShopLine => Advice.Line("PathHints.TwoShopLine");
    public static string LastShopLine => Advice.Line("PathHints.LastShopLine");

    /// <summary>A way from an entry point through 2 shops, ending at the second; null when every such way is
    /// dangerous (<see cref="Step"/>) or no 2 shops lie on one way.</summary>
    private static List<string>? TwoShopRoute(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
        IReadOnlyList<string> eliteRoute) =>
        SafeWay(nodes, entries, band, eliteRoute, (id, shops) => shops == 2);

    /// <summary>In act 3 below <see cref="ShopGold"/>: a way to a last shop, one with no shop after it, so the gold
    /// picked up on the way gets spent before the boss. Null when every such way is dangerous or no shop is left ahead.</summary>
    private static List<string>? LastShopRoute(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
        IReadOnlyList<string> eliteRoute)
    {
        Dictionary<string, bool> shopAfter = [];
        bool ShopAfter(string id)
        {
            if (shopAfter.TryGetValue(id, out bool known)) return known;
            shopAfter[id] = false; // a loop in a map that should have none ends here
            return shopAfter[id] = nodes[id].Children.Where(nodes.ContainsKey)
                .Any(c => nodes[c].Kind == HintKind.Shop || ShopAfter(c));
        }
        return SafeWay(nodes, entries, band, eliteRoute,
            (id, _) => nodes[id].Kind == HintKind.Shop && !ShopAfter(id));
    }

    /// <summary>Every way from an entry point to the first point where <paramref name="end"/> holds (given the point
    /// and the shops so far, that point included), the dangerous ones left out; of the rest, the one that follows
    /// <paramref name="eliteRoute"/> the longest from the start, then the fewest steps, then fewer elites, then fewer
    /// fights. Null when none is left.</summary>
    private static List<string>? SafeWay(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
        IReadOnlyList<string> eliteRoute, Func<string, int, bool> end)
    {
        List<List<string>> ways = [];
        List<string> trail = [];
        void Walk(string id, int shops)
        {
            if (!nodes.TryGetValue(id, out HintNode? node) || trail.Contains(id)) return;
            trail.Add(id);
            shops += node.Kind == HintKind.Shop ? 1 : 0;
            if (end(id, shops)) ways.Add([.. trail]);
            else foreach (string child in node.Children) Walk(child, shops);
            trail.RemoveAt(trail.Count - 1);
        }
        foreach (string entry in entries) Walk(entry, 0);
        int Shared(List<string> way)
        {
            int n = 0;
            while (n < way.Count && n < eliteRoute.Count && way[n] == eliteRoute[n]) n++;
            return n;
        }
        int Count(List<string> way, HintKind kind) => way.Count(id => nodes[id].Kind == kind);
        return ways.Where(w => !IsDangerous(nodes, w, band))
            .OrderByDescending(Shared).ThenBy(w => w.Count)
            .ThenBy(w => Count(w, HintKind.Elite)).ThenBy(w => Count(w, HintKind.Fight))
            .FirstOrDefault();
    }

    /// <summary>How many steps farther than the nearest shop a shop may be and still be picked, when the way to it
    /// stays on the moderate route.</summary>
    public static int ShopSlack => Advice.Int("PathHints.ShopSlack");

    /// <summary>The way from one of the entry points to a shop. Candidates are the ways to a first shop at most
    /// <see cref="ShopSlack"/> steps farther than the nearest one, dangerous ways left out. Among them: the one that follows <paramref name="eliteRoute"/> (the moderate route) the longest from the start, then
    /// the fewest steps, then fewer elites, then fewer fights, then the first found. When every way within that reach is
    /// dangerous, a shop farther on that is not; when every shop ahead is only reachable by a dangerous way (2026-12-02:
    /// the filter hid the last shops before the boss), the shortest way to the nearest shop is shown anyway. Empty only
    /// when no shop is left ahead.</summary>
    private static List<string> ShopRoute(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
        IReadOnlyList<string> eliteRoute, int gold)
    {
        List<string> first = FirstShopRoute(nodes, entries, band, eliteRoute);
        return gold >= ShopSpendGold || first.Count == 0 ? first : PastCloseShop(nodes, entries, band, eliteRoute, first);
    }

    // Draft numbers: below this much
    // gold, a first shop with another shop at most this many steps after it is skipped for the later one.
    public static int ShopSpendGold => Advice.Int("PathHints.ShopSpendGold");

    /// <summary>With no gold at all, a shop at most this many steps from the player's point costs a fight on the moderate
    /// route, shop visited or not (steps are counted along the route, the first point ahead being step 1).</summary>
    public static int BrokeShopFloors => Advice.Int("PathHints.BrokeShopFloors");

    /// <summary>On the moderate route each shop needs this much planning gold: the nth shop on the route is free from
    /// n times it; <see cref="ShopSpendGold"/> stays the gold route's number.</summary>
    public static int ShopPairGold => Advice.Int("PathHints.ShopPairGold");

    public static int ShopPairSteps => Advice.Int("PathHints.ShopPairSteps");

    /// <summary>Below <see cref="ShopSpendGold"/>, when another shop is at most <see cref="ShopPairSteps"/> steps after the
    /// first one: the way to the nearest such shop, one that skips the first shop and is not dangerous if there is one,
    /// else one through it that is not dangerous. Otherwise the way to the first shop, unchanged.</summary>
    private static List<string> PastCloseShop(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
        IReadOnlyList<string> eliteRoute, List<string> first)
    {
        string shop = first[^1];
        // The nearest shop after the first one, breadth first.
        Dictionary<string, int> dist = new() { [shop] = 0 };
        Queue<string> queue = new([shop]);
        string? later = null;
        while (queue.Count > 0 && later == null)
        {
            string id = queue.Dequeue();
            if (dist[id] >= ShopPairSteps) continue;
            foreach (string child in nodes[id].Children)
            {
                if (!nodes.ContainsKey(child) || dist.ContainsKey(child)) continue;
                dist[child] = dist[id] + 1;
                if (nodes[child].Kind == HintKind.Shop) { later = child; break; }
                queue.Enqueue(child);
            }
        }
        if (later == null) return first;

        // Every way from an entry point to that shop, shops on the way allowed.
        List<List<string>> ways = [];
        List<string> trail = [];
        void Walk(string id)
        {
            if (!nodes.TryGetValue(id, out HintNode? node) || trail.Contains(id)) return;
            trail.Add(id);
            if (id == later) ways.Add([.. trail]);
            else foreach (string child in node.Children) Walk(child);
            trail.RemoveAt(trail.Count - 1);
        }
        foreach (string entry in entries) Walk(entry);
        List<List<string>> safe = ways.Where(w => !IsDangerous(nodes, w, band)).ToList();
        int Shared(List<string> way)
        {
            int n = 0;
            while (n < way.Count && n < eliteRoute.Count && way[n] == eliteRoute[n]) n++;
            return n;
        }
        List<string>? Pick(IEnumerable<List<string>> from) => from.OrderByDescending(Shared).ThenBy(w => w.Count).FirstOrDefault();
        return Pick(safe.Where(w => !w.Contains(shop))) ?? Pick(safe) ?? first;
    }

    private static List<string> FirstShopRoute(Dictionary<string, HintNode> nodes, List<string> entries, HpBand band,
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

        bool Dangerous(List<string> way) => IsDangerous(nodes, way, band);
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

    /// <summary>One step of the danger check, shared by the moderate route and the shop way: walking onto a point of
    /// this <paramref name="kind"/>, a rest site clears the elites since the last rest, and an elite is dangerous when
    /// another elite came since the last rest site, or when health is <see cref="HpBand.Low"/> and no rest site has
    /// come yet on the way. Updates the two flags and returns whether this point is dangerous.</summary>
    internal static bool Step(HintKind kind, HpBand band, ref bool rested, ref bool eliteSinceRest)
    {
        if (kind == HintKind.Rest) { rested = true; eliteSinceRest = false; return false; }
        if (kind != HintKind.Elite) return false;
        bool danger = eliteSinceRest || (band == HpBand.Low && !rested);
        eliteSinceRest = true;
        return danger;
    }

    /// <summary>True when any step of the way is dangerous (<see cref="Step"/>).</summary>
    private static bool IsDangerous(Dictionary<string, HintNode> nodes, List<string> way, HpBand band)
    {
        bool rested = false, eliteSinceRest = false;
        foreach (string id in way)
            if (Step(nodes[id].Kind, band, ref rested, ref eliteSinceRest)) return true;
        return false;
    }

    private sealed record Tail(int Danger, int Elites, int Rests, double Fights, List<string> Path);

    /// <summary>The route from one of the entry points to the end of the map with the most elites among those that are
    /// not dangerous (<see cref="Step"/>), ties going to more rest sites, then to fewer expected fights, then to the
    /// first found. An enemy or elite counts 1 fight (the boss is on every route); a mystery room counts its chance of
    /// being a fight, which starts at <paramref name="mysteryFight"/> and goes up by <see cref="MysteryStep"/> for each
    /// mystery room already on the route. Each shop on the route needs <see cref="ShopPairGold"/> of
    /// <paramref name="gold"/> (planning gold): the nth shop is free from n times that, and a shop the gold does not cover
    /// costs 1 fight like an enemy. The shop the player stands on (<paramref name="onShop"/>) counts as the first.
    /// Exceptions: before any shop visit this run (<paramref name="visited"/> false) the first shop on the route is free
    /// whatever the gold; at 0 gold a shop within <see cref="BrokeShopFloors"/> steps of the player costs 1 regardless.
    /// When every route is dangerous: the fewest dangerous elites, then the fewest elites, then the same ties. Worked out
    /// once per point, danger state, mystery rooms passed, shops on the route so far (capped at what the gold can buy)
    /// and steps from the player (at 0 gold), so the many routes of a map are not walked one by one.</summary>
    private static (int Elites, int Rests, List<string> Path) ModerateRoute(Dictionary<string, HintNode> nodes,
        List<string> entries, HpBand band, double mysteryFight, int gold, bool onShop, bool visited)
    {
        Dictionary<(string, bool, bool, int, bool, int, int), Tail?> memo = [];
        HashSet<string> open = [];
        int pairGold = Math.Max(1, ShopPairGold), floors = BrokeShopFloors;
        // Shops on the route so far, capped where the gold can no longer cover the next one.
        int cap = Math.Max(0, gold) / pairGold + 1;
        bool penniless = gold <= 0;

        static bool Better(Tail a, Tail b, bool free)
        {
            if (!free && a.Danger != b.Danger) return a.Danger < b.Danger;
            if (a.Elites != b.Elites) return free ? a.Elites > b.Elites : a.Elites < b.Elites;
            if (a.Rests != b.Rests) return a.Rests > b.Rests;
            return a.Fights < b.Fights - 1e-9;
        }

        // free: only routes with no dangerous step. mysteries: the mystery rooms passed on the way to this point.
        Tail? From(string id, bool rested, bool since, int mysteries, bool free, int shops, int depth)
        {
            var key = (id, rested, since, mysteries, free, shops, depth);
            if (memo.TryGetValue(key, out Tail? known)) return known;
            HintNode node = nodes[id];
            bool danger = Step(node.Kind, band, ref rested, ref since);
            if (danger && free) return memo[key] = null;
            bool mystery = node.Kind == HintKind.Unknown;
            // Odds below zero mean the run never rolls a fight there.
            double cost = node.Kind is HintKind.Elite or HintKind.Fight ? 1
                : mystery && mysteryFight >= 0 ? Math.Min(1, mysteryFight + MysteryStep * mysteries)
                : 0;
            // A shop the gold does not cover costs a fight like an enemy.
            bool shop = node.Kind == HintKind.Shop;
            if (shop && (penniless && depth <= floors || (shops + 1) * pairGold > gold && (visited || shops > 0))) cost = 1;
            int childDepth = penniless ? Math.Min(depth + 1, floors + 1) : 0;
            int childShops = Math.Min(cap, shops + (shop ? 1 : 0));
            Tail? best = null;
            // A point already being worked out is a loop in a map that should have none; don't follow it.
            if (open.Add(id))
            {
                foreach (string child in node.Children.Where(nodes.ContainsKey))
                {
                    Tail? way = From(child, rested, since, mysteries + (mystery ? 1 : 0), free, childShops, childDepth);
                    if (way != null && (best == null || Better(way, best, free))) best = way;
                }
                open.Remove(id);
            }
            // Every way on is dangerous: no danger-free route runs through this point.
            if (best == null && free && node.Children.Any(nodes.ContainsKey) && !open.Contains(id)) return memo[key] = null;
            Tail tail = best ?? new Tail(0, 0, 0, 0, []);
            return memo[key] = new Tail(tail.Danger + (danger ? 1 : 0), tail.Elites + (node.Kind == HintKind.Elite ? 1 : 0),
                tail.Rests + (node.Kind == HintKind.Rest ? 1 : 0), tail.Fights + cost, [id, .. tail.Path]);
        }

        foreach (bool free in new[] { true, false })
        {
            Tail? top = null;
            foreach (string entry in entries)
            {
                Tail? way = From(entry, false, false, 0, free, onShop ? Math.Min(cap, 1) : 0, penniless ? 1 : 0);
                if (way != null && (top == null || Better(way, top, free))) top = way;
            }
            if (top != null) return (top.Elites, top.Rests, top.Path);
        }
        return (0, 0, []);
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
    /// with the same elites and rest sites the one that rests sooner wins.</summary>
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

    private static string Words(List<EliteHint> elites, int hp, int maxHp, int most, int forks, int mostRests,
        bool mostRisky, bool oneRoute)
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
        lines.Add(string.Format(oneRoute ? OneRouteLine : MostLine, most, mostRests, Safety(mostRisky)));
        lines.Add(string.Format(oneRoute ? OneRouteForkLine : ForkLine, forks));
        return string.Join("\n", lines);
    }
}
