using System.Text.Json;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>
/// The cards that count toward a deck need (the "solves" part of the advice file, see <see cref="Advice"/>; the copy built into the .dll is data/advice.json): lasting damage, lasting Block,
/// card draw, and Stars for the Regent. A need is a count: an offered card fills it while the deck's cards from
/// that list (every copy) are under the need's target, in the acts the need is live. Relics count toward nothing,
/// the file's relic lists included: a relic supports strong cards, it doesn't replace them (owner, 2026-12-01),
/// so its only say is through a synergy link. Energy lists are kept in the file but energy is never a need for a card
/// (it counts toward no target); the one exception is <see cref="PickReasons.EnergyWords"/>: an energy card is yellow, a
/// strong one green, while the deck holds enough costly cards to spend it on. The file also grades the
/// listed items: "strong" ones, and "costly" cards that are held back once a strong card is owned (see
/// <see cref="Covered"/>). Frost cards count without checking for a free Orb slot. The optional "multi" list is the
/// attacks that hit every enemy: its target changes by act, and in act 1 below Ascension 8 the need is only a soft
/// one (<see cref="Soft"/>) while the deck already holds one (with none held it is a full need), unless the card applies Weak to every enemy (<see cref="AppliesWeakToAll"/>). The optional
/// "attack" list is the good early attacks: a need live in act 1 only, open
/// while the deck holds fewer than <see cref="EarlyAttackTarget"/> of them (cards only, no relics). It is not one of
/// <see cref="Gaps"/>, and a card on it only is not <see cref="Listed"/>. The optional "discount" list is the cards that
/// make a later Attack cheaper or free (see <see cref="NoTarget"/>), and the optional "attackCount" list the cards that
/// cost less for each Attack played (see <see cref="CheapWithAttacks"/>); neither is a need and neither makes a card
/// <see cref="Listed"/>. The numbers, lines and per-card lists beside it in this file (the properties that read
/// <see cref="Advice"/>) live in the advice file too, not in the code. No Godot or game code.
/// </summary>
public sealed class SolveLists
{
    /// <summary>The lists in the file, in the order their reasons are said.</summary>
    public static readonly IReadOnlyList<string> Gaps = ["damage", "block", "energy", "draw", "stars"];

    /// <summary>The lists that have relics.</summary>
    public static readonly IReadOnlyList<string> RelicGaps = ["damage", "block", "energy", "draw"];

    // Draft numbers, for the owner to approve: how many the deck holds before the need is met, and the acts
    // (1 to 3) it is live in. Energy has no row: it is never a need for a card.
    // Draw was 6 until the owner's run of 2026-12-01: with Backflip and two Acrobatics held, "I already have
    // multiple cards with card draw".
    private static Dictionary<string, (int Target, int FirstAct, int LastAct)> Needs => Advice.Needs("needs");

    /// <summary>The list of attacks that hit every enemy; a file may leave it out.</summary>
    public const string Multi = "multi";

    /// <summary>The Regent's Stars need (one of <see cref="Gaps"/>).</summary>
    public const string Stars = "stars";

    // Draft numbers from the four hard multi-enemy elites (owner, 2026-11-30): how many the deck holds before the
    // need is met in acts 1, 2 and 3.
    private static int[] MultiTarget => Advice.Ints("multiTarget");

    /// <summary>The list of good early attacks; a file may leave it out.</summary>
    public const string Attack = "attack";

    // Draft number, for the owner to approve: the deck stops needing early damage once it holds this many Attacks
    // beyond the starting ones, or non-Basic cards that put Doom or Poison on enemies (<see cref="CountsAsEarlyDamage"/>);
    // only a card on the attack list fills the need. The need is live in act 1 only.
    // Doom and Poison count (owner, 2026-12-02, Deathbringer, End of Days and Debilitate+ held, Reave marked "strong
    // pick for early damage": "Early game damage is satisfied I think so I don't want Reave").
    // Counting only attack-list cards missed orb and all-enemy damage (owner, 2026-12-01, Gunk Up and Hyperbeam
    // marked with Sow, 2 Cold Snap, Ball Lightning and Refract held: "I have enough early damage"; the run data
    // did not back the list count either: most act-1 decks hold under 3 and still beat the boss).
    // Every non-Basic Attack that applies Vulnerable is on the list (owner, 2026-12-02, on Wah Touch: "Yes to
    // vulnerable and good damage in act 1 and an enabler later"); later acts it counts through Vulnerable payoffs.
    public static int EarlyAttackTarget => Advice.Int("EarlyAttackTarget");

    /// <summary>True for a deck card that counts toward <see cref="EarlyAttackTarget"/>: not a Basic card, and an
    /// Attack or a card that puts Doom or Poison on enemies (<see cref="AppliesDoomOrPoison"/>).</summary>
    public static bool CountsAsEarlyDamage(bool basic, bool attack, bool doomOrPoison) =>
        !basic && (attack || doomOrPoison);

    /// <summary>True for a card with a Doom or Poison power var that targets enemies (any target but Self; in the game
    /// code every card with either var does).</summary>
    public static bool AppliesDoomOrPoison(bool hasDoomOrPoisonVar, bool targetsEnemies) =>
        hasDoomOrPoisonVar && targetsEnemies;

    /// <summary>True for a card that puts Doom on enemies: a Doom power var on a card that targets enemies, or the
    /// Countdown power var (Countdown is a Self-target Power whose power applies Doom to a random enemy each turn).
    /// Poison does not count.</summary>
    public static bool AppliesDoom(bool hasDoomVar, bool targetsEnemies, bool hasCountdownVar = false) =>
        (hasDoomVar && targetsEnemies) || hasCountdownVar;

    /// <summary>True for a card that applies Weak to every enemy: its target is all enemies and it carries a
    /// WeakPower power var (Deathbringer, Haze, Meteor Shower). Its multi-enemy need is never soft (owner, 2026-12-02).</summary>
    public static bool AppliesWeakToAll(bool targetsAllEnemies, bool hasWeakVar) => targetsAllEnemies && hasWeakVar;

    /// <summary>The list of cards that make a later Attack cheaper or free; a file may leave it out.</summary>
    public const string Discount = "discount";

    /// <summary>The list of cards that cost less for each Attack played; a file may leave it out.</summary>
    public const string AttackCount = "attackCount";

    /// <summary>The list of cards that pay out only when they land the kill (Fatal); a file may leave it out.</summary>
    public const string Kill = "kill";

    /// <summary>The "fetch" list: cards whose game code moves a card the player picks from the discard pile to the hand
    /// or onto the top of the draw pile (the advice file's "solves" part). Not a need list.</summary>
    public const string Fetch = "fetch";

    /// <summary>The "weaken" list: cards whose game code cuts what enemies deal, by Weak on enemies (WeakPower applied to the
    /// target or to every enemy) or by enemy Strength loss (a Strength-down power or a negative StrengthPower on enemies), the
    /// advice file's "solves" part. It can fill an open Block need (<see cref="CardJudge"/>) but is never a Block card: it does
    /// not count toward the deck's Block count, and it only helps while the enemy attacks. Not a need list.</summary>
    public const string Weaken = "weaken";

    /// <summary>The "cleanse" list: cards whose game code exhausts a card the player picks (the advice file's "solves" part). Not a need list.</summary>
    public const string Cleanse = "cleanse";

    /// <summary>The "singleStack" list: Power cards whose own power is single-instance in the game code
    /// (PowerStackType.Single), so a second copy adds nothing to it (the advice file's "solves" part). Not a need list.</summary>
    public const string SingleStack = "singleStack";

    /// <summary>The "strong" and "costly" lists: properties of a card, not jobs. Their rows in the job conditions are "follows".</summary>
    public const string Strong = "strong", Costly = "costly";

    /// <summary>The lists that are a job a card does when played; a card that loses every one of them to an unmet requirement
    /// loses its strong and costly marks too (<see cref="WithoutPairs"/>).</summary>
    private static readonly string[] JobLists = ["damage", "block", "energy", "draw", "stars", Multi, Attack, Discount, Kill, Weaken, Cleanse, Fetch];

    /// <summary>What grows an Attack's own hit, as the synergy file writes it. Poison and draw are left out: a
    /// Poison kill doesn't pay a Fatal card (owner, 2026-12-01, Hand of Greed paired with Haze and Snakebite).</summary>
    public static IReadOnlySet<string> HitGrowers => Advice.Set("HitGrowers");

    /// <summary>Doubles Attack damage on Weak enemies: it grows the hit, but the synergy file lists nothing it makes.</summary>
    public const string Tracking = "CARD.TRACKING";

    /// <summary>A card that pays out on the kill is offered: the names of the owned cards and relics that grow its
    /// own hit (<see cref="HitGrowers"/>, <see cref="Tracking"/>), which make the kill easier to land (owner,
    /// 2026-12-01). Empty for any other card.</summary>
    /// <param name="owned">The deck and relics.</param>
    /// <param name="table">The synergy file; null leaves only <see cref="Tracking"/>.</param>
    public IEnumerable<string> KillHelpers(string card, IReadOnlyList<SynergyItem> owned,
        System.Text.Json.Nodes.JsonObject? table)
    {
        if (!OnList(Kill, card)) return [];
        HashSet<string> makers = table == null ? [] : Synergy.Makers(table, owned, HitGrowers).Select(o => o.Id).ToHashSet();
        return owned.Where(o => o.Id != card && (makers.Contains(o.Id) || (!o.Relic && o.Id == Tracking)))
            .Select(o => o.Name).Distinct();
    }

    /// <summary>Damage is solved (owner, 2026-12-01: "forever scaling strength, strong single target attacks,
    /// multi-attack"): the deck holds a card that grows its damage, the act's count of multi-enemy cards and
    /// <see cref="EarlyAttackTarget"/> strong attacks. From then on a pairing alone no longer marks an offered
    /// Attack; cards that pay out on the kill are left alone. Draft rule, for the owner to approve.</summary>
    public bool DamageSolved(IReadOnlyCollection<string> deck, int act) =>
        deck.Any(Cards(Gaps[0]).Contains) &&
        deck.Count(Cards(Multi).Contains) >= MultiTarget[Math.Clamp(act, 1, 3) - 1] &&
        deck.Count(Cards(Attack).Contains) >= EarlyAttackTarget;

    /// <summary>True when the "block" need is still open for this deck: fewer than its target of Block-list cards in the acts it is live.</summary>
    public bool BlockGapOpen(int act, IReadOnlyCollection<string> deck) =>
        Needs.TryGetValue("block", out var need) && act >= need.FirstAct && act <= need.LastAct &&
        deck.Count(Cards("block").Contains) < need.Target;

    /// <summary>An offered Attack that a pairing should no longer mark, as <see cref="DamageSolved"/> sets out. A well-fed
    /// payoff (it needs what the deck makes, and <see cref="PickReasons.FeedersNeeded"/> or more deck cards make it) is
    /// exempt, like a Kill-list card; Attacks that only give things stay under the rule.</summary>
    /// <param name="fedPayoff">The Attack is a well-fed payoff.</param>
    public bool AttackSurplus(string card, bool isAttack, IReadOnlyCollection<string> deck, int act, bool fedPayoff = false) =>
        isAttack && !fedPayoff && !OnList(Kill, card) && DamageSolved(deck, act);

    // Draft number, for the owner to approve: an Attack of at least this base energy cost is worth a discount.
    public static int CostlyAttack => Advice.Int("CostlyAttack");

    // Draft number, for the owner to approve: the share of the deck's cards that must be Attacks for a card that
    // gets cheaper with Attacks to be worth a look.
    public static double AttackHeavy => Advice.Number("AttackHeavy");

    /// <summary>A discount card is offered and the deck holds no Attack costing <see cref="CostlyAttack"/> or more.</summary>
    /// <param name="costlyAttacks">How many of the deck's cards are Attacks of that cost.</param>
    /// <param name="cardCost">The offered card's own cost.</param>
    /// <param name="maxEnergy">The character's max energy.</param>
    /// <param name="discount">How much the offered card takes off ("Energy" var; 0 when it makes Attacks free outright).</param>
    /// <param name="discountedAttacks">How many of the deck's Attacks cost exactly <paramref name="discount"/>.</param>
    public bool NoTarget(string card, int costlyAttacks, int cardCost = 0, int maxEnergy = 0, int discount = 0,
        int discountedAttacks = 0)
    {
        if (!OnList(Discount, card)) return false;
        // Owner, 2026-12-02 (Expect a Fight, cost 3 of 3 energy): a card that takes a little off and itself costs all or
        // nearly all of the turn's energy only helps Attacks that then go free, those costing exactly the discount.
        if (discount > 0 && maxEnergy > 0 && cardCost >= maxEnergy - 1) return discountedAttacks == 0;
        return costlyAttacks == 0;
    }

    /// <summary>Act 1 only: a card that gets cheaper with Attacks, in a deck at least <see cref="AttackHeavy"/> Attacks.</summary>
    /// <param name="attacks">How many of the deck's cards are Attacks.</param>
    /// <param name="deckSize">How many cards the deck holds.</param>
    public bool CheapWithAttacks(string card, int act, int attacks, int deckSize) =>
        act == 1 && OnList(AttackCount, card) && deckSize > 0 && attacks >= AttackHeavy * deckSize;

    /// <summary>From this Ascension the act 1 elites punish a deck with no attack that hits every enemy.</summary>
    public static int HardAscension => Advice.Int("HardAscension");

    /// <summary>A need worth a look, not a strong pick: the multi-enemy one in act 1 below Ascension 8 while the deck
    /// already holds an all-enemy card (<paramref name="multiHeld"/> at least 1); with none held it is a full need at
    /// every Ascension (owner, 2026-12-07: "If you don't have at least one AOE card, you're dead"). A card that applies
    /// Weak to all enemies (<see cref="AppliesWeakToAll"/>) is always a full need.</summary>
    /// <param name="multiHeld">How many cards on the "multi" list the deck holds (<see cref="MultiHeld"/>).</param>
    public static bool Soft(string gap, int act, int ascension, int multiHeld, bool weakAll = false) =>
        gap == Multi && !weakAll && multiHeld >= 1 && act <= 1 && ascension < HardAscension;

    private readonly Dictionary<string, HashSet<string>> _cards;
    private readonly Dictionary<string, HashSet<string>> _relics;
    private readonly HashSet<string> _strong;
    private readonly HashSet<string> _costly;

    private SolveLists(Dictionary<string, HashSet<string>> cards, Dictionary<string, HashSet<string>> relics,
        HashSet<string> strong, HashSet<string> costly, JobConditions? conditions = null)
    {
        _cards = cards;
        _relics = relics;
        _strong = strong;
        _costly = costly;
        Conditions = conditions;
    }

    /// <summary>What each card needs before a list's job counts for it (<see cref="JobConditions"/>); null when the file has none.</summary>
    public JobConditions? Conditions { get; }

    /// <summary>Every list a card can be on, strong and costly included.</summary>
    public IEnumerable<string> CardListNames => _cards.Keys.Concat([Strong, Costly]);

    /// <summary>These lists with the card taken off each list named in <paramref name="unmet"/>: its job is not met by the deck
    /// (<see cref="JobGate"/>). A card left on none of the job lists loses its strong and costly marks too, as they were
    /// graded for the job. The relic lists and the conditions are kept.</summary>
    public SolveLists WithoutPairs(IReadOnlyCollection<(string Card, string List)> unmet)
    {
        if (unmet.Count == 0) return this;
        Dictionary<string, HashSet<string>> cards = _cards.ToDictionary(p => p.Key, p => new HashSet<string>(p.Value));
        foreach ((string card, string list) in unmet)
            if (cards.TryGetValue(list, out HashSet<string>? on)) on.Remove(card);
        HashSet<string> strong = new(_strong), costly = new(_costly);
        foreach (string card in unmet.Select(u => u.Card).Distinct())
            if (!JobLists.Any(l => cards.TryGetValue(l, out HashSet<string>? on) && on.Contains(card)))
            {
                strong.Remove(card);
                costly.Remove(card);
            }

        return new SolveLists(cards, _relics, strong, costly, Conditions);
    }

    public int Count(string gap) => _cards.TryGetValue(gap, out var cards) ? cards.Count : 0;

    public int RelicCount(string gap) => _relics.TryGetValue(gap, out var relics) ? relics.Count : 0;

    /// <summary>True when the relic is on this relic list ("energy", ...).</summary>
    public bool OnRelicList(string gap, string relic) => _relics.TryGetValue(gap, out var relics) && relics.Contains(relic);

    /// <summary>True when the card is on this list ("damage", "multi", ...), whether or not that need is open.</summary>
    public bool OnList(string gap, string card) => _cards.TryGetValue(gap, out var cards) && cards.Contains(card);

    /// <summary>An all-enemy attack deals its damage on its own, so it is never starved of what feeds it.</summary>
    public bool HitsAllAlone(string card, bool attack) => attack && OnList(Multi, card);

    // The plain-Block need (a Block card green while the deck held few added Block cards) was removed: owner approved
    // 2026-12-03 after run data (all characters, current card versions, Act 1 rewards offering Block and damage): run
    // wins after taking Block vs damage were level at 0 added Block (A0-7 28% vs 27%, A8+ 11% vs 10%) and damage did
    // as well or better from 1 on; Act 1 deaths were level before any strong damage card.

    /// <summary>The need a plain Block card fills while the deck holds few cards that gain Block; not a list in the file.</summary>
    public const string FewBlock = "fewBlock";

    /// <summary>The need a Block card fills while the player takes more damage than winners do; not a list in the
    /// file. In a card's needs it carries its two numbers (<see cref="HurtKey"/>).</summary>
    public const string Hurt = "hurt";

    /// <summary>The need a damage card fills while the player takes more damage than winners do over fights that
    /// also ran longer than theirs; not a list in the file. It carries its two numbers (<see cref="SlowKey"/>).</summary>
    public const string Slow = "slow";

    // Draft number, for the owner to approve (owner, 2026-12-01: "turns taking too long let monsters scale and do
    // more damage. Large incoming can signal weak damage as much as weak block. Turns need to be taken into account
    // to help figure out which"). Damage taken over fights that ran this much longer than winners' reads as weak
    // damage, and over shorter ones as weak Block. About 1 in 5 of the stretches that cost 1.25x ran 1.25x as long;
    // how often those runs won does not differ by length (31-35%), so the number only sorts them.
    public static double SlowRatio => Advice.Number("SlowRatio");

    /// <summary>True when the last fights took at least <see cref="SlowRatio"/> times the turns winners took.</summary>
    public static bool TakingLong(RecentFights? recent) =>
        recent is { WinTurns: > 0 } r && r.Turns >= r.WinTurns * SlowRatio;

    /// <summary>Weak Block: taking damage over fights no longer than winners'.</summary>
    public static bool WeakBlock(RecentFights? recent) => TakingDamage(recent) && !TakingLong(recent);

    /// <summary>Weak damage: taking damage over fights that ran long.</summary>
    public static bool WeakDamage(RecentFights? recent) => TakingDamage(recent) && TakingLong(recent);

    /// <summary>The list a card must be on to fill <see cref="Slow"/>.</summary>
    public const string DamageList = "damage";

    /// <summary>The need of a damage card offered to a player whose fights run long, with the two numbers its line says.</summary>
    public static string SlowKey(RecentFights recent) => $"{Slow}:{Math.Round(recent.Turns)}:{Math.Round(recent.WinTurns)}";

    // Numbers and line approved (owner, 2026-12-01: "OK with the block text"; floor 30: "we should be checking defense card
    // totals and damage taken to know that over the past 3 fights or so vs trend I guess"). The damage is read
    // against what winners took on those same fights, not the player's own average. Over 3 fights, runs win less
    // often the more they took against winners, steadily and with no clear step (act 2: 52% of runs won at
    // 0.75-1x, 44% at 1-1.25x, 38% at 1.25-1.5x, 29% at 1.5-2x); 1.25x and up is 4 in 10 of those stretches.
    public static int HurtFights => Advice.Int("HurtFights");
    public static double HurtRatio => Advice.Number("HurtRatio");

    /// <summary>True when the player took at least <see cref="HurtRatio"/> times what winners took over the last
    /// <see cref="HurtFights"/> fights; false with no fights to read.</summary>
    public static bool TakingDamage(RecentFights? recent) =>
        recent is { Winners: > 0 } r && r.Took >= r.Winners * HurtRatio;

    /// <summary>The need of a Block card offered to a player who is taking damage, with the two numbers its line says.</summary>
    public static string HurtKey(RecentFights recent) =>
        $"{Hurt}:{Math.Round(recent.Took)}:{Math.Round(recent.Winners)}";

    // Rule and line approved by the owner, 2026-12-02 ("I've taken enough damage that I think undeath might make sense
    // here"); +10 is the drafted cut-off. While the act's total damage taken (the "Act total" of the top-bar stats panel,
    // <see cref="Strength"/>) is this far above the winners' for the same fights, a block-list card is green even when
    // the deck holds enough Block cards. No ruler data for the act: the rule does not apply.
    public static int DamageOverWinners => Advice.Int("DamageOverWinners");
    public static string OverWinnersLine => Advice.Line("OverWinnersLine");

