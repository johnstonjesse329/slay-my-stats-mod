using System.Globalization;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The "Card suggestions" tip when the pick model made a suggestion (<see cref="Suggestion"/>): one sentence on top,
/// then one row per option (every offered card, and Skip), the suggestion first. No Godot or game code, so the probe
/// tests it.
/// </summary>
public static class SuggestionWords
{
    private const int MaxNames = 3;

    /// <summary>The tip's text. Top line: "No clear pick here." for a 1-bar suggestion, else how often winning runs took
    /// the card (or skipped), in tens (the confidence rounded, 1 to 9). Then a row per option: the suggestion, the
    /// other cards in the order offered, then Skip (first when Skip is the suggestion). A row is the bars image, the name
    /// and, when there is one, ": why". An option's bars come from its own chance by the suggestion's tier rule
    /// (<see cref="PickMarks.TierBars"/>), never above the suggested row's and, for Skip, at most
    /// <see cref="PickMarks.MaxSkipBars"/>. A card the rules mark too late, or a barred one, gets empty bars (the image with none lit).</summary>
    /// <param name="barsMarkup">Bars count (0 to 3) to the tip markup for that image; null leaves the image out.</param>
    /// <param name="cards">What the rules say about each offered card, in the order offered.</param>
    /// <param name="links">The deck cards the suggested card links to, titled, with the keys they share (<see cref="PickModel.Links"/>).</param>
    /// <param name="barred">Offered indexes that can never be the suggestion (<see cref="CardJudge.Barred"/>): the row is the
    /// name and the rules' words, with empty bars.</param>
    /// <summary>The Skip row's name, and the name it takes when the screen has Pael's Wing's Sacrifice button.</summary>
    public const string Skip = "Skip", Sacrifice = "Sacrifice";

    /// <summary>Bars markup that draws none: no suggestion shows confidence bars.</summary>
    public static readonly Func<int, string?> NoBars = static _ => null;

    /// <summary>The tip over a bot pick, on every screen the bot covers: the picked option's name on its own line, and nothing else (no other option, no Skip row unless
    /// Skip is the pick, no reason, no bars, no words about who picked).</summary>
    public static string BotPick(string name) => Row(NoBars, 0, $"[gold]{name}[/gold]", null);

    /// <summary>The tip over a bot pick on a card screen: the picked card's name, or the Skip row when the bot would skip.</summary>
    /// <param name="pick">Index of the card the bot would take, or -1 (or out of range) for Skip.</param>
    public static string BotCard(int pick, IReadOnlyList<CardReasons> cards, string skipName = Skip) =>
        pick < 0 || pick >= cards.Count ? Row(NoBars, 0, skipName, null) : BotPick(cards[pick].Name);

    /// <summary>Whether a pick's title can be shown: a blank one would draw an empty box.</summary>
    public static bool Named(string? title) => !string.IsNullOrWhiteSpace(title);

    /// <summary>The body of a bot pick's tip, the one place both card and non-card picks go through: a pick of a named item (relic, potion, card removal) is that name,
    /// never a card's title or the Skip row; a card pick is the card's name or the Skip row. Null when the item has no name to show (the caller must not offer it).</summary>
    public static string? BotBody(string? item, int card, IReadOnlyList<CardReasons> cards, string skipName = Skip) =>
        item != null ? Named(item) ? BotPick(item) : null : BotCard(card, cards, skipName);

    public static string Lines(Suggestion suggestion, Func<int, string?> barsMarkup, IReadOnlyList<CardReasons> cards,
        IReadOnlyList<(string Title, IReadOnlyList<string> Keys)> links, IReadOnlySet<int>? barred = null, string skipName = Skip)
    {
        bool skip = suggestion.Card < 0 || suggestion.Card >= cards.Count;
        int tens = Math.Clamp((int)Math.Round(suggestion.Confidence * 10, MidpointRounding.AwayFromZero), 1, 9);
        string n = tens.ToString(CultureInfo.InvariantCulture);
        // The mimic's own words (a local test option, see Mimic): it names the bot, not winning runs.
        string top = suggestion.Path == Mimic.PathMimic
            ? skip ? "The bot would skip here." : $"The bot would take {cards[suggestion.Card].Name} here."
            : suggestion.Bars <= 1 ? "No clear pick here."
            : skip ? $"Winning runs skipped about {n} in 10 with a deck like yours."
            : $"Winning runs took {cards[suggestion.Card].Name} about {n} in 10 with a deck like yours.";

        // A rules-led suggestion has no share of winning runs to quote: its row carries the rules' reason.
        List<string> lines = suggestion.RulesLed ? [] : [top];
        string SkipRow() => Row(barsMarkup, skip ? suggestion.Bars : OwnBars(suggestion, suggestion.Skip, PickMarks.MaxSkipBars),
            skipName, null);
        if (skip) lines.Add(SkipRow());
        else lines.Add(CardRow(suggestion, barsMarkup, cards[suggestion.Card], suggestion.Bars, Why(cards[suggestion.Card], barred?.Contains(suggestion.Card) == true ? [] : links),
            barred?.Contains(suggestion.Card) == true));
        for (int i = 0; i < cards.Count; i++)
        {
            if (i == suggestion.Card) continue;
            double chance = i < suggestion.Take.Count ? suggestion.Take[i] : 0;
            lines.Add(CardRow(suggestion, barsMarkup, cards[i], suggestion.RulesLed && cards[i].Green ? PickMarks.RulesBars : OwnBars(suggestion, chance, 3), PickReasons.LineText(cards[i]),
                barred?.Contains(i) == true));
        }
        if (!skip) lines.Add(SkipRow());
        return string.Join("\n", lines);
    }

