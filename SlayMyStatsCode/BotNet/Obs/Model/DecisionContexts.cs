// Adapted from spirenet host/SpireHost.Driver/DecisionContexts.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Entities.CardRewardAlternatives;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Events.Custom.CrystalSphereEvent;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Rewards;

namespace SlayMyStats.BotNet.Obs;
public sealed class MapContext
{
    public ActMap Map = null!;

    /// <summary>Points the real UI would mark Travelable (NMapScreen.RecalculateTravelability), canonical (row, col) order.</summary>
    public readonly List<MapPoint> Travelable = new List<MapPoint>(8);

    /// <summary>
    /// MULTI-SEAT (phase H5): the map vote of every seat as the map shows it (NMapScreen.OnPlayerVoteChanged, :698-735;
    /// MapSelectionSynchronizer.GetVote): index = seat, null = that seat has not voted for the current location. Public
    /// to every player. Empty in a single-seat run (the vote resolves at once).
    /// </summary>
    public readonly List<MapPoint?> SeatVotes = new List<MapPoint?>(4);
}

public sealed class RewardContext
{
    public RewardsSet Set = null!;

    /// <summary>Terminal = offered by a combat room (proceeding leaves the room: map / next act / back to the parent event).</summary>
    public bool Terminal;
}

public sealed class RestContext
{
    public IReadOnlyList<RestSiteOption> Options = Array.Empty<RestSiteOption>();

    /// <summary>Successful choices made in this rest site so far (leaving is legal once this is > 0).</summary>
    public int Successes;
}

/// <summary>TREASURE pages (BotScreen.SubKind = TreasurePhase): the mod builds the RELIC page (the offered relics + SKIP).</summary>
public sealed class TreasureContext
{
    /// <summary>The relics offered by the opened chest.</summary>
    public IReadOnlyList<RelicModel> Relics = Array.Empty<RelicModel>();

    /// <summary>MULTI-SEAT only (empty in a single-seat run): index = seat, value = index in <see cref="Relics"/> that seat voted for, -1 = none.</summary>
    public readonly List<int> SeatVotes = new List<int>(4);
}

public sealed class BundleContext
{
    public Player Player = null!;
    public IReadOnlyList<IReadOnlyList<CardModel>> Bundles = Array.Empty<IReadOnlyList<CardModel>>();
    public bool CanSkip;
}

public sealed class CardRewardContext
{
    public CardReward Reward = null!;
    public IReadOnlyList<CardCreationResult> Options = Array.Empty<CardCreationResult>();

    /// <summary>
    /// The buttons of the screen: the list the game passes, minus a REROLL that CardRewardAlternative.Generate would no
    /// longer produce (!CardReward.CanReroll; the real screen regenerates its buttons after a reroll). The ordinal of a
    /// CardRewardAlt action indexes this list.
    /// </summary>
    public IReadOnlyList<CardRewardAlternative> Alternatives = Array.Empty<CardRewardAlternative>();
}

/// <summary>One option button as the UI shows it (NEventOptionButton._Ready / OnFocus, Nodes.Events/NEventOptionButton.cs:181-214, 266, 337).</summary>
public sealed class EventOptionInfo
{
    /// <summary>Index in EventModel.CurrentOptions (= the GameRef ordinal of its CHOOSE_OPTION action); -1 for the synthesized PROCEED.</summary>
    public int Index;

    public EventOption? Option;

    /// <summary>EventOption.TextKey; "PROCEED" for the synthesized proceed button.</summary>
    public string TextKey = "";

    /// <summary>Red text, not clickable (NEventOptionButton.cs:192, 262).</summary>
    public bool IsLocked;

    /// <summary>The UI dispatches it with option.Chosen() directly (NEventRoom.cs:240-244).</summary>
    public bool IsProceed;

    public bool WasChosen;

    /// <summary>WillKillPlayer(owner): shown as a red glow (NEventOptionButton.cs:214, 266, 338) - public.</summary>
    public bool WillKillPlayer;

    /// <summary>True when the option has an action in the decision.</summary>
    public bool Legal;

    /// <summary>The UI-synthesized PROCEED of a finished event (NEventRoom.cs:217-224).</summary>
    public bool Synthesized;

    /// <summary>EventOption.Relic: the relic icon of Ancient options (NEventOptionButton.cs:203-209).</summary>
    public RelicModel? Relic;

    /// <summary>Numeric variables printed by the option's title / description templates: (name, shown value), in template order (title first).</summary>
    public readonly List<KeyValuePair<string, int>> Vars = new List<KeyValuePair<string, int>>(4);

