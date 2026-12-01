using System.Text.RegularExpressions;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// How often all players take an event option, and their win rate after taking it, in whole percents. Nothing
/// under <see cref="Rates.MinRuns"/> takes. A first-page option's pick rate is its takes over the event's visits,
/// missing where it isn't offered on every visit. A later page's is its takes over all takes on that page, only
/// when the pack holds two or more choices there; Endless Conveyor's dishes vary per visit, so they get a win
/// rate only. A page with one choice shows nothing. No Godot or game code.
/// </summary>
public sealed record EventRates(int? Pick, int Win, int Taken)
{
    // The key a run file records a choice by; the site's event_visit (run.py) reads it the same way.
    private static readonly Regex ChoiceKey = new(@"^[A-Z0-9_]+\.pages\.([A-Z0-9_]+)\.options\.([A-Z0-9_]+)\.title$");

    /// <summary>Null when there is nothing to show.</summary>
    public static EventRates? Of(PackData data, bool multiplayer, string eventId, string historyKey)
    {
        if (ChoiceKey.Match(historyKey) is not { Success: true } key) return null;
        if (data.Lanes?.GetValueOrDefault(multiplayer ? "multi" : "solo") is not { } lane ||
            lane.Events.GetValueOrDefault(eventId) is not { } choices)
            return null;
        string page = key.Groups[1].Value, option = key.Groups[2].Value;
        if (page == "INITIAL")
        {
            if (First(choices, option) is { } first) return first;
            // Endless Conveyor files Observe Chef under stage ALL (run.py), even on its first page.
            return eventId == ConveyorId && option == "OBSERVE_CHEF" ? Later(choices, AllStage, option) : null;
        }
        return Later(choices, eventId == ConveyorId ? AllStage : page, option);
    }

    private const string ConveyorId = "EVENT.ENDLESS_CONVEYOR";
    private const string AllStage = "ALL";

    private static EventRates? First(EventChoices choices, string option)
    {
        if (choices.Options.GetValueOrDefault(option) is not [var taken, var wins, ..] || taken < Rates.MinRuns)
            return null;
        int? pick = choices.Visits is { } visits ? Rates.Percent(taken, visits) : null;
        return new EventRates(pick, Rates.Percent(wins, taken)!.Value, taken);
    }

    /// <summary>
    /// A later page's option. The stage is the page named in the key, as the site's _event_choice_history
    /// (run.py, "stage = page") has it, except Endless Conveyor, where every course and Observe Chef are stage
    /// "ALL" (run.py, "stage = \"ALL\""). The site's other splits (Slippery Bridge's HOLD_ON_*, Tablet of
    /// Truth's DECIPHER_n for Give Up) aren't followed: the mod looks up the page the key names.
    /// </summary>
    private static EventRates? Later(EventChoices choices, string stage, string option)
    {
        if (choices.Stages?.GetValueOrDefault(stage) is not { } stageChoices ||
            stageChoices.GetValueOrDefault(option) is not [var taken, var wins, ..] || taken < Rates.MinRuns)
            return null;
        int? pick = null;
        if (stage != AllStage)
        {
            if (stageChoices.Count < 2) return null;
            int total = stageChoices.Values.Sum(c => c is [var n, ..] ? n : 0);
            pick = Rates.Percent(taken, total);
        }
        return new EventRates(pick, Rates.Percent(wins, taken)!.Value, taken);
    }
}
