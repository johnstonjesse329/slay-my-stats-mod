using System.Text.Json.Nodes;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>What the replay judged of the screens the game gives card advice on (a card reward after a fight or in an event, a card grid,
/// the shop), what it could not and why, and whether the fight inputs the rules read were there. Every skipped or approximated screen is a
/// named, counted line in the end report (<see cref="Report"/>); nothing is left out silently.</summary>
public sealed record ShopEstimate(ShopBudgetResult Budget, JsonObject Json);

internal static class Cover
{
    private static readonly string[] Kinds = ["fight_reward", "event_reward", "grid", "shop"];
    private static readonly Dictionary<string, int> JudgedCount = [];
    private static readonly Dictionary<(string Kind, string Why), int> Skipped = [];
    private static readonly Dictionary<(string Kind, string Why), int> Noted = [];
    private static readonly Dictionary<string, (int Recent, int NoRecent, int Act, int NoAct)> InputCount = [];
    private static readonly Dictionary<string, int> RecentWhy = [], ActWhy = [], Excluded = [];

    public static void Reset()
    {
        shopVisits = shopBought = shopFlagged = shopSecond = shopColorlessMismatch = 0; ShopUnplaced.Clear();
        JudgedCount.Clear(); Skipped.Clear(); Noted.Clear(); InputCount.Clear(); RecentWhy.Clear(); ActWhy.Clear(); Excluded.Clear();
    }

    private static int shopVisits, shopBought, shopFlagged, shopSecond, shopColorlessMismatch;
    private static readonly Dictionary<string, int> ShopUnplaced = [];

    /// <summary>One shop visit's gained cards, placed in the offer as bought: the count, how many were colorless, and the file's bought_colorless count.</summary>
    public static void ShopVisit(int extra, int flagged, int colorless, int boughtColorless)
    {
        shopVisits++;
        shopBought += extra;
        shopFlagged += flagged;
        if (colorless != boughtColorless) shopColorlessMismatch++;
    }

    public static void ShopSecondCopy() => shopSecond++;

    /// <summary>A card gained at a shop that was not bought there (a curse, an event card): left out of the offer.</summary>
    public static void ShopNotPlaced(string id, string pool) => Add(ShopUnplaced, pool == "" ? "unknown pool" : pool + " card");

    private static void Add<T>(Dictionary<T, int> d, T key) where T : notnull => d[key] = d.GetValueOrDefault(key) + 1;

    public static void Judged(string kind) => Add(JudgedCount, kind);

    /// <summary>A screen that was judged, with a limit worth a counted line (an approximation or a merge the file can't resolve).</summary>
    public static void Note(string kind, string what) => Add(Noted, (kind, what));

    /// <summary>The screens of a run that was dropped, by kind, so a dropped run is not a hidden loss of shop or event screens.</summary>
    public static void Dropped(JsonObject run, DropReason? why)
    {
        foreach (JsonNode? act in run["map_point_history"]!.AsArray())
            foreach (JsonNode? point in act!.AsArray())
            {
                if (point!["player_stats"]?[0]?["card_choices"] is not JsonArray { Count: > 0 } choices) continue;
                string kind = Replay.KindOf(point.AsObject());
                if (kind == "event") kind = choices.Count(c => (bool)c!["was_picked"]!) >= 2 ? "grid" : "event_reward";
                Add(Skipped, (kind, $"run dropped, deck not rebuilt ({why})"));
            }
    }

    public static void Inputs(string kind, bool recent, string? recentWhy, bool act, string? actWhy)
    {
        (int r, int nr, int a, int na) = InputCount.GetValueOrDefault(kind);
        InputCount[kind] = (r + (recent ? 1 : 0), nr + (recent ? 0 : 1), a + (act ? 1 : 0), na + (act ? 0 : 1));
        if (recentWhy != null) Add(RecentWhy, recentWhy.Split(" (")[0]);
        if (actWhy != null) Add(ActWhy, actWhy.Split(" (")[0]);
    }

    /// <summary>Why the last <see cref="SolveLists.HurtFights"/> fights could not be read: how many fights, and which ones the reading leaves out.</summary>
    public static string WhyNoRecent(RunRecord sofar, List<Fight> fights, RulerData demand)
    {
        int need = SolveLists.HurtFights, died = 0, coat = 0, notInPack = 0, noWinners = 0, readable = 0;
        foreach (Fight f in fights)
        {
            if (f.Died) died++;
            else if (f.PossibleFurCoat) coat++;
            else if (!demand.Encounters.TryGetValue(f.Encounter, out Encounter? d)) notInPack++;
            else if (Ruler.WinnersOf(f, d) == null) noWinners++;
            else readable++;
        }
        int noTurns = (sofar.Acts ?? []).SelectMany(a => a).SelectMany(p => p.Rooms ?? [])
            .Count(r => r.MonsterIds is { Count: > 0 } && (r.Turns == 0 || r.ModelId == null));
        if (died > 0) Add(Excluded, "a fight the run died in");
        if (coat > 0) Add(Excluded, "a fight Fur Coat may have shortened");
        if (notInPack > 0) Add(Excluded, "an encounter the pack has no winners' figure for");
        if (noWinners > 0) Add(Excluded, "an encounter with too few winners at this tier (no winners' turns)");
        if (noTurns > 0) Add(Excluded, "a fight room with no turns recorded in the run file");
        return (fights.Count == 0 && noTurns == 0 ? "no fights yet" : $"fewer than {need} readable fights") +
               $" ({readable} readable of {fights.Count}; left out: {died} died, {coat} fur coat, {notInPack} not in pack, {noWinners} no winners' turns, {noTurns} rooms without turns)";
    }

    // ---- the shop -------------------------------------------------------------------------------------------------------

    private static int Price(CardFacts c, IReadOnlyList<string> relics)
    {
        double basePrice = c.Rarity switch { "Common" => 50, "Uncommon" => 75, "Rare" => 150, _ => 75 };
        if (c.Colorless) basePrice *= 1.15;
        basePrice *= 1.05;
        if (relics.Any(r => r.EndsWith("MEMBERSHIP_CARD"))) basePrice *= 0.5;
        if (relics.Any(r => r.EndsWith("THE_COURIER"))) basePrice *= 0.8;
        return (int)Math.Ceiling(basePrice);
    }

    /// <summary>One shop screen through the game's own shop code (<see cref="CardJudge"/> rules already in <paramref name="rules"/>,
    /// <see cref="ShopRules"/> for the removal line, <see cref="ShopBudget"/> for the gold limit). The run file has no prices, no sale and no gold at
    /// the visit's start, so those are estimates: price = top of the game's roll (50/75/150, colorless x1.15, x1.05, discount relics, the
    /// top-end rule); gold = the previous floor's gold; the removal 75 + 25 per removal bought, always on offer; a card is removable
    /// and unenchanted (the deck record keeps neither).</summary>
    public static ShopEstimate Shop(RunFacts run, IReadOnlyList<CardFacts> offered, IReadOnlyList<CardReasons> rules,
        IReadOnlyList<CardFacts> deck, IReadOnlyList<string> relics, List<(int Floor, JsonObject Point)> points, int at, int removalsBought)
    {
        int gold = 99;
        foreach ((int floor, JsonObject point) in points.Where(p => p.Floor < at).OrderByDescending(p => p.Floor))
            if ((int?)point["player_stats"]?[0]?["current_gold"] is { } g) { gold = g; break; }
        double discount = (relics.Any(r => r.EndsWith("MEMBERSHIP_CARD")) ? 0.5 : 1) * (relics.Any(r => r.EndsWith("THE_COURIER")) ? 0.8 : 1);
        int removalCost = (int)Math.Ceiling((75 + 25 * removalsBought) * discount);
        List<ShopRow> rows = offered.Select(c => new ShopRow(Price(c, relics), false)).ToList();
        List<ShopCard> cards = deck.Select(c => new ShopCard(c.Id, c.Name, c.Type == "Curse", c.Keywords.Contains("Ethereal"), true,
            c.Rarity == "Basic" && c.Id.Contains("STRIKE"), c.Rarity == "Basic" && c.Id.Contains("DEFEND"), c.Rarity == "Basic", false)).ToList();
        ShopFacts facts = new(cards, relics.ToList(), removalCost, gold, removalsBought, CardJudge.Solved(run).Block);
        ShopLine? line = ShopRules.Advise(facts);
        ShopBudgetResult budget = ShopBudget.Apply(run, offered, rules, rows, gold, line == null ? null : removalCost);
        JsonObject json = new()
        {
            ["gold"] = gold, ["goldBasis"] = "previous floor's gold (the run file has no gold at the visit's start)",
            ["costs"] = new JsonArray(rows.Select(r => (JsonNode)r.Cost).ToArray()),
            ["costBasis"] = "estimate: top of the price roll, discount relics applied; real price and sale are not in the run file",
            ["removalCost"] = removalCost, ["removalsBought"] = removalsBought,
            ["removalLine"] = line?.Text, ["removalAllowed"] = line != null && budget.Removal,
            ["notes"] = new JsonArray(budget.Notes.Select(n => (JsonNode)n).ToArray()),
        };
        return new ShopEstimate(budget, json);
    }

    // ---- the end report ---------------------------------------------------------------------------------------------------

    public static void Report()
    {
        Console.WriteLine("Screens the game gives card advice on, judged by the replay (the same shared code as the game):");
        foreach (string kind in Kinds)
        {
            int judged = JudgedCount.GetValueOrDefault(kind);
            Console.WriteLine($"  {kind}: {judged} judged");
            foreach (var ((k, why), n) in Skipped.Where(x => x.Key.Kind == kind).OrderBy(x => x.Key.Why))
                Console.WriteLine($"    skipped {n}: {why}");
            foreach (var ((k, why), n) in Noted.Where(x => x.Key.Kind == kind).OrderBy(x => x.Key.Why))
                Console.WriteLine($"    judged with a limit {n}: {why}");
        }
        Console.WriteLine($"  shop offers rebuilt as the closing stock + the cards gained there: {shopVisits} visits, {shopFlagged} bought cards already on the shelf flagged picked, " +
                          $"{shopBought} bought cards added to the offer ({shopSecond} of them with an unflagged copy still on the shelf: a second copy)");
        Console.WriteLine($"    shop visits where bought_colorless differs from the colorless cards gained: {shopColorlessMismatch}");
        Console.WriteLine($"    gained at a shop but not placed in the offer (not a purchase): {ShopUnplaced.Values.Sum()}" +
                          (ShopUnplaced.Count == 0 ? "" : " (" + string.Join(", ", ShopUnplaced.Select(p => $"{p.Value} {p.Key}")) + ")"));
        Console.WriteLine("  limits that hold for a whole kind:");
        Console.WriteLine("    event_reward: a grid that takes one card has the same run-file record (one pick); it is judged as an event reward, without the grid's per-card values");
        Console.WriteLine("    grid: how many cards the screen takes is read as the cards picked (the record has no MaxSelect)");
        Console.WriteLine("    shop: with The Courier a bought slot is refilled and the new card is in the closing stock though it was not on offer at the start; price, sale and gold at the visit's start are estimated, the removal is assumed on offer, cards read as removable and unenchanted");
        Console.WriteLine("    all kinds: the energy the player has each turn (relics that change it) is not read, so the rules use the character's base 3");
        Console.WriteLine("Fight inputs the rules read (recent fights = took/winners/turns/winTurns; act damage vs winners), judged screens:");
        foreach (string kind in Kinds)
        {
            (int r, int nr, int a, int na) = InputCount.GetValueOrDefault(kind);
            Console.WriteLine($"  {kind}: recent fights present {r}, absent {nr}; act damage present {a}, absent {na}");
        }
        foreach (var (why, n) in RecentWhy.OrderByDescending(x => x.Value)) Console.WriteLine($"  recent fights absent, {n}: {why}");
        foreach (var (why, n) in ActWhy.OrderByDescending(x => x.Value)) Console.WriteLine($"  act damage absent, {n}: {why}");
        foreach (var (why, n) in Excluded.OrderByDescending(x => x.Value)) Console.WriteLine($"  screens without recent fights that had {why}: {n}");
    }
}
