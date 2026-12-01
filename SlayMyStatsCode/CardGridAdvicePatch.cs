using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the grid screens that add cards to the deck (an event's "choose 2 cards", a relic's card
/// choice): the same icon and tip as on the card reward screen (<see cref="CardAdvicePatch"/>), placed to the right
/// of the prompt at the bottom. Grids that pick from the deck or a pile get no icon.
/// </summary>
[HarmonyPatch(typeof(NSimpleCardSelectScreen), nameof(NSimpleCardSelectScreen._Ready))]
public static class CardGridAdvicePatch
{
    private const float Gap = 16;

    [HarmonyPostfix]
    public static void Postfix(NSimpleCardSelectScreen __instance)
    {
        try
        {
            if (CardAdvicePatch.SwitchedOff) return;
            if (CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null) return;
            Traverse screen = Traverse.Create(__instance);
            // Only a grid of new cards carries these; a grid of the deck's own cards doesn't.
            if (screen.Field("_cardResults").GetValue<List<CardCreationResult>>() is not { Count: > 0 } offered) return;
            Control prompt = screen.Field("_bottomTextContainer").GetValue<Control>();

            TextureRect icon = CardAdvicePatch.MakeIcon(offered.Select(o => o.Card).ToList());
            icon.Size = icon.CustomMinimumSize;
            __instance.AddChild(icon);

            // The prompt is as wide as its words, and is hidden while peeking.
            void Place()
            {
                icon.Visible = prompt.Visible;
                icon.Modulate = prompt.Modulate;
                icon.GlobalPosition = prompt.GlobalPosition +
                                      new Vector2(prompt.Size.X + Gap, (prompt.Size.Y - icon.Size.Y) / 2);
            }

            prompt.Resized += Place;
            prompt.VisibilityChanged += Place;
            Callable.From(Place).CallDeferred();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't add the card suggestions icon to the card grid: {e}");
        }
    }
}
