using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One thing a card's job waits on: a key of the advice file's "requirementKeys", how many usable deck cards must supply it
/// (null: the key's own number or <see cref="JobConditions.MinSources"/>), and an optional kind (an Orb kind).</summary>
public sealed record Requirement(string Key, int? Min, string? Kind);

/// <summary>How one (card, list) pair of the advice file's "solves" lists is read, from the game's code (see <see cref="JobConditions"/>).</summary>
/// <param name="Class">One of <see cref="JobConditions.Classes"/>.</param>
/// <param name="Requires">What a "requires" row needs, every item (empty for the other classes).</param>
/// <param name="Note">Why a row is "unsupported" (internal, never shown).</param>
public sealed record JobRow(string Class, IReadOnlyList<Requirement> Requires, string? Note = null);

/// <summary>How a requirement key is counted: the counter that reads it and its tags, Orb kinds and card types.</summary>
public sealed record KeyDef(string Counter, IReadOnlySet<string> Tags, IReadOnlyDictionary<string, IReadOnlySet<string>> Kinds,
    IReadOnlySet<string> Types, int? Min);

/// <summary>
/// What each card on a "solves" list needs before the job of that list counts (owner, 2026-12-07, Forgotten Ritual marked "5 of your
/// cards cost 2 or more" in a deck with no exhaust: a card on a list was credited with the job whatever its game code needs).
/// Every (card, list) pair of the advice file has a row, so a pair nobody looked at fails the probe (<see cref="Problems"/>).
/// Classes: <c>always</c> does the job when played; <c>self</c> has a condition the card meets itself; <c>requires</c> needs deck
/// cards that supply a key (counted by <see cref="JobGate"/>); <c>unsupported</c> waits on combat state or an enemy, which
/// nothing counts, so it is not gated; <c>follows</c> (the strong and costly lists) is kept only while the card keeps a job.
/// The default number (<see cref="MinSources"/>) is measured: of 289 recent winning runs, winners took these cards 6 in 100 with no enabler,
/// 24 in 100 with one and 23 in 100 with two (output/advice-review/enabler-threshold-study.md); the per-key numbers (exhaust, sadness, forge) are
/// owner rules or the existing bars. No Godot or game code.
/// </summary>
public sealed class JobConditions
{
    public const string Always = "always", Self = "self", Requires = "requires", Unsupported = "unsupported", Follows = "follows";

    public static readonly IReadOnlyList<string> Classes = [Always, Self, Requires, Unsupported, Follows];

    /// <summary>The counters the code can run: a key whose counter is not here fails the probe.</summary>
    public const string ExhaustCounter = "exhaust", TagsCounter = "tags", PowerCardsCounter = "powerCards", DrawSourceCounter = "drawSource";

    public static readonly IReadOnlyList<string> Counters = [ExhaustCounter, TagsCounter, PowerCardsCounter, DrawSourceCounter];

    /// <summary>The requirement key of the exhaust payoffs (the one whose unmet requirement shows <see cref="PickReasons.FewExhaustLine"/>).</summary>
    public const string ExhaustKey = "exhaustSource";

    /// <summary>Usable deck cards a requirement needs when neither the row nor its key says: 1, from the enabler-threshold study (solo rated wins, 2026-10-07 on;
/// a bar of 2 refused credit on 25 in 100 of winners' picks, a bar of 1 on 3 in 100).</summary>
    public static int MinSources => Advice.Int("ConditionMinSources");

    private readonly Dictionary<string, Dictionary<string, JobRow>> _rows;
    private readonly Dictionary<string, KeyDef> _keys;
    private readonly List<string> _parseProblems;

    private JobConditions(Dictionary<string, Dictionary<string, JobRow>> rows, Dictionary<string, KeyDef> keys, List<string> problems)
    {
        _rows = rows;
        _keys = keys;
        _parseProblems = problems;
    }

    public IReadOnlyDictionary<string, Dictionary<string, JobRow>> Rows => _rows;

    public IReadOnlyDictionary<string, KeyDef> Keys => _keys;

    public JobRow? Row(string card, string list) =>
        _rows.TryGetValue(card, out var lists) && lists.TryGetValue(list, out JobRow? row) ? row : null;

