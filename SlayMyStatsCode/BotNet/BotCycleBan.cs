// Adapted from spirenet py/spire/cycle.py (CycleBan.observe, dominated_potion_discard_rows). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// The last six slots of the history input (CYCLE_BAN_SLOTS), as the bot's CycleBan stamps them on the FIRST visit to a screen:
/// slot i = (banned action row + 1), 0 = unused. Only the dominated-potion-discard mask is reproduced (tokenizer config
/// mask_dominated_potion_discard, on for Silent): it reads this frame alone. The room-local cycle-loop bans (a screen the player returns to
/// bans the action that left it) depend on the decisions before and are not reproduced, so a returning visit differs from the bot's;
/// the commit_select / removal-rule rows (Kind.CARD_SELECT) and the reward relic-before-card mask (Kind.REWARD) are not reproduced either,
/// and the mod only feeds card-reward and event (Ancient) screens, which none of them touch.
/// Schema numbers (kinds, verbs, columns, zones) are those of py/spire/schema.py; the table positions come from tok_params.bin.
/// </summary>
internal sealed class BotCycleBan
{
    public const int Slots = 6;

    // Kind
    private const int KCombat = 2, KCardSelect = 3, KReward = 4, KCardReward = 5, KEvent = 6, KShop = 7, KRest = 8;
    // MENU_KINDS = REWARD, CARD_REWARD, CARD_SELECT, CONFIRM, BUNDLE, SHOP, REST, MAP, TREASURE, EVENT
    private static readonly int[] MenuKinds = [1, 3, 4, 5, 6, 7, 8, 9, 10, 11];
    // Verb
    private const int VerbUsePotion = 4, VerbDiscardPotion = 5;
    // global slot ACTING_SEAT; ItemZone; columns
    private const int GActingSeat = 5, ZoneOwned = 1, ZoneOffer = 2;
    private const int SeatPotionSlots = 9;
    private const int RelicSeat = 0, RelicZone = 1, RelicId = 3;
    private const int PotionSeat = 0, PotionZone = 1, PotionId = 3;
    private const int OptRefTable = 7;
    private const int ActVerb = 0, ActSrcTable = 2, ActSrcRow = 3;

    private readonly int _beltBuckle, _delicateFrond, _petrifiedToad, _entropicBrew;

    /// <summary>Ids by name (-1 = not in the vocabulary), as CycleBan.__init__ resolves them.</summary>
    public BotCycleBan(int beltBuckle, int delicateFrond, int petrifiedToad, int entropicBrew)
    {
        _beltBuckle = beltBuckle; _delicateFrond = delicateFrond; _petrifiedToad = petrifiedToad; _entropicBrew = entropicBrew;
    }

    /// <summary>Stamps the last <see cref="Slots"/> elements of <paramref name="history"/> for the frame (zeros first).</summary>
    public void Stamp(short[] history, int[] W, long[] P, long[] n, long[] o)
    {
        for (int i = 0; i < Slots; i++) history[history.Length - Slots + i] = 0;
        long g = P[NP.GLOB_W0];
        int kind = W[g + P[NP.G_KIND]];
        long nAct = n[P[NP.T_ACTIONS]];
        if (kind == KCardSelect)
            throw new System.IO.InvalidDataException("cycle ban: CARD_SELECT cancel / removal rows are not reproduced");
        List<int> pot = DominatedPotionDiscardRows(W, P, n, o, kind, g);
        bool menu = System.Array.IndexOf(MenuKinds, kind) >= 0 && W[g + P[NP.G_IN_COMBAT]] != 1;
        List<int> merged = [];
        if (menu)
        {
            long cap = System.Math.Min(Slots, System.Math.Max(0, nAct - 1));
            foreach (int a in pot) if (merged.Count < cap && !merged.Contains(a)) merged.Add(a);
        }
        else if (pot.Count > 0 && pot.GetRange(0, System.Math.Min(Slots, pot.Count)) is { } head && head.Count < nAct)
        {
            merged = head;
        }

        for (int i = 0; i < merged.Count; i++) history[history.Length - Slots + i] = (short)(merged[i] + 1);
    }

