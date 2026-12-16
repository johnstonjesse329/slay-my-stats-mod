using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the grid screens that add cards to the deck (an event's "choose 2 cards", a relic's card
/// choice). A grid that takes one card (Brain Leech's Share Knowledge) is asked of the bot like a card selection (the host's SimpleGridRewards prompt,
/// <see cref="BotNetLive.OnGrid"/>) and shows the bot's pick alone; where the bot has none (a bigger pick, not covered, late, a pick naming no candidate) our rules show,
/// and the reason is counted per screen kind in the run's bot_health. Offered to the top bar's button (<see cref="AdviceButton"/>), live while the prompt at the bottom shows
/// (it is hidden while peeking). Grids that pick from the deck or a pile offer nothing.
/// The outlines use the card glow the game also uses to mark a picked card, so a picked card keeps the game's glow
/// and the outlines are drawn again on each pick.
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
            // The bot was asked when the screen was built (BotNetCardSelect.OnGridScreen). A grid it was not asked about still gets its coverage record, with the reason.
            BotPickSlot? slot = BotPicks.For(__instance);
            if (slot == null && BotPicks.Enabled && BotKinds.IsOn("grid"))
                slot = BotPicks.Skip(__instance, "grid", CombatManager.Instance.IsInProgress ? "skipped_in_combat" : "skipped_not_captured");
            if (slot == null)
            {
                Present(__instance, offered, null);
                return;
            }
            // A screen the bot covers waits for its answer (at most 1.5 s) before anything is offered: ours is never offered first and swapped.
            slot.WhenResolved(s =>
            {
                try
                {
                    if (!GodotObject.IsInstanceValid(__instance)) BotPicks.Settle(s, false);
                    else Present(__instance, offered, s);
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Advice: couldn't offer the card suggestions on the card grid: {e}");
                }
            });
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions on the card grid: {e}");
        }
    }

    /// <summary>The bot's pick read against the prompt it was asked about: the card it names must be one of that prompt's candidates (<see cref="GridBotPick"/>), and is found among the cards the screen shows by identity.</summary>
    private static CardAdvicePatch.GridResolver ResolveBot(NSimpleCardSelectScreen screen) => (pick, shown) =>
    {
        BotNetLive.SelectInfo? info = BotNetLive.SelectInfoOf(screen);
        if (info == null) return (null, "failed");
        (int? at, string? demote) = GridBotPick.Resolve(pick, info.Options.Select(c => c.Id.Category + "." + c.Id.Entry).ToList(), info.SkipLegal);
        if (at is not { } index) return (null, demote);
        if (index < 0) return (-1, null);
        int onScreen = shown.FindIndex(c => ReferenceEquals(c, info.Options[index]));
        return onScreen < 0 ? (null, GridBotPick.NotCandidate) : (onScreen, null);
    };

    private static void Present(NSimpleCardSelectScreen __instance, List<CardCreationResult> offered, BotPickSlot? slot)
    {
        Traverse screen = Traverse.Create(__instance);
        // Without data our rules have nothing to say, but the bot's pick stands on its own.
        if (CardAdvicePatch.Solves == null && LiveRun.Pack?.Synergy == null && slot is not { State: BotPickState.Bot })
        {
            CardAdvicePatch.NoteOpen("grid", () => offered.Select(o => o.Card).ToList(), false, false, noData: "no-data", slot: slot);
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
        CardAdvicePatch.Offer(__instance, "grid", () => prompt.Visible, () => cards, pickOne, Paint, gridNeed: Math.Max(1, maxSelect), slot: slot,
            gridBot: slot == null ? null : ResolveBot(__instance));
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
