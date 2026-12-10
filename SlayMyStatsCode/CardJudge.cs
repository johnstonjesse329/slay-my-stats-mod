using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>What the card suggestions read off one card, as plain values. The game fills it from the CardModel
/// (CardAdvicePatch), the probe's replay from the card data and the game's source. No Godot or game code.</summary>
/// <param name="Item">The card as the synergy table knows it (id, name, upgraded, rolled Mad Science).</param>
/// <param name="Name">The card's title, as the tip shows it.</param>
/// <param name="Type">The game's CardType name: Attack, Skill, Power, Curse, Status.</param>
/// <param name="Rarity">The game's CardRarity name: Basic, Common, Uncommon, Rare, ...</param>
/// <param name="Cost">The card's printed energy cost (EnergyCost.Canonical, 0 for X cards).</param>
/// <param name="StarCost">BaseStarCost; negative for none.</param>
/// <param name="GainsBlock">CardModel.GainsBlock.</param>
/// <param name="SelfTarget">TargetType is Self.</param>
/// <param name="AllEnemies">TargetType is AllEnemies.</param>
/// <param name="Keywords">The game's CardKeyword names the card has now (Exhaust, Ethereal, Sly, ...).</param>
/// <param name="Vars">The card's DynamicVars by name, as the integer the game's IntValue gives.</param>
/// <param name="Level">The card's upgrade level (CurrentUpgradeLevel); the pick model reads it. The probe leaves it 0.</param>
/// <param name="PlayCost">The cost to play it now with its upgrade but no combat modifiers (EnergyCost.GetWithModifiers(None));
/// negative when unknown, then <paramref name="Cost"/> stands in. <see cref="CardJudge.Unplayable"/> reads it.</param>
/// <param name="Colorless">The card is of the colorless pool (the game's CardModel.VisualCardPool.IsColorless, what Heirloom Hammer may copy; the
/// probe reads the card data's pool); <see cref="JobGate"/> counts it toward the "colorless" requirement.</param>
/// <param name="Shoot">The card carries the game's CardTag.Shoot (a shooter: it lodges the Fool's Arrow; CardPile.Add checks the same tag);
/// the probe reads the tag from the decompiled class. <see cref="PickReasons.ArrowBalanceWords"/> counts them.</param>
public sealed record CardFacts(SynergyItem Item, string Name, string Type, string Rarity, bool CostsX, int Cost,
    int StarCost, bool GainsBlock, bool SelfTarget, bool AllEnemies, IReadOnlySet<string> Keywords,
    IReadOnlyDictionary<string, int> Vars, int Level = 0, int PlayCost = -1, bool Colorless = false, bool Shoot = false)
{
    /// <summary>What it costs to play: <see cref="PlayCost"/> when known, else <see cref="Cost"/>.</summary>
    public int ToPlay => PlayCost >= 0 ? PlayCost : Cost;
    public string Id => Item.Id;
    public bool Is(string type) => Type == type;
    public bool Has(string keyword) => Keywords.Contains(keyword);
    public bool HasVar(string name) => Vars.ContainsKey(name);
}

/// <summary>Everything about the run the suggestions read, as plain values.</summary>
/// <param name="Character">The character's id entry, e.g. IRONCLAD.</param>
/// <param name="MaxEnergy">The character's max energy.</param>
/// <param name="Act">1 to 3.</param>
/// <param name="Floor">The run's total floor.</param>
/// <param name="Deck">The deck now.</param>
/// <param name="Relics">The relics now, as synergy items.</param>
/// <param name="Table">The synergy table; null when there is none. After <see cref="JobGate.Effective"/> it is the deck's copy, with the
/// made tags the deck has not earned taken off (<see cref="SourceGate"/>).</param>
/// <param name="Source">The table as the file gave it, set once <see cref="Table"/> has been replaced by the deck's copy; null before.</param>
/// <param name="Lists">The solves lists; null when there are none.</param>
/// <param name="ActDamage">This act's damage taken and what winners took on the same fights (the top-bar panel's
/// "Act total" row); null when there is no reading.</param>
/// <param name="Recent">The last fights against what winners took on them; null with too few.</param>
/// <param name="PlayEnergy">The energy the player has each turn as the game gives it, relics that change the maximum included;
/// 0 when unknown, then <paramref name="MaxEnergy"/> stands in (<see cref="CardJudge.Unplayable"/>). The other rules keep
/// reading <paramref name="MaxEnergy"/>, which already adds the energy relics by their list.</param>
/// <param name="EncounterFought">Whether the encounter the all-enemy need runs until (advice "AllEnemyUntilEncounter", the
/// Decimillipede elite) has been fought (<see cref="Ruler.Fought"/>); null when unknown, and the need then reads as it
/// always did (<see cref="PickReasons.AllEnemyNeedClosed"/>).</param>
public sealed record RunFacts(string Character, int MaxEnergy, int Act, int Floor, int Ascension,
    IReadOnlyList<CardFacts> Deck, IReadOnlyList<SynergyItem> Relics, JsonObject? Table, SolveLists? Lists,
    (double Took, double Winners)? ActDamage, RecentFights? Recent, bool? EncounterFought = null, int PlayEnergy = 0,
    bool Gated = false, IReadOnlySet<string>? Usable = null, int PartySize = 1, JsonObject? Source = null);

/// <summary>
/// The one place the card suggestions' rules are wired to a deck and an offer. The game (CardAdvicePatch) and the
/// probe's replay both call <see cref="Judge"/>, so what the replay says is what the game says. No Godot or game code.
/// </summary>
public static class CardJudge
{
    /// <summary>The cost from which a Power already in the deck is never the suggestion again. Owner, 2026-12-05:
    /// "Double of the same power that costs 3 is probably never a recommended pick... Leave that to the advanced users
    /// that know when it might make sense."</summary>
    public static int OwnedPowerNoSuggestCost => Advice.Int("OwnedPowerNoSuggestCost");

    /// <summary>Whether a card cannot be played with the energy the player has (owner, 2026-12-07, Bury, cost 4, marked "strong pick for
    /// early damage" at 3 energy: "Impossible to play without energy"). True when its cost (upgraded cost if offered upgraded) is
    /// more than <see cref="RunFacts.PlayEnergy"/> and the deck holds no energy gain that pays the difference in one turn
    /// (<see cref="EnergyGain"/>). X-cost and 0-cost cards, and cards whose cost falls in combat (the advice file's CostFalls), are
    /// never unplayable. Cards in <paramref name="alsoHeld"/> count as in the deck (a shop: the offered energy card bought too).
    /// An offered energy card never counts here for a card reward, as it is pick-one.</summary>
    public static bool Unplayable(RunFacts run, CardFacts card, IReadOnlyList<CardFacts>? alsoHeld = null)
    {
        // An energy card whose condition the deck does not meet gives no energy to pay with (JobGate).
        run = JobGate.Effective(run);
        alsoHeld = alsoHeld?.Select(c => JobGate.Mask(c, JobGate.UnmetFor(run, c).Select(u => u.List))).ToList();
        // Unspent energy carried over (Ice Cream) pays for any cost a turn later.
        if (run.Relics.Any(r => PickReasons.EnergyCarries.Contains(r.Id))) return false;
        int cost = card.ToPlay;
        int energy = run.PlayEnergy > 0 ? run.PlayEnergy : run.MaxEnergy;
        if (card.CostsX || cost <= 0 || energy <= 0 || cost <= energy || !PlayableCard(card) || PickReasons.CostFalls.Contains(card.Id)) return false;
        foreach (CardFacts held in alsoHeld == null ? run.Deck : run.Deck.Concat(alsoHeld))
        {
            int gain = EnergyGain(held, run.Lists);
            if (gain <= 0) continue;
            // A Power pays for itself the turn before; any other card costs its own energy to play first.
            int own = held.Is("Power") || held.CostsX ? 0 : Math.Max(0, held.ToPlay);
            // "Cards cost N more this turn" (Borrowed Time's ExtraCost var, BorrowedTimePower.cs:20-23) raises the card's cost.
            int extra = held.Vars.GetValueOrDefault("ExtraCost");
            if (cost + extra <= energy + gain - own) return false;
        }
        return true;
    }

    private static bool PlayableCard(CardFacts card) => card.Is("Attack") || card.Is("Skill") || card.Is("Power");

