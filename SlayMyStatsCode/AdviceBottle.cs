using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The one hot sauce bottle in the top bar, beside the run rating mark (<see cref="StrengthMarkPatch"/>). Screens that
/// have suggestions (card reward, shop, card grids, the map) don't draw an icon of their own: each one
/// <see cref="Offer"/>s a provider here. The bottle shows while some provider is live (its screen is up and its
/// Settings switch is on); the most recently offered live provider is the active one. Hovering shows its title and
/// words, a click asks it to toggle its suggestions on or off. When the active provider changes, stops being live or
/// its screen leaves the tree, its <c>off</c> is called so nothing it drew stays behind.
/// </summary>
[HarmonyPatch(typeof(NTopBar), nameof(NTopBar.Initialize))]
public static class AdviceBottle
{
    private const string BottleName = "SlayMyStatsAdviceBottle";
    // Where the run rating mark sits in the top bar (StrengthMark.cs); the bottle goes right after it.
    private const string MarkName = "SlayMyStatsStrength";
    // The mod's own drawing, built into the .dll (art/advice_bottle.png, from tools/draw_advice_bottle.py).
    private const string IconFile = "advice_bottle.png";
    // One of the game's icons, shown only if the bottle can't be loaded.
    private const string SpareIconPath = "powers/flame_barrier_power.png";
    // The top bar is 80 px tall; the bottle reads clearly larger than the 56 px icons it replaces.
    private const float BottleSize = 72;
    private const float TipGap = 20, TipScreenMargin = 16;

    private sealed class Provider(Node owner, string title, Func<bool> live, Func<string?> toggle, Action off)
    {
        public Node Owner { get; } = owner;
        public string Title { get; } = title;
        public Func<bool> Live { get; } = live;
        public Func<string?> Toggle { get; } = toggle;
        public Action Off { get; } = off;
    }

    // In the order offered: the last live one is the active one.
    private static readonly List<Provider> Providers = [];
    private static readonly HashSet<Node> Watched = [];
    private static Texture2D? _texture;
    private static TextureRect? _bottle;
    private static SceneTree? _hooked;
    private static Provider? _active;
    private static string? _words;
    private static bool _tickFailed;

    [HarmonyPostfix]
    public static void Postfix(NTopBar __instance)
    {
        try
        {
            Add(__instance);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't add the bottle to the top bar: {e}");
        }
    }

    /// <summary>
    /// Offer suggestions for a screen. A second offer for the same owner replaces the first (calling its
    /// <paramref name="off"/>), so a screen that refreshes can offer again. The provider goes when the owner leaves the tree.
    /// </summary>
    /// <param name="live">This screen is showing right now and its Settings switch is on.</param>
    /// <param name="toggle">Called on a click: turns the suggestions on and gives the tip's words, or turns them
    /// off and gives null.</param>
    /// <param name="off">Takes everything away (tints and so on); safe to call when already off.</param>
    internal static void Offer(Node owner, string title, Func<bool> live, Func<string?> toggle, Action off)
    {
        Withdraw(owner);
        Providers.Add(new Provider(owner, title, live, toggle, off));
        if (!Watched.Add(owner)) return;
        owner.TreeExiting += () =>
        {
            Watched.Remove(owner);
            Withdraw(owner);
        };
    }

    /// <summary>Drop this owner's provider, if it has one, after calling its <c>off</c>.</summary>
    internal static void Withdraw(Node owner)
    {
        foreach (Provider p in Providers.Where(p => p.Owner == owner).ToList())
        {
            Providers.Remove(p);
            if (p == _active) Deactivate();
            else SafeOff(p);
        }
    }

    private static void SafeOff(Provider provider)
    {
        try
        {
            provider.Off();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't put away the suggestions for {provider.Title}: {e}");
        }
    }

    /// <summary>Put the active provider away and forget its words.</summary>
    private static void Deactivate()
    {
        if (_active is { } old) SafeOff(old);
        _active = null;
        _words = null;
        if (_bottle != null && GodotObject.IsInstanceValid(_bottle)) NHoverTipSet.Remove(_bottle);
    }

    private static void Add(NTopBar bar)
    {
        if (_bottle != null && GodotObject.IsInstanceValid(_bottle)) _bottle.QueueFree();
        TextureRect bottle = NewBottle();
        _bottle = bottle;

        bottle.MouseEntered += () =>
        {
            try
            {
                Show(bottle);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't show the tip: {e}");
            }
        };
        bottle.MouseExited += () => NHoverTipSet.Remove(bottle);
        bottle.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
            bottle.AcceptEvent();
            try
            {
                if (_active is not { } active) return;
                _words = active.Toggle();
                Show(bottle);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't work out the suggestions: {e}");
            }
        };