    /// <summary>Cards of the option's hover tips (CardHoverTip.Card), in hover-tip order.</summary>
    public readonly List<CardModel> Cards = new List<CardModel>(2);

    /// <summary>Canonical models of the other hover tips (relic, potion, power, enchantment ...), in hover-tip order. Static keyword tips are omitted.</summary>
    public readonly List<AbstractModel> Models = new List<AbstractModel>(2);

    internal void Clear()
    {
        Index = 0;
        Option = null;
        TextKey = "";
        IsLocked = IsProceed = WasChosen = WillKillPlayer = Legal = Synthesized = false;
        Relic = null;
        Vars.Clear();
        Cards.Clear();
        Models.Clear();
    }
}

/// <summary>The event screen as the UI shows it (NEventRoom.SetTitle / SetDescription / SetOptions).</summary>
public sealed class EventContext
{
    public EventModel Event = null!;

    /// <summary>True for the synthesized "event finished, proceed" page.</summary>
    public bool Finished;

    /// <summary>EventModel.Id.Entry.</summary>
    public string EventId = "";

    /// <summary>LocEntryKey of the current page description, or null.</summary>
    public string? PageKey;

    public bool IsShared;
    public bool IsAncient;

    /// <summary>Numeric variables printed by the page description: (name, shown value), in template order.</summary>
    public readonly List<KeyValuePair<string, int>> PageVars = new List<KeyValuePair<string, int>>(4);

    /// <summary>Every displayed button in display order (locked ones included); the synthesized PROCEED (Index -1) when <see cref="Finished"/>.</summary>
    public readonly List<EventOptionInfo> Options = new List<EventOptionInfo>(4);

    /// <summary>
    /// MULTI-SEAT (phase H5), shared events only: the vote of every seat on the current page as the event screen shows it
    /// (EventSynchronizer.PlayerVoteChanged / GetPlayerVote): index = seat, value = EventOptionInfo.Index of the option
    /// that seat voted for, -1 = not voted. Empty otherwise.
    /// </summary>
    public readonly List<int> SeatVotes = new List<int>(4);

    private readonly List<EventOptionInfo> _pool = new List<EventOptionInfo>(4);

    /// <summary>Clears the page and fills the page-level fields from the event (white-listed public members only).</summary>
    public void BeginPage(EventModel ev)
    {
        Event = ev;
        Finished = ev.IsFinished;
        EventId = ev.Id.Entry;
        PageKey = ev.Description == null || ev.Description.IsEmpty ? null : ev.Description.LocEntryKey;
        IsShared = ev.IsShared;
        IsAncient = ev is AncientEventModel;
        PageVars.Clear();
        LocText.PrintedVars(ev.DynamicVars, ev.Description, PageVars);
        Options.Clear();
    }

    /// <summary>Appends a (cleared, pooled) option slot.</summary>
    public EventOptionInfo NextOption()
    {
        int n = Options.Count;
        if (_pool.Count <= n)
        {
            _pool.Add(new EventOptionInfo());
        }
        EventOptionInfo o = _pool[n];
        o.Clear();
        Options.Add(o);
        return o;
    }

    /// <summary>
    /// Appends option <paramref name="index"/> of the event exactly as its button shows it: flags, relic icon, the numbers
    /// its title / description print (NEventOptionButton._Ready adds Event.DynamicVars to both, :181-184) and - for a
    /// button that is not locked - the kill warning and the hover-tip entities. <c>Legal</c> stays false: the handler sets
    /// it when it adds the action.
    /// </summary>
    public EventOptionInfo AddOption(EventOption option, int index, bool willKillPlayer)
    {
        EventOptionInfo o = NextOption();
        o.Index = index;
        o.Option = option;
        o.TextKey = option.TextKey;
        o.IsLocked = option.IsLocked;
        o.IsProceed = option.IsProceed;
        o.WasChosen = option.WasChosen;
        // Verifier finding R-14: a locked button shows neither the kill warning nor its hover tips. NEventOptionButton._Ready gives a
        // locked option the locked look INSTEAD of the kill glow (Nodes.Events/NEventOptionButton.cs:210-217), and OnFocus - which shows
        // the hover tips and pulses the glow - does nothing for a locked option (:327-338). The relic icon is shown either way (:203-209).
        bool locked = option.IsLocked;
        o.WillKillPlayer = willKillPlayer && !locked;
        o.Relic = option.Relic;
        LocText.PrintedVars(Event.DynamicVars, option.Title, o.Vars);
        LocText.PrintedVars(Event.DynamicVars, option.Description, o.Vars);
        if (!locked && option.HoverTips != null)
        {
            foreach (MegaCrit.Sts2.Core.HoverTips.IHoverTip tip in option.HoverTips)
            {
                if (tip is MegaCrit.Sts2.Core.HoverTips.CardHoverTip ct)
                {
                    o.Cards.Add(ct.Card);
                }
                else if (tip.CanonicalModel != null)
                {
                    o.Models.Add(tip.CanonicalModel);
                }
            }
        }
        return o;
    }

