using System.Collections.Frozen;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>A job (a "solves" list) of a card that the deck does not yet meet, and what it lacks.</summary>
public sealed record UnmetJob(string List, Requirement Need);

/// <summary>
/// Reads <see cref="JobConditions"/> against a deck: which (card, list) pairs of the advice file's lists the deck has not earned
///. The one rule every route to a mark shares: an unmet pair is
/// taken off the lists the judge reads (<see cref="SolveLists.WithoutPairs"/>) and the card's own facts lose what the job came from
/// (<see cref="Mask"/>), so a need, a strong grade, an energy or draw line, the solved-deck rule and the shop's pairs all see the same
/// card. The tags a card or relic makes are gated the same way (<see cref="SourceGate"/>): a made tag that waits on something the deck
/// lacks is taken off the synergy rows the rules read, and counts toward no requirement here. No Godot or game code.
/// </summary>
public static class JobGate
{
    /// <summary>An answer of <see cref="Effective"/> and what it was made from that the run object alone does not pin down: the advice
    /// file, and the deck and relics as they were (a caller's list can change under the same run).</summary>
    private sealed record Answer(AdviceFile Advice, CardFacts[] Deck, SynergyItem[] Relics, RunFacts Run);

    // Weak: an answer lives only as long as its run, so this never grows with the length of the game's run.
    private static readonly ConditionalWeakTable<RunFacts, Answer> Kept = new();

    /// <summary>For the Probe's uncached reference; the mod never sets it.</summary>
    internal static bool Uncached;

    /// <summary>The run with the deck's own unmet pairs taken off the lists and the deck's cards masked (<see cref="Mask"/>), once.
    /// A card counts toward a requirement only when it is usable: every requirement of its own is met, so two payoffs that
    /// would enable each other enable neither (no circular credit). A run with no conditions in its lists is returned as it is.
    /// The answer is kept for this run object, so the judge, the bars and the size rule of one screen share one copy of the table; it
    /// is shared, so read it only.</summary>
    public static RunFacts Effective(RunFacts run)
    {
        if (run.Gated || run.Lists?.Conditions is not { } cond) return run;
        if (Uncached) return Make(run, cond);
        AdviceFile advice = Advice.Current;
        if (Kept.TryGetValue(run, out Answer? kept) && ReferenceEquals(kept.Advice, advice) && Same(kept.Deck, run.Deck) &&
            Same(kept.Relics, run.Relics))
            return kept.Run;
        RunFacts made = Make(run, cond);
        // The advice read before making: if it was replaced meanwhile, the next call makes the answer again.
        Keep(run, made, advice);
        return made;
    }

    /// <summary>Keeps <paramref name="answer"/> as <paramref name="run"/>'s, made under <paramref name="advice"/>. Apart from
    /// <see cref="Effective"/>, only the Probe calls it, to plant a stale answer and see its comparison fail.</summary>
    internal static void Keep(RunFacts run, RunFacts answer, AdviceFile advice) =>
        Kept.AddOrUpdate(run, new(advice, [.. run.Deck], [.. run.Relics], answer));

    private static bool Same<T>(T[] was, IReadOnlyList<T> now) where T : class
    {
        if (was.Length != now.Count) return false;
        for (int i = 0; i < was.Length; i++)
            if (!ReferenceEquals(was[i], now[i])) return false;
        return true;
    }

    private static RunFacts Make(RunFacts run, JobConditions cond)
    {
        SolveLists lists = run.Lists;
        // The table the file gave, never one an earlier call made for another deck.
        JsonObject? raw = run.Source ?? run.Table;
        SourceGate sources = new(cond, raw);
        Dictionary<string, SynergyItem> held = run.Deck.GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First().Item);
        foreach (SynergyItem relic in run.Relics) held.TryAdd(relic.Id, relic);
        List<string> ids = run.Deck.Select(c => c.Id).Distinct().ToList();
        // Start with the cards that need nothing; a card joins once its requirements are met by cards already in. Never shrinks, so a
        // ring of payoffs that need each other stays out. The tags the held items make that wait on the deck (SourceGate) grow the
        // same way, from the tags that wait on nothing, and count toward the cards' requirements only once on.
        HashSet<string> usable = ids.Where(id => !Pending(cond, id)).ToHashSet();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (string id in ids)
                if (!usable.Contains(id) && Unmet(run, cond, lists, id, usable, sources).Count == 0)
                {
                    usable.Add(id);
                    grew = true;
                }

