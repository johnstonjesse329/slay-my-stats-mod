using System.Text.RegularExpressions;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// How often all players take an event option, and their win rate after taking it, in whole percents. Nothing
/// under <see cref="MinTakes"/> takes. A first-page option's pick rate is its takes over the event's visits,
/// missing where it isn't offered on every visit. A later page's is its takes over all takes on that page, only
/// when the pack holds two or more choices there; Endless Conveyor's dishes vary per visit, so they get a win
/// rate only. A page with one choice shows nothing. No Godot or game code.
/// </summary>
public sealed record EventRates(int? Pick, int Win, int Taken)
{
    /// <summary>Fewer takes than this and an option shows nothing. Lower than cards' <see cref="Rates.MinRuns"/>: events have fewer runs.</summary>
    public const int MinTakes = 10;

    // The key a run file records a choice by; the site's event_visit (run.py) reads it the same way.
    private static readonly Regex ChoiceKey = new(@"^[A-Z0-9_]+\.pages\.([A-Z0-9_]+)\.options\.([A-Z0-9_]+)\.title$");

    /// <summary>Null when there is nothing to show.</summary>
    public static EventRates? Of(PackData data, bool multiplayer, string eventId, string historyKey,
        IEnumerable<string>? screenKeys = null)
    {
        if (ChoiceKey.Match(historyKey) is not { Success: true } key) return null;
        if (data.Lanes?.GetValueOrDefault(multiplayer ? "multi" : "solo") is not { } lane ||
            lane.Events.GetValueOrDefault(eventId) is not { } choices)
            return null;
        string page = key.Groups[1].Value, option = key.Groups[2].Value;
        // The pack names a choice as run.py's key does: bare on the first page, "PAGE.OPTION" after it.
        string choiceName = page == "INITIAL" ? option : $"{page}.{option}";
        string stage = ReusedStage(eventId, page, option, screenKeys) ?? page;
        page = stage;
        if (page == "INITIAL")
        {
            if (First(choices, option) is { } first) return first;
            // Endless Conveyor files Observe Chef under stage ALL (run.py), even on its first page.
            return eventId == ConveyorId && option == "OBSERVE_CHEF" ? Later(choices, AllStage, choiceName) : null;
        }
        return Later(choices, eventId == ConveyorId ? AllStage : stage, choiceName);
    }

    private const string ConveyorId = "EVENT.ENDLESS_CONVEYOR";
    private const string AllStage = "ALL";

    /// <summary>
    /// Slippery Bridge's Overcome keeps its INITIAL key and Tablet of Truth's Give Up one DECIPHER key at every
    /// prompt. run.py gives them the stage of the current prompt (previous_opt HOLD_ON_n; DECIPHER_n). Here that
    /// prompt is the page of another button on the same screen: HOLD_ON_n or DECIPHER_n. Null when there is none
    /// (the true first page, or a key that isn't reused).
    /// </summary>
    private static string? ReusedStage(string eventId, string page, string option, IEnumerable<string>? screenKeys)
    {
        Regex? sibling = (eventId, page, option) switch
        {
            ("EVENT.SLIPPERY_BRIDGE", "INITIAL", "OVERCOME") => BridgePage,
            ("EVENT.TABLET_OF_TRUTH", "DECIPHER", "GIVE_UP") => TabletPage,
            _ => null,
        };
        if (sibling == null || screenKeys == null) return null;
        foreach (string other in screenKeys)
            if (ChoiceKey.Match(other) is { Success: true } m && sibling.IsMatch(m.Groups[1].Value))
                return m.Groups[1].Value;
        return null;
    }

    private static readonly Regex BridgePage = new(@"^HOLD_ON_[A-Z0-9_]+$");
    private static readonly Regex TabletPage = new(@"^DECIPHER_[0-9]+$");

    private static EventRates? First(EventChoices choices, string option)
    {
        if (choices.Options.GetValueOrDefault(option) is not [var taken, var wins, ..] || taken < MinTakes)
            return null;
        int? pick = choices.Visits is { } visits ? Rates.Percent(taken, visits, MinTakes) : null;
        return new EventRates(pick, Rates.Percent(wins, taken, MinTakes)!.Value, taken);
    }

    /// <summary>
    /// A later page's option. The stage is the page named in the key, as the site's _event_choice_history
    /// (run.py, "stage = page") has it, except Endless Conveyor, where every course and Observe Chef are stage
    /// "ALL" (run.py, "stage = \"ALL\""). The site's other splits (Slippery Bridge's HOLD_ON_*, Tablet of
    /// Truth's DECIPHER_n for Give Up) aren't followed: the mod looks up the page the key names.
    /// </summary>
    private static EventRates? Later(EventChoices choices, string stage, string choice)
    {
        // run.py numbers a stage's repeat visits "ALL.2", "ALL.3"; they add up to the stage.
        Dictionary<string, int[]> stageChoices = [];
        foreach (var (name, byOption) in choices.Stages ?? [])
        {
            if (name != stage && !(name.StartsWith(stage + ".") && int.TryParse(name[(stage.Length + 1)..], out _)))
                continue;
            foreach (var (id, counts) in byOption)
            {
                if (counts is not [var n, var w, ..]) continue;
                int[] sum = stageChoices.GetValueOrDefault(id) ?? [0, 0];
                stageChoices[id] = [sum[0] + n, sum[1] + w];
            }
        }
        if (stageChoices.GetValueOrDefault(choice) is not [var taken, var wins] || taken < MinTakes)
            return null;
        int? pick = null;
        if (stage != AllStage)
        {
            if (stageChoices.Count < 2) return null;
            int total = stageChoices.Values.Sum(c => c is [var n, ..] ? n : 0);
            pick = Rates.Percent(taken, total, MinTakes);
        }
        return new EventRates(pick, Rates.Percent(wins, taken, MinTakes)!.Value, taken);
    }
}
