// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.Cards.cs (EncodeChoice, previews), ObsEncoder.Options.cs (SelectionGlobals),
// ObsEncoder.PublicV2.cs (RecordMergedChoiceCardRowExtra) and ObsEncoder.PublicCardKey.cs (canonical classes).
// MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Runs;

namespace SlayMyStats.BotNet.Obs;

public sealed partial class ObsEncoder
{
    private int[] _choiceRow = new int[64];

    // ---------------------------------------------------------------------------------------------- GLOBAL 24-30 (+ enchant)

    private void SelectionGlobals(CardSelectContext sel)
    {
        int[] g = _w.Global;
        // GLOBAL 24 prompt_key: the header the real screen shows (CardSelectorPrefs.Prompt, or the fixed header of the screen for
        // ChooseACard). A context whose builder did not fill it falls back to the prefs' prompt.
        string table = sel.PromptTable, key = sel.PromptKey;
        if (key.Length == 0)
        {
            LocString? prompt = sel.Prefs?.Prompt;
            if (prompt != null && !prompt.IsEmpty)
            {
                table = prompt.LocTable;
                key = prompt.LocEntryKey;
            }
        }
        g[Gl.PromptKey] = key.Length == 0 ? 0 : _v.Id("prompt_key", table + "/" + key);
        (int cat, int id) = ModelRef(sel.SourceModel);
        g[Gl.PromptSourceCat] = cat;
        g[Gl.PromptSourceId] = id;
        g[Gl.SelMin] = sel.MinSelect;
        g[Gl.SelMax] = sel.MaxSelect;
        g[Gl.SelCount] = sel.Picked.Count;
        int f = 0;
        if (sel.CanSkip)
        {
            f |= SelFlag.CanSkip;
        }
        if (sel.Cancelable)
        {
            f |= SelFlag.Cancelable;
        }
        if (sel.RequireManualConfirmation)
        {
            f |= SelFlag.ManualConfirm;
        }
        if (sel.Prefs?.UnpoweredPreviews == true)
        {
            f |= SelFlag.UnpoweredPreviews;
        }
        if (sel.Prefs?.PretendCardsCanBePlayed == true)
        {
            f |= SelFlag.PretendPlayable;
        }
        if (_hasUpgradePreview)
        {
            f |= SelFlag.UpgradePreview;
        }
        g[Gl.SelFlags] = f;
        if (sel.Kind == CardSelectKind.DeckEnchant && sel.Enchantment != null)
        {
            g[Gl.SelEnchantId] = _v.Model("enchantment", sel.Enchantment);
            g[Gl.SelEnchantAmount] = sel.EnchantmentAmount;
        }
    }

    // ---------------------------------------------------------------------------------------------- CHOICE rows (schema 5.2.4) and PREVIEW rows

