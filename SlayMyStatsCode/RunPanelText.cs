using System.Globalization;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the local player did at rest sites and so on this run (the Run tab's "Run choices").</summary>
internal sealed record RunChoices(int Elites, int Rested, int Smithed, int Removed, int SkippedRewardFloors);

/// <summary>A tab of the run strength panel: an act's fights, or (<paramref name="Act"/> null) the whole run.</summary>
public sealed record PanelTab(string Label, int? Act);

/// <summary>
/// What the run strength mark's hover tip and click-open panel say, as BBCode: the hover summary, the tab list and
/// which tab opens first, and the number tables both share. No Godot or game code, so the probe tests it; the bars images
/// (which need Godot) come in as functions.
/// </summary>
public static class RunPanelText
{
    public const string ClickLine = "Click for details";
    public const string NoFights = "No fight data yet.";
    public const string RunLabel = "Run";
    public const string ColumnTaken = "Dmg taken (you / avg win)";
    public const string ColumnTurns = "Turns (you / avg win)";
    public const string SectionGap = "\n[font_size=8]\u00a0[/font_size]\n";
    public const string LostTag = "[red](lost)[/red]";

    /// <summary>One tab per act with any recorded fight (a loss-only act counts), in act order, then "Run". With no
    /// reading only "Run".</summary>
    public static List<PanelTab> Tabs(Strength? strength)
    {
        List<PanelTab> tabs = [.. (strength?.PerAct ?? []).Select(a => new PanelTab($"Act {a.Act + 1}", a.Act))];
        tabs.Add(new PanelTab(RunLabel, null));
        return tabs;
    }

    /// <summary>The index of the tab the panel opens on: "Run" once the run is won, else the act the player is in when it
    /// has a tab, else "Run".</summary>
    public static int Opening(IReadOnlyList<PanelTab> tabs, Strength? strength, int currentAct)
    {
        int run = tabs.Count - 1;
        if (strength?.Run != null) return run;
        int at = tabs.ToList().FindIndex(t => t.Act == currentAct);
        return at >= 0 ? at : run;
    }

    /// <summary>The hover tip's text: the snapshot warning when there is one, "Act N" (or "Run" once won) with its bars,
    /// the act's reading block (the run total row once won), and "Click for details". Nothing else: the fights and
    /// the rest are in the panel.</summary>
    /// <param name="read">The act the player is in against winners (<see cref="LiveRun.ActNow"/>).</param>
    /// <param name="barsFor">A verdict to the markup of its bars image; null falls back to the word.</param>
    /// <param name="ratingLine">Label, verdict, bar count and OP to a label followed by the rating's bars.</param>
    public static string Hover(Strength? strength, string? warning, ActRead? read, Func<string, string?> barsFor,
        Func<string, string, int, bool, string> ratingLine)
    {
        string text;
        if (strength == null) text = $"{NoFights}\n{ClickLine}";
        else if (strength.Run is { } run)
            text = $"{ratingLine(RunLabel, run.Verdict, 4, run.Op)}\n[table=3]{string.Concat(Header(""))}" +
                   $"{string.Concat(TotalRow("Run total", run.Totals))}[/table]\n{ClickLine}";
        else
            text = $"{ratingLine($"Act {strength.Current.Act + 1}", strength.Current.Verdict, 3, false)}\n" +
                   $"{ActReadingTip.Block(read, barsFor)}\n{ClickLine}";
        return warning == null ? text : $"{warning}\n{text}";
    }

    public static string RecordWords(CombatRecords? records)
    {
        if (records == null) return "";
        string hit = records.BiggestHit > 0 ? $" · Max card dmg {Blue(Whole(records.BiggestHit))}" : "";
        return "[gold]Run records[/gold]\n" +
            $"[gold]Run damage[/gold] Total dmg {Blue(Whole(records.Damage))}{hit}\n" +
            $"[gold]Turn bests[/gold] Dmg {Blue(Whole(records.MaxTurnDamage))} · Plays {Blue(Whole(records.MostCardsPlayed))} · " +
            $"Draws {Blue(Whole(records.MostCardsDrawn))} · Block {Blue(Whole(records.MostBlockGained))} · " +
            $"Energy +{Blue(Whole(records.MostBonusEnergy))}";
    }

    /// <summary>What the local player gave the others this run; nothing in solo or when all of it is zero.</summary>
    public static string TeamWords(TeamHelp? help) => help == null || help.IsEmpty ? "" :
        "[gold]Team help[/gold]\n" +
        $"Dmg enabled {Blue(Whole(help.DamageEnabled))} · Block given {Blue(Whole(help.Block))} · " +
        $"Energy given {Blue(Whole(help.Energy))} · Draws given {Blue(Whole(help.Draws))} · " +
        $"Cards created {Blue(Whole(help.CardsCreated))}";

    internal static string ChoiceWords(RunChoices? choices) => choices == null ? "" :
        $"[gold]Run choices[/gold]\nElites {Blue(Whole(choices.Elites))} · " +
        $"Rest {Blue(Whole(choices.Rested))} · Smith {Blue(Whole(choices.Smithed))} · " +
        $"Remove {Blue(Whole(choices.Removed))} · Rewards skipped {Blue(Whole(choices.SkippedRewardFloors))}";

    public static List<string> TotalRow(string name, Totals sums) =>
        Row(TotalText($"[gold]{name}[/gold]"), TotalText(Comparison(sums.Taken, sums.WinTaken)),
            TotalText(Comparison(sums.Turns, sums.WinTurns)));

    public static string TotalText(string value) => $"[b][font_size=24]{value}[/font_size][/b]";

    /// <summary>A fight's name, damage and turns as the panel's row shows them; the lost one carries the tag, and just
    /// its own numbers when too few have won it.</summary>
    public static (string Name, string Taken, string Turns) FightCells(string name, FightLine f, bool lost)
    {
        string label = lost ? $"{name} {LostTag}" : name;
        return lost && double.IsNaN(f.WinTaken)
            ? (label, Whole(f.Taken), Whole(f.Turns))
            : (label, Comparison(f.Taken, f.WinTaken), Comparison(f.Turns, f.WinTurns));
    }

    /// <summary>A total's damage and turns, for the pinned header and the run total (<see cref="TotalText"/> styled).</summary>
    public static (string Taken, string Turns) TotalCells(Totals sums) =>
        (TotalText(Comparison(sums.Taken, sums.WinTaken)), TotalText(Comparison(sums.Turns, sums.WinTurns)));

    public static (string Taken, string Turns) SumCells(Totals sums) =>
        (Comparison(sums.Taken, sums.WinTaken), Comparison(sums.Turns, sums.WinTurns));

    /// <summary>Compare the displayed amounts so equally displayed values stay neutral.</summary>
    public static string Comparison(double actual, double average)
    {
        double value = Math.Round(actual, MidpointRounding.AwayFromZero);
        double reference = Math.Round(average, MidpointRounding.AwayFromZero);
        double delta = value - reference;
        string player = Whole(value);
        string difference = "";
        if (delta != 0)
        {
            string color = delta < 0 ? "green" : "red";
            string sign = delta < 0 ? "−" : "+";
            player = $"[{color}]{player}[/{color}]";
            difference = $"\u00a0[{color}]({sign}{Whole(Math.Abs(delta))})[/{color}]";
        }
        return $"{player}\u00a0/\u00a0{Whole(reference)}{difference}";
    }

    // Shared with the card tip's block, so the two tables line up.
    public static List<string> Header(string name) => ActReadingTip.Header(name);

    public static List<string> Row(string name, params string[] numbers) => ActReadingTip.Row(name, numbers);

    public static string Blue(string value) => $"[blue]{value}[/blue]";

    public static string Whole(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);
}
