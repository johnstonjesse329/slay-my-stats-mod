using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The suggestion a reward screen carried when the mimic read it, as the training rows hold it.</summary>
/// <param name="Card">The suggested offered index, -1 for Skip; null when there was none.</param>
public sealed record MimicSugg(int? Card, double Bars);

/// <summary>One card reward screen in the training layout (the field names in the file are the training run's:
/// act, floor, hp, max_hp, gold, cards, upg, deck, relics, screen, n_fights, take, skipChance, states, sugg).</summary>
/// <param name="Cards">The offered cards, bare ids ("ANTICIPATE").</param>
/// <param name="Upg">The offered cards' upgrade levels.</param>
/// <param name="Deck">The deck, bare ids, "NAME+" for upgraded once and "NAME+n" for n of 2 or more, sorted ordinally.</param>
/// <param name="Screen">"fight_reward" or "event_reward".</param>
/// <param name="Take">The native model's take chance per offered card; null when there is none.</param>
/// <param name="SkipChance">The native model's skip chance; null when it had no model for the screen.</param>
/// <param name="States">Each offered card's rule state name ("Plain", "Need"...); null when not given.</param>
public sealed record MimicRow(int Act, int Floor, int Hp, int MaxHp, int Gold, IReadOnlyList<string> Cards,
    IReadOnlyList<int> Upg, IReadOnlyList<string> Deck, IReadOnlyList<string> Relics, string Screen, int NFights,
    IReadOnlyList<double>? Take, double? SkipChance, IReadOnlyList<string>? States, MimicSugg? Sugg)
{
    public const string FightReward = "fight_reward", EventReward = "event_reward";

    /// <summary>The id without its type prefix: everything up to the first '.' goes ("CARD.STRIKE_SILENT" -> "STRIKE_SILENT").</summary>
    public static string Bare(string id) => id[(id.IndexOf('.') + 1)..];

    /// <summary>The row for a screen from what the game gives: ids with their prefixes and levels.</summary>
    public static MimicRow From(int act, int floor, int hp, int maxHp, int gold,
        IEnumerable<(string Id, int Level)> offered, IEnumerable<(string Id, int Level)> deck, IEnumerable<string> relics,
        bool afterFight, int fights, IReadOnlyList<double>? take, double? skipChance, IReadOnlyList<string>? states, MimicSugg? sugg)
    {
        List<(string Id, int Level)> cards = offered.ToList();
        List<string> held = deck.Select(c => Bare(c.Id) + (c.Level <= 0 ? "" : c.Level == 1 ? "+" : "+" + c.Level.ToString(CultureInfo.InvariantCulture))).ToList();
        held.Sort(StringComparer.Ordinal);
        return new(act, floor, hp, maxHp, gold, cards.Select(c => Bare(c.Id)).ToList(), cards.Select(c => c.Level).ToList(), held,
            relics.Select(Bare).ToList(), afterFight ? FightReward : EventReward, fights, take, skipChance, states, sugg);
    }

    /// <summary>How rows are written: "+" and the like stay as they are, so a line reads like the training rows.</summary>
    public static readonly JsonSerializerOptions Plain = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>The row as one JSON object with the training run's field names.</summary>
    public JsonObject ToJson()
    {
        JsonArray Strings(IEnumerable<string> s) => new([.. s.Select(x => (JsonNode?)JsonValue.Create(x))]);
        JsonArray Numbers(IEnumerable<double> s) => new([.. s.Select(x => (JsonNode?)JsonValue.Create(x))]);
        return new JsonObject
        {
            ["act"] = Act, ["floor"] = Floor, ["hp"] = Hp, ["max_hp"] = MaxHp, ["gold"] = Gold,
            ["cards"] = Strings(Cards), ["upg"] = new JsonArray([.. Upg.Select(x => (JsonNode?)JsonValue.Create(x))]),
            ["deck"] = Strings(Deck), ["relics"] = Strings(Relics), ["screen"] = Screen, ["n_fights"] = NFights,
            ["take"] = Take == null ? null : Numbers(Take), ["skipChance"] = SkipChance,
            ["states"] = States == null ? null : Strings(States),
            ["sugg"] = Sugg == null ? null : new JsonObject { ["card"] = Sugg.Card, ["bars"] = Sugg.Bars },
        };
    }

    /// <summary>A row from its JSON (the parity fixture's); numbers may be written as integers or decimals.</summary>
    public static MimicRow FromJson(JsonElement e)
    {
        static int Int(JsonElement x) => (int)x.GetDouble();
        static List<string> Strings(JsonElement x) => x.EnumerateArray().Select(s => s.GetString()!).ToList();
        static JsonElement? Get(JsonElement o, string name) =>
            o.TryGetProperty(name, out JsonElement v) && v.ValueKind != JsonValueKind.Null ? v : null;
        MimicSugg? sugg = null;
        if (Get(e, "sugg") is { } s)
            sugg = new(Get(s, "card") is { } c ? Int(c) : null, Get(s, "bars") is { } b ? b.GetDouble() : 0);
        return new(Int(e.GetProperty("act")), Int(e.GetProperty("floor")), Int(e.GetProperty("hp")), Int(e.GetProperty("max_hp")),
            Int(e.GetProperty("gold")), Strings(e.GetProperty("cards")), e.GetProperty("upg").EnumerateArray().Select(Int).ToList(),
            Strings(e.GetProperty("deck")), Strings(e.GetProperty("relics")), e.GetProperty("screen").GetString()!,
            Int(e.GetProperty("n_fights")), Get(e, "take") is { } t ? t.EnumerateArray().Select(x => x.GetDouble()).ToList() : null,
            Get(e, "skipChance")?.GetDouble(), Get(e, "states") is { } st ? Strings(st) : null, sugg);
    }
}

