using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The suggestion on the out-of-combat card-selection screens the bot covers (a deck upgrade, removal, transform or enchant, a generic deck pick, choose-a-card),
/// offered to the top bar's button (<see cref="AdviceButton"/>) like every other screen. We have no rules of our own for these screens, so there is no fallback
/// to show: when the bot has no answer in time (or it names nothing here) the screen has no suggestion and the button stays away. The bot's pick is outlined with
/// the same green card glow the other screens use; the tip names the card. Only the first pick of a multi-pick is shown (one highlight; the bot is asked pick by pick).
/// The help entry ("card_select": the candidates, the call shown, and the cards taken when the prompt ends) is made when the screen opens, asked or not.
/// </summary>
public static class CardSelectAdvicePatch
{
    /// <summary>The screen opened inside a captured prompt: waits for the bot, then makes the help entry and offers the pick.</summary>
    internal static void Open(Control screen, CapturedSelect prompt)
    {
        if (BotPicks.For(screen) is not { } slot) return;
        // Deferred: a screen the bot will not answer resolves at once, before the game has put the screen up.
        slot.WhenResolved(s => Callable.From(() => Present(screen, prompt, s)).CallDeferred());
    }

    private static string IdOf(CardModel c) => c.Id.Category + "." + c.Id.Entry;

    private static void Present(Control screen, CapturedSelect prompt, BotPickSlot slot)
    {
        try
        {
            if (!GodotObject.IsInstanceValid(screen) || RunManager.Instance.DebugOnlyGetState() is not { } state || CardAdvicePatch.SwitchedOff)
            {
                BotPicks.Settle(slot, false);
                return;
            }
            BotNetLive.SelectInfo? info = BotNetLive.SelectInfoOf(screen);
            List<string> ids = info?.Options.Select(IdOf).ToList() ?? prompt.Prompt.RawOptions.Select(IdOf).Distinct().ToList();
            int pick = -2;   // -2: nothing to show (ours has none here); -1: the bot would take none; else the candidate class
            if (slot.State == BotPickState.Bot && slot.Pick is { } p)
            {
                if (p.Kind == "card_select" && info != null && p.Slot >= 0 && p.Slot < info.Options.Count && IdOf(info.Options[p.Slot]) == p.Id) pick = p.Slot;
                else if (p.Kind == "skip") pick = -1;
                else BotPicks.Demote(slot, p.Kind == "potion" ? "skipped_potion" : "failed");
            }
            bool bot = slot.State == BotPickState.Bot && pick > -2;
            // We have no call of our own on these screens: a screen the bot did not answer is counted with the reason (late, failed, skipped_...), never as "none".
            bool noChoice = PickMarks.SoleOption(info?.Options.Count ?? ids.Count); // no real choice: no suggestion line, no help entry
            BotPicks.Settle(slot, !bot && slot.State != BotPickState.Closed, record: !noChoice);
            ShownCall? call = bot ? new ShownCall("bot", pick, new BotShown(slot.Pick!.Kind, slot.Pick.Id, slot.Pick.Slot, slot.Net, slot.Ms)) : null;
            prompt.Ids = ids;
            prompt.Floor = state.TotalFloor;
            RunCheckpoint.EnsureLoaded();
            if (!noChoice && HelpLog.CardSelect(state.TotalFloor, prompt.Prompt.Kind.ToString(), prompt.Prompt.SourceModel is { } m ? m.Id.Entry : null, ids, call, asked: false))
                RunCheckpoint.Save();
            if (!bot || slot.State == BotPickState.Closed || noChoice) return;
            Offer(screen, slot, prompt, info, pick, ids);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Bot picks: couldn't show the card selection pick: {e}");
        }
    }

    private static void Offer(Control screen, BotPickSlot slot, CapturedSelect prompt, BotNetLive.SelectInfo? info, int pick, List<string> ids)
    {
        List<CardModel> marked = pick < 0 || info == null ? [] : info.Members?[pick].ToList() ?? [info.Options[pick]];
        string? words = null;
        List<(NCard Node, Color Was)> painted = [];

        void Off()
        {
            foreach ((NCard node, Color was) in painted)
            {
                if (!GodotObject.IsInstanceValid(node)) continue;
                node.CardHighlight.AnimHideInstantly();
                node.CardHighlight.Modulate = was;
            }
            painted.Clear();
        }

        void On()
        {
            foreach (CardModel card in marked)
            {
                if (CardNode(screen, card) is not { } node) continue;
                painted.Add((node, node.CardHighlight.Modulate));
                node.CardHighlight.Modulate = new Color(StsColors.green, NCardHighlight.gold.A);
                node.CardHighlight.AnimShow();
            }
        }

        AdviceButton.Offer(screen, PickReasons.TipTitle,
            () => !CardAdvicePatch.SwitchedOff && GodotObject.IsInstanceValid(screen) && screen.IsVisibleInTree() && BotPicks.IsLive(slot),
            () =>
            {
                // A second click puts it away again.
                if (words != null)
                {
                    words = null;
                    Off();
                    return null;
                }
                Off();
                On();
                words = marked.Count > 0 ? SuggestionWords.BotPick(marked[0].Title) : SuggestionWords.Skip;
                return words;
            },
            () =>
            {
                words = null;
                Off();
            },
            asked: () =>
            {
                try
                {
                    RunCheckpoint.EnsureLoaded();
                    if (HelpLog.CardSelect(prompt.Floor, prompt.Prompt.Kind.ToString(), null, ids, null, asked: true)) RunCheckpoint.Save();
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Help log couldn't note the card selection suggestion asked for: {e}");
                }
            });
    }

    /// <summary>The card's node on a selection screen (a grid of the deck's cards, or the row of cards of choose-a-card); null when it is not showing.</summary>
    private static NCard? CardNode(Control screen, CardModel card)
    {
        if (screen is NChooseACardSelectionScreen)
            return Traverse.Create(screen).Field("_cardRow").GetValue<Control>()?.GetChildren().OfType<NGridCardHolder>()
                .Select(h => h.CardNode).OfType<NCard>().FirstOrDefault(n => ReferenceEquals(n.Model, card));
        return Traverse.Create(screen).Field("_grid").GetValue<NCardGrid>()?.GetCardNode(card);
    }

    /// <summary>The prompt ended: the cards the player took (none for a skip or cancel) are "taken" in its help entry.</summary>
    internal static void Taken(CapturedSelect prompt, List<string> taken)
    {
        if (prompt.Ids == null) return;
        RunCheckpoint.EnsureLoaded();
        if (HelpLog.CardSelectTaken(prompt.Floor, prompt.Ids, taken)) RunCheckpoint.Save();
    }
}
