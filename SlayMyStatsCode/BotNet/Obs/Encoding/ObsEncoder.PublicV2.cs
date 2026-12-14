// Adapted from spirenet host/SpireHost.Obs/Encoding/ObsEncoder.PublicV2.cs. MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.
using System;
using System.Collections.Generic;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Combat.History;
using MegaCrit.Sts2.Core.Combat.History.Entries;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Merchant;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.RestSite;
using MegaCrit.Sts2.Core.Hooks;
using MegaCrit.Sts2.Core.Localization.DynamicVars;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Runs.History;
using MegaCrit.Sts2.Core.Saves.Runs;




namespace SlayMyStats.BotNet.Obs;

/// <summary>
/// Public Inputs v2 (ResetFlag.PublicInputsV2, bit 13; CONTRACT_INPUT_1129.md):
///   - Calc truth fixes (independently switchable): Disintegration, Poison-vs-Doom phase, Adroit ModifyBlock
///   - Item #2: HistoryCourse last non-dupe Attack finished this turn (PUB_CARD_META role 1)
///   - Item #3: 7 (+ Fake) untracked relics trigger-armed flag (RELICS.FLAGS bit 3 = RelicFlag.TriggerArmed)
///   - Item #4: Shop removal count + exact next removal price (PUB_RUN cols 0-1)
///   - Item #5: Act encounters already met + v0.114.0 per-act weak pool len (PUB_RUN cols 2-6; public MapPointHistory only)
///   - Item #6: Unknown ('?') room effective probabilities in 1/10000 (PUB_RUN cols 7-11; ZERO RNG consumption)
///   - Item #7: Stolen card (SwipePower) + NightmarePower + PaelsTooth full instance metadata incl. EnchantAmount (PUB_CARD_META roles 2-4)
///   - Item #8 + MAD_SCIENCE: Zero-split per-CARDS-row metadata (ReturnsNextTurnCount + TinkerTimeType/Rider) in PUB_CARD_ROW_EXTRA (table 24)
///   - Item #9 + Fool StuckArrows + Poison/Doom phase flags: PUB_FOE_PASSIVE (table 23, 5 cols)
///
/// Strictly read-only, zero RNG consumption, zero hidden-state reads, and 100% inactive when PublicInputsV2 is OFF.
/// </summary>
public sealed partial class ObsEncoder
{
    private readonly Dictionary<(int CardId, int UpgradeLevel, int EnchantId, int EnchantAmt, int Flags), int> _pubToothMultiset =
        new Dictionary<(int CardId, int UpgradeLevel, int EnchantId, int EnchantAmt, int Flags), int>(8);


    private readonly Dictionary<(int Row, int CardType, int Rider), int> _pubMsVariants =
        new Dictionary<(int Row, int CardType, int Rider), int>(8);


    // =====================================================================================================
    //  Item #3: Seven (+ Fake) untracked relics trigger-armed bit (RelicFlag.TriggerArmed, bit 3)
    // =====================================================================================================

    /// <summary>
    /// Derived public trigger-armed status for the 7 (+ Fake) relics whose "already triggered this turn / combat"
    /// state is publicly observable by a human player. Never mutates RelicC.Status.
    /// </summary>
    private bool IsRelicTriggerArmed(RelicModel relic)
    {
        return relic switch
        {
            VenerableTeaSet vts => vts.GainEnergyInNextCombat,
            FakeVenerableTeaSet fvts => fvts.GainEnergyInNextCombat,
            _ => false, // the other armed-bit relics are all gated on _inCombat
        };
    }

    // =====================================================================================================
    //  Table 24 (PUB_CARD_ROW_EXTRA): Zero-split per-CARDS-row ReturnsNextTurnCount & MAD_SCIENCE variants
    // =====================================================================================================

