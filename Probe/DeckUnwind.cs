using System.Text.Json.Nodes;

namespace SlayMyStats.Probe;

/// <summary>A card in a rebuilt deck: id and upgrade level (the run file omits level 0, the game writes it with
/// WhenWritingDefault, so a missing level reads as 0).</summary>
internal sealed record Held(string Id, int Level);

/// <summary>Why a run's deck could not be rebuilt. Every dropped run gets exactly one of these, counted by the replay.</summary>
internal enum DropReason
{
    /// <summary>A change names a card that is not in the deck at that point.</summary>
    CardIdNotFound,
    /// <summary>A gained, transformed or removed card's level has no match in the deck (and the run did not rebuild any other way).</summary>
    LevelMismatch,
    /// <summary>An upgrade (or downgrade) was logged but no copy of the card could be moved a level back.</summary>
    UpgradeReversalFailed,
    /// <summary>Every change undid, but what is left is not a starter deck.</summary>
    StarterDeckCheckFailed,
}

/// <summary>The result of undoing a run's logged card changes from its final deck.</summary>
internal sealed class Unwound
{
    /// <summary>The deck on arriving at each floor (index = floor - 1); null when the run was dropped.</summary>
    public List<Held>[]? Before;
    public DropReason? Dropped;
    /// <summary>Kept, but at least one gained/removed/transformed card had no copy at the logged level and another copy of the id stood in.</summary>
    public bool Inexact;
    /// <summary>Kept, but one floor needed its lists undone in a different order than the default.</summary>
    public bool Reordered;
}

/// <summary>
/// Rebuilds a run's deck at every floor from its FINAL deck by undoing each floor's logged changes, newest first.
/// A gain is undone by removing a copy at the gained level; the log has no resulting level for an upgrade, so an
/// upgrade is undone on the highest-level copy first and, when the run does not rebuild that way, on the lowest.
/// Within a floor the logged lists have no order between them, so the default order is tried first and the others
/// only when it fails. When no exact copy exists the strict passes fail; a last pass lets another copy of the id
/// stand in and marks the run <see cref="Unwound.Inexact"/>, kept only if it still ends at a starter deck.
/// </summary>
internal static class DeckUnwind
{
    private enum Fail { None, IdNotFound, Level, Upgrade }

    private static Held Card(JsonNode card) => new((string)card["id"]!, (int)(card["current_upgrade_level"] ?? 0));

    /// <param name="isBasic">Whether a card id is a Basic (starter) card.</param>
    public static Unwound Run(JsonObject run, Func<string, bool> isBasic)
    {
        List<Held> final = run["players"]![0]!["deck"]!.AsArray().Select(c => Card(c!)).ToList();
        List<JsonObject?> points = [];
        foreach (JsonNode? act in run["map_point_history"]!.AsArray())
            foreach (JsonNode? point in act!.AsArray()) points.Add(point!["player_stats"]?[0] as JsonObject);

        (bool Strict, bool Highest)[] passes = [(true, true), (true, false), (false, true)];
        Unwound last = new();
        foreach ((bool strict, bool highest) in passes)
        {
            Unwound result = Pass(points, final, strict, highest, isBasic);
            if (result.Dropped == null) return result;
            last = result;
        }
        return last;
    }

    private static Unwound Pass(List<JsonObject?> points, List<Held> final, bool strict, bool highest, Func<string, bool> isBasic)
    {
        List<Held> deck = [.. final];
        List<Held>[] before = new List<Held>[points.Count];
        bool reordered = false, usedFallback = false;
        for (int i = points.Count - 1; i >= 0; i--)
        {
            if (points[i] is { } stats)
            {
                int[] groups = Enumerable.Range(0, 5).Where(g => Has(stats, g)).ToArray();
                List<Held>? done = null;
                Fail failure = Fail.None;
                bool first = true;
                foreach (int[] order in Orders(groups, strict))
                {
                    List<Held> trial = [.. deck];
                    bool fallback = false;
                    Fail f = Fail.None;
                    foreach (int g in order)
                        if ((f = Undo(g, stats, trial, strict, highest, ref fallback)) != Fail.None) break;
                    if (f == Fail.None)
                    {
                        done = trial;
                        usedFallback |= fallback;
                        reordered |= !first;
                        break;
                    }
                    if (first) failure = f;
                    first = false;
                }
                if (done == null) return new Unwound { Dropped = Reason(failure) };
                deck = done;
            }
            before[i] = [.. deck];
        }
        bool inexact = usedFallback;
        if (deck.Count(c => !isBasic(c.Id)) > 2)
            return new Unwound { Dropped = inexact ? DropReason.LevelMismatch : DropReason.StarterDeckCheckFailed };
        return new Unwound { Before = before, Inexact = inexact, Reordered = reordered };
    }