    /// <summary>The line of a block-list card while the act's damage taken is <see cref="DamageOverWinners"/> or more
    /// above the winners'; null when it is not, the card is not on the block list, or there is no reading.</summary>
    /// <param name="onBlockList">The offered card is on the block list.</param>
    /// <param name="took">The act's damage taken as the stats panel shows it; null with no reading.</param>
    /// <param name="winners">What winners took on the same fights.</param>
    public static string? OverWinnersWords(bool onBlockList, double? took, double winners)
    {
        if (!onBlockList || took is not { } t) return null;
        // Compared as the panel shows them: each rounded to a whole number.
        double excess = Math.Round(t, MidpointRounding.AwayFromZero) - Math.Round(winners, MidpointRounding.AwayFromZero);
        return excess >= DamageOverWinners ? string.Format(OverWinnersLine, excess) : null;
    }

    /// <summary>True for a need that keeps a late Common Block card from being called too late.</summary>
    public static bool BlockNeed(string need) =>
        need is FewBlock || need.StartsWith(Hurt + ":", StringComparison.Ordinal);

    /// <summary>True for the weak-damage need, which also keeps a late Common from being called too late.</summary>
    public static bool SlowNeed(string need) => need.StartsWith(Slow + ":", StringComparison.Ordinal);

    // Draft number, for the owner to approve (owner, 2026-12-01, act 3 with 5 Block cards in 28 after Pandora's Box:
    // "I had to transform all my strikes and defends so now I'm lacking block cards"): a card that gains Block fills
    // a need while the deck holds fewer than this many cards that gain Block, Basic ones included. A Silent starts
    // with 6.
    public static int BlockCardsTarget => Advice.Int("BlockCardsTarget");

    /// <summary>True for an offered card that gains Block while the deck holds fewer than
    /// <see cref="BlockCardsTarget"/> cards that gain Block.</summary>
    /// <param name="blockCards">Deck cards that gain Block (<see cref="CountsAsBlock"/>), the Basic ones included.</param>
    public static bool NeedsMoreBlock(bool gainsBlock, int blockCards) => gainsBlock && blockCards < BlockCardsTarget;

    /// <summary>True for a deck card that counts toward <see cref="BlockCardsTarget"/>: it gains Block and does not
    /// Exhaust, so it comes back each pass through the deck. Draft rule, for the owner to approve (owner, 2026-12-01,
    /// on Defends an Ancient made Exhaust: "that's not typical but certainly matters. If you finish fights fast
    /// enough, it shoulnd't matter as much"). Fight speed is not looked at.</summary>
    public static bool CountsAsBlock(bool gainsBlock, bool exhausts) => gainsBlock && !exhausts;

    /// <summary>The relic that adds 2 to every X.</summary>
    public const string ChemicalX = "RELIC.CHEMICAL_X";

    // Draft number, for the owner to approve (owner, 2026-12-01: X-cost cards "should only be candidates when you
    // have a lot of ways to generate X or have the chemical X relic"): "a lot" is this many energy cards and relics.
    public static int XEnergySources => Advice.Int("XEnergySources");

    /// <summary>Draft number, for the owner to approve: a Forge card stops being speculative once this many other
    /// owned cards and relics Forge or depend on the Sovereign Blade.</summary>
    public static int ForgeCommitted => Advice.Int("ForgeCommitted");

    /// <summary>Draft number, for the owner to approve: a Focus card that Exhausts gets no mark until this many
    /// owned cards and relics want Focus (<see cref="Synergy.FocusEarly"/>).</summary>
    public static int FocusCommitted => Advice.Int("FocusCommitted");

    /// <summary>Number approved by the owner (2026-12-02, "Yes, 3 is right"): a Sadness payoff (Anguish, All Is Well)
    /// gets no mark until this many owned cards and relics make Sadness (<see cref="Synergy.SadnessStarved"/>).</summary>
    public static int SadnessPayoffMakers => Advice.Int("SadnessPayoffMakers");

    /// <summary>Draft number, for the owner to approve: a Star-cost card needs one Star maker for every this many
    /// Stars it costs, and one more (6 Stars: 4 makers).</summary>
    public static int StarsPerMaker => Advice.Int("StarsPerMaker");

    /// <summary>An X-cost card offered to a deck without Chemical X and with fewer than
    /// <see cref="XEnergySources"/> cards and relics from the energy lists (one, for <see cref="XScaling"/>): it gets
    /// no mark.</summary>
    public bool XStarved(bool costsX, IEnumerable<string> deck, IEnumerable<string> relics, string card = "")
    {
        if (!costsX) return false;
        List<string> held = relics.ToList();
        if (held.Any(PickReasons.EnergyCarries.Contains)) return false;
        return !held.Contains(ChemicalX) && EnergySources(deck, held) < (XScaling.Contains(card) ? 1 : XEnergySources);
    }

    /// <summary>The deck's energy sources: every deck card on the energy list (copies counted) plus every held relic on the
    /// energy relic list. Energy relics still count here: this is how much energy the deck makes, not a need a relic fills.</summary>
    public int EnergySources(IEnumerable<string> deck, IEnumerable<string> relics) =>
        Held("energy", deck.ToList()) + (_relics.TryGetValue("energy", out var list) ? relics.Count(list.Contains) : 0);

    /// <summary>X-cost cards whose gain stays for the fight, so one energy card or relic is enough behind them
    /// (owner, 2026-12-01, Brace unmarked with Ki Whip in the deck: "Brace is a scaling option and I have some energy
    /// to flex it too" and "Ki whip already gives me energy so no matter what brace was wrong").</summary>
    public static IReadOnlySet<string> XScaling => Advice.Set("XScaling");

    // Rule and line approved by the owner (2026-12-01, "Yes, OK"; from a won run with two Compile Drivers and no
    // energy cards or relics: "My two compile drivers sat in my hand a lot. Lack of energy to leverage the card
    // draw"): a further card-draw card is yellow at most while the deck holds one already and nothing from the
    // energy lists.
    public static string DrawStarvedLine => Advice.Line("DrawStarvedLine");

    /// <summary>The line that keeps a card-draw card from green in a deck that already draws and makes no extra
    /// energy; null when it does not apply.</summary>
    public string? DrawWords(string card, IEnumerable<string> deck, IEnumerable<string> relics)
    {
        if (!OnList("draw", card)) return null;
        List<string> cards = deck.ToList();
        bool energy = Held("energy", cards) > 0 || (_relics.TryGetValue("energy", out var list) && relics.Any(list.Contains));
        return Held("draw", cards) > 0 && !energy ? DrawStarvedLine : null;
    }

    // Draft number, for the owner to approve (owner, 2026-12-01: a fourth multi-enemy Common "doesn't make sense").
    public static int MultiPlenty => Advice.Int("MultiPlenty");

    /// <summary>A Common multi-enemy card offered to a deck that already holds <see cref="MultiPlenty"/> multi-enemy
    /// cards: a pairing alone no longer marks it. Uncommon and Rare cards are left to the other rules.</summary>
    public bool PlentyMulti(string id, IEnumerable<string> deck, bool common) =>
        common && Cards(Multi).Contains(id) && deck.Count(Cards(Multi).Contains) >= MultiPlenty;

    public IReadOnlySet<string> Cards(string gap) => gap == Strong ? _strong : gap == Costly ? _costly :
        _cards.TryGetValue(gap, out var cards) ? cards : new HashSet<string>();

    /// <summary>True when the card is graded strong in the file.</summary>
    public bool IsStrong(string card) => _strong.Contains(card);

    public int StrongCount => _strong.Count;

    public int CostlyCount => _costly.Count;

    /// <summary>The lists in a "solves" object (the part of the advice file that was data/solves.json); null when the
    /// bytes aren't a version 2 file with every list.</summary>
    public static SolveLists? Parse(byte[]? json)
    {
        if (json == null) return null;
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            if (!root.TryGetProperty("v", out JsonElement v) || v.GetInt32() != 2) return null;
            static HashSet<string> Ids(JsonElement list) => list.EnumerateArray().Select(e => e.GetString()!).ToHashSet();
            Dictionary<string, HashSet<string>> cards = [], relics = [];
            foreach (string gap in Gaps) cards[gap] = Ids(root.GetProperty(gap));
            cards[Multi] = root.TryGetProperty(Multi, out JsonElement multi) ? Ids(multi) : [];
            cards[Attack] = root.TryGetProperty(Attack, out JsonElement attack) ? Ids(attack) : [];
            cards[Discount] = root.TryGetProperty(Discount, out JsonElement discount) ? Ids(discount) : [];
            cards[AttackCount] = root.TryGetProperty(AttackCount, out JsonElement count) ? Ids(count) : [];
            cards[Kill] = root.TryGetProperty(Kill, out JsonElement kill) ? Ids(kill) : [];
            cards[Fetch] = root.TryGetProperty(Fetch, out JsonElement fetch) ? Ids(fetch) : [];
            cards[Weaken] = root.TryGetProperty(Weaken, out JsonElement weaken) ? Ids(weaken) : [];
            cards[Cleanse] = root.TryGetProperty(Cleanse, out JsonElement cleanse) ? Ids(cleanse) : [];
            cards[SingleStack] = root.TryGetProperty(SingleStack, out JsonElement single) ? Ids(single) : [];
            foreach (string gap in RelicGaps) relics[gap] = Ids(root.GetProperty("relics").GetProperty(gap));
            return new SolveLists(cards, relics, Ids(root.GetProperty("strong")), Ids(root.GetProperty("costly")),
                JobConditions.Parse(root));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException)
        {
            return null;
        }
    }

    /// <summary>Cho Ki gains Block and re-applies the Stretch the player already had (ChoKi.cs): the payoff of the
    /// Stretch cards, not a source. It fills the Block need only when the deck or relics already give Stretch
    /// (owner, 2026-12-02: "Yes, gate Cho Ki"; "Stays green when you have stretch"; the Stretch cards are "a bit
    /// of a weird input vs payoff").</summary>
    public const string ChoKi = "CARD.CHO_KI";

    /// <summary>Cho Chorus gains 14 Block for 3 energy and plays every "Wah" and "Ki" card in the hand. Its own Block
    /// fills no Block need, and its pairing green needs <see cref="ChorusFeeders"/> Wah/Ki cards in the deck.</summary>
    public const string ChoChorus = "CARD.CHO_CHORUS";

    // Draft number, owner OK'd (owner, 2026-12-03, on Cho Chorus green with Cho Ki and Wah Sweep+ in a 15-card deck:
    // "This card is inefficient when I don't have enough wah and ki cards to justify the energy value for the block I'm
    // getting."): enough Wah/Ki cards that on average one sits in hand beside it, ceil((deckSize - 1) / 4).
    /// <summary>Wah/Ki cards Cho Chorus needs in the deck before its pairing is green.</summary>
    public static int ChorusFeeders(int deckSize) => Math.Max(1, (deckSize + 2) / 4);

    /// <summary>What gives the player Stretch (PowerCmd.Apply&lt;StretchPower&gt; in the game's code).</summary>
    public static HashSet<string> StretchGivers => Advice.Set("StretchGivers");

    /// <summary>Held Stretch givers (cards, every copy, and relics) at which a <see cref="PickReasons.StretchSurplus"/> card fills no Block
    /// need (owner, 2026-12-07: "Why deep stretch when I already have hidden roots AND bounce?"; provisional).</summary>
    public static int StretchGiversEnough => Advice.Int("StretchGiversEnough");

    /// <summary>True when the deck and relics already hold <see cref="StretchGiversEnough"/> or more Stretch givers.</summary>
    public static bool StretchEnough(IEnumerable<string> deck, IEnumerable<string> relics) =>
        deck.Concat(relics).Count(StretchGivers.Contains) >= StretchGiversEnough;

    /// <summary>True when a held card or relic gives the player Stretch.</summary>
    public static bool GivesStretch(IEnumerable<string> deck, IEnumerable<string> relics) =>
        deck.Concat(relics).Any(StretchGivers.Contains);

    /// <summary>Unceasing Top draws a card whenever the hand empties (AfterHandEmptied in UnceasingTop.cs), so the deck
    /// needs no more card draw: the one relic that closes a need on its own, against the rule in <see cref="Covered"/>
    /// (owner, 2026-12-02: "With unceasing top you don't need more card draw").</summary>
    public const string UnceasingTop = "RELIC.UNCEASING_TOP";

    /// <summary>True when a held relic gives all the card draw the deck needs.</summary>
    public static bool DrawCovered(IEnumerable<string> relics) => relics.Contains(UnceasingTop);

    /// <summary>True when the card is on a need list (energy too), whether or not that need is open.</summary>
    public bool Listed(string card) => _cards.Any(list => list.Key is not (Attack or Discount or AttackCount or Kill or Fetch or Cleanse or SingleStack or Weaken) && list.Value.Contains(card));

    /// <summary>The needs this card would fill for this deck in this act.</summary>
    /// <param name="character">"REGENT" or "CHARACTER.REGENT". Stars are only the Regent's.</param>
    /// <param name="act">1 to 3.</param>
    /// <param name="deck">Every card, copies included.</param>
    /// <param name="relics">Don't count toward a target; read only for a Stretch source (<see cref="ChoKi"/>).</param>
    /// <param name="starShort">The deck is short on Stars for its Star-cost cards (<see cref="Synergy.StarShort"/>):
    /// the Stars need stays open past its target.</param>
    /// <param name="addedAttacks">The deck's early damage cards beyond the Basic ones (<see cref="CountsAsEarlyDamage"/>);
    /// below 0 when card types are unknown, and then the attack-list cards held are counted.</param>
    public IReadOnlyList<string> Solved(string character, string card, int act, IEnumerable<string> deck,
        IEnumerable<string> relics, bool starShort = false, int addedAttacks = -1)
    {
        List<string> cards = deck.ToList();
        bool regent = character == "REGENT" || character.EndsWith(".REGENT", StringComparison.Ordinal);
        List<string> open = Gaps.Where(gap => Needs.TryGetValue(gap, out var need) && (gap != "stars" || regent) &&
                                 _cards[gap].Contains(card) && act >= need.FirstAct && act <= need.LastAct &&
                                 (Held(gap, cards) < need.Target || (gap == "stars" && starShort)))
            .ToList();
        if (card == ChoKi && !GivesStretch(cards, relics)) open.Remove("block");
        // Cho Chorus's own Block fills no Block need (owner, 2026-12-03).
        if (card == ChoChorus) open.Remove("block");
        // Deep Stretch with enough Stretch already held fills no Block need (owner, 2026-12-07).
        if (PickReasons.StretchSurplus.Contains(card) && StretchEnough(cards, relics)) open.Remove("block");
        if (DrawCovered(relics)) open.Remove("draw");
        if (_cards[Multi].Contains(card) && Held(Multi, cards) < MultiTarget[Math.Clamp(act, 1, 3) - 1])
            open.Add(Multi);
        if (act == 1 && _cards[Attack].Contains(card) &&
            (addedAttacks >= 0 ? addedAttacks : cards.Count(_cards[Attack].Contains)) < EarlyAttackTarget)
            open.Add(Attack);
        return open;
    }

    /// <summary>
    /// True for a costly card when, for every list it is on, the deck already holds a strong card from that list:
    /// the card then gets no suggestion at all. A relic never holds a card back, a strong one included: it helps
    /// the deck with the problem, it doesn't do the job for it (owner, 2026-12-01: Kunai adds Block 1 at a time).
    /// </summary>
    /// <param name="relics">Not used.</param>
    public bool Covered(string card, IEnumerable<string> deck, IEnumerable<string> relics)
    {
        if (!_costly.Contains(card)) return false;
        List<string> cards = deck.ToList();
        List<string> on = Gaps.Append(Multi).Where(gap => _cards[gap].Contains(card)).ToList();
        return on.Count > 0 && on.All(gap => cards.Any(c => _strong.Contains(c) && _cards[gap].Contains(c)));
    }

    private int Held(string gap, List<string> deck) => deck.Count(_cards[gap].Contains);

    /// <summary>How many cards on the all-enemy list the deck holds (copies counted).</summary>
    public int MultiHeld(IEnumerable<string> deck) => Held(Multi, deck.ToList());

    /// <summary>True when the deck holds a card on the all-enemy list.</summary>
    public bool HoldsMulti(IEnumerable<string> deck) => deck.Any(_cards[Multi].Contains);
}

/// <summary>What the suggestions say about an offered card; the outline drawn on it follows from this.</summary>
public enum PickState
{
    /// <summary>Nothing to say.</summary>
    Plain,
    /// <summary>Fills a deck need that is live this act (green).</summary>
    Need,
    /// <summary>Links with a card or relic the player owns (green).</summary>
    PaysOff,
    /// <summary>Costs 2 or more, could link, and nothing owned pairs with it; said from act 2 (yellow).</summary>
    Speculative,
    /// <summary>On a live need list, but it needs a resource nothing in the deck makes yet; any act (yellow).</summary>
    Unfed,
    /// <summary>Fills only a soft need (<see cref="SolveLists.Soft"/>) and links with nothing owned (yellow).</summary>
    SoftNeed,
    /// <summary>Act 2 or 3, can't link with anything and is on no need list; or a late Common that only fills a need (red).</summary>
    TooLate,
    /// <summary>Only 1 deck card or relic makes what it depends on (<see cref="PickReasons.FedSources"/>); yellow.</summary>
    BarelyFed,
    /// <summary>Makes a later Attack cheaper and the deck holds no costly Attack; any act (yellow).</summary>
    NoTarget,
    /// <summary>Needs nothing itself and what it makes is used by only 1 deck card (<see cref="PickReasons.UsersEnough"/>):
    /// a play spent on a card with a single payoff is speculative; overrides a need or pairing green (yellow).</summary>
    BarelyUsed,
    /// <summary>Act 1, gets cheaper with Attacks and the deck is mostly Attacks; otherwise plain (yellow).</summary>
    AttackCheap,
    /// <summary>Void Form with no other reason to take it: free plays against a whole turn to play it (yellow).</summary>
    FreePlays,
    /// <summary>Would be green, but it only works under a play condition (yellow).</summary>
    Situational,
    /// <summary>Would be green, but the deck already holds a copy (yellow).</summary>
    SecondCopy,
    /// <summary>Reanimate, with too few Summon cards in the deck to feed it (<see cref="PickReasons.FewSummons"/>; yellow).</summary>
    FewSummons,
    /// <summary>A Summon card nothing else marks, offered to a deck with the energy per turn to play another
    /// (<see cref="PickReasons.EnergyPerTurnForSummon"/>; yellow).</summary>
    SummonEnergy,
    /// <summary>A synergy payoff fed by fewer deck cards than <see cref="PickReasons.FeedersNeeded"/> asks (yellow).</summary>
    FewFeeders,
    /// <summary>An owned Power that stacks its amount, with enough feeders behind it for another copy (yellow).</summary>
    StacksPower,
    /// <summary>In a Doom deck, a card whose green comes from another damage-scaling plan (yellow).</summary>
    OtherScaling,
    /// <summary>A gamble at any point of the run, never too late (yellow).</summary>
    Gamble,
    /// <summary>Nothing else marks it, but it turns a weak card the deck still holds into a better one (yellow).</summary>
    Thin,
    /// <summary>Worth a look in any deck, when nothing else marks it green (<see cref="PickReasons.AlwaysGood"/>; yellow).</summary>
    AlwaysGood,
    /// <summary>A card that gains Block, offered to a deck that holds enough of them: a line in the tip, no mark.</summary>
    EnoughBlock,
    /// <summary>A card that wants costly Attacks, offered to a deck with too few: a line in the tip, no mark
    /// (<see cref="PickReasons.CostlyWords"/>).</summary>
    FewCostly,
    /// <summary>A card the deck feeds well by a count of its own (<see cref="PickReasons.KindWords"/>), at any
    /// point of the run (green).</summary>
    Strong,
    /// <summary>A thinning card for a deck with plenty to thin away: a strong recommendation (green).</summary>
    ThinStrong,
    /// <summary>The pick model's sure pick, for a character whose sure picks have proved right (<see cref="PickMarks"/>;
    /// green). Its line, if any, is the rule's, kept in <see cref="CardReasons.Detail"/>.</summary>
    Data,
}