    /// <summary>The energy a card gives in one turn for <see cref="Unplayable"/>: its Energy var (a discount card's is what it takes
    /// off, so it gives none), or 1 for a card on the advice file's energy list with no such var (its own gain is not a number
    /// the card data holds, so the least it can give); 0 for any other card.</summary>
    public static int EnergyGain(CardFacts c, SolveLists? solves)
    {
        if (solves?.OnList(SolveLists.Discount, c.Id) == true) return 0;
        int gain = c.Vars.GetValueOrDefault("Energy");
        if (gain > 0) return gain;
        return solves?.OnList("energy", c.Id) == true ? 1 : 0;
    }

    /// <summary>The indexes of the offered cards that can never be the suggestion: a Power costing
    /// <see cref="OwnedPowerNoSuggestCost"/> or more (not X) when the deck already holds the same card at any upgrade
    /// level (a second copy of a <see cref="PickReasons.SecondCopyOk"/> card the rules left a soft 2-bar row excepted), any card in <see cref="PickReasons.NeverSuggested"/>, and a card that wants costly cards when the deck holds none
    /// (<see cref="PickReasons.CostlyCardWords"/>; read from <paramref name="deck"/>, skipped when null), and a card the rules call
    /// unfed, too late, or (a Power) barely fed. Both the game and the
    /// probe's replay call this. A card the rules call "too many copies" (<see cref="CardReasons.ManyCopies"/>: the deck holds
    /// <see cref="PickReasons.CopyLimit"/> copies of it, 2 unless the advice file's MaxCopies says fewer, at any upgrade level) is barred too,
    /// a stacking scaler (<see cref="PickReasons.StackingScalers"/>) and a second copy of a <see cref="PickReasons.SecondCopyOk"/> card the
    /// rules left a soft row excepted (owner, 2026-12-07, four Pagestorm suggested in a run: "seemed excessive").</summary>
    public static IReadOnlySet<int> Barred(IReadOnlyList<CardFacts> offered, IEnumerable<string> deckIds,
        IReadOnlyList<CardFacts>? deck = null, IReadOnlyList<CardReasons>? rules = null, RunFacts? run = null) =>
        BarredWhy(offered, deckIds, deck, rules, run).Keys.ToHashSet();

    /// <summary>The reason codes <see cref="BarredWhy"/> gives, as the help log records them.</summary>
    public const string WhyUnplayable = "unplayable", WhyNever = "never", WhyOwnedPower = "owned-power", WhyNoCostly = "no-costly",
        WhyUnfed = "unfed", WhyTooLate = "too-late", WhyBarelyFed = "barely-fed", WhyUnmetJob = "unmet-job", WhyCopies = "copies", WhyStarved = "starved",
        WhyArrowBalance = "arrow-balance";

    /// <summary><see cref="Barred"/> with the reason code of each barred index (the first rule that barred it).</summary>
    public static IReadOnlyDictionary<int, string> BarredWhy(IReadOnlyList<CardFacts> offered, IEnumerable<string> deckIds,
        IReadOnlyList<CardFacts>? deck = null, IReadOnlyList<CardReasons>? rules = null, RunFacts? run = null)
    {
        if (run != null) run = JobGate.Effective(run);
        List<string> deckList = deckIds.ToList();
        HashSet<string> held = deckList.ToHashSet();
        HashSet<string> never = PickReasons.NeverSuggested;
        int cost = OwnedPowerNoSuggestCost;
        int costlyCards = deck == null ? -1 : CostlyCards(deck);
        Dictionary<int, string> barred = [];
        for (int i = 0; i < offered.Count; i++)
        {
            CardFacts c = offered[i];
            // A second copy of a card in PickReasons.SecondCopyOk that the rules left a soft 2-bar row (Mythic Form with an energy
            // source) is not barred; a third copy still is.
            bool secondOk = PickReasons.SecondCopyOk.Contains(c.Id) && deckList.Count(d => d == c.Id) == 1 &&
                rules != null && i < rules.Count && rules[i].Lean;
            // A card the player cannot pay for (Bury, cost 4, at 3 energy): see Unplayable.
            if (run != null && Unplayable(run, c)) barred[i] = WhyUnplayable;
            else if (never.Contains(c.Id)) barred[i] = WhyNever;
            else if (c.Is("Power") && !c.CostsX && c.Cost >= cost && held.Contains(c.Id) && !secondOk) barred[i] = WhyOwnedPower;
            // A dead card: it wants costly cards and the deck has none (Danse Macabre, owner 2026-12-05).
            else if (costlyCards == 0 && PickReasons.CostlyCardNeeds.ContainsKey(c.Id)) barred[i] = WhyNoCostly;
            // A dead card by the rules' own verdict: nothing in the deck feeds it (owner, 2026-12-05, on Spirit of Ash
            // suggested with no Ethereal card held: "Highly speculative. Why?"). <paramref name="rules"/> null skips this.
            // Likewise the rules' red verdict, "Late in run for this": the box cannot lead with a card its own row rejects.
            else if (rules != null && i < rules.Count && rules[i].State is PickState.Unfed or PickState.TooLate)
                barred[i] = rules[i].State == PickState.Unfed ? WhyUnfed : WhyTooLate;
            // A barely fed Power: all it does waits on the deck, and the deck barely makes it (owner, 2026-12-06, on Lullaby
            // suggested at 2 bars with 1 Melody card held: "I don't get 12 block for free, I need the other cards to meet the
            // condition and I don't have but 1"). Barely fed Attacks and Skills still do their own thing and can lead.
            else if (rules != null && i < rules.Count && rules[i].State == PickState.BarelyFed && c.Is("Power")) barred[i] = WhyBarelyFed;
            // A card whose job the deck does not meet, with no other reason behind it (JobGate): nothing to suggest it for (owner,
            // 2026-12-07, Forgotten Ritual in a deck with no exhaust).
            else if (run != null && rules != null && i < rules.Count && Unreasoned(rules[i]) && JobGate.UnmetFor(run, c).Count > 0) barred[i] = WhyUnmetJob;
            // Too many copies by the rules' own verdict (CardReasons.ManyCopies): never the suggestion, whatever the model rates it.
            // Stacking scalers (each copy adds more) and a second copy the rules left a soft row for are excepted.
            else if (rules != null && i < rules.Count && rules[i].Starved) barred[i] = WhyStarved;
            // More shooters than ways to free the Arrow once this one is taken (PickReasons.ArrowBalanceOf).
            else if (rules != null && i < rules.Count && rules[i].ArrowOver) barred[i] = WhyArrowBalance;
            else if (rules != null && i < rules.Count && rules[i].ManyCopies && !PickReasons.StackingScalers.Contains(c.Id) && !secondOk)
                barred[i] = WhyCopies;
        }
        return barred;
    }

    /// <summary>The deck-size Skip rule applies on this screen (owner, 2026-12-06: "Agreed with B as long as there's not a clear
    /// deficit in block or turns. Skipping won't fix the deck at that point."): the deck holds the act's
    /// <see cref="PickReasons.SkipDeckSize"/> cards or more, Block is not an open deficit (<see cref="BlockOpen"/>) and the last
    /// fights did not run long against winners' (<see cref="SolveLists.TakingLong"/>). With no lists, or no reading of recent
    /// fights (null, or no winners' turns or damage to compare), a signal is unknown and the rule is off.</summary>
    public static bool SizeSkip(RunFacts run)
    {
        run = JobGate.Effective(run);
        int cap = PickReasons.SkipDeckSize(run.Act);
        if (cap <= 0 || run.Deck.Count < cap) return false;
        if (run.Lists is not { } solves || run.Recent is not { WinTurns: > 0, Winners: > 0 } recent) return false;
        return !BlockOpen(run, solves) && !SolveLists.TakingLong(recent);
    }

    /// <summary>Deck cards of any type costing <see cref="PickReasons.CostlyCardCost"/> or more; X-cost ones do not count.
    /// The offered card is not in the deck, so it is never counted.</summary>
    public static int CostlyCards(IReadOnlyList<CardFacts> deck) =>
        deck.Count(c => !c.CostsX && c.Cost >= PickReasons.CostlyCardCost);

