using System.Text.Json.Serialization;

namespace SlayMyStats.SlayMyStatsCode;

// A run as a run file has it, as far as the ruler reads it. LiveRun builds the same from the game.

public sealed class RunRecord
{
    [JsonPropertyName("players")] public List<RunPlayer>? Players { get; init; }
    [JsonPropertyName("was_abandoned")] public bool WasAbandoned { get; init; }
    [JsonPropertyName("game_mode")] public string? GameMode { get; init; }
    [JsonPropertyName("ascension")] public int Ascension { get; init; }
    [JsonPropertyName("win")] public bool Win { get; init; }
    [JsonPropertyName("map_point_history")] public List<List<RunPoint>>? Acts { get; init; }

    /// <summary>The run is still going, so its last fight isn't the one that ended it. Not in a run file.</summary>
    [JsonIgnore] public bool InProgress { get; init; }

    /// <summary>HP that came off the enemies in the fight on a floor (the first floor is 1), from the mod's event log;
    /// no entry for a fight it did not log. Not in a run file.</summary>
    [JsonIgnore] public IReadOnlyDictionary<int, int>? Removed { get; set; }
}

public sealed class RunPlayer
{
    [JsonPropertyName("id")] public ulong Id { get; init; }
    [JsonPropertyName("relics")] public List<RunRelic>? Relics { get; init; }
}

public sealed class RunRelic
{
    [JsonPropertyName("id")] public string? Id { get; init; }
    [JsonPropertyName("floor_added_to_deck")] public int? Floor { get; init; }
}

public sealed class RunPoint
{
    [JsonPropertyName("map_point_type")] public string? Type { get; init; }
    [JsonPropertyName("player_stats")] public List<PointStats>? Stats { get; init; }
    [JsonPropertyName("rooms")] public List<RunRoom>? Rooms { get; init; }
}

public sealed class RunRoom
{
    [JsonPropertyName("model_id")] public string? ModelId { get; init; }
    [JsonPropertyName("monster_ids")] public List<string>? MonsterIds { get; init; }
    [JsonPropertyName("turns_taken")] public int Turns { get; init; }
}

public sealed class PointStats
{
    [JsonPropertyName("player_id")] public ulong PlayerId { get; init; }
    [JsonPropertyName("damage_taken")] public int DamageTaken { get; init; }
    [JsonPropertyName("hp_healed")] public int HpHealed { get; init; }
    [JsonPropertyName("current_hp")] public int CurrentHp { get; init; }
    [JsonPropertyName("gold_gained")] public int GoldGained { get; init; }
    [JsonPropertyName("card_choices")] public List<CardOffer>? CardChoices { get; init; }
    [JsonPropertyName("relic_choices")] public List<RelicChoice>? RelicChoices { get; init; }
}

/// <summary>A card offered on a floor; the ruler only asks whether there was one.</summary>
public sealed class CardOffer;

public sealed class RelicChoice
{
    [JsonPropertyName("choice")] public string? Choice { get; init; }
    [JsonPropertyName("was_picked")] public bool WasPicked { get; init; }
}

/// <summary>The last fights added up: the damage and turns they cost, and what they cost winners.</summary>
public sealed record RecentFights(double Took, double Winners, double Turns, double WinTurns);

public sealed record Fight(string Encounter, int Turns, double Taken, double[] Each, int Ascension, string? Kind,
    int Act, bool Coop, double Share, bool PossibleFurCoat)
{
    /// <summary>The player died in this fight: it counts its damage and no turns.</summary>
    public bool Died { get; init; }
}

public sealed record Reading(string Encounter, int Act, double Ask, double Doing, double Damage);

public record Totals(double Turns, double WinTurns, double Taken, double WinTaken, double Pace, double Guard);

public sealed record ActReading(int Act, int Fights, double Turns, double WinTurns, double Taken, double WinTaken,
    double Pace, double Guard, double Each, string Speed, string Held, string Verdict, string? Lacking)
    : Totals(Turns, WinTurns, Taken, WinTaken, Pace, Guard);

public sealed record RunReading(Totals Totals, string Verdict, bool Op);

/// <summary>
/// How a run is keeping up with runs that won, ported from the site's tools/power_curve/fight_demand.py; each
/// function here is the one of the same name there, and the two must agree (SlayMyStatsProbe ruler). No game or
/// Godot code.
/// </summary>
public static class Ruler
{
    public const int Tough = 8;
    public const int ActMin = 3;
    public const string FurCoat = "RELIC.FUR_COAT";
    private const string MawBank = "RELIC.MAW_BANK";
    public const string Ahead = "ahead", Meeting = "meeting", Behind = "behind";

    private static readonly int[] OpActs = [1, 2];