/// <summary>Why an offered card might be picked: the deck's cards and relics it links with, and the needs it fills.</summary>
public sealed record CardReasons(string Name, IReadOnlyList<string> With, IReadOnlyList<string> Solves,
    PickState State = PickState.Plain, string? Detail = null)
{
    /// <summary>The pick model may suggest this card at 2 bars, never 3, and it is not barred. Set for a Sly card in a deck
    /// with too few discard sources (<see cref="PickReasons.SlyLeanWords"/>) and for a capped Arrow card
    /// (<see cref="PickReasons.ArrowCapWords"/>, a Plain row with its cap line as the Detail).</summary>
    public bool Lean { get; init; }

    /// <summary>A rule's own line that the solved-deck line never replaces (<see cref="PickReasons.MelodyShortWords"/>).</summary>
    public bool Keeps { get; init; }

    /// <summary>The rules' "too many copies" verdict (<see cref="PickReasons.CopyLimit"/>: the deck already holds as many copies as the
    /// card may have): an unmarked row, its line the held count (<see cref="PickReasons.ManyCopiesLine"/>) when there is one. A structured
    /// flag, so <see cref="CardJudge.Barred"/> never reads the displayed text.</summary>
    public bool ManyCopies { get; init; }

    /// <summary>The rules' "can't fuel it" verdict on an unmarked row: too few Star makers (<see cref="Synergy.StarStarved"/>) or an
    /// X-cost card with nothing to pay for it. Barred like <see cref="ManyCopies"/> (<see cref="CardJudge.BarredWhy"/>), read as a flag,
    /// never from the displayed text.</summary>
    public bool Starved { get; init; }

    /// <summary>The Arrow balance verdict on an offered shooter (<see cref="PickReasons.ArrowBalance.ShooterOver"/>): an unmarked row with
    /// the reason as its line, barred (<see cref="CardJudge.BarredWhy"/>) so the box never leads with it.</summary>
    public bool ArrowOver { get; init; }

    /// <summary>The held relic's id when the row is green with an owner-rule relic pairing in it (<see cref="PickReasons.RelicFit"/>,
    /// <see cref="PickReasons.ChemicalXFit"/>); null otherwise. Such a card may lead the suggestion at 2 bars (<see cref="PickMarks.Compose"/>).</summary>
    public string? RelicPair { get; init; }

    public int Count => With.Count + Solves.Count;

    public bool Green => State is PickState.Need or PickState.PaysOff or PickState.ThinStrong or PickState.Strong or PickState.Data;
}

/// <summary>The lines of the rows that come back unmarked: "I'd like to have a reason why or why not" (owner, 2026-12-06, on rows that
/// said nothing). Each is null when it does not apply or its line is missing. See <see cref="PickReasons.BareWords"/>.</summary>
public sealed record BareLines(string? Many = null, string? X = null, string? Star = null, string? Owned = null, string? Enough = null,
    string? EnoughNamed = null);

/// <summary>The card suggestions: each offered card's state, and the words of the tip. The rules are code; the
/// per-card lists, lines and numbers they use are read from the advice file (<see cref="Advice"/>), so a card-level
/// correction needs no new mod version. A few card ids and synergy keys stay in the rules where the rule is about that
/// one card.</summary>
public static class PickReasons
{
    /// <summary>Things nearly every deck has, so sharing one is no reason to pick a card.</summary>
    public static IReadOnlySet<string> NotALink => Advice.Set("NotALink");

    /// <summary>
    /// Things a card is better with but works without (Strength, Focus, orb slots), so lacking them never makes a
    /// card <see cref="PickState.Unfed"/>. Every other key is a resource the card depends on. "aim" and "impale" are
    /// here because every Fool deck starts with both: Song Bow gives Aim, and the starting Foolish Shot lodges an
    /// Arrow that stays until 3 attacks or a card removes it (owner, 2026-12-01, Quick Shot "only 1 card in your deck
    /// feeds it": "Yes, fix aim"; "We can assume even on a base deck that it's likely we have an arrow lodged"). They
    /// still link cards (owner, 2026-12-01: "I have nail brace and showoff which all synergize with arrows which
    /// quiver gives me").
    /// </summary>
    public static bool Boost(string key) =>
        key is "power:Strength" or "power:Dexterity" or "power:Focus" or "power:Vulnerable" or "power:Weak" or "aim"
            or "impale" ||
        key.EndsWith(" focus", StringComparison.Ordinal) || key.EndsWith(" slots", StringComparison.Ordinal) ||
        key.EndsWith(" evoke", StringComparison.Ordinal) || key.EndsWith(" passive", StringComparison.Ordinal);

    private const int MaxNames = 3;

    // Draft wording, for the owner to approve.
    public static string TipTitle => Advice.Line("TipTitle");
    public static string Nothing => Advice.Line("Nothing");
    public static string SpeculativeLine => Advice.Line("SpeculativeLine");
    public static string UnfedLine => Advice.Line("UnfedLine");
    /// <summary>From this act an unfed card is too late.</summary>
    public static int UnfedLateAct => Advice.Int("UnfedLateAct");
    public static string SoftLine => Advice.Line("SoftLine");
    // Line given by the owner, 2026-12-02. The number is a draft, for the owner to approve: Reanimate is yellow while
    // the deck holds fewer than this many non-Basic cards that Summon (a SummonVar).
    public static string FewSummonsLine => Advice.Line("FewSummonsLine");
    // Draft rule and line, for the owner to approve (owner, 2026-12-02, Necrobinder act 2 holding Deathbringer, End of
    // Days, No Escape, Scourge and Delay, Countdown and Scourge offered): with this many non-Basic Doom cards held, an
    // offered card that applies Doom is green. It outranks the yellows and too-late of the other rules, because a
    // Doom card is what a Doom deck wants.
    public static int DoomDeckCards => Advice.Int("DoomDeckCards");
    public static string DoomLine => Advice.Line("DoomLine");

    // Draft rule and line, for the owner to approve (owner, 2026-12-02): a fetch card (SolveLists.Fetch) is green once
    // the deck holds a card worth fetching that it builds up with real scaling (see FetchLittleLine below): non-Basic
    // payoffs that do not Exhaust. Like the Doom rule it is a green line (a Strong state), so it outranks the yellows
    // and too-late of the other rules.
    // Judgement call: one built-up target is enough (owner: "body slam when you have barricade or large block per turn
    // would make more sense"), since real scaling is rare; it was 2 targets when any feeder counted.
    public static int FetchTargets => Advice.Int("FetchTargets");
    public static string FetchLine => Advice.Line("FetchLine");

    /// <summary>The green line of a fetch card offered to a deck holding <see cref="FetchTargets"/> or more cards worth
    /// fetching that it builds up (built up); null otherwise. Names up to <see cref="MaxNames"/> of them,
    /// then "+n", as the pairing line does.</summary>
    /// <param name="fetch">The offered card is on the fetch list.</param>
    /// <param name="worth">Names of the distinct deck cards worth fetching and built up .</param>
    public static string? FetchWords(bool fetch, IReadOnlyList<string> worth) =>
        fetch && worth.Count >= FetchTargets ? string.Format(FetchLine, FetchNames(worth)) : null;

    // Rule and line approved by the owner, 2026-12-03 ("Wording is OK"; Quick Shot offered with Foolish Shot held: "I think it
    // should be yellow because it's conditional and speculative you'll play enough strikes to be able to play both sets of
    // arrows without multi-hit or dislodge."). The Fool has one Arrow per fight; a Shoot card lodges it in an enemy and it
    // returns after 3 hits on that enemy, its death, or a card that dislodges or adds Arrows. So a second Shoot card in a
    // deck with no Arrow help and no multi-hit Attack competes for the same Arrow: yellow, over green and no mark.
    public static string ShareArrowLine => Advice.Line("ShareArrowLine");
    public const string ShootKey = "shots";
    public static HashSet<string> ArrowHelpKeys => Advice.Set("ArrowHelpKeys");

    /// <summary>The yellow line of a Shoot card offered to a deck that already holds other Shoot cards, with no card or relic
    /// that makes Arrows or dislodges, and no multi-hit Attack; null otherwise.</summary>
    /// <param name="shoot">The offered card makes <see cref="ShootKey"/>.</param>
    /// <param name="otherShots">Names of the distinct deck cards that make it.</param>
    /// <param name="arrowHelp">An owned card or relic makes Arrows or dislodges.</param>
    /// <param name="multiHit">The deck holds a multi-hit Attack (<see cref="MultiHit"/>).</param>
    public static string? ShareArrowWords(bool shoot, IReadOnlyList<string> otherShots, bool arrowHelp, bool multiHit) =>
        shoot && otherShots.Count > 0 && !arrowHelp && !multiHit ? string.Format(ShareArrowLine, FetchNames(otherShots)) : null;

    // Arrow balance (owner-approved rule, 2026-12-10, "Arrow balance"; the two lines are DRAFT wording awaiting the owner). Every
    // shooter (a card with the game's CardTag.Shoot) wants the Fool's one Arrow, and only some cards free it again: Recall, Uproot,
    // Wrest and Quiver count 1 each (ArrowFreeingCards), every hit of every non-shooter Attack counts 1 per ArrowHitsPerFree (3: the
    // Arrow returns after 3 hits on an enemy; a Strike is 1 hit, a multi-hit card its HitCount). Even is fine; a shooter whose pick
    // would put the deck's shooters above the freeing power gets no suggestion, and when the deck already holds more shooters than that,
    // an offered freeing card gets a guess mark (2 bars at most, never green). Compared as whole numbers (shooters * per-free vs
    // freeing cards * per-free + hits), so a third is never rounded.
    public static HashSet<string> ArrowFreeingCards => Advice.Set("ArrowFreeingCards");

    /// <summary>What the Arrow balance says about one offered card.</summary>
    public enum ArrowBalance { None, ShooterOver, FreeingNeeded }

    /// <summary>The Arrow balance verdict: <see cref="ArrowBalance.ShooterOver"/> for an offered shooter whose pick would make the deck's
    /// shooters exceed its freeing power; <see cref="ArrowBalance.FreeingNeeded"/> for an offered freeing card while the deck's shooters
    /// already exceed it; else none. A missing or non-positive ArrowHitsPerFree turns the rule off.</summary>
    /// <param name="shooters">Shooters held (copies each).</param>
    /// <param name="freeingCards">Held Recall, Uproot, Wrest and Quiver (copies each).</param>
    /// <param name="hits">Total hits of every held non-shooter Attack.</param>
    public static ArrowBalance ArrowBalanceOf(bool offeredShooter, bool offeredFreeing, int shooters, int freeingCards, int hits)
    {
        int per = Advice.Int("ArrowHitsPerFree");
        if (per <= 0) return ArrowBalance.None;
        int freeing = freeingCards * per + hits;
        if (offeredShooter && (shooters + 1) * per > freeing) return ArrowBalance.ShooterOver;
        if (offeredFreeing && shooters * per > freeing) return ArrowBalance.FreeingNeeded;
        return ArrowBalance.None;
    }

    /// <summary>The line of an Arrow balance verdict (<paramref name="shooters"/> held; one more for an offered shooter); null for none.</summary>
    public static string? ArrowBalanceWords(ArrowBalance verdict, int shooters) => verdict switch
    {
        ArrowBalance.ShooterOver => string.Format(Advice.Line("ArrowBalanceShooterLine"), shooters + 1),
        ArrowBalance.FreeingNeeded => string.Format(Advice.Line("ArrowBalanceFreeingLine"), shooters),
        _ => null,
    };

    private static string FetchNames(IReadOnlyList<string> names) =>
        string.Join(", ", names.Take(MaxNames)) + (names.Count > MaxNames ? $" +{names.Count - MaxNames}" : "");

    // Draft wording, for the owner to approve (owner, 2026-12-02, Headbutt on floor 18 with Body Slam and Perfected
    // Strike in the deck): "Headbutt should be yellow here because the things we're pulling back aren't hyper-scaled
    // options. i.e. body slam when you have barricade or large block per turn would make more sense but perfected strike
    // is expensive to pull back for little buildup cards in the deck." And: "Real scaling only." A fetch card is green only
    // for targets with real scaling behind them: a Power (card type) that gives what the target depends on (Crimson
    // Mantle, Feel No Pain, Stone Armor for Body Slam's block scaling), or Barricade. Plain Block cards, and Strikes for
    // Perfected Strike, are no buildup. This replaces the earlier count of non-Basic feeders (FetchExtraFeeders).
    public const string Barricade = "CARD.BARRICADE";
    public static string FetchLittleLine => Advice.Line("FetchLittleLine");

    /// <summary>The yellow line of a fetch card offered to a deck that holds payoffs to bring back, but fewer than
    /// <see cref="FetchTargets"/> of them with real scaling; null otherwise (then <see cref="FetchWords"/> or nothing).</summary>
    /// <param name="worth">Names of all the distinct payoffs worth fetching.</param>
    /// <param name="built">Names of those the deck builds up with real scaling (<see cref="Synergy.ScalingCards"/>).</param>
    public static string? FetchLittleWords(bool fetch, IReadOnlyList<string> worth, IReadOnlyList<string> built) =>
        fetch && worth.Count > 0 && built.Count < FetchTargets ? string.Format(FetchLittleLine, FetchNames(worth)) : null;

    /// <summary>A card worth fetching: non-Basic payoffs (<see cref="Synergy.IsPayoff"/>) that do not Exhaust and are not
    /// Powers (owner, 2026-12-02: a played Power leaves combat, so it never sits in the discard pile to be brought back).</summary>
    public static bool WorthFetching(bool basic, bool exhaust, bool payoff, bool power = false) =>
        !basic && !exhaust && !power && payoff;

    // Draft line, for the owner to approve (owner, 2026-12-02, Vicious at floor 45: "a power that can give you 2 draw per
    // vulnerable card you play when upgraded. I consider it very strong in a vulnerable deck"): an engine Power, one that
    // gives something and depends on something the deck makes, is a strong pick once FeedersNeeded deck cards make it.
    public static string EngineLine => Advice.Line("EngineLine");

    /// <summary>The green line of an engine Power (a Power that makes something and depends on something real, boosts
    /// aside except Vulnerable) offered to a deck with <see cref="FeedersNeeded"/> or more cards making what it depends
    /// on; null otherwise.</summary>
    /// <param name="engine">The card is a Power that makes something and depends on something.</param>
    /// <param name="feederCards">Distinct deck cards making what it depends on (<see cref="Synergy.FeederCards"/>).</param>
    public static string? EngineWords(bool engine, int feederCards, int deckSize) =>
        engine && feederCards >= FeedersNeeded(deckSize) ? string.Format(EngineLine, feederCards) : null;

    // Draft rule and line, for the owner to approve (owner, 2026-12-02, Necrobinder with 3 Curses offered Cleanse, no
    // mark): a cleanse card (SolveLists.Cleanse) is green once the deck holds this many Curse cards (CardType.Curse;
    // Status cards are combat-only and never sit in the deck, so they are not counted). Same strong slot as Doom and Fetch.
    public static int CurseCards => Advice.Int("CurseCards"); // owner's draft
    public static string CurseLine => Advice.Line("CurseLine");

    /// <summary>The green line of a cleanse card offered to a deck holding <see cref="CurseCards"/> or more Curses; null otherwise.</summary>
    public static string? CurseWords(bool cleanse, int curseCards) =>
        cleanse && curseCards >= CurseCards ? string.Format(CurseLine, curseCards) : null;

    /// <summary>Keys that are Doom itself in the synergy file; a Doom card that makes only these (or boosts and
    /// non-links) is a Doom-only card.</summary>
    public static bool DoomKey(string key) => key is "Doom application" or "power:Doom";

    /// <summary>A second copy of a Doom card is green in a Doom deck (owner, 2026-12-02: "If it's JUST doom - yeah,
    /// yellow. Some have secondary stats we might want more of."): true when the Doom line is given and the card also
    /// makes something besides Doom.</summary>
    public static bool DoomAgain(string? doomLine, bool makesMore) => doomLine != null && makesMore;

    /// <summary>The green line of a Doom card offered to a deck holding <see cref="DoomDeckCards"/> or more; null otherwise.</summary>
    /// <param name="appliesDoom">The offered card applies Doom (<see cref="SolveLists.AppliesDoom"/>).</param>
    /// <param name="doomCards">Non-Basic deck cards that apply Doom.</param>
    public static string? DoomWords(bool appliesDoom, int doomCards) =>
        appliesDoom && doomCards >= DoomDeckCards ? string.Format(DoomLine, doomCards) : null;
    public const string Reanimate = "CARD.REANIMATE";
    public static int SummonCardsTarget => Advice.Int("SummonCardsTarget");

    /// <summary>True for Reanimate offered to a deck with fewer than <see cref="SummonCardsTarget"/> Summon cards.</summary>
    /// <param name="summonCards">Deck cards with a Summon var, the Basic ones aside.</param>
    public static bool FewSummons(string id, int summonCards) => id == Reanimate && summonCards < SummonCardsTarget;
    // Rule given by the owner (2026-12-02): energy per turn decides whether another Summon card is worth a slot.
    public static int EnergyPerTurnForSummon => Advice.Int("EnergyPerTurnForSummon"); // owner's draft cut-off
    public static string SummonEnergyLine => Advice.Line("SummonEnergyLine"); // owner-pending draft
    /// <summary>The hand an energy card is averaged over: each deck card is in a 5-card hand 5 times in deck size.</summary>
    public static int EnergyHand => Advice.Int("EnergyHand");

    /// <summary>Energy per turn: the character's base energy, plus 1 for each per-turn energy relic (the "energy" relic
    /// list; the game gives each of them an EnergyVar of 1 added to max energy, some only on certain turns, and this
    /// counts them all as +1), plus the energy the deck's cards give, averaged over a <see cref="EnergyHand"/>-card hand.</summary>
    /// <param name="baseEnergy">The character's max energy (3 unless the game says otherwise).</param>
    /// <param name="energyRelics">Held relics on the energy relic list.</param>
    /// <param name="cardEnergy">The Energy var (now or next turn) of each deck card; 0 or less for the ones without.</param>
    /// <param name="deckSize">All the cards in the deck.</param>
    public static double EnergyPerTurn(int baseEnergy, int energyRelics, IEnumerable<int> cardEnergy, int deckSize) =>
        baseEnergy + energyRelics + (deckSize > 0 ? cardEnergy.Where(e => e > 0).Sum() * (double)EnergyHand / deckSize : 0);

    /// <summary>The line for an offered Summon card (a SummonVar) when the energy per turn is
    /// <see cref="EnergyPerTurnForSummon"/> or more; null otherwise.</summary>
    public static string? SummonEnergyWords(bool summon, double energyPerTurn) =>
        summon && energyPerTurn >= EnergyPerTurnForSummon ? SummonEnergyLine : null;

    // Rule and line approved by the owner, 2026-12-02 (Calcify+ fed only by Unleash and High Five in a 31-card deck):
    // "We're steering towards osty stuff with too few cards for it and in act 3 already." A synergy payoff needs
    // this many feeding deck cards (relics don't count), or one per DeckCardsPerFeeder cards if that is more.
    public static int DeckCardsPerFeeder => Advice.Int("DeckCardsPerFeeder");
    public static int MinFeeders => Advice.Int("MinFeeders");
    public static string ChorusShortLine => Advice.Line("ChorusShortLine");
    public static string FewFeedersLine => Advice.Line("FewFeedersLine");

    // Rule and line approved by the owner, 2026-12-02 ("I have two but it's great defense scaling on necro. Yellow at
    // least"; Shroud offered with two held: a second or further copy of an owned Power whose game power stacks its
    // amount (PowerStackType.Counter; the single-instance ones are on the advice file's solves "singleStack" list) is yellow when
    // the deck has FeedersNeeded cards feeding it, as for the pairing rule above; otherwise it stays blank.
    public static string StacksLine => Advice.Line("StacksLine");

    /// <summary>The feeding cards a synergy payoff needs in a deck of this size: <see cref="MinFeeders"/> or one per
    /// <see cref="DeckCardsPerFeeder"/> cards, whichever is more.</summary>
    public static int FeedersNeeded(int deckSize) => Math.Max(MinFeeders, deckSize / DeckCardsPerFeeder);

    // Rule and line approved by the owner, 2026-12-02 (Hang offered to a Doom deck holding No Escape): "The point is
    // we're scaling doom so we don't need hang." A Doom deck holds DoomDeckCards Doom cards and a card that needs Doom.
    public static string OtherScalingLine => Advice.Line("OtherScalingLine");
    /// <summary>The Doom tag a Doom payoff card needs in the synergy file.</summary>
    public const string DoomTag = "power:Doom";

    /// <summary>The damage-scaling tags of the synergy file: Strength, Vigor and Osty's attacks and damage.</summary>
    public static bool DamageScaling(string key) =>
        key is "power:Strength" or "power:Vigor" or "Osty attacks" or "Osty damage";

    /// <summary>A power key the card both makes and needs: it stacks itself (Hang).</summary>
    public static bool SelfStacking(string key) => key.StartsWith("power:", StringComparison.Ordinal);

