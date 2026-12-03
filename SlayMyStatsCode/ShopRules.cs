namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One card of the deck as the shop's removal advice reads it. No Godot or game code.</summary>
/// <param name="Id">The card's id as the mod compares ids (CARD.STRIKE_IRONCLAD).</param>
/// <param name="Title">The card's title, as the tip shows it.</param>
/// <param name="IsCurse">The card's type is Curse (never Quest or Status).</param>
/// <param name="IsEthereal">The card has the Ethereal keyword.</param>
/// <param name="IsRemovable">CardModel.IsRemovable.</param>
/// <param name="IsStrike">The card has CardTag.Strike.</param>
/// <param name="IsDefend">The card has CardTag.Defend.</param>
/// <param name="IsBasic">The card's rarity is Basic.</param>
/// <param name="Enchanted">The card has any enchantment.</param>
public sealed record ShopCard(string Id, string Title, bool IsCurse, bool IsEthereal, bool IsRemovable, bool IsStrike,
    bool IsDefend, bool IsBasic, bool Enchanted);

/// <summary>What the shop's removal advice reads off the run.</summary>
/// <param name="Deck">The deck now, in deck order.</param>
/// <param name="Relics">Ids of the relics held.</param>
/// <param name="Cost">The removal's cost now, read from the shop's entry.</param>
/// <param name="Gold">The player's gold.</param>
/// <param name="RemovalsBought">Removals already bought this run.</param>
/// <param name="BlockCovered">The deck's block is covered (<see cref="CardJudge.Solved"/>, block half).</param>
public sealed record ShopFacts(IReadOnlyList<ShopCard> Deck, IReadOnlyCollection<string> Relics, int Cost, int Gold,
    int RemovalsBought, bool BlockCovered);

public enum ShopTint { None, Green, Yellow }

/// <summary>The removal advice: the title of the card to remove, its tint and the tip's line.</summary>
public sealed record ShopLine(string Card, ShopTint Tint, string Text);

/// <summary>
/// Which card to remove at the shop's card removal service. No Godot or game code, so the probe tests it.
/// Rulings of the owner, 2026-12-02: the curse rule, the Strike rule, yellow from the second removal on.
/// Drafts, not yet approved: the Defend rule, the 25 gold margin and skipping enchanted Strikes.
/// </summary>
public static class ShopRules
{
    // Owner's ruling, 2026-12-02: a removable Curse (not Ethereal) goes first.
    public const string CurseLine = "Remove {0}: a Curse that stays in your deck";
    // Owner's ruling, 2026-12-02: a plain Strike is the weakest card.
    public const string StrikeLine = "Remove a Strike: your weakest card";
    // Owner's ruling, 2026-12-02: yellow once removals bought reach the count below.
    public const string StrikeCostlyLine = "Remove a Strike: costly now, check the rest of the shop first";
    // Draft: the Defend rule.
    public const string DefendLine = "Remove a Defend: block is covered";
    // Draft: the gold-short wording.
    public const string ShortSuffix = " ({0} gold short)";

    /// <summary>Owner's ruling, 2026-12-02: from this many removals bought, a Strike removal is yellow.</summary>
    public const int CostlyRemovals = 2;

    /// <summary>Draft: the most gold a player may be short and still be told (no tint); further off, no line.</summary>
    public const int MaxGoldShort = 25;

    /// <summary>Ids of the Strike payoffs: while one is held, Strikes are not the weakest cards.</summary>
    public static readonly string[] StrikePayoffRelics = ["RELIC.STRIKE_DUMMY", "RELIC.FAKE_STRIKE_DUMMY"];
    public static readonly string[] StrikePayoffCards = ["CARD.PERFECTED_STRIKE", "CARD.HELLRAISER"];

    public static ShopLine? Advise(ShopFacts f)
    {
        ShopLine? line = Pick(f);
        if (line == null) return null;
        int shortBy = f.Cost - f.Gold;
        if (shortBy <= 0) return line;
        if (shortBy > MaxGoldShort) return null;
        return line with { Tint = ShopTint.None, Text = line.Text + string.Format(ShortSuffix, shortBy) };
    }

    private static ShopLine? Pick(ShopFacts f)
    {
        if (f.Deck.FirstOrDefault(c => c.IsCurse && c.IsRemovable && !c.IsEthereal) is { } curse)
            return new(curse.Title, ShopTint.Green, string.Format(CurseLine, curse.Title));

        // Draft: a payoff held blocks the Strike and the Defend rule both.
        if (f.Relics.Any(StrikePayoffRelics.Contains) || f.Deck.Any(c => StrikePayoffCards.Contains(c.Id))) return null;

        if (f.Deck.FirstOrDefault(c => c.IsStrike && c.IsBasic && c.IsRemovable && !c.Enchanted) is { } strike)
            return f.RemovalsBought >= CostlyRemovals
                ? new(strike.Title, ShopTint.Yellow, StrikeCostlyLine)
                : new(strike.Title, ShopTint.Green, StrikeLine);

        if (f.BlockCovered && f.Deck.FirstOrDefault(c => c.IsDefend && c.IsBasic && c.IsRemovable && !c.Enchanted) is { } defend)
            return new(defend.Title, ShopTint.Green, DefendLine);
        return null;
    }
}