    /// <summary>The conditions in a "solves" object, or null when it has none (an older file: nothing is gated).</summary>
    public static JobConditions? Parse(JsonElement solves)
    {
        if (!solves.TryGetProperty("conditions", out JsonElement conditions)) return null;
        List<string> problems = [];
        Dictionary<string, KeyDef> keys = [];
        Dictionary<string, Dictionary<string, JobRow>> rows = [];
        try
        {
            if (solves.TryGetProperty("requirementKeys", out JsonElement keyNode))
                foreach (JsonProperty key in keyNode.EnumerateObject())
                {
                    JsonElement def = key.Value;
                    Dictionary<string, IReadOnlySet<string>> kinds = [];
                    if (def.TryGetProperty("kinds", out JsonElement kindNode))
                        foreach (JsonProperty kind in kindNode.EnumerateObject())
                            kinds[kind.Name] = kind.Value.EnumerateArray().Select(x => x.GetString()!).ToHashSet();
                    keys[key.Name] = new(def.TryGetProperty("counter", out JsonElement counter) ? counter.GetString() ?? "" : "",
                        Strings(def, "tags"), kinds, Strings(def, "types"),
                        def.TryGetProperty("min", out JsonElement min) ? min.GetInt32() : null);
                }

            foreach (JsonProperty card in conditions.EnumerateObject())
            {
                Dictionary<string, JobRow> byList = [];
                foreach (JsonProperty list in card.Value.EnumerateObject())
                {
                    if (list.Value.ValueKind == JsonValueKind.String)
                    {
                        byList[list.Name] = new(list.Value.GetString() ?? "", []);
                        continue;
                    }

                    string cls = list.Value.TryGetProperty("class", out JsonElement c) ? c.GetString() ?? "" : "";
                    List<Requirement> needs = [];
                    if (list.Value.TryGetProperty("requires", out JsonElement req))
                        foreach (JsonElement r in req.EnumerateArray())
                            needs.Add(new(r.GetProperty("key").GetString() ?? "",
                                r.TryGetProperty("min", out JsonElement m) ? m.GetInt32() : null,
                                r.TryGetProperty("kind", out JsonElement k) ? k.GetString() : null));
                    byList[list.Name] = new(cls, needs, list.Value.TryGetProperty("note", out JsonElement note) ? note.GetString() : null);
                }

                rows[card.Name] = byList;
            }
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or JsonException)
        {
            problems.Add($"conditions section does not parse: {e.Message}");
        }

        return new(rows, keys, problems);
    }

    private static HashSet<string> Strings(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement a) ? a.EnumerateArray().Select(x => x.GetString()!).ToHashSet() : [];

    /// <summary>What is wrong with the conditions, as lines to print; empty when they are complete and consistent. Fails when a
    /// (card, list) pair of the lists has no row, a row names a class or key the code cannot run, a key's counter is unknown,
    /// a kind is not the key's, or a card in the conditions is no longer on that list.</summary>
    public IReadOnlyList<string> Problems(SolveLists lists)
    {
        List<string> found = [.. _parseProblems];
        foreach ((string key, KeyDef def) in _keys)
            if (!Counters.Contains(def.Counter)) found.Add($"requirement key {key}: no counter named '{def.Counter}'");
        foreach (string list in lists.CardListNames)
            foreach (string card in lists.Cards(list))
            {
                if (!card.StartsWith("CARD.", StringComparison.Ordinal)) continue;
                JobRow? row = Row(card, list);
                bool property = list is SolveLists.Strong or SolveLists.Costly;
                if (row == null) found.Add($"{card} on {list} has no classification row");
                else if (!Classes.Contains(row.Class)) found.Add($"{card} on {list}: unknown class '{row.Class}'");
                else if (row.Class == Requires && row.Requires.Count == 0) found.Add($"{card} on {list}: requires row with nothing required");
                else if (row.Class == Follows != property) found.Add($"{card} on {list}: only the strong and costly rows are 'follows'");
                else
                    foreach (Requirement need in row.Requires)
                    {
                        if (!_keys.TryGetValue(need.Key, out KeyDef? def)) found.Add($"{card} on {list}: requirement key '{need.Key}' has no counter");
                        else if (need.Kind != null && !def.Kinds.ContainsKey(need.Kind)) found.Add($"{card} on {list}: key '{need.Key}' has no kind '{need.Kind}'");
                    }
            }

        foreach ((string card, Dictionary<string, JobRow> byList) in _rows)
            foreach (string list in byList.Keys)
                if (!lists.Cards(list).Contains(card)) found.Add($"{card} has a row for {list} but is not on that list any more");
        return found;
    }
}