    /// <summary>Records Table 24 metadata for a single-instance CARDS row (Hand, Play, known Draw, Choice(count=1), Preview, Offer).</summary>
    private void RecordSingleCardRowExtra(CardModel card, int zone, int ownerCardRow)
    {
        if (card is MadScience ms)
        {
            _w.AddPubCardRowExtra(
                ownerCardRow,
                returnsNextTurnCount: 0,
                madScienceCardType: (int)ms.TinkerTimeType,
                madScienceRider: (int)ms.TinkerTimeRider,
                variantCount: 1,
                flags: PubCardRowExtraFlag.IsMadScience);
        }
    }


    /// <summary>
    /// Records Table 24 metadata for an already-canonicalized multiset zone (Deck, Discard, Exhaust, unknown Draw)
    /// without altering CARDS rows, keys, or counts. Preserves per-variant counts when mixed MAD_SCIENCE variants
    /// share a single CARDS multiset row.
    /// </summary>
    private void RecordMultisetCardRowExtra(IReadOnlyList<CardModel> cards, int firstRow, int zone)
    {
        _pubMsVariants.Clear();
        for (int i = 0; i < cards.Count; i++)
        {
            CardModel c = cards[i];
            int r = firstRow + _newRelOfInstance[i];
            if (c is MadScience ms)
            {
                (int, int, int) key = (r, (int)ms.TinkerTimeType, (int)ms.TinkerTimeRider);
                _pubMsVariants[key] = _pubMsVariants.GetValueOrDefault(key) + 1;
            }
        }
        foreach (KeyValuePair<(int Row, int CardType, int Rider), int> kv in _pubMsVariants)
        {
            _w.AddPubCardRowExtra(
                kv.Key.Row,
                returnsNextTurnCount: 0,
                madScienceCardType: kv.Key.CardType,
                madScienceRider: kv.Key.Rider,
                variantCount: kv.Value,
                flags: PubCardRowExtraFlag.IsMadScience);
        }
    }


    // =====================================================================================================
    //  Items #2 & #7: PUB_CARD_META (table 22) for HistoryCourse, SwipePower, NightmarePower, PaelsTooth
    // =====================================================================================================

    private void EncodeRelicPubCardMeta(RelicModel relic, int relicRow)
    {
        if (relic is PaelsTooth tooth)
        {
            List<SerializableCard>? stored = tooth.SerializableCards;
            if (stored == null || stored.Count == 0)
            {
                return;
            }
            _pubToothMultiset.Clear();
            for (int i = 0; i < stored.Count; i++)
            {
                SerializableCard sc = stored[i];
                if (sc == null || sc.Id == null)
                {
                    continue;
                }
                int cardId = _v.Id("card", sc.Id.Entry);
                if (cardId <= VocabSet.PadId)
                {
                    continue;
                }
                int upg = sc.CurrentUpgradeLevel > 0 ? sc.CurrentUpgradeLevel : 0;
                int enchId = 0;
                int enchAmt = -1;
                int flags = 0;
                if (sc.Enchantment?.Id != null)
                {
                    enchId = _v.Id("enchantment", sc.Enchantment.Id.Entry);
                    if (sc.Enchantment.Amount > 0)
                    {
                        enchAmt = sc.Enchantment.Amount;
                        flags |= PubCardMetaFlag.EnchantShowAmount;
                    }
                }
                (int, int, int, int, int) key = (cardId, upg, enchId, enchAmt, flags);
                _pubToothMultiset[key] = _pubToothMultiset.GetValueOrDefault(key) + 1;
            }
            foreach (KeyValuePair<(int CardId, int UpgradeLevel, int EnchantId, int EnchantAmt, int Flags), int> kv in _pubToothMultiset)
            {
                _w.AddPubCardMeta(
                    T.Relics, relicRow, PubCardMetaRole.RelicStoredCard,
                    kv.Key.CardId, kv.Key.UpgradeLevel, kv.Key.EnchantId, kv.Key.EnchantAmt,
                    energyCost: -1, baseDamage: -1, baseBlock: -1, replayCount: 0, kv.Key.Flags, kv.Value);
            }
        }
    }


