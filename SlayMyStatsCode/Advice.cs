using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// One advice file: the card-suggestion data (card lists, per-card lines, wording, numbers) kept apart from the rule
/// code, so a card-level correction needs no new mod version. The site publishes it next to the stats snapshot
/// (the pack's "advice" field names it, <c>advice.&lt;10 hex&gt;.json</c>); the mod also carries one built into the
/// .dll (data/advice.json), the only default. Shape: { "v": 1, "rev": n, "solves": {...the old solves.json...},
/// "sets": { name: [ids] }, "cardLines": { name: { id: line } }, "lines": { name: text }, "numbers": { name: number },
/// plus a few top-level shapes of their own: "hungry", "costlyNeeds", "costlyCardNeeds", "needs", "multiTarget", "sometimesMakes" }.
/// Unknown names are ignored. No Godot or game code.
/// </summary>
public sealed class AdviceFile
{
    private readonly ConcurrentDictionary<string, object?> _memo = new();

    private AdviceFile(JsonObject root, int rev, string label)
    {
        Root = root;
        Rev = rev;
        Label = label;
    }

    public JsonObject Root { get; }

    /// <summary>Raised on every edit; the file with the highest one is used.</summary>
    public int Rev { get; }

    /// <summary>What the help log says was in use: the file name (<c>advice.&lt;hash&gt;.json</c>) of a downloaded
    /// file, or <c>built-in.&lt;rev&gt;</c>.</summary>
    public string Label { get; }

    /// <summary>An empty file: it holds no name, so every name is read from the built-in one.</summary>
    public static AdviceFile Empty() => new([], 0, "built-in.0");

    /// <summary>The file in these (already unzipped) bytes, or null when they aren't JSON, "v" isn't 1 or "rev"
    /// isn't a whole number.</summary>
    /// <param name="name">The file name it was downloaded under; null for the one built into the .dll.</param>
    public static AdviceFile? Parse(byte[]? json, string? name = null)
    {
        if (json == null) return null;
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["v"]?.GetValue<int>() != 1) return null;
            int rev = root["rev"]?.GetValue<int>() ?? throw new FormatException("no rev");
            return new AdviceFile(root, rev, name ?? $"built-in.{rev}");
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The value of a name in a section, made by <paramref name="make"/>; null when the file has no such
    /// name or it has the wrong shape.</summary>
    internal object? Get(string? section, string name, Func<JsonNode, object?> make) =>
        _memo.GetOrAdd(section + "/" + name, _ =>
        {
            try
            {
                JsonNode? node = section == null ? Root[name] : (Root[section] as JsonObject)?[name];
                return node == null ? null : make(node);
            }
            catch (Exception)
            {
                return null;
            }
        });
}

/// <summary>
/// The advice file in use, and how the numbers, lines and lists of the card suggestions are read from it. Every
/// name is read from <see cref="Current"/> when it has it, and from the built-in file when it hasn't (an older site
/// file never breaks a newer mod); there are no other copies of the values. A name neither has reads as empty (or 0)
/// and is kept in <see cref="Missing"/>. No Godot or game code.
/// </summary>
public static class Advice
{
    private static readonly Lazy<AdviceFile> BuiltinFile = new(LoadBuiltin);
    private static volatile AdviceFile? _current;
    private static readonly ConcurrentDictionary<string, byte> MissingNames = new();

    /// <summary>The file built into the .dll (data/advice.json); empty, revision 0, when this build lacks it.</summary>
    public static AdviceFile Builtin => BuiltinFile.Value;

    /// <summary>The file in use: the one <see cref="Use"/> was last given, else the built-in one.</summary>
    public static AdviceFile Current => _current ?? Builtin;

    /// <summary>What the help log records as in use (<see cref="AdviceFile.Label"/>).</summary>
    public static string Rules => Current.Label;

    /// <summary>Names a rule asked for that neither the file in use nor the built-in one has.</summary>
    public static IReadOnlyCollection<string> Missing => MissingNames.Keys.ToList();

    /// <summary>Use this file from now on; null goes back to the built-in one.</summary>
    public static void Use(AdviceFile? file) => _current = file;

    /// <summary>The file to use among the usable ones: the highest <see cref="AdviceFile.Rev"/>; on a tie the first of
    /// <paramref name="candidates"/> (the downloaded ones, in order of preference) over the built-in one.</summary>
    public static AdviceFile Choose(AdviceFile builtin, IEnumerable<AdviceFile> candidates)
    {
        AdviceFile? best = null;
        foreach (AdviceFile c in candidates)
            if (best == null || c.Rev > best.Rev) best = c;
        return best != null && best.Rev >= builtin.Rev ? best : builtin;
    }

    private static AdviceFile LoadBuiltin()
    {
        try
        {
            using Stream? from = typeof(Advice).Assembly.GetManifestResourceStream("advice.json");
            if (from == null) return AdviceFile.Empty();
            MemoryStream into = new();
            from.CopyTo(into);
            return AdviceFile.Parse(into.ToArray()) ?? AdviceFile.Empty();
        }
        catch (Exception)
        {
            return AdviceFile.Empty();
        }
    }

    private static T Read<T>(string? section, string name, Func<JsonNode, object?> make, T empty) where T : notnull
    {
        if (Current.Get(section, name, make) is T found) return found;
        if (!ReferenceEquals(Current, Builtin) && Builtin.Get(section, name, make) is T fallback) return fallback;
        MissingNames[section == null ? name : section + "." + name] = 0;
        return empty;
    }

