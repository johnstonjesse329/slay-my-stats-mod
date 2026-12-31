using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

namespace SlayMyStats.SlayMyStatsCode;

/// <summary>A card or relic, with the name its tips show.</summary>
/// <param name="Roll">For a card whose text is rolled per copy (Mad Science), the two saved numbers as "type.rider";
/// its row is then that roll's, never the card's every-roll row.</param>
public sealed record SynergyItem(string Id, string Name, bool Relic = false, bool Upgraded = false, string? Roll = null);

/// <summary>Something one item gives and another uses, with the names of the items at the other end.</summary>
/// <param name="Tag">The key as the file writes it ("power:Vulnerable"); <c>Key</c> is its label.</param>
public sealed record SynergyLink(string Key, IReadOnlyList<string> Names, string Tag = "");

/// <summary>
/// How a card or relic connects to what the player owns, read from the site's synergy file the way its deck view
/// reads it: what the item wants that the deck and relics supply, what it gives that they use, and for a card the
/// archetypes it belongs to, each with the deck's cards of that archetype (every copy, the card itself too). No
/// Godot or game code.
/// </summary>
public sealed record Synergy(
    IReadOnlyList<SynergyLink> Wants, IReadOnlyList<SynergyLink> Gives, IReadOnlyList<SynergyLink> Archetypes)
{
    // A synergy row is [what the item makes, what it needs].
    private const int Makes = 0, Needs = 1;

    /// <summary>Null when there is no connection and no archetype to show.</summary>
    /// <param name="character">The player's character, as "IRONCLAD".</param>
    /// <param name="owned">The player's deck and relics. The item itself never counts toward a link.</param>
    /// <param name="leaveOut">Keys, as the file writes them ("power:Vigor"), that make no link here.</param>
    public static Synergy? Of(JsonObject data, string character, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        IReadOnlySet<string>? leaveOut = null)
    {
        if (data["synergy"] is not { } table) return null;
        HashSet<string> basic = Strings(data["basic"]).ToHashSet();
        List<(SynergyItem Item, ParsedRow? Row)> others =
            owned.Where(o => o.Id != item.Id).Select(o => (o, Row(table, o))).ToList();

        // Every deck starts with its starter cards and relics, so a link that rests on starters alone says nothing, for
        // a new card too: starters may be named in a link an added card already supports, never be its basis. This replaces the 2026-12-02 call that a new card's link to a starter alone counts.
        HashSet<string> starters = [.. basic, .. PickReasons.StarterRelics];
        List<SynergyLink> Links(ParsedRow? row, int mine, int theirs) => Strings(row?[mine])
            .Where(key => leaveOut?.Contains(key) != true)
            .Order(StringComparer.Ordinal)
            .Select(key => (Key: key, Matches: others.Where(o => Strings(o.Row?[theirs]).Contains(key))
                .Select(o => o.Item).DistinctBy(o => o.Id).ToList()))
            .Where(l => l.Matches.Count > 0 &&
                        !l.Matches.All(m => starters.Contains(m.Id)))
            .Select(l => new SynergyLink(Label(l.Key), l.Matches.Select(m => m.Name).ToList(), l.Key))
            .ToList();

        ParsedRow? own = Row(table, item);
        List<SynergyLink> wants = Links(own, Needs, Makes), gives = Links(own, Makes, Needs);
        List<SynergyLink> archetypes = [];
        if (!item.Relic && data["archetypes"]?[character] is JsonObject all)
            foreach (var (name, archetype) in all)
            {
                HashSet<string> cards = Strings(archetype?["cards"]).ToHashSet();
                if (!cards.Contains(item.Id)) continue;
                archetypes.Add(new SynergyLink(name,
                    owned.Where(o => !o.Relic && cards.Contains(o.Id)).Select(o => o.Name).ToList()));
            }
        return wants.Count + gives.Count + archetypes.Count == 0 ? null : new Synergy(wants, gives, archetypes);
    }

    /// <summary>
    /// For each link the card gets by feeding an owned item, how many cards in the deck (every copy, relics not
    /// counted) give the same thing. A link the card gets by being fed (it wants what the deck gives) counts 0:
    /// that pairing never says "enough". Empty when there are no links.
    /// </summary>
    /// <param name="links">The card's links (<see cref="Of"/>).</param>
    /// <param name="deck">The deck's cards.</param>
    public static IReadOnlyList<int> Supply(JsonObject data, Synergy? links, IReadOnlyList<SynergyItem> deck)
    {
        if (links == null || data["synergy"] is not { } table) return [];
        return links.Wants.Select(_ => 0).Concat(links.Gives.Select(link =>
            deck.Count(d => !d.Relic && Strings(Row(table, d)?[Makes]).Contains(link.Tag)))).ToList();
    }

    /// <summary>True when the item makes or needs something another card or relic could link with.</summary>
    /// <param name="leaveOut">Keys that make no link here.</param>
    public static bool CanLink(JsonObject data, SynergyItem item, IReadOnlySet<string>? leaveOut = null) =>
        data["synergy"] is { } table && Row(table, item) is { } row &&
        Strings(row[Makes]).Concat(Strings(row[Needs])).Any(key => leaveOut?.Contains(key) != true);

    /// <summary>
    /// What the item depends on: what its row says it needs, plus Forge for a card that changes the Sovereign Blade.
    /// The blade only exists once something has Forged, and the table leaves that out for some of these cards (Parry).
    /// </summary>
    private static List<string> Depends(ParsedRow row)
    {
        List<string> needs = Strings(row[Needs]).ToList();
        if (Strings(row[Makes]).Contains(BladeUpgrades) && !needs.Contains(Forge)) needs.Add(Forge);
        return needs;
    }

    /// <summary>
    /// Whether a key the row depends on counts as a real dependency rather than a boost. Vulnerable is a real one when
    /// counting the deck cards that feed the card (<paramref name="feeding"/>: Bully, Cruelty), and for <see cref="Unfed"/>
    /// only on a card that makes nothing and just multiplies it (Cruelty does nothing alone); a card that makes something
    /// works without it. Strength, Dexterity, Focus and Weak stay boosts.
    /// </summary>
    private static bool Real(ParsedRow row, string key, Func<string, bool> boost, bool feeding) =>
        !OnHand(key) && (!boost(key) || (key == VulnerableKey && (feeding || Strings(row[Makes]).Count() == 0)));

    /// <summary>
    /// Keys every deck that wants them already has, so no card depends on a deck card for them. Arrows: every Fool fight
    /// starts with one Arrow (game: Fool.BaseArrowSlotCount = 1), and another character that takes a Shoot card gets a
    /// slot too (CardPile), so a Shoot card can always fire. Quiver and the like still link with Shoot cards.
    /// </summary>
    private static bool OnHand(string key) => key == ArrowsKey;

    private const string VulnerableKey = "power:Vulnerable";

    private const string BladeUpgrades = "blade upgrades", Forge = "forge";

    /// <summary>
    /// True when the item needs a resource and nothing supplies anything it needs: not the owned cards and relics,
    /// and not the item itself.
    /// </summary>
    /// <param name="boost">Keys that make an item better but that it works without; alone they never count.</param>
    /// <param name="leaveOut">Keys that make no link here.</param>
    public static bool Unfed(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        Func<string, bool> boost, IReadOnlySet<string>? leaveOut = null)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return false;
        List<string> needs = Depends(row).Where(key => leaveOut?.Contains(key) != true).ToList();
        if (!needs.Any(k => Real(row, k, boost, false))) return false;
        HashSet<string> made = owned.SelectMany(o => Strings(Row(table, o)?[Makes])).Concat(Strings(row[Makes]))
            .ToHashSet();
        // A boost on hand feeds nothing the card depends on.
        return !needs.Where(key => Real(row, key, boost, false)).Any(made.Contains);
    }

    /// <summary>True when the item makes at least one key that is not <paramref name="ignore"/>d.</summary>
    public static bool MakesBesides(JsonObject data, SynergyItem item, Func<string, bool> ignore) =>
        data["synergy"] is { } table && Row(table, item) is { } row && Strings(row[Makes]).Any(key => !ignore(key));

    /// <summary>
    /// The tags the item gives that at least <paramref name="min"/> deck cards (relics not counted, the item's own id
    /// aside, every copy counted: two Pagestorm are two payoffs) need: a deck built around that resource.
    /// </summary>
    public static HashSet<string> PlanTags(JsonObject data, Synergy? links, IReadOnlyList<SynergyItem> deck,
        string itemId, int min)
    {
        HashSet<string> plans = [];
        if (links == null || data["synergy"] is not { } table) return plans;
        foreach (SynergyLink link in links.Gives)
            if (deck.Count(d => !d.Relic && d.Id != itemId && Strings(Row(table, d)?[Needs]).Contains(link.Tag)) >= min)
                plans.Add(link.Tag);
        return plans;
    }

    /// <summary>
    /// The tags the item gives that a held per-card payoff (a card that triggers once for every card of the tag, see
    /// <see cref="PickReasons.PerCardPayoffs"/>) is waiting on: one copy is enough to make more of them never surplus.
    /// </summary>
    public static HashSet<string> PerCardTags(Synergy? links, IReadOnlyList<SynergyItem> deck,
        IReadOnlyDictionary<string, string[]> perCard)
    {
        HashSet<string> tags = [];
        if (links == null) return tags;
        foreach (SynergyLink link in links.Gives)
            if (deck.Any(d => !d.Relic && perCard.TryGetValue(d.Id, out string[]? t) && t.Length > 0 && t[0] == link.Tag))
                tags.Add(link.Tag);
        return tags;
    }

    /// <summary>
    /// True when everything the item depends on (as <see cref="Feeders"/> reads it) is a trigger every deck already has
    /// from its starter cards (<paramref name="universal"/>, like gaining Block or playing an Attack): counting the deck's
    /// cards for it says nothing.
    /// </summary>
    public static bool UniversalOnly(JsonObject data, SynergyItem item, Func<string, bool> boost,
        IReadOnlySet<string> universal, IReadOnlySet<string>? leaveOut = null)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return false;
        List<string> needs = Depends(row)
            .Where(key => leaveOut?.Contains(key) != true && Real(row, key, boost, true)).ToList();
        return needs.Count > 0 && needs.All(universal.Contains);
    }

    /// <summary>
    /// The link behind the smallest supply (the one the "enough" line counts): its tag, the cards it feeds and how many deck
    /// cards give it; null when the card has no giving link. Same order as <see cref="Supply"/>.
    /// </summary>
    public static (SynergyLink Link, int Count)? FewestSupply(Synergy? links, IReadOnlyList<int> supply)
    {
        if (links == null || supply.Count == 0) return null;
        int wants = links.Wants.Count, at = -1;
        for (int i = wants; i < supply.Count; i++)
            if (at < 0 || supply[i] < supply[at]) at = i;
        // Wants count 0 in Supply, so the plain minimum (what the line counts) is 0 when the card wants something.
        return at < 0 || supply.Min() != supply[at] ? null : (links.Gives[at - wants], supply[at]);
    }

    /// <summary>True when the item is a payoff: what its row depends on holds at least one key that is not left out and
    /// not a boost (the same dependency <see cref="Unfed"/> and <see cref="Feeders"/> read).</summary>
    /// <param name="boost">Keys that make an item better but that it works without; alone they never count.</param>
    /// <param name="leaveOut">Keys that make no link here.</param>
    public static bool IsPayoff(JsonObject data, SynergyItem item, Func<string, bool> boost,
        IReadOnlySet<string>? leaveOut = null) =>
        data["synergy"] is { } table && Row(table, item) is { } row &&
        Depends(row).Any(key => leaveOut?.Contains(key) != true && !boost(key) && !OnHand(key));

    /// <summary>
    /// How many owned cards and relics make at least one resource the item depends on (what it wants that is not a
    /// boost and not left out); the item itself, and other copies of it, never count. -1 when it depends on nothing.
    /// </summary>
    /// <param name="boost">Keys that make an item better but that it works without; they are no dependency.</param>
    /// <param name="leaveOut">Keys that make no link here.</param>
    public static int Feeders(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        Func<string, bool> boost, IReadOnlySet<string>? leaveOut = null)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return -1;
        HashSet<string> needs = Depends(row)
            .Where(key => leaveOut?.Contains(key) != true && Real(row, key, boost, true)).ToHashSet();
        if (needs.Count == 0) return -1;
        return owned.Count(o => o.Id != item.Id && Strings(Row(table, o)?[Makes]).Any(needs.Contains));
    }

    /// <summary>
    /// How many distinct deck cards (relics not counted, copies counted once, the item's own id aside) make at least one
    /// resource the item depends on, as <see cref="Feeders"/> reads it; -1 when it depends on nothing or is unknown.
    /// </summary>
    /// <param name="boost">Keys that make an item better but that it works without; they are no dependency.</param>
    /// <param name="leaveOut">Keys that make no link here.</param>
    public static int FeederCards(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        Func<string, bool> boost, IReadOnlySet<string>? leaveOut = null)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return -1;
        HashSet<string> needs = Depends(row)
            .Where(key => leaveOut?.Contains(key) != true && Real(row, key, boost, true)).ToHashSet();
        if (needs.Count == 0) return -1;
        return owned.Where(o => !o.Relic && o.Id != item.Id && Strings(Row(table, o)?[Makes]).Any(needs.Contains))
            .DistinctBy(o => o.Id).Count();
    }

    /// <summary>
    /// Like <see cref="FeederCards"/>, but only real scaling counts: a distinct
    /// deck card that is a Power (<paramref name="isPower"/>) making what the item depends on, or one of
    /// <paramref name="alsoScales"/> (Barricade) whose own row needs it. Plain cards that make the key do not count.
    /// -1 when the item depends on nothing or is unknown.
    /// </summary>
    public static int ScalingCards(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        Func<string, bool> boost, IReadOnlySet<string>? leaveOut, Func<SynergyItem, bool> isPower,
        IReadOnlySet<string> alsoScales)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return -1;
        HashSet<string> needs = Depends(row)
            .Where(key => leaveOut?.Contains(key) != true && Real(row, key, boost, true)).ToHashSet();
        if (needs.Count == 0) return -1;
        return owned.Where(o => !o.Relic && o.Id != item.Id &&
                ((isPower(o) && Strings(Row(table, o)?[Makes]).Any(needs.Contains)) ||
                 (alsoScales.Contains(o.Id) && Strings(Row(table, o)?[Needs]).Any(needs.Contains))))
            .DistinctBy(o => o.Id).Count();
    }

    /// <summary>
    /// How many distinct non-Basic deck cards (relics not counted, the item's own id aside) need something the item
    /// makes, boosts and left-out keys set aside: the payoffs the item feeds, whatever the item itself depends on.
    /// </summary>
    public static int PayoffsFed(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        Func<string, bool> boost, IReadOnlySet<string>? leaveOut, Func<string, bool> basic)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return 0;
        HashSet<string> makes = Strings(row[Makes])
            .Where(k => leaveOut?.Contains(k) != true && !boost(k)).ToHashSet();
        if (makes.Count == 0) return 0;
        return owned.Where(o => !o.Relic && o.Id != item.Id && !basic(o.Id) &&
                Strings(Row(table, o)?[Needs]).Any(makes.Contains)).DistinctBy(o => o.Id).Count();
    }

    /// <summary>True when some owned card needs <paramref name="key"/> (a payoff for it).</summary>
    public static bool AnyNeeds(JsonObject data, IReadOnlyList<SynergyItem> owned, string key) =>
        data["synergy"] is { } table && owned.Any(o => !o.Relic && Strings(Row(table, o)?[Needs]).Contains(key));

    /// <summary>True when the item makes or needs any key that <paramref name="match"/>es.</summary>
    public static bool Touches(JsonObject data, SynergyItem item, Func<string, bool> match) =>
        data["synergy"] is { } table && Row(table, item) is { } row &&
        Strings(row[Makes]).Concat(Strings(row[Needs])).Any(match);

    /// <summary>True when the item both makes and needs the same key that <paramref name="match"/>es: it feeds itself
    /// (Hang makes and needs its own power).</summary>
    public static bool Stacks(JsonObject data, SynergyItem item, Func<string, bool> match) =>
        data["synergy"] is { } table && Row(table, item) is { } row &&
        Strings(row[Makes]).Any(k => match(k) && Strings(row[Needs]).Contains(k));

    /// <summary>
    /// For an item that needs nothing itself (no dependency left once boosts and left-out keys are set aside) and
    /// makes something: how many owned cards (relics not counted; every copy, the item's own id aside) need at least
    /// one of the keys it makes, boosts and left-out keys set aside. -1 when the item depends on something or has
    /// nothing it makes to count, or is unknown (the speculative-pick rule does not apply).
    /// </summary>
    /// <param name="boost">Keys that make an item better but that it works without; they count for nothing here.</param>
    /// <param name="leaveOut">Keys that make no link here.</param>
    public static int Users(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned,
        Func<string, bool> boost, IReadOnlySet<string>? leaveOut = null)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return -1;
        bool Counts(string key) => leaveOut?.Contains(key) != true && !boost(key);
        if (Depends(row).Any(Counts)) return -1;
        // A card that also feeds on what it makes is a payoff for the other makers, not a maker waiting on users
        //.
        if (Strings(row[Makes]).Intersect(Strings(row[Needs])).Any(k => leaveOut?.Contains(k) != true)) return -1;
        HashSet<string> makes = Strings(row[Makes]).Where(Counts).ToHashSet();
        if (makes.Count == 0) return -1;
        return owned.Count(o => !o.Relic && o.Id != item.Id && Strings(Row(table, o)?[Needs]).Any(makes.Contains));
    }

    /// <summary>True when the item's own row needs <paramref name="key"/> (it pays off what makes that key).</summary>
    public static bool ItemNeeds(JsonObject data, SynergyItem item, string key) =>
        data["synergy"] is { } table && Strings(Row(table, item)?[Needs]).Contains(key);

    /// <summary>How many owned cards and relics, copies counted and the item's own aside, make <paramref name="key"/>.</summary>
    public static int MakerCount(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, string key) =>
        data["synergy"] is not { } table ? 0 :
        owned.Count(o => o.Id != item.Id && Strings(Row(table, o)?[Makes]).Contains(key));

    /// <summary>How many of <paramref name="kinds"/> of Orb the owned items other than <paramref name="item"/> make.</summary>
    public static int OrbKinds(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, IEnumerable<string> kinds) =>
        data["synergy"] is not { } table ? 0 :
        kinds.Count(kind => owned.Any(o => o.Id != item.Id && Strings(Row(table, o)?[Makes]).Contains(kind + " passive")));

    /// <summary>The owned cards and relics that make any of <paramref name="keys"/>, each once.</summary>
    public static IReadOnlyList<SynergyItem> Makers(JsonObject data, IReadOnlyList<SynergyItem> owned,
        IReadOnlySet<string> keys) => data["synergy"] is not { } table ? [] :
        owned.Where(o => Strings(Row(table, o)?[Makes]).Any(keys.Contains)).DistinctBy(o => o.Id).ToList();

    /// <summary>The tags the item makes, as every other read of its row sees them (its own upgrade or roll, the Arrow rule, the advice
    /// file's sometimesMakes). On a table made by <see cref="SourceGate"/> for a deck, the tags the deck does not earn are already gone.</summary>
    public static IReadOnlyList<string> MadeTags(JsonObject data, SynergyItem item) =>
        data["synergy"] is not { } table ? [] : Strings(Row(table, item)?[Makes]).ToList();

    /// <summary>The owned cards (relics not counted) that need <paramref name="key"/>, each once.</summary>
    public static IReadOnlyList<SynergyItem> Needing(JsonObject data, IReadOnlyList<SynergyItem> owned, string key) =>
        data["synergy"] is not { } table ? [] :
        owned.Where(o => !o.Relic && Strings(Row(table, o)?[Needs]).Contains(key)).DistinctBy(o => o.Id).ToList();

    /// <summary>True when the item makes <paramref name="key"/>, doesn't use it itself, and no owned card or relic
    /// uses it either.</summary>
    public static bool NoPayoff(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, string key)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return false;
        if (!Strings(row[Makes]).Contains(key) || Strings(row[Needs]).Contains(key)) return false;
        return !owned.Any(o => Strings(Row(table, o)?[Needs]).Contains(key));
    }

    /// <summary>True when the item costs Stars (whether or not it makes some back) and the deck's Star-cost cards (this one
    /// included) outnumber the owned cards and relics that make Stars, or its own cost is <paramref name="perMaker"/>
    /// Stars or more for each of those makers. Draft rule.</summary>
    /// <param name="cost">The Stars the item costs; 0 when unknown.</param>
    public static bool StarStarved(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, int cost = 0,
        int perMaker = 2)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return false;
        bool Costs(ParsedRow? r) => Strings(r?[Makes]).Contains(StarCost);
        bool Gains(ParsedRow? r) => Strings(r?[Makes]).Contains(StarGain);
        // A card that makes Stars but costs them up front (Royal Gamble: 5 to play, 9 back) still needs the Stars to
        // play it.
        if (!Costs(row)) return false;
        int makers = owned.Count(o => o.Id != item.Id && Gains(Row(table, o)));
        return owned.Count(o => Costs(Row(table, o))) + 1 > makers || cost >= perMaker * makers;
    }

    /// <summary>True when the deck holds Star-cost cards and no more Star makers (cards and relics) than those:
    /// it is short on Stars, so a card that makes them fills a need. Draft rule.</summary>
    public static bool StarShort(JsonObject data, IReadOnlyList<SynergyItem> owned)
    {
        if (data["synergy"] is not { } table) return false;
        int spenders = owned.Count(o => Strings(Row(table, o)?[Makes]).Contains(StarCost));
        return spenders > 0 && spenders >= owned.Count(o => Strings(Row(table, o)?[Makes]).Contains(StarGain));
    }

    private const string StarCost = "star-cost cards", StarGain = "star gain";

    /// <summary>True when the item Forges and fewer than <paramref name="enough"/> other owned cards and relics
    /// Forge or depend on the Sovereign Blade: the deck does not lean on Forge yet.</summary>
    public static bool ForgeEarly(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, int enough)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return false;
        if (!Strings(row[Makes]).Contains(Forge)) return false;
        return owned.Count(o => o.Id != item.Id && Row(table, o) is { } other &&
            (Strings(other[Makes]).Contains(Forge) || Depends(other).Contains(Forge))) < enough;
    }

    /// <summary>True when the item gives Focus and Exhausts (one use a fight), and fewer than
    /// <paramref name="enough"/> owned cards and relics want Focus, which is what the orb makers do. Draft rule. An orb deck does not change it, so the count is no longer
    /// read. The upgraded copy does not Exhaust and is judged as any Focus card.</summary>
    public static bool FocusEarly(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, int enough)
    {
        if (data["synergy"] is not { } table || Row(table, item) is not { } row) return false;
        static bool Focus(string key) => key.EndsWith(" focus", StringComparison.Ordinal);
        List<string> makes = Strings(row[Makes]).ToList();
        return makes.Any(Focus) && makes.Contains("exhaust");
    }

    /// <summary>Cards that use up a Sadness in hand (exhaust or transform it): Optimism, Punch of Joy, Growth, Ecstasy.</summary>
    public static IReadOnlySet<string> SadnessRemovers => Advice.Set("Synergy.SadnessRemovers");

    /// <summary>Cards that pay out for each Sadness created: Anguish, All Is Well.</summary>
    public static IReadOnlySet<string> SadnessPayoffs => Advice.Set("Synergy.SadnessPayoffs");

    /// <summary>True when an offered Sadness card has too little Sadness behind it: a remover while the owned cards
    /// and relics that make Sadness are no more than the removers already held, a payoff while fewer than
    /// <paramref name="payoffMakers"/> make it (3, ).</summary>
    public static bool SadnessStarved(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, int payoffMakers)
    {
        bool remover = SadnessRemovers.Contains(item.Id), payoff = SadnessPayoffs.Contains(item.Id);
        if ((!remover && !payoff) || data["synergy"] is not { } table) return false;
        int makers = owned.Count(o => Row(table, o) is { } other && Strings(other[Makes]).Contains("sadness"));
        return remover ? makers <= owned.Count(o => SadnessRemovers.Contains(o.Id)) : makers < payoffMakers;
    }

    /// <summary>How many owned cards and relics, the item aside, want Focus: the deck's Orb cards.</summary>
    public static int OrbCards(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned)
    {
        if (data["synergy"] is not { } table) return 0;
        static bool Focus(string key) => key.EndsWith(" focus", StringComparison.Ordinal);
        return owned.Count(o => o.Id != item.Id && Row(table, o) is { } other && Depends(other).Any(Focus));
    }

    /// <summary>True when at least <paramref name="enough"/> owned cards and relics, the item aside, want Focus,
    /// which is what the orb makers do: an orb deck.</summary>
    public static bool OrbBuild(JsonObject data, SynergyItem item, IReadOnlyList<SynergyItem> owned, int enough)
    {
        if (data["synergy"] is not { } table) return false;
        static bool Focus(string key) => key.EndsWith(" focus", StringComparison.Ordinal);
        return owned.Count(o => o.Id != item.Id && Row(table, o) is { } other && Depends(other).Any(Focus)) >= enough;
    }

    // Every read of what an item makes or needs goes through this row. The table it reads is the one JobGate.Effective gave the rules: a copy
    // with the made tags the deck has not earned taken off (SourceGate), so no pairing, feeder count or unfed verdict here counts a tag
    // whose effect waits on something the deck lacks (Heirloom Hammer's creation without a Colorless card). The file's own rows are never changed.
    // A rolled card reads only its own roll: the card's plain row is every roll at once, which made a Skill
    // Mad Science an Attack source. A roll the table does not list links with nothing.
    // The rows are parsed once per table and item: every copy of every card asks for the same ones, several times a screen.
    private static ParsedRow? Row(JsonNode table, SynergyItem item)
    {
        if (Uncached) return Parse(table, item);
        AdviceFile advice = Advice.Current;
        // Weak on the table, so its rows go when it does; parsed again when the advice file (sometimesMakes) changes.
        TableRows kept = Kept.GetValue(table, static _ => new(Advice.Current));
        if (!ReferenceEquals(kept.Advice, advice)) Kept.AddOrUpdate(table, kept = new(advice));
        SynergyItem key = item;
        return kept.Rows.TryGetValue(key, out ParsedRow? row) ? row : kept.Rows.GetOrAdd(key, Parse(table, item));
    }

    /// <summary>A row as the rules read it. Shared between callers, so its lists refuse writes.</summary>
    private sealed class ParsedRow(List<string> makes, List<string> needs)
    {
        private readonly ReadOnlyCollection<string> _makes = makes.AsReadOnly(), _needs = needs.AsReadOnly();
        public IReadOnlyList<string> this[int side] => side == Makes ? _makes : _needs;
    }

    private sealed class TableRows(AdviceFile advice)
    {
        public AdviceFile Advice { get; } = advice;
        public ConcurrentDictionary<SynergyItem, ParsedRow?> Rows { get; } = new();
    }

    private static readonly ConditionalWeakTable<JsonNode, TableRows> Kept = new();

    /// <summary>For the Probe's uncached reference; the mod never sets it.</summary>
    internal static bool Uncached;

    /// <summary>How many times a row was asked of the table's JSON; the Probe's cost limit reads it.</summary>
    internal static long Parses;

    private static ParsedRow? Parse(JsonNode table, SynergyItem item)
    {
        Interlocked.Increment(ref Parses);
        if ((item.Relic
                ? table["relics"]?[item.Id]
                : item.Roll != null ? table["cardRolls"]?[item.Id]?[$"{item.Id}.{item.Roll}"]?[item.Upgraded ? 1 : 0]
                : table["cardVariants"]?[item.Id]?[item.Upgraded ? 1 : 0] ?? table["cards"]?[item.Id]) is not JsonArray row)
            return null;
        List<string> makes = Strings(row[Makes]).ToList(), needs = Strings(row[Needs]).ToList();
        Arrows(makes, needs);
        return new(Conditional(item.Id, makes), needs);
    }

    /// <summary>What an item makes only now and then, so no card should count on it. Reptile Trinket's Strength comes
    /// from using a potion and lasts that turn (ReptileTrinketPower is a TemporaryStrengthPower; it is the only relic
    /// in the decompile that applies one).</summary>
    private static Dictionary<string, string[]> SometimesMakes => Advice.Map("sometimesMakes");

    private static List<string> Conditional(string id, List<string> makes) =>
        SometimesMakes.TryGetValue(id, out string[]? drop) ? makes.Except(drop).ToList() : makes;

    private const string ArrowsKey = "arrows", Dislodge = "dislodge", Impale = "impale", Aim = "aim";

    /// <summary>A card that adds Arrows without pulling lodged ones out (Quiver) means more Shots, so it also counts
    /// as lodging Arrows (impale) and as spending Aim. Cards that dislodge are left as the table has them.</summary>
    private static void Arrows(List<string> makes, List<string> needs)
    {
        if (!makes.Contains(ArrowsKey) || makes.Contains(Dislodge)) return;
        if (!makes.Contains(Impale)) makes.Add(Impale);
        if (!needs.Contains(Aim)) needs.Add(Aim);
    }

    private static IEnumerable<string> Strings(IReadOnlyList<string>? list) => list ?? [];

    private static IEnumerable<string> Strings(JsonNode? list) =>
        (list as JsonArray)?.Select(n => n!.GetValue<string>()) ?? [];

    /// <summary>"power:Strength" reads as "Strength", "zero-cost" as "Zero-cost".</summary>
    private static string Label(string key)
    {
        string word = key.StartsWith("power:", StringComparison.Ordinal) ? key["power:".Length..] : key;
        return word.Length == 0 ? word : char.ToUpperInvariant(word[0]) + word[1..];
    }
}