    private void EncodeChoice(CardSelectContext sel)
    {
        IReadOnlyList<CardModel> options = sel.Options;
        int seat = SeatOf(sel.Player);
        if (seat < 0)
        {
            seat = _d!.ActingSeat >= 0 ? _d.ActingSeat : 0;
        }
        if (_choiceRow.Length < options.Count)
        {
            _choiceRow = new int[Math.Max(options.Count, _choiceRow.Length * 2)];
        }
        bool fromPile = sel.OptionCounts != null || sel.Pile is PileType.Draw or PileType.Discard or PileType.Exhaust or PileType.Deck;
        bool unpowered = sel.Prefs?.UnpoweredPreviews ?? false;
        int firstDedup = -1, lastDedup = -1;
        for (int i = 0; i < options.Count; i++)
        {
            CardModel c = options[i];
            int link = _cardRow.TryGetValue(c, out int lr) ? lr : -1;
            int linkZone = link >= 0 ? _w.Get(T.Cards, link, CardC.Zone) : Zone.None;
            int pos;
            int count = 1;
            if (fromPile)
            {
                pos = -1;
                count = sel.OptionCounts != null && i < sel.OptionCounts.Count ? sel.OptionCounts[i] : 1;
            }
            else if (linkZone == Zone.Hand)
            {
                pos = _w.Get(T.Cards, link, CardC.Pos);
            }
            else
            {
                pos = i; // generated / offered candidates keep the game's order (schema 5.2.4)
            }
            PileType? pileType = sel.Pile ?? ZonePile(linkZone);
            int aux = pileType.HasValue && pileType.Value != PileType.None ? Enum(Ev.PileType, (int)pileType.Value) : 0;
            int picked = i < sel.OptionPicked.Length ? sel.OptionPicked[i] : CountPickedByIdentity(sel, c);
            int r = EncodeCardRow(c, Zone.Choice, seat, pos, count, CardPreviewMode.Normal, unpowered, link, aux, picked);
            _choiceRow[i] = r;
            if (Options.PublicInputsV2)
            {
                if (count <= 1)
                {
                    RecordSingleCardRowExtra(c, Zone.Choice, r);
                }
                else
                {
                    RecordMergedChoiceCardRowExtra(c, link, linkZone, count, r);
                }
            }
            if (pos == -1)
            {
                if (firstDedup < 0)
                {
                    firstDedup = r;
                }
                lastDedup = r;
            }
        }
        if (firstDedup >= 0)
        {
            CheckAscending(firstDedup, lastDedup);
        }
        if (Options.UpgradePreviews)
        {
            if (sel.Kind is CardSelectKind.HandUpgrade or CardSelectKind.DeckUpgrade)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    if (options[i].IsUpgradable)
                    {
                        EncodeUpgradePreview(options[i], _choiceRow[i], seat);
                    }
                }
            }
            else if (sel.Kind == CardSelectKind.DeckEnchant && sel.Enchantment != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    EncodeEnchantPreview(options[i], sel.Enchantment, sel.EnchantmentAmount, _choiceRow[i], seat);
                }
            }
            else if (sel.Kind == CardSelectKind.DeckTransform && sel.CardToTransformation != null)
            {
                for (int i = 0; i < options.Count; i++)
                {
                    EncodeTransformPreview(options[i], sel.CardToTransformation, _choiceRow[i], seat);
                }
            }
        }
    }

    private static int CountPickedByIdentity(CardSelectContext sel, CardModel option)
    {
        int picked = 0;
        for (int k = 0; k < sel.Picked.Count; k++)
        {
            if (ReferenceEquals(sel.Picked[k], option))
            {
                picked++;
            }
        }
        return picked;
    }

    private static PileType? ZonePile(int zone) => zone switch
    {
        Zone.Hand => PileType.Hand,
        Zone.Draw => PileType.Draw,
        Zone.Discard => PileType.Discard,
        Zone.Exhaust => PileType.Exhaust,
        Zone.Play => PileType.Play,
        Zone.Deck => PileType.Deck,
        _ => null,
    };

    /// <summary>Deduplicated CHOICE rows must be in canonical content-key order.</summary>
    private void CheckAscending(int firstRow, int lastRow)
    {
        int n = lastRow - firstRow + 1;
        if (n < 2)
        {
            return;
        }
        EnsureKeyScratch(n);
        int pos = 0;
        for (int i = 0; i < n; i++)
        {
            _keyOff[i] = pos;
            pos = WriteKey(firstRow + i, pos);
            _keyLen[i] = pos - _keyOff[i];
        }
        for (int i = 1; i < n; i++)
        {
            if (CompareKeys(i - 1, i) >= 0)
            {
                Stats.ChoiceOrderViolations++;
                return;
            }
        }
    }

    /// <summary>UPGRADE preview (Nodes.Cards/NUpgradePreview.cs:93-99): clone, UpgradeInternal, preview vars in Upgrade mode; the clone is removed again.</summary>
    private void EncodeUpgradePreview(CardModel card, int linkRow, int seat)
    {
        ICardScope? scope = card.CardScope;
        if (scope == null)
        {
            return;
        }
        bool combat = card.Pile?.IsCombatPile ?? false;
        CardModel clone = scope.CloneCard(card);
        try
        {
            clone.UpgradeInternal();
            clone.UpgradePreviewType = combat ? CardUpgradePreviewType.Combat : CardUpgradePreviewType.Deck;
            int pr = EncodeCardRow(clone, Zone.Preview, seat, -1, 1, CardPreviewMode.Upgrade, unpowered: false, linkRow, aux: -1, selCount: 0);
            if (Options.PublicInputsV2)
            {
                RecordSingleCardRowExtra(clone, Zone.Preview, pr);
            }
            _hasUpgradePreview = true;
            Stats.UpgradePreviews++;
        }
        finally
        {
            scope.RemoveCard(clone);
        }
    }

    /// <summary>DECK_ENCHANT preview (Nodes.Cards/NEnchantPreview.cs): enchanted clone, Zone.Preview row linked to the CHOICE row; the clone is removed again.</summary>
    private void EncodeEnchantPreview(CardModel card, EnchantmentModel enchantment, int amount, int linkRow, int seat)
    {
        ICardScope? scope = card.CardScope;
        if (scope == null || !enchantment.CanEnchant(card))
        {
            return;
        }
        CardModel clone = scope.CloneCard(card);
        try
        {
            if (clone.Enchantment != null && clone.Enchantment.Id == enchantment.Id && clone.Enchantment.IsStackable)
            {
                clone.Enchantment.Amount += amount;
                clone.Enchantment.RecalculateValues();
                clone.DynamicVars.RecalculateForUpgradeOrEnchant();
                clone.IsEnchantmentPreview = true;
            }
            else if (clone.Enchantment == null)
            {
                EnchantmentModel em = enchantment.CanonicalInstance.ToMutable();
                clone.EnchantInternal(em, amount);
                clone.IsEnchantmentPreview = true;
                em.ModifyCard();
            }
            else
            {
                return;
            }
            int pr = EncodeCardRow(clone, Zone.Preview, seat, -1, 1, CardPreviewMode.Normal, unpowered: false, linkRow, aux: -1, selCount: 0);
            if (Options.PublicInputsV2)
            {
                RecordSingleCardRowExtra(clone, Zone.Preview, pr);
            }
            _hasUpgradePreview = true;
            Stats.UpgradePreviews++;
        }
        finally
        {
            scope.RemoveCard(clone);
        }
    }

    /// <summary>Deterministic DECK_TRANSFORM preview (e.g. Claws -> Maul): a Zone.Preview row only when Replacement is deterministic; never draws RNG.</summary>
    private void EncodeTransformPreview(CardModel card, Func<CardModel, CardTransformation> factory, int linkRow, int seat)
    {
        if (!card.IsTransformable)
        {
            return;
        }
        CardTransformation tr = factory(card);
        CardModel? rep = tr.Replacement;
        if (rep == null)
        {
            return;
        }
        try
        {
            int pr = EncodeCardRow(rep, Zone.Preview, seat, -1, 1, CardPreviewMode.Normal, unpowered: false, linkRow, aux: -1, selCount: 0);
            if (Options.PublicInputsV2)
            {
                RecordSingleCardRowExtra(rep, Zone.Preview, pr);
            }
            _hasUpgradePreview = true;
            Stats.UpgradePreviews++;
        }
        finally
        {
            if (rep.CardScope != null && !ReferenceEquals(rep, card))
            {
                rep.CardScope.RemoveCard(rep);
            }
        }
    }

    /// <summary>Table 24 metadata for a merged (count &gt; 1) Zone.Choice row: inherits the linked pile multiset's entries when the link matches the count, else the representative card.</summary>
    private void RecordMergedChoiceCardRowExtra(CardModel rep, int linkRow, int linkZone, int count, int dstRow)
    {
        if (linkRow >= 0 && linkZone != Zone.Draw && _w.Get(T.Cards, linkRow, CardC.Count) == count)
        {
            _w.CopyPubCardRowExtraFromOwner(linkRow, dstRow);
            return;
        }
        if (rep is MadScience ms)
        {
            _w.AddPubCardRowExtra(
                dstRow,
                returnsNextTurnCount: 0,
                madScienceCardType: (int)ms.TinkerTimeType,
                madScienceRider: (int)ms.TinkerTimeRider,
                variantCount: count,
                flags: PubCardRowExtraFlag.IsMadScience);
        }
        // (the host's returns-to-hand-next-turn branch is combat only)
    }

    // ---------------------------------------------------------------------------------------------- canonical classes (host: CanonicalClasses / CanonicalCandidates.Build)

    private ObsEncoder? _keyEncoder;

    /// <summary>
    /// The candidate classes of a pile-sourced prompt (cards whose CHOICE rows would encode identically, schema 5.2.3), in ascending content-key
    /// order: <paramref name="options"/> = the first instance of each class in input order, <paramref name="counts"/> = class sizes (null when
    /// every class has one instance), <paramref name="members"/> = the instances of each class in input order. The host asks its provider
    /// for the classes and then finds each instance's class with pair queries; this reads the class of every instance directly from the same
    /// key encoding (a pair query encodes the two cards alone, and the key of a card does not depend on the others), which gives the same lists.
    /// </summary>
    public void CanonicalClasses(RunState run, IReadOnlyList<CardModel> cards, PileType pile, int seat, bool unpoweredPreviews,
        out List<CardModel> options, out List<int>? counts, out List<List<CardModel>> members)
    {
        _keyEncoder ??= new ObsEncoder(_v, _tpl) { Options = new EncoderOptions { TargetPreviews = false, UpgradePreviews = false, ExactGameCalls = Options.ExactGameCalls } };
        _keyEncoder.KeyClasses(run, cards, pile, seat, unpoweredPreviews, out options, out counts, out members);
    }

    private void KeyClasses(RunState run, IReadOnlyList<CardModel> cards, PileType pile, int seat, bool unpowered,
        out List<CardModel> options, out List<int>? counts, out List<List<CardModel>> members)
    {
        _w.Clear();
        _run = run;
        _d = null;
        _nSeats = run.Players.Count;
        _inCombat = false;
        _hasUpgradePreview = false;
        _hasTargetPreview = false;
        _cardRow.Clear();
        _mapRow.Clear();
        Array.Fill(_potionRow, -1);
        _optRefKind = -1;
        int aux = pile == PileType.None ? 0 : Enum(Ev.PileType, (int)pile);
        int n = cards.Count;
        for (int i = 0; i < n; i++)
        {
            EncodeCardRow(cards[i], Zone.Choice, seat, -1, 1, CardPreviewMode.Normal, unpowered, linkRow: -1, aux, selCount: 0);
        }
        int groups = Canonicalize(0, n);
        // _repOf[g] = instance index of the class representative (first instance in key order), _counts[g] = class size,
        // _newRelOfInstance[i] = the class of instance i
        options = new List<CardModel>(groups);
        members = new List<List<CardModel>>(groups);
        var sizes = new List<int>(groups);
        bool anyMerged = false;
        for (int g = 0; g < groups; g++)
        {
            members.Add(new List<CardModel>(_counts[g]));
            sizes.Add(_counts[g]);
            anyMerged |= _counts[g] > 1;
        }
        for (int i = 0; i < n; i++)
        {
            members[_newRelOfInstance[i]].Add(cards[i]); // input order inside a class
        }
        for (int g = 0; g < groups; g++)
        {
            options.Add(members[g][0]);
        }
        counts = anyMerged ? sizes : null;
        _w.Clear();
        _run = null!;
    }
}
