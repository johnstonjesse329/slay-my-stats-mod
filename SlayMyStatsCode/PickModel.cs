using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the pick model says about one reward screen.</summary>
/// <param name="Take">Per offered card, how likely winning runs are to take it here (0 to 1).</param>
/// <param name="Skip">How likely winning runs are to take nothing.</param>
/// <param name="SurePick">Index of the card that clears the model's sure-pick bar, or -1.</param>
/// <param name="SureSkip">True when no card is a sure pick and skipping clears the sure-skip bar.</param>
public sealed record PickCall(IReadOnlyList<double> Take, double Skip, int SurePick, bool SureSkip);

/// <summary>
/// Draft, for the owner to approve: the downloaded pick model (picks.json, trained on winning OP and Hype runs by
/// work/model/train.py in the site repo). It is trained and validated on fight rewards only (card grids use its take chances
/// with a lower bar cap, <see cref="PickMarks.GridValues"/>). It reads only what the game knows on a reward screen: character,
/// Ascension, act, floor, the deck and the offer. Everything else (card kinds, synergy keys, how often winners took
/// each card, the decision trees and the bars) comes from the file, so new data needs no mod update. A file with
/// another version loads as null and the rules carry on alone. No Godot or game code.
/// </summary>
public sealed class PickModel
{
    /// <summary>The file layout this code reads.</summary>
    public const int Version = 1;

    private sealed record CardRow(int Type, int Rarity, int Cost, int Kind, HashSet<string> Makes, HashSet<string> Uses);
    private sealed record Forest(double Base, List<double[][]> Trees);

    private static readonly CardRow Unknown = new(0, 0, -1, 0, [], []);
    private readonly Dictionary<string, CardRow> _cards = [];
    private readonly HashSet<string> _generic;
    private readonly List<string> _chars, _features, _skipFeatures;
    private readonly Dictionary<string, Dictionary<string, (double Seen, double Picked)>> _prior = [];
    private readonly double _priorWeight, _priorBase, _surePick, _sureSkip;
    private readonly Forest _card, _skip;
    private readonly int _basic, _rare;
    private readonly Dictionary<string, (double Pick, double Skip)> _gate = [];
    private readonly Dictionary<string, (double PickN, double SkipN)> _gateN = [];

    private PickModel(JsonObject file)
    {
        _features = file["features"]!.AsArray().Select(n => (string)n!).ToList();
        _skipFeatures = file["skipFeatures"]!.AsArray().Select(n => (string)n!).ToList();
        _chars = file["chars"]!.AsArray().Select(n => (string)n!).ToList();
        _generic = file["generic"]!.AsArray().Select(n => (string)n!).ToHashSet();
        _basic = (int)file["basic"]!;
        _rare = (int)file["rare"]!;
        foreach (var (id, row) in file["cards"]!.AsObject())
            _cards[id] = new((int)row![0]!, (int)row[1]!, (int)row[2]!, (int)row[3]!,
                row[4]!.AsArray().Select(n => (string)n!).ToHashSet(), row[5]!.AsArray().Select(n => (string)n!).ToHashSet());
        _priorWeight = (double)file["prior"]!["m"]!;
        _priorBase = (double)file["prior"]!["base"]!;
        foreach (var (name, table) in file["prior"]!["tables"]!.AsObject())
            _prior[name] = table!.AsObject().ToDictionary(p => p.Key, p => ((double)p.Value![0]!, (double)p.Value[1]!));
        _card = Read(file["card"]!);
        _skip = Read(file["skip"]!);
        _surePick = (double)file["sure"]!["pick"]!;
        _sureSkip = (double)file["sure"]!["skip"]!;
        foreach (var (who, g) in file["gate"]?.AsObject() ?? [])
        {
            _gate[who] = ((double)g!["pick"]![1]!, (double)g["skip"]![1]!);
            _gateN[who] = ((double)g["pick"]![0]!, (double)g["skip"]![0]!);
        }
        // The file's build time is epoch seconds; a date string (an early test file) reads as the oldest.
        Built = file["built"] is JsonValue built && built.TryGetValue(out long seconds) ? seconds : 0;
        Bar = file["bar"] is JsonValue bar && bar.TryGetValue(out double b) ? b : DefaultBar;
        MinScreens = file["minScreens"] is JsonValue min && min.TryGetValue(out double m) ? m : DefaultMinScreens;
        Likely = file["tiers"]?["likely"] is JsonValue likely && likely.TryGetValue(out double l) ? l : DefaultLikely;
        SkipMargin = file["skipMargin"] is JsonValue sm && sm.TryGetValue(out double s) ? s : DefaultSkipMargin;
    }