    /// <summary>True for a deck holding <see cref="DoomDeckCards"/> Doom cards and a card that needs Doom.</summary>
    public static bool DoomDeck(int doomCards, bool doomPayoff) => doomCards >= DoomDeckCards && doomPayoff;
    public static string TooLateLine => Advice.Line("TooLateLine");
    public static string UnfedLateLine => Advice.Line("UnfedLateLine");
    public static string BarelyFedLine => Advice.Line("BarelyFedLine");
    // Line and rule given by the owner, 2026-12-02 (Calcify with Unleash the only Osty attack held).
    public static string BarelyUsedLine => Advice.Line("BarelyUsedLine");
    public static string NoTargetLine => Advice.Line("NoTargetLine");
    public static string AttackCheapLine => Advice.Line("AttackCheapLine");
    // Draft wording, for the owner to approve (owner, 2026-12-01: "The benefit of void form is having 2 completely
    // free cards. The challenge is like all character powers - 3 energy (all a standard turn) to get it into play").
    // The line says why this deck wants it, not what the card does (owner, 2026-12-01: "Why are we describing exatly
    // what the cards do instead of why you might want them?").
    // Wording approved by the owner, 2026-12-01 ("6 of your cards cost 2 or more").
    public static string FreePlaysLine => Advice.Line("FreePlaysLine");
    public static string FreePlaysOne => Advice.Line("FreePlaysOne");
    /// <summary>Draft number, for the owner to approve: a card costing this much or more is one Void Form's free
    /// plays are worth spending on. X-cost cards are not counted.</summary>
    public static int FreePlayCost => Advice.Int("FreePlayCost");
    public static string FreePlaysWords(int costly) =>
        string.Format(costly == 1 ? FreePlaysOne : FreePlaysLine, costly, FreePlayCost);
    public const string VoidForm = "CARD.VOID_FORM";
    // Draft wording, for the owner to approve (owner, 2026-12-01: "Restlessness is very situational - it has a play
    // condition"; "you might be able to take more than one but I doubt you'd want to").
    // Approved by the owner, 2026-12-01. It is Restlessness's own reason: a second card in Situational needs its own line.
    public static string SituationalLine => Advice.Line("SituationalLine");
    // Approved by the owner, 2026-12-01.
    public static string SecondCopyLine => Advice.Line("SecondCopyLine");
    // Draft wording, for the owner to approve (owner, 2026-12-01, Hidden Gem: "That's a speculative (risk) any time
    // card. Better with smaller decks under 30 cards for sure. Probably 25 even").
    // The mark stays at every deck size; the line says how often the Replay card comes back (owner, 2026-12-01:
    // "it's always good, the point is you want to draw the thing you modified more often to make it worth it").
    // Both lines approved by the owner, 2026-12-01.
    public static string GambleLine => Advice.Line("GambleLine");
    public static string GambleLineBig => Advice.Line("GambleLineBig");
    /// <summary>From this many cards the deck is no longer small (owner: "Probably 25 even"; decks under 25 with
    /// Hidden Gem beat the boss more often, bigger ones did not).</summary>
    public static int GambleSmallDeck => Advice.Int("GambleSmallDeck");
    public static string GambleWords(int deckSize) =>
        string.Format(deckSize < GambleSmallDeck ? GambleLine : GambleLineBig, deckSize);
    // Draft wording, for the owner to approve; it replaces "swaps a Strike or curse for a better card", which only
    // restated the card (owner, 2026-12-01: "Begone is good to thin the deck to play better
    // cards faster when you still have basic strikes, curses, or fight enemies where they put damaging cards into
    // your deck like wither").
    // Wording settled by the owner, 2026-12-01: he added "- this helps remove them during combat", then cut it
    // ("we rely on the player to know what we mean with less text").
    // Approved 2026-12-01: the owner picked "4 Strikes, 1 curse to remove in combat" ("We just want it super tight").
    public static string ThinLine => Advice.Line("ThinLine");
    // Owner, 2026-12-01: "2 curses and/or 4 or more strikes = strong recommendation and otherwise yellow unless
    // there's 1 or no strikes and we probably don't recommend it at that point".
    /// <summary>True for a curse worth a card to get rid of. An Ethereal one leaves on its own (owner, 2026-12-01:
    /// "Ascenders bane shouldn't count. Anything that removes itself (ethereal) isn't a curse we necessarily need to
    /// remove via yet another card").</summary>
    public static bool ThinCurse(bool curse, bool ethereal) => curse && !ethereal;
    public static int ThinStrongStrikes => Advice.Int("ThinStrongStrikes");
    public static int ThinStrongCurses => Advice.Int("ThinStrongCurses");
    public static int ThinSoftStrikes => Advice.Int("ThinSoftStrikes");
    /// <summary>How much a deck wants a thinning card: 2 strong (green), 1 soft (yellow), 0 not at all.</summary>
    public static int ThinLevel(int strikes, int curses) =>
        strikes >= ThinStrongStrikes || curses >= ThinStrongCurses ? 2 : strikes >= ThinSoftStrikes ? 1 : 0;
    public static string ThinWords(int strikes, int curses)
    {
        List<string> parts = [];
        if (strikes > 0) parts.Add(strikes == 1 ? "1 Strike" : $"{strikes} Strikes");
        if (curses > 0) parts.Add(curses == 1 ? "1 curse" : $"{curses} curses");
        return string.Format(ThinLine, string.Join(", ", parts));
    }

    /// <summary>Fills in the deck's own numbers for the lines that count something.</summary>
    public static CardReasons Detailed(CardReasons found, int strikes, int curses, int costly, int deckSize = 0) =>
        found.State switch
    {
        PickState.Gamble => found with { Detail = GambleWords(deckSize) },
        PickState.Thin or PickState.ThinStrong => found with { Detail = ThinWords(strikes, curses) },
        PickState.FreePlays => found with { Detail = FreePlaysWords(costly) },
        _ => found,
    };
    /// <summary>Cards that thin the deck in a fight. Only the ones the owner named so far.</summary>
    public static HashSet<string> Thinners => Advice.Set("Thinners");
    /// <summary>True for a card worth thinning away: a starting Strike or a curse. Cards an enemy adds in a fight
    /// cannot be known at a reward.</summary>
    public static bool ThinTarget(string id, bool curse) => curse || id.StartsWith("CARD.STRIKE_");
    /// <summary>Cards the owner called a gamble worth a look at any time. Only the ones named so far.</summary>
    public static HashSet<string> Gambles => Advice.Set("Gambles");
    // Owner, 2026-12-06 (Mythic Form offered with one held): "Why not another mythic form here?"; "Mythic form is speculative at
    // this point but we have an energy source and it's generally just really good if we can get it into play." A card on this
    // list is exempt from the owned costly Power bar (<see cref="CardJudge.OwnedPowerNoSuggestCost"/>, the Rule D blank) for its
    // second copy only, while the deck holds at least one energy source; it then shows as a soft 2-bar row with its own line.
    public static IReadOnlySet<string> SecondCopyOk => Advice.Set("SecondCopyOk");

    /// <summary>Cards the owner called at least a yellow pick in any deck, each with its own line. Both lines
    /// approved by the owner, 2026-12-01 (owner, 2026-12-01: "Alchemize is always at least a yellow pick. Free potion is crazy
    /// good"; "dark shackles is an amazing "block card" where you can fully nullify huge multi-hit damage attacks.
    /// Yellow too at least"). Only the ones named so far.
    /// White Noise: line approved by the owner, 2026-12-01 ("OK with white noise note"; offered with nothing
    /// marked and Skip suggested: "Declining free powers and free energy is crazy here").</summary>
        // Draft line, for the owner to approve (owner, 2026-12-02, Mythic Form unmarked on floor 17: "Good in any deck -
        // it's the character power. They can be hard to get into play but they are greatt").
        // Owner, 2026-12-02, Nightmare as "nothing in your deck uses it": "Nightmare is the thing". Line approved by the
        // owner, 2026-12-02 ("Yes, all OK").
    public static Dictionary<string, string> AlwaysGood => Advice.CardLines("AlwaysGood");
    /// <summary>Cards that are situational in any deck, each with its own line; always yellow, a third copy gets no
    /// mark (owner, 2026-12-02: "NOT_YET - heals 10 damage if you have the space to play it - situational."). Only the
    /// ones named so far. Restlessness has its own rule (<see cref="Situational"/>). Not Yet's line is the owner's words.</summary>
        // Draft line, for the owner to approve (owner, 2026-12-02: "Pillage is situational and conditional - always
        // yellow"): yellow over any green, no pairing names.
    public static Dictionary<string, string> SituationalLines => Advice.CardLines("SituationalLines");
    /// <summary>Cards the suggestions never mark, whatever need or pairing they match: their own condition is a
    /// dealbreaker (owner, 2026-12-04: "The gamit should never be recommended nor should this one", on Panic Button
    /// marked green for a deck short on Block: "The condition is a dealbreaker in almost every situation"). The Gambit
    /// kills you when attack damage gets through (TheGambitPower); Panic Button stops all Block from cards for 2 turns
    /// (NoBlockPower; it is the only card that applies it). Applied last, in <see cref="CardJudge.Judge"/>.</summary>
    public static HashSet<string> NeverSuggested => Advice.Set("NeverSuggested");

    /// <summary>Cards that cost more than 3 on the card but get cheaper in combat (Banshee's Cry per Ethereal card exhausted, Coda
    /// per card played, Midnight, Kingly Kick when drawn: AddThisCombat or TryModifyEnergyCostInCombat in each card's class), so
    /// their printed cost is no proof they cannot be played (<see cref="CardJudge.Unplayable"/>).</summary>
    public static HashSet<string> CostFalls => Advice.Set("CostFalls");
    /// <summary>Relics that carry unspent energy over to the next turn (Ice Cream: IceCream.cs, ShouldPlayerResetEnergy is false after
    /// turn 1). With one held, an X-cost card is never short of energy and no card costs too much to play (owner, 2026-12-07:
    /// "Icecream means this card is always" good).</summary>
    public static HashSet<string> EnergyCarries => Advice.Set("EnergyCarries");
    /// <summary>The relics the game marks RelicRarity.Starter (Models/Relics), upgraded forms included. A starter relic or a Basic
    /// card never counts as a source for a conditional card (owner, 2026-12-07, Bound Phylactery listed as a source for Unleash:
    /// "Starter items shouldn't count as a synergy - or not at that threshold anyway").</summary>
    public static HashSet<string> StarterRelics => Advice.Set("StarterRelics");
    /// <summary>The game's cards that give Strength for one turn only (a TemporaryStrengthPower subclass applies it, see
    /// ITemporaryPower in the decompile: SetupStrikePower, FeedingFrenzyPower, MonologuePower). Their card var is
    /// just "Strength" like Inflame's, so CardFacts cannot tell them apart; they are not permanent Strength makers.</summary>
    public static HashSet<string> TemporaryStrength => Advice.Set("TemporaryStrength");
    public const string StrengthKey = "power:Strength";
    /// <summary>A multi-hit Attack: its HitCount var is 2 or more, or it is an X-cost Attack (every one in the game
    /// hits X times: Whirlwind, Skewer, Volley, Eradicate, Heavenly Drill, Repeat Shot).</summary>
    /// <param name="hpLossHits">An Attack whose hits grow with each time the player lost HP this fight
    /// (<see cref="GrowsPerHpLoss"/>); it hits several times in a fight that costs HP, so it counts as multi-hit.</param>
    public static bool MultiHit(bool isAttack, bool costsX, int hitCount, bool hpLossHits = false) =>
        isAttack && (costsX || hitCount >= 2 || hpLossHits);
    // Draft rule, for the owner to approve (owner, 2026-12-02, Tear Asunder with Rupture+ in the deck: "With rupture,
    // tear asunder is at least a yellow pick as that's my forever scaling strength option with a forever scaling attack
    // option to go with it in self damage."): Tear Asunder is a multi-hit Attack for the permanent-Strength rule. The game
    // gives it no HitCount var; its hits come from a CalculatedHits var plus a Repeat var (the decompile's TearAsunder
    // adds one hit per time the player took unblocked damage). Among the cards with CalculatedHits only it has Repeat.
    public static bool GrowsPerHpLoss(bool isAttack, bool hasCalculatedHits, bool hasRepeat) =>
        isAttack && hasCalculatedHits && hasRepeat;
    // Draft number and line, for the owner to approve (owner, 2026-12-02, Pact's End offered in act 2 floor 18: "I don't
    // have enough exhaust for pacts end to be worth it (can't even play it until 3 cards are exhausted)."). Draft rule,
    // for the owner to approve, widened to every exhaust payoff (owner, 2026-12-02, Feel No Pain with Forgotten Ritual
    // and True Grit: "One card has exhaust when played and one card has exhaust when I play it in hand. That's not enough
    // to make this green. You'd want at least 3 sources of exhaust overall or two ways to exhaust cards."): an exhaust
    // payoff needs ExhaustSources non-Basic deck cards that exhaust anything (the Exhaust keyword, or a synergy row that
    // makes exhaust), or ExhaustOthers cards that exhaust other cards (the "exhaust attacks"/"exhaust skills" rows: True
    // Grit, Burning Pact, Second Wind, Fiend Fire, Havoc, Corruption...; they match the game's CardCmd.Exhaust calls on
    // other cards). Fewer gives a line and no mark, even over a pairing green.
    public const string PactsEnd = "CARD.PACTS_END";
    public static int ExhaustSources => Advice.Int("ExhaustSources");
    public static int ExhaustOthers => Advice.Int("ExhaustOthers");
    public static string FewExhaustLine => Advice.Line("FewExhaustLine");
    /// <summary>The offered cards that pay off exhaust, and so need enough of it: Pact's End, Feel No Pain, Dark Embrace.
    /// (Not Ashen Strike, Howl from Beyond, Evil Eye, Drum of Battle, Midnight or Forgotten Ritual: they work without it.)</summary>
    public static IReadOnlySet<string> ExhaustPayoffs => Advice.Set("ExhaustPayoffs");
    /// <summary>Synergy keys that mean a card puts other cards in the Exhaust Pile.</summary>
    public static HashSet<string> ExhaustKeys => Advice.Set("ExhaustKeys");
    /// <summary>Synergy keys that mean a card exhausts cards other than itself.</summary>
    public static HashSet<string> ExhaustOtherKeys => Advice.Set("ExhaustOtherKeys");
    /// <summary>The line of an exhaust payoff when the deck has too little exhaust; null when it does not apply.</summary>
    /// <param name="exhausters">Non-Basic deck cards with the Exhaust keyword or a synergy row that makes exhaust.</param>
    /// <param name="others">Non-Basic deck cards that exhaust other cards (<see cref="ExhaustOtherKeys"/>).</param>
    public static string? ExhaustWords(string id, int exhausters, int others) =>
        ExhaustPayoffs.Contains(id) && exhausters < ExhaustSources && others < ExhaustOthers ? FewExhaustLine : null;
    // Draft line, for the owner to approve (owner, 2026-12-02, Stoke: "Stoke is always a speculative pick at least for the
    // first one - gets rid of junk cards for new ones which can be good/bad even without other synergies."): the first
    // copy is at least yellow with this line; a green it earns otherwise stays, a second copy is judged as before.
    public static Dictionary<string, string> FirstCopyLines => Advice.CardLines("FirstCopyLines");
    // Owner, 2026-12-02: "forever scaling strength buffs multi-hit attacks dramatically and is a real damage solve. You
    // don't want too many in the deck but you definitely want at least one generally speaking. For example, 1 sword
    // boomerang, yellow for 2. 1 conflagration, yellow for 2." Per card name: none held is green, one held is yellow.

    /// <summary>Supercritical is a yellow pick only in a deck with something to spend the energy on (owner,
    /// 2026-12-01: "supercritical is good for at least a few high energy deck contents or an X cost card. We have
    /// none").</summary>
    public const string Supercritical = "CARD.SUPERCRITICAL";
    /// <summary>Approved by the owner, 2026-12-01 ("Yes, all OK"): "a few" cards costing <see cref="FreePlayCost"/> or more.</summary>
    public static int EnergyUses => Advice.Int("EnergyUses");
    // Approved by the owner, 2026-12-01 ("Yes, all OK"). With costly cards the line is FreePlaysLine, already approved.
    public static string XCostLine => Advice.Line("XCostLine");
    /// <summary>The line of an energy-list card (not Supercritical, which has its own rule) when the deck holds
    /// <see cref="EnergyUses"/> or more cards costing <see cref="FreePlayCost"/> or more; null otherwise. The card is
    /// green when it is also a strong one, else yellow (owner, 2026-12-02: "2 three cost cards and 2 2 cost cards
    /// warrants a borrowed time IMO here. 2 invoke seems fine too.").</summary>
    public static string? EnergyWords(string id, bool onEnergyList, int costly) =>
        id != Supercritical && onEnergyList && costly >= EnergyUses ? FreePlaysWords(costly) : null;

    /// <summary>Act 1 energy cards marked as a first copy whatever the deck's costly cards (Ki Whip: 2 energy next turn for 1 now).</summary>
    public static HashSet<string> EarlyEnergy => Advice.Set("EarlyEnergy");
    // DRAFT line, awaiting the owner (2026-12-07): "2 energy next turn for 1 now".
    public static string EarlyEnergyLine => Advice.Line("EarlyEnergyLine");

    /// <summary>The line of an <see cref="EarlyEnergy"/> card in act 1 with no copy held, else null. It feeds the same
    /// energy mark as <see cref="EnergyWords"/> (green when the card is a strong one) and never stands in for that
    /// rule's own costly-cards line (the caller tries <see cref="EnergyWords"/> first). Evidence (2026-12-07, winning solo
    /// Fool runs, Act 1 with under 3 costly cards): Ki Whip taken 29 of 71, 17 of 35 on floors up to 6 with none.</summary>
    public static string? EarlyEnergyWords(string id, int act, bool held) =>
        act == 1 && !held && EarlyEnergy.Contains(id) ? Say(EarlyEnergyLine) : null;

    /// <summary>Cards that fill no Block need once the deck holds <see cref="SolveLists.StretchGiversEnough"/> Stretch givers (Deep Stretch).</summary>
    public static HashSet<string> StretchSurplus => Advice.Set("StretchSurplus");
    // DRAFT line, awaiting the owner (2026-12-07): "You already have Stretch from {0}".
    public static string StretchEnoughLine => Advice.Line("StretchEnoughLine");
    /// <summary>The line of a <see cref="StretchSurplus"/> card left unmarked because the deck has enough Stretch; {0} is the givers held.</summary>
    public static string? StretchEnoughWords(IReadOnlyList<string> givers) =>
        givers.Count == 0 ? null : Say(StretchEnoughLine, FetchNames(givers));

    // DRAFT lines, awaiting the owner (owner, 2026-12-06: "Missing descriptions for all of those. I'd like to have a reason why or why
    // not."), for the rows the rules leave unmarked with no line: a third copy, an X-cost card short of energy, a Star card short of Star
    // makers, an owned Power, and a pairing the deck already has enough of. The state stays Plain (no bars); only the text is added.
    public static string ManyCopiesLine => Advice.Line("ManyCopiesLine");
    public static string XStarvedLine => Advice.Line("XStarvedLine");
    public static string StarStarvedLine => Advice.Line("StarStarvedLine");
    public static string OwnedPowerLine => Advice.Line("OwnedPowerLine");
    public static string EnoughSourcesLine => Advice.Line("EnoughSourcesLine");

    // DRAFT line, awaiting the owner (2026-12-07; owner on "2 cards in your deck already do this": "2 cards do what?"): the "enough" line
    // naming the tag counted and the held cards it feeds, {0} the count, {1} the tag in words (<see cref="EnoughTagWords"/>), {2} the
    // held cards. Not shown unless the file's UseEnoughNamedLine switch is on; the probe prints what it would say.
    public static string EnoughSourcesNamedLine => Advice.Line("EnoughSourcesNamedLine");
    public static bool UseEnoughNamedLine => Advice.Flag("UseEnoughNamedLine");
    /// <summary>DRAFT: the tag as words for <see cref="EnoughSourcesNamedLine"/>, tag to [words]; a tag with no entry has no named line.</summary>
    public static Dictionary<string, string[]> EnoughTagWords => Advice.Map("EnoughTagWords");

    /// <summary>Held payoffs that trigger once for every card of a tag (card id to [tag, the game file]); a card giving that tag is never
    /// "enough" while one is held (owner, 2026-12-07: Defy offered with Pagestorm and 2 Defy held).</summary>
    public static Dictionary<string, string[]> PerCardPayoffs => Advice.Map("PerCardPayoffs");
    /// <summary>Triggers every deck has from its starter cards: an engine counting only these says nothing (owner, 2026-12-07, Beacon of
    /// Hope "5 of your cards trigger it": "of course I have block").</summary>
    public static HashSet<string> UniversalTriggers => Advice.Set("UniversalTriggers");
    /// <summary>Cards whose whole effect lands on other players (game: TargetType.AnyAlly without the owner, or a power that only gives to
    /// others): no mark and no line when playing alone (party size 1). <see cref="AllyBlock"/> already has none at any size.</summary>
    public static HashSet<string> OthersOnly => Advice.Set("OthersOnly");

    /// <summary>The named "enough" line for a tag and the held cards it feeds; null when the tag has no words or nothing is fed.</summary>
    public static string? EnoughNamedWords(string tag, int count, IReadOnlyList<string> fed) =>
        EnoughSourcesNamedLine.Length == 0 || fed.Count == 0 || !EnoughTagWords.TryGetValue(tag, out string[]? words) || words.Length == 0
            ? null : string.Format(EnoughSourcesNamedLine, count, words[0], FetchNames(fed));

    private static string? Say(string line, params object[] values) => line.Length == 0 ? null : string.Format(line, values);

    /// <summary>The lines for the unmarked rows of one offered card, from the deck's own numbers.</summary>
    /// <param name="copies">Copies of the card the deck holds (third-copy line).</param>
    /// <param name="energySources">The deck's energy sources (<see cref="SolveLists.EnergySources"/>), for the X-cost line.</param>
    /// <param name="starShort">The card is a Star card short of Star makers (not the Focus, Sadness or ally-Block cases, which have no line).</param>
    /// <param name="enoughCount">How many deck cards already do what the card would add (the "enough" line); 0 when unknown.</param>
    /// <param name="enoughNamed">What <see cref="EnoughSourcesNamedLine"/> would say (<see cref="EnoughNamedWords"/>); null when unknown. It
    /// replaces the shipped line only when <see cref="UseEnoughNamedLine"/> is on.</param>
    public static BareLines BareWords(int copies, int energySources, bool starShort, int enoughCount, string? enoughNamed = null) =>
        new(Say(ManyCopiesLine, copies), Say(XStarvedLine, energySources), starShort ? Say(StarStarvedLine) : null,
            Say(OwnedPowerLine), UseEnoughNamedLine && enoughNamed != null ? enoughNamed : Say(EnoughSourcesLine, enoughCount), enoughNamed);

