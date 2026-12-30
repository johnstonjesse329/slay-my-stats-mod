using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The bot's pick on a regular event's option screen (not Neow or an Ancient: <see cref="AncientAdvicePatch"/> owns those), offered to the top bar's
/// question mark like every other suggestion: box title "Event suggestions", the option's name, and the option's button tinted green. Our own table has no call on events,
/// so without the bot's answer nothing shows. The screen is covered only while <c>"event"</c> is on in <see cref="BotKinds.Enabled"/> (it is off until its
/// byte check against the bot passes), so with the kind off this patch finds no slot and does nothing at all.
/// The help entry (kind "event") is made when the screen resolves and gets "taken" from the option the game runs.
/// </summary>
[HarmonyPatch(typeof(NEventLayout), nameof(NEventLayout.AddOptions))]
public static class EventAdvicePatch
{
    private const string EventTitle = "Event suggestions";


    private sealed record Open(EventModel Event, int Floor, string Id, IReadOnlyList<string> Ids, IReadOnlyList<EventOption> Options);

    private static Open? _open;

    [HarmonyPostfix]
    public static void Postfix(NEventLayout __instance, IEnumerable<EventOption> options)
    {
        try
        {
            if (Traverse.Create(__instance).Field("_event").GetValue<EventModel>() is not { } ev || ev is AncientEventModel) return;
            if (BotPicks.For(ev) is not { } slot) return;
            AdviceButton.Withdraw(__instance);
            List<EventOption> list = options.ToList();
            if (CardAdvicePatch.SwitchedOff)
            {
                BotPicks.Settle(slot, false);
                return;
            }
            slot.WhenResolved(s =>
            {
                try
                {
                    if (s.State == BotPickState.Closed) Finish(__instance, ev, list, s, offer: false);
                    else if (BotPicks.IsLive(s)) Finish(__instance, ev, list, s, offer: true);
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Events: couldn't offer the bot's pick: {e}");
                }
            });
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Events: couldn't offer the bot's pick: {e}");
        }
    }

    private static void Finish(NEventLayout layout, EventModel ev, List<EventOption> options, BotPickSlot slot, bool offer)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state)
        {
            BotPicks.Settle(slot, false);
            return;
        }
        List<string> ids = options.Select(o => o.Relic?.Id.Entry ?? o.TextKey).ToList();
        int bot = -1;
        if (slot is { State: BotPickState.Bot, Pick: { } p })
        {
            if (p.Kind == "event_option" && p.Slot >= 0 && p.Slot < ids.Count && ids[p.Slot] == p.Id) bot = p.Slot;
            else BotPicks.Demote(slot, "failed");
        }
        bool noChoice = PickMarks.SoleOption(options.Count); // no real choice: no suggestion line, no help entry
        BotPicks.Settle(slot, false, record: !noChoice);
        ShownCall? shown = bot >= 0 ? new ShownCall("bot", bot, new BotShown(slot.Pick!.Kind, slot.Pick.Id, slot.Pick.Slot, slot.Net, slot.Ms)) : null;
        RunCheckpoint.EnsureLoaded();
        if (!noChoice && HelpLog.Event(state.TotalFloor, ev.Id.Entry, ids, shown, asked: false)) RunCheckpoint.Save();
        _open = new Open(ev, state.TotalFloor, ev.Id.Entry, ids, options);
        if (!offer || bot < 0 || PickMarks.SoleOption(options.Count)) return;

        string? words = null;
        List<(CanvasItem Node, Color Was)> painted = [];
        void Away()
        {
            foreach ((CanvasItem node, Color was) in painted)
                if (GodotObject.IsInstanceValid(node)) node.Modulate = was;
            painted.Clear();
        }
        // Asked every frame by the button, so a plain loop: a LINQ check would allocate each time.
        bool NoneChosen()
        {
            for (int i = 0; i < options.Count; i++)
                if (options[i].WasChosen) return false;
            return true;
        }
        AdviceButton.Offer(layout, EventTitle,
            () => !CardAdvicePatch.SwitchedOff && GodotObject.IsInstanceValid(layout) && layout.IsVisibleInTree() && !ev.IsFinished && NoneChosen(),
            () =>
            {
                if (words != null)
                {
                    words = null;
                    Away();
                    return null;
                }
                EventOption option = options[bot];
                words = SuggestionWords.BotPick(option.Title.GetFormattedText());
                foreach (var button in layout.OptionButtons)
                {
                    if (!ReferenceEquals(button.Option, option)) continue;
                    painted.Add((button, button.Modulate));
                    button.Modulate = new Color(StsColors.green, button.Modulate.A);
                }
                return words;
            },
            () =>
            {
                words = null;
                Away();
            },
            asked: () =>
            {
                if (HelpLog.Event(state.TotalFloor, ev.Id.Entry, ids, shown, asked: true)) RunCheckpoint.Save();
            });
    }

    /// <summary>The game runs an event option: its text key or relic id goes in the help entry as "taken".</summary>
    [HarmonyPatch(typeof(EventOption), nameof(EventOption.Chosen))]
    public static class ChosenPatch
    {
        [HarmonyPrefix]
        public static void Prefix(EventOption __instance)
        {
            try
            {
                if (_open is not { } open || !open.Options.Any(o => ReferenceEquals(o, __instance))) return;
                RunCheckpoint.EnsureLoaded();
                if (HelpLog.EventTaken(open.Floor, open.Id, open.Ids, __instance.Relic?.Id.Entry ?? __instance.TextKey)) RunCheckpoint.Save();
                _open = null;
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Help log couldn't note the event option taken: {e}");
            }
        }
    }
}
