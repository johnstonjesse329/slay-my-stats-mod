using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Blitz;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Runs;
using SlayMyStats.SlayMyStatsCode.BotNet;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The bot's pick on Neow and Ancient relic screens (<see cref="AncientPick"/>), offered to the top bar's question mark
/// (<see cref="AdviceButton"/>) and shown only after a click. The tip is the pick's relic name alone; when the bot's pick is the shown call that option's button is
/// also tinted green (nothing else is drawn; our own table's pick has no tint). The offer is made when the
/// layout gets its option buttons (<c>NEventLayout.AddOptions</c>), only for an <see cref="AncientEventModel"/> in a solo run
/// without modifiers or Blitz where every option is a relic, and always (the top option, even on a near tie) unless the table lacks the encounter or a relic.
///
/// An offer is bound to the event instance and the exact options it was made for. It goes when the layout clears or
/// refills its options (every page change), when the event finishes, when a chosen option is seen (its relic is logged as taken by <see cref="ChosenPatch"/>), when the layout leaves
/// the tree, when a run starts or loads (<see cref="Clear"/>), and the button goes dark while the suggestions are switched off,
/// so an old relic can never show on the next screen or be logged as taken.
/// </summary>
[HarmonyPatch(typeof(NEventLayout), nameof(NEventLayout.AddOptions))]
public static class AncientAdvicePatch
{
    /// <summary>The offer the screen holds now, if any.</summary>
    private sealed class Bound(NEventLayout layout, EventModel ev, IReadOnlyList<EventOption> options, string encounter,
        int floor, IReadOnlyList<string> ids, AncientCall call, int botPick, ShownCall? shown)
    {
        /// <summary>The option index of the bot's pick when it is the shown call; -1 otherwise (ours, or none).</summary>
        public int BotPick { get; } = botPick;
        public ShownCall? Shown { get; } = shown;
        public NEventLayout Layout { get; } = layout;
        public EventModel Event { get; } = ev;
        public IReadOnlyList<EventOption> Options { get; } = options;
        public string Encounter { get; } = encounter;
        public int Floor { get; } = floor;
        public IReadOnlyList<string> Ids { get; } = ids;
        public AncientCall Call { get; } = call;
        /// <summary>The layout's buttons were seen to hold exactly <see cref="Options"/>. They only change through
        /// AddOptions and ClearOptions, which both drop this offer, so they are not listed again every frame.</summary>
        public bool ButtonsMatched { get; set; }
    }

    private static Bound? _current;

    /// <summary>Which screen a chosen option belongs to, for the help log's "taken" (see <see cref="AncientTracker"/>).</summary>
    private static readonly AncientTracker Tracker = new();

    /// <summary>The player's switch for suggestions, as the card screens read it.</summary>
    private static bool SwitchedOff => CardAdvicePatch.SwitchedOff;

    [HarmonyPostfix]
    public static void Postfix(NEventLayout __instance, IEnumerable<EventOption> options)
    {
        try
        {
            // A new set of options always ends the last offer on screen, whatever the new page is.
            Clear(__instance);
            Make(__instance, options.ToList());
        }
        catch (Exception e)
        {
            Clear(__instance);
            MainFile.Logger.Error($"Ancient relics: couldn't offer the pick on the relic screen: {e}");
        }
    }

    /// <summary>Takes the offer away when the layout empties its options (a page change or a rebuild).</summary>
    [HarmonyPatch(typeof(NEventLayout), nameof(NEventLayout.ClearOptions))]
    public static class ClearPatch
    {
        [HarmonyPrefix]
        public static void Prefix(NEventLayout __instance)
        {
            try
            {
                // The game empties the options on the click, before it runs the option: keep the offer for the choice.
                Tracker.OptionsCleared();
                Clear(__instance);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Ancient relics: couldn't put the pick away: {e}");
            }
        }
    }