    /// <summary>How far the skip chance must beat the best card's take for a 1- or 2-bar Skip, when the file
    /// doesn't say ("skipMargin").</summary>
    public const double DefaultSkipMargin = 0.15;

    /// <summary>The file's "skipMargin", else <see cref="DefaultSkipMargin"/>.</summary>
    public double SkipMargin { get; }

    /// <summary>The confidence cut between two bars and one when the file has no "tiers".</summary>
    public const double DefaultLikely = 0.5;

    /// <summary>The file's "tiers": {"likely": n}: a best guess at or above this confidence gets two bars, below it one.</summary>
    public double Likely { get; }

    /// <summary>The bar and the screen count a gate must clear when the file doesn't say.</summary>
    public const double DefaultBar = 0.66, DefaultMinScreens = 20;

    /// <summary>When the file was built, in epoch seconds; 0 when the file gives no number.</summary>
    public long Built { get; }

    /// <summary>How often the model's sure calls must have been right for a character before they are shown.</summary>
    public double Bar { get; }

    /// <summary>How many (weighted) held-out screens a gate needs behind it.</summary>
    public double MinScreens { get; }

    /// <summary>Whether this character's sure picks (or, with <paramref name="skip"/>, sure skips) are good enough to
    /// show: right at least <see cref="Bar"/> of the time over at least <see cref="MinScreens"/> screens.</summary>
    public bool GateOn(string character, bool skip)
    {
        if (!_gate.TryGetValue(character, out var share)) return false;
        var (pickN, skipN) = _gateN[character];
        return skip ? share.Skip >= Bar && skipN >= MinScreens : share.Pick >= Bar && pickN >= MinScreens;
    }

    private static Forest Read(JsonNode forest) => new((double)forest["base"]!, forest["trees"]!.AsArray()
        .Select(t => t!.AsArray().Select(n => n!.AsArray().Select(v => (double)v!).ToArray()).ToArray()).ToList());

