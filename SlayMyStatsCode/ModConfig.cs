using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// SlayMyStats.config.json, shipped next to the mod's .dll, with the player's own config.json in
/// %APPDATA%\SlayTheSpire2\steam\<your Steam ID>\mod_data\slaymystats-9acc95b6b7835a12\data laid over it: each key the player sets replaces the shipped one, so
/// {"enabled": false} on its own turns uploads off and keeps the shipped endpoints. The player's file lives
/// apart because Steam replaces the mod's folder on every Workshop update. Without either, or with
/// "enabled": false, the mod sends nothing.
/// </summary>
public sealed class ModConfig
{
    public const string FileName = "SlayMyStats.config.json";
    public const string UserFileName = "config.json";

    [JsonPropertyName("enabled")]
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Where every run goes, by name: each one an ingest function's mod address, e.g.
    /// "prod": "https://example.lambda-url.us-west-2.on.aws/mod". The name marks that site's lines in the log
    /// and names its queue folder, so it is kept to a-z, 0-9 and "-".
    /// </summary>
    [JsonPropertyName("endpoints")]
    public Dictionary<string, string> Endpoints { get; set; } = [];

    /// <summary>
    /// The address of each site's pages, by the same names as "endpoints", e.g. "test": "https://example.com". The
    /// mod reads the result of each upload from there. "prod" needs none: it is the address of "statsUrl". A site
    /// with neither is uploaded to as before, and its results are not read.
    /// </summary>
    [JsonPropertyName("sites")]
    public Dictionary<string, string> Sites { get; set; } = [];

    /// <summary>Optional named endpoint for feedback, independent of the upload switch.</summary>
    [JsonPropertyName("feedbackSite")]
    public string? FeedbackSite { get; set; }

    /// <summary>The ingest address feedback goes to: "feedbackSite", else "prod". Null, so feedback can't be sent,
    /// when that name has no endpoint; another site is never used in its place.</summary>
    public string? FeedbackAddress() => Endpoints.GetValueOrDefault(FeedbackSite ?? "prod");

    /// <summary>
    /// Whether to lift a modded profile to the standard one's progress (see ProgressCarryPatch). On unless a
    /// config file sets "carry_progress": false; the player's file wins over the shipped one.
    /// </summary>
    public static bool CarryProgressEnabled(string userFolder, string modFolder) =>
        Layered("carry_progress", true, userFolder, modFolder);

    /// <summary>
    /// For the author and testers: "debug": true turns on RunHealth's checks and sends their findings with each
    /// run. Off unless set, and left out of the generated config so players don't see it.
    /// </summary>
    public static bool DebugEnabled(string userFolder, string modFolder) =>
        Layered("debug", false, userFolder, modFolder);

    /// <summary>
    /// A local test option: "mimic_picks": true makes the card reward suggestion copy a bot's choice (see <see cref="Mimic"/>) and
    /// keeps a local log of each screen it read. Off unless set, read at launch, and left out of the generated config.
    /// </summary>
    public static bool MimicPicks(string userFolder, string modFolder) =>
        Layered("mimic_picks", false, userFolder, modFolder);

    /// <summary>
    /// "bot_picks": the bot's network answers on the screens it covers and its pick is the suggestion, ours standing in where it has none. On unless
    /// a config file sets it false; read at launch. The network's files must be in the mod's botnet folder and match botnet_manifest.json.
    /// </summary>
    public static bool BotPicksEnabled(string userFolder, string modFolder) =>
        Layered("bot_picks", true, userFolder, modFolder);

    /// <summary>
    /// How "bot_picks" came to be what it is, so a bot that is down is told apart from one the player turned off: only an explicit false in a config
    /// file is an opt-out. A missing key (default on), a value that isn't true or false, and a file that won't parse are never an opt-out.
    /// </summary>
    public static BotSwitch BotPicksSwitch(string userFolder, string modFolder) =>
        ClassifyBool("bot_picks", true, userFolder, modFolder);

    /// <summary>The same layering as <see cref="Layered{T}"/>, remembering which file set the value and what was wrong with the others.</summary>
    public static BotSwitch ClassifyBool(string key, bool fallback, string userFolder, string modFolder)
    {
        bool value = fallback;
        string? by = null;
        List<string> problems = [];
        foreach (string file in new[] { Path.Combine(modFolder, FileName), Path.Combine(userFolder, UserFileName) })
        {
            string shown = ModFiles.Show(file);
            try
            {
                if (!ModFiles.Exists(file)) continue;
                if (JsonNode.Parse(ModFiles.ReadAllText(file), documentOptions: Lenient) is not JsonObject layer)
                {
                    problems.Add($"{shown} isn't a JSON object");
                    continue;
                }
                if (!layer.ContainsKey(key)) continue;
                if (layer[key] is JsonValue v && v.TryGetValue(out bool b)) { value = b; by = shown; }
                else problems.Add($"{shown}: \"{key}\" is not true or false");
            }
            catch (Exception e)
            {
                problems.Add($"{shown} can't be read ({e.GetType().Name}: {e.Message})");
            }
        }

        BotSwitchKind kind = by == null ? (problems.Count > 0 ? BotSwitchKind.Invalid : BotSwitchKind.Default)
            : value ? BotSwitchKind.On : BotSwitchKind.Off;
        return new BotSwitch(value, kind, by, key, problems.Count > 0 ? string.Join("; ", problems) : null);
    }