            foreach (SynergyItem item in held.Values)
                foreach ((string tag, JobRow row) in sources.Pending(item).ToList())
                    if (row.Requires.All(need => Met(run, cond, lists, need, item.Id, usable, sources)) && sources.Switch(item.Id, tag))
                        grew = true;
        }

        // What the deck has not earned comes off the rows, for held items and for every other item (an offered card) alike.
        Dictionary<string, HashSet<string>> drops = [];
        foreach ((string item, Dictionary<string, JobRow> byTag) in cond.SourceRows)
            foreach ((string tag, JobRow row) in byTag)
                if (row.Class == JobConditions.Never ||
                    (row.Class == JobConditions.Requires && !(held.ContainsKey(item)
                        ? sources.Allowed(item, tag)
                        : row.Requires.All(need => Met(run, cond, lists, need, item, usable, sources)))))
                    (drops.TryGetValue(item, out HashSet<string>? set) ? set : drops[item] = []).Add(tag);
        JsonObject? table = raw == null ? null : SourceGate.Derive(raw, drops);
        SourceGate effective = SourceGate.Open(table);

        Dictionary<string, List<UnmetJob>> unmetByCard = ids.Where(id => !usable.Contains(id))
            .ToDictionary(id => id, id => Unmet(run, cond, lists, id, usable, effective));
        List<(string, string)> pairs = unmetByCard.SelectMany(p => p.Value.Select(u => (p.Key, u.List))).Distinct().ToList();
        List<CardFacts> deck = run.Deck.Select(c => unmetByCard.TryGetValue(c.Id, out List<UnmetJob>? u) && u.Count > 0 ? Mask(c, u.Select(x => x.List)) : c).ToList();
        // Read-only wrappers: the answer is shared by every later caller, so a write to it throws.
        return run with { Lists = lists.WithoutPairs(pairs), Deck = deck.AsReadOnly(), Table = table, Source = raw, Gated = true, Usable = usable.ToFrozenSet() };
    }

    /// <summary>The jobs of this card that the run's deck does not meet, the card's own copies in the deck never counting as
    /// sources for it. <paramref name="run"/> must be the result of <see cref="Effective"/> (a run with no conditions gives none).</summary>
    public static IReadOnlyList<UnmetJob> UnmetFor(RunFacts run, CardFacts card)
    {
        if (run.Lists?.Conditions is not { } cond || run.Usable is not { } usable) return [];
        return Unmet(run, cond, run.Lists, card.Id, usable, SourceGate.Open(run.Table));
    }

    /// <summary>The card as the judge should read it with these jobs unmet: no Energy gain when its energy job is unmet, no Cards drawn
    /// when its draw job is, no Block when its block job is.</summary>
    public static CardFacts Mask(CardFacts card, IEnumerable<string> unmetLists)
    {
        HashSet<string> lists = unmetLists.ToHashSet();
        if (lists.Count == 0) return card;
        Dictionary<string, int> vars = new(card.Vars);
        if (lists.Contains("energy")) vars.Remove("Energy");
        if (lists.Contains("draw")) vars.Remove("Cards");
        return card with { Vars = vars, GainsBlock = card.GainsBlock && !lists.Contains("block") };
    }

    /// <summary>The shop's second pass: buying <paramref name="enabler"/> too turns jobs of <paramref name="candidate"/> from unmet to met.
    /// <paramref name="run"/> is the run as the shop gave it (not yet <see cref="Effective"/>).</summary>
    public static bool Enables(RunFacts run, CardFacts candidate, CardFacts enabler)
    {
        RunFacts before = Effective(run);
        int unmet = UnmetFor(before, candidate).Count;
        if (unmet == 0) return false;
        RunFacts after = Effective(run with { Deck = [.. run.Deck, enabler], Gated = false, Usable = null });
        return UnmetFor(after, candidate).Count < unmet;
    }

    private static bool Pending(JobConditions cond, string id) =>
        cond.Rows.TryGetValue(id, out Dictionary<string, JobRow>? rows) &&
        rows.Any(r => r.Value.Class == JobConditions.Requires);

    private static List<UnmetJob> Unmet(RunFacts run, JobConditions cond, SolveLists lists, string id, IReadOnlySet<string> usable,
        SourceGate sources)
    {
        List<UnmetJob> unmet = [];
        if (!cond.Rows.TryGetValue(id, out Dictionary<string, JobRow>? rows)) return unmet;
        foreach ((string list, JobRow row) in rows)
            if (row.Class == JobConditions.Requires)
                foreach (Requirement need in row.Requires)
                    if (!Met(run, cond, lists, need, id, usable, sources)) unmet.Add(new(list, need));
        return unmet;
    }

    /// <summary>Whether the deck meets one requirement of an item (a card's job, or a made tag of a card or relic): the usable non-starter
    /// deck cards other than the item itself, and the held non-starter relics, that supply the key through tags that count
    /// (<paramref name="sources"/>). The offered card of a reward is not in the deck, so it supplies nothing.</summary>
    private static bool Met(RunFacts run, JobConditions cond, SolveLists lists, Requirement need, string id, IReadOnlySet<string> usable,
        SourceGate sources)
    {
        // A key nobody can count is the probe's to catch (JobConditions.Problems); the judge never guesses a gate shut.
        if (!cond.Keys.TryGetValue(need.Key, out KeyDef? def)) return true;
        IEnumerable<CardFacts> others = run.Deck.Where(c => c.Id != id && usable.Contains(c.Id));
        switch (def.Counter)
        {
            case JobConditions.ExhaustCounter:
            {
                // The exhaust payoffs' own bar (PickReasons.ExhaustSources, ExhaustOthers), counted as CardJudge counts it, but over
                // usable cards other than this one.
                int exhausters = others.Count(c => c.Rarity != "Basic" && (c.Has("Exhaust") || sources.Makes(c.Item, PickReasons.ExhaustKeys)));
                int exhaustOthers = others.Count(c => c.Rarity != "Basic" && sources.Makes(c.Item, PickReasons.ExhaustOtherKeys));
                return exhausters >= PickReasons.ExhaustSources || exhaustOthers >= PickReasons.ExhaustOthers;
            }
            case JobConditions.PowerCardsCounter:
                return others.Count(c => c.Rarity != "Basic" && c.Is("Power")) >= Need(def, need);
            case JobConditions.DrawSourceCounter:
                return others.Count(c => c.Rarity != "Basic" && (c.HasVar("Cards") || lists.OnList("draw", c.Id))) >= Need(def, need);
            case JobConditions.TagsCounter:
            {
                // Without the synergy table nothing can be counted: the requirement is not held against the deck.
                if (run.Table == null) return true;
                IReadOnlySet<string> tags = need.Kind != null && def.Kinds.TryGetValue(need.Kind, out IReadOnlySet<string>? kind) ? kind : def.Tags;
                // Starter items never count as a source: every deck of the character has them (PickReasons.StarterRelics).
                int count = others.Count(c => c.Rarity != "Basic" && (def.Types.Contains(c.Type) || sources.Makes(c.Item, tags))) +
                            RelicMakers(run, sources, tags, id);
                return count >= Need(def, need);
            }
            case JobConditions.ColorlessCounter:
            {
                // Cards of the colorless pool (what Heirloom Hammer can copy, the game's own pool flag) and what makes Colorless cards.
                if (run.Table == null) return true;
                int count = others.Count(c => c.Rarity != "Basic" && (c.Colorless || sources.Makes(c.Item, def.Tags))) +
                            RelicMakers(run, sources, def.Tags, id);
                return count >= Need(def, need);
            }
            default:
                return true;
        }
    }

    private static int RelicMakers(RunFacts run, SourceGate sources, IReadOnlySet<string> tags, string id) =>
        run.Relics.DistinctBy(r => r.Id).Count(r => r.Id != id && !PickReasons.StarterRelics.Contains(r.Id) && sources.Makes(r, tags));

    private static int Need(KeyDef def, Requirement need) => need.Min ?? def.Min ?? JobConditions.MinSources;
}
