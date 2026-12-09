using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Which of the tags a card or relic makes a deck has earned (owner, 2026-12-08, Regent holding Pillar of Creation and no Colorless card
/// was told "Heirloom Hammer: synergizes with Pillar of Creation+": "Heirloom hammer entirely speculative with 0 colorless cards right
/// now"). The synergy table says what an item makes; the advice file's "sourceConditions" (<see cref="JobConditions.SourceRow"/>) says
/// what each made tag waits on: <c>always</c> and <c>unsupported</c> (waits on combat, enemy or party state nothing counts) keep the tag,
/// <c>never</c> drops it, <c>requires</c> keeps it only while the deck meets the requirement (the same requirement keys and counters the
/// jobs use, <see cref="JobGate"/>). A pair with no row reads as <c>always</c>.
/// <para>
/// <see cref="JobGate.Effective"/> finds the active <c>requires</c> tags of the held cards and relics as a fixed point: it starts with
/// none, then switches on a tag whose requirement is met counting only the tags already on, until nothing changes, so a chain
/// activates and a ring of items that need each other (with no independent source) never does. An item never satisfies its own
/// requirement. It then gives the rest of the rules a copy of the table with the tags the deck has not earned taken off the rows
/// (<see cref="Derive"/>), so pairings, feeders, unfed, users and the job counters all read the same rows (<see cref="Synergy"/> has one
/// choke point for rows). The table the file gave is never changed. No Godot or game code.
/// </para>
/// </summary>
public sealed class SourceGate
{
    private readonly JobConditions? _conditions;
    private readonly HashSet<(string Item, string Tag)> _on = [];

    /// <summary>The synergy table the tags are read from (the raw one while the fixed point runs).</summary>
    public JsonObject? Table { get; }

    public SourceGate(JobConditions? conditions, JsonObject? table)
    {
        _conditions = conditions;
        Table = table;
    }

    /// <summary>A gate that drops nothing: reads a table as it is (one <see cref="JobGate.Effective"/> already made, or no conditions).</summary>
    public static SourceGate Open(JsonObject? table) => new(null, table);

    /// <summary>Whether this tag of the item counts now: true for always, unsupported and a pair with no row; false for never; for
    /// requires, only once <see cref="Switch"/> has turned it on.</summary>
    public bool Allowed(string item, string tag) => _conditions?.SourceRow(item, tag) is not { } row ||
        row.Class switch
        {
            JobConditions.Never => false,
            JobConditions.Requires => _on.Contains((item, tag)),
            _ => true,
        };

    /// <summary>The tags the item makes that count now.</summary>
    public IEnumerable<string> Made(SynergyItem item) =>
        Table == null ? [] : Synergy.MadeTags(Table, item).Where(tag => Allowed(item.Id, tag));

    /// <summary>Whether the item makes any of these tags that count now.</summary>
    public bool Makes(SynergyItem item, IReadOnlySet<string> tags) => Made(item).Any(tags.Contains);

    /// <summary>Turns a requires tag on; true when it was off.</summary>
    public bool Switch(string item, string tag) => _on.Add((item, tag));

    /// <summary>The requires rows of an item for tags it makes (the table's own tags: none of them is on yet, or already is).</summary>
    public IEnumerable<(string Tag, JobRow Row)> Pending(SynergyItem item)
    {
        if (_conditions == null || Table == null || !_conditions.SourceRows.TryGetValue(item.Id, out Dictionary<string, JobRow>? rows)) yield break;
        List<string> made = Synergy.MadeTags(Table, item).ToList();
        foreach ((string tag, JobRow row) in rows)
            if (row.Class == JobConditions.Requires && made.Contains(tag) && !_on.Contains((item.Id, tag))) yield return (tag, row);
    }

    /// <summary>A copy of <paramref name="raw"/> with each item's listed tags taken off every row that makes them (the plain row, both
    /// upgrade rows, every Mad Science roll, a relic's row); <paramref name="raw"/> itself is untouched. The same table when
    /// there is nothing to drop.</summary>
    public static JsonObject Derive(JsonObject raw, IReadOnlyDictionary<string, HashSet<string>> drops)
    {
        if (drops.Count == 0 || raw["synergy"] == null) return raw;
        JsonObject copy = (JsonObject)raw.DeepClone();
        JsonNode table = copy["synergy"]!;
        foreach ((string item, HashSet<string> tags) in drops)
        {
            Strip(table["cards"]?[item], tags);
            Strip(table["relics"]?[item], tags);
            if (table["cardVariants"]?[item] is JsonArray variants)
                foreach (JsonNode? row in variants) Strip(row, tags);
            if (table["cardRolls"]?[item] is JsonObject rolls)
                foreach ((string _, JsonNode? variantsOfRoll) in rolls)
                    if (variantsOfRoll is JsonArray rows)
                        foreach (JsonNode? row in rows) Strip(row, tags);
        }

        return copy;
    }

    private static void Strip(JsonNode? row, HashSet<string> tags)
    {
        if (row is not JsonArray { Count: > 0 } pair || pair[0] is not JsonArray makes) return;
        for (int i = makes.Count - 1; i >= 0; i--)
            if (makes[i] is { } tag && tags.Contains(tag.GetValue<string>())) makes.RemoveAt(i);
    }
}