/// <summary>What the mimic made of a screen.</summary>
/// <param name="Choice">The offered index it picks, or -1 for Skip.</param>
/// <param name="P">The probability of that choice.</param>
/// <param name="Probs">The probability of each offered card in order, then Skip.</param>
/// <param name="Cut">The character's confidence cut.</param>
public sealed record MimicCall(int Choice, double P, IReadOnlyList<double> Probs, double Cut)
{
    /// <summary>The mimic only speaks when it is at least as sure as the cut (inclusive).</summary>
    public bool Speaks => P >= Cut;
}

/// <summary>
/// A local test option: a linear softmax per character that copies a strong bot's card reward choice (an offered
/// card or Skip) from the screen. The features and the sum are a port of the reference scorer (spirenet
/// <c>smst_mimic.py</c>); data/mimic.json holds the trained weights, the confidence cuts and the card lists the
/// features read. Probe test "mimic" holds the port to the reference screen by screen. No Godot or game code.
/// </summary>
public sealed class Mimic
{
    private static readonly string[] Starters = ["STRIKE_", "DEFEND_"];

    private readonly List<string> _jobs;
    private readonly Dictionary<string, HashSet<string>> _jobset;
    private readonly Dictionary<string, double> _cuts;
    private readonly Dictionary<string, Dictionary<string, double>> _weights;

    /// <summary>A short fingerprint of the data file, written to the log so a line can be traced to the weights it used.</summary>
    public string Hash { get; }

    private Mimic(List<string> jobs, Dictionary<string, HashSet<string>> jobset, Dictionary<string, double> cuts,
        Dictionary<string, Dictionary<string, double>> weights, string hash)
    {
        _jobs = jobs;
        _jobset = jobset;
        _cuts = cuts;
        _weights = weights;
        Hash = hash;
    }

    /// <summary>The characters that have a table.</summary>
    public IEnumerable<string> Characters => _weights.Keys;

    public bool Has(string character) => _weights.ContainsKey(character.ToUpperInvariant()) && _cuts.ContainsKey(character.ToUpperInvariant());

    public double Cut(string character) => _cuts[character.ToUpperInvariant()];

    /// <summary>The table built into the .dll (data/mimic.json); null when this build lacks it or it can't be read.</summary>
    public static Mimic? Builtin => _builtin ??= LoadBuiltin();
    private static Mimic? _builtin;