    /// <summary>
    /// For the author: "botnet_log": true writes the network's pick for each screen it answers to a local file (botnet_log.jsonl). It only decides
    /// whether the file is written; "bot_picks" starts the network. Off unless set; nothing in the file is uploaded.
    /// </summary>
    public static bool BotnetLogEnabled(string userFolder, string modFolder) =>
        Layered("botnet_log", false, userFolder, modFolder);

    /// <summary>
    /// Where the in-game stats snapshot is downloaded from (see PackStore); the built-in address if no config file names a usable one. The
    /// player's file wins over the shipped one, and "enabled": false, which stops uploads, doesn't affect it.
    /// </summary>
    public static Uri? StatsUrl(string userFolder, string modFolder) =>
        Uri.TryCreate(Layered("statsUrl", "", userFolder, modFolder), UriKind.Absolute, out Uri? url) &&
        url.Scheme is "https" or "http"
            ? url
            // No file names one, or names something unusable: the built-in address, so a missing key can never switch updates off
            // (2026-12-07: a local install with no "statsUrl" in either file never refreshed).
            : new Uri(SnapshotHealth.DefaultStatsUrl);

    /// <summary>The same leniency UploadSettings reads the player's file with.</summary>
    private static readonly JsonDocumentOptions Lenient = new()
        { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private static T Layered<T>(string key, T setting, string userFolder, string modFolder)
    {
        foreach (string file in new[] { Path.Combine(modFolder, FileName), Path.Combine(userFolder, UserFileName) })
        {
            try
            {
                if (ModFiles.Exists(file) &&
                    JsonNode.Parse(ModFiles.ReadAllText(file), documentOptions: Lenient) is JsonObject layer &&
                    layer[key] is JsonValue value && value.TryGetValue(out T? found) && found != null)
                    setting = found;
            }
            catch (Exception)
            {
                // an unreadable file leaves the default
            }
        }

        return setting;
    }

    /// <summary>
    /// The shipped config with the player's laid over it; null (with the reason logged) if uploads should stay
    /// off.
    /// </summary>
    public static ModConfig? Load(string userFolder, string modFolder, Action<string> log, bool forFeedback = false)
    {
        string[] paths = [Path.Combine(modFolder, FileName), Path.Combine(userFolder, UserFileName)];
        string[] found = paths.Where(ModFiles.Exists).ToArray();
        if (found.Length == 0)
        {
            log($"No {string.Join(" or ", paths.Select(ModFiles.Show))}; uploads are off.");
            return null;
        }
        string path = string.Join(" + ", found.Select(ModFiles.Show));
        log($"Reading {path}.");

        ModConfig? config;
        try
        {
            JsonObject merged = [];
            foreach (string file in found)
            {
                JsonObject? layer;
                try
                {
                    layer = JsonNode.Parse(ModFiles.ReadAllText(file), documentOptions: Lenient) as JsonObject;
                    if (layer == null) throw new JsonException($"{file} isn't a JSON object");
                }
                catch (JsonException e) when (file == paths[1])
                {
                    // The player's own file is checked by UploadSettings, which holds uploads and reports it. Skipping
                    // it here keeps the shipped endpoints, so uploads resume as soon as the file is fixed.
                    log($"Ignoring {file} ({e.Message}); UploadSettings reports it.");
                    continue;
                }
                foreach ((string key, JsonNode? value) in layer.ToList())
                {
                    layer.Remove(key);
                    merged[key] = value;
                }
            }
            config = merged.Deserialize<ModConfig>();
        }
        catch (JsonException e)
        {
            log($"{path} isn't valid JSON ({e.Message}); uploads are off.");
            return null;
        }

        if (config == null || (!config.Enabled && !forFeedback))
        {
            log($"Uploads are turned off in {path}.");
            return null;
        }

        // A retired site that an existing config may still name: nothing is sent to it.
        config.Endpoints.Remove("gamma");

        // One bad entry leaves the others sending.
        foreach ((string name, string url) in config.Endpoints.ToList())
        {
            if (!Regex.IsMatch(name, "^[a-z0-9-]+$") ||
                !Uri.TryCreate(url, UriKind.Absolute, out Uri? endpoint) || endpoint.Scheme is not ("https" or "http"))
            {
                log($"Skipping endpoint \"{name}\" in {path}: the name or address isn't usable.");
                config.Endpoints.Remove(name);
            }
        }

        if (config.Endpoints.Count == 0)
        {
            log($"{path} has no usable \"endpoints\"; uploads are off.");
            return null;
        }

        return config;
    }
}

public enum BotSwitchKind { Default, On, Off, Invalid }

/// <summary><paramref name="Enabled"/> is what the game acts on; <paramref name="Kind"/> says whether a file set it (On, Off) or it is the default (key missing: Default; a
/// bad value or unreadable file with no explicit setting: Invalid). Only <see cref="BotSwitchKind.Off"/> is a choice by the player.</summary>
public sealed record BotSwitch(bool Enabled, BotSwitchKind Kind, string? File, string Key, string? Problem);
