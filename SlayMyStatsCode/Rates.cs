namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// A card's or relic's win and pick rate across all players and characters, in whole percents. A figure resting
/// on fewer than <see cref="MinRuns"/> runs (or offers) is left out. <see cref="ActPick"/> is the pick rate from
/// the offers made in one act (<see cref="Act"/>), when one was asked for. No Godot or game code.
/// </summary>
public sealed record Rates(int? Win, int? Pick, int? ActPick = null, int Act = 0)
{
    public const int MinRuns = 20;

    /// <summary>Null when there is nothing to show.</summary>
    /// <param name="act">The act to add a pick rate for, from 1; null for none.</param>
    public static Rates? Of(PackData data, bool multiplayer, string id, bool relic, int? act = null)
    {
        if (data.Lanes?.GetValueOrDefault(multiplayer ? "multi" : "solo") is not { } lane) return null;

        int? win = (relic ? lane.Relics : lane.Cards).GetValueOrDefault(id) is [var runs, var wins, ..]
            ? Percent(wins, runs)
            : null;

        int? pick = Picked(lane.Picks, id, relic);
        int? actPick = act is { } n && lane.ActPicks.GetValueOrDefault(n.ToString()) is { } inAct
            ? Picked(inAct, id, relic)
            : null;

        return win == null && pick == null && actPick == null
            ? null
            : new Rates(win, pick, actPick, actPick == null ? 0 : act!.Value);
    }

    private static int? Picked(Dictionary<string, CharacterPicks> characters, string id, bool relic)
    {
        int picks = 0, offers = 0;
        foreach (CharacterPicks character in characters.Values)
        {
            if ((relic ? character.Relics : character.Cards).GetValueOrDefault(id) is not [var taken, _, var offered, ..])
                continue;
            picks += taken;
            offers += offered;
        }
        return Percent(picks, offers);
    }

    internal static int? Percent(int part, int whole, int min = MinRuns) =>
        whole < min ? null : (int)Math.Round(100.0 * part / whole, MidpointRounding.AwayFromZero);
}