    /// <summary>The model, or null when the file is missing a part or has another version.</summary>
    public static PickModel? Parse(JsonObject? file)
    {
        try { return file != null && (int?)file["v"] == Version ? new PickModel(file) : null; }
        catch (Exception e) when (e is InvalidOperationException or NullReferenceException or FormatException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>How often the model's sure calls were right for this character on runs it had not seen
    /// (pick, skip); (0, 0) for a character the file does not cover.</summary>
    public (double Pick, double Skip) Gate(string character) => _gate.GetValueOrDefault(character);

    private static double Score(Forest forest, double[] x)
    {
        double raw = forest.Base;
        foreach (double[][] tree in forest.Trees)
        {
            int at = 0;
            while (tree[at][0] >= 0) at = (int)(x[(int)tree[at][0]] <= tree[at][1] ? tree[at][2] : tree[at][3]);
            raw += tree[at][1];
        }
        return 1 / (1 + Math.Exp(-raw));
    }

    private double Prior(string table, string key) =>
        _prior[table].TryGetValue(key, out var seen)
            ? (seen.Picked + _priorWeight * _priorBase) / (seen.Seen + _priorWeight) : _priorBase;

    private CardRow Row(string id) => _cards.GetValueOrDefault(id, Unknown);

    /// <summary>The deck cards an offered card links to, as the model's card table sees it: the offered card MAKES a
    /// non-generic key that the deck card USES, or USES one the deck card MAKES. Basic cards never link. Each deck
    /// card id comes once, in deck order, with the keys they share (sorted); an id the table doesn't know has none.</summary>
    public IReadOnlyList<(string Id, IReadOnlyList<string> Keys)> Links(string offered, IEnumerable<string> deck)
    {
        CardRow card = Row(offered);
        List<(string, IReadOnlyList<string>)> found = [];
        foreach (string id in deck.Distinct())
        {
            CardRow other = Row(id);
            if (other.Rarity == _basic) continue;
            List<string> keys = card.Makes.Intersect(other.Uses).Union(card.Uses.Intersect(other.Makes))
                .Where(k => !_generic.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
            if (keys.Count > 0) found.Add((id, keys));
        }
        return found;
    }

    /// <summary>The call for one reward screen. <paramref name="deck"/> and <paramref name="offered"/> hold card ids
    /// with their upgrade level. Mirrors screen_rows() in train.py line for line; the probe's "picks" command checks
    /// the two give the same numbers.</summary>
    public PickCall Call(string character, int ascension, int act, int floor,
        IReadOnlyList<(string Id, int Level)> deck, IReadOnlyList<(string Id, int Level)> offered)
    {
        List<string> added = deck.Select(c => c.Id).Where(id => Row(id).Rarity != _basic).ToList();
        Dictionary<string, int> makes = [], uses = [], all = [], makesAny = [], usesAny = [];
        static void Add(Dictionary<string, int> into, string key) => into[key] = into.GetValueOrDefault(key) + 1;
        foreach (string id in added)
        {
            CardRow row = Row(id);
            foreach (string k in row.Makes) Add(makesAny, k);
            foreach (string k in row.Uses) Add(usesAny, k);
            foreach (string k in row.Makes.Where(k => !_generic.Contains(k))) Add(makes, k);
            foreach (string k in row.Uses.Where(k => !_generic.Contains(k))) Add(uses, k);
            foreach (string k in row.Makes.Union(row.Uses).Where(k => !_generic.Contains(k))) Add(all, k);
        }
        int planCount = 0;
        string? planKey = null;
        foreach (string k in makes.Keys.Where(uses.ContainsKey))
            if (planKey == null || all[k] > planCount || (all[k] == planCount && string.CompareOrdinal(k, planKey) > 0))
                (planCount, planKey) = (all[k], k);
        int[] kinds = new int[4], types = new int[8];
        foreach (string id in added)
        {
            kinds[Row(id).Kind]++;
            types[Math.Min(Row(id).Type, 7)]++;
        }

        Dictionary<string, double> shared = new()
        {
            ["ascension"] = ascension, ["act"] = act, ["floor"] = floor, ["n_offered"] = offered.Count,
            ["added"] = added.Count, ["plan_n"] = planCount,
            ["deck_def"] = kinds[1], ["deck_util"] = kinds[2], ["deck_dmg"] = kinds[3], ["deck_other"] = kinds[0],
            ["deck_powers"] = types[3], ["deck_attacks"] = types[1], ["deck_skills"] = types[2],
            ["n_up"] = deck.Count(c => c.Level > 0), ["max_level"] = deck.Count == 0 ? 0 : deck.Max(c => c.Level),
            ["character"] = Math.Max(0, _chars.IndexOf(character)),
        };
        List<double> take = [];
        double fitting = 0, rares = 0, copiesMax = 0;
        foreach ((string id, int level) in offered)
        {
            CardRow row = Row(id);
            bool fits = planKey != null && (row.Makes.Contains(planKey) || row.Uses.Contains(planKey));
            int copies = deck.Count(c => c.Id == id);
            Dictionary<string, double> x = new(shared)
            {
                ["cost"] = row.Cost, ["upgraded"] = level > 0 ? 1 : 0, ["fits"] = fits ? 1 : 0, ["copies"] = copies,
                ["same_kind"] = kinds[row.Kind], ["same_type"] = types[Math.Min(row.Type, 7)],
                ["feeders"] = row.Uses.Where(k => !_generic.Contains(k)).Sum(k => makes.GetValueOrDefault(k)),
                ["users"] = row.Makes.Where(k => !_generic.Contains(k)).Sum(k => uses.GetValueOrDefault(k)),
                ["feeders_all"] = row.Uses.Sum(k => makesAny.GetValueOrDefault(k)),
                ["users_all"] = row.Makes.Sum(k => usesAny.GetValueOrDefault(k)),
                ["type"] = row.Type, ["rarity"] = row.Rarity, ["kind"] = row.Kind,
                ["p_card"] = Prior("p_card", $"{character}|{id}"),
                ["p_card_act"] = Prior("p_card_act", $"{character}|{id}|{act}"),
                ["p_card_fit"] = Prior("p_card_fit", $"{character}|{id}|{(fits ? 1 : 0)}"),
            };
            take.Add(Score(_card, _features.Select(f => x[f]).ToArray()));
            fitting += fits ? 1 : 0;
            rares += row.Rarity == _rare ? 1 : 0;
            copiesMax = Math.Max(copiesMax, copies);
        }
        Dictionary<string, double> screen = new(shared)
        {
            ["pmax"] = take.Count == 0 ? 0 : take.Max(), ["psum"] = take.Sum(),
            ["pmean"] = take.Count == 0 ? 0 : take.Average(), ["nfit"] = fitting, ["nrare"] = rares, ["ncopy"] = copiesMax,
        };
        double skip = Score(_skip, _skipFeatures.Select(f => screen[f]).ToArray());
        int best = take.Count == 0 ? -1 : take.IndexOf(take.Max());
        int sure = best >= 0 && take[best] >= _surePick ? best : -1;
        return new(take, skip, sure, sure < 0 && skip >= _sureSkip);
    }
}
