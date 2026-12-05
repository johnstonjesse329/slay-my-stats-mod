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
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// Card suggestions on the card reward screen, offered to the question mark in the top bar
/// (<see cref="AdviceButton"/>). Clicking the button fills its tip with a line for each offered card there is something to say about (see <see cref="PickReasons"/>),
/// outlines those cards with the game's own card highlight (green: fills a need or synergizes with the deck;
/// yellow: nothing in the deck uses it yet; red: too late for it) and turns the Skip button green when skipping is
/// the suggestion. A second click takes it all away. Nothing is said or drawn until the player asks, and a reroll
/// starts over.
/// </summary>
[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.RefreshOptions))]
public static class CardAdvicePatch
{
    /// <summary>The cards that solve a deck gap, from the advice file in use (<see cref="Advice.Solves"/>); null
    /// leaves those reasons out. Setting it overrides that (the probe does).</summary>
    public static SolveLists? Solves
    {
        get => _solves ?? Advice.Solves;
        set => _solves = value;
    }

    private static SolveLists? _solves;

    /// <summary>The downloaded pick model's store (<see cref="PickStore"/>), set at launch; null or empty leaves the
    /// rules alone.</summary>
    public static PickStore? Picks { get; set; }

    /// <summary>The player's switch for the whole thing (<see cref="DisplaySettings.CardSuggestions"/>): off, no
    /// card screen is live.</summary>
    internal static bool SwitchedOff => LiveRun.Settings is { CardSuggestions: false };

    [HarmonyPostfix]
    public static void Postfix(NCardRewardSelectionScreen __instance)
    {
        try
        {
            // A reroll comes through here again: the offer is replaced, which puts the old outlines away and
            // starts over.
            if (Offered(__instance) is not { } cards)
            {
                AdviceButton.Withdraw(__instance);
                return;
            }
            Offer(__instance, "card", null, () => cards, RewardPainter(__instance));
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions: {e}");
        }
    }

