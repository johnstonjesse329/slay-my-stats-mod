using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the grid screens that add cards to the deck (an event's "choose 2 cards", a relic's card
/// choice): offered to the top bar's bottle (<see cref="AdviceBottle"/>), live while the prompt at the bottom shows
/// (it is hidden while peeking). Grids that pick from the deck or a pile offer nothing.
/// </summary>
[HarmonyPatch(typeof(NSimpleCardSelectScreen), nameof(NSimpleCardSelectScreen._Ready))]
public static class CardGridAdvicePatch
{
    [HarmonyPostfix]
    public static void Postfix(NSimpleCardSelectScreen __instance)
    {
        try
        {
            if (CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null) return;
            Traverse screen = Traverse.Create(__instance);
            // Only a grid of new cards carries these; a grid of the deck's own cards doesn't.
            if (screen.Field("_cardResults").GetValue<List<CardCreationResult>>() is not { Count: > 0 } offered) return;
            Control prompt = screen.Field("_bottomTextContainer").GetValue<Control>();

            List<CardModel> cards = offered.Select(o => o.Card).ToList();
            CardAdvicePatch.Offer(__instance, "grid", () => prompt.Visible, () => cards);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions on the card grid: {e}");
        }
    }
}
