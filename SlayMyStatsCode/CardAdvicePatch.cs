using System.Text.Json.Nodes;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models.Relics;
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
using SlayMyStats.SlayMyStatsCode.BotNet;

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
            // starts over. A screen the bot covers waits for its answer (at most 1.5 s) before anything is offered: ours is never offered first and swapped.
            AdviceButton.Withdraw(__instance);
            if (BotPicks.For(__instance) is not { } slot)
            {
                Present(__instance, null, offer: true);
                return;
            }
            slot.WhenResolved(s =>
            {
                try
                {
                    // Chosen before the answer: the entry is made with ours, nothing is offered.
                    if (s.State == BotPickState.Closed) Present(__instance, s, offer: false);
                    else if (BotPicks.IsLive(s)) Present(__instance, s, offer: true);
                }
                catch (Exception e)
                {
                    MainFile.Logger.Error($"Advice: couldn't offer the card suggestions: {e}");
                }
            });
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't offer the card suggestions: {e}");
        }
    }

    /// <summary>Makes the screen's help entry and, when <paramref name="offer"/>, offers its suggestions to the question mark; <paramref name="slot"/> is the bot's
    /// wait for this screen (null when the bot does not cover it).</summary>
    private static void Present(NCardRewardSelectionScreen screen, BotPickSlot? slot, bool offer)
    {
        if (Offered(screen) is not { } cards)
        {
            AdviceButton.Withdraw(screen);
            // No suggestions to make, but the screen is still logged.
            NoteOpen("card", () => RawOptions(screen), true, true,
                noData: Solves == null && LiveRun.Pack?.Synergy == null ? "no-data" : "no-run", slot: slot);
            return;
        }
        if (!offer)
        {
            NoteOpen("card", () => cards, true, true, slot: slot);
            return;
        }
        Offer(screen, "card", null, () => cards, pickOne: true, RewardPainter(screen), slot: slot);
    }

    /// <summary>The cards on offer; null when there should be no suggestions.</summary>
    private static List<CardModel>? Offered(NCardRewardSelectionScreen screen)
    {
        if (Solves == null && LiveRun.Pack?.Synergy == null) return null;
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) == null) return null;
        List<CardModel> options = RawOptions(screen);
        return options.Count == 0 ? null : options;
    }

    /// <summary>The cards on offer, whatever the state of the run; empty when the screen has none.</summary>
    private static List<CardModel> RawOptions(NCardRewardSelectionScreen screen) =>
        Traverse.Create(screen).Field("_options").GetValue<IReadOnlyList<CardCreationResult>>()?.Select(o => o.Card).ToList() ?? [];

    /// <summary>What the suggestions say about some offered cards, in the order given, and the act (1 to 3).</summary>
    /// <param name="Links">The deck cards the suggested card links to, titled, with the keys they share
    /// (<see cref="PickModel.Links"/>); empty for Skip or when there is no suggestion.</param>
    /// <param name="PickOne">A pick-one choice: a card reward screen, or a grid that takes one card (a pick of one). With no suggestion it gets no white
    /// outlines from the rules; the red outline is governed by
    /// <see cref="PickMarks.RedOnNoBarRewards"/>. A shop or a grid that takes 2 or more has no white outline either; only red stays.</param>
    internal sealed record Judged(int Act, IReadOnlyList<(CardModel Card, CardReasons Reasons)> Cards, bool Skip,
        Suggestion? Suggestion, IReadOnlyList<(string Title, IReadOnlyList<string> Keys)>? Links,
        IReadOnlySet<int>? Barred, bool Sacrifice, IReadOnlyList<string>? ActLines, bool PickOne, GridCall? Grid = null, bool Shop = false,
        BotCardPick? Bot = null, int? OursPick = null)
    {
        /// <summary>The index of the option the screen shows as the pick (-1 Skip), whoever made it; null when there is none.</summary>
        public int? ShownPick => Bot != null ? Bot.Card : Suggestion?.Card;

        /// <summary>The tip's words: the bot's pick alone when it is the shown call (<see cref="SuggestionWords.BotCard"/>: its name, no other option, no reason);
        /// else led by the suggestion when the pick model made one (<see cref="SuggestionWords"/>), else the rules' words for each card.</summary>
        public string Words => Bot != null
            ? SuggestionWords.BotBody(Bot.Item, Bot.Card, Cards.Select(c => c.Reasons).ToList(), Sacrifice ? SuggestionWords.Sacrifice : SuggestionWords.Skip) ?? PickReasons.Nothing
            : (ActLines is { Count: > 0 } act ? string.Join("\n", act) + "\n" : "") + (Suggestion is { } s
            ? SuggestionWords.Lines(s, SuggestionWords.NoBars, Cards.Select(c => c.Reasons).ToList(), Links ?? [], Barred, Sacrifice ? SuggestionWords.Sacrifice : SuggestionWords.Skip)
            : Grid is { } grid ? (Shop ? SuggestionWords.ShopLines(grid, SuggestionWords.NoBars, Cards.Select(c => c.Reasons).ToList())
                : SuggestionWords.GridLines(grid, SuggestionWords.NoBars, Cards.Select(c => c.Reasons).ToList()))
            : PickReasons.Words(Cards.Select(c => c.Reasons)));
    }

    /// <summary>The bot's pick as the card screen shows it: <paramref name="Card"/> is the index into the offered cards, -1 for Skip.</summary>
    /// <summary><paramref name="Removal"/>: in the shop, the pick is the card removal service (no card is marked; its cost is tinted and the game's own title for the service is the tip).
    /// <paramref name="Item"/>: in the shop, the pick is a relic, a potion or the removal service, by its title (no card is marked; the item's cost is tinted and its title is the tip).</summary>
    internal sealed record BotCardPick(int Card, BotPickAction Action, double Ms, string Net, bool Removal = false, string? Item = null);

    /// <summary>Reads the bot's shop pick against what the shop shows now: (index into the cards on sale or -1 for leaving, whether it is the card removal, or why this screen can't show it).
    /// Supplied by <see cref="ShopAdvicePatch"/>, which holds the inventory.</summary>
    internal delegate (int Card, bool Removal, string? Demote, string? Item) ShopResolver(BotPickAction pick, List<CardModel> cards);

    /// <summary>Reads the bot's pick on an "add cards" grid against the prompt it was asked about (<see cref="GridBotPick"/>): the index into the cards shown (-1 Skip), or why it can't be shown.
    /// Supplied by <see cref="CardGridAdvicePatch"/>, which holds the prompt's candidates.</summary>
    internal delegate (int? Card, string? Demote) GridResolver(BotPickAction pick, List<CardModel> cards);

    /// <summary>What the rules read off a card, from the game's own card (the probe's replay fills the same from data).</summary>
    private static CardFacts Facts(CardModel c) => new(LiveRun.Item(c)!, c.Title, c.Type.ToString(), c.Rarity.ToString(),
        c.EnergyCost.CostsX, c.EnergyCost.Canonical, c.BaseStarCost, c.GainsBlock, c.TargetType == TargetType.Self,
        c.TargetType == TargetType.AllEnemies, c.Keywords.Select(k => k.ToString()).ToHashSet(),
        c.DynamicVars.ToDictionary(v => v.Key, v => v.Value.IntValue), c.CurrentUpgradeLevel,
        c.EnergyCost.GetWithModifiers(CostModifiers.None), c.VisualCardPool.IsColorless, c.Tags.Contains(CardTag.Shoot));

    /// <summary>These cards against the deck and relics as they are now; null outside a run. The rules live in
    /// <see cref="CardJudge"/>, shared with the probe's replay. <paramref name="oneKind"/> keeps one kind of mark
    /// on the screen (<see cref="PickReasons.OneKind"/>). The rules' answer and the pick model's are put together by
    /// <see cref="PickMarks.Compose"/>, as in the probe's replay; the model only reads a card reward after a fight.
    /// <paramref name="pickOne"/> is whether the screen takes one card, which decides the rules' outlines (<see cref="PickMarks.OutlineName"/>).
    /// <paramref name="gridNeed"/> is how many cards a card grid takes (0 for any other screen): a grid also gets the model's
    /// per-card values (<see cref="PickMarks.GridValues"/>), for its tip and the help log. The shop (<paramref name="shopBudget"/> given) gets
    /// its bars from <see cref="PickMarks.ShopValues"/> on the cards the gold limit kept. Neither draws a white outline or a glow.</summary>
    private static Judged? Judge(List<CardModel> cards, bool oneKind, bool reward, bool pickOne, Func<RunFacts, IReadOnlyList<CardFacts>, List<CardReasons>, List<CardReasons>>? shopBudget, int gridNeed = 0,
        BotPickSlot? slot = null, ShopResolver? shopBot = null, GridResolver? gridBot = null)
    {
        if (Run() is not { } run) return null;
        List<CardFacts> facts = cards.Select(Facts).ToList();
        List<CardReasons> rules = CardJudge.Judge(run, facts);
        // The shop's gold limit on the marks (ShopBudget); a card reward is pick-one and has none.
        if (shopBudget != null) rules = shopBudget(run, facts, rules);
        IReadOnlyDictionary<int, string> barredWhy = CardJudge.BarredWhy(facts, run.Deck.Select(c => c.Id), run.Deck, rules, run);
        IReadOnlySet<int> barred = barredWhy.Keys.ToHashSet();
        bool combat = reward && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is CombatRoom;
        Marked marked = PickMarks.Compose(Picks?.Current, combat, run.Character, run.Ascension, run.Act, run.Floor,
            run.Deck.Select(c => (c.Id, c.Level)).ToList(), cards.Select(c => (c.Id.ToString(), c.CurrentUpgradeLevel)).ToList(),
            rules, oneKind, barred, CardJudge.SizeSkip(run), combat ? LiveRun.LateStage() : 0, barredWhy);
        if (reward && MimicOn) marked = MimicMarked(run, cards, marked, combat);
        List<(string Title, IReadOnlyList<string> Keys)> links = [];
        if (marked.Suggestion is { Card: >= 0 } pick && Picks?.Current is { } model)
        {
            string offeredId = cards[pick.Card].Id.ToString();
            Dictionary<string, string> titles = run.Deck.GroupBy(c => c.Item.Id).ToDictionary(g => g.Key, g => g.First().Name);
            links = model.Links(offeredId, run.Deck.Select(c => c.Item.Id))
                .Select(l => (titles.GetValueOrDefault(l.Id, l.Id), l.Keys)).ToList();
        }
        // With Pael's Wing the reward screen has a Sacrifice button, and giving the reward up there counts toward the
        // relic's payout where Skip gives nothing.
        bool sacrifice = reward && RunManager.Instance.DebugOnlyGetState() is { } state &&
            LocalContext.GetMe(state)?.Relics.Any(r => r is PaelsWing) == true;
        BotCardPick? bot = reward ? ResolveBot(slot, cards) : shopBudget != null ? ResolveShop(slot, cards, shopBot) : gridNeed > 0 ? ResolveGrid(slot, cards, gridBot) : null;
        // A screen that is not a sure call also gets the act's reading against winners (draft wording, ActReadingTip).
        List<string> actLines = [];
        if (reward)
        {
            (bool available, ActRead? read) = LiveRun.ActNow();
            // A bot pick stands as the pick: no act reading under it (the reading only goes under a call that is not sure).
            actLines = ActReadingTip.Lines(bot != null ? 3 : marked.Suggestion?.Bars ?? 0, available, read, StrengthMarkPatch.VerdictTipBars);
        }
        GridCall? grid = null;
        if (shopBudget != null)
        {
            // The cards the gold limit kept (marked.Cards is after it) are ranked among themselves; red ones and dropped ones get 0 bars.
            HashSet<int> never = Enumerable.Range(0, cards.Count).Where(i => PickReasons.NeverSuggested.Contains(cards[i].Id.ToString())
                || PickReasons.LateAllEnemy(marked.Cards[i])).ToHashSet();
            grid = PickMarks.ShopValues(Picks?.Current, run.Character, run.Ascension, run.Act, run.Floor,
                run.Deck.Select(c => (c.Id, c.Level)).ToList(), cards.Select(c => (c.Id.ToString(), c.CurrentUpgradeLevel)).ToList(),
                marked.Cards, barred, never);
        }
        else if (gridNeed > 0)
        {
            // Never-suggested and late all-enemy cards: the same test Shown uses for the red outline.
            HashSet<int> never = Enumerable.Range(0, cards.Count).Where(i => PickReasons.NeverSuggested.Contains(cards[i].Id.ToString())
                || PickReasons.LateAllEnemy(marked.Cards[i])).ToHashSet();
            grid = PickMarks.GridValues(Picks?.Current, run.Character, run.Ascension, run.Act, run.Floor,
                run.Deck.Select(c => (c.Id, c.Level)).ToList(), cards.Select(c => (c.Id.ToString(), c.CurrentUpgradeLevel)).ToList(),
                marked.Cards, barred, never, gridNeed);
        }
        // Our own best card in the shop: the best-valued of the cards the model rates 2 bars.
        int? oursPick = null;
        if (shopBudget != null && grid != null)
        {
            List<int> liked = Enumerable.Range(0, Math.Min(cards.Count, grid.Bars.Count)).Where(i => grid.Bars[i] >= 2).OrderByDescending(i => grid.Take[i]).ThenBy(i => i).ToList();
            if (liked.Count > 0) oursPick = liked[0];
        }
        return new Judged(run.Act, cards.Zip(marked.Cards).ToList(), marked.Skip, marked.Suggestion, links, barred, sacrifice, actLines, pickOne, grid, shopBudget != null, bot, oursPick);
    }

    /// <summary>The bot's pick on an "add cards" grid as an index into the cards shown (-1 Skip); null when the bot's is not the shown call. A pick that names no candidate of the prompt
    /// (or a button the grid has none for) puts ours back and counts why.</summary>
    private static BotCardPick? ResolveGrid(BotPickSlot? slot, List<CardModel> cards, GridResolver? resolve)
    {
        if (slot is not { State: BotPickState.Bot, Pick: { } p } || resolve == null) return null;
        (int? card, string? demote) = resolve(p, cards);
        if (card is not { } index)
        {
            BotPicks.Demote(slot, demote ?? "failed");
            return null;
        }
        return new BotCardPick(index, p, slot.Ms, slot.Net);
    }

    /// <summary>The bot's shop pick as the shop shows it (a card on sale, leaving, or the card removal); null when the bot's is not the shown call. A pick the shop can't mark
    /// (a relic, a potion, an entry no longer for sale) puts ours back and counts why.</summary>
    private static BotCardPick? ResolveShop(BotPickSlot? slot, List<CardModel> cards, ShopResolver? resolve)
    {
        if (slot is not { State: BotPickState.Bot, Pick: { } p } || resolve == null) return null;
        (int card, bool removal, string? demote, string? item) = resolve(p, cards);
        if (demote != null)
        {
            BotPicks.Demote(slot, demote);
            return null;
        }
        return new BotCardPick(card, p, slot.Ms, slot.Net, removal, item);
    }

    /// <summary>The bot's pick as an index into the offered cards (-1 Skip), by identity (card id and its slot on the screen, so two copies of a card are told apart); null when the
    /// bot's is not the shown call. A pick that names no option here, or a button the screen does not mark (Reroll), puts ours back and counts why.</summary>
    private static BotCardPick? ResolveBot(BotPickSlot? slot, List<CardModel> cards)
    {
        if (slot is not { State: BotPickState.Bot, Pick: { } p }) return null;
        if (p.Kind == "skip") return new BotCardPick(-1, p, slot.Ms, slot.Net);
        if (p.Kind == "card" && p.Slot >= 0 && p.Slot < cards.Count && cards[p.Slot].Id.Entry == p.Id) return new BotCardPick(p.Slot, p, slot.Ms, slot.Net);
        BotPicks.Demote(slot, p.Kind == "alt" ? "skipped_alt" : "failed");
        return null;
    }

    /// <summary>The local test option "mimic_picks" (<see cref="ModConfig.MimicPicks"/>), set at launch: a card reward's suggestion is the
    /// mimic's choice (<see cref="Mimic"/>) where it is sure enough, and none where it is not.</summary>
    internal static bool MimicOn { get; set; }

    private static string? _lastMimicLine;

    /// <summary>The composed answer with the mimic's say put over its suggestion; the answer unchanged when the mimic has no table for the
    /// character, can't load or fails. Read from the native answer each time, never from an earlier replacement. Each screen it reads is
    /// logged to <c>mimic_log.ndjson</c> in the mod's storage (local only; the upload never reads it).</summary>
    private static Marked MimicMarked(RunFacts run, List<CardModel> cards, Marked native, bool combat)
    {
        try
        {
            if (Mimic.Builtin is not { } table || !table.Has(run.Character) ||
                RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
                return native;
            Suggestion? was = native.Suggestion;
            MimicRow row = MimicRow.From(run.Act, run.Floor, me.Creature.CurrentHp, me.Creature.MaxHp, me.Gold,
                cards.Select(c => (c.Id.ToString(), c.CurrentUpgradeLevel)), run.Deck.Select(c => (c.Id, c.Level)),
                run.Relics.Select(r => r.Id), combat, LiveRun.Record() is { } record ? Ruler.RunFights(record).Count : 0,
                was is { Take.Count: > 0 } ? was.Take : null, combat && was != null ? was.Skip : null,
                native.Cards.Select(c => c.State.ToString()).ToList(),
                was == null ? null : new MimicSugg(was.Card, was.Bars));
            MimicCall? call = Mimic.Decide(table, true, run.Character, row);
            if (call == null) return native;
            try
            {
                string line = Mimic.LogLine(DateTime.UtcNow, AdviceIdentity.Build, table.Hash, run.Character, row, call);
                // The same screen judged again (it opens, then is asked about) is one line.
                if (line[(line.IndexOf("\"advice\"", StringComparison.Ordinal))..] != _lastMimicLine)
                {
                    _lastMimicLine = line[(line.IndexOf("\"advice\"", StringComparison.Ordinal))..];
                    ModFiles.AppendAllText(Path.Combine(ModFiles.UserRoot, "mimic_log.ndjson"), line + "\n");
                }
            }
            catch (Exception e)
            {
                MainFile.Logger.Error($"Mimic: couldn't log the screen: {e}");
            }
            return native with { Suggestion = Mimic.Replace(was, call) };
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Mimic: couldn't read the card reward, the native advice stands: {e}");
            return native;
        }
    }

    /// <summary>The run as the rules read it now; null outside a run.</summary>
    internal static RunFacts? Run()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return null;
        return new(me.Character.Id.Entry, me.Character.MaxEnergy, state.CurrentActIndex + 1, state.TotalFloor,
            state.AscensionLevel, me.Deck.Cards.Select(Facts).ToList(),
            me.Relics.Select(r => LiveRun.Item(r)).OfType<SynergyItem>().ToList(), LiveRun.Pack?.Synergy, Solves,
            LiveRun.ActDamage(), LiveRun.RecentDamage(SolveLists.HurtFights), LiveRun.EncounterFought(), PlayEnergy(me),
            PartySize: state.Players.Count);
    }

    /// <summary>The energy the player has each turn: the run's maximum with every relic that changes it (Ectoplasm, Bread...; their
    /// ModifyMaxEnergy). A relic that only acts in combat (Bread's turn-one rule) is read as it acts later turns.</summary>
    private static int PlayEnergy(MegaCrit.Sts2.Core.Entities.Players.Player me)
    {
        try
        {
            decimal energy = me.MaxEnergy;
            foreach (var relic in me.Relics) energy = relic.ModifyMaxEnergy(me, energy);
            return (int)energy;
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Advice: couldn't read the player's energy: {e}");
            return 0;
        }
    }

    /// <summary>Whether the deck's block is covered, the block half of <see cref="CardJudge.Solved"/>.</summary>
    internal static bool BlockCovered() => Run() is { } run && CardJudge.Solved(run).Block;

    /// <summary>How many of a card the local player's deck holds, as the help log asks it; null outside a run.</summary>
    internal static Func<string, int>? DeckCounts()
    {
        if (RunManager.Instance.DebugOnlyGetState() is not { } state || LocalContext.GetMe(state) is not { } me)
            return null;
        Dictionary<string, int> counts = me.Deck.Cards.GroupBy(c => c.Id.ToString()).ToDictionary(g => g.Key, g => g.Count());
        return id => counts.GetValueOrDefault(id);
    }

    /// <summary>Notes that the player turned the suggestions on for these cards (<see cref="HelpLog"/>): flips the
    /// entry made when the screen opened, or makes one if there is none. A failure here never stops the suggestions
    /// from showing.</summary>
    private static void NoteAsk(string kind, Judged judged)
    {
        try
        {
            Note(kind, judged.Cards.Select(c => c.Card).ToList(), judged, judged.PickOne, asked: true, error: null);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the card suggestions: {e}");
        }
    }

    private static void Note(string kind, List<CardModel> cards, Judged? judged, bool pickOne, bool asked, string? error)
    {
        ShownCall? shownCall = judged == null || kind is not ("card" or "shop" or "grid") || (kind == "grid" && judged.Bot == null) ? null
            : judged.Bot is { } b ? new ShownCall("bot", b.Card, new BotShown(b.Action.Kind, b.Action.Id, b.Action.Slot, b.Net, b.Ms), judged.OursPick)
            : judged.Suggestion is { } ours ? new ShownCall("ours", ours.Card)
            : kind == "shop" && judged.OursPick is { } shopOurs ? new ShownCall("ours", shopOurs, null, shopOurs) : null;
        if (DeckCounts() is not { } deck || RunManager.Instance.DebugOnlyGetState() is not { } state) return;
        RunCheckpoint.EnsureLoaded();
        List<HelpOption> options = cards
            .Select((c, i) => new HelpOption(c.Id.ToString(), c.CurrentUpgradeLevel, judged == null ? null : Shown(judged, i).Name))
            .ToList();
        if (HelpLog.Card(kind, state.TotalFloor, options, judged?.Skip ?? false, deck, asked, judged?.Suggestion, state.Players.Count,
                error, msg => MainFile.Logger.Error($"Help log: {msg}"), pickOne, judged?.Grid, shownCall))
            RunCheckpoint.Save();
    }

    /// <summary>Notes the call a screen of cards gets when it opens, whether or not the player clicks the question
    /// mark; nothing is drawn. The same judging as the click's, so the log matches what a click would show. When judging
    /// fails (or there is no data), the entry is still made, with the reason as its "error". Never throws.</summary>
    /// <param name="noData">A reason to log with no judging at all ("no-data"), or null to judge.</param>
    /// <param name="gridNeed">How many cards a card grid takes; 0 for any other screen.</param>
    internal static void NoteOpen(string kind, Func<List<CardModel>> cards, bool reward, bool pickOne,
        Func<RunFacts, IReadOnlyList<CardFacts>, List<CardReasons>, List<CardReasons>>? shopBudget = null, string? noData = null, int gridNeed = 0,
        BotPickSlot? slot = null, ShopResolver? shopBot = null, GridResolver? gridBot = null)
    {
        try
        {
            if (SwitchedOff)
            {
                if (slot != null) BotPicks.Settle(slot, false);
                return;
            }
            List<CardModel> offered = cards();
            if (offered.Count == 0)
            {
                if (slot != null) BotPicks.Settle(slot, false);
                return;
            }
            Judged? judged = null;
            string? error = noData;
            if (error == null)
            {
                try
                {
                    judged = Judge(offered, oneKind: kind != "shop", reward, pickOne, shopBudget, gridNeed, slot, shopBot, gridBot);
                    if (judged == null) error = "no-run";
                }
                catch (Exception e)
                {
                    error = e.GetType().Name;
                    MainFile.Logger.Error($"Help log couldn't judge the {kind} screen at open: {e}");
                }
            }
            // The covered screen's one outcome (bot shown / ours with its reason / none), or ours on a screen the bot does not cover.
            bool oursCall = judged?.Suggestion != null || judged?.OursPick != null;
            int? oursIdx = judged?.Suggestion?.Card ?? judged?.OursPick;
            string? oursId = oursIdx is { } oi ? (oi >= 0 && oi < offered.Count ? offered[oi].Id.ToString() : "SKIP") : null;
            if (slot != null) BotPicks.Settle(slot, oursCall, oursId);
            else BotPicks.Uncovered(oursCall, kind == "card" ? "card_reward" : kind, oursId);
            Note(kind, offered, judged, pickOne, asked: false, error);
        }
        catch (Exception e)
        {
            MainFile.Logger.Error($"Help log couldn't note the {kind} screen at open: {e}");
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
                if (SkipColour(judged) is not { } colour) return;
                var options = fields.Field("_extraOptions").GetValue<IReadOnlyList<CardRewardAlternative>>();
                List<NCardRewardAlternativeButton> buttons = fields.Field("_rewardAlternativesContainer")
                    .GetValue<Control>().GetChildren().OfType<NCardRewardAlternativeButton>().ToList();
                // The buttons are made in the options' order. Pael's Wing's Sacrifice stands in for Skip when it is there.
                string lit = options?.Any(o => o.OptionId == PaelsWing.sacrificeAlternativeKey) == true
                    ? PaelsWing.sacrificeAlternativeKey : "Skip";
                for (int i = 0; options != null && i < options.Count && i < buttons.Count; i++)
                {
                    if (options[i].OptionId != lit) continue;
                    painted.Add((buttons[i], buttons[i].Modulate));
                    buttons[i].Modulate = new Color(colour, buttons[i].Modulate.A);
                }
            });
    }

    /// <summary>The Skip button's colour: green only for a sure Skip (3 bars, which no rule gives today), none otherwise.
    /// A best-guess Skip and the rules' "Skip is good" are no longer lit.</summary>
    private static Color? SkipColour(Judged judged) =>
        judged.PickOne && judged.ShownPick == -1 ? StsColors.green : null;

    /// <summary>The outline one offered card gets, and its name for the help log. With a suggestion on the screen
    /// only the suggested
    /// card glows, green when the model is sure (3 bars). A best guess (2 bars) and a 1-bar guess
    /// glow nothing, card or Skip; the tip and its bars say how sure. The rules' red "too late"
    /// stays on other cards and their other outlines are put away, so one card stands out. When the bot's pick is the shown call, only that card glows (green) and the rules' red goes too. Without a suggestion
    /// no card glows: there is no white outline; the red outline stays (<see cref="PickMarks.RedOnNoBarRewards"/>).</summary>
    internal static (Color? Colour, string? Name) Shown(Judged judged, int index)
    {
        // The decision is PickMarks.OutlineName (tested in the probe); this only turns its name into a colour.
        string? name = PickMarks.OutlineName(PickReasons.NeverSuggested.Contains(judged.Cards[index].Card.Id.ToString()),
            PickReasons.LateAllEnemy(judged.Cards[index].Reasons), judged.Cards[index].Reasons.State, judged.Suggestion, index, judged.PickOne,
            PickMarks.RedOnNoBarRewards);
        // The shown pick glows green whoever made it (the bot's, or ours when the bot has none); the rules' red stays on other cards. A shop or grid
        // glows the cards the model's values rate best (2 bars).
        // The bot's pick is shown alone on every screen: it glows green, nothing else glows (not the rules' red either).
        if (judged.Bot != null) name = PickMarks.BotOutline(judged.Bot.Card, index);
        else if (name != "red" && judged.PickOne && judged.ShownPick == index) name = "green";
        else if (name != "red" && judged.Grid is { } grid && index < grid.Bars.Count && grid.Bars[index] >= 2) name = "green";
        return name switch
        {
            "red" => (NCardHighlight.red, name),
            "green" => (new Color(StsColors.green, NCardHighlight.gold.A), name),
            _ => (null, null),
        };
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
                for (int i = 0; i < judged.Cards.Count; i++)
                {
                    if (judged.Cards[i].Card != card.Model || Shown(judged, i).Colour is not { } colour) continue;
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
    /// <param name="shopBudget">The shop's gold limit on the marks (<see cref="ShopBudget"/>), applied to the rules' answer; null elsewhere.</param>
    /// <param name="pickOne">The screen takes one card: true for a card reward and for a grid with a maximum pick of 1.</param>
    /// <param name="gridNeed">How many cards a card grid takes (its maximum pick, at least 1); 0 for a reward or shop.</param>
    internal static void Offer(Control screen, string kind, Func<bool>? live, Func<List<CardModel>> cards, bool pickOne,
        Action<Judged?>? paint = null, Func<string?>? extra = null, Action<bool>? paintExtra = null,
        Func<RunFacts, IReadOnlyList<CardFacts>, List<CardReasons>, List<CardReasons>>? shopBudget = null, int gridNeed = 0, BotPickSlot? slot = null,
        ShopResolver? shopBot = null, Func<int>? realOptions = null, GridResolver? gridBot = null)
    {
        // The call is logged now, at screen open; a click only flips it to asked (HelpLog).
        NoteOpen(kind, cards, reward: kind == "card", pickOne, shopBudget, gridNeed: gridNeed, slot: slot, shopBot: shopBot, gridBot: gridBot);
        // One real option (a card reward with one card, a shop with one thing for sale): no box and no highlight, whoever's call it would be.
        if (PickMarks.SoleOption(realOptions?.Invoke() ?? (kind == "card" ? cards().Count : int.MaxValue))) return;
        string? words = null;
        Judged? lastJudged = null;
        AdviceButton.Offer(screen, PickReasons.TipTitle,
            () => !SwitchedOff && screen.IsVisibleInTree() && (live?.Invoke() ?? true),
            () =>
            {
                // A second click puts the words away again.
                bool putAway = words != null;
                List<CardModel> offered = putAway ? [] : cards();
                Judged? judged = putAway || offered.Count == 0 ? null : Judge(offered, oneKind: kind != "shop", reward: kind == "card", pickOne, shopBudget, gridNeed, slot, shopBot, gridBot);
                string? more = putAway ? null : extra?.Invoke();
                string? cardWords = judged?.Words;
                if (cardWords == PickReasons.Nothing && more != null) cardWords = null;
                words = putAway ? null : cardWords == null ? more ?? PickReasons.Nothing
                    : more == null ? cardWords : cardWords + "\n" + more;
                paint?.Invoke(judged);
                paintExtra?.Invoke(more != null);
                lastJudged = judged;
                return words;
            },
            () =>
            {
                words = null;
                paint?.Invoke(null);
                paintExtra?.Invoke(false);
            },
            asked: () =>
            {
                if (lastJudged != null) NoteAsk(kind, lastJudged);
            });
    }
}
