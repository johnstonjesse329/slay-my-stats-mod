using System.Globalization;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The run strength mark in the top bar, after the floor and boss icons: the site's rating bars for the
/// current act, labelled "Act N", with a tip giving each act's bars and the numbers behind them. Neutral until stats are available.
/// Once the run is won it shows the run's four bars labelled "Run"; OP lights the fourth, glowing.
/// </summary>
[HarmonyPatch(typeof(NTopBar), nameof(NTopBar.Initialize))]
public static class StrengthMarkPatch
{
    // The site's --win, --gold, --loss and --bg-deep.
    private static readonly Color Win = new("5cba7d"), Mid = new("e0c468"), Loss = new("e05c5c"), Ink = new("0d0c1a");
    // OP takes the site's Dread blue (--op), apart from Hype's green.
    private static readonly Color Op = new("69b9d4");
    private static readonly Color Pending = new("a5b2ba");

    private const float Radius = 22;
    // The site's rating bars (.keep-bars), scaled up to read next to the floor counter; the run's taller than an act's.
    private const float BarWidth = 10, BarGap = 3, ActBarsHeight = 40, RunBarsHeight = 44, LabelGap = 4;
    // The "Act N" / "Run" caption under the bars, as a share of the floor counter's font size.
    private const float LabelScale = 0.6f;
    // Room for the wider of the caption and the run's four bars.
    private const float MinWidth = 80;
    private static readonly Color Faint = new(1, 1, 1, 0.14f);
    private const float TipTextWidth = 660;
    private const float TipScreenMargin = 16;
    private const int TableColumnGap = 26;
    private const string ComparisonLegend = "[color=#c1c8cc][font_size=16]Each pair: you / avg win[/font_size][/color]";
    private const string SectionGap = "\n[font_size=8]\u00a0[/font_size]\n";

    [HarmonyPostfix]
    public static void Postfix(NTopBar __instance)
    {
        try
        {
            Add(__instance);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't add the run strength mark: {e}");
        }
    }

    private static void Add(NTopBar bar)
    {
        Control mark = new()
        {
            Name = "SlayMyStatsStrength",
            CustomMinimumSize = new Vector2(MinWidth, 80),
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            Visible = false,
        };
        Strength? strength = null;

        void Refresh()
        {
            try
            {
                bool hadStats = strength != null;
                mark.Visible = LiveRun.Settings?.RunStrength == true &&
                    RunManager.Instance.DebugOnlyGetState() != null;
                strength = LiveRun.Strength();
                if (!mark.Visible || hadStats != (strength != null)) NHoverTipSet.Remove(mark);
                mark.QueueRedraw();
            }
            catch (Exception e)
            {
                mark.Visible = false;
                MainFile.Logger.Error($"Stats: couldn't rate the run: {e}");
            }
        }

        mark.Draw += () =>
        {
            if (strength != null)
                Bars(mark, strength);
            else
            {
                Vector2 middle = mark.Size / 2;
                mark.DrawCircle(middle, Radius, Pending, antialiased: true);
                mark.DrawLine(middle - new Vector2(8, 0), middle + new Vector2(8, 0), Ink, 4, antialiased: true);
            }
        };
        mark.MouseEntered += () =>
        {
            try
            {
                string description = strength == null ? "No fight data yet."
                    : Words(strength) + RecordWords(LiveRun.RecordsSoFar(strength.FightCount)) +
                      TeamWords(LiveRun.TeamHelpSoFar()) + ChoiceWords(LiveRun.ChoicesSoFar());
                description += "\nClick to give feedback.";
                // Its own first line when the stats snapshot can't be trusted (SnapshotHealth); nothing when it can.
                if (SnapshotHealth.Warning(SnapshotHealth.Latest) is { } warning) description = $"{warning}\n{description}";
                NHoverTipSet? tips =
                    NHoverTipSet.CreateAndShow(mark, ModTip.Create("Slay My Stats", description));
                if (tips == null) return;
                SizeAndPlace(tips, mark, strength == null ? 280 : TipTextWidth);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Stats: couldn't show the run strength tip: {e}");
            }
        };
        mark.MouseExited += () => NHoverTipSet.Remove(mark);
        mark.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
            mark.AcceptEvent();
            NHoverTipSet.Remove(mark);
            ModFeedback.Open(mark, fromRun: true, lastEncounter: strength?.Fights.LastOrDefault()?.Encounter);
        };