    // =====================================================================================================
    //  Tables 21 (PUB_RUN) & 23 (PUB_FOE_PASSIVE): called from Finish() iff Options.PublicInputsV2
    // =====================================================================================================

    private void EncodePublicInputsV2()
    {
        EncodePubRun();
        EncodePubMapNodeOdds();
        EncodePubParentMenu();
    }


    private void EncodePubRun()
    {
        Span<int> row = _w.AddPubRunRow();
        int seat = _d != null && _d.ActingSeat >= 0 ? _d.ActingSeat : 0;
        if (seat >= _nSeats)
        {
            seat = 0;
        }
        Player player = _run.Players[seat];

        // ---- Item #4: Shop removal count + exact next removal price ----
        int removalsUsed = Math.Max(0, player.ExtraFields.CardShopRemovalsUsed);
        MerchantCardRemovalEntry probeRemoval = new MerchantCardRemovalEntry(player);
        int nextRemovalPrice = Math.Max(0, (int)Hook.ModifyMerchantPrice(_run, player, probeRemoval, BotNetAccess.RemovalCost(probeRemoval)));
        row[PubRunC.RemovalsUsed] = removalsUsed;
        row[PubRunC.NextRemovalPrice] = nextRemovalPrice;

        // ---- Item #5: Act encounters already met + v0.114.0 per-act weak pool length ----
        // Strictly read from public RunState.MapPointHistory[CurrentActIndex] and ActModel.NumberOfWeakEncounters.
        // NEVER touches RoomSet or pre-generated future encounters.
        int actNormalVisited = 0;
        int actEliteVisited = 0;
        int lastNormalEnc = 0;
        int lastEliteEnc = 0;
        int actIdx = _run.CurrentActIndex;
        IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>> history = _run.MapPointHistory;
        if (actIdx >= 0 && actIdx < history.Count)
        {
            IReadOnlyList<MapPointHistoryEntry> actHist = history[actIdx];
            for (int i = 0; i < actHist.Count; i++)
            {
                List<MapPointRoomHistoryEntry> rooms = actHist[i].Rooms;
                if (rooms == null || rooms.Count == 0)
                {
                    continue;
                }
                MapPointRoomHistoryEntry first = rooms[0];
                if (first.RoomType == RoomType.Monster)
                {
                    actNormalVisited++;
                    if (first.ModelId != null)
                    {
                        int id = _v.Id("encounter", first.ModelId.Entry);
                        if (id > VocabSet.PadId)
                        {
                            lastNormalEnc = id;
                        }
                    }
                }
                else if (first.RoomType == RoomType.Elite)
                {
                    actEliteVisited++;
                    if (first.ModelId != null)
                    {
                        int id = _v.Id("encounter", first.ModelId.Entry);
                        if (id > VocabSet.PadId)
                        {
                            lastEliteEnc = id;
                        }
                    }
                }
            }
        }
        int weakPoolLen = Math.Max(0, BotNetAccess.NumberOfWeakEncounters(_run.Act));
        row[PubRunC.ActNormalVisited] = actNormalVisited;
        row[PubRunC.ActEliteVisited] = actEliteVisited;
        row[PubRunC.ActWeakPoolLen] = weakPoolLen;
        row[PubRunC.LastNormalEncounter] = lastNormalEnc;
        row[PubRunC.LastEliteEncounter] = lastEliteEnc;

        // ---- Item #6: Unknown ('?') room effective probabilities in 1/10000 (ZERO RNG consumption!) ----
        ComputeUnknownRoomEffectiveProbs(out int pMon, out int pEli, out int pTre, out int pShp, out int pEvt);
        row[PubRunC.UnkProbMonster] = pMon;
        row[PubRunC.UnkProbElite] = pEli;
        row[PubRunC.UnkProbTreasure] = pTre;
        row[PubRunC.UnkProbShop] = pShp;
        row[PubRunC.UnkProbEvent] = pEvt;
    }