    /// <summary>The tip on a card grid (<see cref="GridCall"/>): one row per offered card, no sentence or heading. The
    /// scored cards come first by take chance, highest first (ties in the order offered), then the 0-bar cards in the
    /// order offered. A row is the bars image, the name and, when there is one, ": why" (the rules' reason).</summary>
    /// <param name="barsMarkup">Bars count (0 to 3) to the tip markup for that image; null leaves the image out.</param>
    /// <param name="cards">What the rules say about each offered card, in the order offered.</param>
    public static string GridLines(GridCall call, Func<int, string?> barsMarkup, IReadOnlyList<CardReasons> cards)
    {
        IEnumerable<int> all = Enumerable.Range(0, cards.Count);
        IEnumerable<int> order = all.Where(i => call.Bars[i] > 0).OrderByDescending(i => call.Take[i]).ThenBy(i => i)
            .Concat(all.Where(i => call.Bars[i] == 0));
        return string.Join("\n", order.Select(i => CardRow(barsMarkup, cards[i], call.Bars[i])));
    }

    /// <summary>The shop's tip (<see cref="PickMarks.ShopValues"/>): the cards the gold limit kept first, by take chance (ties in the
    /// order offered), each with its 1 or 2 bars, then the other cards that have a reason line, with 0 bars. A card the rules say nothing
    /// about has no row. A reason line is the same text as without bars.</summary>
    public static string ShopLines(GridCall call, Func<int, string?> barsMarkup, IReadOnlyList<CardReasons> cards)
    {
        IEnumerable<int> all = Enumerable.Range(0, cards.Count);
        IEnumerable<int> order = all.Where(i => call.Bars[i] > 0).OrderByDescending(i => call.Take[i]).ThenBy(i => i)
            .Concat(all.Where(i => call.Bars[i] == 0 && PickReasons.LineText(cards[i]) is { Length: > 0 }));
        return string.Join("\n", order.Select(i => CardRow(barsMarkup, cards[i], call.Bars[i])));
    }

    private static string CardRow(Func<int, string?> barsMarkup, CardReasons card, int bars) =>
        Row(barsMarkup, bars, $"[gold]{card.Name}[/gold]", PickReasons.LineText(card));

    private static int OwnBars(Suggestion suggestion, double chance, int cap) =>
        Math.Min(Math.Min(PickMarks.TierBars(chance, suggestion.Likely), cap), suggestion.Bars);

    private static string CardRow(Suggestion suggestion, Func<int, string?> barsMarkup, CardReasons card, int bars, string? why,
        bool barred) =>
        Row(barsMarkup, card.State == PickState.TooLate || barred ? 0 : bars, $"[gold]{card.Name}[/gold]", why);

    private static string Row(Func<int, string?> barsMarkup, int bars, string name, string? why)
    {
        string? image = barsMarkup(bars);
        string text = why is { Length: > 0 } ? $"{name}: {why}" : name;
        return image == null ? text : $"{image} {text}";
    }

    private static string? Why(CardReasons card, IReadOnlyList<(string Title, IReadOnlyList<string> Keys)> links)
    {
        if (PickReasons.LineText(card) is { Length: > 0 } words) return words;
        if (links.Count == 0) return null;
        string cards = string.Join(", ", links.Select(l => l.Title).Distinct().Take(MaxNames));
        // A key is the table's raw word, e.g. "power:Doom"; show it without the prefix, once.
        string keys = string.Join(", ", links.SelectMany(l => l.Keys)
            .Select(k => k.StartsWith("power:", StringComparison.Ordinal) ? k["power:".Length..] : k)
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxNames));
        return $"Works with your {cards}: {keys}.";
    }
}