    /// <summary>The line of a card that is at least a yellow pick in this deck; null when it is not one.</summary>
    /// <param name="costly">Deck cards costing <see cref="FreePlayCost"/> or more, X-cost ones aside.</param>
    /// <param name="hasX">The deck holds an X-cost card.</param>
    public static string? AlwaysLine(string id, int costly, bool hasX) =>
        id != Supercritical ? AlwaysGood.GetValueOrDefault(id) :
        costly >= EnergyUses ? FreePlaysWords(costly) : hasX ? XCostLine : null;
    /// <summary>Cards that only pay off with a lot of one thing behind them: the synergy key, and how many owned
    /// cards and relics must make it. With fewer the card is yellow, never green (owner, 2026-12-01: "Voltaic wants
    /// a lot of lightning to make it worth it and I barely have any", holding Zap, Ball Lightning and Cracked Core).
    /// Number approved by the owner, 2026-12-01 ("Yes, all OK"). Only the ones named so far.</summary>
    // Owner, 2026-12-02, Hand Trick green for Survivor, Blur and Diamond Diadem: "I don't have enough discard to
    // make hand trick worth". Its Sly only pays when the deck discards; the number is the Sly bar (SlyFedSources).
    // Number and lines approved by the owner, 2026-12-02 ("Yes, all OK").
    public static Dictionary<string, (string Key, int Enough, string One, string Many)> Hungry => Advice.Hungry("hungry");
    // Approved by the owner, 2026-12-01 ("Yes, all OK").
    public static string HungryLine => Advice.Line("HungryLine");
    public static string HungryOne => Advice.Line("HungryOne");
    public static string DiscardLine => Advice.Line("DiscardLine");
    public static string DiscardOne => Advice.Line("DiscardOne");

    /// <summary>Relics that count for no synergy link: their tags overstate them (owner, 2026-12-02: "the diadem doesn't
    /// scale block it just gives a bit at the turn start"). Only the ones named so far.</summary>
    public static HashSet<string> NoLinks => Advice.Set("NoLinks");
    /// <summary>The line of a hungry card with too little behind it; null when it has enough, or nothing at all
    /// (then it is <see cref="PickState.Unfed"/>).</summary>
    // Draft number and line, for the owner to approve (owner, 2026-12-01, Compile Driver red as "too late for this
    // card" on floor 35 with Lightning, Frost, Dark and Glass in the deck: "Bad call here. Great card draw option -
    // it's not about damage"). A card that pays per kind of Orb is a strong pick, early or late, once the deck's
    // cards make this many kinds.
    public static int OrbKindsEnough => Advice.Int("OrbKindsEnough");
    public static string[] OrbKinds => Advice.Array("OrbKinds");
    public static HashSet<string> PerOrbKind => Advice.Set("PerOrbKind");
    public static string OrbKindsLine => Advice.Line("OrbKindsLine");

    /// <summary>The line of a card that pays per kind of Orb when the deck makes enough kinds; null otherwise.</summary>
    public static string? KindWords(string id, int kinds) =>
        PerOrbKind.Contains(id) && kinds >= OrbKindsEnough ? string.Format(OrbKindsLine, kinds) : null;

    // Draft, for the owner to approve (owner, 2026-12-01, Capacitor unmarked on floor 40 beside a green Hotfix:
    // "Capacitor helps orbs more - more orbs"): a card that adds Orb slots is a green pick in an orb deck, counted
    // as FocusCommitted Orb cards. The first two copies are green and later ones yellow (owner, 2026-12-01:
    // "Capactitor is green up to 2 and yellow after that probably - condiitonal").
    public static HashSet<string> OrbSlots => Advice.Set("OrbSlots");
    public static string OrbSlotsLine => Advice.Line("OrbSlotsLine");
    public static int OrbSlotsCopies => Advice.Int("OrbSlotsCopies");
    // Owner, 2026-12-06 (Atkins, act 1 boss reward, Modded unmarked beside a suggested Spinner with Zap, Coolheaded and
    // Cracked Core held): "modded was the obvious choice for his orb generation". A slot card counts from this many Orb
    // cards, fewer than the Focus bar (FocusCommitted). Draft number, for the owner to confirm.
    public static int OrbSlotsOrbCards => Advice.Int("OrbSlotsOrbCards");
    // Draft line, after the approved "situational, you already have one".
    public static string OrbSlotsPlentyLine => Advice.Line("OrbSlotsPlentyLine");

    /// <summary>The line of a card that adds Orb slots when the deck holds enough Orb cards and fewer than
    /// <see cref="OrbSlotsCopies"/> copies of it; null otherwise.</summary>
    public static string? SlotWords(string id, int orbCards, int copies = 0) =>
        OrbSlots.Contains(id) && orbCards >= OrbSlotsOrbCards && copies < OrbSlotsCopies
            ? string.Format(OrbSlotsLine, orbCards) : null;

    /// <summary>The yellow line of a further copy of such a card; null otherwise.</summary>
    public static string? SlotPlentyWords(string id, int orbCards, int copies) =>
        OrbSlots.Contains(id) && orbCards >= OrbSlotsOrbCards && copies >= OrbSlotsCopies
            ? string.Format(OrbSlotsPlentyLine, copies) : null;

    // Draft numbers and lines, for the owner to approve (owner, 2026-12-01, Uproar+ green on floor 42: "Uproar is
    // dicey in act 3 as well without lots of big attacks to hit on your deck or claws for scaling"; then "uproar wants
    // high cost attacks or other uproars really to play past act 1"): from act 2 Uproar is yellow at most unless
    // the deck holds this many Attacks costing 2 or more, this many Claws, or another Uproar.
    public const string Uproar = "CARD.UPROAR";
    public const string Claw = "CARD.CLAW";
    public static int UproarAct => Advice.Int("UproarAct");
    public static int UproarAttacks => Advice.Int("UproarAttacks");
    public static int UproarClaws => Advice.Int("UproarClaws");
    public static string UproarLine => Advice.Line("UproarLine");
    public static string UproarOne => Advice.Line("UproarOne");
    public static string UproarNone => Advice.Line("UproarNone");

    /// <summary>The line that keeps Uproar from green late in the run; null when it does not apply.</summary>
    public static string? UproarWords(string id, int act, int bigAttacks, int claws, int uproars = 0) =>
        id != Uproar || act < UproarAct || bigAttacks >= UproarAttacks || claws >= UproarClaws || uproars > 0 ? null :
        bigAttacks == 0 ? UproarNone : bigAttacks == 1 ? UproarOne : string.Format(UproarLine, bigAttacks);

    // Draft number and line, for the owner to approve (owner, 2026-12-02, Stampede offered in act 2: "I would argue
    // there's not enough high cost attack cards to warrant it instead." and "X cost cards can play on 0 energy and do
    // 0 damage."): Stampede wants this many Attacks costing 2 or more (X-cost ones do not count), else no mark.
    public const string Stampede = "CARD.STAMPEDE";
    public static int StampedeCostlyAttacks => Advice.Int("StampedeCostlyAttacks");
    public static int StampedeAttackCost => Advice.Int("StampedeAttackCost");
    public static string FewCostlyLine => Advice.Line("FewCostlyLine");

    /// <summary>Cards that want costly Attacks behind them, and how many.</summary>
    public static Dictionary<string, int> CostlyNeeds => Advice.Counts("costlyNeeds");

    /// <summary>The line of a card that wants costly Attacks when the deck holds too few; null when it does not apply.</summary>
    /// <param name="costlyAttacks">Deck Attacks costing 2 or more, X-cost ones left out.</param>
    public static string? CostlyWords(string id, int costlyAttacks) =>
        CostlyNeeds.TryGetValue(id, out int needed) && costlyAttacks < needed ? FewCostlyLine : null;

    // Draft number and lines, approved by the owner together with the rule (2026-12-05, Danse Macabre offered as a first
    // pick: "I also have 0 cards which cost 2+ energy so it's a dead card right now"; then, on the cut-off of 3: "Yes, use 3").
    // Danse Macabre ("whenever you play a card that costs 2 or more, gain 4 Block") wants this many cards of any type costing
    // 2 or more (X-cost ones do not count, and neither does the offered card). Under it the card gets no mark and a line; with
    // none at all it is never the suggestion either (CardJudge.Barred).
    public const string DanseMacabre = "CARD.DANSE_MACABRE";
    public static int CostlyCardCost => Advice.Int("CostlyCardCost");
    public static string NoCostlyCardsLine => Advice.Line("NoCostlyCardsLine");
    public static string FewCostlyCardsLine => Advice.Line("FewCostlyCardsLine");
    public static string OneCostlyCardLine => Advice.Line("OneCostlyCardLine");

    /// <summary>Cards that want costly cards of any type behind them, and how many.</summary>
    public static Dictionary<string, int> CostlyCardNeeds => Advice.Counts("costlyCardNeeds");

    /// <summary>The line of a card that wants costly cards when the deck holds too few; null when it does not apply.</summary>
    /// <param name="costlyCards">Deck cards of any type costing <see cref="CostlyCardCost"/> or more, X-cost ones left out.</param>
    public static string? CostlyCardWords(string id, int costlyCards) =>
        !CostlyCardNeeds.TryGetValue(id, out int needed) || costlyCards >= needed ? null :
        costlyCards == 0 ? NoCostlyCardsLine : costlyCards == 1 ? OneCostlyCardLine : string.Format(FewCostlyCardsLine, costlyCards);

    /// <summary>Relics that make something once, as a fight starts, and so are not a source of it (owner,
    /// 2026-12-01, on Cracked Core and Voltaic: "it's 1 lightning at the start and that's it. It's not a source of
    /// lightning").</summary>
    public static HashSet<string> StartOnly => Advice.Set("StartOnly");

    // Approved (owner, 2026-12-01: "OK with the block text"), after Charge Battery went unmarked on floor 30 under
    // "Nothing identified your deck strongly needs." ("Incomplete - sufficient block too").
    // SlowLine is a draft, for the owner to approve.
    public static string EnoughBlockLine => Advice.Line("EnoughBlockLine");
    public static string HurtLine => Advice.Line("HurtLine");
    public static string SlowLine => Advice.Line("SlowLine");

    /// <summary>The line of an unmarked Block card when the deck needs no more Block; null for any other card, and
    /// null while the deck holds fewer Block cards than <see cref="SolveLists.BlockCardsTarget"/>: a card whose own
    /// Block fills no need (Cho Chorus, Cho Ki without Stretch) is unmarked for that reason, not because 4 Defends
    /// are enough (owner, 2026-12-05).</summary>
    /// <param name="blockCards">Deck cards that gain Block (<see cref="SolveLists.CountsAsBlock"/>).</param>
    /// <param name="act">The act the card is offered in: nothing is said before <see cref="EnoughBlockFromAct"/>.</param>
    public static string? EnoughBlockWords(bool gainsBlock, IReadOnlyList<string> needs, int blockCards, int act) =>
        act >= EnoughBlockFromAct && gainsBlock && !needs.Any(SolveLists.BlockNeed) && blockCards >= SolveLists.BlockCardsTarget
            ? string.Format(EnoughBlockLine, blockCards) : null;

    /// <summary>The first act the "enough Block" line is said in (owner, 2026-12-05: "Yes, drop it" for Act 1). Strong
    /// winning runs of the past two months took a Block card the rules called enough as often as one they said
    /// nothing about in Act 1 (33 in 100 both, 55 and 30 offers), and half as often in Act 3 (15 against 30).</summary>
    public static int EnoughBlockFromAct => Advice.Int("EnoughBlockFromAct");

    /// <summary>The words of a need: its fixed line, or the damage line with its numbers; null for one with no line.</summary>
    public static string? SolveWords(string need) =>
        need.Split(':') is [SolveLists.Hurt, var took, var winners] ? string.Format(HurtLine, took, winners) :
        need.Split(':') is [SolveLists.Slow, var turns, var winTurns] ? string.Format(SlowLine, turns, winTurns) :
        Solve.GetValueOrDefault(need);

    public static string? HungryWords(string id, int makers) =>
        !Hungry.TryGetValue(id, out var h) || makers <= 0 || makers >= h.Enough ? null :
        makers == 1 ? h.One : string.Format(h.Many, makers);
    /// <summary>Cards that cost the player Focus: no mark in an orb deck (<see cref="Synergy.OrbBuild"/>; owner,
    /// 2026-12-01: "Hyperbeam counters my orb build because it makes me lose focus"). Only the ones named so far.</summary>
    public static HashSet<string> FocusLosers => Advice.Set("FocusLosers");
    /// <summary>Cards the game marks GainsBlock whose Block goes to another player, not to you (their OnPlay gains
    /// Block on cardPlay.Target, TargetType.AnyAlly): no mark, since they add nothing to your deck's Block or links
    /// (owner, 2026-12-02, on Demonic Shield marked for Defend and few added Block: "Entirely wrong").</summary>
    public static HashSet<string> AllyBlock => Advice.Set("AllyBlock");
    /// <summary>Cards the owner called situational for their play condition. Only the ones named so far.</summary>
    public static HashSet<string> Situational => Advice.Set("Situational");
    private static Dictionary<string, string> Solve => Advice.CardLines("Solve");

    /// <summary>The deck's cards and relics an item links with: what feeds it first, then what it feeds.</summary>
    public static IReadOnlyList<string> With(Synergy? links) => links == null
        ? []
        : links.Wants.Concat(links.Gives).SelectMany(l => l.Names).Distinct().ToList();

    // Draft number, for the owner to approve: a card whose only reason is a pairing loses its mark once the deck
    // already holds this many cards that give what the pairing rests on.
    public static int EnoughSources => Advice.Int("EnoughSources");

    // Draft number, for the owner to approve: a card that depends on a resource is only barely fed while fewer than
    // this many deck cards or relics make it (and at least one does).
    public static int FedSources => Advice.Int("FedSources");

    // Owner, 2026-12-02: a card that needs nothing itself, but whose makes are used by fewer than this many cards
    // the player owns, is speculative (Calcify, whose only Osty attack to pay off is Unleash). Only the exact case of 1
    // user is marked; 0 users keeps the existing path.
    public static int UsersEnough => Advice.Int("UsersEnough");

    // Draft number, for the owner to approve (owner, 2026-12-06: "I get to use the benefit of wah any time because it's a power in
    // play"): a Power payoff needs one maker per this many deck cards, and at least one, instead of the fixed <see cref="FedSources"/>.
    // A missing or non-positive number gives the Power the fixed bar again.
    public static int PowerDeckPerSource => Advice.Int("PowerDeckPerSource");

    /// <summary>The makers a Power payoff needs in a deck of this size: max(1, deck / <see cref="PowerDeckPerSource"/>);
    /// <see cref="FedSources"/> when that number is missing.</summary>
    public static int PowerFeedersNeeded(int deckSize) =>
        PowerDeckPerSource > 0 ? Math.Max(1, deckSize / PowerDeckPerSource) : FedSources;

    // Owner, 2026-12-06: "aim feeds it too... a 3 energy standard turn with lots of aim is great over 4-6 energy with base aim"; "any
    // X cost that benefits from stats can be calibrated that way. Cascade or malaise ... would like to have excess energy because
    // there's no stat component." The X-cost cards that scale with a stat, by stat name (Aim, Strength, Focus), from the advice file;
    // each stat's synergy keys are the "XKeys" + name sets. Draft lists and bar (<see cref="PowerFeedersNeeded"/>), for the owner to approve.
    public static Dictionary<string, string[]> XStat => Advice.Map("XStat");

    /// <summary>The synergy keys that make the stat an X-cost card scales with; null for an X-cost card with no stat.</summary>
    public static IReadOnlySet<string>? XStatKeys(string id)
    {
        foreach (var (stat, ids) in XStat)
            if (ids.Contains(id)) return Advice.Set("XKeys" + stat);
        return null;
    }

    /// <summary>The verdict on an X-cost card that the energy rule alone would starve (<paramref name="energyStarved"/>): the card
    /// is not starved when the deck's makers of its stat reach <see cref="PowerFeedersNeeded"/> (the better of the two paths);
    /// one maker short of that (and at least one) is a soft pick with the "only N of your M cards" line; otherwise starved
    /// as the energy rule says. Never worse with another maker.</summary>
    /// <param name="statCard">The card scales with a stat (<see cref="XStatKeys"/>).</param>
    /// <param name="makers">Distinct owned cards and relics that make the stat.</param>
    public static (bool Starved, string? Soft) XStatVerdict(bool energyStarved, bool statCard, int makers, int deckSize)
    {
        if (!energyStarved) return (false, null);
        int need = PowerFeedersNeeded(deckSize);
        if (!statCard || PowerDeckPerSource <= 0) return (true, null);
        if (makers >= need) return (false, null);
        return makers >= 1 && makers == need - 1 ? (false, string.Format(FewFeedersLine, makers, deckSize)) : (true, null);
    }

    // Owner, 2026-12-06: "Agreed with B as long as there's not a clear deficit in block or turns. Skipping won't fix the deck at
    // that point." Draft numbers, for the owner to approve, from winning decks' sizes at reward time: from this many cards in
    // act 2 / act 3 the deck is big enough that Skip beats a 2-bar guess or a pairing-only green (<see cref="PickMarks.Compose"/>,
    // <see cref="CardJudge.SizeSkip"/>). Act 1 has none. A missing or non-positive number turns the rule off for that act.
    public static int SkipDeckSizeAct2 => Advice.Int("SkipDeckSizeAct2");
    public static int SkipDeckSizeAct3 => Advice.Int("SkipDeckSizeAct3");

    /// <summary>The deck size from which the size-skip rule applies in this act; 0 (off) for act 1 or a missing number.</summary>
    public static int SkipDeckSize(int act) => act >= 3 ? Math.Max(0, SkipDeckSizeAct3) : act == 2 ? Math.Max(0, SkipDeckSizeAct2) : 0;

    // Draft number, for the owner to approve: Vulnerable, with a card that pays it off held, is only enough from this
    // many supplying deck cards (owner: Bash and one Tremble with Colossus held is not yet enough).
    public static int VulnerableEnoughWithPayoff => Advice.Int("VulnerableEnoughWithPayoff");
    public const string VulnerableTag = "power:Vulnerable";

    // Draft number, for the owner to approve: a resource that this many deck cards need is a plan the deck is built
    // around, so more of it is never "enough" and an Attack that feeds it is exempt from the damage-solved rule.
    public static int PlanPayoffs => Advice.Int("PlanPayoffs");

    /// <summary>
    /// True when a pairing is no reason any more: every link behind its pairings is already given by
    /// <see cref="EnoughSources"/> or more deck cards (<see cref="VulnerableEnoughWithPayoff"/> for Vulnerable,
    /// when a deck card pays it off). A held copy no longer counts here: it makes the mark yellow instead (heldCopy).
    /// </summary>
    /// <param name="supply">Per link, how many deck cards give the same thing (<see cref="Synergy.Supply"/>).</param>
    /// <param name="plans">Tags the card gives that <see cref="PlanPayoffs"/> or more deck cards need
    /// (<see cref="Synergy.PlanTags"/>): a deck built around a resource keeps wanting more, so never enough.</param>
    /// <param name="links">The card's links, in the order <paramref name="supply"/> counts them (wants, then gives).</param>
    public static bool Enough(IReadOnlyList<int> supply, Synergy? links = null, IReadOnlySet<string>? plans = null)
    {
        if (supply.Count == 0) return false;
        if (plans is { Count: > 0 }) return false;
        int wants = links?.Wants.Count ?? 0;
        for (int i = 0; i < supply.Count; i++)
        {
            int need = links != null && i >= wants && i - wants < links.Gives.Count &&
                       links.Gives[i - wants].Tag == VulnerableTag ? VulnerableEnoughWithPayoff : EnoughSources;
            if (supply[i] < need) return false;
        }
        return true;
    }

