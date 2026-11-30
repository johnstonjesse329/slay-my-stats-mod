using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The cards that solve a deck gap (data/solves.json, built into the .dll): lasting damage, lasting Block, energy,
/// card draw, and Stars for the Regent. A card solves a gap only while the deck has no card from that list. Relics
/// aren't looked at, and Frost cards count without checking for a free Orb slot. No Godot or game code.
/// </summary>
public sealed class SolveLists
{
    /// <summary>The gaps, in the order their reasons are said.</summary>
    public static readonly IReadOnlyList<string> Gaps = ["damage", "block", "energy", "draw", "stars"];

    private readonly Dictionary<string, HashSet<string>> _lists;

    private SolveLists(Dictionary<string, HashSet<string>> lists) => _lists = lists;

    public int Count(string gap) => _lists.TryGetValue(gap, out var cards) ? cards.Count : 0;

    /// <summary>Null when the bytes aren't a version 1 file with every list.</summary>
    public static SolveLists? Parse(byte[]? json)
    {
        if (json == null) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("v", out JsonElement v) || v.GetInt32() != 1) return null;
            Dictionary<string, HashSet<string>> lists = [];
            foreach (string gap in Gaps)
                lists[gap] = root.GetProperty(gap).EnumerateArray().Select(e => e.GetString()!).ToHashSet();
            return new SolveLists(lists);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>The gaps this card would solve for this deck.</summary>
    /// <param name="character">"REGENT" or "CHARACTER.REGENT". Stars are only the Regent's.</param>
    public IReadOnlyList<string> Solved(string character, string card, IEnumerable<string> deck)
    {
        HashSet<string> have = deck.ToHashSet();
        bool regent = character == "REGENT" || character.EndsWith(".REGENT", StringComparison.Ordinal);
        return Gaps.Where(gap => (gap != "stars" || regent) && _lists[gap].Contains(card) && !have.Overlaps(_lists[gap]))
            .ToList();
    }
}

/// <summary>Why an offered card might be picked: the deck's cards and relics it links with, and the gaps it solves.</summary>
public sealed record CardReasons(string Name, IReadOnlyList<string> With, IReadOnlyList<string> Solves)
{
    public int Count => With.Count + Solves.Count;
}

/// <summary>The words of the card suggestions tip: one line for each offered card that has a reason.</summary>
public static class PickReasons
{
    /// <summary>Things nearly every deck has, so sharing one is no reason to pick a card.</summary>
    public static readonly IReadOnlySet<string> NotALink =
        new HashSet<string> { "attacks", "power:Vigor", "zero-cost", "zero-cost attacks", "stretch" };

    private const int MaxNames = 3;

    // Draft wording, for the owner to approve.
    public const string TipTitle = "Card suggestions";
    public const string Nothing = "Nothing here synergizes with your deck.";
    private static readonly Dictionary<string, string> Solve = new()
    {
        ["damage"] = "solves a damage scaling issue",
        ["block"] = "solves a Block scaling issue",
        ["energy"] = "solves an energy issue",
        ["draw"] = "solves a card draw issue",
        ["stars"] = "solves a Stars issue",
    };

    /// <summary>The deck's cards and relics an item links with: what feeds it first, then what it feeds.</summary>
    public static IReadOnlyList<string> With(Synergy? links) => links == null
        ? []
        : links.Wants.Concat(links.Gives).SelectMany(l => l.Names).Distinct().ToList();

    /// <summary>The card with the most reasons comes first; a card with none gets no line.</summary>
    public static string Words(IEnumerable<CardReasons> offered)
    {
        List<string> lines = offered.Where(c => c.Count > 0).OrderByDescending(c => c.Count).Select(Line).ToList();
        return lines.Count == 0 ? Nothing : string.Join("\n", lines);
    }

    private static string Line(CardReasons card)
    {
        List<string> parts = [];
        if (card.With.Count > 0)
            parts.Add("synergizes with " + string.Join(", ", card.With.Take(MaxNames)) +
                      (card.With.Count > MaxNames ? $" +{card.With.Count - MaxNames}" : ""));
        parts.AddRange(card.Solves.Select(gap => Solve[gap]));
        return $"[gold]{card.Name}[/gold]: {string.Join("; ", parts)}";
    }
}