    public static double HpShare(int act, string? kind) =>
        act == 0 ? 1.1 : act == 2 && kind == "boss" ? 1.3 : 1.2;

    public static int NetTaken(PointStats? stats) =>
        stats == null ? 0 : Math.Max(0, stats.DamageTaken - stats.HpHealed);

    /// <summary>
    /// One run's fights; empty for any mode but standard, and for an abandoned run unless <paramref name="seat"/>
    /// is given. Without a seat this is fight_demand.run_fights. With one (that player's place in the run's players)
    /// it reads as the site's run page does: an abandoned run too, only that player's floor says whether the last
    /// fight was survived, and only their Fur Coat leaves out a one-turn fight, where the log shows no more HP
    /// removed than there were enemies (without a log it counts).
    /// </summary>
    /// <param name="demand">With a seat: each encounter's enemy count; where it has none, the fight's own.</param>
    public static List<Fight> RunFights(RunRecord run, int? seat = null, RulerData? demand = null)
    {
        List<Fight> fights = [];
        int party = run.Players?.Count ?? 0;
        if (party == 0 || (run.WasAbandoned && seat == null) || (run.GameMode ?? "standard") != "standard") return fights;

        RunPlayer? own = seat is { } mine && mine < party ? run.Players![mine] : null;
        int coatFloor = (own != null ? [own] : run.Players!).SelectMany(p => p.Relics ?? [])
            .Where(r => r.Id == FurCoat && r.Floor != null)
            .Select(r => r.Floor!.Value)
            .DefaultIfEmpty(int.MaxValue).Min();
        int floor = 0, lastFightFloor = 0;
        List<PointStats> lastStats = [];
        List<List<RunPoint>> acts = run.Acts ?? [];
        for (int act = 0; act < acts.Count; act++)
        {
            foreach (RunPoint point in acts[act])
            {
                floor++;
                List<PointStats> stats = point.Stats ?? [];
                lastStats = stats;
                if ((own != null ? Own(stats, own, seat!.Value) : stats).Any(s => s.RelicChoices?.Any(c => c.Choice == FurCoat && c.WasPicked) == true))
                    coatFloor = Math.Min(coatFloor, floor);
                foreach (RunRoom room in point.Rooms ?? [])
                {
                    if (room.MonsterIds is not { Count: > 0 } || room.Turns == 0 || room.ModelId == null) continue;
                    // With no stats at all, one player who took nothing.
                    double[] each = stats.Count == 0 ? [0] : stats.Select(s => (double)NetTaken(s)).ToArray();
                    fights.Add(new Fight(room.ModelId, room.Turns, each.Sum() / each.Length, each, run.Ascension,
                        point.Type, act, party > 1, party > 1 ? HpShare(act, point.Type) : 1,
                        floor > coatFloor && room.Turns == 1 && (seat == null || Marked(run, demand, floor, room))));
                    lastFightFloor = floor;
                }
            }
        }

        // The fight the player died in: a lost run's fight on its final floor with no HP left and nothing offered
        // there. A survived last fight counts like any other.
        if (fights.Count > 0 && !run.InProgress && !run.Win && lastFightFloor == floor)
        {
            IEnumerable<PointStats> whose = own != null ? Own(lastStats, own, seat!.Value) : lastStats;
            bool maw = (own != null ? [own] : run.Players!).SelectMany(p => p.Relics ?? []).Any(r => r.Id == MawBank);
            if (!whose.Any(s => Survived(s, run.WasAbandoned, maw))) fights[^1] = fights[^1] with { Died = true, PossibleFurCoat = false };
        }
        return fights;
    }

    /// <summary>The floor's stats of one player, matched by player id. Rows with no ids are in roster order; where the
    /// ids do not include this player's, every row answers.</summary>
    private static IReadOnlyList<PointStats> Own(List<PointStats> stats, RunPlayer player, int seat)
    {
        if (stats.Find(s => s.PlayerId == player.Id && s.PlayerId != 0) is { } row) return [row];
        return stats.All(s => s.PlayerId == 0) && seat < stats.Count ? [stats[seat]] : stats;
    }

    /// <summary>The page's furCoatFight evidence: the log shows HP removed, at most one per enemy.</summary>
    private static bool Marked(RunRecord run, RulerData? demand, int floor, RunRoom room)
    {
        int count = demand != null && demand.Encounters.TryGetValue(room.ModelId!, out Encounter? d) && d.Count > 0
            ? d.Count : room.MonsterIds!.Count;
        return run.Removed != null && run.Removed.TryGetValue(floor, out int removed) && removed > 0 && removed <= count;
    }