    /// <summary>The cards on offer; null when there should be no suggestions.</summary>
    private static List<CardModel>? Offered(NCardRewardSelectionScreen screen)
    {
        if (Solves == null && LiveRun.Pack?.Synergy == null) return null;
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) == null) return null;
        var options = Traverse.Create(screen).Field("_options").GetValue<IReadOnlyList<CardCreationResult>>();
        return options == null || options.Count == 0 ? null : options.Select(o => o.Card).ToList();
    }

    /// <summary>What the suggestions say about some offered cards, in the order given, and the act (1 to 3).</summary>
    /// <param name="Links">The deck cards the suggested card links to, titled, with the keys they share
    /// (<see cref="PickModel.Links"/>); empty for Skip or when there is no suggestion.</param>
    internal sealed record Judged(int Act, IReadOnlyList<(CardModel Card, CardReasons Reasons)> Cards, bool Skip,
        Suggestion? Suggestion = null, IReadOnlyList<(string Title, IReadOnlyList<string> Keys)>? Links = null)
    {
        /// <summary>The tip's words: led by the suggestion when the pick model made one (<see cref="SuggestionWords"/>),
        /// else the rules' words for each card.</summary>
        public string Words => Suggestion is { } s
            ? SuggestionWords.Lines(s, StrengthMarkPatch.ConfidenceTipBars(s.Bars), Cards.Select(c => c.Reasons).ToList(), Links ?? [])
            : PickReasons.Words(Cards.Select(c => c.Reasons));
    }

    /// <summary>What the rules read off a card, from the game's own card (the probe's replay fills the same from data).</summary>
    private static CardFacts Facts(CardModel c) => new(LiveRun.Item(c)!, c.Title, c.Type.ToString(), c.Rarity.ToString(),
        c.EnergyCost.CostsX, c.EnergyCost.Canonical, c.BaseStarCost, c.GainsBlock, c.TargetType == TargetType.Self,
        c.TargetType == TargetType.AllEnemies, c.Keywords.Select(k => k.ToString()).ToHashSet(),
        c.DynamicVars.ToDictionary(v => v.Key, v => v.Value.IntValue), c.CurrentUpgradeLevel);

    /// <summary>These cards against the deck and relics as they are now; null outside a run. The rules live in
    /// <see cref="CardJudge"/>, shared with the probe's replay. <paramref name="oneKind"/> keeps one kind of mark
    /// on the screen (<see cref="PickReasons.OneKind"/>). The rules' answer and the pick model's are put together by
    /// <see cref="PickMarks.Compose"/>, as in the probe's replay; the model only reads a card reward after a fight.</summary>
    private static Judged? Judge(List<CardModel> cards, bool oneKind, bool reward)
    {
        if (Run() is not { } run) return null;
        List<CardReasons> rules = CardJudge.Judge(run, cards.Select(Facts).ToList());
        bool combat = reward && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is CombatRoom;
        Marked marked = PickMarks.Compose(Picks?.Current, combat, run.Character, run.Ascension, run.Act, run.Floor,
            run.Deck.Select(c => (c.Id, c.Level)).ToList(), cards.Select(c => (c.Id.ToString(), c.CurrentUpgradeLevel)).ToList(),
            rules, oneKind);
        List<(string Title, IReadOnlyList<string> Keys)> links = [];
        if (marked.Suggestion is { Card: >= 0 } pick && Picks?.Current is { } model)
        {
            string offeredId = cards[pick.Card].Id.ToString();
            Dictionary<string, string> titles = run.Deck.GroupBy(c => c.Item.Id).ToDictionary(g => g.Key, g => g.First().Name);
            links = model.Links(offeredId, run.Deck.Select(c => c.Item.Id))
                .Select(l => (titles.GetValueOrDefault(l.Id, l.Id), l.Keys)).ToList();
        }
        return new Judged(run.Act, cards.Zip(marked.Cards).ToList(), marked.Skip, marked.Suggestion, links);
    }

    /// <summary>The run as the rules read it now; null outside a run.</summary>
    private static RunFacts? Run()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return null;
        return new(me.Character.Id.Entry, me.Character.MaxEnergy, state.CurrentActIndex + 1, state.TotalFloor,
            state.AscensionLevel, me.Deck.Cards.Select(Facts).ToList(),
            me.Relics.Select(r => LiveRun.Item(r)).OfType<SynergyItem>().ToList(), LiveRun.Pack?.Synergy, Solves,
            LiveRun.ActDamage(), LiveRun.RecentDamage(SolveLists.HurtFights));
    }

    /// <summary>Whether the deck's block is covered, the block half of <see cref="CardJudge.Solved"/>.</summary>
    internal static bool BlockCovered() => Run() is { } run && CardJudge.Solved(run).Block;

    private static Color? Outline(PickState state) => state switch
    {
        PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data => new Color(StsColors.green, NCardHighlight.gold.A),
        PickState.Speculative or PickState.Unfed or PickState.SoftNeed or PickState.FewSummons or PickState.SummonEnergy or PickState.BarelyFed or PickState.FewFeeders or PickState.OtherScaling or PickState.StacksPower or
            PickState.NoTarget or PickState.BarelyUsed or PickState.AttackCheap or PickState.FreePlays or PickState.Situational or PickState.SecondCopy or PickState.Gamble or PickState.Thin or PickState.AlwaysGood => NCardHighlight.gold,
        PickState.TooLate => NCardHighlight.red,
        _ => null,
    };

    /// <summary>The outline's colour by name, as the help log keeps it; null where no outline is drawn.</summary>
    private static string? Mark(PickState state) => state switch
    {
        PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data => "green",
        PickState.Speculative or PickState.Unfed or PickState.SoftNeed or PickState.FewSummons or PickState.SummonEnergy or PickState.BarelyFed or PickState.FewFeeders or PickState.OtherScaling or PickState.StacksPower or
            PickState.NoTarget or PickState.BarelyUsed or PickState.AttackCheap or PickState.FreePlays or PickState.Situational or PickState.SecondCopy or PickState.Gamble or PickState.Thin or PickState.AlwaysGood => "yellow",
        PickState.TooLate => "red",
        _ => null,
    };

    /// <summary>How many of a card the local player's deck holds, as the help log asks it; null outside a run.</summary>
    internal static Func<string, int>? DeckCounts()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return null;
        Dictionary<string, int> counts = me.Deck.Cards.GroupBy(c => c.Id.ToString()).ToDictionary(g => g.Key, g => g.Count());
        return id => counts.GetValueOrDefault(id);
    }

    /// <summary>Notes that the player turned the suggestions on for these cards (<see cref="HelpLog"/>). A failure
    /// here never stops the suggestions from showing.</summary>
    private static void NoteAsk(string kind, Judged judged)
    {
        try
        {
            if (DeckCounts() is not { } deck || RunManager.Instance.DebugOnlyGetState() is not { } state) return;
            RunCheckpoint.EnsureLoaded();
            List<HelpOption> options = judged.Cards
                .Select(c => new HelpOption(c.Card.Id.ToString(), c.Card.CurrentUpgradeLevel, Mark(c.Reasons.State)))
                .ToList();
            if (HelpLog.Card(kind, state.TotalFloor, options, judged.Skip, deck, judged.Suggestion)) RunCheckpoint.Save();
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the card suggestions: {e}");
        }
    }

    /// <summary>Draws the outlines and the Skip colour for a reward screen; called with null it puts back what
    /// the game had.</summary>
    private static Action<Judged?> RewardPainter(NCardRewardSelectionScreen screen)
    {
        Traverse fields = Traverse.Create(screen);
        List<Control> bars = [];
        Action<Judged?> outlines = Painter(
            () => fields.Field("_cardRow").GetValue<Control>().GetChildren().OfType<NGridCardHolder>()
                .Select(holder => holder.CardNode).OfType<NCard>(),
            (judged, painted) =>
            {
                if (!judged.Skip) return;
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
            });
        return judged =>
        {
            foreach (Control old in bars)
                if (GodotObject.IsInstanceValid(old)) old.QueueFree();
            bars.Clear();
            outlines(judged);
            if (judged?.Suggestion is { } suggestion) DrawSuggestion(fields, judged, suggestion, bars);
        };
    }

    private const float SuggestBarHeight = 44, SuggestGap = 10;

    /// <summary>Puts the suggestion's confidence bars (the top bar's rating bars, <see cref="StrengthMarkPatch"/>)
    /// centred just above the suggested card's top edge, or centred above the Skip button when Skip is suggested, so
    /// they can't be taken for the Skip button's. Lit bars are red (1), yellow (2) or green (3) like the ratings
    /// (<see cref="StrengthMarkPatch.ConfidenceColor"/>), unlit faint. The bars are children of that card's body or that
    /// button, so they move and scale with it; the caller frees them on the next paint. A card's body has its origin
    /// at the card's centre (taken from where the bars landed in the game, not from the game's code), the button's at its
    /// top left.</summary>
    private static void DrawSuggestion(Traverse fields, Judged judged, Suggestion suggestion, List<Control> bars)
    {
        Control? parent = null;
        Vector2 at = default;
        if (suggestion.Card >= 0)
        {
            CardModel model = judged.Cards[suggestion.Card].Card;
            NCard? card = fields.Field("_cardRow").GetValue<Control>().GetChildren().OfType<NGridCardHolder>()
                .Select(h => h.CardNode).OfType<NCard>().FirstOrDefault(c => c.Model == model);
            if (card?.Body is not { } body) return;
            Vector2 size = body.Size.X > 0 ? body.Size : NCard.defaultSize;
            parent = body;
            at = new Vector2(0, -size.Y / 2 - SuggestGap);
        }
        else
        {
            var options = fields.Field("_extraOptions").GetValue<IReadOnlyList<CardRewardAlternative>>();
            List<NCardRewardAlternativeButton> buttons = fields.Field("_rewardAlternativesContainer")
                .GetValue<Control>().GetChildren().OfType<NCardRewardAlternativeButton>().ToList();
            for (int i = 0; options != null && i < options.Count && i < buttons.Count; i++)
            {
                if (options[i].OptionId != "Skip") continue;
                parent = buttons[i];
                at = new Vector2(buttons[i].Size.X / 2, -SuggestGap);
            }
        }
        if (parent == null) return;

        int lit = suggestion.Bars;
        float width = StrengthMarkPatch.RatingBarsWidth(3);
        Control mark = new() { Name = "SlayMyStatsSuggestion", MouseFilter = Control.MouseFilterEnum.Ignore, ZIndex = 5 };
        mark.Draw += () => StrengthMarkPatch.RatingBars(mark, at.X - width / 2, at.Y, SuggestBarHeight, 3, lit, StrengthMarkPatch.ConfidenceColor(lit));
        parent.AddChild(mark);
        bars.Add(mark);
        mark.QueueRedraw();
    }

    /// <summary>Draws the outlines on the cards a screen shows; called with null it puts back what the game had.</summary>
    /// <param name="shown">The card nodes on the screen now.</param>
    /// <param name="more">Anything else the screen colours; what it changes goes on the list to be put back.</param>
    internal static Action<Judged?> Painter(Func<IEnumerable<NCard>> shown,
        Action<Judged, List<(CanvasItem Node, Color Was)>>? more = null)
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

            foreach (NCard card in shown())
            {
                foreach (var (model, reasons) in judged.Cards)
                {
                    if (model != card.Model || Outline(reasons.State) is not { } colour) continue;
                    painted.Add((card.CardHighlight, card.CardHighlight.Modulate));
                    card.CardHighlight.Modulate = colour;
                    card.CardHighlight.AnimShow();
                    break;
                }
            }

            more?.Invoke(judged, painted);
        };
    }

    /// <summary>Offers card suggestions for a screen to the top bar's button (<see cref="AdviceButton"/>).</summary>
    /// <param name="screen">The screen; it is live while visible and the player's switch is on.</param>
    /// <param name="kind">What the screen is for the help log: "card" (a reward), "shop" or "grid".</param>
    /// <param name="live">Anything more the screen needs to be live.</param>
    /// <param name="cards">Asked on each click, for a screen whose cards change while it is open (the shop).</param>
    /// <param name="paint">Draws what was found on the screen; null takes it away again. Left out, only the tip speaks.</param>
    /// <param name="extra">Asked on each click for more words, put on their own line after the card words (the shop's
    /// card removal); null for none. When the cards have nothing to say, only these words show.</param>
    /// <param name="paintExtra">Draws the extra's mark: true after <paramref name="extra"/> gave words, false to take it away.</param>
    internal static void Offer(Control screen, string kind, Func<bool>? live, Func<List<CardModel>> cards,
        Action<Judged?>? paint = null, Func<string?>? extra = null, Action<bool>? paintExtra = null)
    {
        string? words = null;
        AdviceButton.Offer(screen, PickReasons.TipTitle,
            () => !SwitchedOff && screen.IsVisibleInTree() && (live?.Invoke() ?? true),
            () =>
            {
                // A second click puts the words away again.
                bool putAway = words != null;
                List<CardModel> offered = putAway ? [] : cards();
                Judged? judged = putAway || offered.Count == 0 ? null : Judge(offered, oneKind: kind != "shop", reward: kind == "card");
                string? more = putAway ? null : extra?.Invoke();
                string? cardWords = judged?.Words;
                if (cardWords == PickReasons.Nothing && more != null) cardWords = null;
                words = putAway ? null : cardWords == null ? more ?? PickReasons.Nothing
                    : more == null ? cardWords : cardWords + "\n" + more;
                paint?.Invoke(judged);
                paintExtra?.Invoke(more != null);
                if (judged != null) NoteAsk(kind, judged);
                return words;
            },
            () =>
            {
                words = null;
                paint?.Invoke(null);
                paintExtra?.Invoke(false);
            });
    }
}
