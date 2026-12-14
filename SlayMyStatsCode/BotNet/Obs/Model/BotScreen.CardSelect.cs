// Adapted from spirenet host/SpireHost.Driver.Combat/CardSelection.cs (CardSelectFrame.Initialise / Build, SelectionRules). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.CardSelection;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

public sealed partial class BotScreen
{
    /// <summary>
    /// A card grid / card choice: deck remove, upgrade, transform, enchant, generic deck pick, ChooseACard, SimpleGrid (out of combat; the
    /// hand and combat-pile prompts are not supported). <paramref name="prompt"/> holds what the game told CardSelectCmd; <paramref name="picked"/>
    /// are the cards already picked in this prompt (pick order; empty on the first screen of a multi-pick; rebuild the screen after every pick);
    /// <paramref name="classes"/> is any encoder of the same vocabulary (it merges identical deck cards into classes in the encoder's key order).
    /// Actions: SelectCard per class with an unpicked member (Source.Index = class ordinal), Skip, ConfirmSelection (a multi-pick that has
    /// enough cards), Cancel (cancelable deck screens). Nested screen: no potion actions. Single seat only.
    /// </summary>
    public static BotScreen ForCardSelect(RunState run, int seat, CardSelectPrompt prompt, IReadOnlyList<CardModel> picked, EpisodeCounters counters, ObsEncoder classes)
    {
        if (run.Players.Count != 1)
        {
            throw new NotSupportedException("BotScreen.ForCardSelect: single-seat runs only");
        }
        IReadOnlyList<CardModel> raw = prompt.RawOptions;
        int n = raw.Count;
        var ctx = new CardSelectContext();
        List<CardModel> options;
        List<int>? counts = null;
        List<List<CardModel>>? members = null;
        if (MergesCandidates(prompt.Kind))
        {
            if (n == 0)
            {
                options = new List<CardModel>();
            }
            else
            {
                classes.CanonicalClasses(run, raw, prompt.Pile ?? PileType.None, seat, prompt.Prefs?.UnpoweredPreviews ?? false, out options, out counts, out List<List<CardModel>> m);
                members = m;
            }
        }
        else
        {
            options = new List<CardModel>(raw);
            if ((prompt.Kind == CardSelectKind.SimpleGrid || prompt.Kind == CardSelectKind.SimpleGridRewards) && prompt.Prefs?.Comparison != null && n > 1)
            {
                // NSimpleCardSelectScreen.Create displays the cards sorted with prefs.Comparison (List.Sort on a copy)
                options.Sort(prompt.Prefs.Value.Comparison);
            }
        }
        SelectionRules rules = SelectionRules.Compute(prompt, n);
        ctx.Kind = prompt.Kind;
        ctx.Player = prompt.Player;
        ctx.Options = options;
        ctx.OptionCounts = counts;
        ctx.Members = members;
        ctx.MinSelect = rules.ContextMin;
        ctx.MaxSelect = rules.ContextMax;
        ctx.Cancelable = rules.Cancelable;
        ctx.CanSkip = rules.ZeroAllowed;
        ctx.RequireManualConfirmation = rules.NeedConfirm;
        ctx.Prefs = prompt.Prefs;
        ctx.SourceModel = prompt.SourceModel;
        ctx.Pile = prompt.Pile;
        ctx.Enchantment = prompt.Enchantment;
        ctx.EnchantmentAmount = prompt.EnchantmentAmount;
        ctx.CardToTransformation = prompt.CardToTransformation;
        if (prompt.Prefs.HasValue && prompt.Prefs.Value.Prompt != null)
        {
            ctx.PromptTable = prompt.Prefs.Value.Prompt.LocTable ?? "";
            ctx.PromptKey = prompt.Prefs.Value.Prompt.LocEntryKey ?? "";
        }
        else if (prompt.Kind == CardSelectKind.ChooseACard)
        {
            ctx.PromptTable = "gameplay_ui";
            ctx.PromptKey = "CHOOSE_CARD_HEADER";
        }
        else if (prompt.Kind == CardSelectKind.HandUpgrade)
        {
            ctx.PromptTable = "gameplay_ui";
            ctx.PromptKey = "CHOOSE_CARD_UPGRADE_HEADER";
        }
        ctx.OptionPicked = new int[options.Count];
        for (int k = 0; k < picked.Count; k++)
        {
            int ordinal = OrdinalOf(options, members, picked[k]);
            if (ordinal < 0)
            {
                throw new InvalidOperationException("BotScreen.ForCardSelect: picked card " + picked[k].Id.Entry + " is not a candidate");
            }
            ctx.OptionPicked[ordinal]++;
            ctx.PickedOrdinals.Add(ordinal);
            ctx.Picked.Add(picked[k]);
        }

        var s = new BotScreen { Kind = DecisionKind.CardSelect, SubKind = (int)prompt.Kind, ActingSeat = seat, Run = run, Counters = counters };
        s.Context = ctx;
        int count = ctx.Picked.Count;
        if (count < rules.EffMax)
        {
            for (int i = 0; i < options.Count; i++)
            {
                int size = counts != null ? counts[i] : 1;
                if (ctx.OptionPicked[i] < size)
                {
                    s.Add(Verb.SelectCard, seat, GameRef.OfCard(options[i], i));
                }
            }
        }
        if (count == 0)
        {
            if (rules.ZeroAllowed)
            {
                s.Add(Verb.Skip, seat);
            }
        }
        else if (count >= rules.EffMin && rules.NeedConfirm)
        {
            s.Add(Verb.ConfirmSelection, seat);
        }
        if (rules.Cancelable)
        {
            s.Add(Verb.Cancel, seat);
        }
        s.CaptureParents(seat);
        s.Seal();
        return s;
    }