        void Hook()
        {
            if (bottle.GetTree() is not { } tree || tree == _hooked) return;
            _hooked = tree;
            tree.ProcessFrame += Tick;
        }

        bottle.TreeEntered += Hook;
        bottle.TreeExiting += () =>
        {
            if (_hooked != null && GodotObject.IsInstanceValid(_hooked)) _hooked.ProcessFrame -= Tick;
            _hooked = null;
            NHoverTipSet.Remove(bottle);
            Deactivate();
            if (_bottle == bottle) _bottle = null;
        };

        // Right after the run rating mark, wherever the two patches run first; else after the room icons.
        bar.LeftContainer.AddChild(bottle);
        Node? mark = bar.LeftContainer.GetNodeOrNull(MarkName);
        bar.LeftContainer.MoveChild(bottle, (mark ?? bar.RoomIconsContainer).GetIndex() + 1);
        if (bottle.IsInsideTree()) Hook();
    }

    /// <summary>Once a frame: drop providers whose owner is gone, pick the active one, show or hide the bottle.</summary>
    private static void Tick()
    {
        try
        {
            if (_bottle == null || !GodotObject.IsInstanceValid(_bottle)) return;
            foreach (Provider gone in Providers.Where(p => !GodotObject.IsInstanceValid(p.Owner)).ToList())
            {
                Providers.Remove(gone);
                if (gone == _active) Deactivate();
            }
            Provider? now = Providers.LastOrDefault(IsLive);
            if (now != _active)
            {
                Deactivate();
                _active = now;
            }
            _bottle.Visible = _active != null;
        }
        catch (Exception e)
        {
            if (_tickFailed) return;
            _tickFailed = true;
            MainFile.Logger.Error($"Advice: the top bar bottle failed: {e}");
        }
    }

    private static bool IsLive(Provider provider)
    {
        try
        {
            return provider.Live();
        }
        catch (Exception e)
        {
            if (!_tickFailed) MainFile.Logger.Error($"Advice: couldn't tell if {provider.Title} is live: {e}");
            _tickFailed = true;
            return false;
        }
    }

    /// <summary>The active provider's title and words, directly under the bottle (the way the rating mark's tip is placed).</summary>
    private static void Show(TextureRect bottle)
    {
        NHoverTipSet.Remove(bottle);
        if (_active is not { } active) return;
        NHoverTipSet? tips = NHoverTipSet.CreateAndShow(bottle, ModTip.Create(active.Title, _words ?? ""));
        if (tips == null) return;
        Control tip = tips.GetNode("textHoverTipContainer").GetChild<Control>(0);
        Rect2 viewport = bottle.GetViewportRect();
        float width = Math.Max(tip.Size.X, tip.GetCombinedMinimumSize().X);
        float left = viewport.Position.X + TipScreenMargin;
        float right = Math.Max(left, viewport.End.X - TipScreenMargin - width);
        tips.SetGlobalPosition(new Vector2(Math.Clamp(bottle.GlobalPosition.X, left, right),
            bottle.GlobalPosition.Y + bottle.Size.Y + TipGap));
    }

    /// <summary>The hot sauce bottle, read once from the .dll; the game's flame if that fails.</summary>
    private static Texture2D IconTexture()
    {
        if (_texture != null) return _texture;
        try
        {
            Image image = new();
            if (MainFile.Bundled(IconFile) is { } png && image.LoadPngFromBuffer(png) == Error.Ok)
            {
                image.GenerateMipmaps();
                return _texture = ImageTexture.CreateFromImage(image);
            }
            MainFile.Logger.Error($"Advice: {IconFile} isn't in the .dll or isn't a PNG; using a game icon instead.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't load {IconFile}: {e}");
        }
        return ResourceLoader.Load<Texture2D>(ImageHelper.GetImagePath(SpareIconPath));
    }

    private static TextureRect NewBottle() => new()
    {
        Name = BottleName,
        Texture = IconTexture(),
        // The drawing is larger than it is shown, so shrink it smoothly.
        TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
        CustomMinimumSize = new Vector2(BottleSize, BottleSize),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Stop,
        MouseDefaultCursorShape = Control.CursorShape.PointingHand,
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        Visible = false,
    };
}