    /// <summary>What the suggestions say about each offered card, in the order given. In a solved deck (<see cref="Solved"/>)
    /// only energy and draw cards are green and the rest get no mark (draft rule at <see cref="PickReasons.SolvedOnlyLine"/>).
    /// A card in <see cref="PickReasons.NeverSuggested"/> gets no mark at all.</summary>
    public static List<CardReasons> Judge(RunFacts run, IReadOnlyList<CardFacts> offered)
    {
        // Jobs the deck does not meet (JobGate): off the lists the rules read, for the deck's cards and for each offered card, whose
        // own facts lose what the job came from too. The rules below see an ordinary run.
        run = JobGate.Effective(run);
        List<IReadOnlyList<UnmetJob>> unmet = offered.Select(c => JobGate.UnmetFor(run, c)).ToList();
        List<CardFacts> seen = offered.Select((c, i) => JobGate.Mask(c, unmet[i].Select(u => u.List))).ToList();
        List<SolveLists?> perCard = unmet.Select((u, i) => run.Lists?.WithoutPairs(u.Select(x => (offered[i].Id, x.List)).ToList())).ToList();
        List<CardReasons> judged = Marked(run, seen, perCard);
        // The exhaust payoffs' approved line, for a card the deck has no exhaust for and nothing else marks (same meaning as
        // PickReasons.ExhaustWords): not for any other unmet requirement, which says nothing.
        for (int i = 0; i < judged.Count; i++)
            if (unmet[i].Any(u => u.Need.Key == JobConditions.ExhaustKey) && Unreasoned(judged[i]))
                judged[i] = new(offered[i].Name, [], [], PickState.FewCostly, PickReasons.FewExhaustLine);
        // An owner-rule relic pairing the row kept (Ice Cream with Borrowed Time or an energy card, Chemical X with an X-cost card): the
        // row may lead the suggestion at 2 bars (PickMarks.Compose).
        for (int i = 0; i < judged.Count; i++)
        {
            if (!judged[i].Green) continue;
            bool grants = perCard[i]?.OnList("energy", offered[i].Id) == true && unmet[i].All(u => u.List != "energy");
            SynergyItem? pair = PickReasons.PairRelics(run.Relics, offered[i].Id, offered[i].CostsX, grants).FirstOrDefault(r => judged[i].With.Contains(r.Name));
            if (pair != null) judged[i] = judged[i] with { RelicPair = pair.Id };
        }
        // Never suggested, whatever the rules above found (PickReasons.NeverSuggested): no mark and no line.
        for (int i = 0; i < judged.Count; i++)
            if (PickReasons.NeverSuggested.Contains(offered[i].Id) || Unplayable(run, offered[i])) judged[i] = new(offered[i].Name, [], []);
        return judged;
    }

    /// <summary>A rules row that is not green and has no reason of its own to stand on (nothing said, too late, unfed, a guess at a link,
    /// or a "too little" line): what a card with an unmet job comes down to.</summary>
    private static bool Unreasoned(CardReasons row) =>
        !row.Green && row.State is PickState.Plain or PickState.TooLate or PickState.Speculative or PickState.Unfed or PickState.FewCostly;

    private static List<CardReasons> Marked(RunFacts run, IReadOnlyList<CardFacts> offered, IReadOnlyList<SolveLists?> perCard)
    {
        List<CardReasons> judged = JudgeCards(run, offered, perCard);
        if (!SolvedRuleOn || !Solved(run).Both) return judged;
        for (int i = 0; i < judged.Count; i++)
        {
            CardFacts card = offered[i];
            // Pillage keeps its yellow cap, over the energy and draw green.
            if (PickReasons.SituationalLines.ContainsKey(card.Id)) continue;
            // A capped Arrow card keeps its cap line and its 2-bar ceiling.
            if (judged[i] is { Lean: true, State: PickState.Plain } or { Keeps: true }) continue;
            // A card-specific warning (Thrash eating scaling Attacks, Rupture copies, Rage short of cheap Attacks) says more
            // than the solved line, so it stays (owner, 2026-12-02).
            if (KeepsOwnWarning(judged[i].Detail) || PickReasons.CostlyCardWords(card.Id, CostlyCards(run.Deck)) != null) continue;
            string? adds = AddsEnergyOrDraw(card, perCard[i]);
            judged[i] = adds == null
                ? new(card.Name, [], [], PickState.FewCostly, PickReasons.SolvedOnlyLine)
                : new(card.Name, [], [], PickState.Strong,
                    adds == "both" ? PickReasons.SolvedBothLine :
                    adds == "energy" ? PickReasons.SolvedEnergyLine : PickReasons.SolvedDrawLine);
        }
        return judged;
    }

    static bool KeepsOwnWarning(string? detail) => detail != null &&
        (detail.StartsWith("can eat ", StringComparison.Ordinal) || detail == PickReasons.HaveOneLine || detail == PickReasons.HaveCapLine || detail == PickReasons.WeakLateLine
            || detail == PickReasons.AlreadyScalesLine
            || detail == PickReasons.FewCheapAttacksLine || detail == PickReasons.FewCheapForCostLine);

    /// <summary>Off only for the probe's side-by-side replay (SMST_NO_SOLVED); always on in the game.</summary>
    public static bool SolvedRuleOn { get; set; } = true;

    /// <summary>"energy", "draw" or "both" when the card gains energy or draws cards; else null. From the game's card vars: Energy
    /// (the EnergyVar its energy gain reads; a discount card's is the amount it takes off, so it is left out) and Cards (the CardsVar
    /// its CardPileCmd.Draw reads), or the advice file's solves energy and draw lists. A card that does both says both (owner, 2026-12-02,
    /// Drum of Battle: "Drum of battle is draw OR energy. It should fit both cases."). Draft, for the owner to approve.</summary>
    public static string? AddsEnergyOrDraw(CardFacts c, SolveLists? solves)
    {
        bool energy = (c.Vars.GetValueOrDefault("Energy") > 0 && solves?.OnList(SolveLists.Discount, c.Id) != true) ||
            (solves?.OnList("energy", c.Id) ?? false);
        bool draw = c.HasVar("Cards") || (solves?.OnList("draw", c.Id) ?? false);
        return energy && draw ? "both" : energy ? "energy" : draw ? "draw" : null;
    }

    /// <summary>Whether the deck has Block and damage solved (draft rule, <see cref="PickReasons.SolvedOnlyLine"/>); damage is the
    /// existing <see cref="SolveLists.DamageSolved"/>, unchanged (it already holds for the owner's Rupture and Tear Asunder deck).</summary>
    public sealed record SolvedState(bool Block, bool Damage)
    {
        public bool Both => Block && Damage;
    }

    /// <summary>The deck's Block deficit is open: too few Block cards, a weak recent Block reading, or the "block" need still
    /// live. Shared by <see cref="Solved"/> and the Melody gate (<see cref="PickReasons.MelodyShortWords"/>).</summary>
    private static bool BlockOpen(RunFacts run, SolveLists? solves) =>
        SolveLists.NeedsMoreBlock(true, run.Deck.Count(c => SolveLists.CountsAsBlock(c.GainsBlock, c.Has("Exhaust")))) ||
        SolveLists.WeakBlock(run.Recent) ||
        (solves?.BlockGapOpen(run.Act, run.Deck.Select(c => c.Id).ToList()) ?? false);

    public static SolvedState Solved(RunFacts run)
    {
        run = JobGate.Effective(run);
        JsonObject? table = run.Table;
        SolveLists? solves = run.Lists;
        IReadOnlyList<CardFacts> cards = run.Deck;
        if (table == null || solves == null) return new(false, false);
        bool blockOpen = BlockOpen(run, solves);
        bool block = cards.Any(c => c.Id == PickReasons.Barricade) && !blockOpen;
        return new(block, solves.DamageSolved(cards.Select(c => c.Id).ToList(), run.Act));
    }

    /// <summary>Probe only: when set, the draft named "enough" line each offered card would show is written here (card id to line),
    /// whether or not it is switched on and whether or not the card reached "enough".</summary>
    internal static Dictionary<string, string?>? NamedTrace;

