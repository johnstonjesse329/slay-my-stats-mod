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
/// owner rules or the existing bars.
/// <para>
/// The same shapes read the advice file's "sourceConditions" (<see cref="SourceRows"/>, <see cref="SourceClasses"/>): one row per
/// (card or relic, made tag) of the synergy data saying what the effect that makes the tag needs before it counts for
/// pairings, feeders and the requirement keys above (<see cref="SourceGate"/>). <see cref="SourceProblems"/> is its guard: a pair
/// with no row, a stale row, an unknown class or key fails the probe. No Godot or game code.
/// </para>
/// </summary>
public sealed class JobConditions
{
    public const string Always = "always", Self = "self", Requires = "requires", Unsupported = "unsupported", Follows = "follows", Never = "never";

    public static readonly IReadOnlyList<string> Classes = [Always, Self, Requires, Unsupported, Follows];

    /// <summary>The classes of a "sourceConditions" row (<see cref="SourceRow"/>): the tag an item makes always counts
    /// (<see cref="Always"/>), only while the deck meets what it needs (<see cref="Requires"/>), is kept because it waits on state nothing
    /// counts (<see cref="Unsupported"/>), or is dropped because it is wrong for the item (<see cref="Never"/>).</summary>
    public static readonly IReadOnlyList<string> SourceClasses = [Always, Requires, Unsupported, Never];

    /// <summary>The counters the code can run: a key whose counter is not here fails the probe.</summary>
    public const string ExhaustCounter = "exhaust", TagsCounter = "tags", PowerCardsCounter = "powerCards", DrawSourceCounter = "drawSource",
        ColorlessCounter = "colorless";

    public static readonly IReadOnlyList<string> Counters = [ExhaustCounter, TagsCounter, PowerCardsCounter, DrawSourceCounter, ColorlessCounter];

    /// <summary>The requirement key of the exhaust payoffs (the one whose unmet requirement shows <see cref="PickReasons.FewExhaustLine"/>).</summary>
    public const string ExhaustKey = "exhaustSource";

    /// <summary>Usable deck cards a requirement needs when neither the row nor its key says: 1, from the enabler-threshold study (solo rated wins, 2026-10-07 on;
/// a bar of 2 refused credit on 25 in 100 of winners' picks, a bar of 1 on 3 in 100).</summary>
    public static int MinSources => Advice.Int("ConditionMinSources");

    private readonly Dictionary<string, Dictionary<string, JobRow>> _rows;
    private readonly Dictionary<string, Dictionary<string, JobRow>> _sourceRows;
    private readonly Dictionary<string, KeyDef> _keys;
    private readonly List<string> _parseProblems;

    private JobConditions(Dictionary<string, Dictionary<string, JobRow>> rows, Dictionary<string, Dictionary<string, JobRow>> sourceRows,
        Dictionary<string, KeyDef> keys, List<string> problems)
    {
        _rows = rows;
        _sourceRows = sourceRows;
        _keys = keys;
        _parseProblems = problems;
    }

    public IReadOnlyDictionary<string, Dictionary<string, JobRow>> Rows => _rows;

    /// <summary>The "sourceConditions" table: per card or relic id, per made synergy tag, what the item needs before that tag counts
    /// (<see cref="SourceGate"/>). Empty when the file has none (an older file: nothing is gated, as before).</summary>
    public IReadOnlyDictionary<string, Dictionary<string, JobRow>> SourceRows => _sourceRows;

    /// <summary>The row of one (item, made tag) pair; null for a pair the table does not list, which reads as <see cref="Always"/>.</summary>
    public JobRow? SourceRow(string item, string tag) =>
        _sourceRows.TryGetValue(item, out var tags) && tags.TryGetValue(tag, out JobRow? row) ? row : null;

    public IReadOnlyDictionary<string, KeyDef> Keys => _keys;

