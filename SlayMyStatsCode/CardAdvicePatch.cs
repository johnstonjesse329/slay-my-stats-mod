using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the card reward screen: a small hot sauce bottle icon beside the skip and reroll buttons. Clicking it
/// fills its tip with one line for each offered card that has a reason to be picked: the deck's cards and relics it
/// synergizes with, and the gap it solves (see <see cref="SolveLists"/>). Nothing is said until the player asks,
/// nothing is drawn on the cards, and a reroll starts over.
/// </summary>
[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.RefreshOptions))]
public static class CardAdvicePatch
{
    private const string IconName = "SlayMyStatsAdvice";
    // The mod's own drawing, built into the .dll (art/advice_bottle.png, from tools/draw_advice_bottle.py).
    private const string IconFile = "advice_bottle.png";
    // One of the game's icons, shown only if the bottle can't be loaded.
    private const string SpareIconPath = "powers/flame_barrier_power.png";
    private static Texture2D? _bottle;
    private const float IconSize = 56;

    /// <summary>The cards that solve a deck gap, read from the .dll at launch; null leaves those reasons out.</summary>
    public static SolveLists? Solves { get; set; }

    [HarmonyPostfix]
    public static void Postfix(NCardRewardSelectionScreen __instance)
    {
        try
        {
            Control row = Traverse.Create(__instance).Field("_rewardAlternativesContainer").GetValue<Control>();
            // A reroll comes through here again: the old icon (and its click) goes.
            if (row.GetNodeOrNull(IconName) is { } old)
            {
                old.Name = "SlayMyStatsAdviceGone";
                old.QueueFree();
            }
            if (Offered(__instance) is not { } cards) return;
            row.AddChild(MakeIcon(cards));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't add the card suggestions icon: {e}");
        }
    }

    /// <summary>The cards on offer; null when there should be no icon.</summary>
    private static List<CardModel>? Offered(NCardRewardSelectionScreen screen)
    {
        if (Solves == null && LiveRun.Pack?.Synergy == null) return null;
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) == null) return null;
        var options = Traverse.Create(screen).Field("_options").GetValue<IReadOnlyList<CardCreationResult>>();
        return options == null || options.Count == 0 ? null : options.Select(o => o.Card).ToList();
    }

    /// <summary>The tip's words for these cards against the deck and relics as they are now.</summary>
    private static string Words(List<CardModel> cards)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return PickReasons.Nothing;
        List<string> deck = me.Deck.Cards.Select(c => c.Id.ToString()).ToList();
        string character = me.Character.Id.Entry;
        return PickReasons.Words(cards.Select(card => new CardReasons(card.Title,
            LiveRun.Pack?.Synergy is { } table
                ? PickReasons.With(LiveRun.Synergy(table, card, PickReasons.NotALink))
                : [],
            Solves?.Solved(character, card.Id.ToString(), deck) ?? [])));
    }

    /// <summary>The hot sauce bottle, read once from the .dll; the game's flame if that fails.</summary>
    private static Texture2D IconTexture()
    {
        if (_bottle != null) return _bottle;
        try
        {
            Image image = new();
            if (MainFile.Bundled(IconFile) is { } png && image.LoadPngFromBuffer(png) == Error.Ok)
            {
                image.GenerateMipmaps();
                return _bottle = ImageTexture.CreateFromImage(image);
            }
            MainFile.Logger.Error($"Advice: {IconFile} isn't in the .dll or isn't a PNG; using a game icon instead.");
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't load {IconFile}: {e}");
        }
        return ResourceLoader.Load<Texture2D>(ImageHelper.GetImagePath(SpareIconPath));
    }

    internal static TextureRect MakeIcon(List<CardModel> cards) => MakeIcon(() => cards);

    /// <param name="cards">Asked on each click, for a screen whose cards change while it is open (the shop).</param>
    internal static TextureRect MakeIcon(Func<List<CardModel>> cards)
    {
        TextureRect icon = new()
        {
            Name = IconName,
            Texture = IconTexture(),
            // The drawing is larger than it is shown, so shrink it smoothly.
            TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
            CustomMinimumSize = new Vector2(IconSize, IconSize),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = Control.MouseFilterEnum.Stop,
            MouseDefaultCursorShape = Control.CursorShape.PointingHand,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        };
        string? words = null;

        void Show()
        {
            NHoverTipSet.Remove(icon);
            NHoverTipSet.CreateAndShow(icon, ModTip.Create(PickReasons.TipTitle, words ?? ""));
        }

        icon.MouseEntered += () =>
        {
            try
            {
                Show();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't show the tip: {e}");
            }
        };
        icon.MouseExited += () => NHoverTipSet.Remove(icon);
        icon.GuiInput += input =>
        {
            if (input is not InputEventMouseButton { ButtonIndex: MouseButton.Left, Pressed: true }) return;
            icon.AcceptEvent();
            try
            {
                // A second click puts the words away again.
                words = words == null ? Words(cards()) : null;
                Show();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't work out the card suggestions: {e}");
            }
        };
        icon.TreeExiting += () => NHoverTipSet.Remove(icon);
        return icon;
    }
}
