using SlayMyStats.SlayMyStatsCode;

namespace SlayMyStats.Probe;

/// <summary>
/// "runpanel": the run strength mark's hover summary, the panel's tab list and opening tab, and the per-act fight lines, on made-up
/// runs with known fights. No Godot: the bars images come in as stand-ins.
/// </summary>
public static class RunPanelTest
{
    private const string Counted = "ENCOUNTER.PANEL_FIGHT", Unknown = "ENCOUNTER.NO_DATA";

    private static readonly RulerData Demand = new()
    {
        Encounters = new() { [Counted] = new() { Tiers = [new Line { Turns = 4, Taken = 10 }], Pool = [40] } },
        Cuts = new() { Acts = [], Run = new() { Guard = [0.8, 1.2], Pace = [0.8, 1.2] } },
    };

    private static RunPoint Fight(string encounter, int taken = 2, int turns = 4) => new()
    {
        Type = "monster",
        Stats = [new PointStats { DamageTaken = taken }],
        Rooms = [new RunRoom { ModelId = encounter, MonsterIds = ["M"], Turns = turns }],
    };

    /// <summary>A run with these fights in each act (the counted encounter unless a name is given).</summary>
    private static RunRecord Run(bool lost = false, bool won = false, params string[][] acts) => new()
    {
        InProgress = !lost && !won,
        Win = won,
        Players = [new RunPlayer()],
        Acts = acts.Select(a => a.Select(e => Fight(e)).ToList()).ToList(),
    };

    private static string[] Fights(int n, string encounter = Counted) => Enumerable.Repeat(encounter, n).ToArray();

