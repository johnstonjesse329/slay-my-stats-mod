using System.Globalization;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The "Card suggestions" tip when the pick model made a suggestion (<see cref="Suggestion"/>): the suggestion leads,
/// then the rules' words for the other cards. No Godot or game code, so the probe tests it. Draft wording, for the
/// owner to approve.
/// </summary>
public static class SuggestionWords
{
    private const int MaxNames = 3;

    /// <summary>The tip's text: the bars image (<paramref name="bars"/>, tip markup; null leaves it out) and the card's
    /// title or "Skip"; how often strong runs choose it, in tens (the confidence rounded, 1 to 9); for a card, why: the
    /// rules' words for it if they have any, else the deck cards it links to, else "no link"; then the rules' words
    /// for the other cards, with the "nothing" line left out.</summary>
    /// <param name="cards">What the rules say about each offered card, in the order offered.</param>
    /// <param name="links">The deck cards the suggested card links to, titled, with the keys they share (<see cref="PickModel.Links"/>).</param>
    public static string Lines(Suggestion suggestion, string? bars, IReadOnlyList<CardReasons> cards,
        IReadOnlyList<(string Title, IReadOnlyList<string> Keys)> links)
    {
        bool skip = suggestion.Card < 0 || suggestion.Card >= cards.Count;
        string title = skip ? "Skip" : cards[suggestion.Card].Name;
        int tens = Math.Clamp((int)Math.Round(suggestion.Confidence * 10, MidpointRounding.AwayFromZero), 1, 9);
        List<string> lines =
        [
            bars == null ? title : $"{bars} {title}",
            $"Strong runs {(skip ? "skip" : "take it")} about {tens.ToString(CultureInfo.InvariantCulture)} in 10 times here.",
        ];
        if (!skip) lines.Add(Why(cards[suggestion.Card], links));

        IEnumerable<CardReasons> others = cards.Where((_, i) => i != suggestion.Card);
        lines.AddRange(PickReasons.Words(others).Split('\n').Where(l => l != PickReasons.Nothing));
        return string.Join("\n", lines);
    }

    private static string Why(CardReasons card, IReadOnlyList<(string Title, IReadOnlyList<string> Keys)> links)
    {
        if (PickReasons.LineText(card) is { Length: > 0 } words) return words;
        if (links.Count == 0) return "Often taken by strong runs; no link to your deck yet.";
        string cards = string.Join(", ", links.Select(l => l.Title).Distinct().Take(MaxNames));
        string keys = string.Join(", ", links.SelectMany(l => l.Keys).Distinct().Take(MaxNames));
        return $"Works with your {cards}: {keys}.";
    }
}