    /// <summary>One offered card's state, checked in this order: covered, no target, barely used, need (unfed, soft or not), pays off, speculative, too late; then a Doom deck's other-scaling and too-few-feeders yellows replace a pairing green.</summary>
    /// <param name="with">The owned cards and relics it links with.</param>
    /// <param name="needs">The needs it fills now (<see cref="SolveLists.Solved"/>).</param>
    /// <param name="covered">A costly card whose needs a strong item already covers (<see cref="SolveLists.Covered"/>):
    /// no mark unless <paramref name="fed"/> reaches <see cref="FedSources"/>.</param>
    /// <param name="listed">On any need list.</param>
    /// <param name="costsTwoOrMore">Costs 2 or more energy, or X.</param>
    /// <param name="canLink">Has something another card or relic could link with (<see cref="Synergy.CanLink"/>).</param>
    /// <param name="act">1 to 3.</param>
    /// <param name="unfed">Needs a resource nothing owned makes (<see cref="Synergy.Unfed"/>).</param>
    /// <param name="soft">Every need it fills is a soft one (<see cref="SolveLists.Soft"/>).</param>
    /// <param name="fed">How many owned cards and relics make what it depends on (<see cref="Synergy.Feeders"/>);
    /// -1 when it depends on nothing or is unknown. 1 to <see cref="FedSources"/> - 1 makes it barely fed.</param>
    /// <param name="users">How many owned cards use what it makes (<see cref="Synergy.Users"/>); -1 when it needs
    /// something itself, makes nothing countable or is unknown. Exactly 1 makes it <see cref="PickState.BarelyUsed"/>
    /// in place of a need or pairing green.</param>
    /// <param name="noTarget">A discount card with no costly Attack in the deck (<see cref="SolveLists.NoTarget"/>).</param>
    /// <param name="attackCheap">Gets cheaper with Attacks, act 1, Attack-heavy deck (<see cref="SolveLists.CheapWithAttacks"/>).</param>
    /// <param name="noPayoff">Makes Shivs and no Accuracy is owned (<see cref="ShivPayoffs"/>): no mark.</param>
    /// <param name="lateCommon">A Common late in the run (<see cref="LateCommon"/>): a need alone makes it too late.</param>
    /// <param name="freePower">A Sly Power the deck discards freely (<see cref="FreePower"/>): a copy held or enough
    /// of its pairings no longer take its mark away.</param>
    /// <param name="manyCopies">The deck already holds <see cref="CopiesPlenty"/> copies of it: no mark.</param>
    /// <param name="situational">Only works under a play condition (<see cref="Situational"/>): green becomes yellow.</param>
    /// <param name="gamble">A gamble at any time (<see cref="Gambles"/>): always yellow.</param>
    /// <param name="always">The card's own line when it is good in any deck (<see cref="AlwaysGood"/>): yellow with
    /// that line unless something makes it green; a third copy still gets no mark.</param>
    /// <param name="hungry">The line of a card with too little of what it lives on (<see cref="HungryWords"/>):
    /// yellow with that line, never green.</param>
    /// <param name="thin">A thinning card (<see cref="Thinners"/>) offered to a deck with something to thin away
    /// (<see cref="ThinLevel"/> 1 or 2): yellow when nothing else marks it.</param>
    /// <param name="thinStrong">With <paramref name="thin"/>, the deck has plenty to thin away
    /// (<see cref="ThinLevel"/> 2): green unless something else already makes it green.</param>
    /// <param name="heldCopy">The deck already holds a copy: green becomes yellow.</param>
    /// <param name="starStarved">A Star-cost card with too few Star makers behind it (<see cref="Synergy.StarStarved"/>), or a
    /// one-use Focus card with too few orb makers behind it (<see cref="Synergy.FocusEarly"/>), or a Sadness card with
    /// too little Sadness behind it (<see cref="Synergy.SadnessStarved"/>): no mark.</param>
    /// <param name="forgeEarly">A Forge card in a deck that does not lean on Forge yet (<see cref="Synergy.ForgeEarly"/>):
    /// speculative.</param>
    /// <param name="xStarved">An X-cost card with too little energy behind it (<see cref="SolveLists.XStarved"/>): no mark.</param>
    /// <param name="energy">The line of an energy card with costly cards to spend it on (<see cref="EnergyWords"/>).</param>
    /// <param name="energyStrong">With <paramref name="energy"/>, the card is also a strong one: green, not yellow.</param>
    /// <param name="fewSummons">Reanimate with fewer than <see cref="SummonCardsTarget"/> Summon cards in the deck
    /// (<see cref="FewSummons"/>): yellow unless something makes it green.</param>
    /// <param name="summonEnergy">The line of an offered Summon card when the deck has the energy per turn for another
    /// (<see cref="SummonEnergyWords"/>): replaces no mark or a second-copy yellow, never a green, too-late or other yellow.</param>
    /// <param name="feederCards">Distinct deck cards that make what it depends on (<see cref="Synergy.FeederCards"/>);
    /// -1 when it depends on nothing. A pairing green with fewer than <see cref="FeedersNeeded"/> is yellow.</param>
    /// <param name="deckSize">All the cards in the deck, for <see cref="FeedersNeeded"/>.</param>
    /// <param name="otherScaling">A Doom deck and a card that neither makes nor needs Doom but scales damage another
    /// way (<see cref="DamageScaling"/>, <see cref="SelfStacking"/>): its pairing green becomes yellow.</param>
    /// <param name="stacksPower">The offered Power is already owned and its game power stacks its amount (Rule D); with
    /// <paramref name="feederCards"/> of <see cref="FeedersNeeded"/> or more it is yellow instead of blank.</param>
    /// <param name="copies">How many copies of it the deck holds, for the Rule D line.</param>
    /// <param name="stackingLine">The line of a card that stacks a permanent scaling Power (<see cref="StackingScalers"/>):
    /// green whatever the copy count or Block surplus says, a pairing green keeps its own line.</param>
    /// <param name="chorusShort">The <see cref="ChorusShortLine"/> text when the card's only pairing is Cho Chorus (held) and
    /// the deck would hold too few Wah/Ki cards for it after the pick; null otherwise.</param>
    /// <param name="feedersNeeded">Feeding cards a pairing green needs, for a card with its own bar
    /// (<see cref="ChorusFeeders"/>); -1 for <see cref="FeedersNeeded"/>.</param>
    /// <param name="copyCap">The verdict of a card capped by copies held (<see cref="CopyCap"/>); returned as it is.</param>
    /// <param name="littleDraw">The line of a card that wants draw when the deck has too little (<see cref="DrawWords"/>): yellow,
    /// over any green.</param>
    /// <param name="fewCostlyCards">The line of a card that wants costly cards of any type when the deck holds too few
    /// (<see cref="CostlyCardWords"/>): no mark, over any green.</param>
    /// <param name="enough">The deck has enough of what its pairings rest on (<see cref="Enough"/>): a card whose only
    /// reason is a pairing then gets no mark. A need it fills keeps its mark.</param>
    public static CardReasons Judge(string name, IReadOnlyList<string> with, IReadOnlyList<string> needs,
        bool covered, bool listed, bool costsTwoOrMore, bool canLink, int act, bool unfed = false, bool soft = false,
        bool enough = false, int fed = -1, bool noTarget = false, bool attackCheap = false, bool ownedPower = false,
        bool xStarved = false, bool manyCopies = false, bool noPayoff = false, bool lateCommon = false,
        bool freePower = false, bool starStarved = false, bool forgeEarly = false,
        bool voidForm = false, bool situational = false, bool heldCopy = false, bool gamble = false,
        bool thin = false, bool thinStrong = false, string? always = null, string? hungry = null,
        string? enoughBlock = null, string? strong = null, bool strongAgain = false, string? plenty = null,
        string? dicey = null, bool fewSummons = false, string? energy = null, bool energyStrong = false, int users = -1,
        string? summonEnergy = null, int feederCards = -1, int deckSize = 0, bool otherScaling = false,
        bool stacksPower = false, int copies = 0, bool strengthSolve = false, string? situationalLine = null,
        string? fetchLittle = null, string? fewCostly = null, string? firstCopyLine = null, int feedsPayoffs = 0,
        string? stackingLine = null, string? littleDraw = null, CardReasons? copyCap = null, int feedersNeeded = -1, string? chorusShort = null,
        string? arrowShare = null, string? fewCostlyCards = null, bool power = false, bool secondCopyOk = false,
        BareLines? bare = null, bool allSidesUnfed = false)
    {
        // From the act after <see cref="SecondCopyWarnUntilAct"/> a held copy is no "situational, you already have one" (owner,
        // 2026-12-06: from act 2 winners take a card they already hold more often than a new one): the card shows the mark and
        // line it would earn if it were not held. Only the SecondCopy warning is lifted; copies, Powers and Rule D are not.
        bool warnCopy = heldCopy && !secondCopyOk;
        CardReasons Lift(CardReasons r) => summonEnergy != null && !manyCopies && r.State is PickState.Plain or PickState.SecondCopy
            ? new(name, [], [], PickState.SummonEnergy, summonEnergy) : r;
        // Too few costly cards of any type for Danse Macabre (<see cref="CostlyCardWords"/>): a line and no mark, over any green.
        if (fewCostlyCards != null && !manyCopies) return new(name, [], [], PickState.FewCostly, fewCostlyCards);
        // Too little exhaust for Pact's End: a line and no mark, over any green (the same state as too few costly Attacks).
        if (fewCostly != null && !manyCopies && (fewCostly == FewExhaustLine || fewCostly == FewStrikesLine || fewCostly == FewCheapAttacksLine || fewCostly == FewCheapForCostLine ||
            fewCostly.StartsWith("can eat ", StringComparison.Ordinal))) return new(name, [], [], PickState.FewCostly, fewCostly);
        // Rupture held: a line over any mark, and none from the second copy on (draft rule at <see cref="RuptureCap"/>).
        if (copyCap != null) return copyCap;
        // Wants draw and the deck has little: yellow whatever else marked it, a third copy says nothing.
        if (littleDraw != null) return manyCopies ? new(name, [], []) { ManyCopies = true } : new(name, [], [], PickState.AlwaysGood, littleDraw);
        // A card that is situational in any deck is yellow with its own line; a third copy says nothing.
        if (situationalLine != null)
            return manyCopies ? new(name, [], []) { ManyCopies = true } : new(name, [], [], PickState.AlwaysGood, situationalLine);
        // A further copy of a card that is green twice is a soft recommendation with its own line.
        if (plenty != null) return new(name, [], [], PickState.BarelyFed, plenty);
        // A third copy still gets no mark, and a second one stays a soft recommendation unless the card is green twice.
        if (strong != null && !manyCopies)
            return warnCopy && !strongAgain ? Lift(new(name, [], [], PickState.SecondCopy)) : new(name, [], [], PickState.Strong, strong);
        // A fetch card whose targets the deck barely builds up is yellow, outranking a pairing or need green; a third
        // copy stays unmarked.
        if (fetchLittle != null && !manyCopies) return new(name, [], [], PickState.AlwaysGood, fetchLittle);
        // A multi-hit Attack with a permanent Strength maker in the deck is a damage solve (owner quote at
        // <see cref="TemporaryStrength"/>): green for the first copy, yellow for the second, whatever the surplus rules say.
        if (strengthSolve && !manyCopies && (with.Count > 0 || warnCopy))
            return warnCopy ? new(name, [], [], PickState.SecondCopy) : new(name, with, [], PickState.PaysOff);
        // Draft rule, for the owner to approve (owner, 2026-12-02: "Plating scales. The more the better generally speaking.
        // This is an easy 3rd pickup for stone armor."): every copy of a card in <see cref="StackingScalers"/> adds more,
        // so a held copy is green at any count, before the copy and Power rules below.
        if (stackingLine != null && heldCopy) return new(name, [], [], PickState.Strong, stackingLine);
        // Rule D: a Power already owned is blank, unless its power stacks and the deck feeds it enough. It covers the
        // third copy (owner's case: two Shroud held), so it checks the held count, not manyCopies; a fourth stays blank.
        if (ownedPower && !freePower && copies <= CopiesPlenty && stacksPower && feederCards >= FeedersNeeded(deckSize))
            return new(name, [], [], PickState.StacksPower, string.Format(StacksLine, copies, name));
        CardReasons marked = Mark(name, with, needs, covered, listed, costsTwoOrMore, canLink, act, unfed, soft, enough,
            fed, noTarget, attackCheap, ownedPower, xStarved, manyCopies, noPayoff, lateCommon, freePower, starStarved,
            forgeEarly, voidForm, situational, warnCopy, gamble, thin, thinStrong, always, hungry, dicey, fewSummons, energy,
            energyStrong, users, feedsPayoffs, power, deckSize, bare, allSidesUnfed);
        // Owner-approved 2026-12-03 (Ki Chant offered, Cho Chorus held with 2 Wah/Ki cards; owner: "It does synergize but I
        // think leaving this damage on the table for the deck I have to take draw I can't use is bad."). Data: Fool v0.113+
        // runs that ended holding Cho Chorus won 0% with 0-2 Wah/Ki cards (5 runs), 29% with 3-4 (7), 65% with 5+ (20).
        // A card whose only green is Cho Chorus is yellow until the deck holds enough feeders; it outranks feedsPayoffs.
        if (chorusShort != null && !manyCopies && marked.State == PickState.PaysOff)
            return new(name, [], [], PickState.FewFeeders, chorusShort);
        // Rule B outranks Rule A: in a Doom deck a pairing green from another damage-scaling plan is yellow.
        if (otherScaling && !manyCopies && (marked.State == PickState.PaysOff || marked is { State: PickState.Need, With.Count: > 0 }))
            return new(name, [], [], PickState.OtherScaling, OtherScalingLine);
        // Rule A: a pairing green needs enough feeding deck cards; exactly 1 keeps its own line, none (relics only) is left alone.
        // Draft rule, for the owner to approve (owner, 2026-12-02, Inferno with Rupture+ and Tear Asunder held: "With tear
        // asunder in my deck inferno is a great scaling option. I also have a breakthrough already to make it work and a
        // rupture."): a card that feeds a payoff already in the deck keeps its pairing green however few cards feed it.
        // Cho Chorus asks for ChorusFeeders (feedersNeeded) instead of the general count.
        // A Power payoff in play pays all fight, so it needs fewer feeders (<see cref="PowerFeedersNeeded"/>).
        int needed = feedersNeeded >= 0 ? feedersNeeded : power ? PowerFeedersNeeded(deckSize) : FeedersNeeded(deckSize);
        if (marked.State == PickState.PaysOff && feederCards >= 1 && feederCards < needed && feedsPayoffs < 1)
            return feederCards == 1 ? new(name, [], [], PickState.BarelyFed, BarelyFedLine)
                : new(name, [], [], PickState.FewFeeders, string.Format(FewFeedersLine, feederCards, deckSize));
        marked = Lift(marked);
        // A Shoot card sharing the deck's one Arrow is yellow over green and no mark (see <see cref="ShareArrowLine"/>);
        // too late, covered and a third copy stay as they are.
        // It never replaces a card that fills an open all-enemy need (owner, 2026-12-06, Rain Shot with 3 shots held and no all-enemy
        // card: the need green is what the card does on its own).
        if (arrowShare != null && !manyCopies && (marked.Green || marked.State == PickState.Plain) &&
            !(marked.State == PickState.Need && needs.Contains(SolveLists.Multi)))
            return new(name, [], [], PickState.BarelyFed, arrowShare);
        // In act 3 a card nothing feeds is too late, not a maybe (owner, 2026-12-01, Iteration yellow on floor 39:
        // "Nothing in your deck feeds it is a signal in act 3 we probably don't want it this late").
        // It still says why (owner, 2026-12-05, Shroud with no Doom in the deck: "1000% not too late for shrowd. I'm not
        // playing doom."; wording approved the same day).
        if (marked.State == PickState.Unfed && act >= UnfedLateAct) marked = new(name, [], [], PickState.TooLate, UnfedLateLine);
        // A card that wants costly Attacks says the deck has too few instead of too late or no mark; no mark either way.
        if (fewCostly != null && !manyCopies && marked.State is PickState.Plain or PickState.TooLate && !marked.Green)
            return new(name, [], [], PickState.FewCostly, fewCostly);
        // The first copy of a card that is speculative by nature is at least yellow with its own line; a green stays.
        if (firstCopyLine != null && !manyCopies && !marked.Green && marked.State != PickState.SecondCopy)
            return new(name, [], [], PickState.AlwaysGood, firstCopyLine);
        // A first copy of a stacking scaler that nothing else marked is green too, ahead of the Block-surplus line.
        if (stackingLine != null && !marked.Green) return new(name, [], [], PickState.Strong, stackingLine);
        // An unmarked Block card says the deck has enough Block; a third copy says nothing.
        return enoughBlock != null && !manyCopies && marked.State is PickState.Plain or PickState.TooLate && !marked.Green
            ? new(name, [], [], PickState.EnoughBlock, enoughBlock) : marked;
    }

    private static CardReasons Mark(string name, IReadOnlyList<string> with, IReadOnlyList<string> needs,
        bool covered, bool listed, bool costsTwoOrMore, bool canLink, int act, bool unfed, bool soft,
        bool enough, int fed, bool noTarget, bool attackCheap, bool ownedPower,
        bool xStarved, bool manyCopies, bool noPayoff, bool lateCommon,
        bool freePower, bool starStarved, bool forgeEarly,
        bool voidForm, bool situational, bool heldCopy, bool gamble,
        bool thin, bool thinStrong, string? always, string? hungry, string? dicey, bool fewSummons, string? energy, bool energyStrong, int users, int feedsPayoffs = 0,
        bool power = false, int deckSize = 0, BareLines? bare = null, bool allSidesUnfed = false)
    {
        // A gamble is yellow whenever it is offered, never too late; a third copy still gets no mark (owner,
        // 2026-12-01: "It's definitely not too late for hidden gem. That's a speculative (risk) any time card").
        if (gamble) return new(name, [], [], manyCopies ? PickState.Plain : PickState.Gamble) { ManyCopies = manyCopies };
        CardReasons found = Decide(name, with, needs, covered, listed, costsTwoOrMore, canLink, act, unfed, soft, enough,
            fed, noTarget, attackCheap, ownedPower, xStarved, manyCopies, noPayoff, lateCommon, freePower, starStarved,
            forgeEarly, voidForm, users, feedsPayoffs, power, deckSize, bare, allSidesUnfed);
        // A green card drops to a soft recommendation when it only works under a play condition, or when the deck
        // already holds one (owner, 2026-12-01: "Yellow for both I think").
        if (hungry != null && found.State != PickState.Plain)
            return new(name, [], [], PickState.BarelyFed, hungry);
        // A dicey card only loses its green; it is not lifted from no mark or too late.
        if (dicey != null && found.Green) return new(name, [], [], PickState.BarelyFed, dicey);
        if (!found.Green)
        {
            // Reanimate with few Summon cards is yellow whatever else (not) marked it, unless it is a third copy.
            if (fewSummons && !manyCopies) return new(name, [], [], PickState.FewSummons);
            if (always != null && !manyCopies) return new(name, [], [], PickState.AlwaysGood, always);
            // An energy card with costly cards to spend it on (owner, 2026-12-02): green when strong, else yellow. It
            // never replaces a reason the card already earns, only no mark, too late or speculative.
            if (energy != null && !manyCopies && found.State is PickState.Plain or PickState.TooLate or PickState.Speculative)
                return energyStrong ? new(name, [], [], PickState.Strong, energy)
                    : new(name, [], [], PickState.AlwaysGood, energy);
            if (!thin || manyCopies) return found;
            if (thinStrong) return new(name, [], [], PickState.ThinStrong);
            return found.State is PickState.Plain or PickState.TooLate ? new(name, [], [], PickState.Thin) : found;
        }
        if (situational) return new(name, [], [], PickState.Situational);
        return heldCopy ? new(name, [], [], PickState.SecondCopy) : found;
    }