    private static string[] Strings(JsonNode node) => node.AsArray().Select(e => e!.GetValue<string>()).ToArray();

    /// <summary>A list of ids as a set ("sets").</summary>
    public static HashSet<string> Set(string name) =>
        Read("sets", name, n => Strings(n).ToHashSet(), new HashSet<string>());

    /// <summary>A list of ids or words in the file's order ("sets").</summary>
    public static string[] Array(string name) => Read("sets", name, Strings, System.Array.Empty<string>());

    /// <summary>A card id (or other key) to its line ("cardLines").</summary>
    public static Dictionary<string, string> CardLines(string name) =>
        Read("cardLines", name, n => n.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<string>()),
            new Dictionary<string, string>());

    /// <summary>A wording ("lines"); may hold {0} placeholders.</summary>
    public static string Line(string name) => Read("lines", name, n => n.GetValue<string>(), "");

    /// <summary>A top-level text value; empty when the file has none.</summary>
    public static string Text(string name) => Read(null, name, n => n.GetValue<string>(), "");

    /// <summary>A number ("numbers").</summary>
    public static double Number(string name) => Read("numbers", name, n => n.GetValue<double>(), 0.0);

    /// <summary>A top-level on/off switch (true or false); false when the file has none.</summary>
    public static bool Flag(string name) => Read(null, name, n => n.GetValue<bool>(), false);

    /// <summary>A top-level number; -1 when the file has none (the probe switches SkipMinChance and PaysOffMaxBars read it).</summary>
    public static double TopNumber(string name) => Read(null, name, n => n.GetValue<double>(), -1.0);

    /// <summary>A top-level object of name to number (the probe switch CalibratedBars reads it); empty when the file has none.</summary>
    public static Dictionary<string, double> NumberMap(string name) =>
        Read(null, name, n => n.AsObject().ToDictionary(p => p.Key, p => p.Value!.GetValue<double>()), new Dictionary<string, double>());

    /// <summary>A whole number ("numbers").</summary>
    public static int Int(string name) => (int)Math.Round(Number(name));

    /// <summary>A top-level list of whole numbers.</summary>
    public static int[] Ints(string name) =>
        Read<int[]>(null, name, n => n.AsArray().Select(e => e!.GetValue<int>()).ToArray(), []);

    /// <summary>A top-level object of id to words.</summary>
    public static Dictionary<string, string[]> Map(string name) =>
        Read(null, name, n => n.AsObject().ToDictionary(p => p.Key, p => Strings(p.Value!)),
            new Dictionary<string, string[]>());

    /// <summary>The needs: list name to [target, first act, last act].</summary>
    public static Dictionary<string, (int Target, int FirstAct, int LastAct)> Needs(string name) =>
        Read(null, name, n => n.AsObject().ToDictionary(p => p.Key,
                p => (p.Value![0]!.GetValue<int>(), p.Value[1]!.GetValue<int>(), p.Value[2]!.GetValue<int>())),
            new Dictionary<string, (int Target, int FirstAct, int LastAct)>());

    /// <summary>A number the file gives either directly or by the name of a "numbers" entry.</summary>
    private static int Count(JsonNode n) => n is JsonValue v && v.TryGetValue(out string? numberName)
        ? Int(numberName) : n.GetValue<int>();

    /// <summary>Card id to the number it needs: a whole number, or the name of a "numbers" entry.</summary>
    public static Dictionary<string, int> Counts(string name) =>
        Chain(name, o => o.ToDictionary(p => p.Key, p => Count(p.Value!)), new Dictionary<string, int>());

    /// <summary>Cards that only pay off with a lot of one thing behind them: per card id the synergy key, how many
    /// make it enough (number or "numbers" name), and the names of the "lines" said for one and for several.</summary>
    public static Dictionary<string, (string Key, int Enough, string One, string Many)> Hungry(string name) =>
        Chain(name, o => o.ToDictionary(p => p.Key, p => (p.Value!["key"]!.GetValue<string>(), Count(p.Value["enough"]!),
                Line(p.Value["one"]!.GetValue<string>()), Line(p.Value["many"]!.GetValue<string>()))),
            new Dictionary<string, (string Key, int Enough, string One, string Many)>());

    /// <summary>A top-level object made into <typeparamref name="T"/> from the file in use, else from the built-in
    /// one; a missing or malformed one counts as missing. Not remembered, since it may read "numbers" and "lines".</summary>
    private static T Chain<T>(string name, Func<JsonObject, T> make, T empty)
    {
        foreach (AdviceFile f in ReferenceEquals(Current, Builtin) ? new[] { Builtin } : new[] { Current, Builtin })
        {
            try
            {
                if (f.Root[name] is JsonObject o) return make(o);
            }
            catch (Exception)
            {
                // The next file has it.
            }
        }
        MissingNames[name] = 0;
        return empty;
    }

    /// <summary>The "solves" lists as the file in use has them; if it has none that parse, the built-in one's.
    /// Null only when neither does.</summary>
    public static SolveLists? Solves =>
        Current.Get(null, "solves", SolvesOf) as SolveLists ?? Builtin.Get(null, "solves", SolvesOf) as SolveLists;

    private static object? SolvesOf(JsonNode node) => SolveLists.Parse(Encoding.UTF8.GetBytes(node.ToJsonString()));
}