    private void ComputeUnknownRoomEffectiveProbs(out int pMon, out int pEli, out int pTre, out int pShp, out int pEvt)
    {
        // On a MAP screen, check if EVERY reachable Unknown node has all-Shop children (for aggregate Table 21 PUB_RUN).
        bool allReachableUnknownsLeadOnlyToShop = false;
        if (_d != null && _d.Kind == DecisionKind.Map)
        {
            int unkReachable = 0;
            int unkAllShopChildren = 0;
            List<LegalAction> actions = _d.Actions;
            for (int i = 0; i < actions.Count; i++)
            {
                GameRef src = actions[i].Source;
                if (src.Kind == RefKind.MapPoint && src.MapPoint != null && src.MapPoint.PointType == MapPointType.Unknown)
                {
                    unkReachable++;
                    IReadOnlyCollection<MapPoint> children = src.MapPoint.Children;
                    if (children.Count > 0)
                    {
                        bool allShop = true;
                        foreach (MapPoint ch in children)
                        {
                            if (ch.PointType != MapPointType.Shop)
                            {
                                allShop = false;
                                break;
                            }
                        }
                        if (allShop)
                        {
                            unkAllShopChildren++;
                        }
                    }
                }
            }
            if (unkReachable > 0 && unkReachable == unkAllShopChildren)
            {
                allReachableUnknownsLeadOnlyToShop = true;
            }
        }
        ComputeUnknownRoomEffectiveProbsCore(Array.Empty<MapPoint>(), forceBlacklistShop: allReachableUnknownsLeadOnlyToShop,
            out pMon, out pEli, out pTre, out pShp, out pEvt, out _);
    }

