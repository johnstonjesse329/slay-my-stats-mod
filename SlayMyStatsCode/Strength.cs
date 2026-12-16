namespace SlayMyStats.SlayMyStatsCode;

/// <summary>One act's fights as its reading counts them, and the fight the run was lost in when it was in this act
/// (not counted in the reading).</summary>
public sealed record ActFights(int Act, IReadOnlyList<FightLine> Lines, FightLine? Lost);

/// <summary>One fight of the current act against the average win on the same encounter.</summary>
public sealed record FightLine(string Encounter, int Turns, double WinTurns, double Taken, double WinTaken);

/// <summary>
/// What the run strength mark shows: the latest act's reading, the fights it rests on, and the readings of the
/// acts before it. Unlike the site, an act reads from its first fight. Once the run is won it also has the run as
/// a whole, read as the site reads it. No Godot or game code.
/// </summary>
public sealed record Strength(ActReading Current, IReadOnlyList<FightLine> Fights, IReadOnlyList<ActReading> Earlier,
    RunReading? Run = null)
{
    /// <summary>The number of fights the log must cover for the local player's run records.</summary>
    public int FightCount { get; init; }

    /// <summary>The fight the run was lost in, when it is in the act shown: listed in the tip but not counted in the
    /// act's reading. Its winners' numbers are NaN when too few have won it at this tier.</summary>
    public FightLine? Lost { get; init; }

    /// <summary>Every act with a counted fight or the lost one, in act order: the panel's act tabs.</summary>
    public IReadOnlyList<ActFights> PerAct { get; init; } = [];

    /// <summary>The reading of every act that has one, in act order (the won run's per-act table).</summary>
    public IReadOnlyList<ActReading> All { get; init; } = [];

    /// <summary>The reading of <paramref name="act"/>, or until it has a fight, of the act before. Null with no
    /// fight to read.</summary>
    /// <param name="player">Whose damage counts in a party: their place in the run's players.</param>
    /// <param name="won">The run is over and won: acts need the site's number of fights, and the run is read.</param>
    public static Strength? Of(RunRecord run, RulerData demand, int act, int player, bool won = false)
    {
        List<Fight> fights = Ruler.RunFights(run);
        double Taken(Fight f) => f.Coop && player < f.Each.Length ? f.Each[player] : f.Taken;
        List<ActReading> acts = Ruler.ActReadings(fights, demand, Taken, min: won ? Ruler.ActMin : 1);
        if (acts.LastOrDefault(a => won || a.Act <= act) is not { } current) return null;

        // The same fights each act's reading counts, per act; the fight the run was lost in once, in its own act.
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
        ActFights? now = perAct.FirstOrDefault(a => a.Act == current.Act);
        return new Strength(current, now?.Lines ?? [], acts.Where(a => a.Act < current.Act).ToList(),
            won ? Ruler.ReadRun(acts, demand.Cuts) : null)
        {
            FightCount = fights.Count, Lost = now?.Lost, PerAct = perAct, All = acts,
        };
    }
}
