// Adapted from spirenet py/spire/cycle.py (CycleBan.observe, dominated_potion_discard_rows). MIT, Copyright (c) 2026 YuuLuo, see THIRD_PARTY_NOTICES.md.

using SlayMyStats.BotNet.Obs;

namespace SlayMyStats.SlayMyStatsCode.BotNet;

/// <summary>
/// The last six slots of the history input (CYCLE_BAN_SLOTS), as the bot's CycleBan stamps them on the FIRST visit to a screen:
/// slot i = (banned action row + 1), 0 = unused. Only the dominated-potion-discard mask is reproduced (tokenizer config
/// mask_dominated_potion_discard, on for Silent): it reads this frame alone. The room-local cycle-loop bans (a screen the player returns to
/// bans the action that left it) depend on the decisions before and are not reproduced, so a returning visit differs from the bot's;
/// the reward relic-before-card mask (Kind.REWARD, tokenizer config mask_reward_relic_before_card) reads this frame alone and is reproduced. Kind.CARD_SELECT is: commit_select (the CANCEL row of an upgrade /
/// enchant prompt, plus the early CONFIRM of a beneficial multi-select enchant) and the free-rules removal rule (slot 0 = -(rule row + 1),
/// then the dominated-potion rows), both on the first visit.
/// Schema numbers (kinds, verbs, columns, zones) are those of py/spire/schema.py; the table positions come from tok_params.bin.
/// </summary>
/// <summary>Vocabulary ids of the reward relic-before-card / relic-before-gold mask (cycle.py reward_relic_before_card_ids, reward_relic_before_gold_ids); -1 / empty = not in the vocabulary.</summary>
internal sealed record RewardMaskIds(IReadOnlySet<int> CardRelics, IReadOnlySet<int> CardKeys, int RelicKey, IReadOnlySet<int> GoldRelics, int GoldKey, int Ectoplasm);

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

    // CARD_SELECT: GLOBAL slots and sub-kinds, columns
    private const int VerbSelectCard = 7, VerbConfirm = 8, VerbCancel = 9;
    private const int SubDeckUpgrade = 7, SubDeckEnchant = 9, SubDeckRemoval = 10;
    private const int GSelMax = 28, GSelCount = 29, GSelEnchantId = 60;
    private const int CardZone = 0, CardEnchantId = 12, ZonePreview = 9;

    private readonly int _beltBuckle, _delicateFrond, _petrifiedToad, _entropicBrew;
    private readonly bool _maskPotion, _commitSelect, _freeRules;
    private readonly BotRemovalRule? _removal;
    private readonly HashSet<int> _beneficialEnchants;
    private readonly RewardMaskIds? _reward;
    private readonly int _architectEvent, _architectKey;
    private const int OptKindEventOption = 1;
    private const int VerbChooseOption = 11, OptKindRewardItem = 3, OptFlagBlocked = 1 | 64; // LOCKED | WAS_CHOSEN

    /// <summary>Ids by name (-1 = not in the vocabulary), as CycleBan.__init__ resolves them. <paramref name="maskPotion"/> = tokenizer config
    /// mask_dominated_potion_discard; <paramref name="commitSelect"/> = commit_select; <paramref name="removal"/> = the removal rule (null = off);
    /// <paramref name="freeRules"/> = rules_mode "free"; <paramref name="beneficialEnchants"/> = the SHARP / ADROIT enchantment ids.</summary>
    public BotCycleBan(int beltBuckle, int delicateFrond, int petrifiedToad, int entropicBrew, bool maskPotion = true,
                       bool commitSelect = false, BotRemovalRule? removal = null, bool freeRules = false, IEnumerable<int>? beneficialEnchants = null, RewardMaskIds? reward = null, int architectEvent = -1, int architectKey = -1)
    {
        _architectEvent = architectEvent; _architectKey = architectKey;
        _reward = reward;
        _beltBuckle = beltBuckle; _delicateFrond = delicateFrond; _petrifiedToad = petrifiedToad; _entropicBrew = entropicBrew;
        _maskPotion = maskPotion; _commitSelect = commitSelect; _removal = removal; _freeRules = freeRules;
        _beneficialEnchants = [.. beneficialEnchants ?? []];
    }

    /// <summary>
    /// Stamps the last <see cref="Slots"/> elements of <paramref name="history"/> for the frame (zeros first): CycleBan.observe. With a
    /// <paramref name="state"/> (and the frame's <paramref name="key"/>, see <see cref="StateKey"/>) the room-local loop bans are included: a menu screen
    /// the path returns to bans the action that left it. Without one only the first-visit masks apply.
    /// </summary>
    public void Stamp(short[] history, int[] W, long[] P, long[] n, long[] o, BotCycleState? state = null, string? key = null)
    {
        int slot0 = history.Length - Slots;
        for (int i = 0; i < Slots; i++) history[slot0 + i] = 0;
        long g = P[NP.GLOB_W0];
        int kind = W[g + P[NP.G_KIND]];
        long nAct = n[P[NP.T_ACTIONS]];
        if (state != null)
        {
            long[] room = [W[Hd.EpisodeId], W[g + Gl.ActIndex], W[g + Gl.TotalFloor], W[g + Gl.CurRow], W[g + Gl.CurCol], W[g + Gl.RoomType]];
            if (state.Room == null || !state.Room.AsSpan().SequenceEqual(room))
            {
                state.Clear();
                state.Room = room;
            }

            state.Observed = true;
            state.Key = null;
            state.ArchitectRows = null;
        }

        List<int> pot = _maskPotion ? DominatedPotionDiscardRows(W, P, n, o, kind, g) : [];
        bool menu = System.Array.IndexOf(MenuKinds, kind) >= 0 && W[g + P[NP.G_IN_COMBAT]] != 1;
        if (!menu)
        {
            // COMBAT, CRYSTAL and every in-combat decision break the path
            state?.BreakPath();
            if (pot.Count > 0 && pot.GetRange(0, System.Math.Min(Slots, pot.Count)) is { } head && head.Count < nAct)
                for (int i = 0; i < head.Count; i++) history[slot0 + i] = (short)(head[i] + 1);
            return;
        }

        List<int> banned = [];
        if (state != null)
        {
            if (key == null) throw new System.ArgumentNullException(nameof(key), "a cycle state needs the frame's state key");
            state.Key = key;
            state.ArchitectRows = ArchitectRows(W, P, n, o, g, kind, nAct);
            if (kind == KCardReward)
            {
                // multi-card-reward peek-reopen: the first time a second distinct pack is seen the opener's ban is lifted
                if (state.Path.Count > 0) state.CardRewardOpeners.Add(state.Path[^1]);
                if (state.SeenCardRewards.Add(key) && state.SeenCardRewards.Count >= 2)
                    foreach ((string pk, int pact) in state.CardRewardOpeners)
                        if (state.Bans.TryGetValue(pk, out List<int>? pb)) pb.Remove(pact);
            }

            if (state.Positions.TryGetValue(key, out int index))
            {
                int action = state.Path[index].Action;
                if (!state.Bans.TryGetValue(key, out List<int>? b)) state.Bans[key] = b = [];
                if (!b.Contains(action) && b.Count < Slots) b.Add(action);
                for (int i = index; i < state.Path.Count; i++) state.Positions.Remove(state.Path[i].Key);
                state.Path.RemoveRange(index, state.Path.Count - index);
            }

            if (state.Bans.TryGetValue(key, out List<int>? known)) banned = [.. known];
        }

        int sub = W[g + P[NP.G_SUB]];
        if (_removal != null && kind == KCardSelect && sub == SubDeckRemoval && W[g + GSelMax] < 5)
        {
            int row = _removal.Choose(W, P, n, o, g);
            if (!_freeRules)
            {
                history[slot0] = (short)-(row + 1);
                return;
            }

            if (!banned.Contains(row)) // else the rule's row closed a loop of this prompt: an ordinary prompt below
            {
                history[slot0] = (short)-(row + 1);
                List<int> mergedFree = banned.Concat(pot).Where(a => a != row).Distinct().Take(Slots - 1).ToList();
                for (int i = 0; i < mergedFree.Count; i++) history[slot0 + 1 + i] = (short)(mergedFree[i] + 1);
                return;
            }
        }

        // priority: (1) commit_select CANCEL rows, (2) loop bans, (3) reward relic-before-card, (4) dominated DISCARD_POTION
        List<int> core = _commitSelect ? CancelRows(W, P, n, o, g, kind, sub, nAct) : [];
        core.AddRange(banned.Where(a => !core.Contains(a)));
        core = core.Take(Slots).ToList();
        bool allBanned = core.Count > 0 && core.Count == nAct;
        List<int> merged = [.. core];
        if (kind == KReward && _reward != null && !allBanned)
        {
            List<int> cands = RewardRelicBeforeRows(W, P, n, o, g, nAct, merged).Where(a => !merged.Contains(a)).ToList();
            if (cands.Count > 0 && merged.Count + cands.Count < nAct)
                merged.AddRange(cands.Take(System.Math.Max(0, Slots - merged.Count)));
        }

        long potCap = System.Math.Min(Slots, System.Math.Max(0, nAct - 1));
        if (pot.Count > 0 && merged.Count < potCap)
            foreach (int a in pot)
                if (!merged.Contains(a) && merged.Count < potCap) merged.Add(a);
        if (merged.Count > 0 && !allBanned)
            for (int i = 0; i < merged.Count; i++) history[slot0 + i] = (short)(merged[i] + 1);
    }

    /// <summary>CycleBan._advances_architect_dialogue per action row: choosing a line of THE_ARCHITECT's dialogue is hidden progress, so the path breaks there.</summary>
    private bool[]? ArchitectRows(int[] W, long[] P, long[] n, long[] o, long g, int kind, long nAct)
    {
        if (_architectEvent < 0 || _architectKey < 0 || kind != KEvent || W[g + Gl.EventId] != _architectEvent) return null;
        long tAct = P[NP.T_ACTIONS], ncAct = P[NP.NCOLS + tAct], tOpt = P[NP.T_OPTIONS], ncOpt = P[NP.NCOLS + tOpt];
        var rows = new bool[nAct];
        for (int r = 0; r < nAct; r++)
        {
            long ab = o[tAct] + r * ncAct;
            if (W[ab + ActVerb] != VerbChooseOption || W[ab + ActSrcTable] != tOpt) continue;
            int oi = W[ab + ActSrcRow];
            if (oi < 0 || oi >= n[tOpt]) continue;
            long ob = o[tOpt] + oi * ncOpt;
            rows[r] = W[ob + 0] == OptKindEventOption && W[ob + 3] == _architectKey;
        }

        return rows;
    }

    /// <summary>cycle.py reward_relic_before_card_rows: the card-reward rows (and gold rows) of a Kind.REWARD screen while a relic whose hook fires on
    /// the card (gold) is still unclaimed, so the relic is taken first. Empty when it would leave no legal action.</summary>
    private List<int> RewardRelicBeforeRows(int[] W, long[] P, long[] n, long[] o, long g, long nAct, List<int> excluded)
    {
        var none = new List<int>();
        RewardMaskIds r = _reward!;
        bool canCard = r.CardRelics.Count > 0 && r.CardKeys.Count > 0, canGold = r.GoldRelics.Count > 0 && r.GoldKey >= 0;
        if ((!canCard && !canGold) || nAct <= 1 || nAct - excluded.Count <= 1) return none;
        long tAct = P[NP.T_ACTIONS], ncAct = P[NP.NCOLS + tAct], tOpt = P[NP.T_OPTIONS], ncOpt = P[NP.NCOLS + tOpt], tRel = P[NP.T_RELICS], ncRel = P[NP.NCOLS + tRel];
        long nOpt = n[tOpt], nRel = n[tRel];
        if (nOpt == 0 || nRel == 0) return none;
        long seat = W[g + GActingSeat];
        bool ecto = false;
        if (canGold && r.Ectoplasm > 0)
            for (long i = 0; i < nRel && !ecto; i++)
            {
                long b = o[tRel] + i * ncRel;
                ecto = W[b + RelicZone] == ZoneOwned && W[b + RelicSeat] == seat && W[b + RelicId] == r.Ectoplasm;
            }

        bool cardRelic = false, goldRelic = false;
        var cardRows = new List<int>();
        var goldRows = new List<int>();
        for (int a = 0; a < nAct; a++)
        {
            if (excluded.Contains(a)) continue;
            long ab = o[tAct] + a * ncAct;
            if (W[ab + ActVerb] != VerbChooseOption || W[ab + ActSrcTable] != tOpt) continue;
            int oi = W[ab + ActSrcRow];
            if (oi < 0 || oi >= nOpt) continue;
            long ob = o[tOpt] + oi * ncOpt;
            if (W[ob + 0] != OptKindRewardItem || (W[ob + 4] & OptFlagBlocked) != 0) continue;
            int key = W[ob + 3];
            if (canCard && r.CardKeys.Contains(key)) cardRows.Add(a);
            else if (canGold && !ecto && key == r.GoldKey) goldRows.Add(a);
            else if ((r.RelicKey < 0 || key == r.RelicKey) && W[ob + OptRefTable] == tRel)
            {
                int ri = W[ob + 8];
                if (ri >= 0 && ri < nRel && W[o[tRel] + ri * ncRel + RelicZone] == ZoneOffer)
                {
                    int rid = W[o[tRel] + ri * ncRel + RelicId];
                    if (canCard && r.CardRelics.Contains(rid)) cardRelic = true;
                    if (canGold && !ecto && r.GoldRelics.Contains(rid)) goldRelic = true;
                }
            }
        }

        var res = new List<int>();
        if (cardRelic && cardRows.Count > 0) res.AddRange(cardRows);
        if (goldRelic && goldRows.Count > 0) res.AddRange(goldRows);
        return res.Count == 0 || res.Count >= nAct - excluded.Count ? none : res;
    }

    /// <summary>CycleBan._cancel_rows: the CANCEL row of an upgrade / enchant prompt, plus the CONFIRM rows when a beneficial enchant is still to be
    /// applied to more cards (confirming early would throw those away).</summary>
    private List<int> CancelRows(int[] W, long[] P, long[] n, long[] o, long g, int kind, int sub, long nAct)
    {
        if (kind != KCardSelect || (sub != SubDeckUpgrade && sub != SubDeckEnchant)) return [];
        long tAct = P[NP.T_ACTIONS], ncAct = P[NP.NCOLS + tAct];
        var rows = new List<int>();
        var confirm = new List<int>();
        for (int r = 0; r < nAct; r++)
        {
            int verb = W[o[tAct] + r * ncAct + ActVerb];
            if (verb == VerbCancel) rows.Add(r);
            else if (verb == VerbConfirm) confirm.Add(r);
        }

        if (rows.Count > 1) throw new System.IO.InvalidDataException("cycle ban: a card prompt has one CANCEL");
        if (sub == SubDeckEnchant && _beneficialEnchants.Count > 0 && W[g + GSelMax] > 1 && W[g + GSelCount] < W[g + GSelMax])
        {
            bool beneficial = _beneficialEnchants.Contains(W[g + GSelEnchantId]);
            if (!beneficial)
            {
                long tCard = P[NP.T_CARDS], ncCard = P[NP.NCOLS + tCard];
                for (long r = 0; r < n[tCard] && !beneficial; r++)
                {
                    long b = o[tCard] + r * ncCard;
                    if (W[b + CardZone] == ZonePreview && _beneficialEnchants.Contains(W[b + CardEnchantId])) beneficial = true;
                }
            }

            if (beneficial && confirm.Count > 0 && rows.Count + confirm.Count < nAct) rows.AddRange(confirm);
        }

        return rows.Count < nAct ? rows : [];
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


/// <summary>
/// The bot's CycleBan memory for one seat of one run (cycle.py CycleBan: room, path of state keys with the action taken at each, bans per key,
/// the card-reward bookkeeping). Feed every frame through <see cref="BotTokenizer.Encode(System.ReadOnlySpan{byte}, BotCycleState?)"/> and, once
/// the action leaving that screen is known, call <see cref="Record"/> with its row in that frame's action list. A room change (act, floor, map
/// coordinate or room type), <see cref="Reset"/> and every non-menu or in-combat frame clear or break it exactly as in Python.
/// </summary>
public sealed class BotCycleState
{
    internal long[]? Room;
    internal readonly List<(string Key, int Action)> Path = [];
    internal readonly Dictionary<string, int> Positions = [];
    internal readonly Dictionary<string, List<int>> Bans = [];
    internal readonly HashSet<string> SeenCardRewards = [];
    internal readonly HashSet<(string, int)> CardRewardOpeners = [];
    internal string? Key;
    internal bool Observed;
    internal bool[]? ArchitectRows;

    /// <summary>CycleBan.clear(): a new room or episode.</summary>
    public void Clear()
    {
        Room = null;
        Observed = false;
        Path.Clear();
        Positions.Clear();
        Bans.Clear();
        SeenCardRewards.Clear();
        CardRewardOpeners.Clear();
        Key = null;
        ArchitectRows = null;
    }

    public void Reset() => Clear();

    internal void BreakPath()
    {
        Path.Clear();
        Positions.Clear();
        Key = null;
    }

    /// <summary>CycleBan.record: the action (row of the last observed frame's action list) that left the screen. A frame observed but never recorded
    /// (the screen closed without a recognisable action) is dropped from the path when the next frame is observed.</summary>
    public void Record(int action)
    {
        if (!Observed) return;
        if (ArchitectRows != null && action >= 0 && action < ArchitectRows.Length && ArchitectRows[action]) BreakPath();
        if (Key != null)
        {
            if (Positions.ContainsKey(Key)) throw new InvalidOperationException("cycle path: key already open");
            Positions[Key] = Path.Count;
            Path.Add((Key, action));
        }

        Observed = false;
    }
}
