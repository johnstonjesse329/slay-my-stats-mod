using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.ControllerInput;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.Settings;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The full-screen panel the run strength mark opens: a game capstone screen (like the deck view) with a tab per act that has
/// fights and one for the whole run, and a "Give feedback" button. Built in code, from the game's own tab, back button and
/// rich text label; the words and tables come from <see cref="RunPanelText"/>. While open it follows the run: a finished fight
/// or a new room refreshes the tabs and rows, keeping the selected tab and the scroll.
/// </summary>
public partial class RunPanelScreen : Control, ICapstoneScreen
{
    private const float MaxWidth = 1440, SideMargin = 40, TopMargin = 110, FooterBottom = 244, FooterHeight = 110;
    private const float NumberWidth = 300;
    private const int BodyFont = 24, ColumnGap = 24, HalfGap = 80, StatWidth = 480;
    private static readonly Color Muted = new("c1c8cc"), Gold = new("e0c468");

    private Control _column = null!;
    private HBoxContainer _tabRow = null!;
    private VBoxContainer _body = null!;
    private Button _give = null!;
    private Control? _back;
    private ScrollContainer? _scroll;
    private readonly Dictionary<NSettingsTab, PanelTab> _tabButtons = new();
    private List<PanelTab> _tabs = [];
    private bool _chosen;
    private int? _selected;
    private bool _subscribed, _opened;
    private Action<CombatRoom>? _won;
    private Action? _entered;

    public NetScreenType ScreenType => NetScreenType.None;

    public bool UseSharedBackstop => true;

    public Control? DefaultFocusedControl => (Control?)SelectedButton() ?? _give;

    /// <summary>True while the panel is the open capstone screen.</summary>
    internal static bool IsShowing => NCapstoneContainer.Instance?.CurrentCapstoneScreen is RunPanelScreen;

    /// <summary>Open the panel, or close it when it is already the open screen.</summary>
    internal static void Toggle()
    {
        try
        {
            if (NCapstoneContainer.Instance is not { } container) return;
            if (container.CurrentCapstoneScreen is RunPanelScreen)
            {
                container.Close();
                return;
            }
            container.Open(new RunPanelScreen());
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't open the run panel: {e}");
        }
    }