    private void ComputeUnknownRoomEffectiveProbsCore(
        IReadOnlyCollection<MapPoint> nextPoints,
        bool forceBlacklistShop,
        out int pMon,
        out int pEli,
        out int pTre,
        out int pShp,
        out int pEvt,
        out int blacklistMask)
    {
        pMon = pEli = pTre = pShp = pEvt = 0;
        blacklistMask = 0;

        // Exact tutorial rule in UnknownMapPointOdds.Roll (v0.114.0):
        if (_run.UnlockState.NumberOfRuns == 0)
        {
            int unkCount = 0;
            IReadOnlyList<IReadOnlyList<MapPointHistoryEntry>> hist = _run.MapPointHistory;
            for (int a = 0; a < hist.Count; a++)
            {
                IReadOnlyList<MapPointHistoryEntry> ah = hist[a];
                for (int i = 0; i < ah.Count; i++)
                {
                    if (ah[i].MapPointType == MapPointType.Unknown)
                    {
                        unkCount++;
                    }
                }
            }
            if (unkCount < 2)
            {
                pEvt = 10000;
                return;
            }
            if (unkCount == 2)
            {
                pMon = 10000;
                return;
            }
        }

        HashSet<RoomType> blacklist = RunManager.BuildRoomTypeBlacklist(_run.CurrentMapPointHistoryEntry, nextPoints);
        if (forceBlacklistShop)
        {
            blacklist.Add(RoomType.Shop);
        }
        if (blacklist.Contains(RoomType.Shop)) blacklistMask |= PubMapNodeOddsFlag.BlacklistShop;
        if (blacklist.Contains(RoomType.Monster)) blacklistMask |= PubMapNodeOddsFlag.BlacklistMonster;
        if (blacklist.Contains(RoomType.Elite)) blacklistMask |= PubMapNodeOddsFlag.BlacklistElite;
        if (blacklist.Contains(RoomType.Treasure)) blacklistMask |= PubMapNodeOddsFlag.BlacklistTreasure;

        HashSet<RoomType> baseAllowed = new HashSet<RoomType>
        {
            RoomType.Monster,
            RoomType.Elite,
            RoomType.Treasure,
            RoomType.Shop,
            RoomType.Event,
        };
        baseAllowed.ExceptWith(blacklist);
        IReadOnlySet<RoomType> allowed = Hook.ModifyUnknownMapPointRoomTypes(_run, baseAllowed);
        if (allowed.Count == 0)
        {
            pEvt = 10000;
            return;
        }

        RoomType fallback;
        if (allowed.Contains(RoomType.Event))
        {
            fallback = RoomType.Event;
        }
        else
        {
            fallback = (RoomType)int.MaxValue;
            foreach (RoomType rt in allowed)
            {
                if (rt < fallback)
                {
                    fallback = rt;
                }
            }
        }

        // Exact probability mass distribution matching UnknownMapPointOdds.Roll's cumulative scan order:
        // Monster, Elite, Treasure, Shop, then remaining mass -> fallback.
        UnknownMapPointOdds odds = _run.Odds.UnknownMapPoint;
        Span<double> probs = stackalloc double[5]; // 0=Mon, 1=Eli, 2=Tre, 3=Shp, 4=Evt
        double rem = 1.0;

        static void Take(Span<double> dst, ref double remaining, IReadOnlySet<RoomType> allowedSet, RoomType rt, int slot, float raw)
        {
            if (allowedSet.Contains(rt) && raw >= 0f && remaining > 0.0)
            {
                double take = Math.Min(remaining, Math.Max(0.0, (double)raw));
                dst[slot] += take;
                remaining -= take;
            }
        }

        Take(probs, ref rem, allowed, RoomType.Monster, 0, odds.MonsterOdds);
        Take(probs, ref rem, allowed, RoomType.Elite, 1, odds.EliteOdds);
        Take(probs, ref rem, allowed, RoomType.Treasure, 2, odds.TreasureOdds);
        Take(probs, ref rem, allowed, RoomType.Shop, 3, odds.ShopOdds);

        if (rem > 0.0)
        {
            int fbSlot = fallback switch
            {
                RoomType.Monster => 0,
                RoomType.Elite => 1,
                RoomType.Treasure => 2,
                RoomType.Shop => 3,
                _ => 4,
            };
            probs[fbSlot] += rem;
        }

        // Largest-remainder quantization to exact 1/10000 integer sum == 10000.
        Span<int> q = stackalloc int[5];
        Span<double> frac = stackalloc double[5];
        int sum = 0;
        for (int i = 0; i < 5; i++)
        {
            double scaled = probs[i] * 10000.0;
            int fl = (int)Math.Floor(scaled);
            if (fl < 0)
            {
                fl = 0;
            }
            q[i] = fl;
            frac[i] = scaled - fl;
            sum += fl;
        }
        int deficit = 10000 - sum;
        while (deficit > 0)
        {
            int best = 0;
            for (int i = 1; i < 5; i++)
            {
                if (frac[i] > frac[best])
                {
                    best = i;
                }
            }
            q[best]++;
            frac[best] = -1.0;
            deficit--;
        }
        while (deficit < 0)
        {
            int worst = -1;
            for (int i = 0; i < 5; i++)
            {
                if (q[i] > 0 && (worst < 0 || frac[i] < frac[worst]))
                {
                    worst = i;
                }
            }
            if (worst < 0)
            {
                break;
            }
            q[worst]--;
            frac[worst] = 2.0;
            deficit++;
        }

        pMon = q[0];
        pEli = q[1];
        pTre = q[2];
        pShp = q[3];
        pEvt = q[4];
    }


    // =====================================================================================================
    //  Table 25 (PUB_MAP_NODE_ODDS): per-reachable '?' map node effective odds (Winged Boots / lookahead)
    // =====================================================================================================