    /// <summary>Whether anyone in the run has or picked Fur Coat: without it no logged HP is needed.</summary>
    public static bool HoldsFurCoat(RunRecord run) =>
        (run.Players ?? []).SelectMany(p => p.Relics ?? []).Any(r => r.Id == FurCoat) ||
        (run.Acts ?? []).SelectMany(a => a).SelectMany(p => p.Stats ?? [])
            .Any(s => s.RelicChoices?.Any(c => c.Choice == FurCoat && c.WasPicked) == true);

    /// <summary>Places the logged fights (in the order fought) on the run's floors, matching encounters from the latest
    /// back, so a log that began part-way through the run still lands on the right floors.</summary>
    public static Dictionary<int, int> ByFloor(RunRecord run, IReadOnlyList<(string Encounter, int Removed)> logged)
    {
        List<(int Floor, string? Encounter)> floors = (run.Acts ?? []).SelectMany(a => a).SelectMany((point, i) =>
            (point.Rooms ?? []).Where(r => r.MonsterIds is { Count: > 0 }).Select(r => (i + 1, r.ModelId))).ToList();
        Dictionary<int, int> found = [];
        int at = floors.Count - 1;
        for (int i = logged.Count - 1; i >= 0; i--)
        {
            int match = at < 0 ? -1 : floors.FindLastIndex(at, f => f.Encounter == logged[i].Encounter);
            if (match < 0) continue;
            found[floors[match].Floor] = logged[i].Removed;
            at = match - 1;
        }
        return found;
    }

    /// <summary>HP left, or a card or relic offer (only a won fight makes one). Abandoning sets HP to 0, so there gold
    /// gained on the floor also shows the fight was won, unless it is the 12 a held Maw Bank pays on entering the room.</summary>
    private static bool Survived(PointStats s, bool abandoned, bool maw) =>
        s.CurrentHp > 0 || s.CardChoices is { Count: > 0 } || s.RelicChoices is { Count: > 0 } ||
        (abandoned && s.GoldGained > 0 && !(maw && s.GoldGained == 12));

    /// <summary>Whether <paramref name="fights"/> include the encounter <paramref name="encounter"/> (a model id).</summary>
    public static bool Fought(IEnumerable<Fight> fights, string encounter) => fights.Any(f => f.Encounter == encounter);

    public static int Tier(int ascension) => ascension >= Tough ? 1 : 0;

    /// <summary>The damage and turns of the last <paramref name="last"/> fights that can be read, and what winners
    /// took on those same fights at that tier; null with fewer such fights. A fight is left out as the run strength
    /// leaves it out: one died in, one Fur Coat may have shortened, one too few have won.</summary>
    /// <param name="taken">The damage one fight cost the player it is read for.</param>
    public static RecentFights? Recent(IEnumerable<Fight> fights, RulerData demand,
        Func<Fight, double> taken, int last)
    {
        List<RecentFights> read = [];
        foreach (Fight f in fights)
            if (!f.Died && !f.PossibleFurCoat && demand.Encounters.TryGetValue(f.Encounter, out Encounter? d) &&
                WinnersOf(f, d) is { } how)
                read.Add(new(taken(f), how.Taken, f.Turns, how.Turns!.Value));
        if (read.Count < last) return null;
        List<RecentFights> tail = read.TakeLast(last).ToList();
        return new(tail.Sum(r => r.Took), tail.Sum(r => r.Winners), tail.Sum(r => r.Turns), tail.Sum(r => r.WinTurns));
    }

    /// <summary>The line a fight reads against, or null if too few have won it at its tier.</summary>
    public static Line? WinnersOf(Fight fight, Encounter encounter)
    {
        int tier = Tier(fight.Ascension);
        if (tier >= encounter.Tiers.Length) return null;
        Line? line = encounter.Tiers[tier];
        Line? how = fight.Coop ? line?.Coop ?? line : line;
        return how?.Turns != null ? how : null;
    }

    /// <summary>One row per fight: the HP it took a turn, over what clearing it in winners' turns asks.</summary>
    public static List<Reading> Readings(IEnumerable<Fight> fights, RulerData demand)
    {
        List<Reading> rows = [];
        foreach (Fight f in fights)
        {
            if (f.PossibleFurCoat || !demand.Encounters.TryGetValue(f.Encounter, out Encounter? d)) continue;
            int tough = Tier(f.Ascension);
            double pool = tough < d.Pool.Length ? d.Pool[tough] * f.Share : 0;
            if (pool == 0 || WinnersOf(f, d) is not { } how) continue;
            double ask = pool / how.Turns!.Value;
            double doing = pool / f.Turns;
            rows.Add(new Reading(f.Encounter, f.Act, ask, doing, doing / ask));
        }
        return rows;
    }