    private static bool MergesCandidates(CardSelectKind kind)
    {
        switch (kind)
        {
            case CardSelectKind.CombatPile:
            case CardSelectKind.DeckUpgrade:
            case CardSelectKind.DeckTransform:
            case CardSelectKind.DeckEnchant:
            case CardSelectKind.DeckRemoval:
            case CardSelectKind.DeckGeneric:
                return true;
            default:
                return false;
        }
    }

    /// <summary>The option ordinal whose class contains this instance; -1 if it is not a candidate.</summary>
    private static int OrdinalOf(List<CardModel> options, List<List<CardModel>>? members, CardModel instance)
    {
        if (members == null)
        {
            for (int i = 0; i < options.Count; i++)
            {
                if (ReferenceEquals(options[i], instance))
                {
                    return i;
                }
            }
            return -1;
        }
        for (int i = 0; i < members.Count; i++)
        {
            List<CardModel> m = members[i];
            for (int k = 0; k < m.Count; k++)
            {
                if (ReferenceEquals(m[k], instance))
                {
                    return i;
                }
            }
        }
        return -1;
    }
}

/// <summary>
/// The effective selection rules of one prompt: what the real screen behind the CardSelectCmd entry point lets the player finish with.
/// A pure function of the prompt and the number of candidate INSTANCES.
/// </summary>
public struct SelectionRules
{
    /// <summary>Final counts k > 0 the screen can complete with: EffMin..EffMax. EffMin > EffMax = none (the prompt can only be cancelled).</summary>
    public int EffMin;
    public int EffMax;

    /// <summary>A CONFIRM action is needed to finish (manual confirmation, or a real range).</summary>
    public bool NeedConfirm;

    /// <summary>The close button of a deck screen exists (prefs.Cancelable): CANCEL = empty result.</summary>
    public bool Cancelable;

    /// <summary>Finishing with nothing picked is allowed without a close button: SKIP.</summary>
    public bool ZeroAllowed;

    /// <summary>The bounds published in CardSelectContext.MinSelect / MaxSelect.</summary>
    public int ContextMin;
    public int ContextMax;

    public bool OnlyCancel;
    public bool SoftlockAvoided;

    public static bool IsDeckKind(CardSelectKind kind)
    {
        return kind == CardSelectKind.DeckUpgrade || kind == CardSelectKind.DeckTransform || kind == CardSelectKind.DeckEnchant
            || kind == CardSelectKind.DeckRemoval || kind == CardSelectKind.DeckGeneric;
    }

    public static SelectionRules Compute(CardSelectPrompt p, int n)
    {
        bool hasPrefs = p.Prefs.HasValue;
        CardSelectorPrefs prefs = p.Prefs ?? default;
        bool manual;
        int lo;
        int hi;
        int prefMin = hasPrefs ? Math.Max(0, prefs.MinSelect) : 0;
        int prefMax = hasPrefs ? prefs.MaxSelect : 0;
        switch (p.Kind)
        {
            case CardSelectKind.ChooseACard:
                lo = 1; // the (0, 1) the game passes is not the rule: no skip button unless canSkip
                hi = 1;
                manual = false;
                break;
            case CardSelectKind.HandUpgrade:
                lo = 1;
                hi = 1;
                manual = false;
                break;
            case CardSelectKind.CombatPile:
                lo = Math.Min(prefMin, n);
                hi = Math.Min(prefMax, n);
                manual = prefs.RequireManualConfirmation;
                break;
            case CardSelectKind.DeckUpgrade:
                lo = prefMax; // completes only at MaxSelect (NDeckUpgradeSelectScreen.cs:306)
                hi = prefMax;
                manual = prefs.RequireManualConfirmation;
                break;
            case CardSelectKind.DeckEnchant:
            case CardSelectKind.DeckTransform:
            case CardSelectKind.DeckRemoval:
            case CardSelectKind.DeckGeneric:
                // Preview opens at MaxSelect; the confirm button exists only when MinSelect != MaxSelect.
                lo = prefMin;
                hi = prefMin != prefMax ? Math.Min(prefMax, n) : prefMax;
                if (p.Kind == CardSelectKind.DeckEnchant && lo < 1)
                {
                    lo = 1; // NDeckEnchantSelectScreen.ConfirmSelection: never with zero cards
                }
                manual = prefs.RequireManualConfirmation;
                break;
            default: // Hand, HandDiscard, SimpleGrid, SimpleGridRewards
                lo = prefMin;
                hi = Math.Min(prefMax, n);
                manual = hasPrefs && prefs.RequireManualConfirmation;
                break;
        }
        SelectionRules r = default;
        r.Cancelable = hasPrefs && prefs.Cancelable && IsDeckKind(p.Kind);
        bool completable = lo <= hi && hi <= n;
        if (!completable)
        {
            if (r.Cancelable)
            {
                r.OnlyCancel = true;
                lo = 1;
                hi = 0;
            }
            else
            {
                r.SoftlockAvoided = true;
                hi = Math.Min(Math.Max(prefMax, 1), n);
                lo = hi;
            }
        }
        r.EffMin = lo;
        r.EffMax = hi;
        bool fixedCount = p.Kind == CardSelectKind.ChooseACard || p.Kind == CardSelectKind.HandUpgrade;
        r.NeedConfirm = !fixedCount && (manual || lo != hi);
        r.ZeroAllowed = (lo == 0 || (p.Kind == CardSelectKind.ChooseACard && p.CanSkip)) && !r.Cancelable;
        r.ContextMin = Math.Max(0, Math.Min(lo, hi));
        r.ContextMax = Math.Max(0, hi);
        if (p.Kind == CardSelectKind.ChooseACard && p.CanSkip)
        {
            r.ContextMin = 0;
        }
        return r;
    }
}
