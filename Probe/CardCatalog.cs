using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// Card facts for the shared rules (<see cref="CardJudge"/>) without the game: the site's card_data.json gives type,
/// rarity, energy, keywords and vars (upgraded values for an upgraded copy), and the game's decompiled card classes
/// give what card_data.json lacks, the target and GainsBlock. Cards the decompile has no class for fall back to a Block
/// var for GainsBlock and an enemy target (except the few known all-enemy cards).
/// </summary>
public sealed class CardCatalog
{
    /// <summary>Where the decompiled card classes are; the SMST_CARD_SOURCE environment variable overrides it.</summary>
    public const string DefaultSource = @"E:\GitHub repos\sts2-history-dashboard\pck_recover_full\src\Core\Models\Cards";

    private sealed record Source(string Target, bool GainsBlock, bool Shoot);

    private readonly JsonObject? _data;
    private readonly Dictionary<string, Source> _source = [];

    /// <summary>How many cards the decompile gave a target and GainsBlock for.</summary>
    public int FromSource => _source.Count;

    /// <param name="readTags">Read CardTag.Shoot from the decompiled classes (<see cref="CardFacts.Shoot"/>); the older Arrow tests turn it
    /// off so they keep testing the rules they were written for, not the Arrow balance.</param>
    public CardCatalog(JsonObject? data, string? sourceDir = null, bool readTags = true)
    {
        _data = data;
        sourceDir ??= Environment.GetEnvironmentVariable("SMST_CARD_SOURCE") ?? DefaultSource;
        if (!Directory.Exists(sourceDir)) return;
        foreach (string file in Directory.EnumerateFiles(sourceDir, "*.cs"))
        {
            string text = File.ReadAllText(file);
            if (Regex.Match(text, @"class (\w+)\s*:\s*CardModel") is not { Success: true } name ||
                Regex.Match(text, @"base\(\s*-?\d+\s*,\s*CardType\.\w+\s*,\s*CardRarity\.\w+\s*,\s*TargetType\.(\w+)") is not { Success: true } ctor)
                continue;
            string id = "CARD." + Regex.Replace(name.Groups[1].Value, "(?<!^)(?=[A-Z])", "_").ToUpperInvariant();
            _source[id] = new Source(ctor.Groups[1].Value, text.Contains("GainsBlock => true"),
                readTags && Regex.IsMatch(text, @"CanonicalTags[^;]*CardTag\.Shoot"));
        }
    }

    /// <summary>The card's pool in card_data ("colorless", a character, "curse", "event"...); "" when unknown.</summary>
    public string Pool(string id) => (string?)_data?[id]?["pool"] ?? "";

    /// <summary>A card the shop never stocks (curse, status, event, token, quest): the site's rule (run.py _not_shop_card), by pool or rarity.</summary>
    public bool NotShop(string id) => Pool(id).ToLowerInvariant() is "curse" or "status" or "event" or "token" or "quest"
        || (string?)_data?[id]?["rarity"] is "Curse" or "Status" or "Event" or "Token" or "Quest";

    /// <summary>The facts for a card. <paramref name="cost"/> stands in for the energy cost when card_data has none.</summary>
    public CardFacts Facts(SynergyItem item, int cost = 1)
    {
        JsonObject? data = _data?[item.Id]?.AsObject();
        bool upgraded = item.Upgraded;
        Dictionary<string, int> vars = [];
        foreach (string key in upgraded ? new[] { "vars", "varsUpgraded" } : new[] { "vars" })
            if (data?[key] is JsonObject set)
                foreach (var (name, value) in set) vars[name] = (int)(double)value!;
        JsonArray? words = (upgraded ? data?["keywordsUpgraded"] : null) as JsonArray ?? data?["keywords"] as JsonArray;
        HashSet<string> keywords = words?.Select(w => (string)w!).ToHashSet() ?? [];
        bool costsX = (bool)(data?["costsX"] ?? false);
        string target = _source.TryGetValue(item.Id, out Source? src) ? src.Target
            : Advice.AllEnemyTargets.Contains(item.Id) ? "AllEnemies" : "AnyEnemy";
        bool gainsBlock = src?.GainsBlock ?? vars.ContainsKey("Block");
        return new CardFacts(item, item.Name, (string?)data?["type"] ?? "", (string?)data?["rarity"] ?? "", costsX,
            costsX ? 0 : (int)(data?["energy"] ?? cost), (int)(data?["stars"] ?? -1), gainsBlock, target == "Self",
            target == "AllEnemies", keywords, vars, Colorless: (string?)data?["pool"] == "colorless", Shoot: src?.Shoot ?? false);
    }
}
