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
public sealed record HintResult(IReadOnlyList<EliteHint> Elites, string Words);

/// <summary>
/// Path hints for the map screen: for each elite still reachable it asks whether health is low for it, whether the
/// deck has no answer to several enemies at once, whether a rest site can come first and whether the elite can be
/// walked around, and turns that into a colour for the elite's map point and a few lines of words. No Godot or
/// game code.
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
            HintTint tint = eased == HpBand.Low || (eased == HpBand.Risky && gap) ? HintTint.Red
                : eased == HpBand.Risky || gap ? HintTint.Yellow
                : HintTint.None;
            return new EliteHint(id, rest, WayAround(nodes, entries, id), band, eased, gap, tint);
        }).ToList();
        return new HintResult(elites, Words(elites, hp, maxHp));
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

    private static string Words(List<EliteHint> elites, int hp, int maxHp)
    {
        if (elites.Count == 0) return NoElites;
        List<string> lines = [];
        HpBand band = elites[0].Band;
        if (band == HpBand.Low) lines.Add(string.Format(LowLine, hp, maxHp));
        else if (band == HpBand.Risky) lines.Add(string.Format(RiskyLine, hp, maxHp));
        if (elites[0].DeckGap) lines.Add(GapLine);
        if (lines.Count > 0)
            lines.Add(string.Format(RestLine, elites.Count(e => e.RestBefore), elites.Count));
        int stuck = elites.Count(e => !e.WayAround);
        if (stuck == 1) lines.Add(UnavoidableOne);
        else if (stuck > 1) lines.Add(string.Format(UnavoidableLine, stuck));
        return lines.Count == 0 ? AllClear : string.Join("\n", lines);
    }
}