    public static int SelfTest()
    {
        bool ok = true;
        void Check(string what, bool pass)
        {
            Console.WriteLine(pass ? $"ok   {what}" : $"FAIL {what}");
            ok &= pass;
        }
        string? Bars(string verdict) => $"<{verdict}>";
        string Rating(string label, string verdict, int count, bool op) => $"{label} <{(op ? "op" : verdict)}x{count}>";
        string Hover(Strength? s, string? warning = null) => RunPanelText.Hover(s, warning,
            s == null ? null : new ActRead(s.Current!.Fights, s.Current.Speed, s.Current.Held, 1, 1), Bars, Rating, e => $"N:{e}");
        string Opened(Strength? s, int act)
        {
            List<PanelTab> tabs = RunPanelText.Tabs(s);
            return $"{string.Join("|", tabs.Select(t => t.Label))} -> {tabs[RunPanelText.Opening(tabs, s, act)].Label}";
        }

        // Per-act lines are the very fights the act readings count: the same number, the same totals.
        RunRecord three = Run(acts: [Fights(3), [Counted, Unknown, Counted, Counted], Fights(1)]);
        Strength? s3 = Strength.Of(three, Demand, 2, 0);
        List<ActReading> counted = Ruler.ActReadings(Ruler.RunFights(three), Demand, f => f.Taken, min: 1);
        Check("per act: one entry per act with a reading", s3 != null && s3.PerAct.Select(a => a.Act).SequenceEqual(counted.Select(a => a.Act)));
        Check("per act: each act's lines are the fights its reading counts",
            s3 != null && counted.All(a => s3.PerAct.First(p => p.Act == a.Act).Lines.Count == a.Fights));
        Check("per act: each act's lines add up to its reading",
            s3 != null && counted.All(a => s3.PerAct.First(p => p.Act == a.Act).Lines.Sum(l => l.Taken) == a.Taken &&
                s3.PerAct.First(p => p.Act == a.Act).Lines.Sum(l => l.Turns) == a.Turns));
        Check("per act: a fight with no winners' data is left out, as the reading leaves it",
            s3 != null && s3.PerAct.First(p => p.Act == 1).Lines.Count == 3);
        Check("per act: the current act's lines are still Fights", s3 != null && s3.Fights.Count == 1 && s3.Fights[0] == s3.PerAct[2].Lines[0]);

        // No fight at all.
        Strength? none = Strength.Of(Run(acts: [[]]), Demand, 0, 0);
        Check("zero fights: no reading", none == null);
        Check("zero fights: only the Run tab, opening on it", Opened(none, 0) == "Run -> Run");
        Check("zero fights: hover says so and invites a click", Hover(none) == "No fight data yet.\nClick for details");

        // A new act before its first fight.
        Strength? fresh = Strength.Of(Run(acts: [Fights(3), []]), Demand, 1, 0);
        Check("fresh act: tabs are the earlier act and Run, opening on Run", Opened(fresh, 1) == "Act 1|Run -> Run");
        Check("fresh act: still the last act's reading", fresh is { Current.Act: 0 });

        // Fights in the act the player is in.
        Strength? mid = Strength.Of(Run(acts: [Fights(3), Fights(2)]), Demand, 1, 0);
        Check("current act has fights: opens on its tab", Opened(mid, 1) == "Act 1|Act 2|Run -> Act 2");
        Check("earlier act still current: opens on that act's tab", Opened(mid, 0) == "Act 1|Act 2|Run -> Act 1");

        // The run lost in the first fight of an act: that act still has a tab, the loss shown once, in its own act.
        Strength? lossOnly = Strength.Of(Run(lost: true, acts: [Fights(3), Fights(1)]), Demand, 1, 0);
        Check("loss-only act: it has a tab and opens on it", Opened(lossOnly, 1) == "Act 1|Act 2|Run -> Act 2");
        Check("loss-only act: no counted lines, the lost fight once",
            lossOnly != null && lossOnly.PerAct[1] is { Lines.Count: 0, Lost: { Encounter: Counted, WinTurns: 4 } } &&
            lossOnly.PerAct.Count(a => a.Lost != null) == 1 && lossOnly.PerAct[0].Lost == null);
        Strength? lostLate = Strength.Of(Run(lost: true, acts: [Fights(4)]), Demand, 0, 0);
        Check("lost late in an act: three counted, the fourth listed last",
            lostLate is { PerAct.Count: 1 } && lostLate.PerAct[0].Lines.Count == 3 && lostLate.PerAct[0].Lost != null);

        // A won run.
        Strength? won = Strength.Of(Run(won: true, acts: [Fights(3), Fights(3), Fights(3)]), Demand, 2, 0, over: true);
        Check("won run: opens on Run whatever the act", Opened(won, 2) == "Act 1|Act 2|Act 3|Run -> Run" && won?.Run != null);
        Check("won run: a per-act reading for each act", won != null && won.All.Count == 3);

        // The hover: the act's lines, legend, reading block and fight table; none of the run-wide sections.
        string[] runWide = ["Run damage", "Turn bests", "Team help", "Run choices", "Click to give feedback"];
        string midHover = Hover(mid);
        Check("hover: act lines for the earlier act and this one, in order",
            midHover.StartsWith("Act 1 <") && midHover.IndexOf("Act 2 <") > midHover.IndexOf("Act 1 <"));
        Check("hover: the legend follows the act lines", midHover.IndexOf("Each pair") > midHover.IndexOf("Act 2 <"));
        Check("hover: the reading block and the fight table", midHover.Contains("[table=3]") && midHover.Contains($"N:{Counted}") &&
            midHover.IndexOf("Fight") > midHover.IndexOf("Each pair"));
        int Headers(string t) => t.Split("Dmg taken").Length - 1;
        Check("hover: one merged table, one Dmg taken header, This act row after it and before the fights",
            Headers(midHover) == 1 && midHover.Split("[table=3]").Length == 2 &&
            midHover.IndexOf("<", midHover.IndexOf("[table=3]")) > midHover.IndexOf("Dmg taken") && midHover.IndexOf($"N:{Counted}") > midHover.IndexOf("Dmg taken"));
        Check("hover: the act total row is the last row", midHover.Contains("Act total") &&
            midHover.IndexOf("Act total") > midHover.LastIndexOf($"N:{Counted}"));
        Check("hover: ends with the click line, once", midHover.EndsWith("\nClick for details") &&
            midHover.IndexOf("Click for details") == midHover.LastIndexOf("Click for details"));
        Check("hover: none of the run-wide sections", runWide.All(w => !midHover.Contains(w)));
        Strength? lostHover = Strength.Of(Run(lost: true, acts: [Fights(4)]), Demand, 0, 0);
        string lostText = Hover(lostHover);
        Check("hover, lost fight: tagged (lost) after the counted ones and before the total",
            lostText.Contains("(lost)") && lostText.IndexOf("(lost)") < lostText.IndexOf("Act total"));
        string wonHover = Hover(won);
        Check("hover, won run: Run bars, act lines, legend, act table and run total",
            wonHover.StartsWith("Run <") && wonHover.Contains("Act 3 <") && wonHover.Contains("Each pair") &&
            wonHover.Contains("[table=3]") && wonHover.Contains("Run total") && !wonHover.Contains("Act total") &&
            wonHover.EndsWith("\nClick for details"));
        Check("hover, won run: no fight rows or run-wide sections", !wonHover.Contains($"N:{Counted}") && runWide.All(w => !wonHover.Contains(w)));
        Check("hover: the snapshot warning comes first", Hover(mid, "Old numbers.").StartsWith("Old numbers.\nAct 1"));
        Check("hover: the warning also leads a won run's tip", Hover(won, "Old numbers.").StartsWith("Old numbers.\nRun <"));

        // Fight names never wrap: no breakable space in a name cell, the longest game name kept whole, a longer one ellipsised.
        string Named(Strength? s, string name) => RunPanelText.Hover(s, null,
            s == null ? null : new ActRead(s.Current!.Fights, s.Current.Speed, s.Current.Held, 1, 1), Bars, Rating, _ => name);
        string longName = "[img=20x20]res://x.png[/img] Two Gremlins in a Trenchcoat";
        string overLong = "A name that is far too long to ever fit on one line of the tip";
        bool NamesUnbroken(string hover, string tag) =>
            System.Text.RegularExpressions.Regex.Matches(hover, @"\[cell=4\](.*?)\[/cell\]").Cast<System.Text.RegularExpressions.Match>()
                .Where(m => m.Groups[1].Value.Contains(tag)).All(m => !System.Text.RegularExpressions.Regex.Replace(m.Groups[1].Value, @"\[[^\]]*\]", "").Contains(' '));
        string longHover = Named(mid, longName), lostLong = Named(lostHover, longName), cutHover = Named(mid, overLong);
        Check("hover: the longest game name has no breakable space", longHover.Contains("Two Gremlins in a Trenchcoat") && NamesUnbroken(longHover, "Trenchcoat"));
        Check("hover, lost fight: name and (lost) tag have no breakable space", NamesUnbroken(lostLong, "(lost)") && lostLong.Contains("Trenchcoat [red](lost)"));
        Check("hover: a name over the cap ends in an ellipsis instead of wrapping",
            cutHover.Contains("…") && !cutHover.Contains("ever fit") && NamesUnbroken(cutHover, "…"));
        Check("hover: the act-total and header rows are untouched", longHover.Contains("[gold]Act total[/gold]"));

        // Names exactly as StrengthMark.Name builds them: a long icon path inside [img], then NBSP, then the title.
        const string iconPath = "res://images/packed/map/map_icons/map_boss_the_insatiable_icon_outline.png";
        string Real(string title) => $"[img=20x20]{iconPath}[/img] {title}";
        string Rendered(string s) => System.Text.RegularExpressions.Regex.Replace(
            System.Text.RegularExpressions.Regex.Replace(s, @"\[img[^\]]*\].*?\[/img\]", ""), @"\[[^\]]*\]", "");
        string NameCell(string hover) => System.Text.RegularExpressions.Regex.Matches(hover, @"\[cell=4\](.*?)\[/cell\]")
            .Select(x => Rendered(x.Groups[1].Value)).FirstOrDefault(x => x.Contains('\uE000')) ?? "";
        string[] titles = ["Two Gremlins in a Trenchcoat", "Sludge Spinner", "Ceremonial Beast", new string('W', 38)];
        bool allFull = true;
        foreach (string title in titles)
        {
            string h = Named(mid, Real(title));
            string cell = NameCell(h).Replace('\u00a0', ' ');
            bool full = cell == "\uE000 " + title && !cell.Contains('\u2026') && !cell.Contains("..");
            if (!full) Console.WriteLine($"  name cell: [{cell}]");
            allFull &= full;
        }
        Check("hover: real icon-prefixed names up to 40 rendered chars show in full", allFull);
        string realCut = Named(mid, Real("A name that is far too long to ever fit on one line of the tip"));
        string cutCell = NameCell(realCut);
        Check("hover: a truncated real name keeps its first 39 rendered chars plus an ellipsis",
            cutCell.Length == 40 && cutCell.EndsWith("\u2026") &&
            cutCell.Replace('\u00a0', ' ').StartsWith("\uE000 A name that is far too long to ever f") &&
            realCut.Contains("[/img]") && realCut.Count(c => c == '[') == realCut.Count(c => c == ']'));

        // The Run tab's stat sections: exact labels and values, solo and co-op.
        CombatRecords rec = new(1234, 56, 7, 3, 89, 11, 400);
        RunChoices ch = new(2, 4, 5, 6, 8);
        string Plain(string t) => t.Replace("[blue]", "").Replace("[/blue]", "");
        List<string> Flat(IEnumerable<RunPanelText.StatBlock> blocks) => blocks.SelectMany(b => new[] { b.Subheading }.Concat(b.Rows.Select(Plain))).ToList();
        (List<RunPanelText.StatBlock> ca, List<RunPanelText.StatBlock> cb) = RunPanelText.YourStats(rec, ch);
        Check("run stats: column A", Flat(ca).SequenceEqual(["Run damage", "Total damage dealt: 1234", "Biggest hit from one card: 56",
            "Best in one turn", "Damage dealt: 400", "Cards played: 7", "Cards drawn: 11", "Block gained: 89", "Bonus energy gained: 3"]));
        Check("run stats: column B", Flat(cb).SequenceEqual(["Run choices", "Elites fought: 2", "Rests: 4", "Upgrades at rest sites: 5",
            "Cards removed: 6", "Card rewards skipped: 8"]));
        Check("run stats: values are blue", ca[0].Rows[0].Contains("[blue]1234[/blue]"));
        Check("run stats: headings", RunPanelText.YourStatsHeading == "Your stats" && RunPanelText.PartyStatsHeading == "Party stats");
        (List<RunPanelText.StatBlock> na, List<RunPanelText.StatBlock> nb) = RunPanelText.YourStats(null, ch);
        Check("run stats: no records omits run damage and turn bests", na.Count == 0 && nb.Count == 1);
        (na, nb) = RunPanelText.YourStats(rec, null);
        Check("run stats: no choices omits run choices", na.Count == 2 && nb.Count == 0);
        (na, nb) = RunPanelText.YourStats(null, null);
        Check("run stats: neither means nothing to show", na.Count + nb.Count == 0);
        Check("party stats: absent in solo", RunPanelText.PartyStats(null).Count == 0);
        Check("party stats: absent when all zero", RunPanelText.PartyStats(new TeamHelp(0, 0, 0, 0, 0)).Count == 0);
        Check("party stats: co-op labels and values", Flat(RunPanelText.PartyStats(new TeamHelp(10, 20, 3, 4, 5))).SequenceEqual(
            ["Help given to teammates", "Damage added to teammates' hits: 10", "Block given: 20", "Bonus energy given: 3",
             "Cards drawn for teammates: 4", "Cards created for teammates: 5"]));

        Console.WriteLine(ok ? "runpanel: all ok" : "runpanel: FAILED");
        return ok ? 0 : 1;
    }
}