    public JobRow? Row(string card, string list) =>
        _rows.TryGetValue(card, out var lists) && lists.TryGetValue(list, out JobRow? row) ? row : null;

    /// <summary>The conditions in a "solves" object, or null when it has none (an older file: nothing is gated).</summary>
    public static JobConditions? Parse(JsonElement solves)
    {
        if (!solves.TryGetProperty("conditions", out JsonElement conditions)) return null;
        List<string> problems = [];
        Dictionary<string, KeyDef> keys = [];
        Dictionary<string, Dictionary<string, JobRow>> rows = [], sourceRows = [];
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

            rows = ParseRows(conditions);
            if (solves.TryGetProperty("sourceConditions", out JsonElement sources)) sourceRows = ParseRows(sources);
        }
        catch (Exception e) when (e is InvalidOperationException or KeyNotFoundException or FormatException or JsonException)
        {
            problems.Add($"conditions section does not parse: {e.Message}");
        }

        return new(rows, sourceRows, keys, problems);
    }

    /// <summary>{ item: { list or tag: class or { "class", "requires": [...], "note" } } }, the shape both tables share.</summary>
    private static Dictionary<string, Dictionary<string, JobRow>> ParseRows(JsonElement table)
    {
        Dictionary<string, Dictionary<string, JobRow>> rows = [];
        foreach (JsonProperty card in table.EnumerateObject())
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

        return rows;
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

    /// <summary>What is wrong with the "sourceConditions" table against the (item, made tag) pairs of the synergy data, as lines to print;
    /// empty when complete and consistent. Fails when a pair has no row, a row names a class or key the code cannot run, asks for nothing,
    /// or names a pair the data no longer has (a stale row), or when a tag the advice file's "sometimesMakes" drops is not
    /// <see cref="Unsupported"/> or <see cref="Never"/> (the two must not contradict).</summary>
    /// <param name="pairs">Item id (CARD. or RELIC.) to the tags it makes in the synergy data.</param>
    /// <param name="sometimes">The "sometimesMakes" map: item id to the tags it only makes now and then.</param>
    public IReadOnlyList<string> SourceProblems(IReadOnlyDictionary<string, IReadOnlyList<string>> pairs,
        IReadOnlyDictionary<string, string[]>? sometimes = null)
    {
        List<string> found = [.. _parseProblems];
        foreach ((string item, IReadOnlyList<string> tags) in pairs)
            foreach (string tag in tags)
            {
                JobRow? row = SourceRow(item, tag);
                if (row == null) found.Add($"{item} makes '{tag}': no sourceConditions row");
                else if (!SourceClasses.Contains(row.Class)) found.Add($"{item} / {tag}: unknown source class '{row.Class}'");
                else if (row.Class == Requires && row.Requires.Count == 0) found.Add($"{item} / {tag}: requires row with nothing required");
                else
                    foreach (Requirement need in row.Requires)
                    {
                        if (!_keys.TryGetValue(need.Key, out KeyDef? def)) found.Add($"{item} / {tag}: requirement key '{need.Key}' has no counter");
                        else if (need.Kind != null && !def.Kinds.ContainsKey(need.Kind)) found.Add($"{item} / {tag}: key '{need.Key}' has no kind '{need.Kind}'");
                    }
            }

        foreach ((string item, Dictionary<string, JobRow> byTag) in _sourceRows)
            foreach (string tag in byTag.Keys)
                if (!pairs.TryGetValue(item, out IReadOnlyList<string>? made) || !made.Contains(tag))
                    found.Add($"{item} has a sourceConditions row for '{tag}' but the synergy data no longer has that pair");
        if (sometimes != null)
            foreach ((string item, string[] tags) in sometimes)
                foreach (string tag in tags)
                    if (SourceRow(item, tag)?.Class is not (Unsupported or Never))
                        found.Add($"{item} / {tag}: in sometimesMakes, so its sourceConditions row must be unsupported or never");
        return found;
    }
}