    /// <summary>One row per act with enough fights. <paramref name="taken"/> picks whose damage counts:
    /// <see cref="Fight.Each"/>[local player] in a party. <paramref name="min"/> is how many fights are enough. The fight
    /// the player died in counts toward them and adds its damage and winners', but no turns on either side; an act
    /// with no other fight has no speed to read and gets no row.</summary>
    public static List<(int Act, int Fights, Totals Totals, double Each)> ActTotals(IReadOnlyList<Fight> fights,
        RulerData demand, Func<Fight, double>? taken = null, int min = ActMin)
    {
        taken ??= f => f.Taken;
        List<(int, int, Totals, double)> rows = [];
        foreach (int act in fights.Select(f => f.Act).Distinct().Order())
        {
            List<(Fight Fight, Line How)> part = [];
            foreach (Fight f in fights)
            {
                if (f.Act != act || f.PossibleFurCoat ||
                    !demand.Encounters.TryGetValue(f.Encounter, out Encounter? d)) continue;
                if (WinnersOf(f, d) is { } how) part.Add((f, how));
            }
            var timed = part.Where(p => !p.Fight.Died).ToList();
            if (part.Count < min || timed.Count == 0) continue;
            Totals totals = Total(Sum(timed.Select(p => (double)p.Fight.Turns)), Sum(timed.Select(p => p.How.Turns!.Value)),
                Sum(part.Select(p => taken(p.Fight))), Sum(part.Select(p => p.How.Taken)));
            rows.Add((act, part.Count, totals, totals.Guard / totals.Pace));
        }
        return rows;
    }

    public static List<ActReading> ActReadings(IReadOnlyList<Fight> fights, RulerData demand,
        Func<Fight, double>? taken = null, int min = ActMin)
    {
        List<ActReading> rows = [];
        foreach ((int act, int count, Totals t, double each) in ActTotals(fights, demand, taken, min))
        {
            Cut cut = ActCut(demand.Cuts, act);
            string place = Verdict(t.Pace, t.Guard, cut);
            rows.Add(new ActReading(act, count, t.Turns, t.WinTurns, t.Taken, t.WinTaken, t.Pace, t.Guard, each,
                Mark(t.Pace, cut.Pace), Mark(t.Guard, cut.Guard), place,
                place == Behind ? Lacking(t.Pace, each) : null));
        }
        return rows;
    }

    public static Totals? RunTotals(IReadOnlyList<ActReading> acts) => acts.Count == 0
        ? null
        : Total(Sum(acts.Select(a => a.Turns)), Sum(acts.Select(a => a.WinTurns)),
            Sum(acts.Select(a => a.Taken)), Sum(acts.Select(a => a.WinTaken)));

    /// <summary>The run as a whole; null with no act to read.</summary>
    public static RunReading? ReadRun(IReadOnlyList<ActReading> acts, Cuts cuts)
    {
        if (RunTotals(acts) is not { } whole) return null;
        bool op = OpActs.All(act => acts.Any(a => a.Act == act && a.Verdict == Ahead));
        return new RunReading(whole, Verdict(whole.Pace, whole.Guard, cuts.Run), op);
    }

    public static Cut ActCut(Cuts cuts, int act) => act < cuts.Acts.Length ? cuts.Acts[act] : cuts.Run;

    public static string Mark(double value, double[] edges) =>
        value < edges[0] ? Behind : value > edges[1] ? Ahead : Meeting;

    public static string Verdict(double pace, double guard, Cut cut)
    {
        string held = Mark(guard, cut.Guard);
        return held == Meeting && pace > cut.Pace[1] && guard >= 1 ? Ahead : held;
    }

    public static string Lacking(double pace, double each) => pace < each ? "damage" : "block";

    /// <summary>The speed and held verdicts of <see cref="Recent"/> fights against <paramref name="cut"/>, read with the same
    /// formula as an act's totals (<see cref="Total"/>).</summary>
    public static (string Speed, string Held) MarkRecent(RecentFights recent, Cut cut)
    {
        Totals t = Total(recent.Turns, recent.WinTurns, recent.Took, recent.Winners);
        return (Mark(t.Pace, cut.Pace), Mark(t.Guard, cut.Guard));
    }

    private static Totals Total(double turns, double winTurns, double taken, double winTaken) =>
        new(turns, winTurns, taken, winTaken, winTurns / turns, (winTaken + 1) / (taken + 1));

    /// <summary>Compensated, as Python's sum of floats is, so a total on a cut lands on the same side.</summary>
    private static double Sum(IEnumerable<double> values)
    {
        double sum = 0, lost = 0;
        foreach (double value in values)
        {
            double next = sum + value;
            lost += Math.Abs(sum) >= Math.Abs(value) ? sum - next + value : value - next + sum;
            sum = next;
        }
        return sum + lost;
    }
}
