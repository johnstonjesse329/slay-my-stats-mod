using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.ControllerInput;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The run-end screen's "View run online" button, drawn from the game's own button scene
/// (<c>game_over_button.tscn</c>, the one Continue, Leaderboard and Main Menu are instances of) so it matches them:
/// the same skip-button art, the same bold label with its outline, and the same hover (the colour shader's
/// saturation and value pushed up while hovered or focused). It is a plain <see cref="Control"/>, not one of the game's
/// button classes, on purpose: those register their hotkeys in the game's hotkey manager (View Run listens to
/// "confirm"), and this button must never answer to a key the screen's own buttons use. It takes clicks and the
/// controller's "select" only while it has focus. Its materials are its own copies, not shared with another button.
///
/// The label, whether it can be clicked and the address all come from the <see cref="RunLinkSnapshot"/> the owner
/// reads fresh each time (<see cref="Apply"/>); a click re-reads it too, so it can only open the page of a run the
/// site was seen to have.
/// </summary>
internal sealed class RunLinkButton
{
    private const string ScenePath = "res://scenes/screens/game_over_screen/game_over_button.tscn";
    private const string NodeName = "SlayMyStatsRunLink";
    // Wide enough for the longest label ("Couldn't verify run") at the game's button font size, so a change of label
    // never moves or resizes the button. The game's own buttons are 260 wide.
    private const float Width = 340, Gap = 20;
    // The game's hover look (NGameOverContinueButton): saturation and value up, scale up a touch.
    private const float HoverS = 1.2f, HoverV = 1.4f, HoverScale = 1.1f;
    // Greyed while it can't be clicked.
    private const float OffS = 0.3f, OffV = 0.7f;
    private static readonly StringName S = new("s"), V = new("v");

    private readonly Control _root;
    private readonly TextureRect? _image;
    private readonly ShaderMaterial? _hsv;
    private readonly Label _label;
    private readonly Func<RunLinkSnapshot> _latest;
    private readonly Action<string> _open;
    private bool _hovered, _focused, _pressed, _enabled, _wired;
    private ulong _lastOpen;
    private string? _shownLabel;
    private readonly Control _exit;

    /// <summary>Whether the button is still in the scene (a callback that comes late must check).</summary>
    public bool Alive => GodotObject.IsInstanceValid(_root) && _root.IsInsideTree();

    private RunLinkButton(Control root, Control exit, Func<RunLinkSnapshot> latest, Action<string> open)
    {
        _root = root;
        _exit = exit;
        _latest = latest;
        _open = open;
        _image = root.GetNodeOrNull<TextureRect>("Image");
        if (_image?.Material is ShaderMaterial shared)
        {
            // Its own copy: the hover tween must not tint any other button.
            _hsv = (ShaderMaterial)shared.Duplicate();
            _image.Material = _hsv;
        }
        _label = root.GetNode<Label>("Label");
    }

    /// <summary>
    /// Build the button beside <paramref name="exit"/> (the screen's active exit button: Main Menu, or Leaderboard
    /// for a Daily run), in the same container and on the same row, to its left. Returns null if the game's
    /// button scene can't be loaded. It starts hidden and unfocusable, and never takes focus.
    /// </summary>
    public static RunLinkButton? Create(Control exit, Func<RunLinkSnapshot> latest, Action<string> open)
    {
        if (exit.GetParent() is not Control parent) return null;
        if (ResourceLoader.Load<PackedScene>(ScenePath, null, ResourceLoader.CacheMode.Reuse) is not { } scene) return null;
        Control root = scene.Instantiate<Control>();
        root.Name = NodeName;
        // The scene has a hotkey glyph for the controller; this button has no hotkey to show.
        root.GetNodeOrNull("HotkeyIcon")?.QueueFree();
        RunLinkButton button = new(root, exit, latest, open);
        root.FocusMode = Control.FocusModeEnum.None;
        root.MouseFilter = Control.MouseFilterEnum.Stop;
        root.Visible = false;
        root.Modulate = new Color(1, 1, 1, 0);

        // Same anchors as the exit button so it follows the screen the way that button does; then moved left of it.
        root.AnchorLeft = exit.AnchorLeft;
        root.AnchorRight = exit.AnchorRight;
        root.AnchorTop = exit.AnchorTop;
        root.AnchorBottom = exit.AnchorBottom;
        parent.AddChild(root);
        // The exit button slides in from the side, so its current position is mid-flight; the game keeps where it ends
        // up in "_showPosition".
        Vector2 target = HarmonyLib.AccessTools.Field(exit.GetType(), "_showPosition")?.GetValue(exit) is Vector2 v ? v : exit.Position;
        root.Size = new Vector2(Width, exit.Size.Y);
        root.PivotOffset = root.Size / 2;
        root.Position = new Vector2(target.X - Gap - Width, target.Y);

        root.MouseEntered += () => { button._hovered = true; button.Look(); };
        root.MouseExited += () => { button._hovered = false; button._pressed = false; button.Look(); };
        root.FocusEntered += () => { button._focused = true; button.Look(); };
        root.FocusExited += () => { button._focused = false; button.Look(); };
        root.GuiInput += button.OnInput;
        return button;
    }