    private static CardReasons Decide(string name, IReadOnlyList<string> with, IReadOnlyList<string> needs,
        bool covered, bool listed, bool costsTwoOrMore, bool canLink, int act, bool unfed, bool soft,
        bool enough, int fed, bool noTarget, bool attackCheap, bool ownedPower,
        bool xStarved, bool manyCopies, bool noPayoff, bool lateCommon,
        bool freePower, bool starStarved, bool forgeEarly, bool voidForm, int users, int feedsPayoffs = 0,
        bool power = false, int deckSize = 0, BareLines? bare = null, bool allSidesUnfed = false)
    {
        // A third copy is never marked (owner, 2026-12-01: "I already have two acrobatics").
        if (manyCopies) return new(name, [], [], PickState.Plain, bare?.Many) { ManyCopies = true };
        // A covered card the deck feeds well is still a candidate (owner, 2026-12-01: Reflex with plenty of discard
        // and one strong draw card held). One that depends on nothing (Demon Form) stays unmarked.
        if (covered && fed < FedSources) return new(name, [], []);
        // An X-cost card with little energy behind it is not a candidate, whatever it pairs with.
        if (xStarved) return new(name, [], [], PickState.Plain, bare?.X);
        // A Star-cost card the deck cannot pay for often enough is not a candidate either (owner, 2026-12-01: "very
        // low on star generation and I can't play enough of them consistently").
        if (starStarved) return new(name, [], [], PickState.Plain, bare?.Star);
        // A second copy of a Power the deck already holds is never marked, whatever it would fill, unless it is a
        // Sly one the deck plays for free.
        if (ownedPower && !freePower) return new(name, [], [], PickState.Plain, bare?.Owned);
        // A card that makes Shivs is no candidate until Accuracy is owned (owner, 2026-12-02: "All Shiv makers"; see
        // ShivPayoffs). Except while it fills the act 1 early damage need: its Shivs are the damage, and that need is
        // its reason, whatever else owned uses Shivs (owner, 2026-12-02, Leading Strike: "Great damage at 1 energy for
        // 11 damage").
        if (noPayoff)
            return needs.Contains(SolveLists.Attack) ? new(name, [], needs, PickState.Need) : new(name, [], []);
        // A Forge card is speculative until the deck leans on Forge, whatever need it would fill (owner, 2026-12-01:
        // "Forge is speculative right now").
        if (forgeEarly) return new(name, [], [], PickState.Speculative);
        if (noTarget) return new(name, [], [], PickState.NoTarget);
        if (needs.Count == 0 && enough && !freePower && with.Count > 0) return new(name, [], [], PickState.Plain, bare?.Enough);
        if (needs.Count > 0 && soft && enough) with = [];
        // Late in the run a Common that fills a need and pairs with nothing is too late (owner, 2026-12-01: "it's
        // late in the game for commons like predator").
        // A deck short on Block cards still wants a Common one (owner, 2026-12-01, Backflip+ on floor 35: "I do
        // agree because I'm lacking block").
        // So does a deck short on multi-enemy damage (owner, 2026-12-01, Crush Under red on floor 27 after an
        // elite left him on 4 HP: "Not enough multi-enemy damage for millipede fight and I got beat up bad").
        if (lateCommon && needs.Count > 0 && with.Count == 0 &&
            !needs.Any(n => SolveLists.BlockNeed(n) || SolveLists.SlowNeed(n) || n == SolveLists.Multi))
            return new(name, [], [], PickState.TooLate);
        // A card that needs nothing itself and has a single owned card to pay it off is speculative, whatever need or
        // pairing would make it green (owner, 2026-12-02: Calcify with Unleash the only Osty attack held).
        // The act 1 early damage need stands on its own: a single owned payoff doesn't make it speculative (owner,
        // 2026-12-02, Leading Strike: "Great damage at 1 energy for 11 damage", with Accuracy its one user).
        // So does the all-enemy need (owner, 2026-12-06, Wah Sweep unmarked with no all-enemy card held: "why not AOE? ... it's
        // synergy but it's also what the card does on its own for us too.").
        // So does an open Block need (owner, 2026-12-07, Jest suggested over Cho Barbs with the deck short on Block and one Cho
        // user held: "Why jest and not cho"): the card's own Block fills it, whatever uses its Melody.
        // So does an open Stars need (owner, 2026-12-09, Shining Strike "only 1 card in your deck uses it" on a deck whose
        // Stars all came from starters: "Shining Strike should count as a Star source"; "Yes, exempt Stars"): a deck short on
        // Star makers is short whatever spends them yet.
        if (users == UsersEnough - 1 && (needs.Count > 0 || with.Count > 0) && !needs.Contains(SolveLists.Attack) &&
            !needs.Contains(SolveLists.Multi) && !needs.Any(SolveLists.BlockNeed) && !needs.Contains(SolveLists.Stars))
            return new(name, [], [], PickState.BarelyUsed);
        // A card that needs every side (<see cref="AllSidesFeeders"/>) with one side missing is unfed whatever need it would fill,
        // though other sides' cards make a pairing.
        if ((needs.Count > 0 || allSidesUnfed) && unfed) return new(name, [], [], PickState.Unfed);
        // A Power needs only max(1, deck / PowerDeckPerSource) makers (owner, 2026-12-06, Violent Chord with one Wah maker: "I get to
        // use the benefit of wah any time because it's a power in play"); a card that is not a Power keeps FedSources. Below the bar a
        // count over 1 says it with the "only N of your M cards" line.
        int fedNeeded = power ? PowerFeedersNeeded(deckSize) : FedSources;
        if ((needs.Count > 0 || with.Count > 0) && fed > 0 && fed < fedNeeded && feedsPayoffs < 1)
            return fed == 1 ? new(name, [], [], PickState.BarelyFed)
                : new(name, [], [], PickState.BarelyFed, string.Format(FewFeedersLine, fed, deckSize));
        if (needs.Count > 0 && soft)
            return with.Count > 0 ? new(name, with, [], PickState.PaysOff) : new(name, [], [], PickState.SoftNeed);
        if (needs.Count > 0) return new(name, with, needs, PickState.Need);
        if (with.Count > 0) return new(name, with, [], PickState.PaysOff);
        if (attackCheap && act == 1) return new(name, [], [], PickState.AttackCheap);
        // Void Form with nothing else going for it is a soft recommendation (owner, 2026-12-01: "Yellow mark").
        if (voidForm) return new(name, [], [], PickState.FreePlays);
        if (act < 2) return new(name, [], []);
        // A costly Common nothing owned uses is too late to build around once the run is late.
        if (canLink)
            return new(name, [], [], !costsTwoOrMore ? PickState.Plain : lateCommon ? PickState.TooLate : PickState.Speculative);
        return new(name, [], [], listed ? PickState.Plain : PickState.TooLate);
    }

    // Owner, 2026-12-06: "Silent needs at least 2 discard sources before you lean heavily into sly... You can still play sly
    // cards for energy so it's not a must but that's the efficient way to do it. The reasons should be clear like we usually
    // have." Below this many discard sources a Sly card is never green or a sure pick, only a soft one, with the discard line.
    public static int SlyLeanSources => Advice.Int("SlyLeanSources");
    public const string DiscardKey = "discard";

    // Owner, 2026-12-06: "As a more scalable rule... 1 discard per 10 cards or so ideal." Draft number, for the owner to approve.
    public static int SlyDeckPerSource => Advice.Int("SlyDeckPerSource");

    /// <summary>The discard sources a Sly card needs in a deck of this size: <see cref="SlyLeanSources"/>, or one per
    /// <see cref="SlyDeckPerSource"/> cards (rounded up) if that is more.</summary>
    public static int SlySourcesNeeded(int deckSize) =>
        Math.Max(SlyLeanSources, SlyDeckPerSource > 0 ? (deckSize + SlyDeckPerSource - 1) / SlyDeckPerSource : 0);

    /// <summary>The line of a Sly card with fewer than <see cref="SlySourcesNeeded"/> discard sources behind it: the existing
    /// "only 1 card" line; null with none (the Unfed / too late rules already speak) or when it has enough.</summary>
    /// <param name="deckSize">All the cards in the deck, the offered one not counted.</param>
    public static string? SlyLeanWords(int makers, int deckSize = 0) =>
        SlyLeanSources <= 0 || makers <= 0 || makers >= SlySourcesNeeded(deckSize) ? null :
        makers == 1 ? DiscardOne : string.Format(DiscardLine, makers);

    // Arrow caps (owner, 2026-12-06): "You CAN take arrow things and when you do you want to rotate them frequently, not have a
    // ton of it. You can't mitigate damage with them so they don't stand on their own like melodies do." Draft numbers, lists
    // and lines, for the owner to approve: once the deck holds this many of a kind, or this many Arrow cards in all, another
    // one gets no mark, says so, and the pick model may only suggest it at 2 bars. A missing or non-positive number turns that
    // cap off. Fills of an open all-enemy, Block or early damage need, and Melodic Shot in a deck with 2 Melody makers, are
    // exempt (CardJudge).
    public const string MelodyKey = "melodies";
    public static int MelodyMakersForShot => 2;

    private static readonly string[] ArrowKinds = ["Shots", "Dislodge", "Aim", "Impaled"];

    /// <summary>The line of an Arrow card the deck already holds enough of; null when it is not an Arrow card or no cap is
    /// reached. A kind's own line wins over the total's. Copies count, upgrades are the same card; the offered card is not
    /// in <paramref name="deck"/>.</summary>
    public static string? ArrowCapWords(string id, IReadOnlyList<string> deck)
    {
        int total = 0;
        string? kindLine = null;
        foreach (string kind in ArrowKinds)
        {
            HashSet<string> members = Advice.Set("Arrow" + kind);
            int held = deck.Count(members.Contains);
            total += held;
            int cap = Advice.Int("Arrow" + kind + "Cap");
            if (members.Contains(id) && cap > 0 && held >= cap) kindLine = string.Format(Advice.Line("Arrow" + kind + "Line"), held);
        }
        if (kindLine != null) return kindLine;
        int totalCap = Advice.Int("ArrowTotalCap");
        bool listed = ArrowKinds.Any(k => Advice.Set("Arrow" + k).Contains(id));
        return listed && totalCap > 0 && total >= totalCap ? string.Format(Advice.Line("ArrowTotalLine"), total) : null;
    }

    // Melody rules (owner, 2026-12-06: "We need to fill in some melody rules... Make sure we have some guidance on how to block
    // and do damage with them based on good runs"). The numbers, sets and lines are drafts for the owner to approve, from one
    // cut of run data: Cho cards are the block, the Wah count drives damage, a third damage payoff hurts. A missing or
    // non-positive number turns that rule off. Copies count, upgrades are the same card; the offered card is not in the deck.
    private static readonly string[] MelodySides = ["MelodyWah", "MelodyCho", "MelodyKi"];

    /// <summary>A card that needs every side at once (<see cref="Advice"/> "MelodyAllSides": card id to the "sets" names of its
    /// sides; Lullaby: a Wah, a Cho and a Ki card in the same turn) is fed by the SMALLEST count of deck cards on any one side:
    /// copies count, a card on two or three sides counts once on each, the sides are never added up, the offered card is not in
    /// the deck. -1 when the card is not listed. Owner, 2026-12-07: "This means EVERY melody (all 3) in the same turn."
    /// Such a card is judged by the ordinary feeder bars (<see cref="FeedersNeeded"/>, <see cref="FedSources"/>), not the lower
    /// Power bars (<see cref="PowerFeedersNeeded"/>): that bar rests on "one maker in play is enough", which is false when
    /// three kinds must meet in one turn.</summary>
    public static int AllSidesFeeders(string id, IReadOnlyList<string> deck) =>
        Advice.Map("MelodyAllSides").TryGetValue(id, out string[]? sides) && sides.Length > 0
            ? sides.Min(side => { HashSet<string> members = Advice.Set(side); return deck.Count(members.Contains); })
            : -1;

    /// <summary>The deck holds <see cref="Advice"/> "MelodyDeckCards" or more Melody cards (a card in two sets counts once) and "MelodyDeckPayoffs" or more Melody payoffs.</summary>
    public static bool MelodyDeck(IReadOnlyList<string> deck)
    {
        int need = Advice.Int("MelodyDeckCards");
        if (need <= 0) return false;
        HashSet<string> all = MelodySides.SelectMany(k => Advice.Set(k)).ToHashSet();
        // Owner, 2026-12-06: "I don't want to guide every fool deck that way necessarily"; then "2 and 2 payoffs probably
        // works as well. Signals they should be ready to steer more into it": the deck must also hold this many cards
        // that pay off Melodies ("MelodyPayoffs"; 0 or missing = no payoff needed).
        int payoffs = Advice.Int("MelodyDeckPayoffs");
        return deck.Count(all.Contains) >= need && (payoffs <= 0 || deck.Count(Advice.Set("MelodyPayoffs").Contains) >= payoffs);
    }

    /// <summary>M1/M2: the line of a Wah or Cho card offered to a Melody deck short of that side; null when none applies.
    /// <paramref name="blockOpen"/> and <paramref name="damageOpen"/> are the deck's open deficits: a Wah card is not nudged
    /// when only Block is open, a Cho card not when only damage is. A card on both sides takes whichever side is short and
    /// not gated; if both, the side matching the open deficit, else Wah.</summary>
    public static string? MelodyShortWords(string id, IReadOnlyList<string> deck, bool blockOpen, bool damageOpen)
    {
        if (!MelodyDeck(deck)) return null;
        int wahCap = Advice.Int("MelodyWahShort"), choCap = Advice.Int("MelodyChoShort");
        int wah = deck.Count(Advice.Set("MelodyWah").Contains), cho = deck.Count(Advice.Set("MelodyCho").Contains);
        bool wahShort = wahCap > 0 && Advice.Set("MelodyWah").Contains(id) && wah < wahCap && !(blockOpen && !damageOpen);
        bool choShort = choCap > 0 && Advice.Set("MelodyCho").Contains(id) && cho < choCap && !(damageOpen && !blockOpen);
        if (wahShort && choShort) choShort = blockOpen && !damageOpen;
        // "no Wah cards", "only 1 Wah card", "only 3 Wah cards".
        static string Short(string key, int n) =>
            n <= 0 ? Advice.Line(key + "None") : n == 1 ? Advice.Line(key + "One") : string.Format(Advice.Line(key + "Line"), n);
        return wahShort ? Short("MelodyWahShort", wah) : choShort ? Short("MelodyChoShort", cho) : null;
    }

    /// <summary>M3: the line of a Melody damage payoff offered to a deck that already holds "MelodyDamagePayoffCap" of them.</summary>
    public static string? MelodyPayoffCapWords(string id, IReadOnlyList<string> deck)
    {
        int cap = Advice.Int("MelodyDamagePayoffCap");
        HashSet<string> members = Advice.Set("MelodyDamagePayoffs");
        int held = deck.Count(members.Contains);
        return cap > 0 && members.Contains(id) && held >= cap ? string.Format(Advice.Line("MelodyDamagePayoffLine"), held) : null;
    }

    // Draft number, for the owner to approve (owner, 2026-12-01: "another abrasive is good since I have lots of draw
    // and discard for sly (effectively free power)"): "lots" is this many deck cards that discard.
    public static int SlyFedSources => Advice.Int("SlyFedSources");

    /// <summary>A Sly Power the deck can discard freely: a second copy is still a candidate.</summary>
    /// <param name="fed">How many owned cards and relics make what it depends on (<see cref="Synergy.Feeders"/>).</param>
    public static bool FreePower(bool power, bool sly, int fed) => power && sly && fed >= SlyFedSources;

    /// <summary>What a Shiv maker makes; a card that makes it wants something owned that pays out for it.</summary>
    public const string Shiv = "shiv";

    /// <summary>The owned items that make a Shiv maker worth taking: Accuracy alone, whatever else pays out for Shivs
    /// (owner, 2026-12-02, Blade Symphony with Knife Trap+ and Fan of Knives owned: "it depends on if they have accuracy
    /// to buff shiv damage"; "These cards only work for my deck not my partners"; then "All Shiv makers").</summary>
    public const string Accuracy = "CARD.ACCURACY";
    public static IReadOnlyList<SynergyItem> ShivPayoffs(IEnumerable<SynergyItem> held) =>
        held.Where(o => o.Id == Accuracy).ToList();

    // Draft number, for the owner to approve: from this floor of the run (counted across acts) a Common is late.
    // The owner called Predator late on floor 29 and took Backflip as a fair pick on floor 19.
    public static int LateFloor => Advice.Int("LateFloor");

    /// <summary>A Common offered on or after <see cref="LateFloor"/>.</summary>
    public static bool LateCommon(bool common, int floor) => common && floor >= LateFloor;

    // Draft number, for the owner to approve: with this many copies in the deck, another copy gets no mark.
    public static int CopiesPlenty => Advice.Int("CopiesPlenty");

    /// <summary>Per-card copy limits below the general <see cref="CopiesPlenty"/> (advice file "MaxCopies", card id to the most copies the
    /// deck should hold). Pagestorm 2: owner, 2026-12-07, four copies suggested in one run ("seemed excessive"); winning runs of the past
    /// 2 months that held it ended with 1 copy in 15 runs and 2 in 2, never more.</summary>
    public static Dictionary<string, int> MaxCopies => Advice.Counts("MaxCopies");

    /// <summary>How many held copies make another copy of this card "too many": <see cref="CopiesPlenty"/>, or the card's
    /// <see cref="MaxCopies"/> when that is lower. An upgraded offer is the same card (the id has no level).</summary>
    public static int CopyLimit(string id) =>
        MaxCopies.TryGetValue(id, out int cap) && cap > 0 ? Math.Min(cap, CopiesPlenty) : CopiesPlenty;

    /// <summary>The held relics whose pairing with this card is an owner rule: Chemical X with an X-cost card, a
    /// <see cref="RelicPairs"/> relic with its card, an <see cref="EnergyCarries"/> relic with a card that grants energy. The names
    /// <see cref="ChemicalXFit"/> and <see cref="RelicFit"/> add to a row's pairings.</summary>
    public static IReadOnlyList<SynergyItem> PairRelics(IEnumerable<SynergyItem> relics, string id, bool costsX, bool grantsEnergy) =>
        relics.Where(r => (r.Id == SolveLists.ChemicalX && costsX) ||
                (RelicPairs.TryGetValue(r.Id, out string[]? cards) && cards.Contains(id)) ||
                (grantsEnergy && EnergyCarries.Contains(r.Id))).ToList();

    /// <summary>Cards whose Power stacks its amount (PowerStackType.Counter) and keeps paying out every turn, so each copy
    /// adds more: from the game code (2026-12-02), the three that apply PlatingPower (Block at the end of each turn).
    /// Not Strength makers (they keep the multi-hit rules) and not the other Counter Powers, which pay per event or
    /// once (Noxious Fumes, Juggernaut, Feel No Pain, Demon Form...).</summary>
    public static HashSet<string> StackingScalers => Advice.Set("StackingScalers");

    /// <summary>HiddenRootsPower is a Counter that applies its amount of Stretch every turn, so each copy adds more
    /// (owner, 2026-12-02, second Hidden Roots offered unmarked: "Hidden roots is great block scaling").</summary>
    public const string HiddenRoots = "CARD.HIDDEN_ROOTS";

    /// <summary>The line for a card in <see cref="StackingScalers"/>; null for any other card.</summary>
    public static string? StackingLineOf(string id) =>
        id == HiddenRoots ? StretchStackingLine : StackingScalers.Contains(id) ? StackingLine : null;

    // Draft rule, line and bar of 4, for the owner to approve (owner, 2026-12-02, Barricade, Hellraiser and Pyre offered with 4
    // Stone Armor, Body Slam and 3 non-Basic Strikes held: "Hellraiser doesn't have enough non-basic strikes to make it worth
    // it."): Hellraiser plays the Strike cards it finds, so it wants this many non-Basic ones; fewer gives a line and no
    // mark, even over a pairing green (the FewCostly state).
    // Draft rule and lines, for the owner to approve (owner, 2026-12-02, Barricade, 4 Stone Armor, Rupture, Tear Asunder, Body Slam
    // held: "This is one deck where I can say any more pickups are highly situational. I have block solved through barricade, and
    // good block cards. I have damage solved through rupture and tear asunder with supporting ways to self damage to scale them.
    // Right now if it's not energy or draw, I'm not interested. All card picks need to be framed in this way - we need to solve
    // for incoming damage mitigation and damage going out."): when Block and damage are both solved (CardJudge.Solved), an offer
    // that adds energy or draw is green, anything else gets no mark. Pillage keeps its yellow cap.
    // Block is solved with Barricade held and no Block need open (the brief also allowed 2 or more real-scaling Block Powers, but
    // that made the same deck solved before Barricade was picked, hiding the Barricade pick the owner called easy). Damage is
    // solved as SolveLists.DamageSolved reads it (unchanged: it already holds for that deck).
    public static string SolvedEnergyLine => Advice.Line("SolvedEnergyLine");
    public static string SolvedDrawLine => Advice.Line("SolvedDrawLine");
    public static string SolvedBothLine => Advice.Line("SolvedBothLine");
    public static string SolvedOnlyLine => Advice.Line("SolvedOnlyLine");
    // Bar of 8 set by the owner (2026-12-02: "8 or so 1 energy or less cards I'd say"); line is a draft for the owner to approve (owner, 2026-12-02, Rage offered with Body Slam and Barricade+ held: "I can't
    // play enough attacks to make rage worth it here."): Rage pays out for each Attack played in a turn, so it wants this many
    // non-Basic Attacks costing 1 or less (X-cost counts as 0); fewer gives a line and no mark, even over a pairing green.
    public const string Rage = "CARD.RAGE";
    public static int RageCheapAttacks => Advice.Int("RageCheapAttacks");
    public static string FewCheapAttacksLine => Advice.Line("FewCheapAttacksLine");
    /// <summary>The line of Rage when the deck holds too few cheap non-Basic Attacks; null when it does not apply.</summary>
    public static string? RageWords(string id, int cheapAttacks) =>
        id == Rage && cheapAttacks < RageCheapAttacks ? FewCheapAttacksLine : null;

