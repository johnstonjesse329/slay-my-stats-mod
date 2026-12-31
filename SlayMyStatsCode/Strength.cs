namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One act's fights whose damage and turns its reading counts, and apart from them the fight the run was lost
/// in when it was in this act (its damage counts in the reading, its turns don't).</summary>
public sealed record ActFights(int Act, IReadOnlyList<FightLine> Lines, FightLine? Lost);

/// <summary>One fight of the current act against the average win on the same encounter.</summary>
public sealed record FightLine(string Encounter, int Turns, double WinTurns, double Taken, double WinTaken);

/// <summary>
/// What the run strength mark shows: the latest act's reading, the fights it rests on, and the readings of the
/// acts before it. Unlike the site, an act reads from its first fight. Once the run is over it also has the run as
/// a whole, read as the site reads it. A finished run with no act that has enough fights keeps its fights and has no
/// reading (Current is null). No Godot or game code.
/// </summary>
public sealed record Strength(ActReading? Current, IReadOnlyList<FightLine> Fights, IReadOnlyList<ActReading> Earlier,
    RunReading? Run = null)
{
    /// <summary>The number of fights the log must cover for the local player's run records.</summary>
    public int FightCount { get; init; }

    /// <summary>The fight the run was lost in, when it is in the act shown: listed in the tip apart from the others; the
    /// act's reading counts its damage and no turns. Its winners' numbers are NaN when too few have won it at this tier.</summary>
    public FightLine? Lost { get; init; }

    /// <summary>Every act with a counted fight or the lost one, in act order: the panel's act tabs.</summary>
    public IReadOnlyList<ActFights> PerAct { get; init; } = [];

    /// <summary>The reading of every act that has one, in act order (a finished run's per-act table).</summary>
    public IReadOnlyList<ActReading> All { get; init; } = [];

    /// <summary>The reading of <paramref name="act"/>, or until it has a fight, of the act before. Null with no
    /// fight to read.</summary>
    /// <param name="player">Whose damage counts in a party: their place in the run's players.</param>
    /// <param name="over">The run is over, won or lost: acts need the site's number of fights, and the run is read.</param>
    public static Strength? Of(RunRecord run, RulerData demand, int act, int player, bool over = false)
    {
        List<Fight> fights = Ruler.RunFights(run, player, demand);
        double Taken(Fight f) => f.Coop && player < f.Each.Length ? f.Each[player] : f.Taken;
        List<ActReading> acts = Ruler.ActReadings(fights, demand, Taken, min: over ? Ruler.ActMin : 1);
        ActReading? current = acts.LastOrDefault(a => over || a.Act <= act);
        if (current == null && !(over && fights.Count > 0)) return null;

        // The fights each act's reading counts, per act; the fight the run was lost in once, apart, in its own act.
        SortedDictionary<int, List<FightLine>> byAct = [];
        SortedDictionary<int, FightLine> lostIn = [];
        foreach (Fight f in fights)
        {
            if (f.Died)
            {
                Line? win = demand.Encounters.TryGetValue(f.Encounter, out Encounter? e) ? Ruler.WinnersOf(f, e) : null;
                lostIn[f.Act] = new FightLine(f.Encounter, f.Turns, win?.Turns ?? double.NaN, Taken(f), win?.Taken ?? double.NaN);
            }
            if (f.Died || f.PossibleFurCoat || !demand.Encounters.TryGetValue(f.Encounter, out Encounter? d)) continue;
            if (Ruler.WinnersOf(f, d) is not { } how) continue;
            if (!byAct.TryGetValue(f.Act, out List<FightLine>? list)) byAct[f.Act] = list = [];
            list.Add(new FightLine(f.Encounter, f.Turns, how.Turns!.Value, Taken(f), how.Taken));
        }
        List<ActFights> perAct = byAct.Keys.Union(lostIn.Keys).Order()
            .Select(a => new ActFights(a, byAct.GetValueOrDefault(a) ?? [], lostIn.GetValueOrDefault(a))).ToList();
        ActFights? now = perAct.FirstOrDefault(a => a.Act == current?.Act);
        if (current == null && perAct.Count == 0) return null;
        return new Strength(current, now?.Lines ?? [], acts.Where(a => a.Act < current?.Act).ToList(),
            over ? Ruler.ReadRun(acts, demand.Cuts) : null)
        {
            FightCount = fights.Count, Lost = now?.Lost, PerAct = perAct, All = acts,
        };
    }
}