    /// <summary>Show the snapshot: label, grey or lit, clickable or not. Safe to call any number of times; does nothing once the button is gone.</summary>
    public void Apply(RunLinkSnapshot snapshot)
    {
        if (!Alive) return;
        if (_shownLabel != snapshot.Label)
        {
            _shownLabel = snapshot.Label;
            if (_label is MegaLabel mega) mega.SetTextAutoSize(snapshot.Label);
            else _label.Text = snapshot.Label;
        }
        _enabled = snapshot.Enabled;
        _root.MouseDefaultCursorShape = _enabled ? Control.CursorShape.PointingHand : Control.CursorShape.Arrow;
        _root.FocusMode = _enabled ? Control.FocusModeEnum.All : Control.FocusModeEnum.None;
        if (!_enabled && _root.HasFocus()) _root.ReleaseFocus();
        if (_enabled && !_wired)
        {
            // Controller: left of Main Menu is this button and back, so the stick can reach it. Done only now, once it
            // can be focused, and only by setting neighbours; focus itself is never moved.
            _wired = true;
            _exit.FocusNeighborLeft = _root.GetPath();
            _root.FocusNeighborRight = _exit.GetPath();
            _root.FocusNeighborLeft = _root.GetPath();
            _root.FocusNeighborTop = _root.GetPath();
            _root.FocusNeighborBottom = _root.GetPath();
        }
        Look();
    }

    /// <summary>Reveal it (fading in), once the owner decided the time and place are right and there is something to say.</summary>
    public void SetShown(bool shown)
    {
        if (!Alive || _root.Visible == shown) return;
        _root.Visible = shown;
        if (!shown) return;
        Tween fade = _root.CreateTween();
        fade.TweenProperty(_root, "modulate:a", 1f, 0.4);
    }

    private void Look()
    {
        if (!Alive || _hsv == null) return;
        bool lit = _enabled && (_hovered || _focused);
        float s = !_enabled ? OffS : lit ? HoverS : 1f;
        float v = !_enabled ? OffV : lit ? HoverV : 1f;
        // Set at once rather than tweened: the game's own tween is 0.05 s on the way in, and a tween here would have to be
        // stopped by a call the Workshop rules scan flags as stopping a program.
        _root.Scale = Vector2.One * (lit ? HoverScale : 1f);
        _hsv.SetShaderParameter(S, s);
        _hsv.SetShaderParameter(V, v);
    }

    private void OnInput(InputEvent input)
    {
        try
        {
            if (!_enabled) return;
            if (input is InputEventMouseButton { ButtonIndex: MouseButton.Left } mouse)
            {
                _root.AcceptEvent();
                // Like the game's buttons: the click counts when it is released on the button it started on.
                if (mouse.Pressed) _pressed = true;
                else if (_pressed && _hovered)
                {
                    _pressed = false;
                    Activate();
                }
            }
            else if (input.IsActionPressed(MegaInput.select) && _focused)
            {
                _root.AcceptEvent();
                Activate();
            }
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Run link: the button failed: {e.Message}");
        }
    }

    /// <summary>Opens the verified page, once. The snapshot is read again here: only a Ready one has an address, and it was
    /// built from the profile, slug and run the site was seen to list.</summary>
    private void Activate()
    {
        ulong now = Time.GetTicksMsec();
        if (_lastOpen != 0 && now - _lastOpen < 1500) return;
        RunLinkSnapshot snapshot = _latest();
        if (!snapshot.Enabled || snapshot.Url == null) return;
        _lastOpen = now;
        _open(snapshot.Url);
    }
}