    private void EncodePubMapNodeOdds()
    {
        if (_d == null || _d.Kind != DecisionKind.Map || _nodes.Count == 0)
        {
            return;
        }
        MapPoint? curPoint = _run.CurrentMapPoint;
        for (int i = 0; i < _nodes.Count; i++)
        {
            MapPoint pt = _nodes[i];
            if (pt.PointType != MapPointType.Unknown || !_reachable.Contains(pt))
            {
                continue;
            }
            ComputeUnknownRoomEffectiveProbsCore(pt.Children, forceBlacklistShop: false,
                out int pMon, out int pEli, out int pTre, out int pShp, out int pEvt, out int blMask);
            bool winged = curPoint != null && !curPoint.Children.Contains(pt);
            int flags = blMask | (winged ? PubMapNodeOddsFlag.WingedReachable : 0);
            _w.AddPubMapNodeOdds(i, pMon, pEli, pTre, pShp, pEvt, flags);
        }
    }


    // =====================================================================================================
    //  Table 26 (PUB_PARENT_MENU): visible parent menu state while inside a submenu
    // =====================================================================================================

    private void EncodePubParentMenu()
    {
        if (_d == null || _inCombat)
        {
            return;
        }
        if (_d.Kind is not (DecisionKind.CardReward or DecisionKind.CardSelect or DecisionKind.Confirm or DecisionKind.Bundle))
        {
            return;
        }
        int seat = _d.ActingSeat >= 0 ? _d.ActingSeat : 0;
        if (seat >= _nSeats)
        {
            seat = 0;
        }
        Player player = _run.Players[seat];

        // 1. Active Reward parent (visible Reward screen behind CardReward / CardSelect / Confirm / Bundle)
        {
            IReadOnlyList<Reward>? activeSet = _d.ParentRewards;
            if (activeSet != null)
            {
                IReadOnlyList<Reward> rewards = activeSet;
                int parentKind = (int)DecisionKind.Reward;
                for (int i = 0; i < rewards.Count; i++)
                {
                    Reward rw = rewards[i];
                    if (rw.SuccessfullySelected)
                    {
                        continue;
                    }
                    int slotPos = Math.Clamp(i, 0, 63);
                    switch (rw)
                    {
                        case RelicReward rr when rr.Relic != null:
                        {
                            int vid = _v.Model("relic", rr.Relic);
                            if (vid > VocabSet.PadId)
                            {
                                _w.AddPubParentMenu(parentKind, PubParentItemKind.RewardRelic, PubParentVocabCat.Relic, vid,
                                    price: -1, amount: -1, flags: PubParentMenuFlag.Pending | PubParentMenuFlag.Enabled, slotPos);
                            }
                            break;
                        }
                        case PotionReward pr when pr.Potion != null:
                        {
                            int vid = _v.Model("potion", pr.Potion);
                            if (vid > VocabSet.PadId)
                            {
                                int fl = PubParentMenuFlag.Pending | (player.HasOpenPotionSlots ? PubParentMenuFlag.Enabled : 0);
                                _w.AddPubParentMenu(parentKind, PubParentItemKind.RewardPotion, PubParentVocabCat.Potion, vid,
                                    price: -1, amount: -1, flags: fl, slotPos);
                            }
                            break;
                        }
                        case GoldReward gr:
                            _w.AddPubParentMenu(parentKind, PubParentItemKind.RewardGold, PubParentVocabCat.None, 0,
                                price: -1, amount: Math.Max(0, gr.Amount), flags: PubParentMenuFlag.Pending | PubParentMenuFlag.Enabled, slotPos);
                            break;
                        case CardReward:
                        case SpecialCardReward:
                            // Never leak unopened CardReward cards (DECISIONS-H1 F.4): only report pending card pack slot.
                            _w.AddPubParentMenu(parentKind, PubParentItemKind.RewardCardPack, PubParentVocabCat.None, 0,
                                price: -1, amount: -1, flags: PubParentMenuFlag.Pending | PubParentMenuFlag.Enabled, slotPos);
                            break;
                    }
                }
            }
        }

        // 2. Active Shop parent (MerchantRoom shelf + prices while in CardSelect / Confirm card removal)
        if (_run.CurrentRoom is MerchantRoom && _d.ParentShop != null)
        {
            {
                IReadOnlyList<MerchantEntry> entries = _d.ParentShop;
                int parentKind = (int)DecisionKind.Shop;
                for (int i = 0; i < entries.Count; i++)
                {
                    MerchantEntry e = entries[i];
                    if (!e.IsStocked)
                    {
                        continue;
                    }
                    int slotPos = Math.Clamp(i, 0, 63);
                    int price = Math.Max(0, e.Cost);
                    int baseFlags = PubParentMenuFlag.Pending | (e.EnoughGold ? PubParentMenuFlag.Affordable : 0);
                    switch (e)
                    {
                        case MerchantCardEntry ce when ce.CreationResult != null:
                        {
                            int vid = _v.Model("card", ce.CreationResult.Card);
                            if (vid > VocabSet.PadId)
                            {
                                int fl = baseFlags | (ce.IsOnSale ? PubParentMenuFlag.OnSale : 0) | PubParentMenuFlag.Enabled;
                                _w.AddPubParentMenu(parentKind, PubParentItemKind.ShopCard, PubParentVocabCat.Card, vid,
                                    price, Math.Max(0, ce.CreationResult.Card.CurrentUpgradeLevel), fl, slotPos);
                            }
                            break;
                        }
                        case MerchantRelicEntry re when re.Model != null:
                        {
                            int vid = _v.Model("relic", re.Model);
                            if (vid > VocabSet.PadId)
                            {
                                _w.AddPubParentMenu(parentKind, PubParentItemKind.ShopRelic, PubParentVocabCat.Relic, vid,
                                    price, -1, baseFlags | PubParentMenuFlag.Enabled, slotPos);
                            }
                            break;
                        }
                        case MerchantPotionEntry pe when pe.Model != null:
                        {
                            int vid = _v.Model("potion", pe.Model);
                            if (vid > VocabSet.PadId)
                            {
                                int fl = baseFlags | (player.HasOpenPotionSlots ? PubParentMenuFlag.Enabled : 0);
                                _w.AddPubParentMenu(parentKind, PubParentItemKind.ShopPotion, PubParentVocabCat.Potion, vid,
                                    price, -1, fl, slotPos);
                            }
                            break;
                        }
                        case MerchantCardRemovalEntry:
                            _w.AddPubParentMenu(parentKind, PubParentItemKind.ShopRemoval, PubParentVocabCat.None, 0,
                                price, -1, baseFlags | PubParentMenuFlag.Enabled, slotPos);
                            break;
                    }
                }
            }
        }

        // 3. Active Rest site parent (remaining RestSiteOptions while in Smith CardSelect / Dream Catcher CardReward)
        if (_run.CurrentRoom is RestSiteRoom && _d.ParentRest != null)
        {
            IReadOnlyList<RestSiteOption>? opts = _d.ParentRest;
            if (opts != null)
            {
                int parentKind = (int)DecisionKind.Rest;
                for (int i = 0; i < opts.Count; i++)
                {
                    RestSiteOption opt = opts[i];
                    int vid = _v.Id("rest_option", opt.OptionId);
                    if (vid <= VocabSet.PadId)
                    {
                        continue;
                    }
                    int slotPos = Math.Clamp(i, 0, 63);
                    int fl = PubParentMenuFlag.Pending | (opt.IsEnabled ? PubParentMenuFlag.Enabled : 0);
                    _w.AddPubParentMenu(parentKind, PubParentItemKind.RestOption, PubParentVocabCat.RestOption, vid,
                        price: -1, amount: -1, flags: fl, slotPos);
                }
            }
        }
    }

}
