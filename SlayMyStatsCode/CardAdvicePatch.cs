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
/// Card suggestions on the card reward screen, offered to the hot sauce bottle in the top bar
/// (<see cref="AdviceBottle"/>). Clicking the bottle fills its tip with a line for each offered card there is something to say about (see <see cref="PickReasons"/>),
/// outlines those cards with the game's own card highlight (green: fills a need or synergizes with the deck;
/// yellow: nothing in the deck uses it yet; red: too late for it) and turns the Skip button green when skipping is
/// the suggestion. A second click takes it all away. Nothing is said or drawn until the player asks, and a reroll
/// starts over.
/// </summary>
[HarmonyPatch(typeof(NCardRewardSelectionScreen), nameof(NCardRewardSelectionScreen.RefreshOptions))]
public static class CardAdvicePatch
{
    /// <summary>The cards that solve a deck gap, read from the .dll at launch; null leaves those reasons out.</summary>
    public static SolveLists? Solves { get; set; }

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
                AdviceBottle.Withdraw(__instance);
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
        List<SynergyItem> owned = me.Deck.Cards.Select(c => LiveRun.Item(c)).OfType<SynergyItem>().ToList();
        List<SynergyItem> held = [.. owned, .. me.Relics.Select(r => LiveRun.Item(r)).OfType<SynergyItem>()];
        int floor = state.TotalFloor;
        int act = state.CurrentActIndex + 1;
        JsonObject? table = LiveRun.Pack?.Synergy;
        int attacks = me.Deck.Cards.Count(c => c.Type == CardType.Attack);
        int costlyAttacks = me.Deck.Cards.Count(c => c.Type == CardType.Attack && !c.EnergyCost.CostsX &&
                                                     c.EnergyCost.Canonical >= SolveLists.CostlyAttack);
        int ascension = state.AscensionLevel;
        string? ring = me.Relics.FirstOrDefault(r => r.Id.ToString() == PickReasons.RainbowRing)?.Title.GetFormattedText();
        string? planner = me.Deck.Cards.FirstOrDefault(c => c.Id.ToString() == PickReasons.MasterPlanner)?.Title;
        // Only cards that gain Block: Frost on the block list didn't count as defense (owner, 2026-12-01: "Not enough
        // frost or anything to scale it"; the run data showed no gain from counting Frost either). One that Exhausts
        // doesn't count either, as for enough Block (Boot Sequence held, Hologram+ unmarked on floor 19).
        int addedBlock = me.Deck.Cards.Count(c => c.Rarity != CardRarity.Basic &&
            SolveLists.CountsAsBlock(c.GainsBlock, c.Keywords.Contains(CardKeyword.Exhaust)));
        int blockCards = me.Deck.Cards.Count(c =>
            SolveLists.CountsAsBlock(c.GainsBlock, c.Keywords.Contains(CardKeyword.Exhaust)));
        int curses = me.Deck.Cards.Count(c =>
            PickReasons.ThinCurse(c.Type == CardType.Curse, c.Keywords.Contains(CardKeyword.Ethereal)));
        int strikes = me.Deck.Cards.Count(c => c.Type != CardType.Curse && PickReasons.ThinTarget(c.Id.ToString(), false));
        int thinLevel = PickReasons.ThinLevel(strikes, curses);
        int costly = me.Deck.Cards.Count(c => !c.EnergyCost.CostsX && c.EnergyCost.Canonical >= PickReasons.FreePlayCost);
        // Game facts read from the card's own vars and target: Doom or Poison put on enemies count as early damage, a
        // Summon var marks a Summon card, and Weak on all enemies is never a soft need.
        static bool DoomOrPoison(CardModel c) =>
            SolveLists.AppliesDoomOrPoison(c.DynamicVars.ContainsKey("DoomPower") || c.DynamicVars.ContainsKey("PoisonPower"),
                c.TargetType != TargetType.Self);
        int addedAttacks = me.Deck.Cards.Count(c => SolveLists.CountsAsEarlyDamage(c.Rarity == CardRarity.Basic,
            c.Type == CardType.Attack, DoomOrPoison(c)));
        // Doom is read from the same vars: a Doom var that targets enemies, or Countdown's own power var (it puts Doom on
        // a random enemy each turn but is itself a Self-target Power).
        static bool AppliesDoom(CardModel c) =>
            SolveLists.AppliesDoom(c.DynamicVars.ContainsKey("DoomPower"), c.TargetType != TargetType.Self,
                c.DynamicVars.ContainsKey("CountdownPower"));
        int doomCards = me.Deck.Cards.Count(c => c.Rarity != CardRarity.Basic && AppliesDoom(c));
        // Curse cards in the deck (game card type; Status cards never sit in the deck).
        int curseCards = me.Deck.Cards.Count(c => c.Type == CardType.Curse);
        int summonCards = me.Deck.Cards.Count(c => c.Rarity != CardRarity.Basic && c.DynamicVars.ContainsKey("Summon"));
        // Energy per turn: the character's max energy, +1 per held relic on the energy list (the game gives each an
        // EnergyVar of 1), and the Energy var of every deck card, now or next turn (Delay), averaged over a 5-card hand.
        double energyPerTurn = PickReasons.EnergyPerTurn(me.Character.MaxEnergy,
            me.Relics.Count(r => Solves?.OnRelicList("energy", r.Id.ToString()) ?? false),
            me.Deck.Cards.Select(c => c.DynamicVars.TryGetValue("Energy", out var e) ? e.IntValue : 0), me.Deck.Cards.Count());
        // Cards worth fetching: non-Basic payoffs without Exhaust (game keywords), each card once by name.
        List<string> worthFetching = table == null ? [] : me.Deck.Cards
            .Where(c => LiveRun.Item(c) is { } it && PickReasons.WorthFetching(c.Rarity == CardRarity.Basic,
                c.Keywords.Contains(CardKeyword.Exhaust), Synergy.IsPayoff(table, it, PickReasons.Boost, PickReasons.NotALink)))
            .GroupBy(c => c.Id.ToString()).Select(g => g.First().Title).ToList();
        // A Doom deck: enough Doom cards and a card that needs Doom (a payoff for it).
        bool doomDeck = table != null && PickReasons.DoomDeck(doomCards, Synergy.AnyNeeds(table, owned, PickReasons.DoomTag));
        (double Took, double Winners)? actDamage = LiveRun.ActDamage();
        RecentFights? recent = LiveRun.RecentDamage(SolveLists.HurtFights);
        // A relic that makes one orb as the fight starts is not a source of that orb.
        List<SynergyItem> sources = held.Where(h => !PickReasons.StartOnly.Contains(h.Id)).ToList();
        return new Judged(act, cards.Select(card =>
        {
            string id = card.Id.ToString();
            IReadOnlyList<string> needs = Solves?.Solved(character, id, act, deck, relics,
                table != null && Synergy.StarShort(table, held), addedAttacks) ?? [];
            if (SolveLists.NeedsPlainBlock(card.GainsBlock, addedBlock)) needs = [.. needs, SolveLists.PlainBlock];
            else if (SolveLists.NeedsMoreBlock(card.GainsBlock, blockCards)) needs = [.. needs, SolveLists.FewBlock];
            else if (card.GainsBlock && SolveLists.WeakBlock(recent)) needs = [.. needs, SolveLists.HurtKey(recent!)];
            // Damage taken over fights that ran long asks for damage, not Block.
            if (SolveLists.WeakDamage(recent) && Solves?.OnList(SolveLists.DamageList, id) == true)
                needs = [.. needs, SolveLists.SlowKey(recent!)];
            Synergy? links = table != null ? LiveRun.Synergy(table, card, PickReasons.NotALink) : null;
            // A card that pays out on the kill also pairs with what grows its own hit.
            IReadOnlyList<string> with = PickReasons.With(links)
                .Concat(Solves?.KillHelpers(id, held, table) ?? []).Distinct().ToList();
            bool unfed = table != null && LiveRun.Unfed(table, card, PickReasons.Boost, PickReasons.NotALink)
                && Solves?.HitsAllAlone(id, card.Type == CardType.Attack) != true;
            with = PickReasons.RingFit(with, ring, card.Type == CardType.Power, card.EnergyCost.CostsX,
                card.EnergyCost.Canonical, unfed);
            with = PickReasons.PlannerFit(with, planner, card.Type == CardType.Skill, card.EnergyCost.CostsX,
                card.EnergyCost.Canonical);
            int fed = table != null ? LiveRun.Feeders(table, card, PickReasons.Boost, PickReasons.NotALink) : -1;
            return (card, PickReasons.Detailed(PickReasons.Judge(card.Title,
                with,
                needs,
                Solves?.Covered(id, deck, relics) ?? false,
                // Without the lists nothing can be called too late.
                Solves?.Listed(id) ?? true,
                card.EnergyCost.CostsX || card.EnergyCost.Canonical >= 2,
                // Without the synergy file every card counts as one that could link, and none as speculative.
                table == null || (LiveRun.Item(card) is { } item && Synergy.CanLink(table, item, PickReasons.NotALink)),
                table == null ? 1 : act,
                unfed,
                needs.Count > 0 && needs.All(gap => SolveLists.Soft(gap, act, ascension,
                    SolveLists.AppliesWeakToAll(card.TargetType == TargetType.AllEnemies, card.DynamicVars.ContainsKey("WeakPower")))),
                (table != null && PickReasons.Enough(deck.Contains(id), Synergy.Supply(table, links, owned))) ||
                (Solves?.PlentyMulti(id, deck, card.Rarity == CardRarity.Common) ?? false) ||
                (Solves?.AttackSurplus(id, card.Type == CardType.Attack, deck, act) ?? false),
                fed,
                Solves?.NoTarget(id, costlyAttacks) ?? false,
                Solves?.CheapWithAttacks(id, act, attacks, deck.Count) ?? false,
                card.Type == CardType.Power && deck.Contains(id),
                Solves?.XStarved(card.EnergyCost.CostsX, deck, relics, id) ?? false,
                deck.Count(c => c == id) >= PickReasons.CopiesPlenty,
                table != null && LiveRun.Item(card) is { } maker &&
                Synergy.NoPayoff(table, maker, held, PickReasons.Shiv),
                PickReasons.LateCommon(card.Rarity == CardRarity.Common, floor),
                PickReasons.FreePower(card.Type == CardType.Power, card.Keywords.Contains(CardKeyword.Sly), fed),
                table != null && LiveRun.Item(card) is { } spender && (Synergy.StarStarved(table, spender, held,
                    card.BaseStarCost, SolveLists.StarsPerMaker) ||
                    Synergy.FocusEarly(table, spender, held, SolveLists.FocusCommitted) ||
                    (PickReasons.FocusLosers.Contains(id) &&
                     Synergy.OrbBuild(table, spender, held, SolveLists.FocusCommitted))),
                table != null && LiveRun.Item(card) is { } forger &&
                Synergy.ForgeEarly(table, forger, held, SolveLists.ForgeCommitted),
                id == PickReasons.VoidForm && costly > 0,
                PickReasons.Situational.Contains(id),
                deck.Contains(id),
                PickReasons.Gambles.Contains(id),
                thinLevel > 0 && PickReasons.Thinners.Contains(id), thinLevel > 1,
                PickReasons.AlwaysLine(id, costly, me.Deck.Cards.Any(c => c.EnergyCost.CostsX)),
                table != null && LiveRun.Item(card) is { } eater && PickReasons.Hungry.TryGetValue(id, out var hungry)
                    ? PickReasons.HungryWords(id, Synergy.MakerCount(table, eater, sources, hungry.Key)) : null,
                PickReasons.EnoughBlockWords(card.GainsBlock, needs, blockCards),
                PickReasons.DoomWords(AppliesDoom(card), doomCards) ??
                PickReasons.CurseWords(Solves?.OnList(SolveLists.Cleanse, id) ?? false, curseCards) ??
                PickReasons.FetchWords(Solves?.OnList(SolveLists.Fetch, id) ?? false, worthFetching) ??
                SolveLists.OverWinnersWords(Solves?.OnList("block", id) ?? false, actDamage?.Took, actDamage?.Winners ?? 0) ??
                (table != null && LiveRun.Item(card) is { } payer
                    ? PickReasons.KindWords(id, Synergy.OrbKinds(table, payer, sources, PickReasons.OrbKinds)) ??
                      PickReasons.SlotWords(id, Synergy.OrbCards(table, payer, held), deck.Count(c => c == id)) : null),
                PickReasons.OrbSlots.Contains(id) ||
                (table != null && LiveRun.Item(card) is { } doomer && PickReasons.DoomAgain(
                    PickReasons.DoomWords(AppliesDoom(card), doomCards),
                    Synergy.MakesBesides(table, doomer, k => PickReasons.DoomKey(k) || PickReasons.Boost(k) || PickReasons.NotALink.Contains(k)))),
                table != null && LiveRun.Item(card) is { } slots
                    ? PickReasons.SlotPlentyWords(id, Synergy.OrbCards(table, slots, held), deck.Count(c => c == id)) : null,
                PickReasons.UproarWords(id, act, costlyAttacks, deck.Count(c => c == PickReasons.Claw), deck.Count(c => c == PickReasons.Uproar)) ?? Solves?.DrawWords(id, deck, relics),
                PickReasons.FewSummons(id, summonCards),
                PickReasons.EnergyWords(id, Solves?.OnList("energy", id) ?? false, costly),
                Solves?.IsStrong(id) ?? false,
                table != null ? LiveRun.Users(table, card, PickReasons.Boost, PickReasons.NotALink) : -1,
                PickReasons.SummonEnergyWords(card.DynamicVars.ContainsKey("Summon"), energyPerTurn),
                table != null ? LiveRun.FeederCards(table, card, PickReasons.Boost, PickReasons.NotALink) : -1,
                me.Deck.Cards.Count(),
                doomDeck && table != null && LiveRun.Item(card) is { } scaler &&
                !Synergy.Touches(table, scaler, PickReasons.DoomKey) &&
                (Synergy.Touches(table, scaler, PickReasons.DamageScaling) ||
                 Synergy.Stacks(table, scaler, PickReasons.SelfStacking)),
                card.Type == CardType.Power && deck.Contains(id) && Solves?.OnList(SolveLists.SingleStack, id) == false,
                deck.Count(c => c == id)), strikes, curses, costly, me.Deck.Cards.Count()));
        }).ToList());
    }

    private static Color? Outline(PickState state) => state switch
    {
        PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong => new Color(StsColors.green, NCardHighlight.gold.A),
        PickState.Speculative or PickState.Unfed or PickState.SoftNeed or PickState.FewSummons or PickState.SummonEnergy or PickState.BarelyFed or PickState.FewFeeders or PickState.OtherScaling or PickState.StacksPower or
            PickState.NoTarget or PickState.BarelyUsed or PickState.AttackCheap or PickState.FreePlays or PickState.Situational or PickState.SecondCopy or PickState.Gamble or PickState.Thin or PickState.AlwaysGood => NCardHighlight.gold,
        PickState.TooLate => NCardHighlight.red,
        _ => null,
    };

    /// <summary>The outline's colour by name, as the help log keeps it; null where no outline is drawn.</summary>
    private static string? Mark(PickState state) => state switch
    {
        PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong => "green",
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
            bool skip = PickReasons.SkipIsGood(judged.Act, judged.Cards.Select(c => c.Reasons));
            if (HelpLog.Card(kind, state.TotalFloor, options, skip, deck)) RunCheckpoint.Save();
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
        return Painter(
            () => fields.Field("_cardRow").GetValue<Control>().GetChildren().OfType<NGridCardHolder>()
                .Select(holder => holder.CardNode).OfType<NCard>(),
            (judged, painted) =>
            {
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
            });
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

    /// <summary>Offers card suggestions for a screen to the top bar's bottle (<see cref="AdviceBottle"/>).</summary>
    /// <param name="screen">The screen; it is live while visible and the player's switch is on.</param>
    /// <param name="kind">What the screen is for the help log: "card" (a reward), "shop" or "grid".</param>
    /// <param name="live">Anything more the screen needs to be live.</param>
    /// <param name="cards">Asked on each click, for a screen whose cards change while it is open (the shop).</param>
    /// <param name="paint">Draws what was found on the screen; null takes it away again. Left out, only the tip speaks.</param>
    internal static void Offer(Control screen, string kind, Func<bool>? live, Func<List<CardModel>> cards,
        Action<Judged?>? paint = null)
    {
        string? words = null;
        AdviceBottle.Offer(screen, PickReasons.TipTitle,
            () => !SwitchedOff && screen.IsVisibleInTree() && (live?.Invoke() ?? true),
            () =>
            {
                // A second click puts the words away again.
                Judged? judged = words == null ? Judge(cards()) : null;
                words = words == null ? judged?.Words ?? PickReasons.Nothing : null;
                paint?.Invoke(judged);
                if (judged != null) NoteAsk(kind, judged);
                return words;
            },
            () =>
            {
                words = null;
                paint?.Invoke(null);
            });
    }
}