    private List<int> DominatedPotionDiscardRows(int[] W, long[] P, long[] n, long[] o, int kind, long g)
    {
        long tAct = P[NP.T_ACTIONS], ncAct = P[NP.NCOLS + tAct], nAct = n[tAct];
        var res = new List<int>();
        if (nAct == 0) return res;
        var disc = new List<int>();
        for (int r = 0; r < nAct; r++) if (W[o[tAct] + r * ncAct + ActVerb] == VerbDiscardPotion) disc.Add(r);
        if (disc.Count == 0 || disc.Count >= nAct) return res;

        long tSeat = P[NP.T_SEATS], ncSeat = P[NP.NCOLS + tSeat], nSeat = n[tSeat];
        if (nSeat == 0) return res;
        long seatIdx = W[g + GActingSeat];
        bool inCombat = kind == KCombat;

        long tRel = P[NP.T_RELICS], ncRel = P[NP.NCOLS + tRel];
        var owned = new HashSet<int>();
        for (long r = 0; r < n[tRel]; r++)
        {
            long b = o[tRel] + r * ncRel;
            if (W[b + RelicZone] == ZoneOwned && W[b + RelicSeat] == seatIdx) owned.Add(W[b + RelicId]);
        }

        if (owned.Count > 0)
        {
            if (inCombat && owned.Contains(_beltBuckle)) return res;
            if (!inCombat && owned.Contains(_delicateFrond)) return res;
        }

        long si = System.Math.Min(seatIdx, nSeat - 1);
        if (si < 0) si += nSeat;
        int slots = W[o[tSeat] + si * ncSeat + SeatPotionSlots];
        long tPot = P[NP.T_POTIONS], ncPot = P[NP.NCOLS + tPot], nPot = n[tPot];
        int ownedPots = 0;
        bool hasOffer = false;
        for (long r = 0; r < nPot; r++)
        {
            long b = o[tPot] + r * ncPot;
            if (W[b + PotionZone] == ZoneOwned && W[b + PotionSeat] == seatIdx) ownedPots++;
            if (W[b + PotionZone] == ZoneOffer) hasOffer = true;
        }

        if (ownedPots >= slots)
        {
            if (!inCombat && owned.Contains(_petrifiedToad)) return res;
            if (kind == KCombat || kind == KEvent) return res;
            if (kind == KReward || kind == KShop)
            {
                if (hasOffer) return res;
                long tOpt = P[NP.T_OPTIONS], ncOpt = P[NP.NCOLS + tOpt];
                for (long r = 0; r < n[tOpt]; r++)
                    if (W[o[tOpt] + r * ncOpt + OptRefTable] == tPot) return res;
            }
        }

        // a drinkable ENTROPIC_BREW can fill a freed slot
        var entropic = new HashSet<int>();
        if (_entropicBrew > 0 && nPot > 0)
        {
            for (int r = 0; r < nAct; r++)
            {
                long b = o[tAct] + r * ncAct;
                int srcT = W[b + ActSrcTable], srcR = W[b + ActSrcRow];
                if (W[b + ActVerb] == VerbUsePotion && srcT == tPot && srcR >= 0 && srcR < nPot
                    && W[o[tPot] + srcR * ncPot + PotionId] == _entropicBrew) entropic.Add(srcR);
            }
        }

        if (entropic.Count > 0)
        {
            bool IsEntropic(int a) => W[o[tAct] + a * ncAct + ActSrcTable] == tPot && entropic.Contains(W[o[tAct] + a * ncAct + ActSrcRow]);
            if (entropic.Count >= 2) return res;
            if (disc.Any(a => !IsEntropic(a)))
            {
                List<int> lone = disc.Where(IsEntropic).ToList();
                return lone.Count < nAct ? lone : res;
            }
        }

        return disc;
    }
}