        Action<CombatRoom> won = _ => Refresh();
        Action entered = Refresh;
        CombatManager.Instance.CombatWon += won;
        RunManager.Instance.RoomEntered += entered;
        LiveRun.SettingsChanged += entered;
        mark.TreeExiting += () =>
        {
            CombatManager.Instance.CombatWon -= won;
            RunManager.Instance.RoomEntered -= entered;
            LiveRun.SettingsChanged -= entered;
        };

        bar.LeftContainer.AddChild(mark);
        bar.LeftContainer.MoveChild(mark, bar.RoomIconsContainer.GetIndex() + 1);
        // A loaded run isn't complete until after the top bar is set up.
        Callable.From(Refresh).CallDeferred();
    }

    /// <summary>
    /// The site's rating bars with a small caption under them in the top bar's own text style: the current act's
    /// three rising bars over "Act N", or once the run is won its four bars (OP lights the fourth) over "Run". Earlier acts are
    /// only in the tip. Lit bars take the rating's colour, the rest are faint white.
    /// </summary>
    private static void Bars(Control mark, Strength strength)
    {
        // The floor number's own label supplies the font, size and outline, so the text matches the top bar.
        Label? floor = mark.GetTree()?.Root.FindChild("FloorNumLabel", true, false) as Label;
        Font font = floor?.GetThemeFont("font") ?? ThemeDB.FallbackFont;
        int size = floor?.GetThemeFontSize("font_size") is { } s and > 0 ? Math.Min(s, 30) : 28;
        int outline = floor?.GetThemeConstant("outline_size") ?? 8;
        Color outlineColor = floor?.GetThemeColor("font_outline_color") ?? Ink;
        Color textColor = floor?.GetThemeColor("font_color") ?? new Color(1, 1, 1);

        RunReading? run = strength.Run;
        string label = run == null ? $"Act {strength.Current.Act + 1}" : "Run";
        float height = run == null ? ActBarsHeight : RunBarsHeight;
        int count = run == null ? 3 : 4;
        float barsWidth = count * BarWidth + (count - 1) * BarGap;
        // The label is a small caption under the bars, so the bars carry the reading.
        int labelSize = Math.Max(14, (int)Math.Round(size * LabelScale));
        int labelOutline = Math.Max(3, (int)Math.Round(outline * LabelScale));
        float labelWidth = font.GetStringSize(label, HorizontalAlignment.Left, -1, labelSize).X;
        float ascent = font.GetAscent(labelSize), descent = font.GetDescent(labelSize);

        float top = (mark.Size.Y - (height + LabelGap + ascent + descent)) / 2;
        float barsBaseline = top + height;
        Vector2 at = new((mark.Size.X - labelWidth) / 2, barsBaseline + LabelGap + ascent);
        mark.DrawStringOutline(font, at, label, HorizontalAlignment.Left, -1, labelSize, labelOutline, outlineColor);
        mark.DrawString(font, at, label, HorizontalAlignment.Left, -1, labelSize, textColor);

        float x = (mark.Size.X - barsWidth) / 2;
        if (run == null) BarGroup(mark, x, barsBaseline, height, count, strength.Current.Verdict, op: false);
        else BarGroup(mark, x, barsBaseline, height, count, run.Verdict, run.Op);
    }

    /// <summary>Draw one group from <paramref name="x"/> and give the x after it. Bar i is (i+1)/count of the full height.</summary>
    private static float BarGroup(Control mark, float x, float baseline, float height, int count, string verdict, bool op)
    {
        int lit = op ? 4 : verdict == Ruler.Ahead ? 3 : verdict == Ruler.Meeting ? 2 : verdict == Ruler.Behind ? 1 : 0;
        Color color = op ? Op : verdict == Ruler.Ahead ? Win : verdict == Ruler.Behind ? Loss : Mid;
        float start = x;
        if (op)
        {
            // The site's drop-shadow glow: a faint wider copy of the bars underneath.
            for (int i = 0; i < count; i++)
            {
                float h = height * (i + 1) / count, left = start + i * (BarWidth + BarGap);
                mark.DrawRect(new Rect2(left - 2, baseline - h - 2, BarWidth + 4, h + 4), new Color(Op, 0.18f));
            }
        }
        return RatingBars(mark, x, baseline, height, count, lit, color);
    }

    /// <summary>The site's rising bars: <paramref name="count"/> of them from <paramref name="x"/>, the first
    /// <paramref name="lit"/> in <paramref name="color"/>, the rest faint white. Gives the x after the group. Shared
    /// by the top bar's rating and the card screen's suggestion bars.</summary>
    internal static float RatingBars(CanvasItem mark, float x, float baseline, float height, int count, int lit, Color color)
    {
        for (int i = 0; i < count; i++)
        {
            float h = height * (i + 1) / count;
            mark.DrawRect(new Rect2(x, baseline - h, BarWidth, h), i < lit ? color : Faint);
            x += BarWidth + BarGap;
        }
        return x - BarGap;
    }

    /// <summary>Width of <paramref name="count"/> bars drawn by <see cref="RatingBars"/>.</summary>
    internal static float RatingBarsWidth(int count) => count * BarWidth + (count - 1) * BarGap;

    /// <summary>Give the table room and shift the tooltip left when it would run off the right edge.</summary>
    private static void SizeAndPlace(NHoverTipSet tips, Control mark, float preferredWidth)
    {
        Control tip = tips.GetNode("textHoverTipContainer").GetChild<Control>(0);
        RichTextLabel text = tip.GetNode<RichTextLabel>("%Description");
        ModTip.Spread(text, TableColumnGap);
        text.AutowrapMode = TextServer.AutowrapMode.Word;
        Rect2 viewport = mark.GetViewportRect();
        float boxPadding = Math.Max(0, tip.GetCombinedMinimumSize().X - text.GetCombinedMinimumSize().X);
        float available = viewport.Size.X - 2 * TipScreenMargin;
        float textWidth = Math.Clamp(available - boxPadding, 0, preferredWidth);
        text.CustomMinimumSize = new Vector2(textWidth, 0);
        tip.ResetSize();
        float tipWidth = Math.Max(tip.Size.X, textWidth + boxPadding);
        float left = viewport.Position.X + TipScreenMargin;
        float right = Math.Max(left, viewport.End.X - TipScreenMargin - tipWidth);
        tips.SetGlobalPosition(new Vector2(Math.Clamp(mark.GlobalPosition.X, left, right),
            mark.GlobalPosition.Y + mark.Size.Y + 20));
    }

    private static string Words(Strength strength)
    {
        if (strength.Run is { } run) return RunWords(strength, run);
        ActReading act = strength.Current;
        List<string> cells = Header("Fight");
        foreach (FightLine f in strength.Fights)
        {
            cells.AddRange(ComparisonRow(Name(f.Encounter), f.Taken, f.WinTaken, f.Turns, f.WinTurns));
        }
        // The fight the run was lost in, after the ones counted; not in the act total.
        if (strength.Lost is { } l)
            cells.AddRange(double.IsNaN(l.WinTaken)
                ? Row($"{Name(l.Encounter)} {LostTag}", Whole(l.Taken), Whole(l.Turns))
                : ComparisonRow($"{Name(l.Encounter)} {LostTag}", l.Taken, l.WinTaken, l.Turns, l.WinTurns));
        cells.AddRange(TotalRow("Act total", act));

        IEnumerable<string> acts = strength.Earlier.Append(act).Select(a => ActLine(a.Act, a.Verdict));
        // This act and the last fights as bars, the same block as the card tip's "?" (ActReadingTip.Block).
        // LiveRun.ActNow reads the act the player is in, so a new act with no fight yet shows dashes, not the last act's bars.
        string block = ActReadingTip.Block(LiveRun.ActNow().Read, VerdictTipBars);
        return $"{string.Join("\n", acts)}\n{ComparisonLegend}\n{block}\n[table=3]{string.Concat(cells)}[/table]";
    }

    /// <summary>The tip of a won run: the run and each act, then their damage and turns.</summary>
    private static string RunWords(Strength strength, RunReading run)
    {
        List<ActReading> acts = [.. strength.Earlier, strength.Current];
        List<string> lines = [RatingLine("Run", run.Verdict, 4, run.Op)];
        List<string> cells = Header("Act");
        foreach (ActReading act in acts)
        {
            lines.Add(ActLine(act.Act, act.Verdict));
            // Each finished act's row carries its bars too.
            cells.AddRange(Sums(ActLine(act.Act, act.Verdict), act));
        }
        cells.AddRange(TotalRow("Run total", run.Totals));
        return $"{string.Join("\n", lines)}\n{ComparisonLegend}\n[table=3]{string.Concat(cells)}[/table]";
    }

    private static string RecordWords(CombatRecords? records)
    {
        if (records == null) return "";
        string hit = records.BiggestHit > 0 ? $" · Max card dmg {Blue(Whole(records.BiggestHit))}" : "";
        return SectionGap + "[gold]Run damage[/gold]\n" +
            $"Total dmg {Blue(Whole(records.Damage))}{hit}" +
            SectionGap + "[gold]Turn bests[/gold]\n" +
            $"Dmg {Blue(Whole(records.MaxTurnDamage))} · Plays {Blue(Whole(records.MostCardsPlayed))} · " +
            $"Draws {Blue(Whole(records.MostCardsDrawn))} · Block {Blue(Whole(records.MostBlockGained))} · " +
            $"Energy +{Blue(Whole(records.MostBonusEnergy))}";
    }

    /// <summary>What the local player gave the others this run; nothing in solo or when all of it is zero.</summary>
    private static string TeamWords(TeamHelp? help) => help == null || help.IsEmpty ? "" :
        SectionGap + "[gold]Team help[/gold]\n" +
        $"Dmg enabled {Blue(Whole(help.DamageEnabled))} · Block given {Blue(Whole(help.Block))} · " +
        $"Energy given {Blue(Whole(help.Energy))} · Draws given {Blue(Whole(help.Draws))} · " +
        $"Cards created {Blue(Whole(help.CardsCreated))}";

    private static List<string> Sums(string name, Totals sums) =>
        ComparisonRow(name, sums.Taken, sums.WinTaken, sums.Turns, sums.WinTurns);

    private static List<string> TotalRow(string name, Totals sums) =>
        Row(TotalText($"[gold]{name}[/gold]"), TotalText(Comparison(sums.Taken, sums.WinTaken)),
            TotalText(Comparison(sums.Turns, sums.WinTurns)));

    private static string TotalText(string value) => $"[b][font_size=24]{value}[/font_size][/b]";

    private static string ChoiceWords(RunChoices? choices) => choices == null ? "" :
        SectionGap + $"[gold]Run choices[/gold]\nElites {Blue(Whole(choices.Elites))} · " +
        $"Rest {Blue(Whole(choices.Rested))} · Smith {Blue(Whole(choices.Smithed))} · " +
        $"Remove {Blue(Whole(choices.Removed))} · Rewards skipped {Blue(Whole(choices.SkippedRewardFloors))}";

        private const string LostTag = "[red](lost)[/red]";

    private static List<string> ComparisonRow(string name, double taken, double avgTaken, double turns, double avgTurns) =>
        Row(name, Comparison(taken, avgTaken), Comparison(turns, avgTurns));

    // Compare the displayed amounts so equally displayed values stay neutral.
    private static string Comparison(double actual, double average)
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
    private static List<string> Header(string name) => ActReadingTip.Header(name);

    private static List<string> Row(string name, params string[] numbers) => ActReadingTip.Row(name, numbers);

    private static string Blue(string value) => $"[blue]{value}[/blue]";

    private static string ActLine(int act, string verdict) => RatingLine($"Act {act + 1}", verdict, 3, false);

    // Tip-sized bars: the same shape as the top-bar mark's, sized to sit beside the tip's text.
    private const int TipBarWidth = 7, TipBarGap = 2, TipActBarsHeight = 22, TipRunBarsHeight = 24;
    private static readonly Dictionary<(int Count, int Lit, int Tone, bool Op), string> TipBarPaths = new();
    // Held so the resource cache keeps answering for them once loaded.
    private static readonly List<ImageTexture> TipBarTextures = new();
    private const string TipBarDir = "user://slaymystats/tipbars";

    /// <summary>The bars' colour for a suggestion's confidence in the tip: 3 bars green, 1 or 2 yellow, matching the
    /// suggested card's glow. Never red: red means the rules' "too late", not a weak suggestion.</summary>
    internal static Color ConfidenceColor(int bars) => bars >= 3 ? Win : Mid;

    /// <summary>Three rising bars, <paramref name="lit"/> of them in the confidence colour (none lit for 0: all three faint), as an inline tip image
    /// ("[img]...[/img]"); null if the image can't be made.</summary>
    internal static string? ConfidenceTipBars(int lit)
    {
        try
        {
            return $"[img]{TipBarPath(3, lit, ConfidenceColor(lit), false)}[/img]";
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't draw the tip's confidence bars: {e}");
            return null;
        }
    }

    /// <summary>The act reading's bars in the card tip: three rising bars, 3 lit green for ahead, 2 yellow for level, 1 red
    /// for behind, as the top-bar mark draws them; null for any other verdict or if the image can't be made.</summary>
    internal static string? VerdictTipBars(string verdict)
    {
        if (verdict is not (Ruler.Ahead or Ruler.Meeting or Ruler.Behind)) return null;
        try
        {
            return $"[img]{TipBarPath(3, verdict == Ruler.Ahead ? 3 : verdict == Ruler.Meeting ? 2 : 1, verdict == Ruler.Ahead ? Win : verdict == Ruler.Behind ? Loss : Mid, false)}[/img]";
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't draw the act reading's bars: {e}");
            return null;
        }
    }

    /// <summary>The saved image of a tip bar group (made once per shape and colour); throws if it can't be saved.</summary>
    private static string TipBarPath(int count, int lit, Color color, bool op)
    {
        var key = (count, lit, color.ToRgba32() is var rgba ? (int)rgba : 0, op);
        if (TipBarPaths.TryGetValue(key, out string? path)) return path;
        int height = count == 4 ? TipRunBarsHeight : TipActBarsHeight;
        int width = count * TipBarWidth + (count - 1) * TipBarGap;
        Image image = Image.CreateEmpty(width, height, false, Image.Format.Rgba8);
        image.Fill(new Color(0, 0, 0, 0));
        for (int i = 0; i < count; i++)
        {
            int h = (int)Math.Round((double)height * (i + 1) / count);
            image.FillRect(new Rect2I(i * (TipBarWidth + TipBarGap), height - h, TipBarWidth, h),
                i < lit ? color : Faint);
        }
        ImageTexture texture = ImageTexture.CreateFromImage(image);
        // RichTextLabel's [img] loads by path through ResourceLoader, and res:// is read-only in the
        // shipped game, so each texture is saved once as a binary resource under user://.
        DirAccess.MakeDirRecursiveAbsolute(TipBarDir);
        path = $"{TipBarDir}/bars_{count}_{lit}_{color.ToHtml(false)}_{(op ? "op" : "n")}.res";
        Error saved = ResourceSaver.Save(texture, path);
        if (saved != Error.Ok) throw new InvalidOperationException($"saving {path}: {saved}");
        TipBarTextures.Add(texture);
        TipBarPaths[key] = path;
        return path;
    }

    /// <summary>"Label" then the rating's bars as an inline image; falls back to the word if the image can't be made.</summary>
    private static string RatingLine(string label, string verdict, int count, bool op)
    {
        int lit = op ? 4 : verdict == Ruler.Ahead ? 3 : verdict == Ruler.Meeting ? 2 : verdict == Ruler.Behind ? 1 : 0;
        Color color = op ? Op : verdict == Ruler.Ahead ? Win : verdict == Ruler.Behind ? Loss : Mid;
        try
        {
            return $"{label} [img]{TipBarPath(count, lit, color, op)}[/img]";
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't draw the tip's rating bars: {e}");
            string word = op ? "[color=#87ceeb]OP[/color]" : verdict == Ruler.Ahead ? "[green]Hype[/green]"
                : verdict == Ruler.Behind ? "[red]Rough[/red]" : "[gold]Mid[/gold]";
            return $"{label}: {word}";
        }
    }

    private static string Whole(double value) =>
        Math.Round(value, MidpointRounding.AwayFromZero).ToString("0", CultureInfo.InvariantCulture);

    private static string Name(string encounter)
    {
        if (ModelDb.GetByIdOrNull<EncounterModel>(ModelId.Deserialize(encounter)) is not { } model) return encounter;
        string name = model.Title.GetFormattedText();
        MapPointType point = model.RoomType switch
        {
            RoomType.Elite => MapPointType.Elite,
            RoomType.Boss => MapPointType.Boss,
            _ => MapPointType.Monster,
        };
        string? icon = ImageHelper.GetRoomIconPath(point, model.RoomType, point == MapPointType.Boss ? model.Id : null);
        return string.IsNullOrEmpty(icon) || !ResourceLoader.Exists(icon) ? name : $"[img=20x20]{icon}[/img]\u00a0{name}";
    }
}