    private static List<CardReasons> JudgeCards(RunFacts run, IReadOnlyList<CardFacts> offered, IReadOnlyList<SolveLists?> perCard)
    {
        // The deck's lists; each offered card is judged against its own (perCard), which also has its unmet jobs off.
        SolveLists? deckSolves = run.Lists;
        IReadOnlyList<CardFacts> cards = run.Deck;
        List<string> deck = cards.Select(c => c.Id).ToList();
        List<string> relics = run.Relics.Select(r => r.Id).ToList();
        string character = run.Character;
        List<SynergyItem> owned = cards.Select(c => c.Item).ToList();
        List<SynergyItem> held = [.. owned, .. run.Relics.Where(r => !PickReasons.NoLinks.Contains(r.Id))];
        int floor = run.Floor;
        int act = run.Act;
        JsonObject? table = run.Table;
        // Which table each verdict input reads (owner, 2026-12-08: a deck holding an unfed source must not read as having plenty of that tag).
        // `table` is the deck's copy (JobGate.Effective): only the tags the deck has earned. `whole` is the table as the file gave it (Source).
        //  (a) Suppresses because the deck has a LOT of something: reads `table`, so only real sources count.
        //      - blockScalers / goodBlock (FewGoodBlock: enough good Block cards silence the warning)
        //      - supply (Synergy.Supply, PickReasons.Enough: "enough" when every link has EnoughSources makers; Vulnerable's own bar)
        //      - the real Block scalers named beside a Block-scaling payoff (the `real` list: Barricade's "stone armors")
        //  (b) Suppresses because the card has FEW partners: reads `whole`, so thinning the deck's copy never lifts a negative verdict.
        //      - Synergy.Users in the Judge call ("barely used": exactly 1 user; thinned to 0 it would skip the verdict and let a pairing mark it)
        //      - wholeLinks (which links exist, in the order supply counts them: wants count 0 and never read "enough"; also the named "enough" line)
        //  (c) Both or neither, split by what it measures:
        //      - plans (PlanTags / PerCardTags): counts held cards that NEED a tag (the gate only drops made tags, so those counts do not change);
        //        its link set is wholeLinks (b). More payoffs only ever keeps a card from reading "enough", it is not a count of sources.
        //      - the engine check (Synergy.MakesBesides in EngineWords): whether the OFFERED card is an engine (its own row makes something),
        //        not what the deck has; the deck's side (feederCards) already reads `table`. Gating the offered card's own tags took the engine
        //        line off Child of the Stars and others (replay, 2026-12-08), so it reads `whole`.
        //      - arrowHelp and otherShots (ShareArrowWords): the Arrow-share warning says the deck has other Shoot cards and nothing to bring the
        //        Arrow back. A Fool starts every fight with an Arrow and its Foolish Shot (a starter, never a source for a requirement) is what
        //        impales it (Synergy.OnHand), so Arrow makers waiting on impale are help the Fool has; gated, every such deck warned and the
        //        warning pushed other cards' marks around (PickReasons.OneKind). Both read `whole`.
        JsonObject? whole = run.Source ?? table;
        int attacks = cards.Count(c => c.Is("Attack"));
        int costlyAttacks = cards.Count(c => c.Is("Attack") && !c.CostsX && c.Cost >= SolveLists.CostlyAttack);
        // Stampede counts Attacks costing 2 or more (owner, 2026-12-02), a lower bar than the big Attacks above.
        int stampedeAttacks = cards.Count(c => c.Is("Attack") && !c.CostsX && c.Cost >= PickReasons.StampedeAttackCost);
        // Cards that fill the Exhaust Pile, for Pact's End: non-Basic, each copy counted, by the Exhaust keyword or a
        // synergy row that makes exhaust (draft rule at PickReasons.PactsEnd).
        HashSet<string> exhaustKeys = PickReasons.ExhaustKeys;
        int exhausters = cards.Count(c => c.Rarity != "Basic" &&
            (c.Has("Exhaust") || (table != null && Synergy.Makers(table, [c.Item], exhaustKeys).Count > 0)));
        // Of those, the ones that exhaust other cards (True Grit, Burning Pact, Havoc, Corruption...): two are enough.
        int exhaustOthers = cards.Count(c => c.Rarity != "Basic" &&
            table != null && Synergy.Makers(table, [c.Item], PickReasons.ExhaustOtherKeys).Count > 0);
        int ascension = run.Ascension;
        string? ring = run.Relics.FirstOrDefault(r => r.Id == PickReasons.RainbowRing)?.Name;
        string? planner = cards.FirstOrDefault(c => c.Id == PickReasons.MasterPlanner)?.Name;
        string? chemicalX = run.Relics.FirstOrDefault(r => r.Id == SolveLists.ChemicalX)?.Name;
        // Only cards that gain Block: Frost on the block list didn't count as defense (owner, 2026-12-01: "Not enough
        // frost or anything to scale it"; the run data showed no gain from counting Frost either). One that Exhausts
        // doesn't count either, as for enough Block (Boot Sequence held, Hologram+ unmarked on floor 19).
        int blockCards = cards.Count(c => SolveLists.CountsAsBlock(c.GainsBlock, c.Has("Exhaust")));
        int curses = cards.Count(c => PickReasons.ThinCurse(c.Is("Curse"), c.Has("Ethereal")));
        int strikes = cards.Count(c => !c.Is("Curse") && PickReasons.ThinTarget(c.Id, false));
        int thinLevel = PickReasons.ThinLevel(strikes, curses);
        int costly = cards.Count(c => !c.CostsX && c.Cost >= PickReasons.FreePlayCost);
        // Cards of any type costing 2 or more, for Danse Macabre (PickReasons.CostlyCardWords).
        int costlyCards = CostlyCards(cards);
        // Game facts read from the card's own vars and target: Doom or Poison put on enemies count as early damage, a
        // Summon var marks a Summon card, and Weak on all enemies is never a soft need.
        static bool DoomOrPoison(CardFacts c) =>
            SolveLists.AppliesDoomOrPoison(c.HasVar("DoomPower") || c.HasVar("PoisonPower"), !c.SelfTarget);
        int addedAttacks = cards.Count(c => SolveLists.CountsAsEarlyDamage(c.Rarity == "Basic", c.Is("Attack"), DoomOrPoison(c)));
        // Doom is read from the same vars: a Doom var that targets enemies, or Countdown's own power var (it puts Doom on
        // a random enemy each turn but is itself a Self-target Power).
        static bool AppliesDoom(CardFacts c) =>
            SolveLists.AppliesDoom(c.HasVar("DoomPower"), !c.SelfTarget, c.HasVar("CountdownPower"));
        int doomCards = cards.Count(c => c.Rarity != "Basic" && AppliesDoom(c));
        // Curse cards in the deck (game card type; Status cards never sit in the deck).
        int curseCards = cards.Count(c => c.Is("Curse"));
        int summonCards = cards.Count(c => c.Rarity != "Basic" && c.HasVar("Summon"));
        // Energy per turn: the character's max energy, +1 per held relic on the energy list (the game gives each an
        // EnergyVar of 1), and the Energy var of every deck card, now or next turn (Delay), averaged over a 5-card hand.
        double energyPerTurn = PickReasons.EnergyPerTurn(run.MaxEnergy,
            run.Relics.Count(r => deckSolves?.OnRelicList("energy", r.Id) ?? false),
            // A discount card's Energy var is the amount it takes off (Expect a Fight: 1 less), not energy gained.
            cards.Select(c => deckSolves?.OnList(SolveLists.Discount, c.Id) == true ? 0 : c.Vars.GetValueOrDefault("Energy")),
            cards.Count);
        // Cards worth fetching: non-Basic payoffs that do not Exhaust and are not Powers (a played Power leaves combat,
        // so no fetch card brings it back), each card once by name.
        // Non-Basic Strike cards, every copy (Hellraiser's bar), and the deck's draw cards (Pyre's): see PickReasons.
        int nonBasicStrikes = table == null ? 0 : cards.Count(c => c.Rarity != "Basic" &&
            Synergy.Makers(table, [c.Item], new HashSet<string> { PickReasons.StrikeKey }).Count > 0);
        int cheapAttacks = cards.Count(c => c.Rarity != "Basic" && c.Is("Attack") && (c.CostsX || c.Cost <= 1));
        // Attacks Expect a Fight makes playable on its own turn: it costs the whole turn at base energy, so only
        // 1-cost Attacks become free (0-cost ones gain nothing); each spare energy a turn lets one costing 1 more count.
        int expectAttacks = cards.Count(c => c.Rarity != "Basic" && c.Is("Attack") && !c.CostsX && c.Cost >= 1 &&
            c.Cost <= 1 + PickReasons.ExpectSpare(energyPerTurn));
        // Scaling Attacks Thrash could exhaust: a synergy payoff (it needs what the deck gives) or on the solves damage list.
        List<string> scalingAttacks = cards.Where(c => c.Is("Attack") &&
                ((table != null && Synergy.IsPayoff(table, c.Item, PickReasons.Boost, PickReasons.NotALink)) ||
                 (deckSolves?.OnList(SolveLists.Gaps[0], c.Id) ?? false)))
            .GroupBy(c => c.Id).Select(g => g.First().Name).ToList();
        int drawCards = cards.Count(c => c.HasVar("Cards") || (deckSolves?.OnList("draw", c.Id) ?? false));
        List<string> worthFetching = table == null ? [] : cards
            .Where(c => PickReasons.WorthFetching(c.Rarity == "Basic", c.Has("Exhaust"),
                Synergy.IsPayoff(table, c.Item, PickReasons.Boost, PickReasons.NotALink), c.Is("Power")))
            .GroupBy(c => c.Id).Select(g => g.First().Name).ToList();
        // Of those, the ones the deck builds up with real scaling (owner, 2026-12-02: "Real scaling only"; Body Slam with
        // Barricade or a Power that keeps adding Block, not with plain Block cards): see Synergy.ScalingCards. Basic never.
        HashSet<string> powerIds = cards.Where(c => c.Is("Power")).Select(c => c.Id).ToHashSet();
        HashSet<string> alsoScales = [PickReasons.Barricade];
        List<SynergyItem> built = cards.Where(c => c.Rarity != "Basic").Select(c => c.Item).ToList();
        List<string> wellBuilt = table == null ? [] : cards
            .Where(c => PickReasons.WorthFetching(c.Rarity == "Basic", c.Has("Exhaust"),
                Synergy.IsPayoff(table, c.Item, PickReasons.Boost, PickReasons.NotALink), c.Is("Power")) &&
                Synergy.ScalingCards(table, c.Item, built, PickReasons.Boost, PickReasons.NotALink,
                    o => powerIds.Contains(o.Id), alsoScales) >= 1)
            .GroupBy(c => c.Id).Select(g => g.First().Name).ToList();
        // A Doom deck: enough Doom cards and a card that needs Doom (a payoff for it).
        bool doomDeck = table != null && PickReasons.DoomDeck(doomCards, Synergy.AnyNeeds(table, owned, PickReasons.DoomTag));
        (double Took, double Winners)? actDamage = run.ActDamage;
        RecentFights? recent = run.Recent;
        // A relic that makes one orb as the fight starts is not a source of that orb.
        List<SynergyItem> sources = held.Where(h => !PickReasons.StartOnly.Contains(h.Id)).ToList();
        // Deck cards past the starters that gain Block or keep adding it (PickReasons.FewGoodBlock), every copy.
        HashSet<string> blockScalers = table == null ? [] : Synergy.Makers(table, owned,
            new HashSet<string> { PickReasons.BlockScalingKey }).Select(m => m.Id).ToHashSet();
        int goodBlock = cards.Count(c => c.Rarity != "Basic" && (c.GainsBlock || blockScalers.Contains(c.Id)));
        // Shoot cards in the deck (rows that make "shots"), the raw rows for Arrow help (no card or relic makes arrows or
        // dislodge), and any multi-hit Attack held: the inputs of PickReasons.ShareArrowWords.
        // Arrow balance inputs (PickReasons.ArrowBalanceOf): shooters held, Recall/Uproot/Wrest/Quiver held, hits of every non-shooter Attack
        // (its HitCount var when it has one, else 1; an X-cost Attack counts 1).
        int arrowShooters = cards.Count(c => c.Shoot), arrowFreeing = cards.Count(c => PickReasons.ArrowFreeingCards.Contains(c.Id)),
            arrowHits = cards.Where(c => c.Is("Attack") && !c.Shoot).Sum(c => Math.Max(1, c.Vars.GetValueOrDefault("HitCount")));
        HashSet<string> shootKeys = [PickReasons.ShootKey];
        List<string> otherShots = whole == null ? [] : Synergy.Makers(whole, owned, shootKeys)
            .Select(m => cards.First(c => c.Id == m.Id).Name).Distinct().ToList();
        bool arrowHelp = whole != null && Synergy.Makers(whole, [.. owned, .. run.Relics], PickReasons.ArrowHelpKeys).Count > 0;
        bool deckMultiHit = cards.Any(c => PickReasons.MultiHit(c.Is("Attack"), c.CostsX, c.Vars.GetValueOrDefault("HitCount"),
            PickReasons.GrowsPerHpLoss(c.Is("Attack"), c.HasVar("CalculatedHits"), c.HasVar("Repeat"))));
        // The deck's open deficits, for the Melody nudges: Block, and damage (not solved, all-enemy cards included).
        bool deckBlockOpen = BlockOpen(run, deckSolves);
        bool deckDamageOpen = deckSolves == null || !deckSolves.DamageSolved(deck, act);
        return offered.Select((card, offeredIndex) =>
        {
            SolveLists? solves = perCard[offeredIndex];
            string id = card.Id;
            SynergyItem item = card.Item;
            // Permanent Strength makers held, cards and relics (Inflame, Rupture, Demon Form, Toasty Mittens), not the one-turn kind
            // (owner, 2026-12-07, Rhythm Strike unmarked in act 3 with Toasty Mittens held: "undervalued here too I think").
            IReadOnlyList<SynergyItem> strengthMakers = table == null ? [] :
                Synergy.Makers(table, held, new HashSet<string> { PickReasons.StrengthKey })
                    .Where(m => !PickReasons.TemporaryStrength.Contains(m.Id)).ToList();
            bool strengthSolve = strengthMakers.Count > 0 &&
                PickReasons.MultiHit(card.Is("Attack"), card.CostsX, card.Vars.GetValueOrDefault("HitCount"),
                    PickReasons.GrowsPerHpLoss(card.Is("Attack"), card.HasVar("CalculatedHits"), card.HasVar("Repeat")));
            IReadOnlyList<string> needs = solves?.Solved(character, id, act, deck, relics,
                table != null && Synergy.StarShort(table, held), addedAttacks) ?? [];
            // Past the Decimillipede fight (and in Act 3) the open all-enemy need is no reason to take a card
            // (PickReasons.AllEnemyNeedClosed); any other reason the card has stays.
            if (PickReasons.AllEnemyNeedClosed(act, run.EncounterFought)) needs = needs.Where(n => n != SolveLists.Multi).ToList();
            // An X-cost card that scales with a stat is judged by the deck's makers of that stat as well as by energy
            // (PickReasons.XStatVerdict): the better of the two paths.
            IReadOnlySet<string>? statKeys = card.CostsX && table != null ? PickReasons.XStatKeys(id) : null;
            int statMakers = statKeys == null ? 0 : Synergy.Makers(table!, held, statKeys)
                .Count(m => m.Id != id && !(statKeys.Contains(PickReasons.StrengthKey) && PickReasons.TemporaryStrength.Contains(m.Id)));
            (bool xStarved, string? xSoft) = PickReasons.XStatVerdict(solves?.XStarved(card.CostsX, deck, relics, id) ?? false,
                statKeys != null, statMakers, cards.Count);
            // A second copy of a SecondCopyOk Power (Mythic Form) is not an owned costly Power while the deck has an energy source.
            bool mythicSecond = card.Is("Power") && PickReasons.SecondCopyOk.Contains(id) && deck.Count(c => c == id) == 1 &&
                (solves?.EnergySources(deck, relics) ?? 0) >= 1;
            // Cho Ki follows Stretch alone (owner, 2026-12-02: "Stays green when you have stretch"): with a Stretch
            // source it is green however few cards feed it, without one its own 8 Block earns no Block mark.
            bool choKi = id == SolveLists.ChoKi;
            bool stretched = choKi && SolveLists.GivesStretch(deck, relics);
            // Cho Chorus's own Block fills no Block need either (owner, 2026-12-03).
            // Deep Stretch with enough Stretch held adds no Block need either (owner, 2026-12-07).
            bool cutsDamage = solves?.OnList(SolveLists.Weaken, id) == true;
            bool stretchEnough = PickReasons.StretchSurplus.Contains(id) && SolveLists.StretchEnough(deck, relics);
            if ((choKi && !stretched) || id == SolveLists.ChoChorus || stretchEnough) { }
            // A card that cuts enemy damage (Weak or Strength loss, the weaken list) can fill an open Block need too; it never
            // counts toward the deck's Block cards above (blockCards), so it does not close the need for the next one.
            else if (SolveLists.NeedsMoreBlock(card.GainsBlock || cutsDamage, blockCards)) needs = [.. needs, SolveLists.FewBlock];
            else if ((card.GainsBlock || cutsDamage) && SolveLists.WeakBlock(recent)) needs = [.. needs, SolveLists.HurtKey(recent!)];
            // Damage taken over fights that ran long asks for damage, not Block.
            if (SolveLists.WeakDamage(recent) && solves?.OnList(SolveLists.DamageList, id) == true)
                needs = [.. needs, SolveLists.SlowKey(recent!)];
            Synergy? links = table != null ? Synergy.Of(table, character, item, held, PickReasons.NotALink) : null;
            // The links behind the few-partners verdicts (bucket b, see the table choice above JudgeCards' first lines): read from the table the
            // file gave, so taking a made tag off the deck's copy never lifts a "barely used" or starter-only verdict (replay of 22,924
            // screens, 2026-12-08: Recall paired with Foolish Shot once its own arrows no longer counted as used). The counts that say the
            // deck has plenty (supply, the good-Block count, the real Block scalers) read the deck's copy, so only real sources count.
            Synergy? wholeLinks = whole != null ? Synergy.Of(whole, character, item, held, PickReasons.NotALink) : null;
            // A card that pays out on the kill also pairs with what grows its own hit.
            IReadOnlyList<string> with = PickReasons.With(links)
                .Concat(solves?.KillHelpers(id, held, table) ?? []).Distinct().ToList();
            bool unfed = table != null && Synergy.Unfed(table, item, held, PickReasons.Boost, PickReasons.NotALink)
                && solves?.HitsAllAlone(id, card.Is("Attack")) != true;
            if (table != null && PickReasons.AllSidesFeeders(id, deck) == 0) unfed = true;
            with = PickReasons.RingFit(with, ring, card.Is("Power"), card.CostsX, card.Cost, unfed);
            with = PickReasons.PlannerFit(with, planner, card.Is("Skill"), card.CostsX, card.Cost);
            with = PickReasons.ChemicalXFit(with, chemicalX, card.CostsX);
            with = PickReasons.RelicFit(with, run.Relics, id, solves?.OnList("energy", id) == true &&
                !JobGate.UnmetFor(run, card).Any(u => u.List == "energy"));
            // An Attack that needs what the deck makes (a Wants link) and is fed by enough deck cards is a payoff the
            // surplus rule leaves alone (owner, 2026-12-02: Ashen Strike with Stoke, Thrash, Forgotten Ritual and 2 Tremble).
            // A card that draws or gains energy does its job with nothing feeding it, so few feeders never take its mark
            // (owner, 2026-12-02, Drum of Battle yellow with "only 1 card in your deck feeds it").
            int feedCards = table != null ? Synergy.FeederCards(table, item, owned, PickReasons.Boost, PickReasons.NotALink) : -1;
            // A card that needs every Melody side in one turn (Lullaby, see PickReasons.AllSidesFeeders) is fed by its smallest side,
            // and judged by the ordinary feeder bars, not the Power ones.
            int allSides = table != null ? PickReasons.AllSidesFeeders(id, deck) : -1;
            if (allSides >= 0) feedCards = allSides;
            // Expect a Fight with enough cheap Attacks is fed by those, whatever the pair table counts.
            bool standsAlone = AddsEnergyOrDraw(card, solves) != null || stretched ||
                (id == PickReasons.ExpectAFight && expectAttacks >= PickReasons.ExpectCheapAttacks);
            int feedCardsForMark = standsAlone ? -1 : feedCards;
            bool fedPayoff = links is { Wants.Count: > 0 } && feedCards >= PickReasons.FeedersNeeded(cards.Count);
            // An Attack whose hit count the game calculates (CalculatedHits: Rhythm Strike hits once more per Melody) is multi-hit
            // for the permanent-Strength rule once the deck feeds it well; unfed it may hit once, so it does not count.
            bool strengthFed = strengthSolve || (strengthMakers.Count > 0 && card.Is("Attack") && card.HasVar("CalculatedHits") && fedPayoff);
            // A deck built around a resource (2 payoffs, copies counted) or holding a per-card payoff of it keeps wanting more.
            HashSet<string> plans = table != null ? Synergy.PlanTags(whole!, wholeLinks, owned, id, PickReasons.PlanPayoffs) : [];
            if (table != null) plans.UnionWith(Synergy.PerCardTags(wholeLinks, owned, PickReasons.PerCardPayoffs));
            int fed = table != null ? Synergy.Feeders(table, item, held, PickReasons.Boost, PickReasons.NotALink) : -1;
            if (allSides >= 0) fed = allSides;
            if (stretched) fed = Math.Max(fed, PickReasons.FedSources);
            // A listed Block scaler whose Block waits on something the deck does not make, or barely makes, fills no Block
            // need (owner, 2026-12-06, Lullaby marked "strong pick for Block scaling" with 1 Melody card held: "I don't get
            // 12 block for free, I need the other cards to meet the condition and I don't have but 1"). A card with Block of
            // its own keeps the need.
            bool waitsOnDeck = !card.GainsBlock && !standsAlone && (unfed || (fed >= 0 && fed < PickReasons.FedSources));
            if (waitsOnDeck) needs = needs.Where(n => n != "block").ToList();
            // A payoff that wants Block scaling names the real makers first (Powers that keep adding Block: Stone Armor x4)
            // and the cards that use the Block (Body Slam), without the plain Block cards (owner, 2026-12-02, Barricade:
            // "Easy pick for barricade here with 4 stone armors, big block cards on top of that, and a body slam").
            if (table != null && links is { } bl && bl.Wants.FirstOrDefault(l => l.Tag == PickReasons.BlockScalingKey) is { } scaleLink)
            {
                List<string> real = Synergy.Makers(table, owned, new HashSet<string> { PickReasons.BlockScalingKey })
                    .Where(m => m.Id != id && (powerIds.Contains(m.Id) || alsoScales.Contains(m.Id)))
                    .Select(m => owned.Count(o => o.Id == m.Id) is var n and > 1 ? $"{m.Name} x{n}" : m.Name).ToList();
                if (real.Count > 0)
                    with = real.Concat(Synergy.Needing(table, owned, PickReasons.BlockScalingKey).Where(u => u.Id != id).Select(u => u.Name))
                        .Concat(with.Where(w => !scaleLink.Names.Contains(w))).Distinct().ToList();
            }
            // A multi-hit solve with no listed link still names the Strength makers it pairs with.
            IReadOnlyList<string> judgeWith = strengthFed && with.Count == 0
                ? strengthMakers.Select(m => m.Name).Distinct().ToList() : with;
            // Cho Chorus held and the card's only pairing: yellow while the deck after the pick has too few Wah/Ki cards.
            string? chorusShort = null;
            if (table != null && id != SolveLists.ChoChorus && needs.Count == 0 && with.Count == 1 &&
                cards.FirstOrDefault(c => c.Id == SolveLists.ChoChorus) is { } chorus && with[0] == chorus.Name)
            {
                int held1 = Synergy.FeederCards(table, chorus.Item, owned, PickReasons.Boost, PickReasons.NotALink) + 1;
                int want = SolveLists.ChorusFeeders(cards.Count + 1);
                if (held1 < want) chorusShort = string.Format(PickReasons.ChorusShortLine, want, held1);
            }
            // A card that gains Block, gains energy or draws does its job with nothing pairing with it.
            bool ownJob = card.GainsBlock || AddsEnergyOrDraw(card, solves) != null;
            // The pairing "enough" verdict and the lines of the rows that come back unmarked (PickReasons.BareWords).
            IReadOnlyList<int> supply = table != null ? Synergy.Supply(table, wholeLinks, owned) : [];
            bool pairEnough = table != null && PickReasons.Enough(supply, wholeLinks, plans);
            bool plentyMulti = solves?.PlentyMulti(id, deck, card.Rarity == "Common") ?? false;
            bool attackSurplus = solves?.AttackSurplus(id, card.Is("Attack"), deck, act, fedPayoff || plans.Count > 0) ?? false;
            int enoughCount = pairEnough ? supply.Min() : plentyMulti ? deck.Count(solves!.Cards(SolveLists.Multi).Contains) :
                attackSurplus ? deck.Count(solves!.Cards(SolveLists.Attack).Contains) : 0;
            bool starShort = table != null && Synergy.StarStarved(table, item, held, card.StarCost, SolveLists.StarsPerMaker);
            // What the "enough" count counted: the tag behind the smallest supply and the held cards it feeds (draft named line).
            string? enoughNamed = null;
            if (pairEnough && Synergy.FewestSupply(wholeLinks, supply) is { } fewest)
                enoughNamed = PickReasons.EnoughNamedWords(fewest.Link.Tag, fewest.Count, fewest.Link.Names);
            if (table != null && NamedTrace != null && wholeLinks != null && Synergy.FewestSupply(wholeLinks, supply) is { Count: > 0 } traced)
                NamedTrace[id] = PickReasons.EnoughNamedWords(traced.Link.Tag, traced.Count, traced.Link.Names);
            BareLines bare = PickReasons.BareWords(deck.Count(c => c == id), solves?.EnergySources(deck, relics) ?? 0, starShort, enoughCount, enoughNamed);
            string? leanLine = table != null && card.Has("Sly") && !PickReasons.Hungry.ContainsKey(id)
                ? PickReasons.SlyLeanWords(Synergy.MakerCount(table, item, sources, PickReasons.DiscardKey), cards.Count) : null;
            // An X-cost Attack with Chemical X held keeps its pairing green past act 1 (owner's hard rule, see ChemicalXFit).
            CardReasons judged = PickReasons.Detailed(PickReasons.LateActs(act,
                card.Is("Attack") && !ownJob && !strengthFed && !(card.CostsX && chemicalX != null),
                // Only once the deck holds an all-enemy card: with none, the need stands in every act (owner, 2026-12-06, dead to
                // the Decimillipede elite in act 2 with none: "If you don't have at least one AOE card, you're dead").
                (solves?.HoldsMulti(deck) ?? cards.Any(c => c.Is("Attack") && c.AllEnemies)) &&
                card.Is("Attack") && card.AllEnemies && !ownJob && !PickReasons.MultiHit(true, card.CostsX, card.Vars.GetValueOrDefault("HitCount"),
                    PickReasons.GrowsPerHpLoss(true, card.HasVar("CalculatedHits"), card.HasVar("Repeat"))), PickReasons.OwnJob(ownJob, PickReasons.NotLateYet(id, act, PickReasons.Judge(card.Name,
                judgeWith,
                needs,
                solves?.Covered(id, deck, relics) ?? false,
                // Without the lists nothing can be called too late.
                solves?.Listed(id) ?? true,
                card.CostsX || card.Cost >= 2,
                // Without the synergy file every card counts as one that could link, and none as speculative.
                table == null || Synergy.CanLink(table, item, PickReasons.NotALink),
                table == null ? 1 : act,
                unfed,
                needs.Count > 0 && needs.All(gap => SolveLists.Soft(gap, act, ascension, solves?.MultiHeld(deck) ?? 0,
                    SolveLists.AppliesWeakToAll(card.AllEnemies, card.HasVar("WeakPower")))),
                pairEnough || plentyMulti || attackSurplus,
                standsAlone ? -1 : fed,
                solves?.NoTarget(id, costlyAttacks, card.Cost, run.MaxEnergy, card.Vars.GetValueOrDefault("Energy"),
                    cards.Count(c => c.Is("Attack") && !c.CostsX && c.Cost == card.Vars.GetValueOrDefault("Energy"))) ?? false,
                solves?.CheapWithAttacks(id, act, attacks, deck.Count) ?? false,
                card.Is("Power") && deck.Contains(id) && !mythicSecond,
                xStarved,
                deck.Count(c => c == id) >= PickReasons.CopyLimit(id),
                table != null && Synergy.NoPayoff(table, item, PickReasons.ShivPayoffs(held), PickReasons.Shiv),
                PickReasons.LateCommon(card.Rarity == "Common", floor),
                PickReasons.FreePower(card.Is("Power"), card.Has("Sly"), fed),
                PickReasons.AllyBlock.Contains(id) || (run.PartySize <= 1 && PickReasons.OthersOnly.Contains(id)) ||
                table != null && (Synergy.StarStarved(table, item, held, card.StarCost, SolveLists.StarsPerMaker) ||
                    Synergy.FocusEarly(table, item, held, SolveLists.FocusCommitted) ||
                    Synergy.SadnessStarved(table, item, held, SolveLists.SadnessPayoffMakers) ||
                    (PickReasons.FocusLosers.Contains(id) &&
                     Synergy.OrbBuild(table, item, held, SolveLists.FocusCommitted))),
                table != null && Synergy.ForgeEarly(table, item, held, SolveLists.ForgeCommitted),
                id == PickReasons.VoidForm && costly > 0,
                PickReasons.Situational.Contains(id),
                deck.Contains(id),
                PickReasons.Gambles.Contains(id),
                thinLevel > 0 && PickReasons.Thinners.Contains(id), thinLevel > 1,
                PickReasons.AlwaysLine(id, costly, cards.Any(c => c.CostsX)),
                table != null && PickReasons.Hungry.TryGetValue(id, out var hungry)
                    ? PickReasons.HungryWords(id, Synergy.MakerCount(table, item, sources, hungry.Key)) : leanLine,
                PickReasons.EnoughBlockWords(card.GainsBlock, needs, blockCards, act),
                PickReasons.DoomWords(AppliesDoom(card), doomCards) ??
                PickReasons.CurseWords(solves?.OnList(SolveLists.Cleanse, id) ?? false, curseCards) ??
                PickReasons.FetchWords(solves?.OnList(SolveLists.Fetch, id) ?? false, wellBuilt) ??
                PickReasons.EngineWords(card.Is("Power") && !deck.Contains(id) && table != null && Synergy.MakesBesides(whole, item, _ => false) &&
                    !Synergy.UniversalOnly(table, item, PickReasons.Boost, PickReasons.UniversalTriggers, PickReasons.NotALink),
                    feedCards, cards.Count) ??
                SolveLists.OverWinnersWords((solves?.OnList("block", id) ?? false) && !waitsOnDeck,
                    actDamage?.Took, actDamage?.Winners ?? 0) ??
                (table != null
                    ? PickReasons.KindWords(id, Synergy.OrbKinds(table, item, sources, PickReasons.OrbKinds)) ??
                      PickReasons.SlotWords(id, Synergy.OrbCards(table, item, held), deck.Count(c => c == id)) : null),
                PickReasons.OrbSlots.Contains(id) ||
                (table != null && PickReasons.DoomAgain(
                    PickReasons.DoomWords(AppliesDoom(card), doomCards),
                    Synergy.MakesBesides(whole, item, k => PickReasons.DoomKey(k) || PickReasons.Boost(k) || PickReasons.NotALink.Contains(k)))),
                table != null
                    ? PickReasons.SlotPlentyWords(id, Synergy.OrbCards(table, item, held), deck.Count(c => c == id)) : null,
                PickReasons.UproarWords(id, act, costlyAttacks, deck.Count(c => c == PickReasons.Claw), deck.Count(c => c == PickReasons.Uproar)) ?? solves?.DrawWords(id, deck, relics),
                PickReasons.FewSummons(id, summonCards),
                PickReasons.EnergyWords(id, solves?.OnList("energy", id) ?? false, costly) ??
                    PickReasons.EarlyEnergyWords(id, act, deck.Contains(id)),
                // A strong energy card is green for the first copy only, as other strong cards are (owner, 2026-12-02: "Yes,
                // apply it"; winners hold two of most energy cards no more often than of other cards). A held one is yellow.
                (solves?.IsStrong(id) ?? false) && !deck.Contains(id),
                // Users read the table the file gave: "barely used" (exactly 1 user) is a negative verdict, and gating the card's own made tags
                // would drop its users to 0, which skips the verdict and lets a pairing mark the card (replay of 22,924 screens, 2026-12-08).
                table != null && !(id == PickReasons.ExpectAFight && expectAttacks >= PickReasons.ExpectCheapAttacks) ? Synergy.Users(run.Source ?? table, item, owned, PickReasons.Boost, PickReasons.NotALink) : -1,
                PickReasons.SummonEnergyWords(card.HasVar("Summon"), energyPerTurn),
                feedCardsForMark,
                cards.Count,
                doomDeck && table != null &&
                !Synergy.Touches(table, item, PickReasons.DoomKey) &&
                (Synergy.Touches(table, item, PickReasons.DamageScaling) ||
                 Synergy.Stacks(table, item, PickReasons.SelfStacking)),
                card.Is("Power") && deck.Contains(id) && solves?.OnList(SolveLists.SingleStack, id) == false,
                deck.Count(c => c == id),
                strengthFed, PickReasons.SituationalLines.GetValueOrDefault(id),
                PickReasons.FetchLittleWords(solves?.OnList(SolveLists.Fetch, id) ?? false, worthFetching, wellBuilt),
                fewCostly: PickReasons.CostlyWords(id, stampedeAttacks) ?? PickReasons.ExhaustWords(id, exhausters, exhaustOthers) ??
                    PickReasons.StrikeWords(id, nonBasicStrikes) ?? PickReasons.RageWords(id, cheapAttacks) ?? PickReasons.ExpectWords(id, expectAttacks) ??
                    PickReasons.ThrashWords(id, scalingAttacks),
                littleDraw: SolveLists.DrawCovered(relics) ? null : PickReasons.DrawWords(id, drawCards),
                copyCap: PickReasons.CopyCap(card.Name, id, deck.Count(c => c == id)) ?? PickReasons.WeakLate(card.Name, id, act) ??
                    PickReasons.AlreadyScales(card.Name, id, deck.Contains(PickReasons.Rupture)) ??
                    PickReasons.FewGoodBlock(card.Name, id, goodBlock),
                firstCopyLine: deck.Contains(id) ? null : PickReasons.FirstCopyLines.GetValueOrDefault(id),
                feedsPayoffs: table != null ? Synergy.PayoffsFed(table, item, owned, PickReasons.Boost, PickReasons.NotALink,
                    bid => cards.Any(c => c.Id == bid && c.Rarity == "Basic")) : 0,
                stackingLine: PickReasons.StackingLineOf(id),
                feedersNeeded: id == SolveLists.ChoChorus ? SolveLists.ChorusFeeders(cards.Count) : -1,
                chorusShort: chorusShort,
                fewCostlyCards: PickReasons.CostlyCardWords(id, costlyCards),
                arrowShare: PickReasons.ShareArrowWords(table != null && Synergy.Makers(table, [item], shootKeys).Count > 0,
                    otherShots, arrowHelp, deckMultiHit), power: card.Is("Power") && allSides < 0,
                secondCopyOk: act > PickReasons.SecondCopyWarnUntilAct && deck.Count(c => c == id) == 1, bare: bare,
                    allSidesUnfed: allSides == 0)))), strikes, curses, costly, cards.Count);
            // The rules' own "can't fuel it" verdict (too few Star makers, X-cost with nothing to pay for it) left the row unmarked:
            // the box never leads with it either, whatever the model rates it (owner, 2026-12-09, Royal Gamble and Child of the
            // Stars on a deck whose Stars all came from starters: "I have no stars yet").
            if ((starShort || xStarved) && !judged.Green && judged.State == PickState.Plain) judged = judged with { Starved = true };
            // A card at its own copy limit (advice file MaxCopies) gets the rules' too-many-copies verdict whatever else marked it: no mark,
            // the held count as the line, barred. Stacking scalers keep their rule.
            if (PickReasons.MaxCopies.TryGetValue(id, out int copyCap) && copyCap > 0 && deck.Count(c => c == id) >= copyCap &&
                !PickReasons.StackingScalers.Contains(id))
                return new CardReasons(card.Name, [], [], PickState.Plain, bare.Many) { ManyCopies = true };
            // Arrow balance (owner, 2026-12-10): a shooter that would put the deck's shooters above its freeing power gets no suggestion
            // (an unmarked row with the reason, barred); a freeing card offered while the shooters already exceed it is a guess, 2 bars at
            // most, never green. The Fool's rule only; copies the rules already limited keep their own verdict.
            if (run.Character == "FOOL" && !judged.ManyCopies && !judged.Starved)
            {
                PickReasons.ArrowBalance balance = PickReasons.ArrowBalanceOf(card.Shoot, PickReasons.ArrowFreeingCards.Contains(id),
                    arrowShooters, arrowFreeing, arrowHits);
                // Exception (owner, 2026-12-10): a shooter that fills the open all-enemy need (the solves "multi" list, from the game's
                // targeting and damage calls: only Rain Shot of the shooters) keeps its normal verdict; once the deck holds an
                // all-enemy card the need is closed and the rule applies again.
                if (balance == PickReasons.ArrowBalance.ShooterOver && !needs.Contains(SolveLists.Multi))
                    return new CardReasons(card.Name, [], [], PickState.Plain, PickReasons.ArrowBalanceWords(balance, arrowShooters)) { Keeps = true, ArrowOver = true };
                if (balance == PickReasons.ArrowBalance.FreeingNeeded)
                    return new CardReasons(card.Name, [], [], PickState.SoftNeed, PickReasons.ArrowBalanceWords(balance, arrowShooters)) { Keeps = true, Lean = true };
            }
            // Arrow caps (owner, 2026-12-06: "You CAN take arrow things and when you do you want to rotate them frequently, not
            // have a ton of it. You can't mitigate damage with them so they don't stand on their own like melodies do."):
            // an Arrow card the deck holds enough of gets an unmarked row with the cap line, and the model may only suggest it
            // at 2 bars. Exempt, judged as before: a card that fills an open all-enemy, Block or early damage need, and a
            // card that pays off Melody with 2 or more Melody makers held (Melodic Shot in a melody deck).
            bool fillsNeed = needs.Any(n => n == SolveLists.Multi || n == SolveLists.Attack || n == "block" || SolveLists.BlockNeed(n));
            bool melodicExempt = table != null && Synergy.ItemNeeds(table, item, PickReasons.MelodyKey) &&
                Synergy.MakerCount(table, item, owned, PickReasons.MelodyKey) >= PickReasons.MelodyMakersForShot;
            // Melody damage payoffs (owner, 2026-12-06, melody rules; draft): a third payoff the deck holds two of is capped the
            // same way, under the same exemptions. Melodic Shot is exempt from the arrow cap only, never from this one.
            if (!fillsNeed &&
                ((!melodicExempt ? PickReasons.ArrowCapWords(id, deck) : null) ?? PickReasons.MelodyPayoffCapWords(id, deck)) is { } capLine)
                return new CardReasons(card.Name, [], [], PickState.Plain, capLine) { Lean = true };
            // Marked as the one the model may only suggest at 2 bars (PickMarks.Compose).
            if (leanLine != null && judged.State == PickState.BarelyFed && judged.Detail == leanLine) return judged with { Lean = true };
            // Melody nudges, after the caps (M1, M2; draft): a Wah or Cho card offered to a Melody deck short of that side is never
            // too late, and one the rules left unmarked or too late turns yellow with the short line. Any green keeps its state.
            if (judged.State is PickState.Plain or PickState.TooLate &&
                PickReasons.MelodyShortWords(id, deck, deckBlockOpen, deckDamageOpen) is { } shortLine)
                return new CardReasons(card.Name, [], [], PickState.SoftNeed, shortLine) { Keeps = true };
            // It shows the soft row and line it gets as a first copy, 2 bars at most, never barred (CardJudge.Barred).
            if (mythicSecond && PickReasons.AlwaysLine(id, costly, cards.Any(c => c.CostsX)) is { } mythicLine)
                return new CardReasons(card.Name, [], [], PickState.AlwaysGood, mythicLine) { Lean = true };
            // One maker short of the stat bar and the energy rule fails too: a soft pick with the "only N" line, 2 bars at most.
            if (xSoft != null && deck.Count(c => c == id) < PickReasons.CopiesPlenty &&
                (judged.Green || judged.State is PickState.Plain or PickState.Speculative))
                return new CardReasons(card.Name, [], [], PickState.BarelyFed, xSoft) { Lean = true };
            // Deep Stretch left unmarked with enough Stretch held says why (DRAFT line); a row marked for any other reason keeps its own.
            if (stretchEnough && judged.State == PickState.Plain && judged.Detail == null)
            {
                List<string> givers = cards.Where(c => SolveLists.StretchGivers.Contains(c.Id)).Select(c => c.Name)
                    .Concat(run.Relics.Where(r => SolveLists.StretchGivers.Contains(r.Id)).Select(r => r.Name)).Distinct().ToList();
                if (PickReasons.StretchEnoughWords(givers) is { } stretchLine) return judged with { Detail = stretchLine };
            }
            return judged;
        }).ToList();
    }
}
