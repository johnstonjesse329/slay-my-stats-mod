namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The current act against winners on the same fights, as far as the card tip needs it: how many fights it rests
/// on, the speed (turns) and held (HP lost) verdicts as <see cref="Ruler.Ahead"/>, <see cref="Ruler.Meeting"/> or
/// <see cref="Ruler.Behind"/>, and how far each sits above the lower edge of its "level" band (below 1 is behind; the
/// lower of the two is the worse side).</summary>
public sealed record ActRead(int Fights, string Speed, string Held, double SpeedGap, double HeldGap);

/// <summary>
/// Draft wording, for the owner to approve (2026-12-07): the lines the card suggestion tip gains on a screen that is not a
/// sure call (fewer than 3 bars, or no suggestion), so a player is not led to read a guess as the right call. First line:
/// the act's two readings against winners as bars. Second line, only when a side is behind: the side to work on. The
/// words are the advice file's "lines" (ActReadingLine, ActReadingFewLine, ActRunningLongLine, ActMoreHpLostLine). No Godot or
/// game code, so the probe tests it.
/// </summary>
public static class ActReadingTip
{
    /// <summary>The extra lines for the top of the tip: none for a 3-bar suggestion or without a stats file
    /// (<paramref name="available"/> false); one line saying too few fights when the act has fewer than
    /// <see cref="Ruler.ActMin"/> with a winners' figure (the previous act is never borrowed); else the readings line and,
    /// when a side is behind, one more naming it (the worse side when both are).</summary>
    /// <param name="bars">The suggestion's bars, 0 when there is none.</param>
    /// <param name="read">The current act's reading; null when it has no fight to read.</param>
    /// <param name="barsFor">A verdict to the tip markup of its bars image (3 lit for ahead, 2 for level, 1 behind); null
    /// falls back to the verdict word.</param>
    public static List<string> Lines(int bars, bool available, ActRead? read, Func<string, string?> barsFor)
    {
        List<string> lines = [];
        if (bars >= 3 || !available) return lines;
        if (read == null || read.Fights < Ruler.ActMin)
        {
            Add(lines, Advice.Line("ActReadingFewLine"));
            return lines;
        }

        string Bar(string verdict) => barsFor(verdict) ?? verdict;
        Add(lines, Advice.Line("ActReadingLine") is { Length: > 0 } both ? string.Format(both, Bar(read.Speed), Bar(read.Held)) : "");
        bool slow = read.Speed == Ruler.Behind, hurt = read.Held == Ruler.Behind;
        if (slow && (!hurt || read.SpeedGap <= read.HeldGap)) Add(lines, Advice.Line("ActRunningLongLine"));
        else if (hurt) Add(lines, Advice.Line("ActMoreHpLostLine"));
        return lines;
    }

    private static void Add(List<string> lines, string line)
    {
        if (line.Length > 0) lines.Add(line);
    }
}