    private static DropReason Reason(Fail f) => f switch
    {
        Fail.IdNotFound => DropReason.CardIdNotFound,
        Fail.Upgrade => DropReason.UpgradeReversalFailed,
        _ => DropReason.LevelMismatch,
    };

    // 0 downgraded, 1 upgraded, 2 transformed, 3 removed, 4 gained: the default undo order.
    private static bool Has(JsonObject stats, int group) => (group switch
    {
        0 => stats["downgraded_cards"],
        1 => stats["upgraded_cards"],
        2 => stats["cards_transformed"],
        3 => stats["cards_removed"],
        _ => stats["cards_gained"],
    }) is JsonArray { Count: > 0 };

    /// <summary>The default order, its reverse, then the other orders; only the default when not strict.</summary>
    private static IEnumerable<int[]> Orders(int[] groups, bool strict)
    {
        yield return groups;
        if (!strict || groups.Length < 2) yield break;
        int[] reverse = [.. groups.Reverse()];
        yield return reverse;
        foreach (int[] p in Permutations(groups))
            if (!p.SequenceEqual(groups) && !p.SequenceEqual(reverse)) yield return p;
    }

    private static IEnumerable<int[]> Permutations(int[] items)
    {
        if (items.Length <= 1) { yield return items; yield break; }
        for (int i = 0; i < items.Length; i++)
            foreach (int[] rest in Permutations(items.Where((_, j) => j != i).ToArray()))
                yield return [items[i], .. rest];
    }

    private static Fail Undo(int group, JsonObject stats, List<Held> deck, bool strict, bool highest, ref bool fallback)
    {
        switch (group)
        {
            case 0:
                foreach (JsonNode? id in stats["downgraded_cards"]!.AsArray())
                    if (Shift((string)id!, 1, deck, highest) is var f && f != Fail.None) return f;
                break;
            case 1:
                foreach (JsonNode? id in stats["upgraded_cards"]!.AsArray())
                    if (Shift((string)id!, -1, deck, highest) is var f && f != Fail.None) return f;
                break;
            case 2:
                foreach (JsonNode? change in stats["cards_transformed"]!.AsArray())
                {
                    Held to = Card(change!["final_card"]!);
                    if (Take(to, deck, strict, ref fallback) is var f && f != Fail.None) return f;
                    deck.Add(Card(change["original_card"]!));
                }
                break;
            case 3:
                foreach (JsonNode? card in stats["cards_removed"]!.AsArray()) deck.Add(Card(card!));
                break;
            default:
                foreach (JsonNode? card in stats["cards_gained"]!.AsArray())
                    if (Take(Card(card!), deck, strict, ref fallback) is var f && f != Fail.None) return f;
                break;
        }
        return Fail.None;
    }

    /// <summary>Removes a copy at exactly this level. Not strict: another copy of the id stands in, and that is flagged.</summary>
    private static Fail Take(Held card, List<Held> deck, bool strict, ref bool fallback)
    {
        int at = deck.FindIndex(c => c == card);
        if (at < 0)
        {
            if (!deck.Any(c => c.Id == card.Id)) return Fail.IdNotFound;
            if (strict) return Fail.Level;
            at = deck.FindIndex(c => c.Id == card.Id);
            fallback = true;
        }
        deck.RemoveAt(at);
        return Fail.None;
    }

    /// <summary>Moves one copy a level back (by -1: it was upgraded) or forward (by 1: it was downgraded).</summary>
    private static Fail Shift(string id, int by, List<Held> deck, bool highest)
    {
        IEnumerable<int> candidates = Enumerable.Range(0, deck.Count).Where(i => deck[i].Id == id && (by > 0 || deck[i].Level > 0));
        int[] list = candidates.ToArray();
        if (list.Length == 0) return by > 0 && !deck.Any(c => c.Id == id) ? Fail.IdNotFound : Fail.Upgrade;
        int at = highest ? list.MaxBy(i => deck[i].Level) : list.MinBy(i => deck[i].Level);
        deck[at] = deck[at] with { Level = deck[at].Level + by };
        return Fail.None;
    }
}
