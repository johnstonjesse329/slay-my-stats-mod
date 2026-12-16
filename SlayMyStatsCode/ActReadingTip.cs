namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The current act against winners on the same fights, as far as the card tip needs it: how many fights it rests
/// on, the speed (turns) and held (HP lost) verdicts as <see cref="Ruler.Ahead"/>, <see cref="Ruler.Meeting"/> or
/// <see cref="Ruler.Behind"/>, and how far each sits above the lower edge of its "level" band (below 1 is behind; the
/// lower of the two is the worse side). <c>RecentSpeed</c> and <c>RecentHeld</c> are the same two verdicts for the run's
/// last fights (<see cref="ActReadingTip.RecentFights"/>) against the current act's cut; null when they can't be read.</summary>
public sealed record ActRead(int Fights, string Speed, string Held, double SpeedGap, double HeldGap,
    string? RecentSpeed = null, string? RecentHeld = null);

/// <summary>
/// Draft wording: the lines the card suggestion tip gains on a screen that is not a
/// sure call (fewer than 3 bars, or no suggestion), so a player is not led to read a guess as the right call. First line:
/// the act's and the last fights' readings against winners as bars in a table. Second line, only when a side is behind
/// and the last fights have not cleared it: the side to work on. The words are the advice file's "lines"
/// (ActReadingActLabel, ActReadingRecentLabel, ActRunningLongLine, ActMoreHpLostLine). No Godot or
/// game code, so the probe tests it.
/// </summary>
public static class ActReadingTip
{
    /// <summary>How many of the run's last fights the "last fights" row reads (advice number ActReadingRecentFights).</summary>
    public static int RecentFights => Advice.Int("ActReadingRecentFights");

    /// <summary>The top-bar table's header row: first cell, then "Dmg taken" and "Turns". Shared so both tips line up.</summary>
    public static List<string> Header(string name) => Row(name, "Dmg\u00a0taken", "Turns");

    /// <summary>Space between the table's columns in the card tip, in pixels. Set on the tip's label by ModTip.Spread, not as cell padding: padding made the table wider than
    /// the tip and cut off the "Turns" column.</summary>
    public const int ColumnGap = 14;

    /// <summary>Give the name column most of the extra width and keep the numbers right-aligned.</summary>
    public static List<string> Row(string name, params string[] numbers) =>
        [$"[cell=4]{name}[/cell]", .. numbers.Select(n => $"[cell][right]{n}[/right][/cell]")];

    /// <summary>The block both tips show (DRAFT labels ActReadingActLabel and ActReadingRecentLabel): a 3-column table, header
    /// "Dmg taken" / "Turns", a "This act" row of bars (a dash in each cell with no fight read in the act)
    /// and, when <paramref name="read"/> has them, a "Last N fights" row. One function so the two tips are the same markup.</summary>
    /// <param name="barsFor">A verdict to the tip markup of its bars image; null falls back to the verdict word.</param>
    public static string Block(ActRead? read, Func<string, string?> barsFor)
    {
        List<string> cells = Header("");
        cells.AddRange(Rows(read, barsFor));
        return $"[table=3]{string.Concat(cells)}[/table]";
    }

    /// <summary>The block's rows without its header: the "This act" row and, when there is one, the "Last N fights" row. For a
    /// table that adds its own header (the run strength hover).</summary>
    public static List<string> Rows(ActRead? read, Func<string, string?> barsFor)
    {
        string Bar(string verdict) => barsFor(verdict) ?? verdict;
        // Bars from the first fight, as the top bar grades the act during a run (Strength.Of reads acts with a minimum of 1).
        bool enough = read != null && read.Fights >= 1;
        List<string> cells = Row(Label("ActReadingActLabel"), enough ? Bar(read!.Held) : Dash, enough ? Bar(read!.Speed) : Dash);
        if (read is { RecentSpeed: { } speed, RecentHeld: { } held })
            cells.AddRange(Row(Label("ActReadingRecentLabel", RecentFights), Bar(held), Bar(speed)));
        return cells;
    }

    private const string Dash = "\u2013";

    private static string Label(string line, params object[] args) =>
        Advice.Line(line) is { Length: > 0 } text ? string.Format(text, args) : "";

    /// <summary>The extra lines for the top of the tip: none for a 3-bar suggestion or without a stats file
    /// (<paramref name="available"/> false); else the <see cref="Block"/> and, when a side of the act is behind and the
    /// last fights have not already cleared it, one more line naming it (the worse side when both are).</summary>
    /// <param name="bars">The suggestion's bars, 0 when there is none.</param>
    /// <param name="read">The current act's reading; null when nothing can be read.</param>
    /// <param name="barsFor">A verdict to the tip markup of its bars image (3 lit for ahead, 2 for level, 1 behind); null
    /// falls back to the verdict word.</param>
    public static List<string> Lines(int bars, bool available, ActRead? read, Func<string, string?> barsFor)
    {
        List<string> lines = [];
        if (bars >= 3 || !available) return lines;
        Add(lines, Block(read, barsFor));
        if (read == null || read.Fights < Ruler.ActMin) return lines;

        // The last fights only clear a side (level or ahead there); they never start a nudge the act did not.
        bool slow = read.Speed == Ruler.Behind && read.RecentSpeed is null or Ruler.Behind;
        bool hurt = read.Held == Ruler.Behind && read.RecentHeld is null or Ruler.Behind;
        if (slow && (!hurt || read.SpeedGap <= read.HeldGap)) Add(lines, Advice.Line("ActRunningLongLine"));
        else if (hurt) Add(lines, Advice.Line("ActMoreHpLostLine"));
        return lines;
    }

    private static void Add(List<string> lines, string line)
    {
        if (line.Length > 0) lines.Add(line);
    }
}