    private static Mimic? LoadBuiltin()
    {
        using Stream? from = typeof(Mimic).Assembly.GetManifestResourceStream("mimic.json");
        if (from == null) return null;
        using StreamReader reader = new(from);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads the file's text; null when it is not the expected shape.</summary>
    public static Mimic? Parse(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            List<string> jobs = [];
            Dictionary<string, HashSet<string>> jobset = [];
            foreach (JsonProperty p in root.GetProperty("solves").EnumerateObject())
            {
                if (p.Value.ValueKind != JsonValueKind.Array) continue;
                jobs.Add(p.Name);
                jobset[p.Name] = p.Value.EnumerateArray().Select(c => MimicRow.Bare(c.GetString()!)).ToHashSet(StringComparer.Ordinal);
            }
            Dictionary<string, double> cuts = root.GetProperty("cuts").EnumerateObject()
                .ToDictionary(p => p.Name.ToUpperInvariant(), p => p.Value.GetDouble());
            Dictionary<string, Dictionary<string, double>> weights = [];
            foreach (JsonProperty p in root.GetProperty("chars").EnumerateObject())
            {
                string[] names = p.Value.GetProperty("features").EnumerateArray().Select(x => x.GetString()!).ToArray();
                double[] values = p.Value.GetProperty("weights").EnumerateArray().Select(x => x.GetDouble()).ToArray();
                if (names.Length != values.Length) return null;
                Dictionary<string, double> w = new(names.Length, StringComparer.Ordinal);
                for (int i = 0; i < names.Length; i++) w[names[i]] = values[i];
                weights[p.Name.ToUpperInvariant()] = w;
            }
            if (weights.Count == 0) return null;
            string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json))).ToLowerInvariant()[..12];
            return new Mimic(jobs, jobset, cuts, weights, hash);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- features (a port of the reference scorer's)

    private Dictionary<string, double> Features(MimicRow r, int i, Dictionary<string, int> cnt, Dictionary<string, int> jobc, int n, int starters)
    {
        int a = r.Act;
        string act = a.ToString(CultureInfo.InvariantCulture);
        Dictionary<string, double> f = new(StringComparer.Ordinal);
        if (i < 0)
        {
            f["s:bias"] = 1;
            f[$"s:act={act}"] = 1;
            f["s:floor"] = r.Floor / 50.0;
            f["s:deck"] = n / 30.0;
            f[$"s:deck|act={act}"] = n / 30.0;
            f["s:hpfrac"] = r.Hp / (double)Math.Max(r.MaxHp, 1);
            f["s:gold"] = Math.Min(r.Gold, 500) / 300.0;
            f["s:starters"] = starters / (double)n;
            f[$"s:screen={r.Screen}"] = 1;
            f["s:nfights"] = r.NFights / 20.0;
            if (r.SkipChance is { } skip) f["s:skipChance"] = skip;
            else f["s:noModel"] = 1;
            if (r.Sugg is { Card: -1 } s)
            {
                f["s:suggSkip"] = 1;
                f["s:suggSkipBars"] = s.Bars;
            }
            foreach (string j in _jobs)
                if (jobc[j] != 0) f[$"s:deckjob={j}"] = jobc[j] / (double)n;
            foreach (string rel in r.Relics) f[$"s:rel={rel}"] = 1;
            return f;
        }
        string cid = r.Cards[i];
        int c = cnt.GetValueOrDefault(cid);
        f[$"c:id={cid}"] = 1;
        f[$"c:id={cid}|act={act}"] = 1;
        if (c != 0) f[$"c:id={cid}|have"] = 1;
        f["c:copies"] = Math.Min(c, 3);
        f["c:upg"] = i < r.Upg.Count ? r.Upg[i] : 0;
        f[$"c:act={act}|deck"] = n / 30.0;
        foreach (string j in _jobs)
        {
            if (!_jobset[j].Contains(cid)) continue;
            f[$"c:job={j}"] = 1;
            f[$"c:job={j}|act={act}"] = 1;
            f[$"c:job={j}|deckfrac"] = jobc[j] / (double)n;
            f[$"c:job={j}|deckcnt"] = Math.Min(jobc[j], 8) / 8.0;
        }
        if (r.Take is { Count: > 0 } take)
        {
            f["c:take"] = take[i];
            f["c:takeTop"] = take[i] == take.Max() ? 1 : 0;
        }
        if (r.States is { Count: > 0 } states) f[$"c:state={states[i]}"] = 1;
        if (r.Sugg is { } sg && sg.Card == i)
        {
            f["c:sugg"] = 1;
            f["c:suggBars"] = sg.Bars;
        }
        return f;
    }

    // ---------------------------------------------------------------- scoring

    /// <summary>The softmax over the options in training order: the offered cards in offer order, then Skip.</summary>
    public List<double> Probs(string character, MimicRow r)
    {
        Dictionary<string, double> w = _weights[character.ToUpperInvariant()];
        int n = Math.Max(r.Deck.Count, 1);
        Dictionary<string, int> cnt = [];
        foreach (string d in r.Deck) cnt[d] = cnt.GetValueOrDefault(d) + 1;
        Dictionary<string, int> jobc = _jobs.ToDictionary(j => j, j => cnt.Where(p => _jobset[j].Contains(p.Key)).Sum(p => p.Value));
        int starters = cnt.Where(p => Starters.Any(s => p.Key.StartsWith(s, StringComparison.Ordinal))).Sum(p => p.Value);
        List<double> u = [];
        for (int i = 0; i <= r.Cards.Count; i++)
        {
            double sum = 0;
            foreach ((string name, double v) in Features(r, i == r.Cards.Count ? -1 : i, cnt, jobc, n, starters))
                if (v != 0) sum += w.GetValueOrDefault(name) * v;
            u.Add(sum);
        }
        double m = u.Max();
        List<double> e = u.Select(x => Math.Exp(x - m)).ToList();
        double z = e.Sum();
        return e.Select(x => x / z).ToList();
    }

    /// <summary>The choice (an offered index or -1 for Skip, the first of equal maxima), its probability and the cut.</summary>
    public MimicCall Pick(string character, MimicRow r)
    {
        List<double> p = Probs(character, r);
        int k = 0;
        for (int j = 1; j < p.Count; j++)
            if (p[j] > p[k]) k = j;
        return new(k < r.Cards.Count ? k : -1, p[k], p, Cut(character));
    }

    // ---------------------------------------------------------------- the decision for a screen

    /// <summary>What the mimic says for a screen; null when it is off, has no table or no table for the character.</summary>
    public static MimicCall? Decide(Mimic? table, bool on, string character, MimicRow row) =>
        on && table != null && table.Has(character) ? table.Pick(character, row) : null;

    /// <summary>From this chance up the mimic's choice shows 3 bars; from its cut up to this, 2.</summary>
    public const double SureP = 0.90;

    /// <summary>The suggestion the screen shows when the mimic is on: its choice at 3 bars when p is at least <see cref="SureP"/>, else 2, when it speaks (the native
    /// call's take and skip chances stay for other readers), none when it does not.</summary>
    public static Suggestion? Replace(Suggestion? native, MimicCall call) =>
        call.Speaks
            ? new(call.Choice, call.P >= SureP ? 3 : 2, call.P, native?.Take ?? [], native?.Skip ?? 0, native?.ModelBuilt ?? 0, Path: PathMimic)
            : null;

    public const string PathMimic = "mimic";

    /// <summary>One line of the local log: when, which advice and data, the character, the row and the answer.</summary>
    public static string LogLine(DateTime time, string advice, string dataHash, string character, MimicRow row, MimicCall call) =>
        new JsonObject
        {
            ["time"] = time.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture), ["advice"] = advice, ["mimic"] = dataHash,
            ["character"] = character, ["row"] = row.ToJson(),
            ["probs"] = new JsonArray([.. call.Probs.Select(x => (JsonNode?)JsonValue.Create(x))]),
            ["choice"] = call.Choice, ["p"] = call.P, ["cut"] = call.Cut, ["speaks"] = call.Speaks,
        }.ToJsonString(MimicRow.Plain);
}
