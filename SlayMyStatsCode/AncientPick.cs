using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the bot would take on a Neow or Ancient relic screen (<c>data/ancients.json</c>), as a plain decision with no
/// game or Godot code: the offered relics are scored from the table, a softmax over the screen gives each its weight, and the
/// top one is always suggested. When its weight is under the table's threshold the call is marked <see cref="BelowCut"/> (a
/// near tie), for the help log only; the screen shows the same row.</summary>
public sealed record AncientCall(int Pick, string? Reason, double Weight, IReadOnlyList<double> Weights,
    bool BelowCut = false, IReadOnlyList<string>? Missing = null, bool UnknownEncounter = false)
{
    /// <summary>Whether there is a pick: false only for "unknown" (the encounter or a relic is not in the table).</summary>
    public bool Suggests => Pick >= 0;
}

/// <summary>The bot's table for relic screens: scores per encounter and relic, an offset per character, and the weight the top
/// option needs.</summary>
public sealed class AncientPick
{
    /// <summary>The words over the tip.</summary>
    public const string TipTitle = "Relic suggestions";

    /// <summary>The bars the suggestion shows: always one (a bot's pick is never a sure call).</summary>
    public const int Bars = 1;

    /// <summary>The weight the top option needs when the file gives none.</summary>
    public const double DefaultThreshold = 0.70;

    private readonly Dictionary<string, double> _global;
    private readonly Dictionary<string, double> _char;

    public double Threshold { get; }

    public int Entries => _global.Count;

    private AncientPick(double threshold, Dictionary<string, double> global, Dictionary<string, double> chars)
    {
        Threshold = threshold;
        _global = global;
        _char = chars;
    }

    /// <summary>The table built into the .dll (data/ancients.json); null when this build lacks it or it can't be read.</summary>
    public static AncientPick? Builtin => _builtin ??= LoadBuiltin();
    private static AncientPick? _builtin;

    private static AncientPick? LoadBuiltin()
    {
        using Stream? from = typeof(AncientPick).Assembly.GetManifestResourceStream("ancients.json");
        if (from == null) return null;
        using StreamReader reader = new(from);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>Reads the file's text; null when it is not the expected shape.</summary>
    public static AncientPick? Parse(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            static Dictionary<string, double> Numbers(JsonElement e) =>
                e.ValueKind == JsonValueKind.Object ? e.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.Number)
                    .ToDictionary(p => p.Name, p => p.Value.GetDouble()) : [];
            Dictionary<string, double> global = root.TryGetProperty("global", out JsonElement g) ? Numbers(g) : [];
            if (global.Count == 0) return null;
            Dictionary<string, double> chars = root.TryGetProperty("char", out JsonElement c) ? Numbers(c) : [];
            double threshold = root.TryGetProperty("threshold", out JsonElement t) && t.ValueKind == JsonValueKind.Number
                ? t.GetDouble() : DefaultThreshold;
            return new AncientPick(threshold, global, chars);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Why this screen gets no offer at all (not even a "tie"): "multiplayer", "modifiers" (a run with modifiers or Blitz,
    /// where Neow shows modifier options) or "no-relic" (an option that is not a relic); null when the screen is one to judge.</summary>
    public static string? SkipReason(int players, bool modifiers, IReadOnlyList<string?> relicIds)
    {
        if (players > 1) return "multiplayer";
        if (modifiers) return "modifiers";
        if (relicIds.Count == 0 || relicIds.Any(string.IsNullOrEmpty)) return "no-relic";
        return null;
    }

    /// <summary>What a relic screen does, by <see cref="SkipReason"/> and whether the bot has a pick on it. Our own table is solo-only, so "multiplayer" only
    /// withholds ours ("show bot" when the bot has a pick, else "none"); the bot's pick is never dropped for it. Any other reason skips the screen.</summary>
    public static (string Action, string? Reason) Display(int players, bool modifiers, IReadOnlyList<string?> relicIds, bool botPick)
    {
        string? reason = SkipReason(players, modifiers, relicIds);
        if (reason == null) return ("show", null);
        if (reason == "multiplayer") return (botPick ? "show bot" : "none", reason);
        return ("skip", reason);
    }

    /// <summary>The call for one screen: <paramref name="encounter"/> like "NEOW", <paramref name="character"/> like "IRONCLAD",
    /// the offered relic ids like "GOLDEN_PEARL" in the order offered.</summary>
    public AncientCall Decide(string encounter, string character, IReadOnlyList<string> relicIds)
    {
        string[] missing = relicIds.Where(r => !_global.ContainsKey($"{encounter}|{r}")).ToArray();
        if (relicIds.Count == 0 || missing.Length > 0)
            return new AncientCall(-1, "unknown", 0, [], Missing: missing,
                UnknownEncounter: !_global.Keys.Any(k => k.StartsWith(encounter + "|", StringComparison.Ordinal)));
        double[] scores = relicIds.Select(r => _global[$"{encounter}|{r}"] + _char.GetValueOrDefault($"{encounter}|{character}|{r}")).ToArray();
        double top = scores.Max();
        double[] exp = scores.Select(s => Math.Exp(s - top)).ToArray();
        double sum = exp.Sum();
        double[] weights = exp.Select(e => e / sum).ToArray();
        int best = Array.IndexOf(weights, weights.Max());
        return new AncientCall(best, null, weights[best], weights, BelowCut: weights[best] < Threshold);
    }

    /// <summary>The one row of the tip: the bars image (null leaves it out) and the relic's in-game name.</summary>
    public static string Row(Func<int, string?> barsMarkup, string relicName)
    {
        string? image = barsMarkup(Bars);
        string name = $"[gold]{relicName}[/gold]";
        return image == null ? name : $"{image} {name}";
    }
}
