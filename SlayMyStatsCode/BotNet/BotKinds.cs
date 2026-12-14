namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// Which screen kinds may show the bot's pick. A kind is switched on here only once the bot's input for it matches the bot's own driver
/// byte for byte; until then that screen shows Slay My Stats' own suggestion. Keys are the screen names the hooks use.
/// </summary>
public static class BotKinds
{
    public static readonly HashSet<string> Enabled = ["card_reward", "ancient", "event", "map", "rest", "reward", "treasure"];

    /// <summary>Kinds with a display path that stay off until their gate passes: "shop", "card_select" (card bundles stay off: never seen in tests).</summary>
    public static bool IsOn(string kind) => Enabled.Contains(kind);
}
