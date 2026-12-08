namespace SlayMyStats.SlayMyStatsCode;

/// <summary>A job (a "solves" list) of a card that the deck does not yet meet, and what it lacks.</summary>
public sealed record UnmetJob(string List, Requirement Need);

/// <summary>
/// Reads <see cref="JobConditions"/> against a deck: which (card, list) pairs of the advice file's lists the deck has not earned
/// (owner, 2026-12-07, Forgotten Ritual with no exhaust in the deck). The one rule every route to a mark shares: an unmet pair is
/// taken off the lists the judge reads (<see cref="SolveLists.WithoutPairs"/>) and the card's own facts lose what the job came from
/// (<see cref="Mask"/>), so a need, a strong grade, an energy or draw line, the solved-deck rule and the shop's pairs all see the same
/// card. No Godot or game code.
/// </summary>
public static class JobGate
{
    /// <summary>The run with the deck's own unmet pairs taken off the lists and the deck's cards masked (<see cref="Mask"/>), once.
    /// A card counts toward a requirement only when it is usable: every requirement of its own is met, so two payoffs that
    /// would enable each other enable neither (no circular credit). A run with no conditions in its lists is returned as it is.</summary>
    public static RunFacts Effective(RunFacts run)
    {
        if (run.Gated || run.Lists?.Conditions is not { } cond) return run;
        SolveLists lists = run.Lists;
        List<string> ids = run.Deck.Select(c => c.Id).Distinct().ToList();
        // Start with the cards that need nothing; a card joins once its requirements are met by cards already in. Never shrinks, so a
        // ring of payoffs that need each other stays out.
        HashSet<string> usable = ids.Where(id => !Pending(cond, id)).ToHashSet();
        for (bool grew = true; grew;)
        {
            grew = false;
            foreach (string id in ids)
                if (!usable.Contains(id) && Unmet(run, cond, lists, id, usable).Count == 0)
                {
                    usable.Add(id);
                    grew = true;
                }
        }

        Dictionary<string, List<UnmetJob>> unmetByCard = ids.Where(id => !usable.Contains(id))
            .ToDictionary(id => id, id => Unmet(run, cond, lists, id, usable));
        List<(string, string)> pairs = unmetByCard.SelectMany(p => p.Value.Select(u => (p.Key, u.List))).Distinct().ToList();
        List<CardFacts> deck = run.Deck.Select(c => unmetByCard.TryGetValue(c.Id, out List<UnmetJob>? u) && u.Count > 0 ? Mask(c, u.Select(x => x.List)) : c).ToList();
        return run with { Lists = lists.WithoutPairs(pairs), Deck = deck, Gated = true, Usable = usable };
    }

    /// <summary>The jobs of this card that the run's deck does not meet, the card's own copies in the deck never counting as
    /// sources for it. <paramref name="run"/> must be the result of <see cref="Effective"/> (a run with no conditions gives none).</summary>
    public static IReadOnlyList<UnmetJob> UnmetFor(RunFacts run, CardFacts card)
    {
        if (run.Lists?.Conditions is not { } cond || run.Usable is not { } usable) return [];
        return Unmet(run, cond, run.Lists, card.Id, usable);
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

    private static List<UnmetJob> Unmet(RunFacts run, JobConditions cond, SolveLists lists, string id, IReadOnlySet<string> usable)
    {
        List<UnmetJob> unmet = [];
        if (!cond.Rows.TryGetValue(id, out Dictionary<string, JobRow>? rows)) return unmet;
        foreach ((string list, JobRow row) in rows)
            if (row.Class == JobConditions.Requires)
                foreach (Requirement need in row.Requires)
                    if (!Met(run, cond, lists, need, id, usable)) unmet.Add(new(list, need));
        return unmet;
    }

    private static bool Met(RunFacts run, JobConditions cond, SolveLists lists, Requirement need, string id, IReadOnlySet<string> usable)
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
                JsonTable table = new(run.Table);
                int sources = others.Count(c => c.Rarity != "Basic" && (c.Has("Exhaust") || table.Makes(c.Item, PickReasons.ExhaustKeys)));
                int exhaustOthers = others.Count(c => c.Rarity != "Basic" && table.Makes(c.Item, PickReasons.ExhaustOtherKeys));
                return sources >= PickReasons.ExhaustSources || exhaustOthers >= PickReasons.ExhaustOthers;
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
                JsonTable table = new(run.Table);
                // Starter items never count as a source: every deck of the character has them (PickReasons.StarterRelics).
                int count = others.Count(c => c.Rarity != "Basic" && (def.Types.Contains(c.Type) || table.Makes(c.Item, tags))) +
                            Synergy.Makers(run.Table, run.Relics.Where(r => !PickReasons.StarterRelics.Contains(r.Id)).ToList(), tags).Count;
                return count >= Need(def, need);
            }
            default:
                return true;
        }
    }

    private static int Need(KeyDef def, Requirement need) => need.Min ?? def.Min ?? JobConditions.MinSources;

    private readonly record struct JsonTable(System.Text.Json.Nodes.JsonObject? Data)
    {
        public bool Makes(SynergyItem item, IReadOnlySet<string> keys) =>
            Data != null && Synergy.Makers(Data, [item], keys).Count > 0;
    }
}