    // Owner, 2026-12-02, after a run where it took the whole turn before the big hits: "It's not a big enough block for the
    // energy... it needs enough 1 or zero cost attacks accompanying it to make it worth it." Then: "0 cost are zero cost I
    // guess I mean 1 energy attacks assuming yo don't have extra energy to play something more costly with it." The bar
    // (Rage's 8) and the line are drafts for the owner to approve.
    public const string ExpectAFight = "CARD.EXPECT_A_FIGHT";
    public static int ExpectCheapAttacks => RageCheapAttacks;
    public static int ExpectCost => Advice.Int("ExpectCost");
    /// <summary>Energy left on the turn Expect a Fight is played: each point lets an Attack costing 1 more count.</summary>
    public static int ExpectSpare(double energyPerTurn) => Math.Max(0, (int)Math.Floor(energyPerTurn) - ExpectCost);
    public static string FewCheapForCostLine => Advice.Line("FewCheapForCostLine");
    /// <summary>The line of Expect a Fight when the deck holds too few non-Basic Attacks it makes playable; null when it does not apply.</summary>
    public static string? ExpectWords(string id, int cheapAttacks) =>
        id == ExpectAFight && cheapAttacks < ExpectCheapAttacks ? FewCheapForCostLine : null;
    // Draft rule and line, for the owner to approve (owner, 2026-12-02, Thrash offered with Body Slam and Tear Asunder held: "Thrash
    // doesn't 'use' anything but it can consume my body slam and tear asunder which would actually harm my deck. Thrash wants to eat
    // non-scaling attacks to buff itself but it can eat your good cards in the wrong deck like this."): Thrash exhausts a random Attack
    // from the hand after it hits (CombatCardSelection.NextItem over the hand's Attacks, Thrash.cs), so with any scaling Attack in
    // the deck (a synergy payoff, or on the advice file's solves damage list) it gets a line naming them and no mark, over a pairing green.
    public const string Thrash = "CARD.THRASH";
    public static string CanEatLine => Advice.Line("CanEatLine");
    /// <summary>The line of Thrash when the deck holds scaling Attacks it could exhaust; null when it does not apply.</summary>
    public static string? ThrashWords(string id, IReadOnlyList<string> scalingAttacks) =>
        id == Thrash && scalingAttacks.Count > 0 ? string.Format(CanEatLine, string.Join(", ", scalingAttacks)) : null;
    // Draft rule, cap of 2 and lines, for the owner to approve (owner, 2026-12-02: "Rupture stacks with your 1 rupture doesn't really
    // read good or bad and it's yellow. I'd say no more than 2 of these in your deck. It should flag that we already have one for
    // scaling."): with 1 Rupture held it is yellow and says so; with 2 or more it gets no mark.
    public const string Rupture = "CARD.RUPTURE";
    public static int RuptureCap => Advice.Int("RuptureCap");
    public static string HaveOneLine => Advice.Line("HaveOneLine");
    public static string HaveCapLine => Advice.Line("HaveCapLine");
    /// <summary>Rupture's held-copy verdict, over any green or other yellow; null when it does not apply.</summary>
    public static CardReasons? CopyCap(string name, string id, int copies) =>
        id != Rupture || copies < 1 ? null :
        copies >= RuptureCap ? new(name, [], [], PickState.FewCostly, HaveCapLine) :
        new(name, [], [], PickState.AlwaysGood, HaveOneLine);
    // Hand of Greed is too late from act 3, not before: an act 2 too-late verdict becomes no mark (owner, 2026-12-05:
    // "Hand of greed should say it's too late at act 3 for sure, not so much before.").
    public const string HandOfGreed = "CARD.HAND_OF_GREED";
    public static int GreedLateAct => Advice.Int("GreedLateAct");
    /// <summary>A card that gains Block, gains energy or draws is never called speculative ("nothing in your deck uses it yet"):
    /// it needs no partner (owner, 2026-12-05, on Delay: "wtf do we mean here for delay. It's block and energy").</summary>
    public static CardReasons OwnJob(bool ownJob, CardReasons found) =>
        ownJob && found.State == PickState.Speculative ? new(found.Name, [], []) : found;
    /// <summary>The last act the "situational, you already have one" warning shows in (<see cref="CardJudge"/> stops passing the
    /// held copy to <see cref="Judge"/> after it: owner, 2026-12-06, Cho Limbs with 1 held, a block need and feeders, blank in act 3:
    /// "Why not cho limbs? Basically free block given the amount of ki and wah I have"), and the last act a pairing alone marks
    /// an Attack green. Owner, 2026-12-06, on what strong winning runs took on 984 reward screens: from act 2 a card already
    /// held is taken more often than a new one (25 to 38 in 100 against 11 to 21), and an Attack is taken 12 in 100 in act 2
    /// and 5 in act 3 whatever it pairs with ("All sound good").</summary>
    public static int SecondCopyWarnUntilAct => Advice.Int("SecondCopyWarnUntilAct");
    public static int PairingDamageUntilAct => Advice.Int("PairingDamageUntilAct");
    /// <summary>After those acts: a pairing green on an Attack that neither gains Block, gains energy nor draws becomes no mark. A multi-hit Attack with a Strength maker held keeps its green (owner's
    /// earlier ruling: multi-hit is a Strength payoff).</summary>
    /// <param name="allEnemyOnly">An Attack that hits all enemies, is not multi-hit, and neither gains Block, gains energy nor
    /// draws. From <see cref="AllEnemyLateAct"/> it is too late whatever else the rules found, and is outlined red
    /// (<see cref="LateAllEnemy"/>); from <see cref="AllEnemyIffyAct"/> the all-enemy need alone no longer marks it.</param>
    public static CardReasons LateActs(int act, bool attackOnly, bool allEnemyOnly, CardReasons found) =>
        allEnemyOnly && act >= AllEnemyLateAct ? new(found.Name, [], [SolveLists.Multi], PickState.TooLate)
        : (found.State == PickState.PaysOff && attackOnly && act > PairingDamageUntilAct) ||
          (allEnemyOnly && act >= AllEnemyIffyAct && found.State == PickState.Need && found.With.Count == 0 &&
           found.Solves.All(s => s == SolveLists.Multi))
            ? new(found.Name, [], []) : found;
    /// <summary>Owner, 2026-12-06: "Red can also be for multi attacks (that aren't multi hits) in act 3 with iffy in act 2 for
    /// example as I think the data backs that too." Winning runs took a card marked for the all-enemy need 8 of 107 times in
    /// act 2 and 2 of 58 in act 3; an unmarked all-enemy card 18 and 6 in 100.</summary>
    public static int AllEnemyIffyAct => Advice.Int("AllEnemyIffyAct");
    /// <summary>Owner, 2026-12-07: "Take it before the first elite in act 2 ideally or before decimillipede at the latest. After
    /// that, don't bother. You're fine or already dead." and "I said before the decimillipede if possible." (On 477 OP winning
    /// runs a card suggested only for the open all-enemy need was taken 19 in 100 in late Act 2 and 4 in 100 in Act 3.) True once
    /// the open all-enemy need no longer counts: the encounter in advice "AllEnemyUntilEncounter" (Decimillipede elite) is behind
    /// the player, or it is Act 3. Another Act 2 elite does not end it. An unknown fact (null), or "AllEnemyNeedEnds"
    /// false in the advice file, leaves the need as it was. The red "too late" for an all-enemy-only card (<see cref="LateActs"/>) is separate.</summary>
    public static bool AllEnemyNeedClosed(int act, bool? encounterFought) =>
        Advice.Flag("AllEnemyNeedEnds") && encounterFought is { } done && (act >= 3 || (act == 2 && done));
    public static string AllEnemyUntilEncounter => Advice.Text("AllEnemyUntilEncounter");
    public static int AllEnemyLateAct => Advice.Int("AllEnemyLateAct");
    /// <summary>The too-late verdict <see cref="LateActs"/> gives an all-enemy Attack: one of the two things outlined red.</summary>
    public static bool LateAllEnemy(CardReasons found) => found.State == PickState.TooLate && found.Solves.Contains(SolveLists.Multi);
    public static CardReasons NotLateYet(string id, int act, CardReasons found) =>
        id == HandOfGreed && act < GreedLateAct && found.State == PickState.TooLate ? new(found.Name, [], []) : found;
    // Draft rule and line, for the owner to approve (owner, 2026-12-02, act 3 with Body Slam, Barricade and Unmovable held: "Iron
    // wave too weak for past act 1 I think."): from act 2 Iron Wave gets no mark and says so, over any pairing green.
    public const string IronWave = "CARD.IRON_WAVE";
    public static int WeakLateAct => Advice.Int("WeakLateAct");
    public static string WeakLateLine => Advice.Line("WeakLateLine");
    public static CardReasons? WeakLate(string name, string id, int act) =>
        id == IronWave && act >= WeakLateAct ? new(name, [], [], PickState.FewCostly, WeakLateLine) : null;
    // Draft rule and line, for the owner to approve (owner, 2026-12-02, Inflame+ offered with Rupture held: "Inflame not needed
    // since I have a forever scaling option via rupture - yellow here I think."): Inflame is yellow with Rupture in the deck.
    public const string Inflame = "CARD.INFLAME";
    public static string AlreadyScalesLine => Advice.Line("AlreadyScalesLine");
    public static CardReasons? AlreadyScales(string name, string id, bool ruptureHeld) =>
        id == Inflame && ruptureHeld ? new(name, [], [], PickState.AlwaysGood, AlreadyScalesLine) : null;
    // Draft rule, for the owner to approve; lines owner approved 2026-12-03 (owner, 2026-12-02: "the body slam popped when I only had 1 block card
    // to synergize it with. We should be looking for at least 2 decent block cards."): a good Block card is any deck card
    // past the starters that gains Block or keeps adding it (Shrug It Off, Stone Armor), every copy counted. With 1 Body
    // Slam is yellow, with none it gets no mark.
    public const string BodySlam = "CARD.BODY_SLAM";
    public static int GoodBlockNeeded => Advice.Int("GoodBlockNeeded");
    public static string OneGoodBlockLine => Advice.Line("OneGoodBlockLine");
    public static string NoGoodBlockLine => Advice.Line("NoGoodBlockLine");
    public static CardReasons? FewGoodBlock(string name, string id, int goodBlock) =>
        id != BodySlam || goodBlock >= GoodBlockNeeded ? null
        : goodBlock == 1 ? new(name, [], [], PickState.AlwaysGood, OneGoodBlockLine)
        : new(name, [], [], PickState.FewCostly, NoGoodBlockLine);
    public const string BlockScalingKey = "block scaling";
    public const string Hellraiser = "CARD.HELLRAISER", StrikeKey = "Strike cards";
    public static int HellraiserStrikes => Advice.Int("HellraiserStrikes");
    public static string FewStrikesLine => Advice.Line("FewStrikesLine");
    /// <summary>The line of Hellraiser when the deck holds too few non-Basic Strike cards; null when it does not apply.</summary>
    public static string? StrikeWords(string id, int nonBasicStrikes) =>
        id == Hellraiser && nonBasicStrikes < HellraiserStrikes ? FewStrikesLine : null;

    // Draft rule, line and bar of 3, for the owner to approve (owner, 2026-12-02: "Pyre is alright here but not better than
    // barricade for the current deck setup. Pyre also wants draw which I don't really have right now."): Pyre's energy needs
    // cards to spend it on, so with fewer than this many draw cards it is yellow, over any green. A draw card is one with the
    // game's Cards var (the CardsVar its CardPileCmd.Draw reads) or on the advice file's solves draw list (Powers that draw).
    public const string Pyre = "CARD.PYRE";
    public static int DrawCardsNeeded => Advice.Int("DrawCardsNeeded");
    public static string LittleDrawLine => Advice.Line("LittleDrawLine");
    /// <summary>The line of a card that wants draw when the deck has too little; null when it does not apply.</summary>
    public static string? DrawWords(string id, int drawCards) =>
        id == Pyre && drawCards < DrawCardsNeeded ? LittleDrawLine : null;

    // Draft wording, for the owner to approve.
    public static string StackingLine => Advice.Line("StackingLine");

    /// <summary>Draft, for the owner to approve.</summary>
    public static string StretchStackingLine => Advice.Line("StretchStackingLine");

    /// <summary>The relic that pays out for an Attack, a Skill and a Power played in one turn.</summary>
    public const string RainbowRing = "RELIC.RAINBOW_RING";

    // Draft number, for the owner to approve (owner, 2026-12-01: the ring wants "low energy powers to go with your
    // low energy attacks and skills"): a Power pairs with the ring when it costs this much or less.
    public static int RingPowerCost => Advice.Int("RingPowerCost");

    /// <summary>The pairings with Rainbow Ring put right: the Strength it gives pairs with nothing, and the ring
    /// pairs only with a Power cheap enough to play beside an Attack and a Skill.</summary>
    /// <param name="ring">The ring's name as the pairings show it; null when the player doesn't hold it.</param>
    /// <param name="unfed">The Power needs a resource nothing owned makes (<see cref="Synergy.Unfed"/>), Accuracy
    /// with no Shivs: playing it does nothing, so the ring is no reason to take it.</param>
    public static IReadOnlyList<string> RingFit(IReadOnlyList<string> with, string? ring, bool power, bool costsX,
        int cost, bool unfed = false)
    {
        if (ring == null) return with;
        List<string> kept = with.Where(name => name != ring).ToList();
        if (power && !costsX && cost <= RingPowerCost && !unfed) kept.Add(ring);
        return kept;
    }

    /// <summary>The pairings with Chemical X added: every X-cost card pairs with it, named first (owner, 2026-12-06, hard rule:
    /// "any deck with chemical X relic likes X cost"). <see cref="SolveLists.XStarved"/> already never starves an X-cost card
    /// with the relic held; this gives the card the pairing line, once.</summary>
    /// <param name="chemicalX">Chemical X's name as the pairings show it; null when the player doesn't hold it.</param>
    public static IReadOnlyList<string> ChemicalXFit(IReadOnlyList<string> with, string? chemicalX, bool costsX) =>
        chemicalX == null || !costsX || with.Contains(chemicalX) ? with : [chemicalX, .. with];

    /// <summary>Held relics that make a named card a pick by themselves, relic id to card ids (advice file "RelicPairs"). Ice Cream
    /// with Borrowed Time: the energy it gives carries over to the next turn, when its "cards cost 1 more" is gone (IceCream.cs,
    /// BorrowedTime.cs; owner, 2026-12-07, Borrowed Time offered with Ice Cream held and Skip suggested: "Icecream means this card is
    /// always" good).</summary>
    public static Dictionary<string, string[]> RelicPairs => Advice.Map("RelicPairs");

    /// <summary>The pairings with each held <see cref="RelicPairs"/> relic of this card added, named first, as
    /// <see cref="ChemicalXFit"/> does for X-cost cards.</summary>
    /// <param name="grantsEnergy">The card is on the energy list and the deck meets its condition: it pairs with every held
    /// <see cref="EnergyCarries"/> relic (owner, 2026-12-07: "anything that grants energy likes icecream since it makes energy carry
    /// between turns").</param>
    public static IReadOnlyList<string> RelicFit(IReadOnlyList<string> with, IEnumerable<SynergyItem> relics, string id,
        bool grantsEnergy = false)
    {
        foreach (SynergyItem relic in relics)
            if (((RelicPairs.TryGetValue(relic.Id, out string[]? cards) && cards.Contains(id)) ||
                 (grantsEnergy && EnergyCarries.Contains(relic.Id))) && !with.Contains(relic.Name))
                with = [relic.Name, .. with];
        return with;
    }

    /// <summary>The Power that makes a played Skill Sly, so a later discard plays it for free.</summary>
    public const string MasterPlanner = "CARD.MASTER_PLANNER";

    // Draft number, for the owner to approve (owner, 2026-12-01, Outbreak at 3 energy: "synergizes very well with
    // poison and master planner"): a Skill pairs with Master Planner when it costs this much or more.
    public static int PlannerSkillCost => Advice.Int("PlannerSkillCost");

    /// <summary>The pairings with Master Planner added: a costly Skill pairs with it, named first.</summary>
    /// <param name="planner">Master Planner's name as the pairings show it; null when the deck doesn't hold it.</param>
    public static IReadOnlyList<string> PlannerFit(IReadOnlyList<string> with, string? planner, bool skill,
        bool costsX, int cost)
    {
        if (planner == null || !skill || costsX || cost < PlannerSkillCost || with.Contains(planner)) return with;
        return [planner, .. with];
    }

    /// <summary>One screen, one kind of mark (owner, 2026-12-02: "it's not helpful when we recommend everything too
    /// often"; on their own reward screens two or more cards were marked on 69%). With a green card on offer the
    /// yellow ones lose their mark and their line, and of the green ones only the strongest kind stays: a card the
    /// deck feeds by its own count (<see cref="PickState.Strong"/>, <see cref="PickState.ThinStrong"/>), then one
    /// that fills a need, then one that only links. Red and the lines without a mark stay. Not for the shop, where
    /// several cards can be bought.</summary>
    public static List<CardReasons> OneKind(IReadOnlyList<CardReasons> offered)
    {
        if (!offered.Any(c => c.Green)) return offered.ToList();
        int best = offered.Where(c => c.Green).Min(c => GreenRank(c.State));
        return offered.Select(c => c.Green
            ? GreenRank(c.State) == best ? c : new CardReasons(c.Name, [], [])
            : c.State is PickState.TooLate or PickState.EnoughBlock or PickState.FewCostly or PickState.Plain ? c
            : new CardReasons(c.Name, [], [])).ToList();
    }

    private static int GreenRank(PickState state) => state switch
    {
        PickState.Strong or PickState.ThinStrong or PickState.Data => 0,
        PickState.Need => 1,
        _ => 2,
    };

    /// <summary>Skipping is the suggestion when the act is 2 or 3 and no offered card is green or good in any deck
    /// (<see cref="AlwaysGood"/>; owner, 2026-12-01: "Declining free powers and free energy is crazy here").</summary>
    public static bool SkipIsGood(int act, IEnumerable<CardReasons> offered) =>
        act >= 2 && !offered.Any(c => c.Green || c.State == PickState.AlwaysGood);

    /// <summary>
    /// A card green by a count from this deck goes on top (draft order; owner, 2026-12-01, Compile Driver offered
    /// beside Skim+: "given I have capacitor a few times and the orb spread I have, the odds are compile driver is
    /// better than upgraded skim"). Then the other green cards, the one with the most reasons first; then the
    /// speculative ones, then the too-late ones. A plain card gets no line.
    /// </summary>
    public static string Words(IEnumerable<CardReasons> offered)
    {
        List<CardReasons> cards = offered.ToList();
        List<string> lines = cards.Where(c => c.State == PickState.Strong).Select(c => Line(c.Name, c.Detail ?? ""))
            .Concat(cards.Where(c => c.State == PickState.Data && c.Detail != null).Select(c => Line(c.Name, c.Detail!)))
            .Concat(cards.Where(c => c.Green && c.Count > 0).OrderByDescending(c => c.Count).Select(Line))
            .Concat(cards.Where(c => c.State == PickState.ThinStrong).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.Speculative).Select(c => Line(c.Name, SpeculativeLine)))
            .Concat(cards.Where(c => c.State == PickState.Unfed).Select(c => Line(c.Name, UnfedLine)))
            .Concat(cards.Where(c => c.State == PickState.BarelyFed).Select(c => Line(c.Name, c.Detail ?? BarelyFedLine)))
            .Concat(cards.Where(c => c.State == PickState.BarelyUsed).Select(c => Line(c.Name, BarelyUsedLine)))
            .Concat(cards.Where(c => c.State == PickState.FewFeeders).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.OtherScaling).Select(c => Line(c.Name, OtherScalingLine)))
            .Concat(cards.Where(c => c.State == PickState.StacksPower).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.NoTarget).Select(c => Line(c.Name, NoTargetLine)))
            .Concat(cards.Where(c => c.State == PickState.SoftNeed).Select(c => Line(c.Name, c.Detail ?? SoftLine)))
            .Concat(cards.Where(c => c.State == PickState.FewSummons).Select(c => Line(c.Name, FewSummonsLine)))
            .Concat(cards.Where(c => c.State == PickState.SummonEnergy).Select(c => Line(c.Name, c.Detail ?? SummonEnergyLine)))
            .Concat(cards.Where(c => c.State == PickState.AttackCheap).Select(c => Line(c.Name, AttackCheapLine)))
            .Concat(cards.Where(c => c.State == PickState.FreePlays).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.Situational).Select(c => Line(c.Name, SituationalLine)))
            .Concat(cards.Where(c => c.State == PickState.SecondCopy).Select(c => Line(c.Name, SecondCopyLine)))
            .Concat(cards.Where(c => c.State == PickState.Gamble).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.AlwaysGood).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.Thin).Select(c => Line(c.Name, c.Detail ?? "")))
            .Concat(cards.Where(c => c.State == PickState.TooLate).Select(c => Line(c.Name, c.Detail ?? TooLateLine)))
            .Concat(cards.Where(c => c.State == PickState.FewCostly).Select(c => Line(c.Name, c.Detail ?? FewCostlyLine)))
            // An unmarked row that still has a line to say: a capped Arrow card (ArrowCapWords), or one of the rows that come back
            // unmarked with a reason (<see cref="BareLines"/>).
            .Concat(cards.Where(c => c.State == PickState.Plain && c.Detail != null).Select(c => Line(c.Name, c.Detail!)))
            .ToList();
        // Block the deck has enough of is said under whatever else there is to say, "nothing" included.
        List<string> block = cards.Where(c => c.State == PickState.EnoughBlock).Select(c => Line(c.Name, c.Detail ?? "")).ToList();
        if (block.Count > 0) return string.Join("\n", [.. lines.Count == 0 ? [Nothing] : lines, .. block]);
        return lines.Count == 0 ? Nothing : string.Join("\n", lines);
    }

    /// <summary>The words after the card's name in its tip line; null when it has no line.</summary>
    public static string? LineText(CardReasons card)
    {
        string prefix = Line(card.Name, "");
        string words = Words([card]);
        return words.StartsWith(prefix, StringComparison.Ordinal) && !words.Contains('\n') ? words[prefix.Length..] : null;
    }

    private static string Line(CardReasons card)
    {
        List<string> parts = [];
        if (card.With.Count > 0)
            parts.Add("synergizes with " + string.Join(", ", card.With.Take(MaxNames)) +
                      (card.With.Count > MaxNames ? $" +{card.With.Count - MaxNames}" : ""));
        parts.AddRange(card.Solves.Select(SolveWords).OfType<string>());
        return Line(card.Name, string.Join("; ", parts));
    }

    private static string Line(string name, string words) => $"[gold]{name}[/gold]: {words}";
}
