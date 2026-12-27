using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Which in-game stats the player wants, from six keys in their config.json:
///
///   showCardStats      true; card and relic win and pick rates
///   showRunStrength    true; how the run is keeping up with winning runs
///   showSynergyHints   true; what a card gives the deck or wants from it
///   showEventStats     true; event option pick and win rates
///   showCardSuggestions true; the question mark that marks the suggested pick on cards, relics, events, rest sites and shops
///   showPathHints      true; the question mark on the map that marks the suggested next room
///
/// Separate from uploading: turning uploads off, either way, leaves these alone. A config.json that doesn't
/// parse (or has a key of the wrong kind) turns all six off, with the notice <see cref="UploadSettings"/>
/// raises for it. <see cref="Read"/> reads the file; in the game <see cref="SettingsCache"/> holds the result and reads
/// again on a new run, a new room, a setting ticked in the game and the window regaining focus, so a hand edit
/// applies without restarting.
/// </summary>
public sealed record DisplaySettings(bool CardStats, bool RunStrength, bool SynergyHints, bool EventStats,
    bool CardSuggestions, bool PathHints)
{
    public const string CardStatsKey = "showCardStats";
    public const string RunStrengthKey = "showRunStrength";
    public const string SynergyHintsKey = "showSynergyHints";
    public const string EventStatsKey = "showEventStats";
    public const string CardSuggestionsKey = "showCardSuggestions";
    public const string PathHintsKey = "showPathHints";

    private static readonly DisplaySettings Off = new(false, false, false, false, false, false);

    /// <summary>Whether anything shows, and so whether the snapshot is worth downloading.</summary>
    public bool Any => CardStats || RunStrength || SynergyHints || EventStats || CardSuggestions || PathHints;

    /// <summary>Read the player's config now: one file read, one parse. Never throws.</summary>
    public static DisplaySettings Read(string userFolder, Action<string> log)
    {
        if (UploadSettings.Read(userFolder, log, out JsonObject? root).Error != null || root == null) return Off;
        // UploadSettings.Read has checked that each of these is true, false or absent.
        bool On(string key) => root[key]?.GetValue<bool>() ?? true;
        return new DisplaySettings(On(CardStatsKey), On(RunStrengthKey), On(SynergyHintsKey),
            On(EventStatsKey), On(CardSuggestionsKey), On(PathHintsKey));
    }
}