    /// <summary>Forgets the current offer (a run started or was loaded). Nothing is logged for it.</summary>
    internal static void Clear()
    {
        _current = null;
        Tracker.Reset();
    }

    private static void Clear(NEventLayout layout)
    {
        _current = null;      // the tracker keeps the offer until its choice, a new offer or a run start
        AdviceButton.Withdraw(layout);
    }

    private static void Make(NEventLayout layout, List<EventOption> options)
    {
        if (Traverse.Create(layout).Field("_event").GetValue<EventModel>() is not AncientEventModel ev) return;
        // A screen the bot covers waits for its answer (at most 1.5 s) before anything is offered or noted; ours is never offered first and swapped.
        BotPickSlot? slot = BotPicks.For(ev);
        if (SwitchedOff)
        {
            if (slot != null) BotPicks.Settle(slot, false);
            return;
        }
        if (slot == null)
        {
            Finish(layout, ev, options, null, offer: true);
            return;
        }
        slot.WhenResolved(s =>
        {
            try
            {
                if (s.State == BotPickState.Closed) Finish(layout, ev, options, s, offer: false);
                else if (BotPicks.IsLive(s)) Finish(layout, ev, options, s, offer: true);
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Ancient relics: couldn't offer the pick on the relic screen: {e}");
            }
        });
    }

    private static void Finish(NEventLayout layout, AncientEventModel ev, List<EventOption> options, BotPickSlot? slot, bool offer)
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
        {
            if (slot != null) BotPicks.Settle(slot, false);
            return;
        }
        List<string?> relics = options.Select(o => o.Relic?.Id.Entry).ToList();
        bool modifiers = state.Modifiers.Count > 0 || state.RunModels.OfType<BlitzRunModel>().Any();
        (string action, string? skip) = AncientPick.Display(state.Players.Count, modifiers, relics, slot is { State: BotPickState.Bot });
        if (action == "skip")
        {
            // Nothing is shown for this screen: say so in the suggest log (a bot pick on it is withdrawn first so the line is not "bot").
            if (slot != null)
            {
                BotPicks.Demote(slot, skip!);
                BotPicks.Settle(slot, false, null, skip);
            }
            else BotPicks.Uncovered(false, "ancient", null, skip);
            return;
        }
        List<string> ids = relics.Select(r => r!).ToList();
        string encounter = ev.Id.Entry;
        // Our table is solo-only: in co-op ours is absent and the bot's pick, if it has one, still shows.
        AncientCall call = skip == "multiplayer" ? new AncientCall(-1, "multiplayer", 0, [])
            : AncientPick.Builtin is { } table ? table.Decide(encounter, me.Character.Id.Entry, ids) : new AncientCall(-1, "unknown", 0, []);
        // The bot's pick, by identity: the relic id and its slot among the options.
        int bot = -1;
        if (slot is { State: BotPickState.Bot, Pick: { } p })
        {
            if (p.Kind == "event_option" && p.Slot >= 0 && p.Slot < ids.Count && ids[p.Slot] == p.Id) bot = p.Slot;
            else BotPicks.Demote(slot, "failed");
        }
        string? oursId = call.Suggests && call.Pick >= 0 && call.Pick < ids.Count ? ids[call.Pick] : null;
        if (slot != null) BotPicks.Settle(slot, call.Suggests, oursId, skip);
        else BotPicks.Uncovered(call.Suggests, "ancient", oursId, skip);
        ShownCall? shown = bot >= 0 ? new ShownCall("bot", bot, new BotShown(slot!.Pick!.Kind, slot.Pick.Id, slot.Pick.Slot, slot.Net, slot.Ms))
            : call.Suggests ? new ShownCall("ours", call.Pick) : null;
        Bound bound = new(layout, ev, options, encounter, state.TotalFloor, ids, call, bot, shown);
        NoteOpen(bound);
        Tracker.Open(bound.Floor, bound.Encounter, bound.Ids, options.Cast<object>().ToList());
        if (!offer || PickMarks.SoleOption(options.Count)) return;
        // Neither has a pick: no button, but loudly in the game log (the help log entry was made above).
        if (shown == null)
        {
            string what = skip == "multiplayer" ? "the bot has no pick here and our table is solo-only" : call.UnknownEncounter ? $"encounter {encounter} is not in the table" : "relics not in the table";
            MainFile.Logger.Warn($"Ancient relics: no suggestion for {encounter} (floor {state.TotalFloor}): {what}; missing ids: {string.Join(", ", call.Missing ?? [])}");
            return;
        }
        _current = bound;

