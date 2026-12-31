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

    public const string ComparisonLegend = "[color=#c1c8cc][font_size=16]Each pair: you / avg win[/font_size][/color]";

    /// <summary>The hover tip's text: the snapshot warning when there is one, then for a run in progress a rating line per
    /// act, the legend, the act's reading block and the act's fights (the lost one tagged) with the act total; for a won
    /// run the run's rating, the act lines, the legend and a table of acts with the run total. Then "Click for details".
    /// The run-wide sections (damage, turn bests, team help, choices) are only in the panel.</summary>
    /// <param name="read">The act the player is in against winners (<see cref="LiveRun.ActNow"/>).</param>
    /// <param name="barsFor">A verdict to the markup of its bars image; null falls back to the word.</param>
    /// <param name="ratingLine">Label, verdict, bar count and OP to a label followed by the rating's bars.</param>
    /// <param name="nameOf">An encounter id to the name a fight row shows.</param>
    public static string Hover(Strength? strength, string? warning, ActRead? read, Func<string, string?> barsFor,
        Func<string, string, int, bool, string> ratingLine, Func<string, string> nameOf)
    {
        string ActLine(ActReading a) => ratingLine($"Act {a.Act + 1}", a.Verdict, 3, false);
        string text;
        if (strength?.Current == null) text = $"{NoFights}\n{ClickLine}";
        else if (strength.Run is { } run)
        {
            List<ActReading> acts = [.. strength.Earlier, strength.Current!];
            List<string> cells = Header("Act");
            foreach (ActReading a in acts)
            {
                (string taken, string turns) = SumCells(a);
                cells.AddRange(Row(ActLine(a), taken, turns));
            }
            cells.AddRange(TotalRow("Run total", run.Totals));
            List<string> lines = [ratingLine(RunLabel, run.Verdict, 4, run.Op), .. acts.Select(ActLine)];
            text = $"{string.Join("\n", lines)}\n{ComparisonLegend}\n[table=3]{string.Concat(cells)}[/table]\n{ClickLine}";
        }
        else
        {
            ActReading act = strength.Current!;
            // One table: the header, the act's reading bars in the same columns, the fights, the total.
            List<string> cells = Header("Fight");
            cells.AddRange(ActReadingTip.Rows(read, barsFor));
            foreach (FightLine f in strength.Fights)
            {
                (string name, string taken, string turns) = FightCells(Fit(nameOf(f.Encounter)), f, lost: false);
                cells.AddRange(Row(NoBreak(name), taken, turns));
            }
            // The fight the run was lost in, after the others; the act total has its damage and not its turns.
            if (strength.Lost is { } l)
            {
                (string name, string taken, string turns) = FightCells(Fit(nameOf(l.Encounter)), l, lost: true);
                cells.AddRange(Row(NoBreak(name), taken, turns));
            }
            cells.AddRange(TotalRow("Act total", act));
            IEnumerable<string> lines = strength.Earlier.Append(act).Select(ActLine);
            text = $"{string.Join("\n", lines)}\n{ComparisonLegend}\n" +
                   $"[table=3]{string.Concat(cells)}[/table]\n{ClickLine}";
        }
        return warning == null ? text : $"{warning}\n{text}";
    }

    /// <summary>The longest fight name (visible characters) the hover table shows; longer ones end in an ellipsis. The game's
    /// longest English name is 28.</summary>
    public const int MaxNameChars = 40;

    /// <summary>A name that never wraps in the hover table: spaces outside BBCode tags become non-breaking, and a name over
    /// <see cref="MaxNameChars"/> visible characters is cut with an ellipsis (tags kept whole).</summary>
    public static string Fit(string name)
    {
        // An [img]path[/img] is one rendered glyph: its path is not text. Other tags render nothing.
        int Skip(int i)
        {
            if (name[i] != '[') return i;
            int end = name.IndexOf(']', i);
            if (end <= i) return i;
            if (string.Compare(name, i, "[img", 0, 4, StringComparison.Ordinal) == 0 &&
                name.IndexOf("[/img]", end, StringComparison.Ordinal) is var close && close >= 0)
                return close + "[/img]".Length - 1;
            return end;
        }
        bool IsTag(int i) => name[i] == '[' && Skip(i) != i;
        int total = 0;
        for (int i = 0; i < name.Length; i++)
        {
            if (!IsTag(i)) total++;
            else
            {
                int end = Skip(i);
                if (string.Compare(name, i, "[img", 0, 4, StringComparison.Ordinal) == 0) total++;
                i = end;
            }
        }
        // Cut only when over the cap: keep the first MaxNameChars-1 rendered chars, then the ellipsis. Tags stay whole.
        bool cut = total > MaxNameChars;
        System.Text.StringBuilder sb = new();
        int visible = 0;
        bool ellipsed = false;
        for (int i = 0; i < name.Length; i++)
        {
            if (IsTag(i))
            {
                int end = Skip(i);
                bool glyph = string.Compare(name, i, "[img", 0, 4, StringComparison.Ordinal) == 0;
                if (!glyph || !cut || visible < MaxNameChars - 1)
                {
                    sb.Append(name, i, end - i + 1);
                    if (glyph) visible++;
                }
                i = end;
                continue;
            }
            if (cut && visible >= MaxNameChars - 1)
            {
                if (!ellipsed) { sb.Append('\u2026'); ellipsed = true; }
                continue;
            }
            sb.Append(name[i] == ' ' ? '\u00a0' : name[i]);
            visible++;
        }
        return sb.ToString();
    }

    /// <summary>Spaces outside BBCode tags to non-breaking ones (for a label that already carries its tag).</summary>
    public static string NoBreak(string label)
    {
        System.Text.StringBuilder sb = new();
        bool tag = false;
        foreach (char c in label)
        {
            if (c == '[') tag = true;
            else if (c == ']') tag = false;
            sb.Append(c == ' ' && !tag ? '\u00a0' : c);
        }
        return sb.ToString();
    }

    public const string YourStatsHeading = "Your stats", PartyStatsHeading = "Party stats";

    /// <summary>A gold subheading and its "label: value" rows (values in blue).</summary>
    internal sealed record StatBlock(string Subheading, List<string> Rows);

    private static string Stat(string label, int value) => $"{label}: {Blue(Whole(value))}";

    /// <summary>The "Your stats" blocks, in two columns: A has run damage and the turn bests, B the run choices. A block
    /// whose data is missing is left out, so both columns can be empty.</summary>
    internal static (List<StatBlock> A, List<StatBlock> B) YourStats(CombatRecords? records, RunChoices? choices)
    {
        List<StatBlock> a = [], b = [];
        if (records != null)
        {
            a.Add(new StatBlock("Run damage",
            [
                Stat("Total damage dealt", records.Damage),
                Stat("Biggest hit from one card", records.BiggestHit),
            ]));
            a.Add(new StatBlock("Best in one turn",
            [
                Stat("Damage dealt", records.MaxTurnDamage),
                Stat("Cards played", records.MostCardsPlayed),
                Stat("Cards drawn", records.MostCardsDrawn),
                Stat("Block gained", records.MostBlockGained),
                Stat("Bonus energy gained", records.MostBonusEnergy),
            ]));
        }
        if (choices != null)
        {
            b.Add(new StatBlock("Run choices",
            [
                Stat("Elites fought", choices.Elites),
                Stat("Rests", choices.Rested),
                Stat("Upgrades at rest sites", choices.Smithed),
                Stat("Cards removed", choices.Removed),
                Stat("Card rewards skipped", choices.SkippedRewardFloors),
            ]));
        }
        return (a, b);
    }

    /// <summary>What the local player gave the others this run; no blocks in solo or when all of it is zero.</summary>
    internal static List<StatBlock> PartyStats(TeamHelp? help) => help == null || help.IsEmpty ? [] :
    [
        new StatBlock("Help given to teammates",
        [
            Stat("Damage added to teammates' hits", help.DamageEnabled),
            Stat("Block given", help.Block),
            Stat("Bonus energy given", help.Energy),
            Stat("Cards drawn for teammates", help.Draws),
            Stat("Cards created for teammates", help.CardsCreated),
        ]),
    ];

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
