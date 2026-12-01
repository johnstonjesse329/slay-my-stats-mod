using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the card reward screen: a small hot sauce bottle icon beside the skip and reroll buttons. Clicking it
/// fills its tip with a line for each offered card there is something to say about (see <see cref="PickReasons"/>),
/// outlines those cards with the game's own card highlight (green: fills a need or synergizes with the deck;
/// yellow: nothing in the deck uses it yet; red: too late for it) and turns the Skip button green when skipping is
/// the suggestion. A second click takes it all away. Nothing is said or drawn until the player asks, and a reroll
/// starts over.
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

    /// <summary>The player's switch for the whole thing (<see cref="DisplaySettings.CardSuggestions"/>): off, no
    /// screen gets the icon.</summary>
    internal static bool SwitchedOff => LiveRun.Settings is { CardSuggestions: false };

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
            if (SwitchedOff || Offered(__instance) is not { } cards) return;
            row.AddChild(MakeIcon(() => cards, Painter(__instance)));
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

    /// <summary>What the suggestions say about some offered cards, in the order given, and the act (1 to 3).</summary>
    internal sealed record Judged(int Act, IReadOnlyList<(CardModel Card, CardReasons Reasons)> Cards)
    {
        public string Words => PickReasons.Words(Cards.Select(c => c.Reasons));
    }

    /// <summary>These cards against the deck and relics as they are now; null outside a run.</summary>
    private static Judged? Judge(List<CardModel> cards)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return null;
        List<string> deck = me.Deck.Cards.Select(c => c.Id.ToString()).ToList();
        List<string> relics = me.Relics.Select(r => r.Id.ToString()).ToList();
        string character = me.Character.Id.Entry;
        int act = state.CurrentActIndex + 1;
        JsonObject? table = LiveRun.Pack?.Synergy;
        int ascension = state.AscensionLevel;
        return new Judged(act, cards.Select(card =>
        {
            string id = card.Id.ToString();
            IReadOnlyList<string> needs = Solves?.Solved(character, id, act, deck, relics) ?? [];
            return (card, PickReasons.Judge(card.Title,
                table != null ? PickReasons.With(LiveRun.Synergy(table, card, PickReasons.NotALink)) : [],
                needs,
                Solves?.Covered(id, deck, relics) ?? false,
                // Without the lists nothing can be called too late.
                Solves?.Listed(id) ?? true,
                card.EnergyCost.CostsX || card.EnergyCost.Canonical >= 2,
                // Without the synergy file every card counts as one that could link, and none as speculative.
                table == null || (LiveRun.Item(card) is { } item && Synergy.CanLink(table, item, PickReasons.NotALink)),
                table == null ? 1 : act,
                table != null && LiveRun.Unfed(table, card, PickReasons.Boost, PickReasons.NotALink),
                needs.Count > 0 && needs.All(gap => SolveLists.Soft(gap, act, ascension))));
        }).ToList());
    }

    private static Color? Outline(PickState state) => state switch
    {
        PickState.Need or PickState.PaysOff => new Color(StsColors.green, NCardHighlight.gold.A),
        PickState.Speculative or PickState.Unfed or PickState.SoftNeed => NCardHighlight.gold,
        PickState.TooLate => NCardHighlight.red,
        _ => null,
    };

    /// <summary>Draws the outlines and the Skip colour for a reward screen; called with null it puts back what
    /// the game had.</summary>
    private static Action<Judged?> Painter(NCardRewardSelectionScreen screen)
    {
        List<(CanvasItem Node, Color Was)> painted = [];
        return judged =>
        {
            foreach (var (node, was) in painted)
            {
                if (!GodotObject.IsInstanceValid(node)) continue;
                if (node is NCardHighlight glow) glow.AnimHideInstantly();
                // The game fades the buttons in; leave how see-through they are to it.
                node.Modulate = node is NCardHighlight ? was : new Color(was, node.Modulate.A);
            }
            painted.Clear();
            if (judged == null) return;

            Traverse fields = Traverse.Create(screen);
            foreach (NGridCardHolder holder in fields.Field("_cardRow").GetValue<Control>().GetChildren()
                         .OfType<NGridCardHolder>())
            {
                if (holder.CardNode is not { } card) continue;
                foreach (var (model, reasons) in judged.Cards)
                {
                    if (model != holder.CardModel || Outline(reasons.State) is not { } colour) continue;
                    painted.Add((card.CardHighlight, card.CardHighlight.Modulate));
                    card.CardHighlight.Modulate = colour;
                    card.CardHighlight.AnimShow();
                    break;
                }
            }

            if (!PickReasons.SkipIsGood(judged.Act, judged.Cards.Select(c => c.Reasons))) return;
            var options = fields.Field("_extraOptions").GetValue<IReadOnlyList<CardRewardAlternative>>();
            List<NCardRewardAlternativeButton> buttons = fields.Field("_rewardAlternativesContainer")
                .GetValue<Control>().GetChildren().OfType<NCardRewardAlternativeButton>().ToList();
            // The buttons are made in the options' order.
            for (int i = 0; options != null && i < options.Count && i < buttons.Count; i++)
            {
                if (options[i].OptionId != "Skip") continue;
                painted.Add((buttons[i], buttons[i].Modulate));
                buttons[i].Modulate = new Color(StsColors.green, buttons[i].Modulate.A);
            }
        };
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

    /// <summary>The bare bottle: picture, size and cursor, with no tip or click yet (also used on the map screen).</summary>
    internal static TextureRect NewBottle() => new()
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

    internal static TextureRect MakeIcon(List<CardModel> cards) => MakeIcon(() => cards);

    /// <param name="cards">Asked on each click, for a screen whose cards change while it is open (the shop).</param>
    /// <param name="paint">Draws what was found on the screen; null takes it away again. Left out, only the tip speaks.</param>
    internal static TextureRect MakeIcon(Func<List<CardModel>> cards, Action<Judged?>? paint = null)
    {
        TextureRect icon = NewBottle();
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
                Judged? judged = words == null ? Judge(cards()) : null;
                words = words == null ? judged?.Words ?? PickReasons.Nothing : null;
                Show();
                paint?.Invoke(judged);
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
