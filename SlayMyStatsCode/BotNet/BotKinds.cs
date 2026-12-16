namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// Which screen kinds may show the bot's pick. A kind is switched on here only once the bot's input for it matches the bot's own driver
/// byte for byte; until then that screen shows Slay My Stats' own suggestion. Keys are the screen names the hooks use.
/// </summary>
public static class BotKinds
{
    public static readonly HashSet<string> Enabled = ["card_reward", "ancient", "shop", "card_select", "grid", "map", "rest", "reward", "treasure", "event", "bundle"];

    /// <summary>Suggestion screens that are never covered by the bot, each with the reason (none today). A suggestion screen whose kind is in neither this nor <see cref="Enabled"/> is a coverage gap
    /// the probe's "botgrid" test fails on.</summary>
    public static readonly IReadOnlyDictionary<string, string> NeverCovered = new Dictionary<string, string>();

    /// <summary>Kinds with a display path that stay off until their gate passes: none (card bundles stay off: never seen in tests).</summary>
    public static bool IsOn(string kind) => Enabled.Contains(kind);
}