    /// <summary>Appends the UI-synthesized PROCEED of a finished event (no OPTIONS row: its action has no source).</summary>
    public EventOptionInfo AddSynthesizedProceed()
    {
        EventOptionInfo o = NextOption();
        o.Index = -1;
        o.TextKey = "PROCEED";
        o.IsProceed = true;
        o.Synthesized = true;
        o.Legal = true;
        return o;
    }
}

// =========================================================================================================
//  ENC-B: SHOP and CARD_SELECT contexts (host: SpireHost.Driver/DecisionContexts.cs)
// =========================================================================================================

public sealed class ShopContext
{
    public MerchantInventory Inventory = null!;

    /// <summary>True for the FakeMerchant event (relics only, no card removal, no price hooks).</summary>
    public bool FakeMerchant;
}

/// <summary>
/// What the game told CardSelectCmd about one selection prompt (the mod's equivalent of the host's SelectionPrompt, read from the
/// live game): the INPUT of <see cref="BotScreen.ForCardSelect"/>. Out-of-combat grids only (deck remove / upgrade / transform /
/// enchant / generic, ChooseACard, SimpleGrid); hand and combat-pile prompts are not supported.
/// </summary>
public sealed class CardSelectPrompt
{
    public CardSelectKind Kind;
    public Player Player = null!;

    /// <summary>The candidates exactly as the game handed them to ICardSelector.GetSelectedCards (display order).</summary>
    public IReadOnlyList<CardModel> RawOptions = Array.Empty<CardModel>();

    /// <summary>The prefs of the entry point; null for ChooseACard and HandUpgrade (no prefs).</summary>
    public CardSelectorPrefs? Prefs;

    /// <summary>ChooseACard: the skip button is shown.</summary>
    public bool CanSkip;

    /// <summary>The model that asked (relic, event, card ...), as the host attributes it (explicit source, else the model on top of the choice context, else the caller found on the stack).</summary>
    public AbstractModel? SourceModel;

    /// <summary>Deck for the deck entries, null for generated lists (ChooseACard, SimpleGrid).</summary>
    public PileType? Pile;

    public EnchantmentModel? Enchantment;
    public int EnchantmentAmount;

    /// <summary>FromDeckForTransformation: the caller-supplied deterministic transformation factory, or null.</summary>
    public Func<CardModel, CardTransformation>? CardToTransformation;
}

public sealed class CardSelectContext
{
    public CardSelectKind Kind;
    public Player Player = null!;

    /// <summary>Candidates in canonical order (the ordinal of a SELECT_CARD action indexes this list).</summary>
    public IReadOnlyList<CardModel> Options = Array.Empty<CardModel>();

    /// <summary>For merged candidates: how many identical instances each option stands for; null = all 1.</summary>
    public IReadOnlyList<int>? OptionCounts;

    /// <summary>For merged candidates: the instances of each option (class), in the order the game listed them; null = Options[i] is the only instance.</summary>
    public IReadOnlyList<IReadOnlyList<CardModel>>? Members;

    /// <summary>Effective bounds after applying the UI-only rules.</summary>
    public int MinSelect;
    public int MaxSelect;

    public bool Cancelable;
    public bool CanSkip;
    public bool RequireManualConfirmation;

    /// <summary>Cards picked so far in this prompt, in pick order (the instances handed to the game).</summary>
    public readonly List<CardModel> Picked = new List<CardModel>(8);

    public CardSelectorPrefs? Prefs;
    public AbstractModel? SourceModel;
    public PileType? Pile;

    /// <summary>Ordinal (index in <see cref="Options"/>) of every pick so far, in pick order. Parallel to <see cref="Picked"/>.</summary>
    public readonly List<int> PickedOrdinals = new List<int>(8);

    /// <summary>Per option: how many of its instances are already picked (obs-schema-v1 CARDS col 24 sel_count).</summary>
    public int[] OptionPicked = Array.Empty<int>();

    public EnchantmentModel? Enchantment;
    public int EnchantmentAmount;
    public Func<CardModel, CardTransformation>? CardToTransformation;

    /// <summary>Header of the screen as localisation table + key (GLOBAL 24 prompt_key); empty = no header.</summary>
    public string PromptTable = "";
    public string PromptKey = "";
}
