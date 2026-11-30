using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>The card suggestions data, loaded once from the mod's folder.</summary>
public static class AdviceStore
{
    public static AdviceData? Data { get; private set; }

    /// <summary>Reads advice.json.gz or advice.json beside the .dll. Missing or unusable leaves it off, with one log line.</summary>
    public static void Load(string modDir, Action<string> log)
    {
        try
        {
            foreach (string name in new[] { "advice.json.gz", "advice.json" })
            {
                string path = Path.Combine(modDir, name);
                if (!File.Exists(path)) continue;
                Data = AdviceData.Parse(File.ReadAllBytes(path));
                log(Data == null
                    ? $"Advice: {name} isn't usable; card suggestions are off."
                    : $"Advice: loaded {name} (tier {Data.Tier}, built {Data.Built}).");
                return;
            }
            log("Advice: no advice.json beside the mod; card suggestions are off.");
        }
        catch (Exception e)
        {
            Data = null;
            log($"Advice: couldn't read the advice file ({e.Message}); card suggestions are off.");
        }
    }
}

/// <summary>
/// Card suggestions on the card reward screen: a small hot sauce bottle icon beside the skip and reroll buttons. Clicking it
/// scores the offer against the deck; a card that is clearly worse gets a tip and a red outline. Nothing is marked
/// until the player asks, and a reroll starts over. Only for ascension 0-7 and acts 1-3, with the character in
/// the data.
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
    // Draft wording, for the owner to approve.
    internal const string TipTitle = "Card suggestions";
    internal static string Flagged(string card) => $"Clearly worse with this deck: {card}";
    internal const string NoneFlagged = "No clearly worse pick here.";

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
            if (Plan(__instance) is not { } plan) return;
            row.AddChild(MakeIcon(__instance, plan));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't add the card suggestions icon: {e}");
        }
    }

    /// <summary>What to score.</summary>
    private sealed record Offer(AdviceData Data, string Character, int Act, List<string> Deck,
        List<CardModel> Cards, bool CanSkip);

    /// <summary>Null when there should be no icon.</summary>
    private static Offer? Plan(NCardRewardSelectionScreen screen)
    {
        if (AdviceStore.Data is not { } data || RunManager.Instance.DebugOnlyGetState() is not { } state) return null;
        Player? me = LocalContext.GetMe(state);
        if (me == null || state.AscensionLevel > 7) return null;
        string character = me.Character.Id.ToString();
        if (data.Character(character) == null) return null;
        int act = state.CurrentActIndex + 1 + (state.CurrentRoom?.RoomType == RoomType.Boss ? 1 : 0);
        if (act < 1 || act > 3) return null;

        var options = Traverse.Create(screen).Field("_options").GetValue<IReadOnlyList<CardCreationResult>>();
        var extra = Traverse.Create(screen).Field("_extraOptions").GetValue<IReadOnlyList<CardRewardAlternative>>();
        if (options == null || options.Count == 0) return null;
        return new Offer(data, character, act, me.Deck.Cards.Select(c => c.Id.ToString()).ToList(),
            options.Select(o => o.Card).ToList(), extra?.Any(e => e.OptionId == "Skip") == true);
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

    private static Control MakeIcon(NCardRewardSelectionScreen screen, Offer offer)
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
        NGridCardHolder? marked = null;
        Color? before = null;
        string? words = null;
        bool on = false;

        void Show()
        {
            NHoverTipSet.Remove(icon);
            NHoverTipSet.CreateAndShow(icon, ModTip.Create(TipTitle, on ? words ?? "" : ""));
        }

        void Clear()
        {
            if (marked?.CardNode is { } node && GodotObject.IsInstanceValid(node) && before is { } color)
            {
                node.CardHighlight.Modulate = color;
                node.CardHighlight.AnimHideInstantly();
            }
            marked = null;
            before = null;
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
                on = !on;
                Clear();
                words = null;
                if (on)
                {
                    AdviceResult? result = PickAdvice.Score(offer.Data, offer.Character, offer.Act, offer.Deck,
                        offer.Cards.Select(c => c.Id.ToString()).ToList(), offer.CanSkip);
                    CardModel? flagged = result?.F4 == null
                        ? null
                        : offer.Cards.FirstOrDefault(c => c.Id.ToString() == result.F4);
                    words = flagged == null ? NoneFlagged : Flagged(flagged.Title);
                    if (flagged != null)
                    {
                        // Red goes on after the reward glow, which was set when the screen was built.
                        marked = screen.GetCardHolder(flagged) as NGridCardHolder;
                        if (marked?.CardNode is { } node)
                        {
                            before = node.CardHighlight.Modulate;
                            node.CardHighlight.AnimShow();
                            node.CardHighlight.Modulate = NCardHighlight.red;
                        }
                    }
                }
                Show();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't score the offer: {e}");
            }
        };
        icon.TreeExiting += () => NHoverTipSet.Remove(icon);
        return icon;
    }
}
