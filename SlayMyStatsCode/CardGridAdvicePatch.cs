using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the grid screens that add cards to the deck (an event's "choose 2 cards", a relic's card
/// choice): offered to the top bar's button (<see cref="AdviceButton"/>), live while the prompt at the bottom shows
/// (it is hidden while peeking). Grids that pick from the deck or a pile offer nothing.
/// The outlines use the card glow the game also uses to mark a picked card, so a picked card keeps the game's glow
/// and the outlines are drawn again on each pick (owner, 2026-12-01: "On multi-pick events like this from the
/// mystery rooms I don't think we do highlighting right now").
/// The tip and the help log also carry the pick model's value per card (<see cref="PickMarks.GridValues"/>: 1 bar, 2 for a
/// top-need card the model likes, never 3); the outlines don't use it.
/// </summary>
[HarmonyPatch(typeof(NSimpleCardSelectScreen), nameof(NSimpleCardSelectScreen._Ready))]
public static class CardGridAdvicePatch
{
    /// <summary>Draws the outlines again for a grid after a pick; only while the suggestions are shown.</summary>
    private static readonly ConditionalWeakTable<NSimpleCardSelectScreen, Action> Redraw = new();

    /// <summary>The screen's selection rules (its private "_prefs"). Throws, and the caller logs it, when the game's field is
    /// renamed or retyped; it never reads as "pick 0".</summary>
    private static CardSelectorPrefs Prefs(NSimpleCardSelectScreen screen)
    {
        try { return AccessTools.FieldRefAccess<NSimpleCardSelectScreen, CardSelectorPrefs>("_prefs")(screen); }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: can't read the card grid's selection rules (_prefs); its outlines are off: {e}");
            throw;
        }
    }

    [HarmonyPostfix]
    public static void Postfix(NSimpleCardSelectScreen __instance)
    {
        try
        {
            Traverse screen = Traverse.Create(__instance);
            // Only a grid of new cards carries these; a grid of the deck's own cards doesn't.
            if (screen.Field("_cardResults").GetValue<List<CardCreationResult>>() is not { Count: > 0 } offered) return;
            if (CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null)
            {
                CardAdvicePatch.NoteOpen("grid", () => offered.Select(o => o.Card).ToList(), false, false, noData: "no-data");
                return;
            }
            Control prompt = screen.Field("_bottomTextContainer").GetValue<Control>();
            NCardGrid grid = screen.Field("_grid").GetValue<NCardGrid>();
            HashSet<CardModel> picked = screen.Field("_selectedCards").GetValue<HashSet<CardModel>>();

            List<CardModel> cards = offered.Select(o => o.Card).ToList();
            Action<CardAdvicePatch.Judged?> outline = CardAdvicePatch.Painter(() => grid.CurrentlyDisplayedCardHolders
                .Where(h => !picked.Contains(h.CardModel)).Select(h => grid.GetCardNode(h.CardModel)).OfType<NCard>());
            CardAdvicePatch.Judged? shown = null;
            void Paint(CardAdvicePatch.Judged? judged)
            {
                shown = judged;
                outline(judged);
                // Putting the outlines back hides the glow; a picked card gets the game's own glow again.
                foreach (CardModel card in picked)
                    if (grid.GetCardNode(card) is { } node) node.CardHighlight.AnimShow();
            }
            Redraw.AddOrUpdate(__instance, () => { if (shown != null) Paint(shown); });
            // A grid that takes one card (Brain Leech's Share Knowledge) is a pick-one like a card reward; a bigger pick keeps its outlines.
            // Read as the field itself, so a renamed field or property stops the build or throws here (logged below) and never reads as 0.
            int maxSelect = Prefs(__instance).MaxSelect;
            bool pickOne = maxSelect == 1;
            CardAdvicePatch.Offer(__instance, "grid", () => prompt.Visible, () => cards, pickOne, Paint, gridNeed: Math.Max(1, maxSelect));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions on the card grid: {e}");
        }
    }

    /// <summary>A pick or an unpick: the picked card shows the game's glow, the rest get their outlines again.</summary>
    [HarmonyPatch(typeof(NSimpleCardSelectScreen), "OnCardClicked")]
    public static class Picked
    {
        [HarmonyPostfix]
        public static void Postfix(NSimpleCardSelectScreen __instance)
        {
            try
            {
                if (Redraw.TryGetValue(__instance, out Action? redraw)) redraw();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Advice: couldn't redraw the card outlines on the card grid: {e}");
            }
        }
    }
}