    public override void _Ready()
    {
        try
        {
            Name = "SlayMyStatsRunPanel";
            SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            MouseFilter = MouseFilterEnum.Stop;

            _column = new Control { Name = "Column", MouseFilter = MouseFilterEnum.Ignore };
            AddChild(_column);
            VBoxContainer rows = new() { MouseFilter = MouseFilterEnum.Ignore };
            rows.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            rows.AddThemeConstantOverride("separation", 12);
            _column.AddChild(rows);

            _tabRow = new HBoxContainer { Name = "Tabs", MouseFilter = MouseFilterEnum.Ignore };
            _tabRow.AddThemeConstantOverride("separation", 8);
            rows.AddChild(_tabRow);

            _body = new VBoxContainer { Name = "Body", SizeFlagsVertical = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
            _body.AddThemeConstantOverride("separation", 10);
            rows.AddChild(_body);

            HBoxContainer footer = new() { Name = "Footer", CustomMinimumSize = new Vector2(0, FooterHeight), MouseFilter = MouseFilterEnum.Ignore };
            // The game's back button sits bottom-left of the screen on its own; this keeps the row's height.
            footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });
            _give = new Button { Text = "Give feedback", CustomMinimumSize = new Vector2(280, 64), SizeFlagsVertical = SizeFlags.ShrinkCenter,
                FocusMode = FocusModeEnum.All };
            _give.AddThemeFontSizeOverride("font_size", 26);
            ModFeedback.StyleButton(_give, primary: true);
            _give.Pressed += OpenFeedback;
            footer.AddChild(_give);
            rows.AddChild(footer);

            Resized += Layout;
            Layout();
            AddBackButton();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't build the run panel: {e}");
        }
    }

    public void AfterCapstoneOpened()
    {
        try
        {
            _opened = true;
            Layout();
            Subscribe();
            if (_back is NBackButton back) back.Enable();
            Refresh("opened");
            NHotkeyManager.Instance?.PushHotkeyPressedBinding(MegaInput.viewDeckAndTabLeft, this, TabLeft);
            NHotkeyManager.Instance?.PushHotkeyPressedBinding(MegaInput.viewExhaustPileAndTabRight, this, TabRight);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't open the run panel: {e}");
        }
    }

    public void AfterCapstoneClosed()
    {
        try
        {
            _opened = false;
            Unsubscribe();
            NHotkeyManager.Instance?.RemoveHotkeyPressedBinding(MegaInput.viewDeckAndTabLeft, this, TabLeft);
            NHotkeyManager.Instance?.RemoveHotkeyPressedBinding(MegaInput.viewExhaustPileAndTabRight, this, TabRight);
            if (_back is NBackButton back) back.Disable();
            MainFile.Logger.Info("Stats: run panel closed.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't close the run panel cleanly: {e}");
        }
        Visible = false;
        QueueFree();
    }

    public override void _ExitTree() => Unsubscribe();

    private void Subscribe()
    {
        if (_subscribed) return;
        _won = _ => Callable.From(() => Refresh("fight won")).CallDeferred();
        _entered = () => Callable.From(() => Refresh("room entered")).CallDeferred();
        CombatManager.Instance.CombatWon += _won;
        RunManager.Instance.RoomEntered += _entered;
        _subscribed = true;
    }

    private void Unsubscribe()
    {
        if (!_subscribed) return;
        _subscribed = false;
        if (CombatManager.Instance != null && _won != null) CombatManager.Instance.CombatWon -= _won;
        if (RunManager.Instance != null && _entered != null) RunManager.Instance.RoomEntered -= _entered;
    }

    /// <summary>The game's back button (closes the capstone; Esc and B do the same); a plain game-styled button if the scene can't be loaded.</summary>
    private void AddBackButton()
    {
        try
        {
            NBackButton back = GD.Load<PackedScene>("res://scenes/ui/back_button.tscn").Instantiate<NBackButton>();
            AddChild(back);
            back.Connect(NClickableControl.SignalName.Released, Callable.From<NButton>(_ => NCapstoneContainer.Instance?.Close()));
            _back = back;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: the game's back button isn't available for the run panel, using a plain one: {e.Message}");
            Button plain = new() { Text = "Back", CustomMinimumSize = new Vector2(160, 64), FocusMode = FocusModeEnum.All };
            plain.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomLeft);
            plain.OffsetLeft = 40;
            plain.OffsetRight = 200;
            plain.OffsetTop = -FooterBottom - 87;
            plain.OffsetBottom = -FooterBottom - 23;
            ModFeedback.StyleButton(plain, primary: false);
            plain.Pressed += () => NCapstoneContainer.Instance?.Close();
            AddChild(plain);
            _back = plain;
        }
    }

    /// <summary>Up to <see cref="MaxWidth"/> wide and centred, narrower with the window.</summary>
    private void Layout()
    {
        if (_column == null) return;
        float width = Math.Max(320, Math.Min(MaxWidth, Size.X - 2 * SideMargin));
        _column.Position = new Vector2((Size.X - width) / 2, TopMargin);
        _column.Size = new Vector2(width, Math.Max(200, Size.Y - TopMargin - FooterBottom));
    }

    // ---- data ----

    private void Refresh(string why)
    {
        if (!_opened || !IsInstanceValid(this) || IsQueuedForDeletion()) return;
        try
        {
            Strength? strength = LiveRun.Strength();
            int currentAct = RunManager.Instance.DebugOnlyGetState()?.CurrentActIndex ?? 0;
            List<PanelTab> tabs = RunPanelText.Tabs(strength);
            if (!_chosen || !tabs.Any(t => t.Act == _selected))
            {
                _selected = tabs[RunPanelText.Opening(tabs, strength, currentAct)].Act;
                _chosen = true;
            }
            float scroll = _scroll?.ScrollVertical ?? 0;
            bool sameTabs = tabs.Select(t => t.Label).SequenceEqual(_tabs.Select(t => t.Label));
            bool focusOnTab = GetViewport()?.GuiGetFocusOwner() is NSettingsTab;
            _tabs = tabs;
            if (!sameTabs) BuildTabs();
            MarkSelected();
            BuildBody(strength);
            if (_scroll is { } s)
            {
                float keep = scroll;
                Callable.From(() => { if (IsInstanceValid(s)) s.ScrollVertical = (int)keep; }).CallDeferred();
            }
            if (!sameTabs && focusOnTab) SelectedButton()?.GrabFocus();
            MainFile.Logger.Info($"Stats: run panel {why} ({tabs.Count} tabs, on {_tabs.First(t => t.Act == _selected).Label}).");
            if (why == "opened") Callable.From(() => { if (IsInstanceValid(this)) DefaultFocusedControl?.GrabFocus(); }).CallDeferred();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Stats: couldn't refresh the run panel: {e}");
        }
    }

    private NSettingsTab? SelectedButton() =>
        _tabButtons.FirstOrDefault(pair => pair.Value.Act == _selected).Key is { } button && IsInstanceValid(button) ? button : null;

    private void BuildTabs()
    {
        foreach (Node child in _tabRow.GetChildren())
        {
            _tabRow.RemoveChild(child);
            child.QueueFree();
        }
        _tabButtons.Clear();
        PackedScene scene = GD.Load<PackedScene>("res://scenes/screens/settings_tab.tscn");
        foreach (PanelTab tab in _tabs)
        {
            NSettingsTab button = scene.Instantiate<NSettingsTab>();
            button.Name = tab.Label;
            _tabRow.AddChild(button);
            button.SetLabel(tab.Label);
            PanelTab picked = tab;
            button.Connect(NClickableControl.SignalName.Released, Callable.From<NSettingsTab>(_ => Pick(picked)));
            _tabButtons[button] = tab;
        }
    }

    private void MarkSelected()
    {
        foreach ((NSettingsTab button, PanelTab tab) in _tabButtons)
        {
            if (tab.Act == _selected) button.Select();
            else button.Deselect();
        }
    }

    private void Pick(PanelTab tab)
    {
        if (tab.Act == _selected) return;
        _selected = tab.Act;
        _scroll = null;
        MarkSelected();
        BuildBody(LiveRun.Strength());
    }

    private void TabLeft() => Step(-1);

    private void TabRight() => Step(1);

    private void Step(int by)
    {
        if (ModFeedback.IsOpen) return;
        int at = _tabs.FindIndex(t => t.Act == _selected) + by;
        if (at < 0 || at >= _tabs.Count) return;
        Pick(_tabs[at]);
        SelectedButton()?.GrabFocus();
    }

    private void OpenFeedback()
    {
        string? last = LiveRun.Strength() is { } s ? (s.Lost ?? s.Fights.LastOrDefault())?.Encounter : null;
        ModFeedback.Open(this, fromRun: true, lastEncounter: last, onClosed: () =>
        {
            // Back to the button that opened it, so the next Esc closes the panel.
            Callable.From(() => { if (IsInstanceValid(_give) && _give.IsInsideTree()) _give.GrabFocus(); }).CallDeferred();
        });
    }

    // ---- drawing ----

    private void BuildBody(Strength? strength)
    {
        foreach (Node child in _body.GetChildren())
        {
            _body.RemoveChild(child);
            child.QueueFree();
        }
        _scroll = null;
        PanelTab tab = _tabs.First(t => t.Act == _selected);
        if (tab.Act is { } act) BuildAct(strength, act);
        else BuildRun(strength);
    }

    private void BuildAct(Strength? strength, int act)
    {
        ActFights? fights = strength?.PerAct.FirstOrDefault(a => a.Act == act);
        ActReading? reading = strength?.All.FirstOrDefault(a => a.Act == act);
        _body.AddChild(Text(StrengthMarkPatch.ActLine(act, reading?.Verdict ?? "")));
        _body.AddChild(Row($"[color=#c1c8cc]Fight[/color]", $"[color=#c1c8cc]{RunPanelText.ColumnTaken}[/color]",
            $"[color=#c1c8cc]{RunPanelText.ColumnTurns}[/color]"));

        VBoxContainer list = new() { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        list.AddThemeConstantOverride("separation", 8);
        foreach (FightLine f in fights?.Lines ?? [])
            list.AddChild(FightRow(f, lost: false));
        // The fight the run was lost in, after the ones counted; not in the act's total.
        if (fights?.Lost is { } l) list.AddChild(FightRow(l, lost: true));
        AddScroll(list);
        // The total stays fixed under the scrolling list, so it is always in view.
        (string taken, string turns) = reading == null ? ("–", "–") : RunPanelText.TotalCells(reading);
        _body.AddChild(Row(RunPanelText.TotalText("[gold]Act total[/gold]"), taken, turns));
    }

    private Control FightRow(FightLine f, bool lost)
    {
        (string name, string taken, string turns) = RunPanelText.FightCells(StrengthMarkPatch.Name(f.Encounter), f, lost);
        return Row(name, taken, turns);
    }

    private void BuildRun(Strength? strength)
    {
        VBoxContainer content = new() { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        content.AddThemeConstantOverride("separation", 14);
        if (strength == null)
        {
            content.AddChild(Text(RunPanelText.NoFights));
            AddScroll(content);
            return;
        }
        if (strength.Run is { } run)
        {
            content.AddChild(Text(StrengthMarkPatch.RatingLine(RunPanelText.RunLabel, run.Verdict, 4, run.Op)));
            content.AddChild(Row($"[color=#c1c8cc]Act[/color]", $"[color=#c1c8cc]{RunPanelText.ColumnTaken}[/color]",
                $"[color=#c1c8cc]{RunPanelText.ColumnTurns}[/color]"));
            foreach (ActReading a in strength.All)
            {
                (string taken, string turns) = RunPanelText.SumCells(a);
                content.AddChild(Row(StrengthMarkPatch.ActLine(a.Act, a.Verdict), taken, turns));
            }
            (string runTaken, string runTurns) = RunPanelText.TotalCells(run.Totals);
            content.AddChild(Row(RunPanelText.TotalText("[gold]Run total[/gold]"), runTaken, runTurns));
        }
        (List<RunPanelText.StatBlock> mineA, List<RunPanelText.StatBlock> mineB) =
            RunPanelText.YourStats(LiveRun.RecordsSoFar(strength.FightCount), LiveRun.ChoicesSoFar());
        List<RunPanelText.StatBlock> party = RunPanelText.PartyStats(LiveRun.TeamHelpSoFar());
        HBoxContainer halves = new() { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        halves.AddThemeConstantOverride("separation", HalfGap);
        bool mine = mineA.Count + mineB.Count > 0;
        if (mine) halves.AddChild(StatHalf(RunPanelText.YourStatsHeading, mineA, mineB));
        if (party.Count > 0) halves.AddChild(StatHalf(RunPanelText.PartyStatsHeading, party));
        if (halves.GetChildCount() > 0) content.AddChild(halves);
        AddScroll(content);
    }

    /// <summary>A gold heading over side-by-side columns of stat blocks; only as wide as its text.</summary>
    private static VBoxContainer StatHalf(string heading, params List<RunPanelText.StatBlock>[] columns)
    {
        VBoxContainer half = new() { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkBegin, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        half.AddThemeConstantOverride("separation", 8);
        half.AddChild(Text($"[gold]{heading}[/gold]"));
        HBoxContainer cols = new() { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        cols.AddThemeConstantOverride("separation", ColumnGap);
        foreach (List<RunPanelText.StatBlock> column in columns)
        {
            if (column.Count == 0) continue;
            VBoxContainer stack = new()
            {
                MouseFilter = MouseFilterEnum.Ignore, SizeFlagsVertical = SizeFlags.ShrinkBegin,
                SizeFlagsHorizontal = SizeFlags.ExpandFill, CustomMinimumSize = new Vector2(StatWidth, 0),
            };
            stack.AddThemeConstantOverride("separation", 14);
            foreach (RunPanelText.StatBlock block in column)
            {
                VBoxContainer list = new() { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
                list.AddThemeConstantOverride("separation", 8);
                list.AddChild(Text($"[gold]{block.Subheading}[/gold]"));
                foreach (string row in block.Rows) list.AddChild(Text(row));
                stack.AddChild(list);
            }
            cols.AddChild(stack);
        }
        half.AddChild(cols);
        return half;
    }

    /// <summary>The list under the fixed rows: scrolls by wheel, and by up/down while focused (so a controller can read a long list).</summary>
    private void AddScroll(Control content)
    {
        ScrollContainer scroll = new()
        {
            SizeFlagsVertical = SizeFlags.ExpandFill,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FocusMode = FocusModeEnum.All,
        };
        StyleBoxFlat focus = new() { BgColor = new Color(0, 0, 0, 0), BorderColor = Gold, DrawCenter = false };
        focus.SetBorderWidthAll(2);
        focus.SetCornerRadiusAll(6);
        scroll.AddThemeStyleboxOverride("focus", focus);
        scroll.GuiInput += input =>
        {
            int direction = input.IsActionPressed(MegaInput.down) ? 1 : input.IsActionPressed(MegaInput.up) ? -1 : 0;
            if (direction == 0) return;
            double max = scroll.GetVScrollBar().MaxValue - scroll.GetVScrollBar().Page;
            // At either end the key moves focus on to the next control instead.
            if ((direction < 0 && scroll.ScrollVertical <= 0) || (direction > 0 && scroll.ScrollVertical >= max)) return;
            scroll.ScrollVertical = Math.Clamp(scroll.ScrollVertical + direction * 120, 0, (int)Math.Ceiling(max));
            scroll.AcceptEvent();
        };
        scroll.AddChild(content);
        _body.AddChild(scroll);
        _scroll = scroll;
    }

    private HBoxContainer Row(string name, string taken, string turns)
    {
        HBoxContainer row = new() { MouseFilter = MouseFilterEnum.Ignore };
        row.AddThemeConstantOverride("separation", ColumnGap);
        MegaRichTextLabel first = Text(name);
        first.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(first);
        foreach (string number in new[] { taken, turns })
        {
            MegaRichTextLabel cell = Text($"[right]{number}[/right]");
            cell.CustomMinimumSize = new Vector2(NumberWidth, 0);
            row.AddChild(cell);
        }
        return row;
    }

    private static MegaRichTextLabel Text(string bbcode)
    {
        MegaRichTextLabel label = new()
        {
            BbcodeEnabled = true,
            FitContent = true,
            ScrollActive = false,
            AutoSizeEnabled = false,
            AutowrapMode = TextServer.AutowrapMode.Word,
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
        };
        label.AddThemeFontSizeOverride("normal_font_size", BodyFont);
        label.AddThemeFontSizeOverride("bold_font_size", BodyFont);
        label.AddThemeColorOverride("default_color", new Color("f5efdc"));
        label.Text = bbcode;
        return label;
    }
}
