using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One character's figures in advice.json.</summary>
public sealed class AdviceChar
{
    [JsonPropertyName("lo")] public double Lo { get; init; }
    [JsonPropertyName("hi")] public double Hi { get; init; }
    [JsonPropertyName("sd")] public double Sd { get; init; }
    [JsonPropertyName("mc")] public double Mc { get; init; }
    [JsonPropertyName("skipRate")] public double SkipRate { get; init; }
    /// <summary>[skips, n] by target act ("1".."3").</summary>
    [JsonPropertyName("skip")] public Dictionary<string, double[]> Skip { get; init; } = [];
    /// <summary>[picks, offers] by card id.</summary>
    [JsonPropertyName("cards")] public Dictionary<string, double[]> Cards { get; init; } = [];
}

/// <summary>The card suggestions data (advice.json), as the site's build writes it.</summary>
public sealed class AdviceData
{
    public const int MaxUnzipped = 20 * 1024 * 1024;

    [JsonPropertyName("v")] public int Version { get; init; }
    [JsonPropertyName("tier")] public string Tier { get; init; } = "";
    [JsonPropertyName("built")] public string Built { get; init; } = "";
    [JsonPropertyName("kSd")] public double KSd { get; init; }
    [JsonPropertyName("threshold")] public double Threshold { get; init; }
    [JsonPropertyName("popGap")] public double PopGap { get; init; }
    [JsonPropertyName("cardPrior")] public double CardPrior { get; init; }
    [JsonPropertyName("skipPrior")] public double SkipPrior { get; init; }
    [JsonPropertyName("chars")] public Dictionary<string, AdviceChar> Chars { get; init; } = [];
    /// <summary>Lift by option card id, then by deck card id.</summary>
    [JsonPropertyName("pairs")] public Dictionary<string, Dictionary<string, double>> Pairs { get; init; } = [];

    /// <summary>The data in the bytes (gzip or plain), or null if they aren't a usable advice file.</summary>
    public static AdviceData? Parse(byte[] bytes)
    {
        try
        {
            if (bytes is [0x1f, 0x8b, ..])
            {
                using GZipStream zip = new(new MemoryStream(bytes), CompressionMode.Decompress);
                MemoryStream into = new();
                byte[] buffer = new byte[81920];
                int read;
                while ((read = zip.Read(buffer)) > 0)
                {
                    if (into.Length + read > MaxUnzipped) return null;
                    into.Write(buffer, 0, read);
                }
                bytes = into.ToArray();
            }
            AdviceData? data = JsonSerializer.Deserialize<AdviceData>(bytes);
            return data is { Version: 1 } && data.Chars != null && data.Pairs != null ? data : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The character's figures. The key may be "CHARACTER.IRONCLAD" or "IRONCLAD".</summary>
    public AdviceChar? Character(string id)
    {
        if (Chars.TryGetValue(id, out AdviceChar? found)) return found;
        const string Prefix = "CHARACTER.";
        string entry = id.StartsWith(Prefix, StringComparison.Ordinal) ? id[Prefix.Length..] : id;
        return Chars.GetValueOrDefault(entry) ?? Chars.GetValueOrDefault(Prefix + entry);
    }
}

/// <summary>What the scorer found. Arrays run over the offered cards in order, with skip last when it was offered.</summary>
public sealed record AdviceResult(
    double[] Raw, double[] S, double[] Pop, string? F1, string? F2, string? F4);

/// <summary>
/// Card suggestions: which offered card, if any, is clearly worse with this deck (F4 = worse by deck fit, and not
/// merely the least popular). Pure; no Godot or game code.
/// </summary>
public static class PickAdvice
{
    public const string Skip = "SKIP";
    private const double Tie = 1e-9;

    /// <summary>Null when the character isn't in the data.</summary>
    /// <param name="targetAct">1 to 3.</param>
    /// <param name="deck">Distinct card ids before the pick, curses included.</param>
    /// <param name="offered">The offered card ids (upgrades ignored).</param>
    public static AdviceResult? Score(AdviceData data, string character, int targetAct,
        IEnumerable<string> deck, IReadOnlyList<string> offered, bool canSkip)
    {
        if (data.Character(character) is not { } c || offered.Count == 0) return null;
        List<string> distinct = deck.Distinct().ToList();
        int n = offered.Count + (canSkip ? 1 : 0);

        double[] raw = new double[n], s = new double[n], pop = new double[n];
        for (int i = 0; i < offered.Count; i++)
        {
            double sum = 0;
            if (data.Pairs.GetValueOrDefault(offered[i]) is { } row)
                foreach (string d in distinct)
                    if (row.TryGetValue(d, out double lift)) sum += lift;
            raw[i] = sum;
            s[i] = Math.Clamp(sum, c.Lo, c.Hi) / c.Sd;
            pop[i] = c.Cards.GetValueOrDefault(offered[i]) is [var picks, var offers, ..]
                ? (picks + data.CardPrior * c.Mc) / (offers + data.CardPrior)
                : c.Mc;
        }
        if (canSkip)
        {
            // raw and s stay 0 for skip
            pop[n - 1] = c.Skip.GetValueOrDefault(targetAct.ToString()) is [var skips, var total, ..]
                ? (skips + data.SkipPrior * c.SkipRate) / (total + data.SkipPrior)
                : c.SkipRate;
        }

        string Id(int i) => i < offered.Count ? offered[i] : Skip;
        int? f2 = null, f1 = null;
        if (Lowest(s) is { } low && !(canSkip && low == n - 1) && low < offered.Count &&
            s.Max() - s[low] >= data.Threshold)
            f2 = low;
        if (Lowest(pop) is { } poor && pop.Max() - pop[poor] >= data.PopGap) f1 = poor;
        // "no flag if skip is or ties the minimum": Lowest returns null on any tie, so a tied skip never gets here.
        int? f4 = f2 != null && f2 != f1 ? f2 : null;
        return new AdviceResult(raw, s, pop, f1 is { } a ? Id(a) : null, f2 is { } b ? Id(b) : null,
            f4 is { } d2 ? Id(d2) : null);
    }

    /// <summary>The index of the single smallest value; null if two share it or there is only one.</summary>
    private static int? Lowest(double[] values)
    {
        if (values.Length < 2) return null;
        int low = 0;
        for (int i = 1; i < values.Length; i++)
            if (values[i] < values[low]) low = i;
        for (int i = 0; i < values.Length; i++)
            if (i != low && Math.Abs(values[i] - values[low]) <= Tie) return null;
        return low;
    }
}