        string? words = null;
        List<(CanvasItem Node, Color Was)> painted = [];
        void Away()
        {
            foreach ((CanvasItem node, Color was) in painted)
                if (GodotObject.IsInstanceValid(node)) node.Modulate = was;
            painted.Clear();
        }
        AdviceButton.Offer(layout, AncientPick.TipTitle,
            () => Live(bound),
            () =>
            {
                // A second click puts the words away again.
                if (words != null)
                {
                    words = null;
                    Away();
                    return null;
                }
                if (!Live(bound)) return null;
                string name = options[shown.Pick].Relic!.Title.GetFormattedText();
                words = SuggestionWords.BotPick(name);
                // Only the bot's pick is tinted, as on the event screen.
                if (bound.BotPick >= 0)
                    foreach (var button in layout.OptionButtons)
                    {
                        if (!ReferenceEquals(button.Option, options[bound.BotPick])) continue;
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
            asked: () => NoteAsk(bound));
    }

    /// <summary>The offer still belongs to what is on screen: the same event instance, unfinished, the same option objects
    /// not yet chosen, in a layout that is showing, and the suggestions are on. Anything else drops it.</summary>
    private static bool Live(Bound bound)
    {
        if (_current != bound) return false;
        if (SwitchedOff)
        {
            _current = null;
            return false;
        }
        for (int i = 0; i < bound.Options.Count; i++)
        {
            if (!bound.Options[i].WasChosen) continue;
            _current = null;
            return false;
        }
        bool same = GodotObject.IsInstanceValid(bound.Layout) && bound.Layout.IsVisibleInTree() && !bound.Event.IsFinished &&
            (bound.ButtonsMatched || (bound.ButtonsMatched = bound.Layout.OptionButtons.Select(b => b.Option).SequenceEqual(bound.Options)));
        if (!same) _current = null;
        return same;
    }

    /// <summary>The game is running an option (<c>EventOption.Chosen</c>, after the screen's options were already emptied): when it is
    /// one of the options of the offer made for this screen, its relic goes in the help log as taken (the suggestion is never used
    /// for it) and the log is saved. Done once per offer.</summary>
    [HarmonyPatch(typeof(EventOption), nameof(EventOption.Chosen))]
    public static class ChosenPatch
    {
        [HarmonyPrefix]
        public static void Prefix(EventOption __instance)
        {
            try
            {
                if (__instance.IsLocked || __instance.WasChosen || __instance.Relic?.Id.Entry is not { } relic) return;
                RunCheckpoint.EnsureLoaded();
                if (Tracker.Chosen(__instance, relic)) RunCheckpoint.Save();
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Help log couldn't note the relic taken: {e}");
            }
        }
    }

    private static void NoteOpen(Bound bound) => Note(bound, asked: false);

    private static void NoteAsk(Bound bound) => Note(bound, asked: true);

    private static void Note(Bound bound, bool asked)
    {
        try
        {
            RunCheckpoint.EnsureLoaded();
            AncientCall call = bound.Call;
            if (HelpLog.Ancient(bound.Floor, bound.Encounter, bound.Ids, call.Suggests ? bound.Ids[call.Pick] : null,
                    call.Reason, call.Weight, asked, call.BelowCut, call.Missing, call.Weights, bound.Shown))
                RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the relic screen: {e}");
        }
    }
}
